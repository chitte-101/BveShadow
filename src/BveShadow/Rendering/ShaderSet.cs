using System;
using System.IO;
using System.Reflection;

using SlimDX.Direct3D9;

namespace BveShadow.Rendering
{
    /// <summary>頂点の形式ごとにコンパイルした頂点・ピクセルシェーダーの組です。</summary>
    internal sealed class ShaderSet : IDisposable
    {
        /// <summary>
        /// 変種の bit2 です。同じモデルを何か所もまとめて描く (インスタンス) 頂点シェーダー (INSTANCED を定義、変種 4〜7) を選びます。
        /// その頂点シェーダーは、初めて使うとき (<see cref="EnsureInstanced"/>) にコンパイルします。ピクセルシェーダーは変種 0〜3 と同じ物を使います。
        /// INSTANCED を書いたシェーダー (ShadowCaster・AoDepth・GlassCaster) だけに使います。
        /// </summary>
        public const int Instanced = 4;

        private readonly VertexShader[] VertexShaders;
        private readonly PixelShader[] PixelShaders;
        private readonly string Source;
        private readonly string ResourceName;

        /// <summary>どの変種にも足す定義の名前 (値は 1) です。無ければ null です。</summary>
        private readonly string Define;

        /// <summary>インスタンスで描く頂点シェーダー (変種 4〜7) です。まだコンパイルしていなければ null です。</summary>
        private VertexShader[] InstancedShaders;

        /// <summary>インスタンスで描く頂点シェーダーをコンパイルできなかったかどうかです。</summary>
        private bool InstancedFailed;

        private ShaderSet(VertexShader[] vertexShaders, PixelShader[] pixelShaders, string source, string resourceName, string define)
        {
            VertexShaders = vertexShaders;
            PixelShaders = pixelShaders;
            Source = source;
            ResourceName = resourceName;
            Define = define;
        }

        /// <param name="variant">bit0 = 法線、bit1 = テクスチャ座標、bit2 = インスタンス (<see cref="EnsureInstanced"/> が真を返したあとだけ)。</param>
        public void Apply(Device device, int variant)
        {
            device.VertexShader = (variant & Instanced) != 0 ? InstancedShaders[variant & 3] : VertexShaders[variant];
            device.PixelShader = PixelShaders[variant & 3];
        }

        /// <summary>
        /// インスタンスで描く頂点シェーダー (変種 4〜7) を、まだなければコンパイルします。使えるなら真です。
        /// コンパイルできなければ偽を返し、理由を error に入れます (2 回目からは試さず、error は null です)。
        /// </summary>
        public bool EnsureInstanced(Device device, out Exception error)
        {
            error = null;
            if (InstancedShaders != null) return true;
            if (InstancedFailed) return false;

            var shaders = new VertexShader[4];
            try
            {
                for (int variant = 0; variant < 4; variant++)
                {
                    using (ShaderBytecode vs = CompileOne(Source, Defines(variant | Instanced, Define), "VSMain", "vs_3_0", ResourceName))
                    {
                        shaders[variant] = new VertexShader(device, vs);
                    }
                }
                InstancedShaders = shaders;
                return true;
            }
            catch (Exception ex)
            {
                foreach (VertexShader shader in shaders) shader?.Dispose();
                InstancedFailed = true;
                error = ex;
                return false;
            }
        }

        /// <param name="define">どの変種にも足す定義の名前 (値は 1) です。無ければ null です。tools/check-shaders も呼び出しに書いた名前で確かめます。</param>
        public static ShaderSet Compile(Device device, string resourceName, string define = null)
        {
            string source = LoadSource(resourceName);
            var vertexShaders = new VertexShader[4];
            var pixelShaders = new PixelShader[4];

            try
            {
                for (int variant = 0; variant < 4; variant++)
                {
                    Macro[] defines = Defines(variant, define);
                    using (ShaderBytecode vs = CompileOne(source, defines, "VSMain", "vs_3_0", resourceName))
                    using (ShaderBytecode ps = CompileOne(source, defines, "PSMain", "ps_3_0", resourceName))
                    {
                        vertexShaders[variant] = new VertexShader(device, vs);
                        pixelShaders[variant] = new PixelShader(device, ps);
                    }
                }
                return new ShaderSet(vertexShaders, pixelShaders, source, resourceName, define);
            }
            catch
            {
                foreach (VertexShader shader in vertexShaders) shader?.Dispose();
                foreach (PixelShader shader in pixelShaders) shader?.Dispose();
                throw;
            }
        }

        /// <summary>座標変換済みの頂点と組み合わせる、ピクセルシェーダーだけのリソースをコンパイルします。</summary>
        /// <param name="define">足す定義の名前 (値は 1) です。無ければ null で、定義なしでコンパイルします。</param>
        public static PixelShader CompilePixelShader(Device device, string resourceName, string profile = "ps_2_0", string define = null)
        {
            string source = LoadSource(resourceName);
            Macro[] defines = define is null ? null : new[] { new Macro { Name = define, Definition = "1" } };
            using (ShaderBytecode ps = CompileOne(source, defines, "PSMain", profile, resourceName))
            {
                return new PixelShader(device, ps);
            }
        }

        private static Macro[] Defines(int variant, string define)
        {
            int count = ((variant & 1) != 0 ? 1 : 0) + ((variant & 2) != 0 ? 1 : 0) + ((variant & Instanced) != 0 ? 1 : 0) + (define is null ? 0 : 1);
            var defines = new Macro[count + 1];
            int i = 0;
            if (define != null) defines[i++] = new Macro { Name = define, Definition = "1" };
            if ((variant & 1) != 0) defines[i++] = new Macro { Name = "HAS_NORMAL", Definition = "1" };
            if ((variant & 2) != 0) defines[i++] = new Macro { Name = "HAS_UV", Definition = "1" };
            if ((variant & Instanced) != 0) defines[i++] = new Macro { Name = "INSTANCED", Definition = "1" };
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
            if (InstancedShaders != null)
            {
                foreach (VertexShader shader in InstancedShaders) shader?.Dispose();
            }
            InstancedShaders = null;
        }
    }
}
