using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;
using BveShadow.Rendering;
using ShadowBench;

namespace BveShadowBenchmark
{
    /// <summary>測っている途中の様子です。</summary>
    internal struct MeasureProgress
    {
        public double Fraction;
        public double SecondsLeft;
        public string Quality;
        public bool Night;
        public bool Preparing;
    }

    /// <summary>
    /// ShadowBench の時間の計測 (ab.ps1 の「走行」の区間) と同じ描画で、画質ごとに昼と夜の BveShadow の時間を測ります。
    /// ShadowBench と同じ人工の路線 (Scene)、同じ BVE の代わりの 1 フレーム (Driver.RenderFrame)、同じ設定の重ね方 (Quality、AutoCapture=false、Enabled=true) です。
    /// 設定は同梱の BveShadow.ini と同じ初期値です (ShadowSettings の初期値。試験 MissingIniEqualsDefaults で同じだと確かめています)。
    /// 夜は ab.ps1 の夜の測り方 (--light 0.1,0.1) と同じく、光源 0 を暗くします。
    /// 1 フレームごとに Application.DoEvents で画面を動かします (ShadowBench と同じです)。描画はすべて UI のスレッドでします。
    /// </summary>
    internal sealed class Measurement : IDisposable
    {
        // ShadowBench の既定 (Options) と同じ数です。時間で切るのは、遅い PC でも 1 分ほどで終えるためです。
        private const int PrewarmFrames = 300;
        private const double PrewarmSeconds = 3;
        private const int WarmupFrames = 120;
        private const double WarmupSeconds = 2;
        private const int RunFrames = 1800;
        private const double RunSeconds = 5;
        private const int MinimumRunFrames = 120;
        private const double DayDiffuse = 0.6, DayAmbient = 0.45, NightLight = 0.1;
        private const int MaxDeviceLost = 5;

        private readonly Form Host;
        private readonly Control Target;
        private readonly Options Options;
        private Direct3D D3D;
        private Device Device;
        private PresentParameters Parameters;
        private Scene Scene;
        private Driver Driver;
        private readonly double[] Gpu = new double[RunFrames];
        private readonly double[] Cpu = new double[RunFrames];
        private readonly string CaptureDirectory;

        // 残り時間の見込みです。
        private double FrameSeconds = 0.006;
        private double CreateSeconds = 0.5;
        private int StepsDone;
        private double StepElapsed;
        private readonly int StepCount;

        public int Width => Options.Width;
        public int Height => Options.Height;

        /// <summary>true にすると、次のフレームで止めます。</summary>
        public bool CancelRequested;

        /// <summary>装置を失って (画面のロックなど) 測り直した回数です。</summary>
        public int DeviceLostCount { get; private set; }

        /// <summary>窓を最小化したので測り直した回数です。</summary>
        public int PausedCount { get; private set; }

        public event Action<MeasureProgress> Progress;

        public Measurement(Form host, Control target, int width, int height)
        {
            Host = host;
            Target = target;
            Options = new Options { Width = width, Height = height };
            StepCount = BenchmarkReport.Qualities.Length * 2;
            // 診断の保存は使いません (AutoCapture=false)。capture.request を探す場所は、作らない一時フォルダーの名前にしておきます。
            CaptureDirectory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BveShadowBenchmark-" + Guid.NewGuid().ToString("N"));
        }

        /// <summary>装置と路線を作ります。作れなければ例外です。</summary>
        public void Open()
        {
            D3D = new Direct3D();
            Parameters = new PresentParameters
            {
                BackBufferWidth = Options.Width, BackBufferHeight = Options.Height, BackBufferFormat = Format.X8R8G8B8, BackBufferCount = 1,
                Windowed = true, SwapEffect = SwapEffect.Discard, DeviceWindowHandle = Target.Handle,
                EnableAutoDepthStencil = true, AutoDepthStencilFormat = Format.D24S8,
                PresentationInterval = PresentInterval.Immediate, Multisample = MultisampleType.None,
            };
            Device = new Device(D3D, 0, DeviceType.Hardware, Host.Handle, CreateFlags.HardwareVertexProcessing | CreateFlags.FpuPreserve, Parameters.Clone());
            Scene = new Scene(Device, Options.Seed, Options.Density, Options.TunnelStart, Options.TunnelEnd);
            Driver = new Driver(Device, Scene, Options);
        }

