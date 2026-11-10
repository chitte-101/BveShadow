using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;
using BveShadow.Core.Vehicles;

using BoundingSphere = BveShadow.Core.BoundingSphere;

using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;
using NVector4 = System.Numerics.Vector4;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 局所光 (試作) です。夜とトンネルの中で、自己発光物 (光源) と自列車の前照灯・急行灯・尾灯の光を、BVE が描いた画面に足します。
    ///
    /// BVE は 1 つの平行光 (太陽) しか持たないので、灯りの周りが明るくなることはありません。
    /// 自己発光が最大の面は、たいてい灯りそのもの (蛍光灯、街灯、信号機) なので、それを点光源として拾い、
    /// 近くて明るい順に最大 16 灯で周りの面を照らします。前照灯は自列車の先頭から前を照らすスポットライト (ビーム) です。
    /// 急行灯・標識灯・尾灯 (車両の灯火の指定) は、向きの項を掛けた点光源で、灯の近くだけをにじむように照らします。
    /// 灯の位置は車両の座標 (VehicleSpace) で決め、前照灯の灯が何灯あっても描くのは 2 灯にまとめたもの (BeamPacker) です。
    /// 影の重ね描きと同じく、BVE が描いたモデルをもう一度描き、面の色 × 光 を加算で重ねます。
    /// 昼の屋外では何もしないので、重さは増えません。
    /// </summary>
    internal sealed partial class ShadowRenderer
    {
        private const int MaxLocalLights = 16;

        private ShaderSet LocalLightShader;
        private readonly float[] LightPositions = new float[MaxLocalLights * 4];
        private readonly float[] LightColors = new float[MaxLocalLights * 4];
        private readonly float[] LightAxes = new float[MaxLocalLights * 4];
        private readonly List<LightCandidate> LightCandidates = new List<LightCandidate>();
        private readonly List<LightCandidate> ChosenLights = new List<LightCandidate>();
        private readonly float[] LocalSubsetConstants = new float[8];
        private readonly VehicleGlowPicker GlowPicker = new VehicleGlowPicker();

        /// <summary>向きの無い光源 (路線の光源) の向きの項です。どの向きにも 1 です。</summary>
        private static readonly NVector4 NoLightAxis = new NVector4(0, 0, 0, 1);

        /// <summary>テクスチャごとの平均の色です。光の色に使います。</summary>
        private ConditionalWeakTable<Texture, StrongBox<NVector3>> TextureAverages = new ConditionalWeakTable<Texture, StrongBox<NVector3>>();

        /// <summary>
        /// 前照灯がハイビームかどうかです。HeadlightBeam で決まり、運転中は HeadlightKey で切り替えます。
        /// 車両の灯火の指定で前照灯の状態が車両 (ATS のパネルの値など) から分かるときは、描き始めにその状態を書きます (ShadowExtension.UpdateVehicleFrame)。
        /// </summary>
        public bool HighBeam { get; set; } = true;

        /// <summary>
        /// 車両の状態が「消灯」で、前照灯を描かないかどうかです (車両の仕様 7.3)。描き始めに ShadowExtension.UpdateVehicleFrame が書きます。
        /// 指定の無い車両と、状態が分からない車両では偽のまま (今までどおり) です。
        /// </summary>
        public bool VehicleHeadlightOff { get; set; }

        /// <summary>
        /// 車両の灯火の、そのフレームの値です (前照灯の 2 灯とビーム・色、急行灯・標識灯・尾灯のにじみ。車両の仕様 7.1)。
        /// 描き始めに ShadowExtension.UpdateVehicleFrame が書きます。指定もプリセットも当たらない車両と、車両の指定を使わない間は
        /// VehicleLightOutput.None で、前照灯は今までどおり ini の 2 灯 (HeadlightHeight・HeadlightSpacing・OwnTrainNose) です。
        /// </summary>
        public VehicleLightOutput Vehicle { get; set; } = VehicleLightOutput.None;

        /// <summary>
        /// 車両の原点 (前の端の面と車体の中心線、自車の影の箱の寸法) です。車両の指定を使っている間は ShadowExtension.UpdateVehicleFrame が書き、
        /// それ以外は null で、今までどおり ini (OwnTrainNose とカメラの中心、OwnTrainWidth など) から決めます。
        /// </summary>
        public VehicleOrigin? TrainOrigin { get; set; }

        /// <summary>直前のフレームで描いた、急行灯・標識灯・尾灯のにじみの数です (LastLocalLightCount に含まれます)。</summary>
        public int LastVehicleGlowCount { get; private set; }

        /// <summary>今のフレームの車両の原点です。車両の指定を使わない間は ini から作ります (今までと同じ置き方)。</summary>
        private VehicleOrigin CurrentTrainOrigin => TrainOrigin ?? VehicleOrigin.FromSettings(Settings);

        /// <summary>直前のフレームの夜の度合い・トンネルの度合い・光源の数です。調査データに出します。</summary>
        public float LastNightFactor { get; private set; }

        /// <summary>
        /// 直前のフレームで、路線の光の明るさから求めた夜の度合い (0〜1) です。局所光を描かないときも求めます。
        /// ChangeAlpha の NightAlpha (路線の光が暗い所も夜とみなす) に使います。
        /// </summary>
        public float SceneNightFactor { get; private set; }
        public float LastTunnelFactor { get; private set; }
        public int LastLocalLightCount { get; private set; }
        public int LastLocalLightDraws { get; private set; }

        private struct LightCandidate
        {
            public NVector3 Position;
            public NVector3 Color;
            public float Intensity;
            public float Range;
            public float HalfDistance;
            public float Score;

            /// <summary>向きの項 (シェーダーの g_LightAxis) です。路線の光源は <see cref="NoLightAxis"/> です。</summary>
            public NVector4 Axis;
        }

        /// <summary>光源を Score の大きい順に並べる決まりです。並べるたびに物を作らないよう、1 つを使い回します。</summary>
        private sealed class ScoreComparer : IComparer<LightCandidate>
        {
            public int Compare(LightCandidate a, LightCandidate b) => b.Score.CompareTo(a.Score);
        }

        private static readonly ScoreComparer ScoreOrder = new ScoreComparer();

        /// <summary>
        /// 夜の度合い (0〜1) です。路線の光 (平行光の拡散色と環境光) の明るさが NightThreshold より暗いと 0 より大きくなります。
        /// </summary>
        private float NightFactor(SceneState scene) => NightFactor(scene.LightDiffuse + scene.LightAmbient);

        /// <summary>光 (平行光の拡散色と環境光の和) の明るさから求めた、夜の度合い (0〜1) です。</summary>
        private float NightFactor(NVector3 light)
        {
            float brightness = 0.2126f * light.X + 0.7152f * light.Y + 0.0722f * light.Z;
            float threshold = Math.Max(Settings.NightThreshold, 1e-3f);
            return 1 - Smooth(threshold * 0.5f, threshold, brightness);
        }

        private static float Smooth(float edge0, float edge1, float x)
        {
            float t = Math.Max(0, Math.Min(1, (x - edge0) / Math.Max(edge1 - edge0, 1e-6f)));
            return t * t * (3 - 2 * t);
        }

        private void RenderLocalLights(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene, Surface target, Surface depth, Viewport viewport)
        {
            LastLocalLightCount = 0;
            LastLocalLightDraws = 0;
            LastVehicleGlowCount = 0;
            // 深度が取れない画面では描けません。路線の指定の暗いトンネルを弱めるか決めるのに使います (BlockLightParams.LocalLightsUnavailable)。
            LocalLightsDepthMissing = depth is null;
            if (!Settings.LocalLights || depth is null)
            {
                LastNightFactor = 0;
                LastTunnelFactor = 0;
                return;
            }

            // 夜の度合いは、暗くする前の路線の光で決めます (仕様 6.7 の 9)。
            // トンネルの中を暗くする扱い (TunnelLighting = dark、または路線の指定の dark) では、照明と前照灯をいっぱいに点けます。
            // トンネルの度合いは U × max(TunnelLights, D) です (TrainFrame.TunnelLight)。区間の LocalLightScale を強さ全体に掛けます。
            float scale = Frame.LocalLightScale;
            float night = NightFactor(scene) * scale;
            float tunnel = Frame.TunnelLight * scale;
            LastNightFactor = night;
            LastTunnelFactor = tunnel;
            bool headlightForced = Settings.Headlight == "on";
            bool headlightOn = Settings.Headlight != "off" && Settings.HeadlightIntensity > 0 && !VehicleHeadlightOff;

            // 灯は、線路に沿った軸 (VehicleSpace) で、自列車の前の端から置きます。車両の灯火の指定が無ければ、今までどおり ini の 2 灯
            // (前の端は OwnTrainNose、左右はカメラの中心、レールから HeadlightHeight の高さ) で、値は今と float のビットまで同じです。
            // 原点は、指定が無くても ini の VehicleOrigin = viewpoint なら [ViewPoint] からです (TrainOrigin。無ければ ini)。
            VehicleLightOutput vehicle = Vehicle.Active ? Vehicle : VehicleLightOutput.FromSettings(Settings, HighBeam);
            VehicleOrigin origin = CurrentTrainOrigin;
            VehicleSpace space = VehicleSpace.Create(scene.HasStableSpace, scene.BlockFromCamera, scene.Projection.Forward, in origin);
            // 前照灯の群は、点いている灯を 2 灯にまとめたものです (BeamPacker)。ハイ・ローの円すいと届く距離は車両の HighBeam・LowBeam
            // (書いていなければ今の式) です。ハイビームはほぼ水平に遠くまで、狭く照らし、ロービームは下へ向けて手前を広めに照らします。
            HeadlightFrame head = HeadlightFrame.From(in vehicle, in space);
            headlightOn = headlightOn && head.Count > 0;

            // 昼の屋外では描きません。前照灯をいつも点ける指定 (Headlight = on) でも、車両の前照灯が消灯か、点いている灯が無ければ足す光が無いので描きません
            // (シェーダーでは路線の光源とにじみは夜とトンネルの度合い、前照灯は g_HeadPos.w が 0 なら何も足しません)。
            if (night < 0.002f && tunnel < 0.002f && !(headlightForced && headlightOn && scale > 0)) return;

            if (LocalLightShader is null) LocalLightShader = ShaderSet.Compile(device, "LocalLight.hlsl");
            float headRange = head.Range;

            GatherLights(device, draws, scene, in vehicle, in space);
            LastLocalLightCount = ChosenLights.Count;

            // 前照灯の影マップを描きます。描き先が替わるので、加算の前に済ませます。影マップは Shadow = yes の灯の重心から 1 枚描きます。
            NMatrix cameraToSpot = NMatrix.Identity;
            bool spot = headlightOn && Settings.HeadlightShadow && head.Shadow
                && RenderHeadlightShadow(device, draws, scene, head.ShadowCenter, head.Direction, space.Up, head.SpotOuterAngle, headRange, out cameraToSpot);

            // 光は一度、影のマスクの面 (合成を終えて空いています) へ「置き換え」で描きます。
            // 画面へ直接加算すると、隣り合うブロックの線路の板がわずかに重なった縁や、重ねて貼った板で、
            // 光が 2 回足されて、ポリゴンの辺に沿った明るい筋になります。置き換えなら、BVE と同じく最後に描いた面の光だけが残ります。
            bool buffered = MaskSurface != null && MaskTexture != null;
            if (buffered)
            {
                SetTarget(device, MultisampleMaskSurface ?? MaskSurface, depth, viewport);
                device.Clear(ClearFlags.Target, new Color4(0, 0, 0, 0), 1, 0);
            }
            else
            {
                SetTarget(device, target, depth, viewport);
            }
            SetCommonStates(device, scene.DepthMode == 2 ? 2 : 1);
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.AlphaBlendEnable, !buffered);
            device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
            // 画面へ直接足すときも、明るい所ほど足し分が小さくなるよう重ねます (AddLightBuffer と同じ)。
            device.SetRenderState(RenderState.SourceBlend, (int)Blend.InverseDestinationColor);
            device.SetRenderState(RenderState.DestinationBlend, (int)Blend.One);
            device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue));
            device.SetRenderState(RenderState.DepthBias, Settings.ReceiverDepthBias);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, Settings.ReceiverSlopeBias);
            SetModelTextureSampler(device);
            SetSampler(device, 2, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(2, Probe.Texture);
            SetSampler(device, 3, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(3, spot ? SpotTexture : null);
            // 1 テクセルの大きさ ÷ 距離 = 画角の幅 ÷ 影マップの大きさ です。
            float spotTexel = 2 * (float)Math.Tan(Math.Min(120.0, head.SpotTexelAngle) * Math.PI / 360) / Math.Max(1, SpotSize);
            SetPixelConstant(device, 44, spot ? 1 : 0, 1f / Math.Max(1, SpotSize), 1f / headRange, spotTexel);
            device.SetPixelShaderConstant(45, MatrixConvert.ToSlimDX(cameraToSpot));
            SetPixelConstant(device, 49, head.ShadowCenter.X, head.ShadowCenter.Y, head.ShadowCenter.Z, 0.05f);

            SetPixelConstant(device, 2, scene.FogStart, scene.FogEnd, night, tunnel);
            // 駅のホームの範囲では前照灯を弱めます。駅は照明で明るく、前照灯の光はほとんど目立たないためです。
            float stationDim = 1 - 0.7f * StationFactor;
            // その場がもとから明るい (BVE の空の光が強い) ほど、照明と前照灯の足し分を減らします。
            // 路線の光で明るく描かれた地下駅に、自己発光の蛍光灯の光をさらに足すと白く飛ぶためです (三田線 内幸町)。
            // 暗くしたトンネルや夜は空の光が弱いので、ほぼそのまま効きます。見るのは自列車の位置で実際に当てた (暗くした後の) 光です。
            float ambientLuma = 0.2126f * scene.AppliedAmbient.X + 0.7152f * scene.AppliedAmbient.Y + 0.0722f * scene.AppliedAmbient.Z;
            float adapt = Math.Max(0.1f, Math.Min(1f, 1f - 0.95f * ambientLuma));
            SetPixelConstant(device, 3, head.First.X, head.First.Y, head.First.Z, headlightOn ? Settings.HeadlightIntensity * head.Intensity * stationDim * adapt : 0);
            // 2 灯目は重みで混ぜます (左右対称の 2 灯は 0.5、1 灯なら 0)。
            SetPixelConstant(device, 8, head.Second.X, head.Second.Y, head.Second.Z, head.SecondWeight);
            SetPixelConstant(device, 4, head.Direction.X, head.Direction.Y, head.Direction.Z, head.InnerCos);
            // いつも点ける前照灯も、区間の LocalLightScale で弱めます。
            SetPixelConstant(device, 5, head.OuterCos, headRange, head.HalfDistance, headlightForced ? scale : 0);
            // 前照灯の色です (TS HUD・ini の HeadlightColor、auto なら車両の Color、どちらも無ければハロゲン)。
            SetPixelConstant(device, 6, head.Color.X, head.Color.Y, head.Color.Z, 0);
            SetPixelConstant(device, 7, scene.Projection.Forward, ChosenLights.Count, 0, 0);
            // 地上らしさに重ねる区間の Underground (K_U、C_U) です。
            SetPixelConstant(device, 9, Frame.SunlitK, Frame.SunlitC, 0, 0);
            for (int i = 0; i < MaxLocalLights; i++)
            {
                // 向きの項は 16 本すべてを毎回送ります (ほかのシェーダーが同じ番号の定数を使うことがあるため)。
                NVector4 axis = i < ChosenLights.Count ? ChosenLights[i].Axis : NoLightAxis;
                LightAxes[i * 4] = axis.X;
                LightAxes[i * 4 + 1] = axis.Y;
                LightAxes[i * 4 + 2] = axis.Z;
                LightAxes[i * 4 + 3] = axis.W;
                if (i >= ChosenLights.Count) continue;
                LightCandidate light = ChosenLights[i];
                LightPositions[i * 4] = light.Position.X;
                LightPositions[i * 4 + 1] = light.Position.Y;
                LightPositions[i * 4 + 2] = light.Position.Z;
                LightPositions[i * 4 + 3] = light.Range;
                LightColors[i * 4] = light.Color.X * light.Intensity * adapt;
                LightColors[i * 4 + 1] = light.Color.Y * light.Intensity * adapt;
                LightColors[i * 4 + 2] = light.Color.Z * light.Intensity * adapt;
                LightColors[i * 4 + 3] = light.HalfDistance;
            }
            if (ChosenLights.Count > 0)
            {
                device.SetPixelShaderConstant(12, LightPositions);
                device.SetPixelShaderConstant(28, LightColors);
            }
            device.SetPixelShaderConstant(50, LightAxes);

            Cull currentCull = (Cull)(-1);
            int currentVariant = -1;
            Texture currentTexture = null;
            bool textureSet = false;
            ModelInfo bound = null;
            int drawCount = 0;
            float headReach = headlightOn ? headRange : 0;

            for (int drawIndex = 0; drawIndex < draws.Count; drawIndex++)
            {
                DrawRecord draw = draws[drawIndex];
                ModelInfo model = draw.Model;
                // 半透明の面 (2 回目) と光芒の板には足しません。
                if (draw.TransparentPass || draw.IsSignalGlare || model.MeshDisposed) continue;

                // 光の届く範囲にある物だけを描きます。
                BoundingSphere bounds = DrawBounds[drawIndex];
                if (!ShadowMath.IntersectsView(bounds, scene.Projection, Math.Max(headReach, Settings.LocalLightDistance + Settings.LocalLightRange * 2))) continue;
                if (!Lit(bounds, head.Center, head.Direction, headReach, head.OuterCos)) continue;

                if (draw.CullMode != currentCull)
                {
                    device.SetRenderState(RenderState.CullMode, (int)draw.CullMode);
                    currentCull = draw.CullMode;
                }
                if (model.Variant != currentVariant)
                {
                    LocalLightShader.Apply(device, model.Variant);
                    currentVariant = model.Variant;
                }
                device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * scene.ProjectionMatrix));
                device.SetVertexShaderConstant(4, MatrixConvert.ToSlimDX(draw.ModelToCamera));

                foreach (SubsetInfo subset in model.Subsets)
                {
                    // 2 回目の面と、光源そのもの (自分で光っている面) には足しません。
                    if (subset.IsLate) continue;
                    // 自己発光で光っている光源は、BVE が明るく描くので足しません。
                    // 規則で光源とした自己発光の無い照明器具だけ、面の色で光らせます。
                    bool lamp = subset.IsLightSource && Math.Max(subset.Emissive.X, Math.Max(subset.Emissive.Y, subset.Emissive.Z)) < 0.95f;
                    if (subset.IsLightSource && !lamp) continue;
                    if (subset.Alpha < Settings.AlphaThreshold) continue;

                    Texture texture = subset.UsableTexture;
                    if (!textureSet || !ReferenceEquals(texture, currentTexture))
                    {
                        device.SetTexture(0, texture);
                        currentTexture = texture;
                        textureSet = true;
                    }

                    float[] k = LocalSubsetConstants;
                    k[0] = subset.Diffuse.X; k[1] = subset.Diffuse.Y; k[2] = subset.Diffuse.Z; k[3] = subset.Alpha;
                    // 抜きのある面は、BVE が描いたのとおおよそ同じ所で抜きます。
                    k[4] = texture is null ? 0 : 1;
                    k[5] = draw.AlphaRef > 0 || draw.AlphaBlend ? Math.Max(draw.AlphaRef, 0.5f) : 0;
                    k[6] = scene.FogEnabled ? 1 : 0; k[7] = lamp ? 1 : 0;
                    device.SetPixelShaderConstant(0, k);
                    model.Draw(device, subset, ref bound);
                    drawCount++;
                }
            }
            device.SetTexture(0, null);
            device.SetTexture(2, null);
            device.SetTexture(3, null);
            LastLocalLightDraws = drawCount;

            if (buffered && drawCount > 0) AddLightBuffer(device, target, viewport);
        }

        private PixelShader LightCompositeShader;

        /// <summary>マスクの面に描いた光を、画面へ 1 回だけ加算します。</summary>
        private void AddLightBuffer(Device device, Surface target, Viewport viewport)
        {
            if (MultisampleMaskSurface != null) device.StretchRectangle(MultisampleMaskSurface, MaskSurface, TextureFilter.None);
            if (LightCompositeShader is null) LightCompositeShader = ShaderSet.CompilePixelShader(device, "LightComposite.hlsl", "ps_2_0");

            float u0 = (float)viewport.X / MaskWidth;
            float v0 = (float)viewport.Y / MaskHeight;
            float u1 = (float)(viewport.X + viewport.Width) / MaskWidth;
            float v1 = (float)(viewport.Y + viewport.Height) / MaskHeight;
            SetQuad(viewport.X, viewport.Y, viewport.Width, viewport.Height, u0, v0, u1, v1);

            SetTarget(device, target, null, viewport);
            device.SetRenderState(RenderState.ZEnable, 0);
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.CullMode, (int)Cull.None);
            device.SetRenderState(RenderState.AlphaBlendEnable, true);
            device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
            // 光は「スクリーン」で重ねます (足す光 × (1 − 画面) + 画面)。もとから明るい所ほど足し分が小さくなり、
            // 地下駅の白い壁のように明るい面が、前照灯や照明で真っ白に飛ばないようにします (三田線 内幸町)。
            device.SetRenderState(RenderState.SourceBlend, (int)Blend.InverseDestinationColor);
            device.SetRenderState(RenderState.DestinationBlend, (int)Blend.One);
            device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue));
            SetSampler(device, 0, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(0, MaskTexture);
            device.VertexShader = null;
            device.PixelShader = LightCompositeShader;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, QuadVertices);
            device.SetTexture(0, null);
        }

        // ---- 前照灯の影マップ ----

        private ShaderSet SpotCasterShader;
        private Texture SpotTexture;
        private Surface SpotSurface;
        private int SpotSize;

        /// <summary>直前のフレームで前照灯の影マップに描いた回数です。</summary>
        public int LastSpotCasterDraws { get; private set; }

        /// <summary>
        /// 前照灯の位置から前を透視で見た影マップを描きます。前照灯からの距離 ÷ 届く距離 を R32F に書きます。
        /// 深度バッファは、影マップの描画で使い終えたもの (ShadowDepth) を借ります。
        /// 左右の 2 灯は離れていても 2 m ほどなので、真ん中から見た 1 枚で両方の影にします。
        /// </summary>
        private bool RenderHeadlightShadow(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene,
            NVector3 center, NVector3 direction, NVector3 up, float outerAngle, float range, out NMatrix cameraToSpotClip)
        {
            cameraToSpotClip = NMatrix.Identity;
            LastSpotCasterDraws = 0;
            if (ComObjects.IsDisposed(ShadowDepth)) return false;
            if (!EnsureSpotResources(device)) return false;
            int size = SpotSize;

            // カメラ空間 → 前照灯から見た空間 (左手系、前が +Z) です。行ベクトル規約なので、軸は列に並べます。
            NVector3 z = NVector3.Normalize(direction);
            NVector3 x = NVector3.Normalize(NVector3.Cross(up, z));
            NVector3 y = NVector3.Cross(z, x);
            var view = new NMatrix(
                x.X, y.X, z.X, 0,
                x.Y, y.Y, z.Y, 0,
                x.Z, y.Z, z.Z, 0,
                -NVector3.Dot(x, center), -NVector3.Dot(y, center), -NVector3.Dot(z, center), 1);
            float fov = (float)(Math.Min(120.0, 2.0 * outerAngle) * Math.PI / 180);
            float scale = 1 / (float)Math.Tan(fov / 2);
            const float near = 0.3f;
            float far = range;
            var projection = new NMatrix(
                scale, 0, 0, 0,
                0, scale, 0, 0,
                0, 0, far / (far - near), 1,
                0, 0, -near * far / (far - near), 0);
            cameraToSpotClip = view * projection;

            SetTarget(device, SpotSurface, ShadowDepth, new Viewport(0, 0, size, size, 0, 1));
            device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 1, 1, 1), 1, 0);
            SetCommonStates(device, 1);
            device.SetRenderState(RenderState.ZWriteEnable, true);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.CullMode, (int)Cull.None);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)ColorWriteEnable.Red);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            SetModelTextureSampler(device);
            SetPixelConstant(device, 1, 1f / range, 0, 0, 0);

            float outerCos = (float)Math.Cos(Math.Min(60.0, outerAngle) * Math.PI / 180);
            int currentVariant = -1;
            Texture currentTexture = null;
            bool textureSet = false;
            ModelInfo bound = null;
            int drawCount = 0;
            for (int drawIndex = 0; drawIndex < draws.Count; drawIndex++)
            {
                DrawRecord draw = draws[drawIndex];
                ModelInfo model = draw.Model;
                if (draw.TransparentPass || draw.IsSignalGlare || !model.CanCast || model.MeshDisposed) continue;
                if (!InCone(DrawBounds[drawIndex], center, z, range, outerCos)) continue;

                if (model.Variant != currentVariant)
                {
                    SpotCasterShader.Apply(device, model.Variant);
                    currentVariant = model.Variant;
                }
                device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * cameraToSpotClip));
                device.SetVertexShaderConstant(4, MatrixConvert.ToSlimDX(draw.ModelToCamera * view));

                foreach (SubsetInfo subset in model.Subsets)
                {
                    if (subset.IsLate || !subset.CanCast || subset.IsGlowSprite && !subset.ForceCast) continue;
                    if (subset.Alpha < (Settings.CastFromTranslucent ? 0.05f : Settings.AlphaThreshold)) continue;
                    if (!model.ForceCast && !subset.ForceCast && IsCutoutDraw(subset, draw) && (Settings.CutoutShadow == CutoutShadowMode.None || Settings.CutoutShadow == CutoutShadowMode.ReceiveOnly)) continue;

                    Texture texture = subset.UsableTexture;
                    if (!textureSet || !ReferenceEquals(texture, currentTexture))
                    {
                        device.SetTexture(0, texture);
                        currentTexture = texture;
                        textureSet = true;
                    }
                    SetPixelConstant(device, 0, texture is null ? 0 : draw.AlphaRef, subset.Alpha, 0, 0);
                    model.Draw(device, subset, ref bound);
                    drawCount++;
                }
            }
            device.SetTexture(0, null);
            LastSpotCasterDraws = drawCount;
            return true;
        }

        /// <summary>前照灯の影マップの面とシェーダーを用意します。影マップが小さすぎて作らないときは偽です。</summary>
        private bool EnsureSpotResources(Device device)
        {
            if (ShadowAtlas is null) return false;
            int size = Math.Min(1024, Math.Min(AtlasWidth, AtlasHeight));
            if (size < 256) return false;

            if (SpotTexture is null || SpotSize != size)
            {
                ReleaseSpotResources(true);
                SpotTexture = new Texture(device, size, size, 1, Usage.RenderTarget, Format.R32F, Pool.Default);
                SpotSurface = SpotTexture.GetSurfaceLevel(0);
                SpotSize = size;
            }
            if (SpotCasterShader is null) SpotCasterShader = ShaderSet.Compile(device, "SpotCaster.hlsl");
            return true;
        }

        /// <summary>物の範囲 (球) が、前照灯の円すい (届く距離まで) にかかるかどうかです。</summary>
        private static bool InCone(BoundingSphere bounds, NVector3 apex, NVector3 axis, float range, float outerCos)
        {
            NVector3 toCenter = bounds.Center - apex;
            float distance = toCenter.Length();
            if (distance > range + bounds.Radius) return false;
            if (distance <= bounds.Radius) return true;
            float along = NVector3.Dot(toCenter, axis) / distance;
            float sinMargin = Math.Min(1, bounds.Radius / distance);
            float cosMargin = (float)Math.Sqrt(Math.Max(0, 1 - sinMargin * sinMargin));
            float outerSin = (float)Math.Sqrt(Math.Max(0, 1 - outerCos * outerCos));
            return along >= outerCos * cosMargin - outerSin * sinMargin;
        }

        private void ReleaseSpotResources(bool dispose)
        {
            if (dispose)
            {
                SpotSurface?.Dispose();
                SpotTexture?.Dispose();
            }
            SpotSurface = null;
            SpotTexture = null;
            SpotSize = 0;
        }

        /// <summary>物の範囲 (球) が、前照灯の光か、選んだ光源の光の届く範囲にかかるかどうかです。</summary>
        private bool Lit(BoundingSphere bounds, NVector3 headPosition, NVector3 headDirection, float headReach, float outerCos)
        {
            if (headReach > 0)
            {
                NVector3 toCenter = bounds.Center - headPosition;
                float distance = toCenter.Length();
                if (distance < headReach + bounds.Radius)
                {
                    // 円すいの外にある物は除きます。球の大きさの分だけ角度を緩めます。
                    if (distance <= bounds.Radius) return true;
                    float along = NVector3.Dot(toCenter, headDirection) / distance;
                    float sinMargin = Math.Min(1, bounds.Radius / distance);
                    float cosMargin = (float)Math.Sqrt(Math.Max(0, 1 - sinMargin * sinMargin));
                    float outerSin = (float)Math.Sqrt(Math.Max(0, 1 - outerCos * outerCos));
                    // cos(外側の角度 + 余白) より内側なら照らされます。
                    if (along >= outerCos * cosMargin - outerSin * sinMargin) return true;
                }
            }
            foreach (LightCandidate light in ChosenLights)
            {
                float reach = light.Range + bounds.Radius;
                if (NVector3.DistanceSquared(bounds.Center, light.Position) < reach * reach) return true;
            }
            return false;
        }

        /// <summary>
        /// 光源 (自己発光が最大の面) を拾い、近くて明るい順に選びます。近すぎる光源は 1 つにまとめます。
        /// 自列車の信号と光芒の板 (信号のもの) は、現示の色の光を周りに撒かないよう除きます。
        /// 自列車の急行灯・標識灯・尾灯のにじみ (車両の仕様 10.2) は、視野にかかるものを 4 灯まで、路線の光源より先に並べます。
        /// 数は路線の光源と合わせて今までどおり min(16, LocalLightCount) までで、にじみは路線の光源とまとめません。
        /// </summary>
        private void GatherLights(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene, in VehicleLightOutput vehicle, in VehicleSpace space)
        {
            LightCandidates.Clear();
            ChosenLights.Clear();
            int limit = Math.Min(MaxLocalLights, Settings.LocalLightCount);
            if (limit <= 0) return;

            float maxDistance = Settings.LocalLightDistance;
            int own = GlowPicker.Pick(in vehicle, in space, scene.Projection, maxDistance, limit);
            for (int i = 0; i < own; i++)
            {
                PickedGlow glow = GlowPicker[i];
                ChosenLights.Add(new LightCandidate
                {
                    Position = glow.Position,
                    Color = glow.Color,
                    // 明るさは灯の色 × Intensity に、利用者の LocalLightIntensity を掛けます (路線の光源と同じく、夜とトンネルの度合いはシェーダーで掛けます)。
                    Intensity = Settings.LocalLightIntensity,
                    Range = glow.Range,
                    HalfDistance = glow.HalfDistance,
                    Score = glow.Score,
                    Axis = glow.Axis,
                });
            }
            LastVehicleGlowCount = own;
            for (int drawIndex = 0; drawIndex < draws.Count; drawIndex++)
            {
                DrawRecord draw = draws[drawIndex];
                ModelInfo model = draw.Model;
                if (draw.TransparentPass || !model.HasLightSource || draw.IsOwnSignal || draw.IsSignalGlare || model.MeshDisposed) continue;

                BoundingSphere bounds = DrawBounds[drawIndex];
                // 空や遠景の板のような大きな物は、光源として扱いません。
                if (bounds.Radius > 60) continue;
                if (bounds.Center.Length() - bounds.Radius > maxDistance) continue;

                model.EnsureLightGeometry();
                foreach (SubsetInfo subset in model.Subsets)
                {
                    if (!subset.IsLightSource) continue;
                    // ChangeAlpha で隠している面 (昼の夜間灯など) は光りません。
                    if (subset.IsHidden) continue;
                    NVector3 position = NVector3.Transform(subset.LightCenter, draw.ModelToCamera);
                    float distance = position.Length();
                    if (distance > maxDistance) continue;

                    float size = Math.Max(0.1f, Math.Min(4f, subset.LightSize));
                    float emissive = Math.Max(subset.Emissive.X, Math.Max(subset.Emissive.Y, subset.Emissive.Z));
                    // 規則で光源とした、自己発光の無い照明器具 (LightSource) は、器具そのものを面の色で光らせる (RenderLocalLights の lamp) のと同じく、
                    // いっぱいの強さで周りを照らします。自己発光の強さで決めると 0 になり、周りが照らされないためです。
                    bool lamp = emissive < 0.95f;
                    float strength = lamp ? 1f : Math.Min(1, emissive);
                    float intensity = Settings.LocalLightIntensity * (0.6f + 0.4f * size) * strength * (subset.IsGlowSprite ? 0.5f : 1f);
                    // ChangeAlpha で現れる途中の面は、見えている分だけ光らせます。
                    if (subset.HasDynamicAlpha) intensity *= Math.Min(1, subset.Alpha);
                    float range = Settings.LocalLightRange * (float)Math.Sqrt(Math.Max(0.25f, Math.Min(4f, size)));
                    LightCandidates.Add(new LightCandidate
                    {
                        Position = position,
                        Color = LightColor(device, subset, lamp),
                        Intensity = intensity,
                        Range = range,
                        HalfDistance = 1.2f + 0.6f * size,
                        Score = intensity * range / (1 + distance),
                        Axis = NoLightAxis,
                    });
                }
            }
            if (LightCandidates.Count == 0) return;

            LightCandidates.Sort(ScoreOrder);
            foreach (LightCandidate candidate in LightCandidates)
            {
                // 近い光源 (1 つの照明器具の複数の面や、光芒の板) は 1 つにまとめます。自列車のにじみ (頭の own 灯) とはまとめません
                // (駅の照明の色が急行灯・尾灯に混ざらないように)。
                bool merged = false;
                for (int i = own; i < ChosenLights.Count; i++)
                {
                    LightCandidate chosen = ChosenLights[i];
                    if (NVector3.DistanceSquared(chosen.Position, candidate.Position) > 2.25f) continue;
                    float total = chosen.Intensity + candidate.Intensity;
                    chosen.Color = (chosen.Color * chosen.Intensity + candidate.Color * candidate.Intensity) / Math.Max(total, 1e-4f);
                    chosen.Intensity = Math.Min(total, Settings.LocalLightIntensity * 3);
                    chosen.Range = Math.Max(chosen.Range, candidate.Range);
                    chosen.HalfDistance = Math.Max(chosen.HalfDistance, candidate.HalfDistance);
                    ChosenLights[i] = chosen;
                    merged = true;
                    break;
                }
                if (merged) continue;
                if (ChosenLights.Count >= limit) continue;
                ChosenLights.Add(candidate);
            }
        }

        /// <summary>
        /// 光の色です。自己発光の色 × テクスチャの平均の色を、いちばん明るい色が 1 になるようにそろえ、少し白へ寄せます。
        /// 規則で光源とした自己発光の無い照明器具 (lamp) は、器具の面の色 (拡散色 × テクスチャの平均の色) にします。自己発光の色では黒になるためです。
        /// </summary>
        private NVector3 LightColor(Device device, SubsetInfo subset, bool lamp)
        {
            if (float.IsNaN(subset.TextureColor.X))
            {
                subset.TextureColor = ComObjects.IsDisposed(subset.Texture) ? NVector3.One : TextureAverage(device, subset.Texture);
            }
            NVector3 source = lamp ? subset.Diffuse : subset.Emissive;
            NVector3 color = NVector3.Clamp(source, NVector3.Zero, NVector3.One) * subset.TextureColor;
            float peak = Math.Max(color.X, Math.Max(color.Y, color.Z));
            if (peak < 0.05f) return NVector3.One;
            return NVector3.Lerp(color / peak, NVector3.One, 0.25f);
        }

        /// <summary>
        /// テクスチャの平均の色です。いちばん小さい縮小版を、D3DX で 1 画素の A8R8G8B8 に写して読みます (DXT も読めます)。
        /// テクスチャごとに 1 回だけ行います。読めなければ白です。
        /// </summary>
        private NVector3 TextureAverage(Device device, Texture texture)
        {
            if (TextureAverages.TryGetValue(texture, out StrongBox<NVector3> cached)) return cached.Value;

            NVector3 average = NVector3.One;
            try
            {
                using (Surface source = texture.GetSurfaceLevel(Math.Max(0, texture.LevelCount - 1)))
                using (Surface pixel = Surface.CreateOffscreenPlain(device, 1, 1, Format.A8R8G8B8, Pool.SystemMemory))
                {
                    Surface.FromSurface(pixel, source, Filter.Box, 0);
                    DataRectangle locked = pixel.LockRectangle(LockFlags.ReadOnly);
                    try
                    {
                        var bytes = new byte[4];
                        locked.Data.Read(bytes, 0, 4);
                        average = new NVector3(bytes[2] / 255f, bytes[1] / 255f, bytes[0] / 255f);
                    }
                    finally
                    {
                        pixel.UnlockRectangle();
                    }
                }
            }
            catch (Exception)
            {
                average = NVector3.One;
            }
            TextureAverages.Add(texture, new StrongBox<NVector3>(average));
            return average;
        }

        // ---- 時刻による変化: 空の色 ----

        private PixelShader SkyShader;
        private readonly OverlayVertex[] SkyVertices = new OverlayVertex[4];

        /// <summary>自列車が駅のホームの範囲にいる度合い (0〜1) です。TunnelLighting = dark で、駅を路線の光のままにするのに使います。</summary>
        public float StationFactor { get; set; }

        /// <summary>
        /// トンネルの中 (日の差さない所) の度合い (0〜1) です。SunProbe の判定を数フレーム遅れで読んだものに、自列車の位置の区間の Underground (K_U、C_U) を重ねます
        /// (1 − saturate(判定 × K_U + C_U))。区間の外は判定のままです。
        /// </summary>
        public float UndergroundFactor => 1 - Math.Max(0f, Math.Min(1f, ProbeAbove * Frame.SunlitK + Frame.SunlitC));

        /// <summary>SunProbe の判定の地上らしさ smoothstep(0.1, 0.6, SunProbe) です (区間の値を重ねる前)。数フレーム遅れます。</summary>
        public float ProbeAbove => Smooth(0.1f, 0.6f, Probe.AboveGround);

        /// <summary>直前のフレームで、画面の深度が取れずに局所光を描けなかったかどうかです。</summary>
        private bool LocalLightsDepthMissing;

        /// <summary>局所光が描けないかどうかです (LocalLights = false、深度が取れない画面)。路線の指定の暗いトンネルで、空の光を残す量を決めるのに使います。</summary>
        public bool LocalLightsUnavailable => !Settings.LocalLights || LocalLightsDepthMissing;

        /// <summary>季節と時刻から太陽の位置を求めていて、時刻による変化を使うかどうかです。</summary>
        public bool DayCycleActive => Settings.DayCycle && !float.IsNaN(Settings.SunDeclination) && !double.IsNaN(SceneTimeHours);

        /// <summary>直前のフレームで求めた、太陽へ向かう向き (カメラ空間) です。時刻による変化を使わないときは null です。</summary>
        public NVector3? SunTowardCamera { get; private set; }

        /// <summary>
        /// 直射光の無い路線 (環境光だけで一様に照らす路線) で、環境光の一部を太陽に回しているかどうかです (FlatLightSun)。
        /// 真のあいだは、季節を指定していなくても、設定した向きの太陽で影を描きます。
        /// </summary>
        public bool FlatRoute { get; set; }

        /// <summary>
        /// 読み込んだマップが雨や雪のマップかどうかです (Map_rain.txt、Map-Wet.txt など、晴れ用と雨用を選ぶ路線)。
        /// 天候を路線に任せているあいだは、BveShadow が足す太陽まわりの効果 (直射光の無い路線の太陽、まぶしさ) を出しません。
        /// </summary>
        public bool RouteRainy { get; set; }

        /// <summary>
        /// 空 (背景) の絵に、太陽の高さに合わせた色を掛けます。夕方は地平線を橙に、夜は全体を暗い青にします。
        /// BVE は背景を描いたあと深度を消すので、深度が 1 のまま残っている画素だけに掛けます。
        /// </summary>
        /// <summary>
        /// 晴天の空に掛ける色です (地平線、天頂)。曇り空の灰色を、晴れた日の空の青へ寄せます。
        /// 明るさ (輝度) はほぼ 1 のままにして、もともと青い空が暗い鉄色にならないようにします。
        /// </summary>
        private static readonly NVector3 ClearHorizon = new NVector3(0.95f, 1.00f, 1.10f);
        private static readonly NVector3 ClearZenith = new NVector3(0.80f, 0.98f, 1.30f);

        private void RenderSky(Device device, SceneState scene, Surface target, Surface depth, Viewport viewport)
        {
            if (depth is null) return;
            bool cycle = DayCycleActive && !double.IsNaN(LastSunElevation);
            double elevation = cycle ? LastSunElevation : 60;
            NVector3 horizon = NVector3.One, zenith = NVector3.One;
            float glow = 0;
            if (cycle && !DayLight.IsFullDay(elevation))
            {
                DayLight.SkyColors(elevation, out horizon, out zenith);
                glow = DayLight.SunsetGlow(elevation);
            }

            // 晴天では、曇り空のテクスチャでも晴れた日らしく見えるよう、空を青空へ寄せます (ClearSky)。
            // 天頂ほど濃い青、地平線ほど淡くし、夕方 (太陽の高さ 25 度より下) から日没にかけて弱めます。
            if (Settings.Weather == WeatherKind.Clear && Settings.ClearSky > 0)
            {
                float day = Settings.ClearSky * Smooth(3f, 25f, (float)elevation);
                horizon *= NVector3.Lerp(NVector3.One, ClearHorizon, day);
                zenith *= NVector3.Lerp(NVector3.One, ClearZenith, day);
            }
            // 日中に近い (どちらの色も 1 で、太陽のまわりも明るくしない) ときは描きません。
            if (glow < 0.002f && NVector3.Distance(horizon, NVector3.One) < 0.002f && NVector3.Distance(zenith, NVector3.One) < 0.002f) return;
            // W バッファーでは、深度 1 の画素を見分けられないので描きません。
            if (scene.DepthMode == 2) return;

            if (SkyShader is null) SkyShader = ShaderSet.CompilePixelShader(device, "SkyTint.hlsl", "ps_3_0");

            NVector3 up = NVector3.UnitY;
            if (scene.HasStableSpace)
            {
                NMatrix m = scene.BlockFromCamera;
                up = NVector3.Normalize(new NVector3(m.M12, m.M22, m.M32));
            }

            SetTarget(device, target, depth, viewport);
            SetCommonStates(device, 1);
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.CullMode, (int)Cull.None);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            device.SetRenderState(RenderState.AlphaBlendEnable, true);
            device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
            device.SetRenderState(RenderState.SourceBlend, (int)Blend.DestinationColor);
            device.SetRenderState(RenderState.DestinationBlend, (int)Blend.SourceColor);
            device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue));

            NVector3 sun = scene.TowardLight;
            SetPixelConstant(device, 0, scene.Projection.XScale, scene.Projection.YScale, scene.Projection.Forward, 0);
            SetPixelConstant(device, 1, up.X, up.Y, up.Z, 0);
            SetPixelConstant(device, 2, sun.X, sun.Y, sun.Z, glow);
            SetPixelConstant(device, 3, horizon.X, horizon.Y, horizon.Z, 0);
            SetPixelConstant(device, 4, zenith.X, zenith.Y, zenith.Z, 0);
            SetPixelConstant(device, 5, 0.9f, 0.55f, 0.25f, 0);

            // 深度 1 の板です。深度テスト (以下) で、何も描かれていない画素 (空) だけを通します。
            SkyVertices[0] = new OverlayVertex(viewport.X, viewport.Y, 0, 0);
            SkyVertices[1] = new OverlayVertex(viewport.X + viewport.Width, viewport.Y, 1, 0);
            SkyVertices[2] = new OverlayVertex(viewport.X, viewport.Y + viewport.Height, 0, 1);
            SkyVertices[3] = new OverlayVertex(viewport.X + viewport.Width, viewport.Y + viewport.Height, 1, 1);
            for (int i = 0; i < 4; i++) SkyVertices[i].Position.Z = 1f;
            device.VertexShader = null;
            device.PixelShader = SkyShader;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, SkyVertices);
        }

        private void ReleaseLocalLightResources(bool dispose)
        {
            if (dispose)
            {
                LocalLightShader?.Dispose();
                SpotCasterShader?.Dispose();
                LightCompositeShader?.Dispose();
            }
            LocalLightShader = null;
            SpotCasterShader = null;
            LightCompositeShader = null;
            ReleaseSpotResources(dispose);
            TextureAverages = new ConditionalWeakTable<Texture, StrongBox<NVector3>>();
        }
    }
}
