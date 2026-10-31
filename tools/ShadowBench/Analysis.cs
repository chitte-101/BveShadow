using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Rendering;

using NMatrix = System.Numerics.Matrix4x4;

namespace ShadowBench
{
    /// <summary>
    /// 見た目の検査のために、影を重ねる前の画面・重ねた後の画面・画素ごとの距離を読み戻します。
    /// 読み戻しは GPU を待つので、時間を測る走行では使いません。
    /// </summary>
    internal sealed class Grabber : IDisposable
    {
        public readonly int Width, Height;
        public readonly int[] Final, Plain, Depth;
        public readonly float[] Factor, Meters;
        private readonly Surface PlainTarget, DepthTarget, DepthZ, SysFinal, SysPlain, SysDepth;
        private readonly VertexShader DepthVs;
        private readonly PixelShader DepthPs;

        /// <summary>距離の画像で表せる最遠 [m] です。これより遠い画素と空は無限遠として扱います。</summary>
        public const float MaxMeters = 4096;

        private const string DepthSource = @"
row_major float4x4 g_Clip : register(c0);
row_major float4x4 g_Camera : register(c4);
struct VSOut { float4 Position : POSITION; float Z : TEXCOORD0; };
VSOut VSMain(float4 p : POSITION) { VSOut o; o.Position = mul(float4(p.xyz, 1), g_Clip); o.Z = mul(float4(p.xyz, 1), g_Camera).z; return o; }
float4 PSMain(float z : TEXCOORD0) : COLOR0 { float d = saturate(z / 4096.0) * 255.0; float hi = floor(d); return float4(hi / 255.0, frac(d), 0, 1); }
";

        public Grabber(Device device, int width, int height)
        {
            Width = width;
            Height = height;
            Final = new int[width * height];
            Plain = new int[width * height];
            Depth = new int[width * height];
            Factor = new float[width * height];
            Meters = new float[width * height];
            PlainTarget = Surface.CreateRenderTarget(device, width, height, Format.X8R8G8B8, MultisampleType.None, 0, false);
            DepthTarget = Surface.CreateRenderTarget(device, width, height, Format.A8R8G8B8, MultisampleType.None, 0, false);
            DepthZ = Surface.CreateDepthStencil(device, width, height, Format.D24S8, MultisampleType.None, 0, true);
            SysFinal = Surface.CreateOffscreenPlain(device, width, height, Format.X8R8G8B8, Pool.SystemMemory);
            SysPlain = Surface.CreateOffscreenPlain(device, width, height, Format.X8R8G8B8, Pool.SystemMemory);
            SysDepth = Surface.CreateOffscreenPlain(device, width, height, Format.A8R8G8B8, Pool.SystemMemory);
            using (ShaderBytecode vs = ShaderBytecode.Compile(DepthSource, null, null, "VSMain", "vs_3_0", ShaderFlags.OptimizationLevel3))
                DepthVs = new VertexShader(device, vs);
            using (ShaderBytecode ps = ShaderBytecode.Compile(DepthSource, null, null, "PSMain", "ps_3_0", ShaderFlags.OptimizationLevel3))
                DepthPs = new PixelShader(device, ps);
        }

        /// <summary>BVE が描き終えた画面 (影を重ねる前) を写し取ります。</summary>
        public void CopyPlain(Driver driver) => driver.Device.StretchRectangle(driver.BackBuffer, PlainTarget, TextureFilter.None);