        /// <summary>
        /// 画質ごとに、昼 (low → ultra)、夜 (low → ultra) の順に測ります。途中でやめたときは、測り終えた画質だけを返します。
        /// </summary>
        public List<LevelResult> Run()
        {
            var day = new Dictionary<string, LightRun>();
            var night = new Dictionary<string, LightRun>();
            Report(null, false, 0, true);
            Prewarm();
            foreach (bool isNight in new[] { false, true })
            {
                foreach (string quality in BenchmarkReport.Qualities)
                {
                    if (CancelRequested) break;
                    LightRun run = MeasureOne(quality, isNight);
                    if (run is null) break;
                    (isNight ? night : day)[quality] = run;
                    StepsDone++;
                    StepElapsed = 0;
                }
            }
            var results = new List<LevelResult>();
            foreach (string quality in BenchmarkReport.Qualities)
            {
                day.TryGetValue(quality, out LightRun d);
                night.TryGetValue(quality, out LightRun n);
                if (d != null || n != null) results.Add(new LevelResult(quality, d, n));
            }
            return results;
        }

        /// <summary>測る前に少し描いて捨てます。止まっていた GPU のクロックを上げるためです (ShadowBench の --prewarm と同じです)。</summary>
        private void Prewarm()
        {
            ShadowRenderer renderer = null;
            try
            {
                long created = Stopwatch.GetTimestamp();
                renderer = CreateRenderer(SystemRequirements.LowQuality);
                SetLight(false);
                Driver.ResetAnchor();
                double step = Options.Speed * Options.FrameSeconds;
                long start = Stopwatch.GetTimestamp();
                for (int f = 0; f < PrewarmFrames && !CancelRequested; f++)
                {
                    WaitWhileMinimized();
                    if (!TryFrame(renderer, 900 + f * step, f == 0, out FrameRow _))
                    {
                        // 装置を失ったときは、描画の部品を作り直して続けます (ここでは測らないので、初めからにはしません)。
                        renderer.Dispose();
                        renderer = null;
                        renderer = CreateRenderer(SystemRequirements.LowQuality);
                        Driver.ResetAnchor();
                        continue;
                    }
                    if (f == 0) CreateSeconds = Seconds(created);
                    if (Seconds(start) > PrewarmSeconds) break;
                    if ((f & 15) == 0) Report(SystemRequirements.LowQuality, false, 0, true);
                }
            }
            finally
            {
                renderer?.Dispose();
            }
        }

        /// <summary>1 つの画質を、昼か夜で測ります。最小化や装置を失ったときは、その画質を初めから測り直します。</summary>
        private LightRun MeasureOne(string quality, bool isNight)
        {
            for (int attempt = 0; ; attempt++)
            {
                if (CancelRequested) return null;
                ShadowRenderer renderer = null;
                bool restart = false;
                try
                {
                    long created = Stopwatch.GetTimestamp();
                    renderer = CreateRenderer(quality);
                    SetLight(isNight);
                    Driver.ResetAnchor();
                    double runStart = 900, step = Options.Speed * Options.FrameSeconds;
                    double meetTime = 10, meetS = runStart + Options.Speed * meetTime;
                    int count = 0, gpuCount = 0;
                    long warmStart = 0, runStartTicks = 0;
                    bool warm = true;
                    int f = -WarmupFrames;
                    while (true)
                    {
                        if (CancelRequested) return null;
                        if (!WaitWhileMinimized()) { restart = true; break; }
                        double time = f * Options.FrameSeconds;
                        Driver.OtherTrainHead = meetS + 20 * (meetTime - time);
                        Driver.FinishGpu = warm;
                        Driver.WaitForProbe = true;
                        FrameRow row;
                        if (!TryFrame(renderer, runStart + f * step, false, out row)) { restart = true; break; }
                        if (warmStart == 0)
                        {
                            CreateSeconds = Seconds(created);
                            warmStart = Stopwatch.GetTimestamp();
                        }
                        if (warm)
                        {
                            // ならしは WarmupFrames フレーム (遅い PC では WarmupSeconds 秒) です。そのあと走行のフレーム 0 から測ります。
                            f++;
                            if (f >= 0 || Seconds(warmStart) > WarmupSeconds)
                            {
                                warm = false;
                                f = 0;
                                runStartTicks = Stopwatch.GetTimestamp();
                            }
                        }
                        else
                        {
                            Cpu[count] = row.ShadowCpu;
                            if (row.GpuFresh) Gpu[gpuCount++] = row.ShadowGpu;
                            count++;
                            f++;
                            double elapsed = Seconds(runStartTicks);
                            if (count >= RunFrames || (elapsed > RunSeconds && count >= MinimumRunFrames)) break;
                            if (count >= 30) FrameSeconds = elapsed / count;
                        }
                        StepElapsed = Seconds(created);
                        if ((count & 7) == 0) Report(quality, isNight, warm ? 0 : count, false);
                    }
                    Driver.OtherTrainHead = double.NaN;
                    if (restart) continue;
                    return new LightRun
                    {
                        Frames = count,
                        GpuFrames = gpuCount,
                        CpuMeanMs = BenchmarkReport.Mean(Cpu, count),
                        CpuP95Ms = BenchmarkReport.Percentile(Cpu, count, 0.95),
                        GpuMeanMs = BenchmarkReport.Mean(Gpu, gpuCount),
                        GpuP95Ms = BenchmarkReport.Percentile(Gpu, gpuCount, 0.95),
                    };
                }
                finally
                {
                    Driver.FinishGpu = false;
                    Driver.WaitForProbe = false;
                    Driver.OtherTrainHead = double.NaN;
                    renderer?.Dispose();
                }
            }
        }

