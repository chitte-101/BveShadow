using System;
using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>
    /// BVE が使う D3D9 固定機能ライティングに合わせて、影の部分の明るさの比率を求めます。
    /// ShadowReceiver.hlsl と同じ式です。
    /// </summary>
    public static class LightingModel
    {
        /// <summary>
        /// 光の当たらない成分です。マテリアルの Emissive と、Ambient × (環境光 + ライトの Ambient) の和です。
        /// </summary>
        public static Vector3 BaseTerm(Vector3 materialEmissive, Vector3 materialAmbient, Vector3 globalAmbient, Vector3 lightAmbient)
            => materialEmissive + materialAmbient * (globalAmbient + lightAmbient);

        /// <summary>
        /// 面の明るさのうち、自分で光っている分が占める割合です。
        /// 1 に近いほど、照らされなくても明るい面 — 蛍光灯やヘッドライト、光る看板、信号の現示 — です。
        /// こういう面にくっきり影が落ちると、光っているのに暗いという絵になります。
        /// </summary>
        /// <param name="emissive">マテリアルの Emissive です。</param>
        /// <param name="fullBrightness">日なたでの明るさです。Emissive と環境光と直射光の合計です。</param>
        /// <param name="threshold">守り始める割合です。これ以下なら 0 を返します。</param>
        /// <summary>
        /// 自己発光が最大 (どれかの色が 0.95 以上) の面かどうかです。こういう面だけを光源 (自己発光物) として扱います。
        /// 自己発光 0.8 の写真の板の旅客のように、均一に明るく見せるための設定は光源に数えません。
        /// </summary>
        public static bool IsFullGlow(Vector3 emissive) => Math.Max(emissive.X, Math.Max(emissive.Y, emissive.Z)) >= 0.95f;

        public static float GlowShare(Vector3 emissive, Vector3 fullBrightness, float threshold)
        {
            float full = Luminance(Saturate(fullBrightness));
            if (full <= 1e-4f) return 0;

            float share = Math.Min(Luminance(emissive) / full, 1f);
            if (share <= threshold) return 0;

            return (share - threshold) / Math.Max(1 - threshold, 1e-3f);
        }

        /// <summary>目で感じる明るさです。緑をいちばん重く見ます。</summary>
        private static float Luminance(Vector3 color)
            => color.X * 0.2126f + color.Y * 0.7152f + color.Z * 0.0722f;

        /// <summary>直射光の成分です。マテリアルの Diffuse × ライトの Diffuse です。</summary>
        public static Vector3 DirectTerm(Vector3 materialDiffuse, Vector3 lightDiffuse)
            => materialDiffuse * lightDiffuse;

        /// <summary>
        /// 描画済みの色に掛ける比率を返します。
        /// </summary>
        /// <param name="nDotL">面の法線と光源方向の内積です。法線のないモデルでは 1 を渡します。</param>
        /// <param name="visibility">光源から見えている割合です。0 は完全に影、1 は日なたです。</param>
        /// <param name="strength">影の濃さです。0 で影なし、1 で直射光をすべて遮ります。</param>
        public static Vector3 ShadowFactor(Vector3 baseTerm, Vector3 directTerm, float nDotL, float visibility, float strength)
        {
            float ndl = Saturate(nDotL);
            float occlusion = Saturate(strength) * (1 - Saturate(visibility));

            Vector3 lit = Saturate(baseTerm + directTerm * ndl);
            Vector3 shadowed = Saturate(baseTerm + directTerm * (ndl * (1 - occlusion)));

            return new Vector3(Ratio(shadowed.X, lit.X), Ratio(shadowed.Y, lit.Y), Ratio(shadowed.Z, lit.Z));
        }

        /// <summary>
        /// 線形フォグで背景色に置き換わる割合を考慮して、比率を 1 に近づけます。
        /// </summary>
        /// <param name="fogVisibility">フォグの影響を受けない割合です。0 は完全にフォグ色です。</param>
        public static Vector3 ApplyFade(Vector3 factor, float fogVisibility)
            => Vector3.One - (Vector3.One - factor) * Saturate(fogVisibility);

        public static float LinearFogVisibility(float depth, float fogStart, float fogEnd)
        {
            if (!(fogEnd > fogStart)) return 1;
            return Saturate((fogEnd - depth) / (fogEnd - fogStart));
        }

        private static float Ratio(float shadowed, float lit) => lit > 1e-4f ? shadowed / lit : 1;

        private static float Saturate(float x) => x < 0 ? 0 : x > 1 ? 1 : x;

        private static Vector3 Saturate(Vector3 v) => Vector3.Clamp(v, Vector3.Zero, Vector3.One);
    }
}