        /// <summary>影を重ねたあとの画面と、記録した物の距離を読み戻し、画素ごとの影の割合 (重ねた後 ÷ 前) と距離を求めます。</summary>
        public void CaptureAfter(Driver driver)
        {
            Device device = driver.Device;
            device.SetRenderTarget(0, DepthTarget);
            device.DepthStencilSurface = DepthZ;
            device.Viewport = new Viewport(0, 0, Width, Height, 0, 1);
            device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 1, 1, 1), 1, 0);
            device.SetRenderState(RenderState.ZEnable, ZBufferType.UseZBuffer);
            device.SetRenderState(RenderState.ZWriteEnable, true);
            device.SetRenderState(RenderState.ZFunc, Compare.LessEqual);
            device.SetRenderState(RenderState.CullMode, Cull.Counterclockwise);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.AlphaTestEnable, false);
            device.SetRenderState(RenderState.ColorWriteEnable, ColorWriteEnable.All);
            device.SetRenderState(RenderState.SrgbWriteEnable, false);
            device.VertexShader = DepthVs;
            device.PixelShader = DepthPs;
            IReadOnlyList<DrawRecord> draws = driver.Recorder.Draws;
            for (int i = 0; i < draws.Count; i++)
            {
                DrawRecord draw = draws[i];
                if (draw.TransparentPass) continue;
                device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * driver.ProjectionNumerics));
                device.SetVertexShaderConstant(4, MatrixConvert.ToSlimDX(draw.ModelToCamera));
                foreach (SubsetInfo subset in draw.Model.Subsets)
                    if (!subset.IsLate) draw.Model.Mesh.DrawSubset(subset.Index);
            }
            device.VertexShader = null;
            device.PixelShader = null;
            device.SetRenderTarget(0, driver.BackBuffer);
            device.DepthStencilSurface = driver.DepthBuffer;

            device.GetRenderTargetData(driver.BackBuffer, SysFinal);
            device.GetRenderTargetData(PlainTarget, SysPlain);
            device.GetRenderTargetData(DepthTarget, SysDepth);
            Read(SysFinal, Final);
            Read(SysPlain, Plain);
            Read(SysDepth, Depth);
            for (int i = 0; i < Final.Length; i++)
            {
                int d = Depth[i];
                float meters = (((d >> 16) & 0xFF) + ((d >> 8) & 0xFF) / 255f) / 255f * MaxMeters;
                Meters[i] = meters >= MaxMeters - 20 ? float.PositiveInfinity : meters;
                Factor[i] = (Luma(Final[i]) + 2) / (Luma(Plain[i]) + 2);
            }
        }

        private static float Luma(int c) => 0.299f * ((c >> 16) & 0xFF) + 0.587f * ((c >> 8) & 0xFF) + 0.114f * (c & 0xFF);

        private void Read(Surface surface, int[] target)
        {
            DataRectangle data = surface.LockRectangle(LockFlags.ReadOnly);
            try
            {
                for (int y = 0; y < Height; y++)
                {
                    data.Data.Position = (long)y * data.Pitch;
                    data.Data.ReadRange(target, y * Width, Width);
                }
            }
            finally
            {
                surface.UnlockRectangle();
            }
        }

        public void Dispose()
        {
            DepthVs?.Dispose();
            DepthPs?.Dispose();
            PlainTarget?.Dispose();
            DepthTarget?.Dispose();
            DepthZ?.Dispose();
            SysFinal?.Dispose();
            SysPlain?.Dispose();
            SysDepth?.Dispose();
        }
    }

    /// <summary>距離の帯です。カスケードの区切り (20/60/200/450/600 m) と描画距離の検査に合わせます。</summary>
    internal static class Bands
    {
        public static readonly float[] Edges = { 0, 60, 200, 450, 700, float.PositiveInfinity };
        public static readonly string[] Names = { "0-60m", "60-200m", "200-450m", "450-700m", "700m+" };
        public static int Count => Names.Length;

        public static int Of(float meters)
        {
            for (int i = 0; i < Count; i++) if (meters < Edges[i + 1]) return i;
            return Count - 1;
        }
    }

    /// <summary>
    /// 走行中のちらつき・急な出現 (ポップイン)・うねり (ムニュー) を数えます。
    /// 前のフレームの影の割合を、カメラの動きと画素ごとの距離から今のフレームの画素へ移し (再投影)、同じ物の同じ点で影がどれだけ変わったかを測ります。
    /// 視差 (カメラが動いて物が画面上を動くこと) は差に入りません。物の陰から現れた点 (距離が合わない点) は比べません。
    /// 太陽は動かないので、正しい影なら差はほぼ 0 です。差が出るのは、影が急に現れた・消えた (カスケードの切り替わり、描き直し、打ち切り) か、影の縁が動いた (うねり) 所です。
    /// 自列車の影 (自列車と一緒に動く) は近い帯にだけ出ます。
    /// </summary>
    internal sealed class MotionStats
    {
        public const int Block = 8;

        /// <summary>区画 (8×8 画素) の差の平均がこれを超えたら「急に変わった」とみなします (濃さ 0.45 の影が区画のおよそ 1/4 に現れた変化です)。</summary>
        public const float PopThreshold = 0.10f;

        public readonly double[] DeltaSum = new double[Bands.Count];
        public readonly long[] DeltaCount = new long[Bands.Count];
        public readonly long[] Pops = new long[Bands.Count];
        public readonly double[] DarkSum = new double[Bands.Count];
        public readonly long[] DarkCount = new long[Bands.Count];
        public readonly List<int> FramePops = new List<int>();

        /// <summary>フレームごとの記録 (距離程、比べた画素の差の平均、影の割合の平均、60 m より遠くで急に変わった区画の数) です。CSV に書きます。</summary>
        public readonly System.Text.StringBuilder Csv = new System.Text.StringBuilder("s,mean_delta,mean_factor,far_pops\n");
        public int Frames;
        public int WorstFrame = -1, WorstPops = -1;
        public double WorstS;

        private readonly int Width, Height, Columns, Rows;
        private readonly float[] PrevFactor, PrevZ;
        public readonly float[] Delta;
        private readonly double[] BlockSum;
        private readonly double[] BlockZ;
        private readonly int[] BlockCount, BlockAll;
        private readonly double[] BlockFactor;
        public readonly float[] BlockDelta;
        private bool HasPrevious;
        private DMatrix PrevWorldToCamera;

        public MotionStats(int width, int height)
        {
            Width = width;
            Height = height;
            Columns = width / Block;
            Rows = height / Block;
            PrevFactor = new float[width * height];
            PrevZ = new float[width * height];
            Delta = new float[width * height];
            BlockSum = new double[Columns * Rows];
            BlockZ = new double[Columns * Rows];
            BlockCount = new int[Columns * Rows];
            BlockAll = new int[Columns * Rows];
            BlockFactor = new double[Columns * Rows];
            BlockDelta = new float[Columns * Rows];
        }

        /// <summary>1 フレームぶんを足し、60 m より遠い区画で急に変わった区画の数を返します。最初のフレームは比べる相手が無いので −1 です。</summary>
        public int Add(Grabber g, Driver driver, double s)
        {
            DMatrix cameraToWorld = Driver.CameraToWorld(s);
            float m11 = driver.Projection.M11, m22 = driver.Projection.M22, m31 = driver.Projection.M31, m32 = driver.Projection.M32;
            Array.Clear(BlockSum, 0, BlockSum.Length);
            Array.Clear(BlockZ, 0, BlockZ.Length);
            Array.Clear(BlockCount, 0, BlockCount.Length);
            Array.Clear(BlockAll, 0, BlockAll.Length);
            Array.Clear(BlockFactor, 0, BlockFactor.Length);
            DMatrix toPrevious = HasPrevious ? cameraToWorld * PrevWorldToCamera : DMatrix.Identity;
            int columnsUsed = Columns * Block, rowsUsed = Rows * Block;
            for (int y = 0; y < Height; y++)
            {
                double ndcY = 1 - (y + 0.5) * 2.0 / Height;
                for (int x = 0; x < Width; x++)
                {
                    int i = y * Width + x;
                    Delta[i] = float.NaN;
                    float z = g.Meters[i];
                    if (float.IsInfinity(z)) continue;
                    int b = x < columnsUsed && y < rowsUsed ? (y / Block) * Columns + x / Block : -1;
                    if (b >= 0)
                    {
                        BlockAll[b]++;
                        BlockZ[b] += z;
                        BlockFactor[b] += g.Factor[i];
                    }
                    if (!HasPrevious) continue;
                    double ndcX = (x + 0.5) * 2.0 / Width - 1;
                    double cx = (ndcX - m31) * z / m11, cy = (ndcY - m32) * z / m22;
                    toPrevious.TransformPoint(cx, cy, z, out double px, out double py, out double pz);
                    if (pz < 1) continue;
                    double sx = ((px * m11 + pz * m31) / pz + 1) * 0.5 * Width - 0.5;
                    double sy = (1 - (py * m22 + pz * m32) / pz) * 0.5 * Height - 0.5;
                    int ix = (int)Math.Round(sx), iy = (int)Math.Round(sy);
                    if (ix < 0 || iy < 0 || ix >= Width || iy >= Height) continue;
                    int j = iy * Width + ix;
                    float previousZ = PrevZ[j];
                    if (float.IsInfinity(previousZ) || Math.Abs(previousZ - pz) > Math.Max(0.3, 0.02 * pz)) continue;
                    float d = Math.Abs(g.Factor[i] - PrevFactor[j]);
                    Delta[i] = d;
                    if (b >= 0)
                    {
                        BlockSum[b] += d;
                        BlockCount[b]++;
                    }
                }
            }
            double frameDelta = 0, frameFactor = 0;
            long frameCompared = 0, frameAll = 0;
            for (int b = 0; b < BlockAll.Length; b++)
            {
                frameDelta += BlockSum[b];
                frameCompared += BlockCount[b];
                frameFactor += BlockFactor[b];
                frameAll += BlockAll[b];
            }
            int farPops = 0;
            for (int b = 0; b < BlockAll.Length; b++)
            {
                BlockDelta[b] = float.NaN;
                if (BlockAll[b] < Block * Block / 2) continue;
                int band = Bands.Of((float)(BlockZ[b] / BlockAll[b]));
                DarkCount[band]++;
                if (BlockFactor[b] / BlockAll[b] < 0.85) DarkSum[band]++;
                if (!HasPrevious || BlockCount[b] < Block * Block / 2) continue;
                float delta = (float)(BlockSum[b] / BlockCount[b]);
                BlockDelta[b] = delta;
                DeltaSum[band] += delta;
                DeltaCount[band]++;
                if (delta > PopThreshold)
                {
                    Pops[band]++;
                    if (band > 0) farPops++;
                }
            }
            bool compared = HasPrevious;
            if (compared)
            {
                FramePops.Add(farPops);
                Frames++;
            }
            Csv.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{0:0.00},{1:0.00000},{2:0.00000},{3}\n", s,
                frameCompared > 0 ? frameDelta / frameCompared : 0, frameAll > 0 ? frameFactor / frameAll : 0, compared ? farPops : -1);
            Array.Copy(g.Factor, PrevFactor, PrevFactor.Length);
            Array.Copy(g.Meters, PrevZ, PrevZ.Length);
            PrevWorldToCamera = cameraToWorld.InverseRigid();
            HasPrevious = true;
            return compared ? farPops : -1;
        }

        public object ToReport()
        {
            var bands = new List<object>();
            for (int i = 0; i < Bands.Count; i++)
            {
                bands.Add(new
                {
                    band = Bands.Names[i],
                    meanDelta = DeltaCount[i] > 0 ? DeltaSum[i] / DeltaCount[i] : 0,
                    popsPerFrame = Frames > 0 ? (double)Pops[i] / Frames : 0,
                    darkFraction = DarkCount[i] > 0 ? DarkSum[i] / DarkCount[i] : 0,
                    comparedBlocks = DeltaCount[i],
                });
            }
            var sorted = new List<int>(FramePops);
            sorted.Sort();
            int framesWithPops = 0;
            foreach (int p in FramePops) if (p >= 4) framesWithPops++;
            return new
            {
                frames = Frames,
                popThreshold = PopThreshold,
                farPopsP99 = sorted.Count > 0 ? sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(sorted.Count * 0.99) - 1)] : 0,
                farPopsMax = sorted.Count > 0 ? sorted[sorted.Count - 1] : 0,
                framesWithFarPops4OrMore = framesWithPops,
                worstFrame = WorstFrame,
                worstS = WorstS,
                bands,
            };
        }

        /// <summary>画素ごとの差を赤で重ねた画像です。急に変わった区画 (PopThreshold 超え) は黄色の枠で囲みます。比べられなかった画素は暗くします。</summary>
        public void SaveDelta(int[] final, string path)
        {
            var pixels = new int[final.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                int c = final[i];
                int r = ((c >> 16) & 0xFF) / 2, gr = ((c >> 8) & 0xFF) / 2, bl = (c & 0xFF) / 2;
                float d = Delta[i];
                if (float.IsNaN(d)) { r /= 2; gr /= 2; bl /= 2; }
                else r = Math.Min(255, r + (int)(d * 1000));
                pixels[i] = (r << 16) | (gr << 8) | bl;
            }
            for (int by = 0; by < Rows; by++)
            {
                for (int bx = 0; bx < Columns; bx++)
                {
                    float d = BlockDelta[by * Columns + bx];
                    if (float.IsNaN(d) || d <= PopThreshold) continue;
                    for (int k = 0; k < Block; k++)
                    {
                        pixels[(by * Block) * Width + bx * Block + k] = 0xFFFF00;
                        pixels[(by * Block + Block - 1) * Width + bx * Block + k] = 0xFFFF00;
                        pixels[(by * Block + k) * Width + bx * Block] = 0xFFFF00;
                        pixels[(by * Block + k) * Width + bx * Block + Block - 1] = 0xFFFF00;
                    }
                }
            }
            Images.SaveArgb(pixels, Width, Height, path);
        }
    }

    /// <summary>止まった場面で、比べる側の影 (test) が基準の影 (reference) の暗い所をどれだけ暗くしているかを、距離の帯ごとに数えます。</summary>
    internal static class Coverage
    {
        public static object Compare(Grabber test, float[] referenceFactor, float[] referenceMeters)
        {
            var refDark = new long[Bands.Count];
            var hit = new long[Bands.Count];
            var refLit = new long[Bands.Count];
            var falseDark = new long[Bands.Count];
            var absDiff = new double[Bands.Count];
            var pixels = new long[Bands.Count];
            for (int i = 0; i < test.Factor.Length; i++)
            {
                float meters = referenceMeters[i];
                if (float.IsInfinity(meters)) continue;
                int band = Bands.Of(meters);
                pixels[band]++;
                absDiff[band] += Math.Abs(test.Factor[i] - referenceFactor[i]);
                bool r = referenceFactor[i] < 0.85f, t = test.Factor[i] < 0.85f;
                if (r)
                {
                    refDark[band]++;
                    if (t) hit[band]++;
                }
                else if (referenceFactor[i] > 0.95f)
                {
                    refLit[band]++;
                    if (t) falseDark[band]++;
                }
            }
            var bands = new List<object>();
            for (int b = 0; b < Bands.Count; b++)
            {
                bands.Add(new
                {
                    band = Bands.Names[b],
                    pixels = pixels[b],
                    referenceDarkPixels = refDark[b],
                    darkRecall = refDark[b] > 0 ? (double)hit[b] / refDark[b] : 1,
                    falseDarkRate = refLit[b] > 0 ? (double)falseDark[b] / refLit[b] : 0,
                    meanAbsFactorDiff = pixels[b] > 0 ? absDiff[b] / pixels[b] : 0,
                });
            }
            return bands;
        }
    }

    internal static class Images
    {
        public static void SaveArgb(int[] pixels, int width, int height, string path)
        {
            using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb))
            {
                BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    for (int y = 0; y < height; y++) Marshal.Copy(pixels, y * width, bits.Scan0 + y * bits.Stride, width);
                }
                finally
                {
                    bitmap.UnlockBits(bits);
                }
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        /// <summary>影の割合を灰色で保存します (1 = 白、0.5 = 中間の灰色)。空は青です。</summary>
        public static void SaveFactor(Grabber g, string path)
        {
            var pixels = new int[g.Factor.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                if (float.IsInfinity(g.Meters[i])) { pixels[i] = 0x406080; continue; }
                int v = (int)Math.Max(0, Math.Min(255, g.Factor[i] * 255));
                pixels[i] = (v << 16) | (v << 8) | v;
            }
            SaveArgb(pixels, g.Width, g.Height, path);
        }
    }
}
