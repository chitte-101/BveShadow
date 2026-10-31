using System;

namespace BveShadow.Core
{
    /// <summary>運転台 (パネル) の明暗を、運転台にかかる影に合わせるかどうかです (CabShadow)。</summary>
    public enum CabShadowMode
    {
        /// <summary>路線のまま (route) です。影では変えません。</summary>
        Route,

        /// <summary>影に連動 (shadow) します。昼の地上で運転台が日陰に入ると、昼の絵の上限を下げます。</summary>
        Shadow,

        /// <summary>
        /// 路線を優先 (routefirst) します。影に連動しますが、路線が CabIlluminance で既定 (1) と違う明るさを書いた所では、路線の値のままにします。
        /// </summary>
        RouteFirst,
    }

    /// <summary>
    /// 運転台にかかる影 (ビルの陰、木漏れ日) で、運転台の昼の絵の不透明度 (VehiclePanel.Brightness) の上限を下げる計算です。
    /// D3D に依存せず、確保しません。
    ///
    /// 運転台の日なたの割合 (SunProbe の b、運転台の目の少し上で影マップを 9 か所引いた割合) から、
    /// 影の重み w = (1 − 日なた) × 昼の度合い × 地上らしさ × 影の見え方 を作り、上限に lerp(1, CabShadowDim, w) を掛けます。
    /// 夜と地下では重みが 0 なので変えません。
    /// </summary>
    public static class CabShade
    {
        /// <summary>CabShadow の値の名前です (設定ファイルに書く値)。</summary>
        public static string ModeName(CabShadowMode mode)
            => mode == CabShadowMode.Route ? "route" : mode == CabShadowMode.RouteFirst ? "routefirst" : "shadow";

        /// <summary><see cref="ModeName"/> の逆です。分からない名前なら偽を返します。</summary>
        public static bool TryParseMode(string name, out CabShadowMode mode)
        {
            switch ((name ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "route":
                    mode = CabShadowMode.Route;
                    return true;
                case "shadow":
                    mode = CabShadowMode.Shadow;
                    return true;
                case "routefirst":
                    mode = CabShadowMode.RouteFirst;
                    return true;
                default:
                    mode = CabShadowMode.Shadow;
                    return false;
            }
        }

        /// <summary>
        /// 影の重み (0〜1) です。cabSun は運転台の日なたの割合、day は昼の度合い (太陽が出ていて夜でない度合い)、
        /// above は地上らしさ (1 − 地下の度合い U)、look は影の見え方 (天候で影が薄い分。晴れと路線のままで 1) です。
        /// </summary>
        public static float Weight(float cabSun, float day, float above, float look)
            => (1 - Saturate(cabSun)) * Saturate(day) * Saturate(above) * Saturate(look);

        /// <summary>
        /// 運転台の昼の絵の上限に掛ける倍率 (dim〜1) です。routeSet は、いまの場所で路線が CabIlluminance を既定と違う値にしているかどうかです。
        /// </summary>
        public static float Factor(CabShadowMode mode, float weight, float dim, bool routeSet)
        {
            if (mode == CabShadowMode.Route) return 1f;
            if (mode == CabShadowMode.RouteFirst && routeSet) return 1f;
            return 1 - (1 - Saturate(dim)) * Saturate(weight);
        }

        /// <summary>
        /// 時刻による上限 dayLimit (NaN なら上限なし) に、影の倍率 factor を掛けた上限です。倍率が 1 で上限も無ければ NaN (変えない) を返します。
        /// </summary>
        public static double Limit(double dayLimit, float factor)
        {
            if (double.IsNaN(dayLimit)) return factor < 0.9999f ? factor : double.NaN;
            return dayLimit * factor;
        }

        /// <summary>
        /// いまの場所で路線が運転台の明るさを既定 (1) と違う値にしているかどうかです。routeCab はマップの CabIlluminance から求めた値、
        /// bveValue は BVE が運転台に渡そうとしている明るさです。どちらかが 1 より暗ければ真です。
        /// </summary>
        public static bool RouteSetsCab(float routeCab, double bveValue) => routeCab < 0.999f || bveValue < 0.999;

        /// <summary>
        /// current を target へ、時定数 timeConstant [秒] で寄せます (経過 elapsed 秒)。読み戻しは 6 フレームに 1 回なので、その段差を毎フレームならします。
        /// </summary>
        public static float Follow(float current, float target, float elapsed, float timeConstant)
        {
            if (float.IsNaN(current)) return target;
            if (!(elapsed > 0)) return current;
            if (!(timeConstant > 0)) return target;
            float rate = 1 - (float)Math.Exp(-Math.Min(elapsed, 1f) / timeConstant);
            return current + (target - current) * rate;
        }

        private static float Saturate(float x) => float.IsNaN(x) ? 0 : x < 0 ? 0 : x > 1 ? 1 : x;
    }
}
