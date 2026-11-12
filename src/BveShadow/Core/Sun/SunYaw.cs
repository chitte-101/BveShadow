using System;

namespace BveShadow.Core.Sun
{
    /// <summary>
    /// 太陽の方位を、描画に使う向き (地面に固定した座標系での、+Z から +X へ測った向き) に直します。毎フレーム呼びます (メモリを確保しません)。
    /// </summary>
    internal static class SunYaw
    {
        /// <summary>
        /// 太陽の向き [度] を返します。
        /// source が Legacy のときは、今までの式 (legacyNorth + azimuth) そのままです。地面に固定した座標系が「北」の基準になります。
        /// それ以外は、真北の BVE の向き north (路線の初めの直線から時計回り) に補正 trim と方位 azimuth を足し、
        /// 地面に固定した座標系の向き anchorHeading を引きます。north が anchorHeading + legacyNorth に等しければ、今までの式と同じ値になります。
        /// </summary>
        /// <param name="source">真北の向きの出どころです。</param>
        /// <param name="north">真北の BVE の向き [度] です (SunSite.NorthAt)。</param>
        /// <param name="trim">利用者の補正 (SunNorthTrim) [度] です。</param>
        /// <param name="azimuth">太陽の方位 [度] (真北から時計回り) です。</param>
        /// <param name="anchorHeading">地面に固定した座標系の +Z の BVE の向き [度] です。</param>
        /// <param name="legacyNorth">BveShadow.ini の SunNorth [度] です。Legacy のときだけ使います。</param>
        public static double Compute(SunSource source, double north, double trim, double azimuth, double anchorHeading, double legacyNorth)
        {
            if (source == SunSource.Legacy) return legacyNorth + azimuth;
            return (north - anchorHeading) + trim + azimuth;
        }

        /// <summary>
        /// 太陽の向きと設定した光の向き (LightYaw) を、路線の初めの直線から測るかどうかです。偽なら今までの式 (座標系の +Z から測る) です。
        /// legacyMode は SunNorthMode = legacy、site はそのシナリオの場所の値 (無ければ null)、frameHeading は向きを決める座標系
        /// (地面に固定した座標系か、列車のいるブロックの座標) の +Z の BVE の向き [度] (分からなければ NaN) です。
        /// </summary>
        public static bool UsesRouteFrame(bool legacyMode, SunSite site, double frameHeading)
            => !legacyMode && site != null && site.Source != SunSource.Legacy && !double.IsNaN(frameHeading);

        /// <summary>
        /// 設定した光の向き (LightOverride と、直射光の無い路線の LightYaw) [度] を、描画に使う向きに直します。
        /// routeFrame が真なら、路線の初めの直線から測った向きとして、座標系の向き frameHeading を引きます。偽なら今までどおり、そのままです。
        /// </summary>
        public static double OverrideYaw(bool routeFrame, double lightYaw, double frameHeading)
            => routeFrame ? lightYaw - frameHeading : lightYaw;

        /// <summary>
        /// 季節と時刻から求めた太陽の向き [度] です。routeFrame が真なら、距離程 location での真北の向きから測ります (Compute)。
        /// 偽なら今までの式 (legacyNorth + azimuth) そのままです。
        /// </summary>
        public static double SeasonYaw(bool routeFrame, SunSite site, double location, double trim, double azimuth, double frameHeading, double legacyNorth)
            => routeFrame ? Compute(site.Source, site.NorthAt(location), trim, azimuth, frameHeading, legacyNorth) : legacyNorth + azimuth;

        /// <summary>真北の向き north [度] を先に求めてあるときの SeasonYaw です (距離程に沿って変わる北を、ゆっくり追わせた値を渡します)。</summary>
        public static double SeasonYaw(bool routeFrame, SunSource source, double north, double trim, double azimuth, double frameHeading, double legacyNorth)
            => routeFrame ? Compute(source, north, trim, azimuth, frameHeading, legacyNorth) : legacyNorth + azimuth;

        /// <summary>
        /// 距離程に沿って変わる真北の向き (Fit = Local) を、描画が追う速さの上限 [度/秒] です。太陽そのものが空を動く速さ (1 時間に 15 度 = 0.0042 度/秒)
        /// の半分ほどにします。北の向きが急に変わる区間を速く走っても、光の向きが太陽よりずっと速く回って、取っておいた影マップを
        /// 次々に描き直すことが無いようにするためです。25 m/s なら、10 km で 0.8 度までの変化には遅れずに付いていきます。
        /// </summary>
        public const double NorthFollowRate = 0.002;

        /// <summary>
        /// 向き v (地面に固定した座標系、Y が上) を、上から見て時計回り (+Z から +X へ) に degrees [度] だけ回します。
        /// 太陽の向き (yaw) が degrees だけ増えたときの向きになります。高さ (Y) は変えません。メモリを確保しません。
        /// </summary>
        public static System.Numerics.Vector3 RotateYaw(System.Numerics.Vector3 v, double degrees)
        {
            double radians = degrees * (Math.PI / 180);
            float c = (float)Math.Cos(radians);
            float s = (float)Math.Sin(radians);
            return new System.Numerics.Vector3(v.X * c + v.Z * s, v.Y, v.Z * c - v.X * s);
        }

        /// <summary>
        /// 描画に使っている真北の向き followed [度] を、求めた向き target [度] へ、多くても maxStep [度] だけ寄せます。
        /// followed が NaN (まだ追っていない) なら、target をそのまま返します。向きは丸めずに続けて持つので、360 度をまたぐ扱いは要りません。
        /// </summary>
        public static double Follow(double followed, double target, double maxStep)
        {
            if (double.IsNaN(followed) || double.IsNaN(target)) return target;
            double difference = target - followed;
            if (!(maxStep > 0)) return followed;
            if (difference > maxStep) return followed + maxStep;
            if (difference < -maxStep) return followed - maxStep;
            return target;
        }

        /// <summary>
        /// 地面に固定した座標系が取れないフレームで、列車のいるブロックの座標での太陽の向き [度] を返します。
        /// baseHeading は列車のいるブロックの BVE の向き [度] です。Legacy のときは今までの式のままです。
        /// </summary>
        public static double ComputeInBlock(SunSource source, double north, double trim, double azimuth, double baseHeading, double legacyNorth)
            => Compute(source, north, trim, azimuth, baseHeading, legacyNorth);

        /// <summary>
        /// 線路の向き heading [度] (BVE の向き) の方位 [度] (真北から時計回り、0 以上 360 未満) です。scene.txt の「真北から ○ 度」に使います。
        /// </summary>
        public static double BearingOf(double heading, double north, double trim) => SunSite.Wrap360(heading - north - trim);

        /// <summary>方位 [度] を 16 方位の名前 (北、北北東、…) にします。</summary>
        public static string CompassName(double bearing)
        {
            int index = (int)Math.Floor(SunSite.Wrap360(bearing) / 22.5 + 0.5) % 16;
            return Names[index];
        }

        private static readonly string[] Names =
        {
            "北", "北北東", "北東", "東北東", "東", "東南東", "南東", "南南東",
            "南", "南南西", "南西", "西南西", "西", "西北西", "北西", "北北西",
        };
    }
}
