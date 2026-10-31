using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using SlimDX;
using SlimDX.Direct3D9;
using BveShadow.Rendering;

internal static class Program
{
    private const int Size = 256;
    private static readonly List<object> Cases = new List<object>();
    private static readonly List<object> Compilations = new List<object>();
    private static string Output;
    private static string ShaderDirectory;
    private static Device Device;
    private static readonly Dictionary<string, string> Sources = new Dictionary<string, string>();
    private static readonly Dictionary<string, VertexShader> VertexShaders = new Dictionary<string, VertexShader>();
    private static readonly Dictionary<string, PixelShader> PixelShaders = new Dictionary<string, PixelShader>();
    private static int Failures;

    [STAThread]
    private static int Main(string[] args)
    {
        Output = Path.GetFullPath("render-results");
        bool compileOnly = false;
        bool shaderOnly = false;
        bool integrationOnly = false;
        bool resourceOnly = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--output") Output = Path.GetFullPath(args[++i]);
            else if (args[i] == "--shader-dir") ShaderDirectory = Path.GetFullPath(args[++i]);
            else if (args[i] == "--compile-only") compileOnly = true;
            else if (args[i] == "--shader-only") shaderOnly = true;
            else if (args[i] == "--integration-only") integrationOnly = true;
            else if (args[i] == "--resource-only") { resourceOnly = true; integrationOnly = true; }
            else throw new ArgumentException("Unknown argument: " + args[i]);
        }
        Directory.CreateDirectory(Output);
        BveShadow.Log.Initialize(Output);
        string fatal = null;
        string adapter = null;
        try
        {
            if (!integrationOnly) CompileShaders();
            if (!compileOnly)
            {
                using (var form = new Form { ClientSize = new Size(Size, Size), ShowInTaskbar = false })
                using (var d3d = new Direct3D())
                {
                    adapter = d3d.Adapters[0].Details.Description;
                    var parameters = new PresentParameters
                    {
                        BackBufferWidth = Size, BackBufferHeight = Size, BackBufferFormat = Format.X8R8G8B8,
                        Windowed = true, SwapEffect = SwapEffect.Discard, DeviceWindowHandle = form.Handle,
                        EnableAutoDepthStencil = false, PresentationInterval = PresentInterval.Immediate,
                    };
                    using (Device = new Device(d3d, 0, DeviceType.Hardware, form.Handle,
                        CreateFlags.HardwareVertexProcessing | CreateFlags.FpuPreserve, parameters))
                    {
                        if (!integrationOnly) { CreateShaders(); RunShaderScenes(); }
                        if (resourceOnly) ResourceChecks.Run(Device, Output, AddIntegrationCase);
                        else if (!shaderOnly) IntegrationChecks.Run(Device, Output, AddIntegrationCase);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            fatal = ex.ToString();
            Console.Error.WriteLine(fatal);
            Failures++;
        }
        finally
        {
            foreach (VertexShader shader in VertexShaders.Values) shader.Dispose();
            foreach (PixelShader shader in PixelShaders.Values) shader.Dispose();
            var report = new
            {
                schemaVersion = 1, utc = DateTime.UtcNow.ToString("o"),
                boundary = "Synthetic Direct3D9 shader and renderer checks. This does not validate BVE routes, visuals, driving, device reset, or FPS.",
                mode = resourceOnly ? "live-resource-change" : compileOnly ? "compile-only" : shaderOnly ? "shader-render-only" : integrationOnly ? "renderer-integration-only" : "hardware-render", adapter,
                architecture = Environment.Is64BitProcess ? "x64" : "x86",
                slimDxAssembly = typeof(Device).Assembly.Location,
                slimDxVersion = typeof(Device).Assembly.GetName().Version.ToString(),
                shaderSource = ShaderDirectory ?? "embedded production HLSL",
                compilations = Compilations, cases = Cases, failures = Failures, fatal,
            };
            File.WriteAllText(Path.Combine(Output, "report.json"), new JavaScriptSerializer().Serialize(report));
        }
        Console.WriteLine("Shader programs: " + Compilations.Count + "; rendering checks: " + Cases.Count + "; failures: " + Failures);
        return Failures == 0 ? 0 : 1;
    }

    private static void AddIntegrationCase(string name, bool passed, string details)
    {
        Cases.Add(new { name, passed, details });
        if (!passed) Failures++;
        Console.WriteLine((passed ? "PASS " : "FAIL ") + name + ": " + details);
    }

    private static string LoadSource(string name)
    {
        if (ShaderDirectory != null) return File.ReadAllText(Path.Combine(ShaderDirectory, name + ".hlsl"));
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BveShadow.Shaders." + name + ".hlsl"))
        using (var reader = new StreamReader(stream ?? throw new FileNotFoundException(name))) return reader.ReadToEnd();
    }

    private static Macro[] Defines(int variant)
    {
        var result = new List<Macro> { new Macro { Name = "BVESHADOW", Definition = "1" } };
        if ((variant & 1) != 0) result.Add(new Macro { Name = "HAS_NORMAL", Definition = "1" });
        if ((variant & 2) != 0) result.Add(new Macro { Name = "HAS_UV", Definition = "1" });
        return result.ToArray();
    }

    private static void CompileShaders()
    {
        foreach (string name in new[] { "ShadowCaster", "ShadowReceiver", "ShadowOverlay", "ShadowComposite" })
        {
            string source = LoadSource(name);
            Sources.Add(name, source);
            string hash;
            using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(source))).Replace("-", "").ToLowerInvariant();
            int count = name == "ShadowCaster" || name == "ShadowReceiver" ? 4 : 1;
            for (int variant = 0; variant < count; variant++)
            {
                foreach (string entry in count == 4 ? new[] { "VSMain", "PSMain" } : new[] { "PSMain" })
                {
                    string profile = entry == "VSMain" ? "vs_3_0" : count == 4 ? "ps_3_0" : "ps_2_0";
                    using (var code = ShaderBytecode.Compile(source, Defines(variant), null, entry, profile, ShaderFlags.OptimizationLevel3, out string diagnostics))
                    {
                        Compilations.Add(new { name, variant, entry, profile, sha256 = hash, diagnostics });
                    }
                }
            }
        }
    }

