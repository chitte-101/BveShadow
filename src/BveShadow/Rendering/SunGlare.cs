using System;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;

using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 逆光のまぶしさを描きます。運転士から見て太陽が前方にあるときに、
    /// 画面全体が白み (ホワイトアウト)、太陽本体とレンズのゴーストが重なります。
    /// RailSim II の Whiteout と LensFlare に当たるものです。
    ///
    /// 太陽が見えているかどうかは、影マップを運転台の少し前で引いて決めます。
    /// 架線のような細いものや、抜きのあるテクスチャでも、実際に光が通っているかで判断できます。
    /// </summary>
    internal sealed class SunGlare : IDisposable
    {
        /// <summary>ゴースト 1 つ分の形です。太陽と画面中心を結ぶ線の上に並べます。</summary>
        private struct Ghost
        {
            /// <summary>太陽から画面中心へ向かう向きの位置です。1 で画面中心、2 で中心を越えた反対側です。</summary>
            public float Distance;

            /// <summary>画面の高さに対する半径です。</summary>
            public float Radius;

            public float Intensity;
            public float Softness;
            public bool Hexagon;
            public NVector3 Color;

            public Ghost(float distance, float radius, float intensity, float softness, bool hexagon, float r, float g, float b)
            {
                Distance = distance;
                Radius = radius;
                Intensity = intensity;
                Softness = softness;
                Hexagon = hexagon;
                Color = new NVector3(r, g, b);
            }
        }

        /// <summary>絞りを通った光の並びです。六角形は絞りの形、円はレンズの反射です。</summary>
        private static readonly Ghost[] Ghosts =
        {
            new Ghost(0.32f, 0.055f, 0.35f, 1.6f, true, 1.00f, 0.92f, 0.70f),
            new Ghost(0.55f, 0.030f, 0.30f, 1.2f, false, 0.70f, 0.90f, 1.00f),
            new Ghost(0.80f, 0.075f, 0.18f, 2.2f, true, 1.00f, 0.75f, 0.55f),
            new Ghost(1.00f, 0.022f, 0.40f, 1.0f, false, 1.00f, 1.00f, 0.95f),
            new Ghost(1.28f, 0.105f, 0.14f, 2.6f, true, 0.60f, 0.85f, 1.00f),
            new Ghost(1.60f, 0.045f, 0.22f, 1.4f, false, 1.00f, 0.80f, 0.65f),
            new Ghost(2.05f, 0.150f, 0.10f, 3.0f, true, 0.90f, 0.70f, 1.00f),
        };

        private readonly ShadowSettings Settings;
        private readonly float[] Constant4 = new float[4];

        private PixelShader Shader;
        private Texture Meter;
        private Surface MeterSurface;
        private bool MeterUnsupported;
        private float Phase;

        public SunGlare(ShadowSettings settings)
        {
            Settings = settings;
        }

        /// <summary>
        /// 調査用の状態です。読むとき (調査データを保存するときだけ) に文にします。毎フレーム文を作ると、そのたびにメモリを確保するためです。
        /// </summary>
        public string LastState
        {
            get
            {
                switch (State)
                {
                    case GlareState.Behind: return $"太陽は後方です (前方成分 {StateForward:0.###})";
                    case GlareState.TooFar: return $"太陽が離れすぎています (視線との角度 {StateAngle:0.#} 度)";
                    case GlareState.Unprojected: return "太陽の位置を画面に移せません";
                    case GlareState.Drawn:
                        return $"画面上 {SunScreenX:0}, {SunScreenY:0}、視線との角度 {StateAngle:0.#} 度、影マップ上 {StateShadow.X:0.####}, {StateShadow.Y:0.####}, 深度 {StateShadow.Z:0.####}";
                    default: return "まだ描いていません";
                }
            }
        }

        /// <summary>直前のフレームの状態と、調査用の文に出す値です。</summary>
        private GlareState State;
        private float StateForward;
        private float StateAngle;
        private NVector3 StateShadow;

        private enum GlareState
        {
            NotDrawn,
            Behind,
            TooFar,
            Unprojected,
            Drawn,
        }

        /// <summary>そのフレームのまぶしさの強さです (0〜1)。画面全体の絵作りで、露出を絞るのに使います。</summary>
        public float LastGlareAmount { get; private set; }

        /// <summary>
        /// 太陽が実際に見えている度合いを書き込んだ、1 画素だけの絵です。
        /// 遮られているかどうかは影マップを引かないと分からないので、CPU では分かりません。
        /// 絵作りの工程でこれを読むことで、トンネルの中や建物の陰では絞らずに済みます。
        /// </summary>
        public Texture GlareMeter { get; private set; }

        /// <summary>太陽の画面上の位置です。白みをそのまわりに集めるために使います。</summary>
        public float SunScreenX { get; private set; }
        public float SunScreenY { get; private set; }

        public void Reset()
        {
            Phase = 0;
            State = GlareState.NotDrawn;
        }

        /// <summary>
        /// デバイスが作り直されたときに、前のデバイスで作った面を破棄せずに手放します。
        /// 失われたデバイスの面を Dispose すると、既に無い COM を解放しようとして落ちます。
        /// </summary>
        public void AbandonDeviceResources() => ReleaseDeviceResources(false);

        public void ReleaseDeviceResources() => ReleaseDeviceResources(true);

        private void ReleaseDeviceResources(bool dispose)
        {
            // デバイスを作り直したら、できなかった処理をもう一度試します。
            MeterUnsupported = false;
            GlareMeter = null;
            if (dispose)
            {
                MeterSurface?.Dispose();
                Meter?.Dispose();
                Shader?.Dispose();
            }
            MeterSurface = null;
            Meter = null;
            Shader = null;
        }

        public void Dispose() => ReleaseDeviceResources();

        /// <summary>まぶしさを画面へ加算します。影を重ねたあとに呼びます。</summary>
        /// <param name="towardLight">カメラ空間で光源へ向かう向きです。</param>
        /// <param name="projection">カメラの投影です。</param>
        /// <param name="projectionMatrix">D3D の投影行列です。</param>
        /// <param name="shadowAtlas">影マップです。太陽が見えているかの判定に使います。</param>
        /// <param name="cameraShadow">運転台の少し前の点の、影マップ上の座標と深度です。</param>
        /// <param name="sampleStep">判定を散らす幅です。影マップの座標で指定します。</param>
        /// <param name="depthBias">判定の深度の許容差です。</param>
        /// <param name="elapsedSeconds">前のフレームからの時間 [s] です。ちらつきに使います。</param>
        /// <param name="target">いま描いている画面です。計器を描いたあとに戻します。</param>
        /// <summary>まぶしさに掛ける倍率 (0〜1) です。時刻による変化で、日没後に太陽を消すのに使います。</summary>
        public float Dimming { get; set; } = 1f;

        public void Render(Device device, Surface target, NVector3 towardLight, CameraProjection projection, NMatrix projectionMatrix,
            Viewport viewport, Texture shadowAtlas, NVector3 cameraShadow, float sampleStep, float depthBias, float elapsedSeconds)
        {
            GlareMeter = null;

            if (!Settings.SunGlare)
            {
                LastGlareAmount = 0;
                return;
            }

            // 太陽が後方にあるときは何も描きません。
            float forwardDot = towardLight.Z * projection.Forward;
            if (!(forwardDot > 0.01f))
            {
                LastGlareAmount = 0;
                State = GlareState.Behind;
                StateForward = forwardDot;
                return;
            }

            float angle = (float)(Math.Acos(Math.Min(1, forwardDot)) * 180 / Math.PI);
            float whiteoutWeight = Falloff(angle, Settings.WhiteoutAngle) * Settings.Whiteout * Dimming;
            float flareWeight = Falloff(angle, Settings.LensFlareAngle) * Dimming;

            if (whiteoutWeight < 0.002f && flareWeight < 0.002f)
            {
                LastGlareAmount = 0;
                State = GlareState.TooFar;
                StateAngle = angle;
                return;
            }

            if (!TryProjectSun(towardLight, projectionMatrix, viewport, out float sunX, out float sunY))
            {
                LastGlareAmount = 0;
                State = GlareState.Unprojected;
                return;
            }

            SunScreenX = sunX;
            SunScreenY = sunY;

            // まぶしいほど目を絞る、という表現に使います。
            LastGlareAmount = Math.Max(whiteoutWeight, flareWeight * 0.5f);

            Phase += elapsedSeconds;

            if (Shader is null) Shader = ShaderSet.CompilePixelShader(device, "SunGlare.hlsl", "ps_3_0");

            State = GlareState.Drawn;
            StateAngle = angle;
            StateShadow = cameraShadow;

            float twinkle = 1 - Settings.Twinkle * 0.5f * (1 + (float)Math.Sin(Phase * 11.0));

            SetStates(device, shadowAtlas, cameraShadow, sampleStep, depthBias);

            UpdateMeter(device, target, viewport);

            if (whiteoutWeight > 0.002f)
            {
                // 太陽を中心に、画面いっぱいへ広がる白みです。
                // 一様に塗ると日陰まで持ち上がるので、太陽から離れるほど弱めます。
                float diagonal = (float)Math.Sqrt(viewport.Width * (double)viewport.Width + viewport.Height * (double)viewport.Height);
                float spread = diagonal * Math.Max(Settings.WhiteoutSpread, 0.05f) * 2f;
                DrawShape(device, sunX, sunY, spread, Settings.WhiteoutColor, whiteoutWeight, 0, 1.0f);
            }

            float flare = flareWeight * twinkle;

            if (Settings.SunDisc > 0 && flare > 0.002f)
            {
                float radius = viewport.Height * (float)Math.Tan(Settings.SunDiscSize * Math.PI / 180) * projection.YScale * 0.5f;
                radius = Math.Max(radius, viewport.Height * 0.010f);

                // 太陽のまわりのにじみ、光芒、本体の順に重ねます。
                // にじみは太陽の近くだけに出るので、離れた空の色は変わりません。
                DrawShape(device, sunX, sunY, radius * Settings.SunHaloSize, Settings.WhiteoutColor,
                    Settings.SunDisc * flare * Settings.SunHalo * 0.4f, 0, 3.0f);

                if (Settings.StarRays > 0 && Settings.StarIntensity > 0)
                {
                    // 横長にすると、映画のような横一文字の光芒になります。
                    float starRadius = radius * Math.Max(1, Settings.StarLength);
                    float halfWidth = starRadius * Settings.StarAspect;
                    DrawQuad(device, sunX - halfWidth, sunY - starRadius, halfWidth * 2, starRadius * 2,
                        Settings.WhiteoutColor, Settings.SunDisc * flare * Settings.StarIntensity, 2, 1.1f);
                }

                DrawShape(device, sunX, sunY, radius, Settings.WhiteoutColor, Settings.SunDisc * flare, 0, 0.55f);
            }

            if (Settings.LensFlare > 0 && flare > 0.002f)
            {
                float centerX = viewport.X + viewport.Width * 0.5f;
                float centerY = viewport.Y + viewport.Height * 0.5f;

                foreach (Ghost ghost in Ghosts)
                {
                    float x = sunX + (centerX - sunX) * ghost.Distance;
                    float y = sunY + (centerY - sunY) * ghost.Distance;
                    DrawShape(device, x, y, viewport.Height * ghost.Radius, ghost.Color,
                        ghost.Intensity * Settings.LensFlare * flare, ghost.Hexagon ? 1 : 0, ghost.Softness);
                }
            }
        }

        /// <summary>太陽が実際に見えている度合いを、1 画素の絵に書き込みます。</summary>
        private void UpdateMeter(Device device, Surface target, Viewport viewport)
        {
            if (MeterUnsupported || target is null) return;

            try
            {
                if (Meter is null)
                {
                    Meter = new Texture(device, 1, 1, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
                    MeterSurface = Meter.GetSurfaceLevel(0);
                }

                // 計器は重ねずに置き換えます。
                device.SetRenderState(RenderState.AlphaBlendEnable, false);
                device.SetRenderTarget(0, MeterSurface);
                device.Viewport = new Viewport(0, 0, 1, 1);

                try
                {
                    DrawQuad(device, 0, 0, 1, 1, new NVector3(1, 1, 1), LastGlareAmount, 3, 1);
                }
                finally
                {
                    device.SetRenderTarget(0, target);
                    device.Viewport = viewport;
                    device.SetRenderState(RenderState.AlphaBlendEnable, true);
                }

                GlareMeter = Meter;
            }
            catch (Exception exception)
            {
                MeterUnsupported = true;
                Log.Write($"まぶしさの計器を作れないため、以後は行いません。{exception.Message}");
            }
        }

        /// <summary>太陽の向きを画面の座標へ移します。</summary>
        private static bool TryProjectSun(NVector3 towardLight, NMatrix projectionMatrix, Viewport viewport, out float x, out float y)
        {
            x = 0;
            y = 0;

            // 太陽は十分に遠いので、向きをそのまま遠くの点として投影します。
            NVector3 point = towardLight * 10000f;
            float w = point.X * projectionMatrix.M14 + point.Y * projectionMatrix.M24 + point.Z * projectionMatrix.M34 + projectionMatrix.M44;
            if (!(w > 1e-3f)) return false;

            float clipX = point.X * projectionMatrix.M11 + point.Y * projectionMatrix.M21 + point.Z * projectionMatrix.M31 + projectionMatrix.M41;
            float clipY = point.X * projectionMatrix.M12 + point.Y * projectionMatrix.M22 + point.Z * projectionMatrix.M32 + projectionMatrix.M42;

            x = viewport.X + (clipX / w * 0.5f + 0.5f) * viewport.Width;
            y = viewport.Y + (0.5f - clipY / w * 0.5f) * viewport.Height;
            return true;
        }

        /// <summary>
        /// 角度が小さいほど 1 に近づく、なめらかな重みです。
        /// 画面の中に太陽が見えているうちは弱めず、画面から外れるにつれて落とします。
        /// 一次関数で落とすと、太陽が見えているのに光らない、という絵になります。
        /// </summary>
        private static float Falloff(float angle, float startAngle)
        {
            if (!(startAngle > 0)) return 0;

            // 手前 45% は目いっぱいにします。BVE の水平画角は約 53 度なので、
            // 開始角を 28 度にすると、画面に入っているあいだはほぼ全力で光ります。
            const float Plateau = 0.45f;

            float t = (1 - angle / startAngle) / (1 - Plateau);
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            return t * t * (3 - 2 * t);
        }

        private void SetStates(Device device, Texture shadowAtlas, NVector3 cameraShadow, float sampleStep, float depthBias)
        {
            device.SetRenderState(RenderState.ZEnable, 0);
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.CullMode, (int)Cull.None);
            device.SetRenderState(RenderState.FogEnable, false);
            device.SetRenderState(RenderState.Lighting, false);
            device.SetRenderState(RenderState.StencilEnable, false);
            device.SetRenderState(RenderState.ScissorTestEnable, false);
            device.SetRenderState(RenderState.ClipPlaneEnable, 0);
            device.SetRenderState(RenderState.SrgbWriteEnable, false);
            device.SetRenderState(RenderState.FillMode, (int)FillMode.Solid);
            device.SetRenderState(RenderState.AlphaTestEnable, false);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue));
            device.SetRenderState(RenderState.AlphaBlendEnable, true);
            device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
            device.SetRenderState(RenderState.SourceBlend, (int)Blend.One);
            device.SetRenderState(RenderState.DestinationBlend, (int)Blend.One);
            device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);

            device.SetSamplerState(0, SamplerState.MinFilter, TextureFilter.Point);
            device.SetSamplerState(0, SamplerState.MagFilter, TextureFilter.Point);
            device.SetSamplerState(0, SamplerState.MipFilter, TextureFilter.None);
            device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Clamp);
            device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Clamp);
            device.SetTexture(0, shadowAtlas);

            device.VertexShader = null;
            device.PixelShader = Shader;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;

            // 影マップの外に出た場合は、さえぎるものがないものとして扱います。
            bool inside = !(shadowAtlas is null)
                && cameraShadow.X > 0 && cameraShadow.X < 1
                && cameraShadow.Y > 0 && cameraShadow.Y < 1
                && cameraShadow.Z > 0 && cameraShadow.Z < 1;

            SetConstant(device, 2, cameraShadow.X, cameraShadow.Y, cameraShadow.Z, inside ? 1 : 0);
            SetConstant(device, 3, sampleStep, depthBias, 0, 0);
        }

        /// <param name="shape">0 円、1 六角形、2 光芒、3 一様。</param>
        private void DrawShape(Device device, float centerX, float centerY, float radius, NVector3 color, float intensity, int shape, float softness)
        {
            if (!(intensity > 0.002f) || !(radius > 0.5f)) return;
            DrawQuad(device, centerX - radius, centerY - radius, radius * 2, radius * 2, color, intensity, shape, softness);
        }

        private void DrawQuad(Device device, float x, float y, float width, float height, NVector3 color, float intensity, int shape, float softness)
        {
            SetConstant(device, 0, color.X, color.Y, color.Z, intensity);
            SetConstant(device, 1, shape, softness, Settings.StarRays, Settings.StarSharpness);

            // 頂点の配列は描くたびに作らず、使い回します。
            GlareVertex[] vertices = QuadVertices;
            vertices[0] = new GlareVertex(x, y, 0, 0);
            vertices[1] = new GlareVertex(x + width, y, 1, 0);
            vertices[2] = new GlareVertex(x, y + height, 0, 1);
            vertices[3] = new GlareVertex(x + width, y + height, 1, 1);
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, vertices);
        }

        private readonly GlareVertex[] QuadVertices = new GlareVertex[4];

        private void SetConstant(Device device, int register, float x, float y, float z, float w)
        {
            Constant4[0] = x;
            Constant4[1] = y;
            Constant4[2] = z;
            Constant4[3] = w;
            device.SetPixelShaderConstant(register, Constant4);
        }

        private struct GlareVertex
        {
            public Vector4 Position;
            public Vector2 TexCoord;

            public GlareVertex(float x, float y, float u, float v)
            {
                Position = new Vector4(x - 0.5f, y - 0.5f, 0, 1);
                TexCoord = new Vector2(u, v);
            }
        }
    }
}
