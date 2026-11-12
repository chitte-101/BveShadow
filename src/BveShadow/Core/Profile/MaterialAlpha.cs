using System;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// ChangeAlpha の値を求めるための、フレームごとの入力です (仕様 7.5.1)。フレームの描き始めに 1 回埋めます。
    /// </summary>
    public struct AlphaInputs
    {
        /// <summary>
        /// sin(太陽の高さ) (−1〜1) です。季節 (SunSeason) を選んでいればその太陽、選んでいなければシナリオの時刻と
        /// 春分・秋分の太陽 (SunLatitude) で求めます。太陽の高さが分からないときは NaN で、昼とみなします。
        /// </summary>
        public float SunSin;

        /// <summary>路線の光の暗さで決めた夜の度合い (0〜1) です。BVE の光が ini の NightThreshold より暗いと 0 より大きくなります。</summary>
        public float NightFactor;

        /// <summary>地下の度合い U (0〜1) です。SunProbe の判定に、区間の Underground (K、C) を重ねたものです。</summary>
        public float Underground;
    }

    /// <summary>
    /// 1 つの材質に当てる ChangeAlpha (層を合わせたあとの値) です。シナリオの読み込み時に作り、描画中は値を求めるだけです (確保しません)。
    /// </summary>
    public sealed class AlphaRule
    {
        public AlphaRule(AlphaKind kind, float value, float nightThreshold)
        {
            Kind = kind;
            Value = value;
            NightThreshold = nightThreshold;
        }

        public AlphaKind Kind { get; }

        /// <summary>Kind が Constant のときのアルファ (0〜1) です。</summary>
        public float Value { get; }

        /// <summary>DayAlpha と NightAlpha の境 (sin(太陽の高さ)) です。</summary>
        public float NightThreshold { get; }

        /// <summary>このフレームのアルファ (0〜1) です。</summary>
        public float Evaluate(in AlphaInputs inputs) => MaterialAlpha.Evaluate(Kind, Value, NightThreshold, inputs);

        /// <summary>値の比べ方です (共有モデルのキーの間の食い違いを見つけるため)。</summary>
        internal bool SameAs(AlphaRule other)
            => other != null && Kind == other.Kind && Value == other.Value && NightThreshold == other.NightThreshold;

        public override string ToString()
        {
            if (Kind == AlphaKind.Constant) return ProfileText.FormatNumber(Value);
            if (Kind == AlphaKind.DayAlpha || Kind == AlphaKind.NightAlpha)
                return NightThreshold == MaterialAlpha.DefaultNightThreshold ? Kind.ToString() : $"{Kind} (NightThreshold {ProfileText.FormatNumber(NightThreshold)})";
            return Kind.ToString();
        }
    }

    /// <summary>
    /// ChangeAlpha の値の計算です (仕様 7.5.1)。RailSim II の環境プラグイン (CEnvPlugin) と同じく、
    /// 昼の度合い DayAlpha = clamp((sin(太陽の高さ) − NightThreshold) × 10, 0, 1)、NightAlpha = 1 − DayAlpha です。
    /// BveShadow では、路線の光が暗い所 (夜の路線の光) も夜とみなし、NightAlpha = max(RailSim の値, 夜の度合い) とします。
    /// DarkAlpha と TunnelAlpha は BveShadow 独自で、地下の度合い U を使います。
    /// </summary>
    public static class MaterialAlpha
    {
        /// <summary>RailSim の NightThreshold の既定です (太陽が地平線より下で夜)。</summary>
        public const float DefaultNightThreshold = 0f;

        /// <summary>これより小さいアルファの変化は、8 ビットの色では見分けられないので書きません。</summary>
        public const float WriteStep = 1f / 255f;

        /// <summary>RailSim と同じ昼の度合いです。太陽の高さが分からなければ (NaN) 昼 (1) です。</summary>
        public static float RailSimDay(float sunSin, float nightThreshold)
        {
            if (float.IsNaN(sunSin)) return 1f;
            return Saturate((sunSin - nightThreshold) * 10f);
        }

        /// <summary>夜の度合い (NightAlpha) です。RailSim の値と、路線の光の暗さによる夜の度合いの大きい方です。</summary>
        public static float Night(in AlphaInputs inputs, float nightThreshold)
            => Math.Max(1f - RailSimDay(inputs.SunSin, nightThreshold), Saturate(inputs.NightFactor));

        /// <summary>昼の度合い (DayAlpha) です。RailSim と同じく 1 − NightAlpha です。</summary>
        public static float Day(in AlphaInputs inputs, float nightThreshold) => 1f - Night(inputs, nightThreshold);

        /// <summary>夜か、トンネル・地下の中で 1 になる値 (DarkAlpha) です。</summary>
        public static float Dark(in AlphaInputs inputs, float nightThreshold) => Math.Max(Night(inputs, nightThreshold), Saturate(inputs.Underground));

        /// <summary>トンネル・地下の中でだけ 1 になる値 (TunnelAlpha) です。</summary>
        public static float Tunnel(in AlphaInputs inputs) => Saturate(inputs.Underground);

        public static float Evaluate(AlphaKind kind, float value, float nightThreshold, in AlphaInputs inputs)
        {
            switch (kind)
            {
                case AlphaKind.DayAlpha: return Day(inputs, nightThreshold);
                case AlphaKind.NightAlpha: return Night(inputs, nightThreshold);
                case AlphaKind.DarkAlpha: return Dark(inputs, nightThreshold);
                case AlphaKind.TunnelAlpha: return Tunnel(inputs);
                default: return Saturate(value);
            }
        }

        /// <summary>
        /// 地下の度合い U です。above は SunProbe の判定を smoothstep(0.1, 0.6, …) で地上らしさにしたもの、
        /// k と c は区間で重ねた Underground の値 (ZoneState.SunlitK、SunlitC。区間の外は 1 と 0) です。U = 1 − saturate(above × k + c)。
        /// </summary>
        public static float Underground(float above, float k, float c) => 1f - Saturate(above * k + c);

        /// <summary>
        /// sin(太陽の高さ) です。solarHours は太陽の時刻 [時] (時計に経度の差を足したもの)、declination は赤緯 [度] (春分・秋分は 0)、latitude は緯度 [度] です。
        /// </summary>
        public static float SunSin(double solarHours, double declination, double latitude)
        {
            if (double.IsNaN(solarHours)) return float.NaN;
            SunPath.Compute(solarHours, declination, latitude, out double elevation, out _);
            return (float)Math.Sin(elevation * Math.PI / 180);
        }

        /// <summary>
        /// 時計の時刻と設定の値から求めた sin(太陽の高さ) です。clockHours は時計の時刻 [時] (分からなければ NaN)、
        /// seasonDeclination は季節の赤緯 [度] (北半球での値。季節を選んでいなければ NaN で、春分・秋分の 0 度を使います)、
        /// latitude と longitude は場所 [度]、meridian は標準時の基準の経度 [度] です。
        /// 南半球ではその場所の季節に直し、経度の差は日付変更線をまたいで直します。描画側 (季節の太陽) と同じ式です。
        /// </summary>
        public static float SunSin(double clockHours, double seasonDeclination, double latitude, double longitude, double meridian)
            => SunSin(clockHours, seasonDeclination, latitude, longitude, meridian, false);

        /// <summary>
        /// SunSin と同じですが、legacyMode (SunNorthMode = legacy) のときは、南半球でも季節を直しません (今までどおりの赤緯です)。
        /// </summary>
        public static float SunSin(double clockHours, double seasonDeclination, double latitude, double longitude, double meridian, bool legacyMode)
        {
            if (double.IsNaN(clockHours)) return float.NaN;
            double declination = double.IsNaN(seasonDeclination) ? 0 : Sun.SunSeasonMath.Declination(seasonDeclination, latitude, legacyMode);
            return SunSin(SunPath.SolarHours(clockHours, longitude, meridian), declination, latitude);
        }

        /// <summary>
        /// いま書いてあるアルファ written を target に書き換えるかどうかです。差が 1/255 より小さければ書きません。
        /// ただし 0 と 1 には必ず合わせます (わずかに残った値で、隠したはずの面がうっすら見えないように)。まだ書いていなければ (NaN) 書きます。
        /// </summary>
        public static bool ShouldWrite(float written, float target)
        {
            if (float.IsNaN(written)) return true;
            // ちょうど 1/255 の差も書くよう、float の丸めの分だけ緩めて比べます。
            if (Math.Abs(target - written) >= WriteStep * 0.999f) return true;
            return (target <= 0f || target >= 1f) && target != written;
        }

        /// <summary>
        /// 1 つの材質のこのフレームのアルファを求め、書くべきなら written を書き換えて真を返します (確保しません)。
        /// crossed には、影を落とすかどうかの境 (threshold) をまたいだかどうかを返します (取っておいた影を描き直すため)。
        /// </summary>
        public static bool Step(AlphaRule rule, in AlphaInputs inputs, float threshold, ref float written, out bool crossed)
        {
            crossed = false;
            if (rule is null) return false;
            float target = rule.Evaluate(inputs);
            if (!ShouldWrite(written, target)) return false;
            crossed = float.IsNaN(written) || (written < threshold) != (target < threshold);
            written = target;
            return true;
        }

        private static float Saturate(float value)
        {
            if (float.IsNaN(value)) return 0f;
            return value < 0 ? 0 : value > 1 ? 1 : value;
        }
    }
}
