using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

using SlimDX;
using SlimDX.Direct3D9;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 原因調査のために、画面・影マップ・描画したモデルの一覧をファイルに保存します。
    /// シナリオを開いてから一定フレーム後に 1 回と、capture.request ファイルが置かれたときに保存します。
    /// </summary>
    internal sealed class DiagnosticsCapture
    {
        private const int AutoCaptureFrame = 180;
        private const int RequestCheckInterval = 30;

        private readonly string BaseDirectory;
        private readonly string RequestPath;
        private readonly bool AutoCapture;

        private int FrameCount;
        private int DirectoryCount;
        private bool HasAutoCaptured;

        public DiagnosticsCapture(string pluginDirectory, bool autoCapture)
        {
            BaseDirectory = Path.Combine(pluginDirectory, "diagnostics");
            RequestPath = Path.Combine(pluginDirectory, "capture.request");
            AutoCapture = autoCapture;
        }

        public void Reset()
        {
            FrameCount = 0;
            HasAutoCaptured = false;
        }

        /// <summary>このフレームで保存するかどうかを返します。1 フレームに 1 回だけ呼びます。</summary>
        public bool ShouldCapture()
        {
            FrameCount++;

            if (AutoCapture && !HasAutoCaptured && FrameCount >= AutoCaptureFrame)
            {
                HasAutoCaptured = true;
                return true;
            }

            if (FrameCount % RequestCheckInterval != 0) return false;
            try
            {
                if (!File.Exists(RequestPath)) return false;
                File.Delete(RequestPath);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        public string CreateDirectory()
        {
            string path = Path.Combine(BaseDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + (++DirectoryCount));
            Directory.CreateDirectory(path);
            return path;
        }

        /// <summary>レンダーターゲットの内容を PNG に保存します。マルチサンプルの場合は通常の面へ縮小コピーしてから読みます。</summary>
        public static void SaveColorSurface(Device device, Surface source, string path)
        {
            SurfaceDescription desc = source.Description;
            if (desc.Format != Format.X8R8G8B8 && desc.Format != Format.A8R8G8B8)
            {
                File.WriteAllText(Path.ChangeExtension(path, ".txt"), $"画面の形式 {desc.Format} は保存に対応していません。");
                return;
            }

            Surface resolved = null;
            Surface readback = null;
            try
            {
                Surface readable = source;
                if (desc.MultisampleType != MultisampleType.None)
                {
                    resolved = Surface.CreateRenderTarget(device, desc.Width, desc.Height, desc.Format, MultisampleType.None, 0, false);
                    device.StretchRectangle(source, resolved, TextureFilter.None);
                    readable = resolved;
                }

                readback = Surface.CreateOffscreenPlain(device, desc.Width, desc.Height, desc.Format, Pool.SystemMemory);
                device.GetRenderTargetData(readable, readback);

                DataRectangle data = readback.LockRectangle(LockFlags.ReadOnly);
                try
                {
                    using (var bitmap = new Bitmap(desc.Width, desc.Height, PixelFormat.Format32bppRgb))
                    {
                        BitmapData bits = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, desc.Width, desc.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                        try
                        {
                            var row = new byte[desc.Width * 4];
                            for (int y = 0; y < desc.Height; y++)
                            {
                                data.Data.Position = (long)y * data.Pitch;
                                data.Data.Read(row, 0, row.Length);
                                Marshal.Copy(row, 0, bits.Scan0 + y * bits.Stride, row.Length);
                            }
                        }
                        finally
                        {
                            bitmap.UnlockBits(bits);
                        }
                        bitmap.Save(path, ImageFormat.Png);
                    }
                }
                finally
                {
                    readback.UnlockRectangle();
                    data.Data.Dispose();
                }
            }
            finally
            {
                readback?.Dispose();
                resolved?.Dispose();
            }
        }

        /// <summary>
        /// R32F の影マップを白黒の PNG に保存します。物体のない部分 (深度 1) は白、光源に近いほど黒です。
        /// 物体のある範囲で濃淡を引き伸ばします。
        /// </summary>
        /// <param name="tileCount">横に並んだカスケードの枚数です。濃淡はカスケードごとに引き伸ばします。</param>
        public static void SaveDepthSurface(Device device, Surface source, string path, int tileCount, out float minDepth, out int coveredPixels)
        {
            SurfaceDescription desc = source.Description;
            if (desc.Format != Format.R32F) throw new ArgumentException("影マップは R32F 形式である必要があります。", nameof(source));
            using (Surface readback = Surface.CreateOffscreenPlain(device, desc.Width, desc.Height, Format.R32F, Pool.SystemMemory))
            {
                device.GetRenderTargetData(source, readback);

                var depths = new float[desc.Width * desc.Height];
                DataRectangle data = readback.LockRectangle(LockFlags.ReadOnly);
                try
                {
                    var row = new float[desc.Width];
                    for (int y = 0; y < desc.Height; y++)
                    {
                        data.Data.Position = (long)y * data.Pitch;
                        data.Data.ReadRange(row, 0, desc.Width);
                        Array.Copy(row, 0, depths, y * desc.Width, desc.Width);
                    }
                }
                finally
                {
                    readback.UnlockRectangle();
                    data.Data.Dispose();
                }

                minDepth = 1;
                coveredPixels = 0;
                foreach (float d in depths)
                {
                    if (d < 0.99999f)
                    {
                        coveredPixels++;
                        if (d < minDepth) minDepth = d;
                    }
                }

                // カスケードごとに濃淡を引き伸ばします。手前のカスケードは深度の幅が狭く、全体でそろえると真っ平らに見えるためです。
                int tiles = Math.Max(1, Math.Min(desc.Width, tileCount));
                var tileMin = new float[tiles];
                var tileRange = new float[tiles];
                for (int t = 0; t < tiles; t++)
                {
                    float lo = 1, hi = 0;
                    for (int y = 0; y < desc.Height; y++)
                    {
                        for (int x = t * desc.Width / tiles; x < (t + 1) * desc.Width / tiles; x++)
                        {
                            float d = depths[y * desc.Width + x];
                            if (!(d < 0.99999f)) continue;
                            if (d < lo) lo = d;
                            if (d > hi) hi = d;
                        }
                    }
                    tileMin[t] = lo;
                    tileRange[t] = Math.Max(1e-6f, hi - lo);
                }

                using (var bitmap = new Bitmap(desc.Width, desc.Height, PixelFormat.Format32bppRgb))
                {
                    BitmapData bits = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, desc.Width, desc.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                    try
                    {
                        var row = new int[desc.Width];
                        for (int y = 0; y < desc.Height; y++)
                        {
                            for (int x = 0; x < desc.Width; x++)
                            {
                                float d = depths[y * desc.Width + x];
                                int t = Math.Min(tiles - 1, ((x + 1) * tiles - 1) / desc.Width);
                                int v = !(d < 0.99999f) ? 255 : (int)(Math.Max(0, Math.Min(1, (d - tileMin[t]) / tileRange[t])) * 230);
                                row[x] = (v << 16) | (v << 8) | v;
                            }
                            Marshal.Copy(row, 0, bits.Scan0 + y * bits.Stride, desc.Width);
                        }
                    }
                    finally
                    {
                        bitmap.UnlockBits(bits);
                    }
                    bitmap.Save(path, ImageFormat.Png);
                }
            }
        }
    }
}
