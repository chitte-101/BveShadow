using System;
using System.IO;
using System.Reflection;

using SlimDX.Direct3D9;

namespace BveShadow.Rendering
{
    /// <summary>頂点の形式ごとにコンパイルした頂点・ピクセルシェーダーの組です。</summary>
    internal sealed class ShaderSet : IDisposable
    {
        private readonly VertexShader[] VertexShaders;
        private readonly PixelShader[] PixelShaders;

        private ShaderSet(VertexShader[] vertexShaders, PixelShader[] pixelShaders)
        {
            VertexShaders = vertexShaders;
            PixelShaders = pixelShaders;
        }

        /// <param name="variant">bit0 = 法線、bit1 = テクスチャ座標。</param>
        public void Apply(Device device, int variant)
        {
            device.VertexShader = VertexShaders[variant];
            device.PixelShader = PixelShaders[variant];
        }

        public static ShaderSet Compile(Device device, string resourceName)
        {
            string source = LoadSource(resourceName);
            var vertexShaders = new VertexShader[4];
            var pixelShaders = new PixelShader[4];

            try
            {
                for (int variant = 0; variant < 4; variant++)
                {
                    Macro[] defines = Defines(variant);
                    using (ShaderBytecode vs = CompileOne(source, defines, "VSMain", "vs_3_0", resourceName))
                    using (ShaderBytecode ps = CompileOne(source, defines, "PSMain", "ps_3_0", resourceName))
                    {
                        vertexShaders[variant] = new VertexShader(device, vs);
                        pixelShaders[variant] = new PixelShader(device, ps);
                    }
                }
                return new ShaderSet(vertexShaders, pixelShaders);
            }
            catch
            {
                foreach (VertexShader shader in vertexShaders) shader?.Dispose();
                foreach (PixelShader shader in pixelShaders) shader?.Dispose();
                throw;
            }
        }

        /// <summary>座標変換済みの頂点と組み合わせる、ピクセルシェーダーだけのリソースをコンパイルします。</summary>
        public static PixelShader CompilePixelShader(Device device, string resourceName, string profile = "ps_2_0")
        {
            string source = LoadSource(resourceName);
            using (ShaderBytecode ps = CompileOne(source, null, "PSMain", profile, resourceName))
            {
                return new PixelShader(device, ps);
            }
        }

        private static Macro[] Defines(int variant)
        {
            int count = ((variant & 1) != 0 ? 1 : 0) + ((variant & 2) != 0 ? 1 : 0);
            var defines = new Macro[count + 1];
            int i = 0;
            if ((variant & 1) != 0) defines[i++] = new Macro { Name = "HAS_NORMAL", Definition = "1" };
            if ((variant & 2) != 0) defines[i++] = new Macro { Name = "HAS_UV", Definition = "1" };
            defines[i] = new Macro { Name = "BVESHADOW", Definition = "1" };
            return defines;
        }

        private static ShaderBytecode CompileOne(string source, Macro[] defines, string entryPoint, string profile, string resourceName)
        {
            try
            {
                return ShaderBytecode.Compile(source, defines, null, entryPoint, profile, ShaderFlags.OptimizationLevel3, out string _);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"{resourceName} の {entryPoint} ({profile}) をコンパイルできませんでした。", ex);
            }
        }

        private static string LoadSource(string resourceName)
        {
            Assembly assembly = typeof(ShaderSet).Assembly;
            using (Stream stream = assembly.GetManifestResourceStream("BveShadow.Shaders." + resourceName))
            {
                if (stream is null) throw new FileNotFoundException("シェーダーのリソースが見つかりません。", resourceName);
                using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
            }
        }

        public void Dispose()
        {
            foreach (VertexShader shader in VertexShaders) shader?.Dispose();
            foreach (PixelShader shader in PixelShaders) shader?.Dispose();
        }
    }
}
