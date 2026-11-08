using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;

using SlimDX;
using SlimDX.Direct3D9;

namespace BveShadow.Rendering
{
    /// <summary>頂点の形式ごとにコンパイルした頂点・ピクセルシェーダーの組です。</summary>
    internal sealed class ShaderSet : IDisposable
    {
        /// <summary>
        /// 変種の bit2 です。同じモデルを何か所もまとめて描く (インスタンス) 頂点シェーダー (INSTANCED を定義、変種 4〜7) を選びます。
        /// その頂点シェーダーは、初めて使うとき (<see cref="EnsureInstanced"/>) に作ります。ピクセルシェーダーは変種 0〜3 と同じ物を使います。
        /// INSTANCED を書いたシェーダー (ShadowCaster・AoDepth・GlassCaster) だけに使います。
        /// </summary>
        public const int Instanced = 4;

        private readonly VertexShader[] VertexShaders;
        private readonly PixelShader[] PixelShaders;
        private readonly string Source;
        private readonly string ResourceName;

        /// <summary>どの変種にも足す定義の名前 (値は 1) です。無ければ null です。</summary>
        private readonly string Define;

        /// <summary>裏で先にコンパイルしておいたバイトコードです。無ければ null です。</summary>
        private readonly PreparedCode Prepared;

        /// <summary>インスタンスで描く頂点シェーダー (変種 4〜7) です。まだ作っていなければ null です。</summary>
        private VertexShader[] InstancedShaders;

        /// <summary>インスタンスで描く頂点シェーダーをコンパイルできなかったかどうかです。</summary>
        private bool InstancedFailed;

        private ShaderSet(VertexShader[] vertexShaders, PixelShader[] pixelShaders, string source, string resourceName, string define, PreparedCode prepared)
        {
            VertexShaders = vertexShaders;
            PixelShaders = pixelShaders;
            Source = source;
            ResourceName = resourceName;
            Define = define;
            Prepared = prepared;
        }

        /// <param name="variant">bit0 = 法線、bit1 = テクスチャ座標、bit2 = インスタンス (<see cref="EnsureInstanced"/> が真を返したあとだけ)。</param>
        public void Apply(Device device, int variant)
        {
            device.VertexShader = (variant & Instanced) != 0 ? InstancedShaders[variant & 3] : VertexShaders[variant];
            device.PixelShader = PixelShaders[variant & 3];
        }

