using System;
using System.Diagnostics;
using System.Threading;
using SlimDX.Direct3D9;
using BveShadow.Rendering;

/// <summary>
/// 裏で先にコンパイルしておいたシェーダー (ShaderSet.PrepareInBackground) から、描画のスレッドで待たずに作れるかを確かめ、
/// その場でコンパイルしたときとの時間を並べます。
/// </summary>
internal static class ShaderCacheChecks
{
    public static void Run(Device device, Action<string, bool, string> record)
    {
        const string name = "shader-cache";
        try
        {
            // その場でコンパイルする時間 (裏で先にコンパイルしていないとき) です。
            var watch = Stopwatch.StartNew();
            using (ShaderSet receiver = ShaderSet.Compile(device, "ShadowReceiver.hlsl"))
            {
            }
            double receiverInline = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            double glassInline;
            double glassInstancedInline;
            using (ShaderSet glass = ShaderSet.Compile(device, "GlassCaster.hlsl"))
            {
                glassInline = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                if (!glass.EnsureInstanced(device, out Exception error)) throw new InvalidOperationException("instanced VS", error);
                glassInstancedInline = watch.Elapsed.TotalMilliseconds;
            }

            // 拡張機能を読み込んだときと同じく裏で始め、シナリオを読み込む間の代わりに待ってから作ります。
            ShadowRenderer.PrepareShaders();
            Thread.Sleep(8000);
            watch.Restart();
            double receiverPrepared;
            using (ShaderSet receiver = ShaderSet.Compile(device, "ShadowReceiver.hlsl"))
            {
                receiverPrepared = watch.Elapsed.TotalMilliseconds;
            }
            watch.Restart();
            double glassPrepared;
            double glassInstancedPrepared;
            using (ShaderSet glass = ShaderSet.Compile(device, "GlassCaster.hlsl"))
            {
                glassPrepared = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                if (!glass.EnsureInstanced(device, out Exception error)) throw new InvalidOperationException("instanced VS", error);
                glassInstancedPrepared = watch.Elapsed.TotalMilliseconds;
            }

            bool passed = receiverPrepared < receiverInline / 4 && glassInstancedPrepared < Math.Max(5, glassInstancedInline / 4);
            record(name, passed, string.Format(
                "ShadowReceiver inline {0:F1} ms, prepared {1:F1} ms; GlassCaster inline {2:F1} ms + instanced {3:F1} ms, prepared {4:F1} ms + instanced {5:F1} ms",
                receiverInline, receiverPrepared, glassInline, glassInstancedInline, glassPrepared, glassInstancedPrepared));
        }
        catch (Exception ex)
        {
            record(name, false, ex.ToString());
        }
    }
}
