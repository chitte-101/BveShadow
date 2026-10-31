using System;
using System.Numerics;

namespace BveShadow.Core.Profile
{
    /// <summary>BVE の光源 0 番の色 (直射光と空の光) です。D3D の Light の Diffuse・Ambient の赤・緑・青だけを持ちます。</summary>
    public struct LightColors
    {
        public LightColors(Vector3 diffuse, Vector3 ambient)
        {
            Diffuse = diffuse;
            Ambient = ambient;
        }

        /// <summary>直射光 (Light.Diffuse) です。</summary>
        public Vector3 Diffuse;

        /// <summary>空の光 (Light.Ambient) です。</summary>
        public Vector3 Ambient;

        public override string ToString() => $"Diffuse {Diffuse}, Ambient {Ambient}";
    }

    /// <summary>
    /// ブロックの光を作るときの、フレームごとに決まる値です。設定 (ini) と、時刻・天候の倍率を、フレームの描き始めに 1 回だけ詰めます。
    /// </summary>
    public struct BlockLightParams
    {
        /// <summary>時刻による直射光と空の光の倍率です (DayLight.SunGain・AmbientGain)。時刻による変化を使わないときは 1 です。</summary>
        public Vector3 TimeDiffuseGain, TimeAmbientGain;

        /// <summary>天候の直射光と空の光の倍率です (WeatherEffect.DiffuseGain・AmbientGain)。</summary>
        public Vector3 WeatherDiffuseGain, WeatherAmbientGain;

        /// <summary>
        /// 天候の倍率も地下の度合いの分だけ 1 へ戻すかどうかです (仕様 6.7 の 14)。利用者が天候を選んだとき (Weather が route でないとき) は、
        /// 路線の指定の有無によらず真にします (<see cref="FromSettings"/>)。地下では天候の光は届かないので、路線の光に戻します。
        /// 半蔵門線 (路線の指定なし) のトンネルで、Weather = clear のときだけ画面が素の BVE の半分ほどに暗くなっていたのを直すためです。
        /// 偽なら天候の倍率を地下でもそのまま掛けます (試験で以前の動きと比べるために残しています)。
        /// </summary>
        public bool UndoWeatherUnderground;

        /// <summary>
        /// 直射光の無い路線 (FlatLightSun) で、地上の環境光の一部を太陽の直射光に回すかどうかです。
        /// 偽なら回しません (FlatLightSun = off、または雨や雪のマップで天候を路線に任せているとき)。
        /// </summary>
        public bool FlatSun;

        /// <summary>
        /// 直射光の無い路線で、環境光から太陽の直射光に回す割合です (ini の FlatLightSunShare)。
        /// 回す割合はブロックの地下の度合いの分だけ減らします (地下では路線の一様な光のままです)。
        /// </summary>
        public float FlatSunShare;

        /// <summary>ini の TunnelLighting による暗さです。dark なら 1、route なら 0、auto (区間の値に従う) なら NaN です。</summary>
        public float IniDark;

        /// <summary>ini の TunnelAmbient です。auto (区間の値か 0.35 に従う) なら NaN です。</summary>
        public float IniTunnelAmbient;

        /// <summary>ini の TunnelStations です。真なら駅らしさの分だけ暗くしません。</summary>
        public bool TunnelStations;

        /// <summary>
        /// 局所光が描けないかどうかです (LocalLights = false、深度が取れない画面)。真で、暗さが路線の指定から来たときは、
        /// TunnelAmbient を 0.5 以上にします (仕様 6.5。前照灯もトンネル灯も無い真っ暗な画面にしないため)。
        /// </summary>
        public bool LocalLightsUnavailable;

        /// <summary>作者の明るさの補正の効き (ini の RouteLight、0〜1) です。FlatLight に掛けます。</summary>
        public float RouteLight;

        /// <summary>作者の色の補正の効き (ini の RouteWhiteBalance、0〜1) です。Light の WhiteBalance に掛けます。</summary>
        public float RouteWhiteBalance;

        /// <summary>区間の外の色温度のミレッドと Tint です (ini の RouteTemperature・RouteTint。ZoneOverlay.BaseMired・BaseTint)。</summary>
        public float BaseMired, BaseTint;

