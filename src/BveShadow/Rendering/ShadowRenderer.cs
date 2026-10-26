using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;

using BoundingSphere = BveShadow.Core.BoundingSphere;

using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 記録したモデルから影マップを作り、BVE が描いた画面に影を乗算で重ねます。
    /// </summary>
    internal sealed class ShadowRenderer : IDisposable
    {
        private const int MaxCascades = 4;

        private readonly ShadowSettings Settings;
        private readonly float[] Constant4 = new float[4];
        private readonly Matrix[] CascadeMatrices = new Matrix[MaxCascades];
        private readonly CascadeFit[] Fits = new CascadeFit[MaxCascades];
        private readonly float[] CascadeFar = new float[MaxCascades];
        private readonly float[] CascadeDepthBias = new float[MaxCascades];
        private readonly float[] CascadeNormalOffset = new float[MaxCascades];
        private readonly OverlayVertex[] QuadVertices = new OverlayVertex[4];
        private readonly Vector3[] TrainCorners = new Vector3[8];
        private readonly Vector3[] TrainVertices = new Vector3[36];
        private static readonly int[] TrainFaces = { 0, 1, 2, 0, 2, 3, 5, 4, 7, 5, 7, 6, 4, 0, 3, 4, 3, 7, 1, 5, 6, 1, 6, 2, 3, 2, 6, 3, 6, 7, 4, 5, 1, 4, 1, 0 };

        private Device OwnerDevice;
        private Capabilities DeviceCaps;
        private DeviceSurfaces DeviceSurfaces;
        private SurfaceLease[] ExtraTargets = Array.Empty<SurfaceLease>();
        private ShaderSet Caster;
        private ShaderSet Receiver;
        private PixelShader Overlay;
        private int FrameCount;
        private int StatsLogCount;
        private Texture MaskTexture;
        private Surface MaskSurface;
        private Surface MultisampleMaskSurface;
        private int MaskWidth;
        private int MaskHeight;
        private MultisampleType MaskMultisample;
        private int MaskMultisampleQuality;
        private PixelShader Composite;
        private Texture ShadowAtlas;
        private Surface ShadowSurface;
        private Surface ShadowDepth;
        private StateBlock SavedState;

        public ShadowRenderer(ShadowSettings settings, DiagnosticsCapture capture)
        {
            Settings = settings;
            Capture = capture;
        }

        private readonly DiagnosticsCapture Capture;

        public int LastCasterDraws { get; private set; }

        /// <summary>高すぎるため影の元から除いたモデルの数です。</summary>
        public int LastSkippedHighCasters { get; private set; }
        public int LastReceiverDraws { get; private set; }

        private bool HasLoggedFirstFrame;

        /// <summary>前のフレームで使った、地面に固定した座標系での光の向きです。影マップの位置を安定させるために使い回します。</summary>
        private NVector3? LatchedTravel;

        /// <summary>カスケード 1 枚の解像度です。GPU のテクスチャ上限に合わせて設定値より小さくなることがあります。</summary>
        private int Resolution;

        private int CascadeCount => Settings.CascadeDistances.Count;
        private int AtlasWidth => Resolution * CascadeCount;
        private int AtlasHeight => Resolution;

        public void Render(Device device, FrameRecorder frame)
        {
            IReadOnlyList<DrawRecord> draws = frame.Draws;
            if (draws.Count == 0) return;
            bool hasScene = TryReadScene(device, frame, out SceneState scene, out string reason);
            LogFirstFrame(frame, hasScene, scene, reason);
            if (!hasScene) return;

            EnsureResources(device);

            for (int i = 0; i < CascadeCount; i++)
            {
                float far = Settings.CascadeDistances[i];
                float near = i == 0 ? Math.Min(scene.Projection.Near, far * 0.5f) : Settings.CascadeDistances[i - 1];
                BoundingSphere slice = ShadowMath.SliceBoundingSphere(scene.Projection, near, far);

                // いちばん手前のカスケードは、カメラより後ろまで広げます。
                // 走行中に足元の数 m へ影が落ちないのを防ぎます。
                if (i == 0 && Settings.NearExtension > 0)
                {
                    slice = ShadowMath.ExtendBackward(slice, scene.Projection, Settings.NearExtension);
                }

                Fits[i] = ShadowMath.FitCascade(slice, scene.StableFromCamera, scene.LightRotation, Resolution, Settings.CasterBackDistance);
            }

            using (SurfaceLease targetLease = DeviceSurfaces.RenderTarget(0))
            using (SurfaceLease depthLease = DeviceSurfaces.DepthStencil())
            {
                Surface originalTarget = targetLease.Value;
                Surface originalDepth = depthLease.Value;
                Viewport originalViewport = device.Viewport;
                int capturedTargets = 0;
                SavedState.Capture();
                try
                {
                    for (int i = 0; i < ExtraTargets.Length; i++)
                    {
                        ExtraTargets[i] = DeviceSurfaces.RenderTarget(i + 1);
                        capturedTargets++;
                        if (ExtraTargets[i].Value != null) device.SetRenderTarget(i + 1, null);
                    }
                    RenderCasters(device, draws, scene);
                    SetTarget(device, originalTarget, originalDepth, originalViewport);

                    if (Capture.ShouldCapture())
                    {
                        RenderWithCapture(device, frame, scene, originalTarget, originalDepth, originalViewport);
                    }
                    else
                    {
                        RenderMask(device, draws, scene, Settings.DebugView, originalDepth, originalViewport, false);
                        SetTarget(device, originalTarget, null, originalViewport);
                        CompositeMask(device, originalViewport, Settings.DebugView >= 2);
                    }
                    if (Settings.ShowShadowMap) RenderOverlay(device, originalViewport);
                    LogStats(frame);
                }
                finally
                {
                    // ステートブロックはレンダーターゲットと深度面を保存しません。
                    // 先に元の面へ戻すと、サイズの違う影マップの深度面との組合せを避けられます。
                    try
                    {
                        SetTarget(device, originalTarget, originalDepth, originalViewport);
                        for (int i = 0; i < capturedTargets; i++) device.SetRenderTarget(i + 1, ExtraTargets[i].Value);
                    }
                    finally
                    {
                        try
                        {
                            SavedState.Apply();
                            device.Viewport = originalViewport;
                        }
                        finally
                        {
                            for (int i = 0; i < capturedTargets; i++)
                            {
                                ExtraTargets[i].Dispose();
                                ExtraTargets[i] = default;
                            }
                        }
                    }
                }
            }
        }

        private static void SetTarget(Device device, Surface target, Surface depth, Viewport viewport)
        {
            device.DepthStencilSurface = null;
            device.SetRenderTarget(0, target);
            device.DepthStencilSurface = depth;
            device.Viewport = viewport;
        }

        private bool TryReadScene(Device device, FrameRecorder frame, out SceneState scene, out string reason)
        {
            scene = default;
            reason = null;

            if (!device.IsLightEnabled(0))
            {
                reason = "ライト 0 が無効です。";
                return false;
            }
            Light light = device.GetLight(0);
            if (light.Type != LightType.Directional)
            {
                reason = $"ライト 0 が平行光源ではありません ({light.Type})。";
                return false;
            }

            NMatrix projectionMatrix = MatrixConvert.ToNumerics(device.GetTransform(TransformState.Projection));
            if (!CameraProjection.TryFrom(projectionMatrix, out CameraProjection projection))
            {
                reason = "透視投影の行列を読み取れません。";
                return false;
            }

            NMatrix view = MatrixConvert.ToNumerics(device.GetTransform(TransformState.View));
            NVector3 travel = ShadowMath.TransformDirection(new NVector3(light.Direction.X, light.Direction.Y, light.Direction.Z), view);
            if (travel.LengthSquared() < 1e-8f)
            {
                reason = "光源の向きが 0 です。";
                return false;
            }
            travel = NVector3.Normalize(travel);

            // 地面に固定した座標系で影マップの位置をそろえると、走行中の影のちらつきが減ります。
            // 原点から遠い座標では float の精度が足りないため、その場合はカメラ空間のまま使います。
            NMatrix cameraFromStable = frame.StructureView.HasValue ? frame.StructureView.Value * view : NMatrix.Identity;
            if (!NMatrix.Invert(cameraFromStable, out NMatrix stableFromCamera) || stableFromCamera.Translation.Length() > 10000)
            {
                stableFromCamera = NMatrix.Identity;
                cameraFromStable = NMatrix.Identity;
            }
            NVector3 travelStable = NVector3.Normalize(ShadowMath.TransformDirection(travel, stableFromCamera));

            // 路線の Light 構文を無視して、設定した向きの太陽にします。
            if (Settings.LightOverride)
            {
                double pitch = Settings.LightPitch * Math.PI / 180;
                double yaw = Settings.LightYaw * Math.PI / 180;
                var toLight = new NVector3(
                    (float)(Math.Cos(pitch) * Math.Sin(yaw)),
                    (float)Math.Sin(pitch),
                    (float)(Math.Cos(pitch) * Math.Cos(yaw)));
                travelStable = NVector3.Normalize(-toLight);
                travel = NVector3.Normalize(ShadowMath.TransformDirection(travelStable, cameraFromStable));
            }

            // 車体の動揺で光の向きがわずかに揺れると、影マップの位置合わせがずれて影の輪郭がちらつきます。
            // ほぼ同じ向きのあいだは前のフレームの値を使い回します。
            if (LatchedTravel.HasValue && NVector3.Dot(LatchedTravel.Value, travelStable) > 0.9998f)
            {
                travelStable = LatchedTravel.Value;
            }
            LatchedTravel = travelStable;

            Color4 ambient = new Color4(device.GetRenderState(RenderState.Ambient));
            bool fogEnabled = device.GetRenderState(RenderState.FogEnable) != 0
                && ((FogMode)device.GetRenderState(RenderState.FogTableMode) == FogMode.Linear || (FogMode)device.GetRenderState(RenderState.FogVertexMode) == FogMode.Linear);
            Capabilities caps = ReferenceEquals(device, OwnerDevice) && DeviceCaps != null ? DeviceCaps : device.Capabilities;

            scene = new SceneState
            {
                Projection = projection,
                ProjectionMatrix = projectionMatrix,
                StableFromCamera = stableFromCamera,
                LightRotation = ShadowMath.LightRotation(travelStable),
                TravelStable = travelStable,
                ViewMatrix = view,
                StructureView = frame.StructureView,
                RawLightDirection = new NVector3(light.Direction.X, light.Direction.Y, light.Direction.Z),
                ViewIsIdentity = view.IsIdentity,
                StableOffset = stableFromCamera.Translation,
                TowardLight = -travel,
                LightAmbient = new NVector3(light.Ambient.Red, light.Ambient.Green, light.Ambient.Blue),
                LightDiffuse = new NVector3(light.Diffuse.Red, light.Diffuse.Green, light.Diffuse.Blue),
                GlobalAmbient = new NVector3(ambient.Red, ambient.Green, ambient.Blue),
                DepthMode = device.GetRenderState(RenderState.ZEnable),
                SupportsDepthBias = (caps.RasterCaps & RasterCaps.DepthBias) != 0,
                SupportsSlopeBias = (caps.RasterCaps & RasterCaps.SlopeScaleDepthBias) != 0,
                FogEnabled = fogEnabled,
                FogStart = IntBitsToFloat(device.GetRenderState(RenderState.FogStart)),
                FogEnd = IntBitsToFloat(device.GetRenderState(RenderState.FogEnd)),
            };
            return true;
        }

        private void RenderCasters(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene)
        {
            device.SetTexture(0, null);
            device.SetTexture(1, null);
            SetTarget(device, ShadowSurface, ShadowDepth, new Viewport(0, 0, AtlasWidth, AtlasHeight, 0, 1));
            device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 1, 1, 1), 1, 0);

            SetCommonStates(device, 1);
            device.SetRenderState(RenderState.ZWriteEnable, true);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.CullMode, Cull.None);
            device.SetRenderState(RenderState.ColorWriteEnable, ColorWriteEnable.Red);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            SetSampler(device, 0, TextureFilter.Linear, TextureAddress.Wrap);

            int drawCount = 0;
            int skipped = 0;
            UpdateOwnTrainGeometry(scene);
            for (int cascade = 0; cascade < CascadeCount; cascade++)
            {
                device.Viewport = new Viewport(cascade * Resolution, 0, Resolution, Resolution, 0, 1);
                CascadeFit fit = Fits[cascade];

                // 影マップの 1 テクセルより小さい物体は、描いても影の形になりません。
                // 遠いカスケードほど効き、描画の回数を大きく減らせます。
                float minRadius = fit.TexelSize(Resolution) * 0.75f;

                for (int drawIndex = 0; drawIndex < draws.Count; drawIndex++)
                {
                    DrawRecord draw = draws[drawIndex];
                    ModelInfo model = draw.Model;
                    if (model.Mesh.Disposed || !model.CanCast) continue;

                    // 空や雲の板は、カメラのはるか上に広がっていて影マップを埋めつくすので除きます。
                    if (!model.ForceCast && Settings.CasterMaxHeight > 0 && model.MinCameraHeight(draw.ModelToCamera) > Settings.CasterMaxHeight)
                    {
                        skipped++;
                        continue;
                    }

                    BoundingSphere bounds = model.LocalBounds.Transform(draw.ModelToCamera);
                    if (bounds.Radius < minRadius) continue;
                    if (!ShadowMath.IntersectsCascade(bounds, fit)) continue;

                    Caster.Apply(device, model.Variant);
                    device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * fit.CameraToClip));

                    foreach (SubsetInfo subset in model.Subsets)
                    {
                        // ほぼ透明な面は影を落としません。ガラス屋根のように少し透ける面は落とします。
                        if (subset.Alpha < (Settings.CastFromTranslucent ? 0.05f : Settings.AlphaThreshold)) continue;
                        if (!model.ForceCast && subset.IsCutout && (Settings.CutoutShadow == CutoutShadowMode.None || Settings.CutoutShadow == CutoutShadowMode.ReceiveOnly)) continue;

                        Texture casterTexture = subset.Texture is null || subset.Texture.Disposed ? null : subset.Texture;
                        device.SetTexture(0, casterTexture);
                        // BVE がアルファテストをしていたときだけ、同じ基準値で抜きます。
                        SetPixelConstant(device, 4, casterTexture is null ? 0 : draw.AlphaRef, subset.Alpha, 0, 0);
                        model.Mesh.DrawSubset(subset.Index);
                        drawCount++;
                    }
                }

                RenderOwnTrain(device, fit);
            }

            LastCasterDraws = drawCount;
            LastSkippedHighCasters = skipped / Math.Max(1, CascadeCount);
        }

        /// <summary>
        /// 自分の列車を箱として影マップに描きます。BVE は自車を描かないため、そのままでは足元に影が出ません。
        /// 箱はカメラ空間で作ります。運転台から見た車体のおおよその位置です。
        /// </summary>
        private void UpdateOwnTrainGeometry(SceneState scene)
        {
            if (!Settings.OwnTrainShadow || Settings.OwnTrainLength <= 0) return;

            float rail = -scene.StableOffset.Y;
            float x1 = Settings.OwnTrainWidth * 0.5f;
            float x0 = -x1;
            float y0 = rail + 0.45f;
            float y1 = rail + Settings.OwnTrainHeight;
            float z1 = Settings.OwnTrainNose;
            float z0 = z1 - Settings.OwnTrainLength;

            TrainCorners[0] = new Vector3(x0, y0, z0);
            TrainCorners[1] = new Vector3(x1, y0, z0);
            TrainCorners[2] = new Vector3(x1, y1, z0);
            TrainCorners[3] = new Vector3(x0, y1, z0);
            TrainCorners[4] = new Vector3(x0, y0, z1);
            TrainCorners[5] = new Vector3(x1, y0, z1);
            TrainCorners[6] = new Vector3(x1, y1, z1);
            TrainCorners[7] = new Vector3(x0, y1, z1);
            for (int i = 0; i < TrainFaces.Length; i++) TrainVertices[i] = TrainCorners[TrainFaces[i]];
        }

        private void RenderOwnTrain(Device device, CascadeFit fit)
        {
            if (!Settings.OwnTrainShadow || Settings.OwnTrainLength <= 0) return;

            Caster.Apply(device, 0);
            device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(fit.CameraToClip));
            SetPixelConstant(device, 4, 0, 1, 0, 0);
            device.SetTexture(0, null);
            device.VertexFormat = VertexFormat.Position;
            device.DrawUserPrimitives(PrimitiveType.TriangleList, TrainVertices.Length / 3, TrainVertices);
        }

        private void RenderReceivers(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene, int debugView, bool ignoreDepth = false)
        {
            // BVE が W バッファーを使っている場合、Z バッファーに切り替えると深度が一致せず、影がまったく出ません。
            SetCommonStates(device, ignoreDepth ? 0 : (scene.DepthMode == 2 ? 2 : 1));
            device.SetRenderState(RenderState.ZWriteEnable, false);
            // 影マスクへ書くので、ここでは合成しません。重なった面は後から描いたものが残ります。
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
            device.SetRenderState(RenderState.SourceBlend, Blend.Zero);
            device.SetRenderState(RenderState.DestinationBlend, Blend.SourceColor);
            device.SetRenderState(RenderState.BlendOperation, BlendOperation.Add);
            device.SetRenderState(RenderState.ColorWriteEnable, ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue);
            device.SetRenderState(RenderState.DepthBias, Settings.ReceiverDepthBias);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, Settings.ReceiverSlopeBias);
            SetSampler(device, 0, TextureFilter.Linear, TextureAddress.Wrap);
            SetSampler(device, 1, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(1, ShadowAtlas);

            UploadReceiverFrameConstants(device, scene, debugView);

            float maxDistance = Settings.CascadeDistances[CascadeCount - 1];
            Cull currentCull = (Cull)(-1);
            int drawCount = 0;

            for (int drawIndex = 0; drawIndex < draws.Count; drawIndex++)
            {
                DrawRecord draw = draws[drawIndex];
                ModelInfo model = draw.Model;
                if (model.Mesh.Disposed || !model.CanReceive) continue;

                BoundingSphere bounds = model.LocalBounds.Transform(draw.ModelToCamera);
                if (!ShadowMath.IntersectsView(bounds, scene.Projection, maxDistance)) continue;

                if (draw.CullMode != currentCull)
                {
                    device.SetRenderState(RenderState.CullMode, draw.CullMode);
                    currentCull = draw.CullMode;
                }

                Receiver.Apply(device, model.Variant);
                device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * scene.ProjectionMatrix));
                device.SetVertexShaderConstant(4, MatrixConvert.ToSlimDX(draw.ModelToCamera));

                foreach (SubsetInfo subset in model.Subsets)
                {
                    // 半透明の面も影を受けます。薄くする割合はマテリアルとテクスチャのアルファから求めます。
                    // 抜けのあるテクスチャの板は、設定によって影を受けません。
                    if (!model.ForceReceive && subset.IsCutout && (Settings.CutoutShadow == CutoutShadowMode.None || Settings.CutoutShadow == CutoutShadowMode.CastOnly)) continue;

                    NVector3 baseTerm = LightingModel.BaseTerm(subset.Emissive, subset.Ambient, scene.GlobalAmbient, scene.LightAmbient);
                    NVector3 directTerm = LightingModel.DirectTerm(subset.Diffuse, scene.LightDiffuse);

                    Texture texture = subset.Texture is null || subset.Texture.Disposed ? null : subset.Texture;
                    device.SetTexture(0, texture);
                    SetPixelConstant(device, 20, baseTerm.X, baseTerm.Y, baseTerm.Z, subset.Alpha);
                    SetPixelConstant(device, 21, directTerm.X, directTerm.Y, directTerm.Z, texture is null ? 0 : 1);
                    SetPixelConstant(device, 23, scene.FogEnabled ? 1 : 0, scene.FogStart, scene.FogEnd, texture is null ? 0 : draw.AlphaRef);
                    model.Mesh.DrawSubset(subset.Index);
                    drawCount++;
                }
            }

            LastReceiverDraws = drawCount;
        }

        /// <summary>
        /// 画面ぶんの影マスクへ、影の比率を描きます。
        /// 同じ面が何度も描かれても暗さが掛け算されないよう、重ね描きはここで 1 枚にまとめます。
        /// </summary>
        private void RenderMask(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene, int debugView, Surface depth, Viewport viewport, bool ignoreDepth)
        {
            device.SetTexture(0, null);
            SetTarget(device, MultisampleMaskSurface ?? MaskSurface, depth, viewport);
            device.Clear(ClearFlags.Target, new Color4(1, 1, 1, 1), 1, 0);

            RenderReceivers(device, draws, scene, debugView, ignoreDepth);
            if (MultisampleMaskSurface != null)
            {
                device.StretchRectangle(MultisampleMaskSurface, MaskSurface, TextureFilter.None);
            }
        }

        /// <summary>影マスクを画面へ掛けます。調査用表示のときは、そのまま置き換えます。</summary>
        private void CompositeMask(Device device, Viewport viewport, bool replace)
        {
            // マスクはターゲット全体の大きさです。部分ビューポートでも同じ画素を参照します。
            float u0 = (float)viewport.X / MaskWidth;
            float v0 = (float)viewport.Y / MaskHeight;
            float u1 = (float)(viewport.X + viewport.Width) / MaskWidth;
            float v1 = (float)(viewport.Y + viewport.Height) / MaskHeight;
            SetQuad(viewport.X, viewport.Y, viewport.Width, viewport.Height, u0, v0, u1, v1);

            device.SetRenderState(RenderState.ZEnable, 0);
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.CullMode, Cull.None);
            device.SetRenderState(RenderState.FogEnable, false);
            device.SetRenderState(RenderState.Lighting, false);
            device.SetRenderState(RenderState.StencilEnable, false);
            device.SetRenderState(RenderState.ScissorTestEnable, false);
            device.SetRenderState(RenderState.ClipPlaneEnable, 0);
            device.SetRenderState(RenderState.SrgbWriteEnable, false);
            device.SetRenderState(RenderState.FillMode, FillMode.Solid);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            device.SetRenderState(RenderState.ColorWriteEnable, ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue);
            device.SetRenderState(RenderState.AlphaTestEnable, false);
            device.SetRenderState(RenderState.AlphaBlendEnable, !replace);
            device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
            device.SetRenderState(RenderState.SourceBlend, Blend.Zero);
            device.SetRenderState(RenderState.DestinationBlend, Blend.SourceColor);
            device.SetRenderState(RenderState.BlendOperation, BlendOperation.Add);
            SetSampler(device, 0, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(0, MaskTexture);
            device.VertexShader = null;
            device.PixelShader = Composite;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, QuadVertices);
        }

        private void UploadReceiverFrameConstants(Device device, SceneState scene, int debugView)
        {
            int count = CascadeCount;
            float[] far = CascadeFar;
            float[] depthBias = CascadeDepthBias;
            float[] normalOffset = CascadeNormalOffset;

            for (int i = 0; i < MaxCascades; i++)
            {
                int source = Math.Min(i, count - 1);
                CascadeFit fit = Fits[source];

                CascadeMatrices[i] = MatrixConvert.ToSlimDX(fit.CameraToClip * ShadowMath.ClipToAtlas(source, count));
                far[i] = i < count ? Settings.CascadeDistances[i] : 1e9f;
                depthBias[i] = Settings.DepthBias / fit.DepthRange;
                normalOffset[i] = Settings.NormalOffset * fit.TexelSize(Resolution);
            }

            // 配列で渡すと 1 枚分のレジスターしか書き込まれないため、1 枚ずつ送ります。
            for (int i = 0; i < MaxCascades; i++) device.SetPixelShaderConstant(i * 4, CascadeMatrices[i]);
            SetPixelConstant(device, 16, far[0], far[1], far[2], far[3]);
            SetPixelConstant(device, 17, depthBias[0], depthBias[1], depthBias[2], depthBias[3]);
            SetPixelConstant(device, 18, normalOffset[0], normalOffset[1], normalOffset[2], normalOffset[3]);
            SetPixelConstant(device, 19, scene.TowardLight.X, scene.TowardLight.Y, scene.TowardLight.Z, 0);

            float fadeEnd = Settings.CascadeDistances[count - 1];
            float fadeStart = fadeEnd * (1 - Settings.FadeRange);
            SetPixelConstant(device, 22, Settings.Strength, fadeStart, fadeEnd, Settings.AlphaThreshold);
            SetPixelConstant(device, 24, AtlasWidth, AtlasHeight, count, Settings.Softness);
            SetPixelConstant(device, 25, scene.Projection.Forward, 0, 0, 0);
            SetPixelConstant(device, 26, debugView, 0, 0, 0);
            SetPixelConstant(device, 27, Fits[Math.Min(0, count - 1)].DepthRange, Fits[Math.Min(1, count - 1)].DepthRange, Fits[Math.Min(2, count - 1)].DepthRange, Fits[Math.Min(3, count - 1)].DepthRange);
            SetPixelConstant(device, 28, Settings.Darkness, Settings.AmbientDarkness, Settings.MinBrightness, Settings.ShadowTint);
        }

        /// <param name="zEnable">D3DRS_ZENABLE の値です。1 は Z バッファー、2 は W バッファーを使います。</param>
        private static void SetCommonStates(Device device, int zEnable)
        {
            device.SetRenderState(RenderState.ZEnable, zEnable);
            device.SetRenderState(RenderState.ZFunc, Compare.LessEqual);
            device.SetRenderState(RenderState.AlphaTestEnable, false);
            device.SetRenderState(RenderState.FogEnable, false);
            device.SetRenderState(RenderState.Lighting, false);
            device.SetRenderState(RenderState.StencilEnable, false);
            device.SetRenderState(RenderState.ScissorTestEnable, false);
            device.SetRenderState(RenderState.ClipPlaneEnable, 0);
            device.SetRenderState(RenderState.SrgbWriteEnable, false);
            device.SetRenderState(RenderState.FillMode, FillMode.Solid);
        }

        private static void SetSampler(Device device, int sampler, TextureFilter filter, TextureAddress address)
        {
            device.SetSamplerState(sampler, SamplerState.MinFilter, filter);
            device.SetSamplerState(sampler, SamplerState.MagFilter, filter);
            device.SetSamplerState(sampler, SamplerState.MipFilter, filter == TextureFilter.Point ? TextureFilter.None : TextureFilter.Linear);
            device.SetSamplerState(sampler, SamplerState.AddressU, address);
            device.SetSamplerState(sampler, SamplerState.AddressV, address);
            device.SetSamplerState(sampler, SamplerState.SrgbTexture, 0);
            device.SetSamplerState(sampler, SamplerState.MipMapLodBias, 0f);
            device.SetSamplerState(sampler, SamplerState.MaxMipLevel, 0);
        }

        private void SetPixelConstant(Device device, int register, float x, float y, float z, float w)
        {
            Constant4[0] = x;
            Constant4[1] = y;
            Constant4[2] = z;
            Constant4[3] = w;
            device.SetPixelShaderConstant(register, Constant4);
        }

        private void EnsureResources(Device device)
        {
            if (!ReferenceEquals(device, OwnerDevice))
            {
                Dispose();
                OwnerDevice = device;
                DeviceCaps = device.Capabilities;
                DeviceSurfaces = new DeviceSurfaces(device);
                ExtraTargets = new SurfaceLease[Math.Max(0, DeviceCaps.SimultaneousRTCount - 1)];
            }

            if (Caster is null) Caster = ShaderSet.Compile(device, "ShadowCaster.hlsl");
            if (Receiver is null) Receiver = ShaderSet.Compile(device, "ShadowReceiver.hlsl");
            if (Overlay is null && Settings.ShowShadowMap) Overlay = ShaderSet.CompilePixelShader(device, "ShadowOverlay.hlsl");

            if (ShadowAtlas is null)
            {
                Capabilities caps = DeviceCaps;
                int limit = Math.Min(caps.MaxTextureWidth / CascadeCount, caps.MaxTextureHeight);
                Resolution = Math.Min(Settings.Resolution, limit);
                if (Resolution <= 0) throw new NotSupportedException("GPU のテクスチャ上限では影マップを作れません。");
                if (Resolution < Settings.Resolution)
                {
                    Log.Write($"GPU のテクスチャ上限 ({caps.MaxTextureWidth}×{caps.MaxTextureHeight}px) に合わせ、影マップの解像度を {Resolution}px にしました。");
                }

                Texture atlas = null;
                Surface surface = null;
                Surface depth = null;
                try
                {
                    atlas = new Texture(device, AtlasWidth, AtlasHeight, 1, Usage.RenderTarget, Format.R32F, Pool.Default);
                    surface = atlas.GetSurfaceLevel(0);
                    depth = Surface.CreateDepthStencil(device, AtlasWidth, AtlasHeight, Format.D24X8, MultisampleType.None, 0, true);
                    ShadowAtlas = atlas;
                    ShadowSurface = surface;
                    ShadowDepth = depth;
                }
                catch
                {
                    depth?.Dispose();
                    surface?.Dispose();
                    atlas?.Dispose();
                    throw;
                }
            }

            if (SavedState is null) SavedState = new StateBlock(device, StateBlockType.All);

            if (Composite is null) Composite = ShaderSet.CompilePixelShader(device, "ShadowComposite.hlsl");

            using (SurfaceLease target = DeviceSurfaces.RenderTarget(0))
            {
                SurfaceDescription desc = target.Value.Description;
                if (MaskTexture is null || MaskWidth != desc.Width || MaskHeight != desc.Height
                    || MaskMultisample != desc.MultisampleType || MaskMultisampleQuality != desc.MultisampleQuality)
                {
                    Texture texture = null;
                    Surface surface = null;
                    Surface multisample = null;
                    try
                    {
                        texture = new Texture(device, desc.Width, desc.Height, 1, Usage.RenderTarget, Format.X8R8G8B8, Pool.Default);
                        surface = texture.GetSurfaceLevel(0);
                        if (desc.MultisampleType != MultisampleType.None)
                        {
                            multisample = Surface.CreateRenderTarget(device, desc.Width, desc.Height, Format.X8R8G8B8, desc.MultisampleType, desc.MultisampleQuality, false);
                        }
                    }
                    catch
                    {
                        multisample?.Dispose();
                        surface?.Dispose();
                        texture?.Dispose();
                        throw;
                    }
                    ReleaseMaskResources();
                    MaskTexture = texture;
                    MaskSurface = surface;
                    MultisampleMaskSurface = multisample;
                    MaskWidth = desc.Width;
                    MaskHeight = desc.Height;
                    MaskMultisample = desc.MultisampleType;
                    MaskMultisampleQuality = desc.MultisampleQuality;
                }
            }
        }

        /// <summary>影を重ねる前後の画面、調査用表示、影マップ、モデルの一覧を保存しながら描きます。</summary>
        private void RenderWithCapture(Device device, FrameRecorder frame, SceneState scene, Surface originalTarget, Surface originalDepth, Viewport viewport)
        {
            string directory;
            try
            {
                directory = Capture.CreateDirectory();
            }
            catch (Exception ex)
            {
                Log.Write("調査データのフォルダーを作れませんでした。", ex);
                RenderMask(device, frame.Draws, scene, Settings.DebugView, originalDepth, viewport, false);
                SetTarget(device, originalTarget, null, viewport);
                CompositeMask(device, viewport, Settings.DebugView >= 2);
                return;
            }

            bool composited = false;
            int receiverDraws = LastReceiverDraws;
            Surface copy = null;
            Surface noDepthCopy = null;
            var notes = new System.Text.StringBuilder();
            try
            {
                SurfaceDescription desc = originalTarget.Description;
                notes.AppendLine($"画面: {desc.Width}x{desc.Height}、形式 {desc.Format}、マルチサンプル {desc.MultisampleType}");

                if (desc.MultisampleType == MultisampleType.None)
                {
                    copy = Surface.CreateRenderTarget(device, desc.Width, desc.Height, desc.Format, MultisampleType.None, 0, false);
                    device.StretchRectangle(originalTarget, copy, TextureFilter.None);
                    noDepthCopy = Surface.CreateRenderTarget(device, desc.Width, desc.Height, desc.Format, MultisampleType.None, 0, false);
                    device.StretchRectangle(originalTarget, noDepthCopy, TextureFilter.None);
                }

                DiagnosticsCapture.SaveColorSurface(device, originalTarget, Path.Combine(directory, "1_shadow_off.png"));

                RenderMask(device, frame.Draws, scene, Settings.DebugView, originalDepth, viewport, false);
                receiverDraws = LastReceiverDraws;
                SetTarget(device, originalTarget, null, viewport);
                CompositeMask(device, viewport, Settings.DebugView >= 2);
                composited = true;
                DiagnosticsCapture.SaveColorSurface(device, originalTarget, Path.Combine(directory, "2_shadow_on.png"));

                if (copy != null)
                {
                    // カスケードと影の判定を色で表した画面です。
                    RenderMask(device, frame.Draws, scene, 1, originalDepth, viewport, false);
                    SetTarget(device, copy, null, viewport);
                    CompositeMask(device, viewport, false);
                    DiagnosticsCapture.SaveColorSurface(device, copy, Path.Combine(directory, "3_debug_view.png"));

                    // 深度テストを行わずに描いたものです。2 で影が出ず 5 で出るなら、影は深度テストで落ちています。
                    RenderMask(device, frame.Draws, scene, Settings.DebugView, originalDepth, viewport, true);
                    SetTarget(device, noDepthCopy, null, viewport);
                    CompositeMask(device, viewport, Settings.DebugView >= 2);
                    DiagnosticsCapture.SaveColorSurface(device, noDepthCopy, Path.Combine(directory, "5_no_depth_test.png"));
                }
                else
                {
                    notes.AppendLine("マルチサンプルの画面なので、調査用表示 (3_debug_view.png) と深度テストなしの画面 (5_no_depth_test.png) は保存していません。");
                }

                // 光源から見えている割合だけを表した画面です。影マスクをそのまま保存します。
                RenderMask(device, frame.Draws, scene, 2, originalDepth, viewport, false);
                DiagnosticsCapture.SaveColorSurface(device, MaskSurface, Path.Combine(directory, "6_visibility.png"));

                DiagnosticsCapture.SaveDepthSurface(device, ShadowSurface, Path.Combine(directory, "4_shadow_map.png"), CascadeCount, out float minDepth, out int covered);
                notes.AppendLine($"影マップ: {AtlasWidth}x{AtlasHeight}、物体が写った画素 {covered} 個 ({100.0 * covered / ((double)AtlasWidth * AtlasHeight):0.##}%)、最小深度 {minDepth:0.#####}");
            }
            catch (Exception ex)
            {
                notes.AppendLine("保存の途中で失敗しました: " + ex);
            }
            finally
            {
                try
                {
                    SetTarget(device, originalTarget, originalDepth, viewport);
                    LastReceiverDraws = receiverDraws;
                }
                finally
                {
                    copy?.Dispose();
                    noDepthCopy?.Dispose();
                }
            }

            if (!composited)
            {
                RenderMask(device, frame.Draws, scene, Settings.DebugView, originalDepth, viewport, false);
                SetTarget(device, originalTarget, null, viewport);
                CompositeMask(device, viewport, Settings.DebugView >= 2);
            }

            try
            {
                WriteSceneReport(Path.Combine(directory, "scene.txt"), frame, scene, notes.ToString());
                WriteDrawList(Path.Combine(directory, "draws.csv"), frame.Draws, scene);
                Log.Write($"調査データを保存しました: {directory}");
            }
            catch (Exception ex)
            {
                Log.Write("調査データの書き出しに失敗しました。", ex);
            }
        }

        private void WriteSceneReport(string path, FrameRecorder frame, SceneState scene, string notes)
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine($"BveShadow 調査データ {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            text.AppendLine();
            text.AppendLine($"Model.Draw の呼び出し: 合計 {frame.TotalCalls}、記録 {frame.Draws.Count}、半透明パス {frame.TransparentPassCalls}、背景 {frame.SuppressedCalls}、未対応のモデル {frame.UnsupportedModelCalls}");
            text.AppendLine($"影マップの描画 {LastCasterDraws} 回、影の重ね描き {LastReceiverDraws} 回、高すぎて除いたモデル {LastSkippedHighCasters} 件 (上限 {Settings.CasterMaxHeight} m)");
            text.Append(notes);
            text.AppendLine();
            text.AppendLine($"投影: Near {scene.Projection.Near:0.####} m、Far {scene.Projection.Far:0.#} m、XScale {scene.Projection.XScale:0.####}、YScale {scene.Projection.YScale:0.####}、前方の符号 {scene.Projection.Forward}");
            text.AppendLine("投影行列:" + Environment.NewLine + Fmt(scene.ProjectionMatrix));
            text.AppendLine("D3D のビュー行列:" + Environment.NewLine + Fmt(scene.ViewMatrix));
            text.AppendLine("構造物のビュー行列:" + Environment.NewLine + (scene.StructureView.HasValue ? Fmt(scene.StructureView.Value) : "未取得"));
            text.AppendLine("安定空間 ← カメラ:" + Environment.NewLine + Fmt(scene.StableFromCamera));
            text.AppendLine($"ライト 0 の Direction (D3D の値): {Fmt(scene.RawLightDirection)}");
            text.AppendLine($"光源へ向かう方向 (カメラ空間): {Fmt(scene.TowardLight)}");
            text.AppendLine($"光の進む向き (安定空間): {Fmt(scene.TravelStable)}");
            text.AppendLine($"ライト Diffuse {Fmt(scene.LightDiffuse)}、Ambient {Fmt(scene.LightAmbient)}、環境光 {Fmt(scene.GlobalAmbient)}");
            text.AppendLine($"深度: {DepthModeName(scene.DepthMode)}、DEPTHBIAS {(scene.SupportsDepthBias ? "対応" : "非対応")}、SLOPESCALEDEPTHBIAS {(scene.SupportsSlopeBias ? "対応" : "非対応")}");
            text.AppendLine($"フォグ: {(scene.FogEnabled ? $"{scene.FogStart:0.#}〜{scene.FogEnd:0.#} m" : "なし")}");
            text.AppendLine();
            for (int i = 0; i < CascadeCount; i++)
            {
                text.AppendLine($"カスケード {i}: 〜{Settings.CascadeDistances[i]} m、半幅 {Fits[i].HalfExtent:0.###} m、深度の長さ {Fits[i].DepthRange:0.###} m、1px {Fits[i].TexelSize(Resolution) * 100:0.###} cm");
                text.AppendLine("カメラ → 光源クリップ:" + Environment.NewLine + Fmt(Fits[i].CameraToClip));
            }
            File.WriteAllText(path, text.ToString(), System.Text.Encoding.UTF8);
        }

        private void WriteDrawList(string path, IReadOnlyList<DrawRecord> draws, SceneState scene)
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine("index,model_id,vertices,subsets,translucent_subsets,textured_subsets,min_alpha,has_normal,has_uv,cull,lighting,center_x,center_y,center_z,radius,in_view,cascades,emissive_max,zenable,zwrite,zfunc,min_y,alpha_ref,alpha_blend,cutout_subsets,name");
            float maxDistance = Settings.CascadeDistances[CascadeCount - 1];

            for (int i = 0; i < draws.Count; i++)
            {
                DrawRecord draw = draws[i];
                ModelInfo model = draw.Model;
                BoundingSphere bounds = model.LocalBounds.Transform(draw.ModelToCamera);

                int translucent = 0, textured = 0, cutout = 0;
                float minAlpha = 1, emissiveMax = 0;
                foreach (SubsetInfo subset in model.Subsets)
                {
                    if (subset.IsTranslucent) translucent++;
                    if (subset.Texture != null) textured++;
                    if (subset.IsCutout) cutout++;
                    minAlpha = Math.Min(minAlpha, subset.Alpha);
                    emissiveMax = Math.Max(emissiveMax, Math.Max(subset.Emissive.X, Math.Max(subset.Emissive.Y, subset.Emissive.Z)));
                }

                int cascades = 0;
                for (int c = 0; c < CascadeCount; c++)
                {
                    if (ShadowMath.IntersectsCascade(bounds, Fits[c])) cascades |= 1 << c;
                }

                string F(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                text.AppendLine(string.Join(",",
                    i, model.Id, model.Mesh.Disposed ? -1 : model.Mesh.VertexCount, model.Subsets.Length, translucent, textured, F(minAlpha),
                    model.HasNormal ? 1 : 0, model.HasUv ? 1 : 0, draw.CullMode, draw.Lighting ? 1 : 0,
                    F(bounds.Center.X), F(bounds.Center.Y), F(bounds.Center.Z), F(bounds.Radius),
                    ShadowMath.IntersectsView(bounds, scene.Projection, maxDistance) ? 1 : 0, cascades, F(emissiveMax),
                    draw.ZEnable, draw.ZWrite ? 1 : 0, draw.ZFunc, F(model.MinCameraHeight(draw.ModelToCamera)), F(draw.AlphaRef), draw.AlphaBlend ? 1 : 0, cutout,
                    model.Name.Replace(',', ' ')));
            }
            File.WriteAllText(path, text.ToString(), System.Text.Encoding.UTF8);
        }

        /// <summary>D3DRS_ZENABLE の値を名前にします。</summary>
        private static string DepthModeName(int mode)
        {
            switch (mode)
            {
                case 0: return "無効";
                case 1: return "Z バッファー";
                case 2: return "W バッファー";
                default: return "不明 (" + mode + ")";
            }
        }

        private static string Fmt(NVector3 v) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.#####}, {1:0.#####}, {2:0.#####}", v.X, v.Y, v.Z);

        private static string Fmt(NMatrix m) => string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "  {0,12:0.######} {1,12:0.######} {2,12:0.######} {3,12:0.######}\n  {4,12:0.######} {5,12:0.######} {6,12:0.######} {7,12:0.######}\n  {8,12:0.######} {9,12:0.######} {10,12:0.######} {11,12:0.######}\n  {12,12:0.######} {13,12:0.######} {14,12:0.######} {15,12:0.######}",
            m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);

        private void LogFirstFrame(FrameRecorder frame, bool hasScene, SceneState scene, string reason)
        {
            if (HasLoggedFirstFrame) return;
            HasLoggedFirstFrame = true;

            string structureView = frame.StructureView.HasValue ? "取得済み" : "未取得 (カメラ空間で計算)";
            if (hasScene)
            {
                Log.Write($"最初のフレーム: 記録したモデル {frame.Draws.Count} 件、カメラの描画範囲 {scene.Projection.Near:0.###}〜{scene.Projection.Far:0.#} m、"
                    + $"光源へ向かう方向 (カメラ空間) {scene.TowardLight.X:0.###}, {scene.TowardLight.Y:0.###}, {scene.TowardLight.Z:0.###}、フォグ {(scene.FogEnabled ? $"{scene.FogStart:0.#}〜{scene.FogEnd:0.#} m" : "なし")}、構造物のビュー行列 {structureView}。");
                Log.Write($"最初のフレーム (詳細): 光の進む向き (地面に固定した座標系) {scene.TravelStable.X:0.###}, {scene.TravelStable.Y:0.###}, {scene.TravelStable.Z:0.###}、"
                    + $"D3D のビュー行列 {(scene.ViewIsIdentity ? "単位行列" : "単位行列以外")}、カメラの位置 (地面に固定した座標系) {scene.StableOffset.X:0.##}, {scene.StableOffset.Y:0.##}, {scene.StableOffset.Z:0.##}、"
                    + $"深度 {DepthModeName(scene.DepthMode)}、深度補正 {(scene.SupportsDepthBias ? "対応" : "非対応")}・傾き補正 {(scene.SupportsSlopeBias ? "対応" : "非対応")}。");
            }
            else
            {
                Log.Write($"最初のフレーム: 影を描けません。{reason} 記録したモデル {frame.Draws.Count} 件、構造物のビュー行列 {structureView}。");
            }
        }

        /// <summary>シナリオを開き直したときに、最初のフレームの記録をもう一度書き出します。</summary>
        public void ResetDiagnostics()
        {
            HasLoggedFirstFrame = false;
            LatchedTravel = null;
            FrameCount = 0;
            StatsLogCount = 0;
        }

        /// <summary>約 10 秒ごとに 5 回まで、描画件数とカスケードの大きさを記録します。</summary>
        private void LogStats(FrameRecorder frame)
        {
            FrameCount++;
            if (StatsLogCount >= 5 || FrameCount % 600 != 1) return;
            StatsLogCount++;

            var extents = new string[CascadeCount];
            for (int i = 0; i < CascadeCount; i++)
            {
                extents[i] = $"半幅 {Fits[i].HalfExtent:0.#} m・1px {Fits[i].TexelSize(Resolution) * 100:0.##} cm";
            }
            Log.Write($"フレーム {FrameCount}: 記録 {frame.Draws.Count} 件、影マップの描画 {LastCasterDraws} 回、影の重ね描き {LastReceiverDraws} 回、カスケード [{string.Join(" / ", extents)}]。");
        }

        private struct OverlayVertex
        {
            public Vector4 Position;
            public Vector2 TexCoord;

            public OverlayVertex(float x, float y, float u, float v)
            {
                Position = new Vector4(x - 0.5f, y - 0.5f, 0, 1);
                TexCoord = new Vector2(u, v);
            }
        }

        /// <summary>調査用: 影マップアトラスを画面の左上に表示します。</summary>
        private void RenderOverlay(Device device, Viewport viewport)
        {
            float height = Math.Min(256, viewport.Height / 3f);
            float width = Math.Min(height * CascadeCount, viewport.Width - 32f);
            float x0 = viewport.X + 16;
            float y0 = viewport.Y + 16;

            SetQuad(x0, y0, width, height, 0, 0, 1, 1);

            device.SetRenderState(RenderState.ZEnable, false);
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.CullMode, Cull.None);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            device.SetRenderState(RenderState.ColorWriteEnable, ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue);
            SetSampler(device, 0, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(0, ShadowAtlas);
            device.VertexShader = null;
            device.PixelShader = Overlay;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, QuadVertices);
        }

        private void SetQuad(float x, float y, float width, float height, float u0, float v0, float u1, float v1)
        {
            QuadVertices[0] = new OverlayVertex(x, y, u0, v0);
            QuadVertices[1] = new OverlayVertex(x + width, y, u1, v0);
            QuadVertices[2] = new OverlayVertex(x, y + height, u0, v1);
            QuadVertices[3] = new OverlayVertex(x + width, y + height, u1, v1);
        }

        /// <summary>デバイスのリセット前に、D3DPOOL_DEFAULT のリソースとステートブロックを解放します。</summary>
        public void ReleaseDeviceResources()
        {
            ReleaseMaskResources();
            ShadowSurface?.Dispose();
            ShadowSurface = null;
            ShadowDepth?.Dispose();
            ShadowDepth = null;
            ShadowAtlas?.Dispose();
            ShadowAtlas = null;
            SavedState?.Dispose();
            SavedState = null;
        }

        private void ReleaseMaskResources()
        {
            MultisampleMaskSurface?.Dispose();
            MultisampleMaskSurface = null;
            MaskSurface?.Dispose();
            MaskSurface = null;
            MaskTexture?.Dispose();
            MaskTexture = null;
            MaskWidth = 0;
            MaskHeight = 0;
            MaskMultisample = MultisampleType.None;
            MaskMultisampleQuality = 0;
        }

        public void Dispose()
        {
            ReleaseDeviceResources();
            Caster?.Dispose();
            Caster = null;
            Receiver?.Dispose();
            Receiver = null;
            Overlay?.Dispose();
            Overlay = null;
            Composite?.Dispose();
            Composite = null;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public int Int;
            [FieldOffset(0)] public float Float;
        }

        private static float IntBitsToFloat(int bits) => new FloatBits { Int = bits }.Float;

        private struct SceneState
        {
            public CameraProjection Projection;
            public NMatrix ProjectionMatrix;
            public NMatrix StableFromCamera;
            public NMatrix LightRotation;
            public NVector3 TravelStable;
            public NMatrix ViewMatrix;
            public NMatrix? StructureView;
            public NVector3 RawLightDirection;
            public bool ViewIsIdentity;
            public NVector3 StableOffset;
            public NVector3 TowardLight;
            public NVector3 LightAmbient;
            public NVector3 LightDiffuse;
            public NVector3 GlobalAmbient;
            public int DepthMode;
            public bool SupportsDepthBias;
            public bool SupportsSlopeBias;
            public bool FogEnabled;
            public float FogStart;
            public float FogEnd;
        }
    }
}
