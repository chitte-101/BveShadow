using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>
    /// 天候 (Weather) が掛けた倍率とずれです。ShadowSettings.ApplyWeather が埋めます。
    /// 地下 (路線の指定の Underground) では、地下の度合いの分だけこれを 1 (ずれは 0) へ戻して、天候の分を外します。
    /// 地下の駅が曇りの日だけ暗く灰色になるのを防ぐためです。
    ///
    /// 倍率は、範囲に収めた後に実際に掛かった値 (収めた後の値 ÷ 前の値) です。前の値で割れば、天候を当てる前の値に戻ります。
    /// 前の値が 0 だったときは、名目の倍率を入れます。
    /// ApplyWeather が作ったあとは書き換えません (CopyFrom では同じものを指すように写します)。
    /// </summary>
    public sealed class WeatherEffect
    {
        /// <summary>天候が何も変えないとき (route) の値です。</summary>
        public static readonly WeatherEffect None = new WeatherEffect(WeatherKind.Route);

        public WeatherEffect(WeatherKind kind)
        {
            Kind = kind;
        }

        /// <summary>天候です。</summary>
        public WeatherKind Kind { get; }

        /// <summary>BVE の直射光 (Light.Diffuse) に掛ける倍率 (赤・緑・青) です。</summary>
        public Vector3 DiffuseGain { get; internal set; } = Vector3.One;

        /// <summary>BVE の空の光 (Light.Ambient) に掛ける倍率 (赤・緑・青) です。</summary>
        public Vector3 AmbientGain { get; internal set; } = Vector3.One;

        /// <summary>光の向きを真上へ寄せる割合です (0〜1)。</summary>
        public float LightTilt { get; internal set; }

        /// <summary>画面の色温度 (Temperature) をずらしたミレッドです。晴天で −5、曇天で +11 ほどです。</summary>
        public float MiredShift { get; internal set; }

        /// <summary>AO の濃さ (AmbientOcclusion) に掛けた倍率です。</summary>
        public float AoGain { get; internal set; } = 1f;

        /// <summary>画面の彩度 (Saturation) に掛けた倍率です。</summary>
        public float SaturationGain { get; internal set; } = 1f;

        /// <summary>画面のコントラスト (Contrast) に掛けた倍率です。</summary>
        public float ContrastGain { get; internal set; } = 1f;

        /// <summary>光のにじみ (Bloom) に掛けた倍率です。</summary>
        public float BloomGain { get; internal set; } = 1f;

        /// <summary>太陽の影の濃さ (Strength) に掛けた倍率です。</summary>
        public float StrengthGain { get; internal set; } = 1f;

        /// <summary>影のぼかし (Softness) に足した段数です。</summary>
        public float SoftnessShift { get; internal set; }

        /// <summary>影の暗さ (Darkness) に掛けた倍率です。</summary>
        public float DarknessGain { get; internal set; } = 1f;

        /// <summary>光源に背を向けた面の暗さ (AmbientDarkness) に掛けた倍率です。</summary>
        public float AmbientDarknessGain { get; internal set; } = 1f;

        /// <summary>影の色味 (ShadowTint) に掛けた倍率です。</summary>
        public float ShadowTintGain { get; internal set; } = 1f;

        /// <summary>太陽の方を向いたときの白み (Whiteout) に掛けた倍率です。</summary>
        public float WhiteoutGain { get; internal set; } = 1f;

        /// <summary>太陽本体の明るさ (SunDisc) に掛けた倍率です。</summary>
        public float SunDiscGain { get; internal set; } = 1f;

        /// <summary>光芒の明るさ (StarIntensity) に掛けた倍率です。</summary>
        public float StarIntensityGain { get; internal set; } = 1f;

        /// <summary>レンズのゴースト (LensFlare) に掛けた倍率です。</summary>
        public float LensFlareGain { get; internal set; } = 1f;

        /// <summary>まぶしさのちらつき (Twinkle) に掛けた倍率です。曇天では 0 にするので、外せません。</summary>
        public float TwinkleGain { get; internal set; } = 1f;

        /// <summary>
        /// 天候の倍率を、地下の度合い (0〜1) の分だけ 1 へ戻した倍率を、今の値に掛ける形で返します。
        /// 地下の度合いが 1 なら 1 ÷ gain (天候を当てる前の値に戻る)、0 なら 1 (今のまま) です。
        /// gain が 0 に近いときは戻せないので 1 を返します。
        /// </summary>
        public static float Undo(float gain, float underground)
        {
            if (gain < 1e-4f) return 1f;
            float u = underground < 0 ? 0 : underground > 1 ? 1 : underground;
            return (1 + (gain - 1) * (1 - u)) / gain;
        }
    }
}