        /// <summary>
        /// インスタンスで描く頂点シェーダー (変種 4〜7) を、まだなければ作ります。使えるなら真です。
        /// 裏で先にコンパイルしてあればそのバイトコードから作り、無ければここでコンパイルします。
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
                byte[][] prepared = Prepared?.InstancedVertex;
                for (int variant = 0; variant < 4; variant++)
                {
                    using (ShaderBytecode vs = prepared != null
                        ? new ShaderBytecode(prepared[variant])
                        : CompileOne(Source, Defines(variant | Instanced, Define), "VSMain", "vs_3_0", ResourceName))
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

        /// <summary>
        /// 変種 0〜3 の頂点・ピクセルシェーダーを作ります。<see cref="PrepareInBackground"/> で裏で先にコンパイルしてあればそのバイトコードから作り
        /// (まだコンパイル中なら終わるのを待ちます)、無ければここでコンパイルします。
        /// </summary>
        /// <param name="define">どの変種にも足す定義の名前 (値は 1) です。無ければ null です。tools/check-shaders も呼び出しに書いた名前で確かめます。</param>
        public static ShaderSet Compile(Device device, string resourceName, string define = null)
        {
            string source = LoadSource(resourceName);
            var vertexShaders = new VertexShader[4];
            var pixelShaders = new PixelShader[4];
            PreparedCode prepared = TakePrepared(resourceName, define);

            try
            {
                for (int variant = 0; variant < 4; variant++)
                {
                    Macro[] defines = prepared is null ? Defines(variant, define) : null;
                    using (ShaderBytecode vs = prepared != null ? new ShaderBytecode(prepared.Vertex[variant]) : CompileOne(source, defines, "VSMain", "vs_3_0", resourceName))
                    using (ShaderBytecode ps = prepared != null ? new ShaderBytecode(prepared.Pixel[variant]) : CompileOne(source, defines, "PSMain", "ps_3_0", resourceName))
                    {
                        vertexShaders[variant] = new VertexShader(device, vs);
                        pixelShaders[variant] = new PixelShader(device, ps);
                    }
                }
                return new ShaderSet(vertexShaders, pixelShaders, source, resourceName, define, prepared);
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

        // ---- 裏で先にコンパイルしておく仕組み ----
        // 影を受ける面のシェーダー (ShadowReceiver) などは、変種をすべてコンパイルすると 1 秒を超えます。描画のスレッドでコンパイルすると、
        // シナリオの最初のフレームがその間止まり、ガラスのようにあとで初めて使うシェーダーは、走っている途中で止まります。
        // そこで、拡張機能を読み込んだときに裏のスレッドでバイトコードまでコンパイルしておき、描画のスレッドでは、それからシェーダーを作るだけにします。
        // バイトコードは装置によらないので、取っておき、装置を作り直したときにもそのまま使います。
        // コンパイル (D3DX) は CompileLock で 1 つずつにし、裏のスレッドと描画のスレッドで同時に呼びません。

        /// <summary>シェーダーのコンパイルを、裏のスレッドと描画のスレッドで同時に呼ばないための鍵です。</summary>
        private static readonly object CompileLock = new object();

        /// <summary>裏でコンパイルする (した) 組です。キーは「リソース名|定義」です。中を見るときは、この辞書で lock します。</summary>
        private static readonly Dictionary<string, PreparedCode> PreparedSets = new Dictionary<string, PreparedCode>();

        /// <summary>裏で先にコンパイルする組の指定です。</summary>
        public struct Request
        {
            public readonly string ResourceName;
            public readonly string Define;
            public readonly bool WithInstanced;

            /// <param name="withInstanced">インスタンスで描く頂点シェーダー (変種 4〜7) もコンパイルするかどうかです。</param>
            public Request(string resourceName, string define, bool withInstanced)
            {
                ResourceName = resourceName;
                Define = define;
                WithInstanced = withInstanced;
            }
        }

        private sealed class PreparedCode
        {
            public readonly Request Request;

            /// <summary>0 = 待ち、1 = コンパイル中、2 = 済み (失敗も含みます)、3 = 描画のスレッドが先に使い、裏ではコンパイルしない。</summary>
            public int State;

            public readonly ManualResetEvent Done = new ManualResetEvent(false);

            /// <summary>変種 0〜3 のバイトコードです。コンパイルできなかったときや、裏でコンパイルしなかったときは null です。</summary>
            public byte[][] Vertex;
            public byte[][] Pixel;

            /// <summary>インスタンスで描く頂点シェーダー (変種 4〜7) のバイトコードです。頼まなかったときやコンパイルできなかったときは null です。</summary>
            public byte[][] InstancedVertex;

            public PreparedCode(Request request) => Request = request;
        }

        private static string Key(string resourceName, string define) => resourceName + "|" + define;

        /// <summary>
        /// 指定した組を、裏のスレッドで指定の順にコンパイルし始めます。すでに頼んである組は飛ばします。
        /// コンパイルできなかった組は何も残さず、<see cref="Compile"/> がいつもどおり描画のスレッドでコンパイルして、誤りを伝えます。
        /// </summary>
        public static void PrepareInBackground(params Request[] requests)
        {
            var queue = new List<PreparedCode>(requests.Length);
            lock (PreparedSets)
            {
                foreach (Request request in requests)
                {
                    string key = Key(request.ResourceName, request.Define);
                    if (PreparedSets.ContainsKey(key)) continue;
                    var prepared = new PreparedCode(request);
                    PreparedSets.Add(key, prepared);
                    queue.Add(prepared);
                }
            }
            if (queue.Count == 0) return;

            var thread = new Thread(() => PrepareAll(queue))
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "BveShadow shader compile",
            };
            thread.Start();
        }

        private static void PrepareAll(List<PreparedCode> queue)
        {
            foreach (PreparedCode prepared in queue)
            {
                lock (PreparedSets)
                {
                    if (prepared.State != 0) continue;
                    prepared.State = 1;
                }
                try
                {
                    Request request = prepared.Request;
                    string source = LoadSource(request.ResourceName);
                    var vertex = new byte[4][];
                    var pixel = new byte[4][];
                    for (int variant = 0; variant < 4; variant++)
                    {
                        Macro[] defines = Defines(variant, request.Define);
                        vertex[variant] = CompileBytes(source, defines, "VSMain", "vs_3_0", request.ResourceName);
                        pixel[variant] = CompileBytes(source, defines, "PSMain", "ps_3_0", request.ResourceName);
                    }
                    prepared.Vertex = vertex;
                    prepared.Pixel = pixel;
                    if (request.WithInstanced)
                    {
                        var instanced = new byte[4][];
                        for (int variant = 0; variant < 4; variant++)
                        {
                            instanced[variant] = CompileBytes(source, Defines(variant | Instanced, request.Define), "VSMain", "vs_3_0", request.ResourceName);
                        }
                        prepared.InstancedVertex = instanced;
                    }
                }
                catch (Exception)
                {
                    // 誤りは、描画のスレッドでもう一度コンパイルしたときにログへ書きます。
                    prepared.Vertex = null;
                    prepared.Pixel = null;
                    prepared.InstancedVertex = null;
                }
                lock (PreparedSets) prepared.State = 2;
                prepared.Done.Set();
            }
        }

        /// <summary>
        /// 裏でコンパイルした組を返します。コンパイル中なら終わるのを待ちます。頼んでいない組、まだ始めていない組
        /// (描画のスレッドがすぐコンパイルするほうが早いので、裏では飛ばすようにします)、コンパイルできなかった組は null です。
        /// </summary>
        private static PreparedCode TakePrepared(string resourceName, string define)
        {
            PreparedCode prepared;
            lock (PreparedSets)
            {
                if (!PreparedSets.TryGetValue(Key(resourceName, define), out prepared)) return null;
                if (prepared.State == 0)
                {
                    prepared.State = 3;
                    prepared.Done.Set();
                    return null;
                }
            }
            prepared.Done.WaitOne();
            return prepared.Vertex != null && prepared.Pixel != null ? prepared : null;
        }

        private static byte[] CompileBytes(string source, Macro[] defines, string entryPoint, string profile, string resourceName)
        {
            using (ShaderBytecode code = CompileOne(source, defines, entryPoint, profile, resourceName))
            {
                DataStream data = code.Data;
                data.Position = 0;
                var bytes = new byte[data.Length];
                int read = 0;
                while (read < bytes.Length)
                {
                    int count = data.Read(bytes, read, bytes.Length - read);
                    if (count <= 0) throw new EndOfStreamException(resourceName + " のバイトコードを読めませんでした。");
                    read += count;
                }
                return bytes;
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
                lock (CompileLock)
                {
                    return ShaderBytecode.Compile(source, defines, null, entryPoint, profile, ShaderFlags.OptimizationLevel3, out string _);
                }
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
