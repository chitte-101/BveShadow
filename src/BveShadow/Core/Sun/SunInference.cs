using System;
using System.Globalization;

namespace BveShadow.Core.Sun
{
    /// <summary>路線の光から北を推定できなかった理由です。</summary>
    internal enum SunInferenceReason
    {
        /// <summary>推定できました。</summary>
        None,

        /// <summary>地上を走らないうちに (始まりから 30 分のうちに記録が取れずに) あきらめました。</summary>
        NoSnapshot,

        /// <summary>路線に向きのある光がありません (FlatRoute)。</summary>
        FlatRoute,

        /// <summary>路線が光の向きを決めていません (BVE の既定の高さ 60 度・向き 30 度のまま)。</summary>
        DefaultLight,

        /// <summary>路線の光が真上から当たります (高さ 80 度より上)。</summary>
        LightFromAbove,

        /// <summary>路線の光が水平に近いか、下から当たります (高さ 2 度より下)。</summary>
        LightHorizontal,

        /// <summary>始まりの時刻に、太陽が地平線の下にあります。</summary>
        SunBelowHorizon,

        /// <summary>始まりの時刻の太陽が真上に近く、方位が決まりません (高さ 80 度より上)。</summary>
        SunNearZenith,

        /// <summary>記録を取る前に、始まりの場所からジャンプしました。</summary>
        Jumped,
    }

    /// <summary>
    /// 北の推定に使う、シナリオの始まりの記録です。地上にいて、地面に固定した座標系の向きが分かっている初めのフレームで 1 回だけ取ります。
    /// </summary>
    internal struct SunInferenceSnapshot
    {
        /// <summary>記録が取れたかどうかです。偽なら、ほかの欄は使いません。</summary>
        public bool Captured;

        /// <summary>直射光の無い路線 (FlatRoute) かどうかです。</summary>
        public bool FlatRoute;

        /// <summary>路線の光の向きが BVE の既定のまま (路線が Light.Direction を書いていない) かどうかです。</summary>
        public bool DefaultLight;

        /// <summary>
        /// 路線のもとの光の進む向きです。地面に固定した座標系 (描画側の stable 空間) での値で、長さは 1 でなくても構いません。
        /// 時刻による変化で置き換える前の、路線が付けたままの光です。
        /// </summary>
        public double LightX;
        public double LightY;
        public double LightZ;

        /// <summary>地面に固定した座標系の +Z の、BVE の向き (路線の初めの直線から時計回り) [度] です。</summary>
        public double AnchorHeading;

        /// <summary>BVE の時計の時刻 [時] です (SunClock と SunTimeOffset を足す前の、時刻表の世界の時刻)。</summary>
        public double ClockHours;

        /// <summary>そのときの自列車の距離程 [m] です。</summary>
        public double Location;

        /// <summary>取れた記録を作ります。light は路線のもとの光の進む向き (地面に固定した座標系) です。</summary>
        public SunInferenceSnapshot(bool flatRoute, bool defaultLight, double lightX, double lightY, double lightZ,
            double anchorHeading, double clockHours, double location)
        {
            Captured = true;
            FlatRoute = flatRoute;
            DefaultLight = defaultLight;
            LightX = lightX;
            LightY = lightY;
            LightZ = lightZ;
            AnchorHeading = anchorHeading;
            ClockHours = clockHours;
            Location = location;
        }
    }

    /// <summary>北の推定の結果です。</summary>
    internal struct SunInferenceResult
    {
        /// <summary>推定できたかどうかです。</summary>
        public bool Ok;

        /// <summary>推定した真北の向き [度] (BVE の向き、0 以上 360 未満) です。推定できなければ、BveShadow.ini の SunNorth です。</summary>
        public double North;

        public SunInferenceReason Reason;

        /// <summary>ログに書く文です (「太陽の北: …」)。</summary>
        public string Message;

        /// <summary>路線の光の高さと太陽の高さが大きく違うときの、添える文です。無ければ null です。</summary>
        public string Note;

        /// <summary>路線の光の高さ [度] です。</summary>
        public double LightElevation;

        /// <summary>始まりの時刻の太陽の高さと方位 [度] です。</summary>
        public double SunElevation;
        public double SunAzimuth;
    }

    /// <summary>
    /// 路線の指定に使える Sun{} が無い路線で、路線の光 (Light.Direction) を「シナリオの始まりの時刻の太陽」とみなして、真北の向きを推定します。
    /// 路線の光は線路に付いて回るので、推定した北はシナリオの始まりの場所で決まり、そのあとのジャンプでは変わりません。
    /// </summary>
    internal static class SunInference
    {
        /// <summary>路線の光と太陽の高さの差がこれ [度] を超えたら、当てにならないと添えます。</summary>
        public const double ElevationMismatch = 30;