        /// <summary>何も変えない値です (時刻と天候の倍率 1、ini は route、TunnelAmbient は auto、TunnelStations は真)。</summary>
        public static BlockLightParams Neutral => new BlockLightParams
        {
            TimeDiffuseGain = Vector3.One,
            TimeAmbientGain = Vector3.One,
            WeatherDiffuseGain = Vector3.One,
            WeatherAmbientGain = Vector3.One,
            IniDark = 0,
            IniTunnelAmbient = float.NaN,
            TunnelStations = true,
            RouteLight = 1,
            RouteWhiteBalance = 1,
            BaseMired = ColorTemperature.ToMired(ColorTemperature.Neutral),
            BaseTint = 0,
        };

        /// <summary>
        /// 設定 (ini と運転中の切り替え) から詰めます。時刻の倍率 (TimeDiffuseGain・TimeAmbientGain) は 1、局所光は描ける (LocalLightsUnavailable は偽) としておくので、
        /// 呼ぶ側がフレームごとに埋めます。区間の外の色は ini の RouteTemperature・RouteTint です (区間の表があれば、その値に置き換えます)。
        /// routeRainy は、読み込んだマップが雨や雪のマップかどうかです (天候を路線に任せているときは、直射光の無い路線に太陽を足しません)。
        /// </summary>
        public static BlockLightParams FromSettings(ShadowSettings settings, bool routeRainy)
        {
            BlockLightParams p = Neutral;
            p.WeatherDiffuseGain = settings.WeatherDiffuseGain;
            p.WeatherAmbientGain = settings.WeatherAmbientGain;
            // 天候は地下では外します。路線の指定が無いときも同じです (Weather = route なら倍率は 1 なので、素の BVE のままです)。
            p.UndoWeatherUnderground = settings.Weather != WeatherKind.Route;
            p.IniDark = IniDarkness(settings.TunnelLighting);
            p.IniTunnelAmbient = settings.TunnelAmbient;
            p.TunnelStations = settings.TunnelStations;
            p.RouteLight = Saturate(settings.RouteLight);
            p.RouteWhiteBalance = Saturate(settings.RouteWhiteBalance);
            p.BaseMired = ColorTemperature.ToMired(settings.RouteTemperature);
            p.BaseTint = settings.RouteTint;
            p.FlatSun = settings.FlatLightSun != "off" && !(routeRainy && settings.Weather == WeatherKind.Route);
            p.FlatSunShare = settings.FlatLightSunShare;
            return p;
        }

        /// <summary>ini の TunnelLighting による暗さです。dark なら 1、route なら 0、auto (区間の値に従う) なら NaN です。</summary>
        public static float IniDarkness(string tunnelLighting)
        {
            switch (tunnelLighting)
            {
                case "dark": return 1f;
                case "route": return 0f;
                default: return float.NaN;
            }
        }

        private static float Saturate(float x) => x < 0 ? 0 : x > 1 ? 1 : x;
    }

    /// <summary>
    /// ブロックごとの BVE の光を求めます (仕様 6.7 の 13〜14)。D3D に依存しない純粋な計算で、確保しません。
    /// 光の向きはここでは変えません (自列車の値で全部のブロックに同じ決め方をします。仕様 6.7 の 15)。
    /// </summary>
    public static class BlockLight
    {
        /// <summary>これより自列車に近いブロックでは、宣言の無い所も SunProbe の判定を使います [m] (仕様 6.7 の 13)。</summary>
        public const double NearTrainDistance = 50;

        /// <summary>これより小さい暗さは 0 とみなします (今の OnMapLightApplied と同じ)。</summary>
        public const float MinDim = 0.001f;

        /// <summary>局所光が描けないときに、路線の指定による暗いトンネルに残す空の光の最小です。</summary>
        public const float MinTunnelAmbientWithoutLocalLights = 0.5f;

        /// <summary>Light の WhiteBalance の倍率の、1 色あたりの上限です。</summary>
        public const float MaxBalanceGain = 2.5f;

        /// <summary>緑〜マゼンタ (Tint) を 1 動かしたときに、緑を弱める割合です (ColorTemperature の画面の補正と同じ値)。</summary>
        private const float TintStrength = 0.08f;

        private static readonly Vector3 NeutralLight = ColorTemperature.LightRgb(ColorTemperature.Neutral);