    private static void CreateShaders()
    {
        foreach (string name in new[] { "ShadowCaster", "ShadowReceiver", "ShadowOverlay", "ShadowComposite" })
        {
            int count = name == "ShadowCaster" || name == "ShadowReceiver" ? 4 : 1;
            for (int variant = 0; variant < count; variant++)
            {
                string key = name + variant;
                if (count == 4)
                {
                    using (var code = ShaderBytecode.Compile(Sources[name], Defines(variant), null, "VSMain", "vs_3_0", ShaderFlags.OptimizationLevel3))
                        VertexShaders.Add(key, new VertexShader(Device, code));
                }
                using (var code = ShaderBytecode.Compile(Sources[name], Defines(variant), null, "PSMain", count == 4 ? "ps_3_0" : "ps_2_0", ShaderFlags.OptimizationLevel3))
                    PixelShaders.Add(key, new PixelShader(Device, code));
            }
        }
    }

    private sealed class Scene
    {
        public string Name;
        public bool AlphaCaster, AlphaReceiver, Emissive, BackFacing, Outside, FullCaster, Boundary;
        public float CameraDepth = 0.6f, FadeStart = 10, FadeEnd = 20, FogEnd;
        public int CascadeCount = 1, Variant = 3, Debug = 0;
        public int ExpectedLeft = 77, ExpectedRight = 77, ExpectedCorner = 255;
    }

    private static void RunShaderScenes()
    {
        var scenes = new List<Scene>
        {
            new Scene { Name = "opaque-shadow" },
            new Scene { Name = "alpha-caster", AlphaCaster = true, ExpectedLeft = 255 },
            new Scene { Name = "alpha-receiver", AlphaReceiver = true, ExpectedLeft = 255 },
            new Scene { Name = "emissive-unchanged", Emissive = true, ExpectedLeft = 255, ExpectedRight = 255 },
            new Scene { Name = "back-facing", BackFacing = true, ExpectedLeft = 255, ExpectedRight = 255 },
            new Scene { Name = "outside-atlas", Outside = true, ExpectedLeft = 255, ExpectedRight = 255 },
            new Scene { Name = "distance-fade", CameraDepth = 15, ExpectedLeft = 166, ExpectedRight = 166 },
            new Scene { Name = "fade-complete", CameraDepth = 20, ExpectedLeft = 255, ExpectedRight = 255 },
            new Scene { Name = "fog-fade", FogEnd = 1.2f, ExpectedLeft = 166, ExpectedRight = 166 },
            new Scene { Name = "cascade-0", CascadeCount = 4, CameraDepth = 0.25f },
            new Scene { Name = "cascade-1", CascadeCount = 4, CameraDepth = 0.75f },
            new Scene { Name = "cascade-2", CascadeCount = 4, CameraDepth = 1.25f },
            new Scene { Name = "cascade-3", CascadeCount = 4, CameraDepth = 1.75f },
            new Scene { Name = "atlas-boundary", CascadeCount = 2, CameraDepth = 0.25f, Boundary = true, FullCaster = true, ExpectedCorner = 77 },
            new Scene { Name = "position-only", Variant = 0 },
            new Scene { Name = "position-normal", Variant = 1 },
            new Scene { Name = "position-uv", Variant = 2 },
        };
        foreach (Scene scene in scenes) Render(scene);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public float X, Y, Z, NX, NY, NZ, U, V;
        public Vertex(float x, float y, float z, float u, float v, bool back)
        { X = x; Y = y; Z = z; NX = 0; NY = 0; NZ = back ? 1 : -1; U = u; V = v; }
    }

