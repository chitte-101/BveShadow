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