        private ShadowRenderer CreateRenderer(string quality)
        {
            var pairs = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Quality", quality),
                new KeyValuePair<string, string>("AutoCapture", "false"),
                new KeyValuePair<string, string>("Enabled", "true"),
            };
            ShadowSettings settings = ShadowSettings.Parse(ShadowSettings.Overlay(new string[0], pairs), new List<string>());
            var renderer = new ShadowRenderer(settings, new DiagnosticsCapture(CaptureDirectory, false)) { CanSeparateDynamic = true };
            BenchAccess.SetBlockingProbeRead(renderer, false);
            return renderer;
        }

        private void SetLight(bool isNight)
        {
            Options.LightDiffuse = isNight ? NightLight : DayDiffuse;
            Options.LightAmbient = isNight ? NightLight : DayAmbient;
        }

        /// <summary>1 フレームを描きます。装置を失ったときは作り直して false を返します (呼んだ側がその画質を測り直します)。</summary>
        private bool TryFrame(ShadowRenderer renderer, double s, bool jumped, out FrameRow row)
        {
            try
            {
                row = Driver.RenderFrame(renderer, s, jumped, null);
                Application.DoEvents();
                return true;
            }
            catch (Direct3D9Exception ex) when (ex.ResultCode == ResultCode.DeviceLost || ex.ResultCode == ResultCode.DeviceNotReset)
            {
                row = default(FrameRow);
                Driver.AbortFrame();
                RecoverDevice(renderer);
                return false;
            }
        }

        /// <summary>
        /// 装置を失ったとき (画面のロック、ほかの全画面のアプリなど) に、BveShadow の資源と画面の面を手放し、装置を作り直せるまで待って作り直します。
        /// </summary>
        private void RecoverDevice(ShadowRenderer renderer)
        {
            DeviceLostCount++;
            if (DeviceLostCount > MaxDeviceLost) throw new InvalidOperationException("Direct3D の装置を何度も失いました (画面のロックや GPU の切り替えなど)。");
            renderer?.ReleaseDeviceResources();
            Driver.ReleaseSurfaces();
            Stopwatch wait = Stopwatch.StartNew();
            while (!CancelRequested)
            {
                Result state = Device.TestCooperativeLevel();
                if (state == ResultCode.DeviceNotReset || state.IsSuccess)
                {
                    try
                    {
                        Device.Reset(Parameters.Clone());
                        break;
                    }
                    catch (Direct3D9Exception)
                    {
                    }
                }
                if (wait.Elapsed.TotalMinutes > 10) throw new InvalidOperationException("Direct3D の装置を作り直せませんでした。");
                Application.DoEvents();
                System.Threading.Thread.Sleep(100);
            }
            Driver.AcquireSurfaces();
        }

        /// <summary>窓が最小化されているあいだ待ちます。待ったときは false を返します (呼んだ側がその画質を測り直します)。</summary>
        private bool WaitWhileMinimized()
        {
            if (Host.WindowState != FormWindowState.Minimized) return true;
            PausedCount++;
            while (Host.WindowState == FormWindowState.Minimized && !CancelRequested && !Host.IsDisposed)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(50);
            }
            return false;
        }

        private void Report(string quality, bool night, int frames, bool preparing)
        {
            if (Progress is null) return;
            // 1 段の見込み: 作る時間 + ならし + 測る時間 (どちらも上限の時間で切ります)。
            double warm = Math.Min(WarmupFrames * FrameSeconds, WarmupSeconds);
            double run = Math.Min(RunFrames * FrameSeconds, Math.Max(RunSeconds, MinimumRunFrames * FrameSeconds));
            double perStep = CreateSeconds + warm + run;
            double left = Math.Max(0, (StepCount - StepsDone) * perStep - (preparing ? 0 : StepElapsed));
            double done = StepsDone * perStep + (preparing ? 0 : Math.Min(StepElapsed, perStep));
            Progress(new MeasureProgress
            {
                Fraction = Math.Min(1, done / Math.Max(1e-6, StepCount * perStep)),
                SecondsLeft = left,
                Quality = quality,
                Night = night,
                Preparing = preparing,
            });
        }

        private static double Seconds(long since) => (Stopwatch.GetTimestamp() - since) / (double)Stopwatch.Frequency;

        public void Dispose()
        {
            Driver?.Dispose();
            Scene?.Dispose();
            Device?.Dispose();
            D3D?.Dispose();
            Driver = null;
            Scene = null;
            Device = null;
            D3D = null;
        }
    }
}
