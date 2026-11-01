using System;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 画面全体の絵作りです。影とまぶしさを重ねたあとに、コントラスト・彩度・色味・周辺光量を掛けます。
    /// 味付けのプリセットで大きく変わるのは、おもにこの工程です。
    /// </summary>
    internal sealed class ColorGrade : IDisposable
    {
        private readonly ShadowSettings Settings;
        private readonly float[] Constant4 = new float[4];

        /// <summary>画面いっぱいの四角形の頂点です。毎フレーム確保しないように使い回します。</summary>
        private readonly GradeVertex[] Vertices = new GradeVertex[4];

        /// <summary>ホワイトバランスの補正行列です。色温度と Tint が見て分かるほど変わったときだけ求め直します。</summary>
        private readonly BalanceCache Balance = new BalanceCache();

        private PixelShader Shader;
        private Texture ScreenTexture;
        private Surface ScreenSurface;
        private int Width;
        private int Height;
        private bool Unsupported;

        public ColorGrade(ShadowSettings settings)
        {
            Settings = settings;
        }

        /// <summary>
        /// フレームごとの色温度・Tint・明るさ・彩度の倍率です (路線の指定の区間で変わる値)。
        /// null なら設定から求めます (<see cref="ColorGradeInputs.FromSettings"/>。路線の指定が無いときの今までの動きです)。
        /// </summary>
        public ColorGradeInputs? Inputs { get; set; }

        /// <summary>にじみも逆光もなく、色も変えない設定かどうかです。</summary>
        private bool IsNeutral(ColorGradeInputs inputs) =>
            Math.Abs(Settings.Contrast * inputs.ContrastScale - 1) < 0.002f
            && Math.Abs(Settings.Brightness - 1) < 0.002f
            && Math.Abs(Settings.Saturation * inputs.SaturationScale - 1) < 0.002f
            && Math.Abs(Settings.Lift) < 0.002f
            && Math.Abs(Settings.Vignette) < 0.002f
            && Math.Abs(Settings.WarmCool) < 0.002f
            && inputs.IsNeutralColor
            && Math.Abs(Settings.TintRed - 1) < 0.002f
            && Math.Abs(Settings.TintGreen - 1) < 0.002f
            && Math.Abs(Settings.TintBlue - 1) < 0.002f
            && Math.Abs(Settings.ShadowCrush) < 0.002f
            && Math.Abs(Settings.GlareCrush) < 0.002f
            && Math.Abs(Settings.GlareContrast) < 0.002f
            && Math.Abs(Settings.HighlightKnee - 1) < 0.002f;

        /// <summary>
        /// デバイスが作り直されたときに、前のデバイスで作った面を破棄せずに手放します。
        /// 失われたデバイスの面を Dispose すると、既に無い COM を解放しようとして落ちます。
        /// </summary>
        public void AbandonDeviceResources() => ReleaseDeviceResources(false);

        public void ReleaseDeviceResources() => ReleaseDeviceResources(true);

        private void ReleaseDeviceResources(bool dispose)
        {
            // デバイスを作り直したら、できなかった処理をもう一度試します。
            Unsupported = false;
            if (dispose)
            {
                ScreenSurface?.Dispose();
                ScreenTexture?.Dispose();
                Shader?.Dispose();
            }
            ScreenSurface = null;
            ScreenTexture = null;
            Width = 0;
            Height = 0;
            Shader = null;
        }

        public void Dispose() => ReleaseDeviceResources();

        /// <summary>
        /// 絵作りに使う面 (画面の写し) とシェーダーを先に用意します (路線の指定で、最初の坑口で引っかからないように)。
        /// 画面がマルチサンプルなら絵作りはできないので、何もせずに偽を返します。
        /// </summary>
        public bool Prewarm(Device device, SurfaceDescription desc)
        {
            if (desc.MultisampleType != MultisampleType.None) return false;
            if (Unsupported) return true;
            try
            {
                EnsureScreenTexture(device, desc);
                if (Shader is null) Shader = ShaderSet.CompilePixelShader(device, "ColorGrade.hlsl", "ps_3_0");
            }
            catch (Exception exception)
            {
                Unsupported = true;
                Log.Write($"画面全体の絵作りを行えないため、以後は行いません。{exception.Message}");
            }
            return true;
        }

        private void EnsureScreenTexture(Device device, SurfaceDescription desc)
        {
            if (ScreenTexture != null && Width == desc.Width && Height == desc.Height) return;
            ScreenSurface?.Dispose();
            ScreenTexture?.Dispose();
            ScreenSurface = null;
            ScreenTexture = null;
            Width = desc.Width;
            Height = desc.Height;
            ScreenTexture = new Texture(device, Width, Height, 1, Usage.RenderTarget, desc.Format, Pool.Default);
            ScreenSurface = ScreenTexture.GetSurfaceLevel(0);
        }

        /// <summary>画面を読み取り、絵作りを掛けて書き戻します。</summary>
        /// <param name="glare">そのフレームのまぶしさの強さです。大きいほど露出を絞ります。</param>
        /// <param name="bloom">明るいところをぼかした絵です。無ければにじみません。</param>
        /// <param name="meter">太陽が実際に見えている度合いです。無ければ絞りません。</param>
        /// <param name="sunX">太陽の画面上の位置です。白みをそのまわりに集めます。</param>
        public void Render(Device device, Surface target, Viewport viewport, float glare, Texture bloom, Texture meter,
            float sunX, float sunY, bool hasSun)
        {
            bool blinded = glare > 0.002f && meter != null;
            ColorGradeInputs inputs = Inputs ?? ColorGradeInputs.FromSettings(Settings);
            if (Unsupported || (IsNeutral(inputs) && bloom is null && !blinded)) return;

            try
            {
                Draw(device, target, viewport, glare, bloom, meter, sunX, sunY, hasSun, blinded, inputs);
            }
            catch (Exception exception)
            {
                // ここで投げると影の描画ごと止まってしまうので、絵作りだけをあきらめます。
                Unsupported = true;
                Log.Write($"画面全体の絵作りを行えないため、以後は行いません。{exception.Message}");
            }
        }

        private void Draw(Device device, Surface target, Viewport viewport, float glare, Texture bloom, Texture meter,
            float sunX, float sunY, bool hasSun, bool blinded, ColorGradeInputs inputs)
        {
            SurfaceDescription desc = target.Description;
            if (desc.MultisampleType != MultisampleType.None)
            {
                // マルチサンプルの画面は、そのままでは読み取れません。
                Unsupported = true;
                Log.Write("画面がマルチサンプルのため、絵作りは行いません。");
                return;
            }

            EnsureScreenTexture(device, desc);

            if (Shader is null) Shader = ShaderSet.CompilePixelShader(device, "ColorGrade.hlsl", "ps_3_0");

            device.StretchRectangle(target, ScreenSurface, TextureFilter.None);

            SetStates(device, bloom, meter);

            // 色温度です。暖色では赤を上げて青を下げ、寒色ではその逆にします。
            float warm = Settings.WarmCool;
            float red = 1 + 0.12f * warm;
            float green = 1 + 0.02f * warm;
            float blue = 1 - 0.14f * warm;

            // 彩度は、設定の値に区間の倍率 (SaturationScale) を掛けます。コントラストと彩度には、地下で天候の倍率を戻す分も掛けます。
            SetConstant(device, 0, Settings.Contrast * inputs.ContrastScale, Settings.Brightness, Settings.Saturation * inputs.SaturationScale, Settings.Lift);
            SetConstant(device, 1, red * Settings.TintRed, green * Settings.TintGreen, blue * Settings.TintBlue, Settings.Vignette);

            // にじみの強さと、にじんだ量から白みへ移す度合いです。
            float whiteout = blinded ? Settings.Whiteout * 2.5f : 0;
            SetConstant(device, 2, bloom is null ? 0 : Settings.Bloom * inputs.BloomScale, whiteout, Settings.ShadowCrush, Settings.GlareCrush);

            System.Numerics.Vector3 tone = Settings.WhiteoutColor;
            SetConstant(device, 3, tone.X, tone.Y, tone.Z, blinded ? Math.Max(0, Math.Min(1, glare)) : 0);
            // 明るさの倍率 (Exposure) は線形の光に掛ける値です。画面の値はガンマ (2.2) の掛かった値なので、1/2.2 乗にして渡します。
            float exposure = (float)Math.Pow(Math.Max(inputs.ExposureGain, 0f), 1 / 2.2);
            SetConstant(device, 4, Settings.GlareContrast, Settings.HighlightKnee, exposure, 0);

            // ホワイトバランスの補正行列です (線形 sRGB)。利用者・路線の作者・区間の指定を合わせた 1 つの色温度で求めます。
            System.Numerics.Matrix4x4 balance = Balance.Get(inputs.Kelvin, inputs.Tint);
            SetConstant(device, 6, balance.M11, balance.M12, balance.M13, Settings.WhitePreserve);
            SetConstant(device, 7, balance.M21, balance.M22, balance.M23, 0);
            SetConstant(device, 8, balance.M31, balance.M32, balance.M33, 0);

            // 白みの広がりです。画面の高さを 1 として測るので、縦横比が変わっても丸いままです。
            float aspect = Height > 0 ? Width / (float)Height : 1;
            SetConstant(device, 5, sunX / Math.Max(1, Width), sunY / Math.Max(1, Height),
                Settings.WhiteoutSpread * aspect, hasSun ? 1 : 0);

            // 画面の端から数えた割合で読みます。表示範囲が画面より小さくても、ずれません。
            float left = viewport.X / (float)Width;
            float top = viewport.Y / (float)Height;
            float right = (viewport.X + viewport.Width) / (float)Width;
            float bottom = (viewport.Y + viewport.Height) / (float)Height;

            Vertices[0] = new GradeVertex(viewport.X, viewport.Y, left, top);
            Vertices[1] = new GradeVertex(viewport.X + viewport.Width, viewport.Y, right, top);
            Vertices[2] = new GradeVertex(viewport.X, viewport.Y + viewport.Height, left, bottom);
            Vertices[3] = new GradeVertex(viewport.X + viewport.Width, viewport.Y + viewport.Height, right, bottom);
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, Vertices);
        }

        private void SetStates(Device device, Texture bloom, Texture meter)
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
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue));
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);

            device.SetSamplerState(0, SamplerState.MinFilter, TextureFilter.Point);
            device.SetSamplerState(0, SamplerState.MagFilter, TextureFilter.Point);
            device.SetSamplerState(0, SamplerState.MipFilter, TextureFilter.None);
            device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Clamp);
            device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Clamp);
            device.SetTexture(0, ScreenTexture);

            // にじみは縮めた絵なので、なめらかに引き伸ばします。
            for (int stage = 1; stage < 3; stage++)
            {
                device.SetSamplerState(stage, SamplerState.MinFilter, TextureFilter.Linear);
                device.SetSamplerState(stage, SamplerState.MagFilter, TextureFilter.Linear);
                device.SetSamplerState(stage, SamplerState.MipFilter, TextureFilter.None);
                device.SetSamplerState(stage, SamplerState.AddressU, TextureAddress.Clamp);
                device.SetSamplerState(stage, SamplerState.AddressV, TextureAddress.Clamp);
            }

            // 使わないときも、読み取り値が 0 倍されるように何かを割り当てておきます。
            device.SetTexture(1, bloom ?? ScreenTexture);
            device.SetTexture(2, meter ?? ScreenTexture);

            device.VertexShader = null;
            device.PixelShader = Shader;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;
        }

        private void SetConstant(Device device, int register, float x, float y, float z, float w)
        {
            Constant4[0] = x;
            Constant4[1] = y;
            Constant4[2] = z;
            Constant4[3] = w;
            device.SetPixelShaderConstant(register, Constant4);
        }

        private struct GradeVertex
        {
            public Vector4 Position;
            public Vector2 TexCoord;

            public GradeVertex(float x, float y, float u, float v)
            {
                Position = new Vector4(x - 0.5f, y - 0.5f, 0, 1);
                TexCoord = new Vector2(u, v);
            }
        }
    }
}
