using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using SlimDX;
using SlimDX.Direct3D9;
using BveShadow.Core;
using BveShadow.Rendering;
using NVector3 = System.Numerics.Vector3;
using NMatrix = System.Numerics.Matrix4x4;
using BoundingSphere = BveShadow.Core.BoundingSphere;

internal static class IntegrationChecks
{
    public static void Run(Device device, string output, Action<string, bool, string> record)
    {
        ShaderCacheChecks.Run(device, record);
        RunMode(device, output, MultisampleType.None, record);
        // Unsupported MSAA is a failed check so a machine cannot silently report complete rendering coverage.
        RunMode(device, output, MultisampleType.FourSamples, record);
    }

    private static void RunMode(Device device, string output, MultisampleType multisample, Action<string, bool, string> record)
    {
        string name = multisample == MultisampleType.None ? "renderer-single-sample" : "renderer-msaa4";
        try
        {
            using (var target = Surface.CreateRenderTarget(device, 320, 288, Format.X8R8G8B8, multisample, 0, false))
            using (var depth = Surface.CreateDepthStencil(device, 320, 288, Format.D24S8, multisample, 0, false))
            // D3D9 does not support antialiasing with multiple render targets.
            using (var extraTarget = multisample == MultisampleType.None
                ? Surface.CreateRenderTarget(device, 320, 288, Format.X8R8G8B8, multisample, 0, false) : null)
            using (var mesh = CreateMesh(device))
            {
                try
                {
                var warnings = new List<string>();
                var settings = ShadowSettings.Parse(new[]
                {
                    "Resolution=512", "Cascades=20", "OwnTrainShadow=false", "AutoCapture=false", "Softness=1",
                    "Darkness=0", "AmbientDarkness=0.5", "ShadowTint=0", "MinBrightness=0", "NormalOffset=0",
                    // 光源に背を向けた板を AmbientDarkness で暗くできるかで配管を確かめるので、その暗化を使うモデルの法線の方式にします。
                    "ShadowNormals=mesh",
                }, warnings);
                if (warnings.Count != 0) throw new InvalidOperationException(string.Join("; ", warnings));
                string directory = Path.Combine(output, name);
                Directory.CreateDirectory(directory);
                var capture = new DiagnosticsCapture(directory, false);
                using (var renderer = new ShadowRenderer(settings, capture))
                {
                    var subset = new SubsetInfo { Index = 0, Alpha = 1, Ambient = new NVector3(0.3f), Diffuse = new NVector3(0.7f) };
                    var model = (ModelInfo)Activator.CreateInstance(typeof(ModelInfo), BindingFlags.Instance | BindingFlags.NonPublic, null,
                        new object[] { mesh, new[] { subset }, new BoundingSphere(new NVector3(0, 0, 5), 7.1f),
                            new NVector3(-5, -5, 5), new NVector3(5, 5, 5), true, false }, null);
                    var frame = new FrameRecorder(new ModelInfoCache());
                    frame.BeginFrame();
                    var records = (List<DrawRecord>)typeof(FrameRecorder).GetField("Records", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(frame);
                    records.Add(new DrawRecord
                    {
                        Model = model, ModelToCamera = NMatrix.Identity, CullMode = Cull.None, Lighting = true,
                        ZEnable = 1, ZWrite = true, ZFunc = (int)Compare.LessEqual,
                    });
                    frame.EndFrame();
                    var viewport = new Viewport(32, 16, 256, 256, 0, 1);
                    Prepare(device, target, depth, viewport, extraTarget);
                    device.SetRenderTarget(1, null);
                    DiagnosticsCapture.SaveColorSurface(device, target, Path.Combine(directory, "clear.png"));
                    device.SetRenderTarget(1, extraTarget);
                    device.Viewport = viewport;
                    device.BeginScene();
                    renderer.Render(device, frame);
                    device.EndScene();
                    bool stateOk = HasExpectedState(device, target, depth, viewport, extraTarget);
                    record(name + "-surface-lifetime", !target.Disposed && !depth.Disposed && (extraTarget == null || !extraTarget.Disposed),
                        "Caller-owned render target and depth wrappers remain usable; targetDisposed=" + target.Disposed + ", depthDisposed=" + depth.Disposed);
                    string normalPath = Path.Combine(directory, "normal.png");
                    DiagnosticsCapture.SaveColorSurface(device, target, normalPath);
                    int receiverDraws = renderer.LastReceiverDraws;
                    using (var bitmap = new Bitmap(normalPath))
                    {
                        int center = bitmap.GetPixel(160, 144).R;
                        int insideLeft = bitmap.GetPixel(40, 144).R;
                        int insideRight = bitmap.GetPixel(280, 144).R;
                        int outside = bitmap.GetPixel(8, 144).R;
                        bool viewportOk = center < 230 && Math.Abs(center - insideLeft) < 3 && Math.Abs(center - insideRight) < 3 && outside == 255;
                        record(name + "-viewport", viewportOk, "center=" + center + ", left=" + insideLeft + ", right=" + insideRight + ", outside=" + outside);
                    }
                    record(name + "-state", stateOk, "Original render target, depth, viewport, render and sampler states are restored. Additional MRT=" + (extraTarget != null));
                    record(name + "-draw-count", receiverDraws == 1 && renderer.LastCasterDraws == 1,
                        "casters=" + renderer.LastCasterDraws + ", receivers=" + receiverDraws);

                    // Force the same capture path used by the plugin without rendering 30 frames.
                    typeof(DiagnosticsCapture).GetField("FrameCount", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(capture, 29);
                    File.WriteAllText(Path.Combine(directory, "capture.request"), "");
                    Prepare(device, target, depth, viewport, extraTarget);
                    device.BeginScene();
                    renderer.Render(device, frame);
                    device.EndScene();
                    string capturePath = Path.Combine(directory, "capture.png");
                    DiagnosticsCapture.SaveColorSurface(device, target, capturePath);
                    bool same = PixelsEqual(normalPath, capturePath);
                    string[] captures = Directory.GetDirectories(Path.Combine(directory, "diagnostics"));
                    string sceneReport = captures.Length == 1 ? File.ReadAllText(Path.Combine(captures[0], "scene.txt")) : "";
                    bool captureOk = captures.Length == 1 && File.Exists(Path.Combine(captures[0], "2_shadow_on.png"))
                        && File.Exists(Path.Combine(captures[0], "4_shadow_map.png")) && !sceneReport.Contains("失敗");
                    record(name + "-capture-invariant", same && receiverDraws == renderer.LastReceiverDraws && HasExpectedState(device, target, depth, viewport, extraTarget),
                        "Capture leaves output pixels, receiver count and original device state unchanged; pixelsEqual=" + same);
                    record(name + "-capture-files", captureOk, "The diagnostic screenshot, shadow map and scene report are saved without capture errors.");
                    TestTransparency(device, renderer, frame, records, subset, target, depth, viewport, name, record);
                    // GUIで解像度だけを変更したときも、次の描画で影マップを作り直せることを確認します。
                    settings.CopyFrom(ShadowSettings.Parse(new[]{"Resolution=1024", "Cascades=20", "OwnTrainShadow=false"},null));
                    Prepare(device, target, depth, viewport, extraTarget);
                    device.BeginScene(); renderer.Render(device, frame); device.EndScene();
                    int actualResolution = (int)typeof(ShadowRenderer).GetField("Resolution", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(renderer);
                    record(name + "-live-resolution-change", actualResolution == 1024 && HasExpectedState(device,target,depth,viewport,extraTarget), "Changing resolution from 512 to 1024 recreates the atlas and preserves caller device state.");
                }
                }
                finally
                {
                    device.DepthStencilSurface = null;
                    device.SetRenderTarget(1, null);
                    using (Surface backBuffer = device.GetBackBuffer(0, 0)) device.SetRenderTarget(0, backBuffer);
                }
            }
        }
        catch (Exception ex)
        {
            record(name, false, ex.ToString());
        }
    }

    private static void TestTransparency(Device device, ShadowRenderer renderer, FrameRecorder frame, List<DrawRecord> records,
        SubsetInfo subset, Surface target, Surface depth, Viewport viewport, string name, Action<string, bool, string> record)
    {
        DrawRecord draw = records[0];
        draw.TransparentPass = true;
        records[0] = draw;
        subset.Alpha = 0.9f;
        Prepare(device, target, depth, viewport);
        device.BeginScene(); renderer.Render(device, frame); device.EndScene();
        bool highAlphaCasts = renderer.LastCasterDraws == 1;
        subset.Alpha = 0.1f;
        Prepare(device, target, depth, viewport);
        device.BeginScene(); renderer.Render(device, frame); device.EndScene();
        record(name + "-transparent-alpha", highAlphaCasts && renderer.LastCasterDraws == 0,
            "High-alpha transparent-pass material casts; material below AlphaThreshold does not cast.");
    }

    private static bool PixelsEqual(string first, string second)
    {
        using (var a = new Bitmap(first))
        using (var b = new Bitmap(second))
        {
            if (a.Size != b.Size) return false;
            for (int y = 0; y < a.Height; y++)
                for (int x = 0; x < a.Width; x++)
                    if (a.GetPixel(x, y).ToArgb() != b.GetPixel(x, y).ToArgb()) return false;
            return true;
        }
    }

    private static bool HasExpectedState(Device device, Surface target, Surface depth, Viewport expected, Surface extraTarget)
    {
        // SlimDX interns wrappers. These getters return the same caller-owned instances.
        Surface actualTarget = device.GetRenderTarget(0);
        Surface actualDepth = device.DepthStencilSurface;
        Surface actualExtra = extraTarget == null ? null : device.GetRenderTarget(1);
        Viewport actual = device.Viewport;
        return !target.Disposed && !depth.Disposed
            && actualTarget.ComPointer == target.ComPointer && actualDepth.ComPointer == depth.ComPointer
            && (extraTarget == null || actualExtra.ComPointer == extraTarget.ComPointer)
            && actual.X == expected.X && actual.Y == expected.Y && actual.Width == expected.Width && actual.Height == expected.Height
            && device.GetRenderState(RenderState.ZWriteEnable) == 1 && device.GetRenderState(RenderState.CullMode) == (int)Cull.Clockwise
            && device.GetRenderState(RenderState.SrgbWriteEnable) == 1
            && device.GetSamplerState(0, SamplerState.AddressU) == (int)TextureAddress.Mirror;
    }

    private static void Prepare(Device device, Surface target, Surface depth, Viewport viewport, Surface extraTarget = null)
    {
        device.DepthStencilSurface = null;
        device.SetRenderTarget(0, target);
        device.SetRenderTarget(1, null);
        device.DepthStencilSurface = depth;
        device.Viewport = new Viewport(0, 0, 320, 288, 0, 1);
        device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 1, 1, 1), 1, 0);
        device.SetRenderTarget(1, extraTarget);
        device.Viewport = viewport;
        device.SetTransform(TransformState.World, Matrix.Identity);
        device.SetTransform(TransformState.View, Matrix.Identity);
        device.SetTransform(TransformState.Projection, Matrix.PerspectiveFovLH((float)Math.PI / 2, 1, 0.1f, 100));
        device.SetLight(0, new Light { Type = LightType.Directional, Direction = new Vector3(0, 1, 0),
            Diffuse = new Color4(1, 1, 1, 1), Ambient = new Color4(1, 0.2f, 0.2f, 0.2f) });
        device.EnableLight(0, true);
        device.SetRenderState(RenderState.Ambient, new Color4(1, 0.2f, 0.2f, 0.2f).ToArgb());
        device.SetRenderState(RenderState.ZEnable, true);
        device.SetRenderState(RenderState.ZWriteEnable, true);
        device.SetRenderState(RenderState.ZFunc, Compare.LessEqual);
        device.SetRenderState(RenderState.FogEnable, false);
        device.SetRenderState(RenderState.CullMode, Cull.Clockwise);
        device.SetRenderState(RenderState.SrgbWriteEnable, true);
        device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Mirror);
    }

    private static Mesh CreateMesh(Device device)
    {
        var mesh = new Mesh(device, 2, 4, MeshFlags.Managed, VertexFormat.Position | VertexFormat.Normal);
        using (DataStream data = mesh.LockVertexBuffer(LockFlags.None))
            data.WriteRange(new[] { -5f, 5f, 5f, 0f, 0f, -1f, 5f, 5f, 5f, 0f, 0f, -1f,
                -5f, -5f, 5f, 0f, 0f, -1f, 5f, -5f, 5f, 0f, 0f, -1f });
        mesh.UnlockVertexBuffer();
        using (DataStream data = mesh.LockIndexBuffer(LockFlags.None)) data.WriteRange(new short[] { 0, 1, 2, 2, 1, 3 });
        mesh.UnlockIndexBuffer();
        using (DataStream data = mesh.LockAttributeBuffer(LockFlags.None)) data.WriteRange(new[] { 0, 0 });
        mesh.UnlockAttributeBuffer();
        return mesh;
    }
}