    private static void DrawQuad(float extent, float depth, bool back)
    {
        var vertices = new[]
        {
            new Vertex(-extent, extent, depth, 0, 0, back), new Vertex(extent, extent, depth, 1, 0, back), new Vertex(-extent, -extent, depth, 0, 1, back),
            new Vertex(-extent, -extent, depth, 0, 1, back), new Vertex(extent, extent, depth, 1, 0, back), new Vertex(extent, -extent, depth, 1, 1, back),
        };
        Device.DrawUserPrimitives(PrimitiveType.TriangleList, 2, vertices);
    }

    private static void SetMatrix(bool vertex, int register, Matrix matrix)
    {
        float[] values = { matrix.M11, matrix.M12, matrix.M13, matrix.M14, matrix.M21, matrix.M22, matrix.M23, matrix.M24,
            matrix.M31, matrix.M32, matrix.M33, matrix.M34, matrix.M41, matrix.M42, matrix.M43, matrix.M44 };
        if (vertex) Device.SetVertexShaderConstant(register, values); else Device.SetPixelShaderConstant(register, values);
    }

    private static void Constant(int register, float x, float y = 0, float z = 0, float w = 0)
        => Device.SetPixelShaderConstant(register, new[] { x, y, z, w });

    private static Texture AlphaTexture()
    {
        var texture = new Texture(Device, 8, 8, 1, Usage.None, Format.A8R8G8B8, Pool.Managed);
        DataRectangle bits = texture.LockRectangle(0, LockFlags.None);
        for (int y = 0; y < 8; y++)
        {
            bits.Data.Position = y * bits.Pitch;
            for (int x = 0; x < 8; x++) bits.Data.Write(x < 4 ? 0x00FFFFFF : unchecked((int)0xFFFFFFFF));
        }
        texture.UnlockRectangle(0);
        return texture;
    }