        /// <summary>光や太陽の高さがこれ [度] より上なら、方位が決まらないとみなします。</summary>
        public const double MaxElevation = 80;

        /// <summary>路線の光の高さがこれ [度] より下なら、水平とみなします。</summary>
        public const double MinLightElevation = 2;

        /// <summary>BVE の光の既定の高さと向き [度] です (路線が Light.Direction を書かないときの値)。</summary>
        public const double DefaultPitch = 60;
        public const double DefaultYaw = 30;

        private const double ToRadians = Math.PI / 180;

        /// <summary>
        /// 記録から真北の向きを求めます。latitude・longitude・utcOffsetHours は記録を取った距離程での場所 (SunSite)、
        /// seasonDeclination は季節の赤緯 [度] (北半球での値。季節を選んでいなければ NaN で、春分・秋分の 0 度を使います)、
        /// iniNorth は推定できないときに使う BveShadow.ini の SunNorth です。
        /// </summary>
        public static SunInferenceResult Infer(SunInferenceSnapshot snapshot, double latitude, double longitude, double utcOffsetHours,
            double seasonDeclination, double iniNorth)
        {
            var result = new SunInferenceResult { North = iniNorth, LightElevation = double.NaN, SunElevation = double.NaN, SunAzimuth = double.NaN };

            if (!snapshot.Captured || double.IsNaN(snapshot.ClockHours) || double.IsNaN(snapshot.AnchorHeading))
                return Fail(result, SunInferenceReason.NoSnapshot, "地上を走らないうちに推定をあきらめました。", iniNorth);
            if (snapshot.FlatRoute)
                return Fail(result, SunInferenceReason.FlatRoute, "路線に向きのある光が無いので推定できません。", iniNorth);
            if (snapshot.DefaultLight)
                return Fail(result, SunInferenceReason.DefaultLight, "路線が光の向きを決めていない (BVE の既定の向き) ので推定できません。", iniNorth);

            // 光の来る向き (光源の方) です。
            double ux = -snapshot.LightX, uy = -snapshot.LightY, uz = -snapshot.LightZ;
            double length = Math.Sqrt(ux * ux + uy * uy + uz * uz);
            if (!(length > 1e-9))
                return Fail(result, SunInferenceReason.FlatRoute, "路線に向きのある光が無いので推定できません。", iniNorth);
            ux /= length;
            uy /= length;
            uz /= length;

            double lightElevation = Math.Asin(Math.Max(-1, Math.Min(1, uy))) / ToRadians;
            result.LightElevation = lightElevation;
            if (lightElevation > MaxElevation)
                return Fail(result, SunInferenceReason.LightFromAbove, "路線の光が真上から当たるので、北を推定できません。", iniNorth);
            if (lightElevation < MinLightElevation)
                return Fail(result, SunInferenceReason.LightHorizontal, "路線の光が水平に近いので、北を推定できません。", iniNorth);

            // 始まりの時刻の、その場所の太陽です。
            double declination = double.IsNaN(seasonDeclination) ? 0 : SunSeasonMath.Declination(seasonDeclination, latitude);
            double solarHours = SunPath.SolarHours(snapshot.ClockHours, longitude, 15 * utcOffsetHours);
            SunPath.Compute(solarHours, declination, latitude, out double sunElevation, out double sunAzimuth);
            result.SunElevation = sunElevation;
            result.SunAzimuth = sunAzimuth;
            if (sunElevation < 0)
                return Fail(result, SunInferenceReason.SunBelowHorizon,
                    $"始まりの時刻 ({Clock(snapshot.ClockHours)}) は太陽が地平線の下にあり、北を推定できません。", iniNorth);
            if (sunElevation > MaxElevation)
                return Fail(result, SunInferenceReason.SunNearZenith, "始まりの時刻の太陽が真上に近いので、北を推定できません。", iniNorth);

            // 光の来る向きの BVE の向きから、太陽の方位を引いたものが、真北の BVE の向きです。
            double lightYaw = snapshot.AnchorHeading + Math.Atan2(ux, uz) / ToRadians;
            double north = SunSite.Wrap360(lightYaw - sunAzimuth);

            result.Ok = true;
            result.North = north;
            result.Reason = SunInferenceReason.None;
            result.Message = "太陽の北: 路線の光 (Light.Direction) から推定しました。"
                + $"始まりの時刻 {Clock(snapshot.ClockHours)} の太陽 (方位 {F1(sunAzimuth)} 度、高さ {F1(sunElevation)} 度) が"
                + $"路線の光の向き (高さ {F1(lightElevation)} 度) にあるとして、真北は BVE の向きで {F1(north)} 度です。"
                + "実際の向きにするには、路線の指定に Sun{ Point = …; } を書きます。";
            if (Math.Abs(lightElevation - sunElevation) > ElevationMismatch)
                result.Note = $"路線の光の高さ ({F0(lightElevation)} 度) と始まりの時刻の太陽の高さ ({F0(sunElevation)} 度) が大きく違います。"
                    + "推定した北は当てにならないかもしれません。";
            return result;
        }

