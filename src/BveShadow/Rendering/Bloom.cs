using System;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 明るいところだけを取り出してぼかした絵を作ります。
    /// 太陽や空はもちろん、信号や灯りのような自分で光っているものもにじみます。
    /// 逆光の白みは、この絵をもとに作るので、日陰は明るくなりません。
    /// </summary>
    internal sealed class Bloom : IDisposable
    {
        /// <summary>画面を何分の 1 に縮めて処理するかです。</summary>
        private const int Shrink = 4;

        private readonly ShadowSettings Settings;
        private readonly float[] Constant4 = new float[4];

        private PixelShader Shader;
        private Texture[] Textures = new Texture[2];
        private Surface[] Surfaces = new Surface[2];
        private int Width;
        private int Height;
        private bool Unsupported;

        public Bloom(ShadowSettings settings)
        {
            Settings = settings;
        }

        /// <summary>直前に作ったにじみです。絵作りの工程で読みます。</summary>
        public Texture Result { get; private set; }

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
            Result = null;
            for (int i = 0; i < 2; i++)
            {
                if (dispose)
                {
                    Surfaces[i]?.Dispose();
                    Textures[i]?.Dispose();
                }
                Surfaces[i] = null;
                Textures[i] = null;
            }
            Width = 0;
            Height = 0;
            if (dispose) Shader?.Dispose();
            Shader = null;
        }

        public void Dispose() => ReleaseDeviceResources();

        /// <summary>画面からにじみを作ります。作れたときだけ <see cref="Result"/> が入ります。</summary>
        /// <param name="screen">いま描いている画面です。縮めて読み取ります。</param>
        /// <param name="viewport">呼び出し元の表示範囲です。作り終えたら元に戻します。</param>
        public void Render(Device device, Surface screen, Viewport viewport)
        {
            Result = null;
            if (Unsupported || !(Settings.Bloom > 0.002f)) return;

            SurfaceDescription desc = screen.Description;
            if (desc.MultisampleType != MultisampleType.None) return;

            int width = Math.Max(1, desc.Width / Shrink);
            int height = Math.Max(1, desc.Height / Shrink);

            try
            {
                Prepare(device, width, height, desc.Format);

                // 縮小は転送に任せます。4 画素を 1 つにまとめるので、ここで既に少しぼけます。
                device.StretchRectangle(screen, Surfaces[0], TextureFilter.Linear);

                SetStates(device);
                var small = new Viewport(0, 0, width, height);

                try
                {
                    // 横にぼかしながら、明るいところを取り出します。
                    device.SetRenderTarget(0, Surfaces[1]);
                    device.Viewport = small;
                    device.SetTexture(0, Textures[0]);
                    SetConstant(device, 0, Settings.BloomSize / width, 0, Settings.BloomThreshold, 1);
                    DrawQuad(device, width, height);

                    // 縦にぼかします。こちらは取り出し済みなので、そのままぼかすだけです。
                    device.SetRenderTarget(0, Surfaces[0]);
                    device.Viewport = small;
                    device.SetTexture(0, Textures[1]);
                    SetConstant(device, 0, 0, Settings.BloomSize / height, 0, 0);
                    DrawQuad(device, width, height);
                }
                finally
                {
                    device.SetRenderTarget(0, screen);
                    device.Viewport = viewport;
                }

                Result = Textures[0];
            }
            catch (Exception exception)
            {
                Unsupported = true;
                Log.Write($"にじみを作れないため、以後は行いません。{exception.Message}");
            }
        }

        private void Prepare(Device device, int width, int height, Format format)
        {
            if (Textures[0] != null && Width == width && Height == height) return;

            for (int i = 0; i < 2; i++)
            {
                Surfaces[i]?.Dispose();
                Textures[i]?.Dispose();
                Textures[i] = new Texture(device, width, height, 1, Usage.RenderTarget, format, Pool.Default);
                Surfaces[i] = Textures[i].GetSurfaceLevel(0);
            }

            Width = width;
            Height = height;

            if (Shader is null) Shader = ShaderSet.CompilePixelShader(device, "Bloom.hlsl", "ps_3_0");
        }

        private void SetStates(Device device)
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

            device.SetSamplerState(0, SamplerState.MinFilter, TextureFilter.Linear);
            device.SetSamplerState(0, SamplerState.MagFilter, TextureFilter.Linear);
            device.SetSamplerState(0, SamplerState.MipFilter, TextureFilter.None);
            device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Clamp);
            device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Clamp);

            device.VertexShader = null;
            device.PixelShader = Shader;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;
        }

        private void DrawQuad(Device device, int width, int height)
        {
            // 頂点の配列は描くたびに作らず、使い回します。
            BloomVertex[] vertices = QuadVertices;
            vertices[0] = new BloomVertex(0, 0, 0, 0);
            vertices[1] = new BloomVertex(width, 0, 1, 0);
            vertices[2] = new BloomVertex(0, height, 0, 1);
            vertices[3] = new BloomVertex(width, height, 1, 1);
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, vertices);
        }

        private readonly BloomVertex[] QuadVertices = new BloomVertex[4];

        private void SetConstant(Device device, int register, float x, float y, float z, float w)
        {
            Constant4[0] = x;
            Constant4[1] = y;
            Constant4[2] = z;
            Constant4[3] = w;
            device.SetPixelShaderConstant(register, Constant4);
        }

        private struct BloomVertex
        {
            public Vector4 Position;
            public Vector2 TexCoord;

            public BloomVertex(float x, float y, float u, float v)
            {
                Position = new Vector4(x - 0.5f, y - 0.5f, 0, 1);
                TexCoord = new Vector2(u, v);
            }
        }
    }
}