    private static void Render(Scene scene)
    {
        using (var target = Surface.CreateRenderTarget(Device, Size, Size, Format.A8R8G8B8, MultisampleType.None, 0, false))
        using (var atlas = new Texture(Device, Size * scene.CascadeCount, Size, 1, Usage.RenderTarget, Format.R32F, Pool.Default))
        using (var atlasSurface = atlas.GetSurfaceLevel(0))
        using (var alpha = AlphaTexture())
        using (var declaration = new VertexDeclaration(Device, new[]
        {
            new VertexElement(0, 0, DeclarationType.Float3, DeclarationMethod.Default, DeclarationUsage.Position, 0),
            new VertexElement(0, 12, DeclarationType.Float3, DeclarationMethod.Default, DeclarationUsage.Normal, 0),
            new VertexElement(0, 24, DeclarationType.Float2, DeclarationMethod.Default, DeclarationUsage.TextureCoordinate, 0),
            VertexElement.VertexDeclarationEnd,
        }))
        {
            Device.DepthStencilSurface = null;
            Device.VertexDeclaration = declaration;
            Device.SetRenderState(RenderState.ZEnable, false);
            Device.SetRenderState(RenderState.AlphaBlendEnable, false);
            Device.SetRenderState(RenderState.AlphaTestEnable, false);
            Device.SetRenderState(RenderState.CullMode, Cull.None);
            Device.SetRenderState(RenderState.ColorWriteEnable, ColorWriteEnable.All);
            Device.SetRenderState(RenderState.SrgbWriteEnable, false);
            for (int sampler = 0; sampler < 2; sampler++)
            {
                Device.SetSamplerState(sampler, SamplerState.MinFilter, TextureFilter.Point);
                Device.SetSamplerState(sampler, SamplerState.MagFilter, TextureFilter.Point);
                Device.SetSamplerState(sampler, SamplerState.MipFilter, TextureFilter.None);
                Device.SetSamplerState(sampler, SamplerState.AddressU, TextureAddress.Clamp);
                Device.SetSamplerState(sampler, SamplerState.AddressV, TextureAddress.Clamp);
            }
            Device.SetTexture(1, null);
            Device.SetRenderTarget(0, atlasSurface);
            Device.Viewport = new Viewport(0, 0, Size * scene.CascadeCount, Size, 0, 1);
            Device.Clear(ClearFlags.Target, new Color4(1, 1, 1, 1), 1, 0);
            Device.VertexShader = VertexShaders["ShadowCaster" + scene.Variant];
            Device.PixelShader = PixelShaders["ShadowCaster" + scene.Variant];
            SetMatrix(true, 0, Matrix.Identity);
            Constant(4, scene.AlphaCaster ? 0.5f : 0, 1);
            Device.SetTexture(0, alpha);
            Device.BeginScene();
            for (int tile = 0; tile < scene.CascadeCount; tile++)
            {
                if (scene.Boundary && tile > 0) continue;
                Device.Viewport = new Viewport(tile * Size, 0, Size, Size, 0, 1);
                DrawQuad(scene.FullCaster ? 1 : 0.5f, 0.3f, false);
            }
            Device.EndScene();
            Device.SetRenderTarget(0, target);
            Device.Viewport = new Viewport(0, 0, Size, Size, 0, 1);
            Device.Clear(ClearFlags.Target, new Color4(1, 1, 1, 1), 1, 0);
            Device.VertexShader = VertexShaders["ShadowReceiver" + scene.Variant];
            Device.PixelShader = PixelShaders["ShadowReceiver" + scene.Variant];
            SetMatrix(true, 0, Matrix.Identity);
            var camera = Matrix.Identity;
            camera.M43 = scene.CameraDepth - 0.6f;
            SetMatrix(true, 4, camera);
            for (int tile = 0; tile < 4; tile++)
            {
                var shadow = Matrix.Identity;
                shadow.M11 = scene.Boundary ? 0 : 0.5f / scene.CascadeCount;
                shadow.M22 = -0.5f; shadow.M33 = 0;
                shadow.M41 = scene.Outside ? 2 : scene.Boundary ? 0.5f : (tile + 0.5f) / scene.CascadeCount;
                shadow.M42 = 0.5f; shadow.M43 = 0.6f;
                SetMatrix(false, tile * 4, shadow);
            }
            Constant(16, scene.CascadeCount > 1 ? 0.5f : 100, scene.CascadeCount > 1 ? 1 : 100,
                scene.CascadeCount > 1 ? 1.5f : 100, scene.CascadeCount > 1 ? 2 : 100);
            Constant(17, 0, 0, 0, 0); Constant(18, 0, 0, 0, 0);
            Constant(19, 0, 0, -1, 0);
            Constant(20, scene.Emissive ? 1 : 0.3f, scene.Emissive ? 1 : 0.3f, scene.Emissive ? 1 : 0.3f, 1);
            Constant(21, scene.Emissive ? 0 : 0.7f, scene.Emissive ? 0 : 0.7f, scene.Emissive ? 0 : 0.7f, scene.AlphaReceiver ? 1 : 0);
            // c22 はフォグと描き方、c23 は自己発光、c33 は影の濃さと薄くする距離です (面ごとの値を c20〜c23 にまとめた並び)。
            Constant(22, scene.FogEnd > 0 ? 1 : 0, 0, scene.FogEnd, scene.AlphaReceiver ? 0.5f : 0);
            Constant(23, 0, 0, 0, 0);
            Constant(33, 1, scene.FadeStart, scene.FadeEnd, 0);
            Constant(24, Size * scene.CascadeCount, Size, scene.CascadeCount, 1);
            Constant(25, 1); Constant(26, scene.Debug); Constant(27, 100, 100, 100, 100); Constant(28, 0, 0, 0, 0);
            Device.SetTexture(0, alpha); Device.SetTexture(1, atlas);
            Device.BeginScene(); DrawQuad(1, 0.6f, scene.BackFacing); Device.EndScene();
            string file = scene.Name + ".png";
            DiagnosticsCapture.SaveColorSurface(Device, target, Path.Combine(Output, file));
            using (var bitmap = new Bitmap(Path.Combine(Output, file)))
            {
                int left = bitmap.GetPixel(96, 128).R, right = bitmap.GetPixel(160, 128).R, corner = bitmap.GetPixel(16, 16).R;
                bool passed = Math.Abs(left - scene.ExpectedLeft) <= 2 && Math.Abs(right - scene.ExpectedRight) <= 2 && Math.Abs(corner - scene.ExpectedCorner) <= 2;
                Cases.Add(new { name = scene.Name, passed, image = file, left, right, corner, expected = new[] { scene.ExpectedLeft, scene.ExpectedRight, scene.ExpectedCorner } });
                if (!passed) Failures++;
                Console.WriteLine((passed ? "PASS " : "FAIL ") + scene.Name + ": " + left + ", " + right + ", " + corner);
            }
            Device.SetTexture(0, null); Device.SetTexture(1, null);
        }
    }
}
