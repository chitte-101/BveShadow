using System;
using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>
    /// 太陽の高さから、昼夜の光の配分を決めます (時刻による変化)。D3D には依存しません。
    ///
    /// 路線の光 (Light.Diffuse / Ambient) は、日中の見え方として作られているとみなし、そこからの倍率を返します。
    /// 直射光は日の出・日の入りで 0 になり、低い太陽ほど暖かい色 (黒体の色温度) になります。
    /// 空の光 (環境光) は日没後もしばらく残り (薄明)、青みを帯びて暗くなります。
    /// 空の絵には、地平線側と天頂側で別の色を掛けます。夕方は地平線が橙に、夜は全体が暗い青になります。
    /// </summary>
    public static class DayLight
    {
        /// <summary>日中 (倍率 1) とみなす太陽の色温度 [K] です。</summary>
        public const float NoonKelvin = 5800f;

        // 太陽の高さ [度] ごとの、直射光の色温度 [K] です。間はミレッドで補間します。
        private static readonly float[] SunElevations = { -2f, 0f, 3f, 8f, 15f, 25f, 40f, 60f };
        private static readonly float[] SunKelvins = { 1800f, 2000f, 2500f, 3300f, 4200f, 5000f, 5600f, 5800f };

        // 太陽の高さ [度] ごとの、空の絵に掛ける色 (地平線側・天頂側) です。間は直線で補間します。
        private static readonly float[] SkyElevations = { -14f, -6f, -1f, 4f, 12f };
        private static readonly Vector3[] HorizonColors =
        {
            new Vector3(0.07f, 0.08f, 0.12f),
            new Vector3(0.35f, 0.25f, 0.35f),
            new Vector3(0.90f, 0.50f, 0.36f),
            new Vector3(1.00f, 0.72f, 0.50f),
            new Vector3(1.00f, 1.00f, 1.00f),
        };
        private static readonly Vector3[] ZenithColors =
        {
            new Vector3(0.03f, 0.04f, 0.08f),
            new Vector3(0.08f, 0.10f, 0.20f),
            new Vector3(0.30f, 0.35f, 0.55f),
            new Vector3(0.80f, 0.82f, 0.95f),
            new Vector3(1.00f, 1.00f, 1.00f),
        };

        /// <summary>夜の環境光 (空の光) の、日中に対する割合です。月明かりと街の明かりの分です。</summary>
        public const float NightAmbient = 0.12f;

        /// <summary>
        /// 直射光 (太陽) の強さの倍率 (0〜1) です。地平線の少し下で 0、高さ 6 度で半分ほど、35 度でほぼ日中と同じです。
        /// </summary>
        public static float SunPower(double elevation)
        {
            float e = (float)elevation;
            // 太陽が低くても、直射光そのものはまだ強いです (水平な面には、面の向きの分だけ弱く当たります)。
            // 弱めすぎると夕方の絵が暗く青くなるので、高さ 6 度より上は 0.72 倍までに留めます。
            return Smooth(-1.5f, 6f, e) * (0.72f + 0.28f * Smooth(6f, 30f, e));
        }

        /// <summary>直射光の色温度 [K] です。</summary>
        public static float SunKelvin(double elevation) => InterpolateKelvin(SunElevations, SunKelvins, (float)elevation);

        /// <summary>
        /// 直射光に掛ける倍率 (赤・緑・青、画面のガンマに合わせた値) です。強さと色温度の両方を含みます。
        /// 日中 (高さ 60 度以上) は 1 です。
        /// </summary>
        public static Vector3 SunGain(double elevation)
        {
            Vector3 color = Relative(SunKelvin(elevation), NoonKelvin);
            return color * SunPower(elevation);
        }

        /// <summary>
        /// 空の光 (環境光) に掛ける倍率です。日没後は薄明のあいだに暗くなり、夜は NightAmbient まで落ちます。
        /// 薄明から夜は青く、夕方は少し赤みを帯びます。日中は 1 です。
        /// </summary>
        public static Vector3 AmbientGain(double elevation)
        {
            float e = (float)elevation;
            float power = NightAmbient + (1 - NightAmbient) * Smooth(-10f, 6f, e);
            // 夕方 (高さ 0〜20 度) は少し暖かく、日没後は青い空の光になります。
            float kelvin = e >= 20 ? 6500f
                : e >= 0 ? ColorTemperature.FromMired(Lerp(ColorTemperature.ToMired(5200f), ColorTemperature.ToMired(6500f), e / 20f))
                : ColorTemperature.FromMired(Lerp(ColorTemperature.ToMired(5200f), ColorTemperature.ToMired(12000f), Smooth(0f, -6f, e)));
            return Relative(kelvin, 6500f) * power;
        }

        /// <summary>空の絵に掛ける色です。horizon は地平線側、zenith は天頂側です。日中はどちらも 1 です。</summary>
        public static void SkyColors(double elevation, out Vector3 horizon, out Vector3 zenith)
        {
            float e = (float)elevation;
            if (e <= SkyElevations[0])
            {
                horizon = HorizonColors[0];
                zenith = ZenithColors[0];
                return;
            }
            for (int i = 1; i < SkyElevations.Length; i++)
            {
                if (e > SkyElevations[i]) continue;
                float t = (e - SkyElevations[i - 1]) / (SkyElevations[i] - SkyElevations[i - 1]);
                horizon = Vector3.Lerp(HorizonColors[i - 1], HorizonColors[i], t);
                zenith = Vector3.Lerp(ZenithColors[i - 1], ZenithColors[i], t);
                return;
            }
            horizon = HorizonColors[HorizonColors.Length - 1];
            zenith = ZenithColors[ZenithColors.Length - 1];
        }

        /// <summary>
        /// 太陽のまわりの空を明るくする強さ (0〜1) です。太陽が地平線の近く (高さ −4〜10 度) にあるときだけ効きます。
        /// </summary>
        public static float SunsetGlow(double elevation)
        {
            float e = (float)elevation;
            return Smooth(-5f, -1f, e) * (1 - Smooth(4f, 12f, e));
        }

        /// <summary>
        /// 運転台 (パネル) の昼の絵の不透明度 (0〜1) です。日没の少し前から暗くなりはじめ、
        /// 高さ −6 度 (市民薄明の終わり) で夜の絵になります。
        /// </summary>
        public static double CabBrightness(double elevation) => Smooth(-6f, 2f, (float)elevation);

        /// <summary>
        /// SunProbe の影マップによる「日が当たっているか」の判定を使える、太陽の高さの下限 [度] です。
        /// 描画側は太陽を 1.5 度より下へは向けない (影が際限なく伸びるため) ので、日没後の影マップは、地平線すれすれの光で描いたものです。
        /// その光は遠くの物にもほとんど遮られ、開けた所でも「地下」と判定してしまいます。2 倍の余裕を見て 3 度にします。
        /// </summary>
        public const double ProbeMinElevation = 3;

        /// <summary>太陽の高さ elevation [度] で、SunProbe の影マップの判定を使えるかどうかです。NaN (季節を選んでいない) なら使えます (今までどおり)。</summary>
        public static bool SunProbeUsable(double elevation) => double.IsNaN(elevation) || elevation >= ProbeMinElevation;

        /// <summary>
        /// 影マップに使う光がこの高さ [度] より低いときは、SunProbe の影マップの判定だけでは地下とみなしません (上から見た覆いも要ります)。
        /// 低い光は線路脇の建物や遠くの物にも遮られ (高さ 6 度で、物の高さの約 10 倍の長さの影)、開けた所でも、判定に使う 8 点が
        /// どれも日陰になります。測定道具の場面では 6 度と 3 度で開けた所を地下と判定し、10 度では判定しませんでした。6 度の 2 倍の余裕を見て 12 度にします。
        /// 時刻による変化を使わない路線の光 (Light.Direction) が低い路線にも、時刻による変化の朝夕にも当てはめます。
        /// </summary>
        public const double LowSunElevation = 12;

        /// <summary>
        /// 光が低いときに、影マップの判定を使うのに要る、上から見た覆いの割合です。覆いを調べる 16 点 (運転台の上と左右、前 72 m まで、後ろ 48 m まで) の半分です。
        /// トンネルに入るときは、運転台が入口に着くころに届き、出るときは運転台が出口に着くころに下回ります。跨線橋や駅の短い屋根では届きません。
        /// </summary>
        public const float LowSunCover = 0.5f;

        /// <summary>
        /// 影マップに使う光の高さ lightElevation [度] で、SunProbe が影マップの判定を使うのに要る、上から見た覆いの割合です。
        /// 光が <see cref="LowSunElevation"/> 以上か、高さが分からなければ 0 (覆いを見ません。今までどおり) です。
        /// </summary>
        public static float SunProbeCoverNeeded(double lightElevation) => lightElevation < LowSunElevation ? LowSunCover : 0f;

        /// <summary>
        /// 上と同じですが、このフレームで上から見た覆いの割合が出るとき (地図があり、地図の中の点が coverTaps 個で、minTaps 個以上) だけ覆いを見ます。
        /// 覆いが分からないフレーム (地面に固定した座標系が取れない、カメラが線路から離れていて点が足りない、地図をまだ描いていない) は 0 を返し、
        /// 影マップの判定だけで決めます (今までどおり)。覆いが分からないのに地上とみなすと、低い光のトンネルを地下と判定する手がかりが無くなるためです。
        /// </summary>
        public static float SunProbeCoverNeeded(double lightElevation, bool coverMap, int coverTaps, int minTaps)
            => coverMap && coverTaps >= minTaps ? SunProbeCoverNeeded(lightElevation) : 0f;

        /// <summary>光の進む向き (長さ 1、上が +Y) の Y 成分 travelY から、光の高さ [度] を求めます。真上から差す光は 90 度、水平な光は 0 度です。</summary>
        public static double ElevationOf(float travelY) => Math.Asin(Math.Max(-1.0, Math.Min(1.0, -travelY))) * 180 / Math.PI;

        /// <summary>昼夜の変化で、何も変えない (日中の) 太陽の高さかどうかです。</summary>
        public static bool IsFullDay(double elevation) => elevation >= 60;

        /// <summary>色温度 kelvin の光の色を、reference の光に対する倍率 (輝度で正規化し、画面のガンマに合わせた値) にします。</summary>
        private static Vector3 Relative(float kelvin, float reference)
        {
            Vector3 ratio = ColorTemperature.LightRgb(kelvin) / ColorTemperature.LightRgb(reference);
            ratio /= Math.Max(0.2126f * ratio.X + 0.7152f * ratio.Y + 0.0722f * ratio.Z, 1e-4f);
            ratio = Vector3.Max(ratio, new Vector3(0.02f));
            return new Vector3((float)Math.Pow(ratio.X, 1 / 2.2), (float)Math.Pow(ratio.Y, 1 / 2.2), (float)Math.Pow(ratio.Z, 1 / 2.2));
        }

        private static float InterpolateKelvin(float[] elevations, float[] kelvins, float e)
        {
            if (e <= elevations[0]) return kelvins[0];
            for (int i = 1; i < elevations.Length; i++)
            {
                if (e > elevations[i]) continue;
                float t = (e - elevations[i - 1]) / (elevations[i] - elevations[i - 1]);
                return ColorTemperature.FromMired(Lerp(ColorTemperature.ToMired(kelvins[i - 1]), ColorTemperature.ToMired(kelvins[i]), t));
            }
            return kelvins[kelvins.Length - 1];
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Max(0, Math.Min(1, t));

        private static float Smooth(float edge0, float edge1, float x)
        {
            float t = Math.Max(0, Math.Min(1, (x - edge0) / (edge1 - edge0)));
            return t * t * (3 - 2 * t);
        }
    }
}