        /// <summary>
        /// ブロックの光を求めます。bve は BVE が設定した光、s はそのブロックの距離程の区間の値、probeAbove は自列車の
        /// 地上らしさの判定 smoothstep(0.1, 0.6, SunProbe)、nearTrain はブロックが自列車から 50 m 以内かどうか、
        /// anyUndergroundZone は路線の指定に Underground = yes の Zone があるかどうかです。
        /// undimmed は直射光の無い路線の太陽と、時刻と天候の倍率までを当てた「弱める前の光」(信号を描く間に戻す光)、applied は実際に当てる光です。
        /// </summary>
        public static void Compute(in LightColors bve, in BlockLightSample s, float probeAbove, bool nearTrain, bool anyUndergroundZone,
            in BlockLightParams p, out LightColors undimmed, out LightColors applied)
        {
            Compute(in bve, in s, probeAbove, nearTrain, anyUndergroundZone, in p, out undimmed, out applied, out float dim, out float flat);
        }

        /// <summary>ブロックの光を求め、暗さ (dim) と向きの無い光の割合 (flat) も返します (調査の出力に使います)。</summary>
        public static void Compute(in LightColors bve, in BlockLightSample s, float probeAbove, bool nearTrain, bool anyUndergroundZone,
            in BlockLightParams p, out LightColors undimmed, out LightColors applied, out float dim, out float flat)
        {
            // 地上らしさ: SunProbe は自列車の 1 点にしかないので、Underground の Zone がある路線では、
            // 自列車から遠いブロックの判定を地上 (1) とみなします。宣言の無い所では K = 1、C = 0 なので地上になり、
            // 区間のぼかしの中では K の分だけ混ざるので、境で段になりません。
            float probe = anyUndergroundZone && !nearTrain ? 1f : Saturate(probeAbove);
            float underground = 1 - s.Above(probe);
            float sky = 1 - underground;

            Vector3 diffuse = bve.Diffuse;
            Vector3 ambient = bve.Ambient;

            // 直射光の無い路線です (FlatLightSun)。地上 (日の差す所) では、環境光の一部を太陽の直射光に回します。
            // BVE は頂点ごとの明るさを 1 で頭打ちするので、環境光は割合 × 0.6 だけ減らし、直射光を割合ぶん足します。
            // 日なたは今までとほぼ同じ明るさのまま、太陽に背を向けた面と影の中だけが (割合 × 0.6) 暗くなります。
            // 回す割合は、そのブロックの地下の度合いの分だけ減らします (地下では路線の一様な光のままです)。
            if (p.FlatSun && IsFlatRoute(in bve))
            {
                float share = p.FlatSunShare * (1 - underground);
                diffuse = ambient * new Vector3(share);
                ambient = ambient * new Vector3(1 - 0.6f * share);
            }

            // 時刻と天候による倍率は、地下の度合いの分だけ 1 へ戻します。掛ける順は今の OnMapLightApplied と同じ (時刻 → 天候) です。
            diffuse *= Vector3.Lerp(Vector3.One, p.TimeDiffuseGain, sky);
            ambient *= Vector3.Lerp(Vector3.One, p.TimeAmbientGain, sky);
            if (p.UndoWeatherUnderground)
            {
                diffuse *= TowardOne(p.WeatherDiffuseGain, sky);
                ambient *= TowardOne(p.WeatherAmbientGain, sky);
            }
            else
            {
                diffuse *= p.WeatherDiffuseGain;
                ambient *= p.WeatherAmbientGain;
            }
            undimmed = new LightColors(diffuse, ambient);

            // 暗さ: dim = U × D × (TunnelStations ? 1 − S : 1)。D は ini が dark なら 1、route なら 0、auto なら区間の値です。
            bool routeDark = float.IsNaN(p.IniDark);
            float dark = routeDark ? Saturate(s.Dark) : Saturate(p.IniDark);
            float station = p.TunnelStations ? s.Station() : 0f;
            dim = underground * dark * (1 - station);
            if (dim > MinDim)
            {
                float tunnelAmbient = TunnelAmbient(in s, in p, routeDark);
                diffuse *= 1 - dim;
                ambient *= 1 - dim * (1 - tunnelAmbient);
            }
            else
            {
                dim = 0;
            }

            // 向きの無い光: 直射光の k を空の光へ移します (蛍光灯で照らしたような光)。
            flat = Saturate(s.FlatLight) * Saturate(p.RouteLight);
            if (flat > 0)
            {
                ambient += diffuse * flat;
                diffuse *= 1 - flat;
            }

            // Light の WhiteBalance: 光の色に補正の倍率を掛けます。
            if (s.HasLightWb && p.RouteWhiteBalance > 0)
            {
                float mired = p.RouteWhiteBalance * (s.LightMired - p.BaseMired);
                float tint = p.RouteWhiteBalance * (s.LightTint - p.BaseTint);
                if (Math.Abs(mired) >= BalanceCache.MiredStep || Math.Abs(tint) >= BalanceCache.TintStep)
                {
                    Vector3 gain = BalanceGain(ColorTemperature.FromMired(ColorTemperature.ToMired(ColorTemperature.Neutral) + mired), tint);
                    diffuse *= gain;
                    ambient *= gain;
                }
            }

            applied = new LightColors(diffuse, ambient);
        }