        /// <summary>
        /// 記録が取れなかったときの結果です。jumped が真なら、記録を取る前にジャンプしたためです。
        /// 路線の光は線路に付いて回るので、跳んだ先の光は、始まりの時刻の太陽とは別の向きを指します。
        /// </summary>
        public static SunInferenceResult NotCaptured(bool jumped, double iniNorth)
        {
            var result = new SunInferenceResult { North = iniNorth, LightElevation = double.NaN, SunElevation = double.NaN, SunAzimuth = double.NaN };
            return jumped
                ? Fail(result, SunInferenceReason.Jumped, "地上を走り始める前にジャンプしたので、推定できません。", iniNorth)
                : Fail(result, SunInferenceReason.NoSnapshot, "地上を走らないうちに推定をあきらめました。", iniNorth);
        }

        /// <summary>
        /// BVE の光の向きを決める行列 (MapLight.Transform の左上の 3×3、行ベクトルの並び) が、既定の RotationX(60 度)·RotationY(30 度) のままかどうかです。
        /// 路線が Light.Direction を書いていないことを見分けます。
        /// </summary>
        public static bool IsDefaultTransform(double m11, double m12, double m13, double m21, double m22, double m23, double m31, double m32, double m33)
        {
            const double Tolerance = 1e-4;
            double cp = Math.Cos(DefaultPitch * ToRadians), sp = Math.Sin(DefaultPitch * ToRadians);
            double cy = Math.Cos(DefaultYaw * ToRadians), sy = Math.Sin(DefaultYaw * ToRadians);
            // RotationX(p) = [1 0 0; 0 cp sp; 0 −sp cp]、RotationY(y) = [cy 0 −sy; 0 1 0; sy 0 cy] の積です。
            return Close(m11, cy, Tolerance) && Close(m12, 0, Tolerance) && Close(m13, -sy, Tolerance)
                && Close(m21, sp * sy, Tolerance) && Close(m22, cp, Tolerance) && Close(m23, sp * cy, Tolerance)
                && Close(m31, cp * sy, Tolerance) && Close(m32, -sp, Tolerance) && Close(m33, cp * cy, Tolerance);
        }

        /// <summary>
        /// 高さ pitch・向き yaw [度] の光 (Light.Direction(pitch, yaw)) の進む向きです。BVE と同じく (0, 0, 1) に RotationX(pitch)·RotationY(yaw) を掛けます。
        /// 線路の向きに付いて回る光なので、列車のいるブロックの座標での値です。
        /// </summary>
        public static void LightDirection(double pitch, double yaw, out double x, out double y, out double z)
        {
            double cp = Math.Cos(pitch * ToRadians), sp = Math.Sin(pitch * ToRadians);
            double cy = Math.Cos(yaw * ToRadians), sy = Math.Sin(yaw * ToRadians);
            x = cp * sy;
            y = -sp;
            z = cp * cy;
        }

        private static SunInferenceResult Fail(SunInferenceResult result, SunInferenceReason reason, string why, double iniNorth)
        {
            result.Ok = false;
            result.Reason = reason;
            result.North = iniNorth;
            result.Message = "太陽の北: " + why + $"BveShadow.ini の SunNorth ({iniNorth.ToString("0.###", CultureInfo.InvariantCulture)} 度) を使います。";
            return result;
        }

        private static bool Close(double a, double b, double tolerance) => Math.Abs(a - b) <= tolerance;

        // 時刻 [時] を「6:42」の形にします。
        private static string Clock(double hours)
        {
            double wrapped = hours - 24 * Math.Floor(hours / 24);
            int minutes = (int)Math.Floor(wrapped * 60 + 0.5);
            if (minutes >= 24 * 60) minutes -= 24 * 60;
            return (minutes / 60).ToString(CultureInfo.InvariantCulture) + ":" + (minutes % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        private static string F1(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
        private static string F0(double value) => value.ToString("0", CultureInfo.InvariantCulture);
    }
}
