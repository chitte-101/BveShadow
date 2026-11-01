using System.Collections.Generic;

using SlimDX.Direct3D9;

namespace BveShadow.Rendering
{
    // ---- 床下などの疑似影の板 ----
    // 車両の床下の機器のモデルには、真っ黒な板にぼかしたアルファの絵を貼った「疑似影」がよく入っています。
    // BVE のままだと、板が奥行きを書くので、その下の地面に BveShadow の影が乗らず、板の縁で影が四角く途切れます。
    // FakeShadows = merge では BVE に板を描かせず、ここで板の (1 − アルファ) を影の比率へ掛けます。
    // 地面に影を落としてから半透明の板を重ねたのと同じ見た目になり、重なった所だけ影が濃くなります。
    internal sealed partial class ShadowRenderer
    {
        private ShaderSet FakeShadowShader;
        private readonly float[] FakeShadowConstants = new float[8];

        /// <summary>直前のフレームで影マスクへ描いた疑似影の板の数です。</summary>
        public int LastFakeShadowDraws { get; private set; }

        /// <summary>疑似影の板を、いまの影マスク (描き先と深度は呼び出し側で設定済み) へ掛けて描きます。</summary>
        private void RenderFakeShadows(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene, bool ignoreDepth)
        {
            LastFakeShadowDraws = 0;
            if (Settings.FakeShadows != "merge") return;

            // 疑似影の板を持つ物は、フレームの初めに集めてあります (FakeShadowDraws)。
            if (FakeShadowDrawCount == 0) return;

            if (FakeShadowShader is null) FakeShadowShader = ShaderSet.Compile(device, "FakeShadow.hlsl");

            SetCommonStates(device, ignoreDepth ? 0 : (scene.DepthMode == 2 ? 2 : 1));
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.AlphaBlendEnable, true);
            device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
            device.SetRenderState(RenderState.SourceBlend, (int)Blend.Zero);
            device.SetRenderState(RenderState.DestinationBlend, (int)Blend.SourceColor);
            device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue));
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            SetModelTextureSampler(device);

            float[] k = FakeShadowConstants;
            k[2] = scene.FogEnabled ? 1 : 0;
            k[3] = scene.Projection.Forward;
            k[4] = scene.FogStart;
            k[5] = scene.FogEnd;

            Cull currentCull = (Cull)(-1);
            int currentVariant = -1;
            ModelInfo bound = null;
            int drawCount = 0;
            // IReadOnlyList を foreach で回すと数え上げの箱を作るので、番号で回します。
            for (int index = 0; index < FakeShadowDrawCount; index++)
            {
                DrawRecord draw = draws[FakeShadowDraws[index]];
                ModelInfo model = draw.Model;
                if (draw.IsSignalGlare || model.MeshDisposed) continue;

                bool prepared = false;
                foreach (SubsetInfo subset in model.FakeShadows)
                {
                    // BVE は 1 回目と 2 回目に分けてモデルを描くので、板を描いたほうの回でだけ掛けます。
                    if (subset.IsLate != draw.TransparentPass) continue;
                    if (!prepared)
                    {
                        if (draw.CullMode != currentCull)
                        {
                            device.SetRenderState(RenderState.CullMode, (int)draw.CullMode);
                            currentCull = draw.CullMode;
                        }
                        if (model.Variant != currentVariant)
                        {
                            FakeShadowShader.Apply(device, model.Variant);
                            currentVariant = model.Variant;
                        }
                        device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * scene.ProjectionMatrix));
                        device.SetVertexShaderConstant(4, MatrixConvert.ToSlimDX(draw.ModelToCamera));
                        prepared = true;
                    }

                    Texture texture = subset.UsableTexture;
                    device.SetTexture(0, texture);
                    k[0] = subset.Alpha;
                    k[1] = texture is null ? 0 : 1;
                    device.SetPixelShaderConstant(0, k);
                    model.Draw(device, subset, ref bound);
                    drawCount++;
                }
            }
            device.SetTexture(0, null);
            LastFakeShadowDraws = drawCount;
        }
    }
}