        /// <summary>
        /// 直射光の無い路線の光かどうかです。BVE が設定したままの光で、直射光がほぼ 0 で、環境光が十分に明るいときです
        /// (今の OnMapLightApplied と同じ判定です)。
        /// </summary>
        public static bool IsFlatRoute(in LightColors bve) => Luminance(bve.Diffuse) < 0.02f && Luminance(bve.Ambient) > 0.2f;

        /// <summary>
        /// 倍率を、地上らしさ sky の分だけ掛ける形にします (sky = 1 で倍率そのもの、0 で 1)。
        /// 地上では倍率そのものを返すので、天候を外す前と値が 1 ビットも変わりません。
        /// </summary>
        private static Vector3 TowardOne(Vector3 gain, float sky)
        {
            if (sky >= 1) return gain;
            if (sky <= 0) return Vector3.One;
            return Vector3.Lerp(Vector3.One, gain, sky);
        }

        /// <summary>
        /// 暗くしたトンネルに残す空の光の割合です。ini に値があればそれ、無ければ区間の値、区間も無ければ 0.35 です。
        /// 局所光が描けず、暗さが路線の指定から来たときは 0.5 以上にします。
        /// </summary>
        public static float TunnelAmbient(in BlockLightSample s, in BlockLightParams p, bool routeDark)
        {
            if (!float.IsNaN(p.IniTunnelAmbient)) return Saturate(p.IniTunnelAmbient);
            float value = float.IsNaN(s.TunnelAmbient) ? ShadowSettings.DefaultTunnelAmbient : Saturate(s.TunnelAmbient);
            if (routeDark && p.LocalLightsUnavailable) value = Math.Max(value, MinTunnelAmbientWithoutLocalLights);
            return value;
        }

        /// <summary>
        /// Light の WhiteBalance の倍率 (赤・緑・青) です。その色温度の光で照らされた白を白に戻す向きで、6500 K・Tint 0 で 1 です。
        /// 灰色の明るさを保つようにそろえ、1 色あたり 2.5 倍までにします。BVE は頂点ごとに明るさを 1 で頭打ちにするので、
        /// テクスチャに無い色は足せません。画面の補正 (ColorTemperature.Matrix) と違ってチャンネルごとの倍率ですが、確保しません。
        /// </summary>
        public static Vector3 BalanceGain(float kelvin, float tint)
        {
            Vector3 light = ColorTemperature.LightRgb(kelvin);
            var gain = new Vector3(NeutralLight.X / light.X, NeutralLight.Y / light.Y, NeutralLight.Z / light.Z);
            gain.Y *= 1 - TintStrength * Math.Max(-1f, Math.Min(1f, tint));
            float luminance = Luminance(gain);
            if (luminance > 1e-4f) gain /= luminance;
            gain = Vector3.Max(gain, Vector3.Zero);

            // 上限で削った色の分だけ、ほかの色を強めて灰色の明るさを 1 に戻します (強めた色も上限までにします)。
            for (int pass = 0; pass < 2; pass++)
            {
                Vector3 capped = Vector3.Min(gain, new Vector3(MaxBalanceGain));
                float lost = 1 - Luminance(capped);
                if (lost <= 1e-6f) return capped;
                float free = (capped.X < MaxBalanceGain ? 0.2126f * capped.X : 0)
                    + (capped.Y < MaxBalanceGain ? 0.7152f * capped.Y : 0)
                    + (capped.Z < MaxBalanceGain ? 0.0722f * capped.Z : 0);
                if (free <= 1e-6f) return capped;
                float scale = 1 + lost / free;
                gain = new Vector3(
                    capped.X < MaxBalanceGain ? capped.X * scale : capped.X,
                    capped.Y < MaxBalanceGain ? capped.Y * scale : capped.Y,
                    capped.Z < MaxBalanceGain ? capped.Z * scale : capped.Z);
            }
            return Vector3.Min(gain, new Vector3(MaxBalanceGain));
        }

        private static float Luminance(Vector3 color) => 0.2126f * color.X + 0.7152f * color.Y + 0.0722f * color.Z;

        private static float Saturate(float x) => x < 0 ? 0 : x > 1 ? 1 : x;
    }
}
