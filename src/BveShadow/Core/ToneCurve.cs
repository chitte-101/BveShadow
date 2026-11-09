using System;

namespace BveShadow.Core
{
    /// <summary>
    /// 画面全体の絵作り (ColorGrade.hlsl) の明るさの曲線を、C# に写したものです。シェーダーと同じ式で、試験で形を確かめるのに使います。
    /// </summary>
    public static class ToneCurve
    {
        /// <summary>
        /// 黒 (0) と白 (1) と中間の灰色 (0.5) を動かさないコントラストです。y = x^c ÷ (x^c + (1 − x)^c)。
        /// c が 1 より大きいと S 字に締まり、1 より小さいとなだらかになります。c = 1 ならそのまま (x を 0〜1 に収めただけ) です。
        /// 以前の (x − 0.5) × c + 0.5 は暗い所を下へ押し出し、c = 1.06 (晴れの天候) でも 0.048 の暗部が 0.021 に沈んでいました。
        /// この形なら 0.040 ほどに留まり、暗いトンネルが真っ黒になりません。
        /// </summary>
        public static float Contrast(float x, float c)
        {
            float t = x < 0 ? 0 : x > 1 ? 1 : x;
            if (Math.Abs(c - 1) < 1e-4f) return t;
            float k = Math.Max(c, 0.01f);
            float a = (float)Math.Pow(t, k);
            float b = (float)Math.Pow(1 - t, k);
            return a / Math.Max(a + b, 1e-6f);
        }
    }
}
