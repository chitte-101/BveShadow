using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

using SlimDX.Direct3D9;

using BveShadow.Core;
using BveShadow.Rendering;

namespace ShadowBench
{
    internal sealed class Options
    {
        public string Output;
        public string Ini;
        public string Label = "";
        public string[] Qualities = { "low", "medium", "high", "ultra" };
        public HashSet<string> Modes = new HashSet<string> { "timing", "look", "motion" };
        public int Width = 1059, Height = 781;
        public double DrawDistance = 1000, BackDistance = 150;
        public int WarmupFrames = 120, RunFrames = 1800, StopFrames = 300, JumpFrames = 300;

        /// <summary>ジャンプのあと、装置を作り直して (Reset) から描くフレーム数です。0 なら作り直しを試しません。</summary>
        public int ResetFrames = 120;

        /// <summary>時間を測る前に、最初の段階で描いて捨てるフレーム数です (GPU のクロックを上げておくため)。</summary>
        public int PrewarmFrames = 300;
        public int SettleFrames = 60, MotionFrames = 1200;
        public double MotionStart = 600;
        public double Speed = 25;
        public double[] Stops = { 700, 960, 1400 };
        public double SunPitch = 35, SunYaw = 215;
        public double LightDiffuse = 0.6, LightAmbient = 0.45;
        public double XScale = 2, ShiftX = 0.139, ShiftY = 0.4545;
        public int Seed = 1;
        public double Density = 1;

        /// <summary>トンネルを置く範囲 [m] です (--tunnel 始まり,終わり)。NaN なら置きません。</summary>
        public double TunnelStart = double.NaN, TunnelEnd = double.NaN;
        public int ReferenceResolution = 4096;
        public int DumpFrom = int.MaxValue, DumpTo = int.MinValue;
        public bool Hidden;
        public bool NormalPriority;

        /// <summary>
        /// 0 より大きければ、時間を測るフレームで、BveShadow の描画の直前にこの回数だけ大きな面の写し (32 MB) を GPU に積みます。
        /// ふだんの測り方では CPU のほうが遅く、GPU は CPU が描画を積むのを待ちながら進むので、BveShadow の CPU が速くなると、
        /// GPU の工程の時間 (印と印の間) に待ちが入り、仕事が減っていても長く出ることがあります。先に GPU の仕事を積んでおくと、
        /// BveShadow の描画が積み終わってから GPU がそこへ進むので、工程の時間が GPU の仕事の量そのものになります。
        /// GPU を休ませないので、クロックも上がったままです。CPU の時間は、4a8441b の読み戻しの待ちが写しの分だけ伸びるので比べません。
        /// </summary>
        public int GpuLoad;

        /// <summary>
        /// 0 より大きければ、地面に固定した座標系の原点を、この距離 [m] 離れるごとに今のブロックの基準へ移します (本体は 4000 m ごと)。
        /// 原点を移したときに影が跳ばないか、そのフレームが重くならないかを確かめるためです。
        /// </summary>
        public double Reorigin;
        public List<KeyValuePair<string, string>> Overrides = new List<KeyValuePair<string, string>>();

        /// <summary>--time: 場面の時刻 [時] です (ShadowRenderer.SceneTimeHours)。NaN なら書きません (本体の BVE の時刻が無いときと同じです)。</summary>
        public double TimeHours = double.NaN;

        /// <summary>--time-rate: 速さの走行のあいだ、場面の時刻を 1 秒 (60 フレーム) あたりこの時間 [時] ずつ進めます (日の出や日の入りを走行の中で通すため)。0 なら進めません。</summary>
        public double TimeRate;

        /// <summary>
        /// --follow-sun: 時刻による変化 (DayCycle) で地上にいるとき、本体 (ShadowExtension の UseSunDirection) と同じく、光源 0 の向きを、
        /// 前のフレームで描画側が季節と時刻から求めた太陽 (ShadowRenderer.SunTowardCamera。日没後は地平線の 1.5 度上) にします。
        /// 無ければ、光源 0 は --sun の向きのままです (夜の受け手の省略が効きません)。
        /// </summary>
        public bool FollowSun;

        /// <summary>
        /// --camera-pitch: カメラを見上げる向きにこの角度 [度] だけ傾けます (負で見下ろします)。勾配や、傾けた運転台の視点の代わりです。
        /// 光源 0 はカメラの座標で渡すので、傾けると、装置の光の高さが地面から見た高さとずれます (夜の受け手の省略がそれでも効くかを見るためです)。
        /// </summary>
        public double CameraPitch;

        /// <summary>
        /// --north-drift: 真北の向きが、距離程 10 km あたりこの角度 [度] ずつ変わる路線をまねます (路線の指定の Sun{} で Fit = Local のときの、
        /// 距離程に沿った北の向きの変化です)。季節の太陽 (--set SunSeason=… と --time) と合わせて使います。0 なら使いません。
        /// 地面に固定した座標系の向きは 0 度 (路線の初めの直線) とし、始まりの北は BveShadow.ini の SunNorth です。
        /// </summary>
        public double NorthDrift;

        /// <summary>--switch: 走行のフレームを決めて、運転中の切り替えと同じように設定を変えます (速さの走行と、走行中の変化)。</summary>
        public List<RuntimeSwitch> Switches = new List<RuntimeSwitch>();

        public const double FrameSeconds = 1.0 / 60;

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next() => args[++i];
                switch (a)
                {
                    case "--output": o.Output = Path.GetFullPath(Next()); break;
                    case "--ini": o.Ini = Path.GetFullPath(Next()); break;
                    case "--label": o.Label = Next(); break;
                    case "--qualities": o.Qualities = Next().Split(','); break;
                    case "--modes": o.Modes = new HashSet<string>(Next().Split(',')); break;
                    case "--size":
                        string[] size = Next().Split('x');
                        o.Width = int.Parse(size[0], CultureInfo.InvariantCulture);
                        o.Height = int.Parse(size[1], CultureInfo.InvariantCulture);
                        break;
                    case "--draw": o.DrawDistance = D(Next()); break;
                    case "--back": o.BackDistance = D(Next()); break;
                    case "--warmup": o.WarmupFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--frames": o.RunFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--stop-frames": o.StopFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--jump-frames": o.JumpFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--reset-frames": o.ResetFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--prewarm": o.PrewarmFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--settle": o.SettleFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--motion-frames": o.MotionFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--motion-start": o.MotionStart = D(Next()); break;
                    case "--speed": o.Speed = D(Next()); break;
                    case "--stops": o.Stops = Next().Split(',').Select(D).ToArray(); break;
                    case "--sun":
                        string[] sun = Next().Split(',');
                        o.SunPitch = D(sun[0]); o.SunYaw = D(sun[1]);
                        break;
                    case "--light":
                        string[] light = Next().Split(',');
                        o.LightDiffuse = D(light[0]); o.LightAmbient = D(light[1]);
                        break;
                    case "--xscale": o.XScale = D(Next()); break;
                    case "--shift":
                        string[] shift = Next().Split(',');
                        o.ShiftX = D(shift[0]); o.ShiftY = D(shift[1]);
                        break;
                    case "--seed": o.Seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--density": o.Density = D(Next()); break;
                    case "--tunnel":
                        string[] tunnel = Next().Split(',');
                        o.TunnelStart = D(tunnel[0]); o.TunnelEnd = D(tunnel[1]);
                        break;
                    case "--ref-resolution": o.ReferenceResolution = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--hidden": o.Hidden = true; break;
                    case "--normal-priority": o.NormalPriority = true; break;
                    case "--gpu-load": o.GpuLoad = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--reorigin": o.Reorigin = D(Next()); break;
                    case "--dump-frames":
                        string[] range = Next().Split('-');
                        o.DumpFrom = int.Parse(range[0], CultureInfo.InvariantCulture);
                        o.DumpTo = int.Parse(range[1], CultureInfo.InvariantCulture);
                        break;
                    case "--set":
                        string pair = Next();
                        int eq = pair.IndexOf('=');
                        o.Overrides.Add(new KeyValuePair<string, string>(pair.Substring(0, eq).Trim(), pair.Substring(eq + 1).Trim()));
                        break;
                    case "--time": o.TimeHours = D(Next()); break;
                    case "--time-rate": o.TimeRate = D(Next()); break;
                    case "--follow-sun": o.FollowSun = true; break;
                    case "--camera-pitch": o.CameraPitch = D(Next()); break;
                    case "--north-drift": o.NorthDrift = D(Next()); break;
                    case "--switch": o.Switches.Add(RuntimeSwitch.Parse(Next())); break;
                    default: throw new ArgumentException("分からない引数です: " + a);
                }
            }
            // 既定の置き場所はリポジトリの外 (%TEMP%\BveShadow-bench) です。作業ツリーに結果を残さないためです。
            if (o.Output is null) o.Output = Path.Combine(Path.GetTempPath(), "BveShadow-bench", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            if (o.Ini is null)
            {
                string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bench.ini");
                if (File.Exists(local)) o.Ini = local;
            }
            return o;
        }

        private static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    }

    /// <summary>--switch &lt;フレーム&gt;:&lt;キー&gt;=&lt;値&gt;[;&lt;キー&gt;=&lt;値&gt;…] の 1 つです。</summary>
    internal sealed class RuntimeSwitch
    {
        public int Frame;
        public List<KeyValuePair<string, string>> Changes = new List<KeyValuePair<string, string>>();

        public static RuntimeSwitch Parse(string text)
        {
            int colon = text.IndexOf(':');
            if (colon <= 0) throw new ArgumentException("--switch は「フレーム:キー=値」と書きます: " + text);
            var result = new RuntimeSwitch { Frame = int.Parse(text.Substring(0, colon).Trim(), CultureInfo.InvariantCulture) };
            foreach (string part in text.Substring(colon + 1).Split(';'))
            {
                if (part.Trim().Length == 0) continue;
                int eq = part.IndexOf('=');
                if (eq <= 0) throw new ArgumentException("--switch の「キー=値」を読めません: " + part);
                result.Changes.Add(new KeyValuePair<string, string>(part.Substring(0, eq).Trim(), part.Substring(eq + 1).Trim()));
            }
            if (result.Changes.Count == 0) throw new ArgumentException("--switch に変える値がありません: " + text);
            return result;
        }

        public override string ToString()
            => Frame.ToString(CultureInfo.InvariantCulture) + ":" + string.Join(";", Changes.Select(c => c.Key + "=" + c.Value));
    }

    internal static class Program
    {
        private static Options O;
        private static string[] IniLines = new string[0];
        private static readonly Dictionary<string, object> Report = new Dictionary<string, object>();

        /// <summary>装置を作ったときの設定です。作り直し (Reset) にも同じ値を使います。</summary>
        private static PresentParameters Parameters;

        /// <summary>毎フレーム読む ShadowRenderer の数 (描画の回数など) です。版に無い数は NaN になります。</summary>
        private static Counter[] Counters;

        /// <summary>設定を読んだときの注意です (4a8441b では、あとの版のキー FarShadow などは「不明なキー」になります)。測定は止めません。</summary>
        private static readonly SortedSet<string> SettingsWarnings = new SortedSet<string>(StringComparer.Ordinal);

        /// <summary>測定を続けられたが、結果を当てにできない失敗 (作り直しの例外など) の数です。0 でなければ終了コードを 1 にします。</summary>
        private static int Failures;

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "compare") return ReportCompare.Run(args);
            if (args.Length > 0 && args[0] == "pairs") return ReportCompare.RunPairs(args);
            O = Options.Parse(args);
            // renderer.Render と PollProbe の中で割り当てたメモリを数えるためです (AppDomain.MonitoringTotalAllocatedMemorySize)。
            AppDomain.MonitoringIsEnabled = true;
            Directory.CreateDirectory(O.Output);
            BveShadow.Log.Initialize(O.Output);
            // ほかの処理 (並行して動くビルドなど) に CPU を取られて時間が揺れるのを減らします。
            if (!O.NormalPriority)
            {
                try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High; }
                catch (Exception) { }
            }
            if (O.Ini != null) IniLines = File.ReadAllLines(O.Ini);
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;

            Report["tool"] = "BveShadow.Bench";
            Report["label"] = O.Label;
            Report["utc"] = DateTime.UtcNow.ToString("o");
            Report["exe"] = typeof(Program).Assembly.Location;
            Report["exeSha256"] = Sha256(typeof(Program).Assembly.Location);
            Report["ini"] = O.Ini ?? "(既定値)";
            Report["options"] = new
            {
                O.Width, O.Height, O.DrawDistance, O.BackDistance, O.WarmupFrames, O.RunFrames, O.StopFrames, O.JumpFrames,
                O.ResetFrames, O.PrewarmFrames, O.SettleFrames, O.MotionFrames, O.MotionStart, O.Speed, O.Stops, O.SunPitch, O.SunYaw, O.LightDiffuse, O.LightAmbient,
                O.XScale, O.ShiftX, O.ShiftY, O.Seed, O.Density, O.ReferenceResolution, O.GpuLoad, qualities = O.Qualities, modes = O.Modes.ToArray(),
                overrides = O.Overrides.Select(p => p.Key + "=" + p.Value).ToArray(),
                // JSON に NaN は書けないので、--time が無いときは null にします。
                timeHours = double.IsNaN(O.TimeHours) ? (object)null : O.TimeHours,
                O.TimeRate,
                O.FollowSun,
                O.CameraPitch,
                O.NorthDrift,
                tunnel = double.IsNaN(O.TunnelStart) ? null : new[] { O.TunnelStart, O.TunnelEnd },
                switches = O.Switches.Select(s => s.ToString()).ToArray(),
            };
            try
            {
                using (var form = new Form { ClientSize = new Size(O.Width, O.Height), Text = "BveShadow.Bench", ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.FixedSingle })
                using (var d3d = new Direct3D())
                {
                    if (!O.Hidden) { form.Show(); Application.DoEvents(); }
                    Report["adapter"] = d3d.Adapters[0].Details.Description;
                    Report["driver"] = d3d.Adapters[0].Details.DriverVersion.ToString();
                    Parameters = new PresentParameters
                    {
                        BackBufferWidth = O.Width, BackBufferHeight = O.Height, BackBufferFormat = Format.X8R8G8B8, BackBufferCount = 1,
                        Windowed = true, SwapEffect = SwapEffect.Discard, DeviceWindowHandle = form.Handle,
                        EnableAutoDepthStencil = true, AutoDepthStencilFormat = Format.D24S8,
                        PresentationInterval = PresentInterval.Immediate, Multisample = MultisampleType.None,
                    };
                    using (var device = new Device(d3d, 0, DeviceType.Hardware, form.Handle, CreateFlags.HardwareVertexProcessing | CreateFlags.FpuPreserve, Parameters.Clone()))
                    using (var scene = new Scene(device, O.Seed, O.Density, O.TunnelStart, O.TunnelEnd))
                    using (var driver = new Driver(device, scene, O))
                    {
                        Report["scene"] = new { models = scene.Models.Count, staticInstances = scene.StaticInstances, blocks = scene.Blocks.Length };
                        Counters = BenchAccess.RendererCounters();
                        Report["counters"] = Counters.Select(c => c.Name + (c.Exists ? "" : " (この版に無い)")).ToArray();
                        if (O.Modes.Contains("timing")) RunTiming(driver, form);
                        BlockingProbe = true;
                        if (O.Modes.Contains("look")) RunLook(driver, form);
                        if (O.Modes.Contains("motion")) RunMotion(driver, form);
                        BlockingProbe = false;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Report["fatal"] = ex.ToString();
                Failures++;
            }
            if (O.Switches.Count > 0) Report["switches"] = SwitchLog;
            Report["settingsWarnings"] = SettingsWarnings.ToArray();
            Report["accessNotes"] = BenchAccess.Notes.ToArray();
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            File.WriteAllText(Path.Combine(O.Output, "report.json"), serializer.Serialize(Report), Encoding.UTF8);
            Console.WriteLine("結果: " + O.Output);
            return Failures == 0 ? 0 : 1;
        }

        private static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>ini の行に、段階と測定用の上書きを重ねて設定を作ります (運転中に GUI で変えたときと同じ重ね方です)。</summary>
        private static ShadowSettings MakeSettings(string quality, params string[] extra)
            => ParseSettings(ShadowSettings.Overlay(IniLines, BasePairs(quality, extra)), "設定: ");

        /// <summary>ini の行に重ねる、段階と測定用の上書きです (MakeSettings と --switch の元の行で同じものを使います)。</summary>
        private static List<KeyValuePair<string, string>> BasePairs(string quality, string[] extra)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            if (quality != null) pairs.Add(new KeyValuePair<string, string>("Quality", quality));
            pairs.Add(new KeyValuePair<string, string>("AutoCapture", "false"));
            pairs.Add(new KeyValuePair<string, string>("Enabled", "true"));
            pairs.AddRange(O.Overrides);
            foreach (string e in extra)
            {
                int eq = e.IndexOf('=');
                pairs.Add(new KeyValuePair<string, string>(e.Substring(0, eq), e.Substring(eq + 1)));
            }
            return pairs;
        }

        private static ShadowSettings ParseSettings(List<string> lines, string logPrefix)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(lines, warnings);
            foreach (string w in warnings)
            {
                BveShadow.Log.Write(logPrefix + w);
                SettingsWarnings.Add(w);
            }
            return settings;
        }

        /// <summary>
        /// 真の間に作る描画の部品は、日の差さない場所の判定の読み戻しを待って読みます (見た目と走行中の変化。画像を測るたびに同じにするため)。
        /// 時間の計測では偽です (BVE と同じく待たずに読みます)。
        /// </summary>
        private static bool BlockingProbe;

        private static ShadowRenderer CreateRenderer(ShadowSettings settings)
        {
            var renderer = new ShadowRenderer(settings, new DiagnosticsCapture(O.Output, false)) { CanSeparateDynamic = true };
            if (!double.IsNaN(O.TimeHours)) BenchAccess.SetSceneTime(renderer, O.TimeHours);
            BenchAccess.SetBlockingProbeRead(renderer, BlockingProbe);
            return renderer;
        }

        // ---- 運転中の切り替え (--switch) ----

        /// <summary>--switch で当てた切り替えの記録です (report.json の switches)。</summary>
        private static readonly List<object> SwitchLog = new List<object>();

        /// <summary>--switch があれば、描画の部品が持つ設定 target へ切り替えを当てる物を作ります。無ければ null です。</summary>
        private static Switcher MakeSwitcher(string mode, string quality, ShadowSettings target, params string[] extra)
            => O.Switches.Count == 0 ? null : new Switcher(mode, quality, ShadowSettings.Overlay(IniLines, BasePairs(quality, extra)), target);

        /// <summary>
        /// RuntimeControls.ApplyRuntimeChanges と同じ手順で、運転中の切り替えを当てます。
        /// 変えたキーを運転中の上書きの表へ入れ (同じキーは置き換え)、設定ファイルの行 (ここでは ini と測定用の上書き) に Overlay で重ねて Parse し、
        /// 描画の部品が持つ設定へ CopyFrom で写し、影マップに関わるキーのときだけ描き直させます (BenchAccess.ApplyRuntimeChange)。
        /// </summary>
        private sealed class Switcher
        {
            private readonly string Mode, Quality;
            private readonly List<string> FileLines;
            private readonly ShadowSettings Target;
            private readonly List<KeyValuePair<string, string>> Runtime = new List<KeyValuePair<string, string>>();

            public Switcher(string mode, string quality, List<string> fileLines, ShadowSettings target)
            {
                Mode = mode;
                Quality = quality;
                FileLines = fileLines;
                Target = target;
            }

            /// <summary>フレーム frame に当てる切り替えがあれば当てます。無いフレームでは割り当てをしません。</summary>
            public void Apply(int frame, ShadowRenderer renderer)
            {
                for (int i = 0; i < O.Switches.Count; i++)
                {
                    RuntimeSwitch s = O.Switches[i];
                    if (s.Frame != frame) continue;
                    var keys = new List<string>();
                    foreach (KeyValuePair<string, string> pair in s.Changes)
                    {
                        Runtime.RemoveAll(e => e.Key.Equals(pair.Key, StringComparison.OrdinalIgnoreCase));
                        Runtime.Add(pair);
                        keys.Add(pair.Key);
                    }
                    string action;
                    string error = null;
                    try
                    {
                        ShadowSettings changed = ParseSettings(ShadowSettings.Overlay(FileLines, Runtime), "運転中の切り替え: ");
                        action = BenchAccess.ApplyRuntimeChange(renderer, Target, changed, keys);
                    }
                    catch (Exception ex)
                    {
                        Exception inner = ex is System.Reflection.TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                        action = "error";
                        error = inner.GetType().Name + ": " + inner.Message;
                        Failures++;
                    }
                    SwitchLog.Add(new { mode = Mode, quality = Quality, frame, change = s.ToString(), action, error, cascades = Describe(Target) });
                    Console.WriteLine($"{Quality,-7} 切り替え ({Mode}) フレーム {frame}: {s} → {action}{(error is null ? "" : " " + error)}");
                }
            }
        }

        private static string Describe(ShadowSettings s)
            => string.Join("/", s.CascadeDistances.Select(c => c.ToString("0", CultureInfo.InvariantCulture))) + " m, " + s.Resolution + " px";

        // ---- 速さ ----

        /// <summary>
        /// 段階ごとに、走行 (他の列車とすれ違う、駅とカーブを通る)・停車・ジャンプのあとの走行・装置の作り直し (Reset) のあとの走行を描き、
        /// 工程ごとの CPU と GPU の時間を集めます。走行と、停車からあとは、それぞれ新しい ShadowRenderer でならし (warmup) てから測ります。
        /// 時間の進みはフレーム数で決める (1/60 秒) ので、同じ引数なら毎回同じ場面・同じ描き直しの順になります。
        /// </summary>
        private static void RunTiming(Driver driver, Form form)
        {
            var results = new List<object>();
            // 測る前に、最初の段階で少し走らせて捨てます。止まっていた GPU のクロックが上がりきる前の時間で、
            // 最初の段階だけが遅く出るのを防ぐためです (同じ版を比べた組で、最初の low の GPU の目安が 2 倍に出たことがあります)。
            if (O.PrewarmFrames > 0 && O.Qualities.Length > 0)
            {
                using (ShadowRenderer renderer = CreateRenderer(MakeSettings(O.Qualities[0])))
                {
                    driver.ResetAnchor();
                    double step = O.Speed * Options.FrameSeconds;
                    for (int f = 0; f < O.PrewarmFrames; f++)
                    {
                        driver.RenderFrame(renderer, 900 + f * step, f == 0, null);
                        Pump(form);
                    }
                }
            }
            foreach (string quality in O.Qualities)
            {
                ShadowSettings settings = MakeSettings(quality);
                int capacity = 2 * O.WarmupFrames + O.RunFrames + O.StopFrames + O.JumpFrames + O.ResetFrames;
                var rows = new List<FrameRow>(capacity);
                var log = new CounterLog(Counters, capacity);
                object reset = null;
                double calibrationBefore = CalibrateCpu();
                ShadowRenderer renderer = null;
                void Frame(double at, bool jumped, string segment, int f)
                {
                    // ならしの間だけ、フレームごとに GPU を待ちます (Driver.FinishGpu)。測る区間では、SunProbe の読み戻しの印だけを待ちます
                    // (Driver.WaitForProbe)。どちらも、読み戻しのフレームを毎回同じにするためです。
                    driver.FinishGpu = segment == "warmup";
                    driver.WaitForProbe = true;
                    FrameRow row = driver.RenderFrame(renderer, at, jumped, null);
                    row.Segment = segment;
                    row.Frame = f;
                    rows.Add(row);
                    log.Add(renderer);
                    Pump(form);
                }

                void Finish()
                {
                    driver.FinishGpu = false;
                    driver.WaitForProbe = false;
                    if (renderer.Perf.GpuError != null) BveShadow.Log.Write("GPU の時間を測れません: " + renderer.Perf.GpuError);
                    if (renderer.Perf.GpuNote != null) BveShadow.Log.Write("GPU の時間: " + renderer.Perf.GpuNote);
                    renderer.Dispose();
                    renderer = null;
                }

                double runStart = 900, step = O.Speed * Options.FrameSeconds;
                double stopS = runStart + O.RunFrames * step;
                try
                {
                    // --switch は走行の間だけ当てます。設定を書き換えるので、停車からあとの ShadowRenderer とは別の設定を持たせます。
                    ShadowSettings runSettings = O.Switches.Count == 0 ? settings : MakeSettings(quality);
                    Switcher switcher = MakeSwitcher("timing", quality, runSettings);
                    renderer = CreateRenderer(runSettings);
                    driver.ResetAnchor();
                    double meetTime = 10, meetS = runStart + O.Speed * meetTime;
                    for (int f = -O.WarmupFrames; f < O.RunFrames; f++)
                    {
                        double time = f * Options.FrameSeconds;
                        driver.OtherTrainHead = meetS + 20 * (meetTime - time);
                        if (switcher != null && f >= 0) switcher.Apply(f, renderer);
                        // --time-rate: 走行のフレームごとに時刻を進めます (書くたびに少し割り当てます)。
                        if (O.TimeRate != 0 && !double.IsNaN(O.TimeHours) && f >= 0) BenchAccess.SetSceneTime(renderer, O.TimeHours + O.TimeRate * f * Options.FrameSeconds);
                        Frame(runStart + f * step, false, f < 0 ? "warmup" : "run", f);
                    }
                    driver.OtherTrainHead = double.NaN;
                    Finish();

                    // 停車は、走り終えた場所で新しい ShadowRenderer を作り、止まったままならしてから測ります。走行の間の状態
                    // (SunProbe の読み戻しや覆いの地図の周期のずれなど) を持ち越さず、停車の CPU の 95% 点を毎回同じ条件で測るためです。
                    renderer = CreateRenderer(settings);
                    driver.ResetAnchor();
                    for (int f = -O.WarmupFrames; f < O.StopFrames; f++) Frame(stopS, false, f < 0 ? "warmup" : "stop", f);
                    double jumpS = 2380;
                    for (int f = 0; f < O.JumpFrames; f++)
                    {
                        if (f == 0)
                        {
                            driver.ResetAnchor();
                            renderer.NotifyJump();
                        }
                        Frame(jumpS + f * step, f == 0, "jump", f);
                    }
                    if (O.ResetFrames > 0) reset = RunReset(driver, renderer, jumpS + O.JumpFrames * step, step, Frame);
                    Finish();
                }
                finally
                {
                    renderer?.Dispose();
                    driver.FinishGpu = false;
                    driver.WaitForProbe = false;
                }
                WriteCsv(Path.Combine(O.Output, "frames-" + quality + ".csv"), rows, log);
                var segments = new Dictionary<string, object>();
                foreach (string segment in new[] { "run", "stop", "jump", "reset" })
                {
                    if (segment == "reset" && O.ResetFrames <= 0) continue;
                    segments[segment] = Summarize(rows, log, segment);
                }
                double calibrationAfter = CalibrateCpu();
                results.Add(new { quality, cascades = Describe(settings), calibrationCpuMs = new[] { calibrationBefore, calibrationAfter }, segments, reset });
                var run = rows.Where(r => r.Segment == "run").ToList();
                Console.WriteLine($"{quality,-7} 走行: BveShadow CPU {Mean(run, r => r.ShadowCpu):0.00} ms (95% {Pct(run, r => r.ShadowCpu, 0.95):0.00}), GPU {Mean(run.Where(r => r.GpuFresh).ToList(), r => r.ShadowGpu):0.00} ms, 記録 {Mean(run, r => r.Records):0}, 影マップ {Mean(run, r => r.Casters):0}, 重ね描き {Mean(run, r => r.Receivers):0}, AO {Mean(run, r => r.Ao):0}, 割り当て {Mean(run, r => r.AllocRender + r.AllocPoll):0} byte/フレーム");
            }
            Report["timing"] = results;
        }

        /// <summary>
        /// BVE が装置を作り直すとき (画面の大きさを変えた、全画面を切り替えた) と同じく、renderer.ReleaseDeviceResources のあと
        /// 同じ設定で device.Reset をして、そのまま走り続けます。例外と、作り直したあとの 10 フレームの CPU の最大を記録します。
        /// </summary>
        private static object RunReset(Driver driver, ShadowRenderer renderer, double startS, double step, Action<double, bool, string, int> frame)
        {
            var exceptions = new List<string>();
            int exceptionCount = 0;
            bool resetOk = false;
            double resetMs = double.NaN;
            string[] liveObjects = new string[0];
            long t = Stopwatch.GetTimestamp();
            try
            {
                renderer.ReleaseDeviceResources();
                driver.ReleaseSurfaces();
                driver.Device.Reset(Parameters.Clone());
                driver.AcquireSurfaces();
                resetOk = true;
            }
            catch (Exception ex)
            {
                exceptionCount++;
                exceptions.Add("Reset: " + ex.GetType().Name + ": " + ex.Message);
                // Reset が失敗するのは、たいてい既定のプールの面が残っているときです。残っている SlimDX の物を種類ごとに数えます。
                liveObjects = SlimDX.ObjectTable.Objects.GroupBy(o => o.GetType().Name).Select(g => g.Key + " × " + g.Count()).OrderBy(x => x).ToArray();
                try { driver.AcquireSurfaces(); }
                catch (Exception) { }
            }
            resetMs = (Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency;
            if (resetOk)
            {
                for (int f = 0; f < O.ResetFrames; f++)
                {
                    try
                    {
                        frame(startS + f * step, false, "reset", f);
                    }
                    catch (Exception ex)
                    {
                        exceptionCount++;
                        if (exceptions.Count < 5) exceptions.Add("フレーム " + f + ": " + ex.GetType().Name + ": " + ex.Message);
                        driver.AbortFrame();
                    }
                }
            }
            if (exceptionCount > 0) Failures++;
            Console.WriteLine(resetOk && exceptionCount == 0
                ? $"        装置の作り直し: 成功 ({resetMs:0.0} ms)、そのあと {O.ResetFrames} フレームを例外なく描きました。"
                : $"        装置の作り直し: 例外 {exceptionCount} 件 ({string.Join(" / ", exceptions)})");
            return new { ok = resetOk && exceptionCount == 0, resetDone = resetOk, resetMs, exceptionCount, exceptions = exceptions.ToArray(), liveObjects };
        }

        /// <summary>
        /// 決まった量の計算にかかる時間 [ms] です。CPU の速さ (省電力や、並行して動くほかの処理) が測定の間に変わっていないかを見るための目安です。
        /// 変更の前後で 10% 以上違うときは、時間の比較を当てにしないでください。
        /// </summary>
        private static double CalibrateCpu()
        {
            var best = double.MaxValue;
            for (int round = 0; round < 5; round++)
            {
                long start = Stopwatch.GetTimestamp();
                double x = 1;
                for (int i = 0; i < 2000000; i++) x = x * 1.0000001 + Math.Sqrt(i & 1023);
                double ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                if (x < 0) ms += 1;
                best = Math.Min(best, ms);
            }
            return best;
        }

        private static void Pump(Form form)
        {
            if (!O.Hidden) Application.DoEvents();
        }

        private static double Mean(List<FrameRow> rows, Func<FrameRow, double> f) => rows.Count == 0 ? 0 : rows.Average(f);

        private static double Pct(List<FrameRow> rows, Func<FrameRow, double> f, double p)
        {
            if (rows.Count == 0) return 0;
            List<double> v = rows.Select(f).OrderBy(x => x).ToList();
            return v[Math.Min(v.Count - 1, (int)Math.Ceiling(v.Count * p) - 1)];
        }

        private static object Stat(IEnumerable<double> values)
        {
            List<double> v = values.Where(x => !double.IsNaN(x) && !double.IsInfinity(x)).OrderBy(x => x).ToList();
            if (v.Count == 0) return new { n = 0, mean = 0.0, p50 = 0.0, p95 = 0.0, p99 = 0.0, max = 0.0 };
            Func<double, double> at = p => v[Math.Min(v.Count - 1, Math.Max(0, (int)Math.Ceiling(v.Count * p) - 1))];
            return new { n = v.Count, mean = v.Average(), p50 = at(0.5), p95 = at(0.95), p99 = at(0.99), max = v[v.Count - 1] };
        }

        /// <summary>NaN (この版に無い数) を除いた平均です。全部 NaN なら null にします (JSON に NaN は書けないため)。</summary>
        private static object MeanOrNull(IEnumerable<double> values)
        {
            double sum = 0;
            int n = 0;
            foreach (double v in values)
            {
                if (double.IsNaN(v)) continue;
                sum += v;
                n++;
            }
            return n == 0 ? (object)null : sum / n;
        }

        /// <summary>1 フレームあたりの割り当て [byte] の平均と最大、割り当てのあったフレームの数です。</summary>
        private static object AllocStat(List<FrameRow> rows, Func<FrameRow, long> f)
        {
            long max = 0, sum = 0;
            int frames = 0;
            foreach (FrameRow r in rows)
            {
                long v = f(r);
                sum += v;
                if (v > max) max = v;
                if (v > 0) frames++;
            }
            return new { mean = rows.Count == 0 ? 0.0 : (double)sum / rows.Count, max, framesWithAllocation = frames };
        }

        private static Dictionary<string, object> Summarize(List<FrameRow> all, CounterLog log, string segment)
        {
            var index = new List<int>();
            for (int i = 0; i < all.Count; i++) if (all[i].Segment == segment) index.Add(i);
            List<FrameRow> rows = index.Select(i => all[i]).ToList();
            List<FrameRow> gpu = rows.Where(r => r.GpuFresh).ToList();
            var cpu = new Dictionary<string, object>
            {
                ["shadowTotal"] = Stat(rows.Select(r => r.ShadowCpu)),
                ["sunProbePoll"] = Stat(rows.Select(r => r.PollMs)),
                ["casters"] = Stat(rows.Select(r => r.Cpu0)),
                ["glass"] = Stat(rows.Select(r => r.Cpu1)),
                ["sun"] = Stat(rows.Select(r => r.Cpu2)),
                ["overlay"] = Stat(rows.Select(r => r.Cpu3)),
                ["ao"] = Stat(rows.Select(r => r.Cpu4)),
                ["finish"] = Stat(rows.Select(r => r.Cpu5)),
                ["renderCall"] = Stat(rows.Select(r => r.RenderMs)),
                ["recordApprox"] = Stat(rows.Select(r => r.RecordMs)),
                ["bveSceneApprox"] = Stat(rows.Select(r => r.BveCpuMs)),
                ["present"] = Stat(rows.Select(r => r.PresentMs)),
                ["wall"] = Stat(rows.Select(r => r.WallMs)),
            };
            // あとの版で PerfTimer の工程が増えたときだけ出します (4a8441b では 6 工程です)。
            if (rows.Any(r => r.CpuOther != 0)) cpu["otherPhases"] = Stat(rows.Select(r => r.CpuOther));
            var gpuStats = new Dictionary<string, object>
            {
                ["shadowTotal"] = Stat(gpu.Select(r => r.ShadowGpu)),
                ["bveScene"] = Stat(gpu.Select(r => r.GpuBve)),
                ["casters"] = Stat(gpu.Select(r => r.Gpu0)),
                ["glass"] = Stat(gpu.Select(r => r.Gpu1)),
                ["sun"] = Stat(gpu.Select(r => r.Gpu2)),
                ["overlay"] = Stat(gpu.Select(r => r.Gpu3)),
                ["ao"] = Stat(gpu.Select(r => r.Gpu4)),
                ["finish"] = Stat(gpu.Select(r => r.Gpu5)),
            };
            if (gpu.Any(r => r.GpuOther != 0)) gpuStats["otherPhases"] = Stat(gpu.Select(r => r.GpuOther));
            var refresh = new List<object>();
            for (int c = 0; c < 4; c++)
            {
                int cascade = c;
                Func<FrameRow, int> state = r => cascade == 0 ? r.Refresh0 : cascade == 1 ? r.Refresh1 : cascade == 2 ? r.Refresh2 : r.Refresh3;
                var counts = new int[5];
                int other = 0, redrawn = 0;
                foreach (FrameRow r in rows)
                {
                    int s = state(r);
                    if (s >= 0 && s < 5) counts[s]++;
                    else if (s >= 5) other++;
                    if (s > 0) redrawn++;
                }
                refresh.Add(new
                {
                    cascade,
                    redrawnFraction = rows.Count == 0 ? 0 : (double)redrawn / rows.Count,
                    interval = counts[1], light = counts[2], margin = counts[3], none = counts[4], other,
                });
            }
            var counters = new Dictionary<string, object>();
            for (int c = 0; c < log.Counters.Length; c++)
            {
                int column = c;
                counters[log.Counters[c].Name] = MeanOrNull(index.Select(i => log.Get(i, column)));
            }
            return new Dictionary<string, object>
            {
                ["frames"] = rows.Count,
                ["gpuFrames"] = gpu.Count,
                ["cpuMs"] = cpu,
                ["gpuMs"] = gpuStats,
                ["draws"] = new
                {
                    records = rows.Count == 0 ? 0 : rows.Average(r => r.Records),
                    casters = MeanOrNull(rows.Select(r => r.Casters)),
                    receivers = MeanOrNull(rows.Select(r => r.Receivers)),
                    ao = MeanOrNull(rows.Select(r => r.Ao)),
                    glass = MeanOrNull(rows.Select(r => r.Glass)),
                },
                ["refresh"] = refresh,
                // 2 枚以上のカスケードを同じフレームで描き直したフレームの割合です (描き直しが重なって重くなるフレーム)。
                ["multiRebuildFraction"] = rows.Count == 0 ? 0 : (double)rows.Count(r =>
                    (r.Refresh0 > 0 ? 1 : 0) + (r.Refresh1 > 0 ? 1 : 0) + (r.Refresh2 > 0 ? 1 : 0) + (r.Refresh3 > 0 ? 1 : 0) >= 2) / rows.Count,
                ["allocBytes"] = new { render = AllocStat(rows, r => r.AllocRender), poll = AllocStat(rows, r => r.AllocPoll) },
                // Driver.WaitForProbe で、SunProbe の読み戻しの印を待ったフレームの数と、待った時間の合計 [ms] です。
                ["probeWait"] = new { frames = rows.Count(r => r.ProbeWaitMs > 0), totalMs = rows.Sum(r => r.ProbeWaitMs) },
                // --reorigin: 原点を移したフレームの数と、そのフレームから 3 フレームのうちの BveShadow の CPU の最大、区間の中央値 [ms] です。
                ["reorigin"] = ReoriginStats(rows),
                ["counters"] = counters,
                ["firstTenFramesShadowCpuMax"] = rows.Take(10).Select(r => r.ShadowCpu).DefaultIfEmpty(0).Max(),
            };
        }

        private static object ReoriginStats(List<FrameRow> rows)
        {
            int count = 0;
            double nearMax = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                if (!rows[i].Reorigin) continue;
                count++;
                for (int k = i; k < Math.Min(rows.Count, i + 3); k++) nearMax = Math.Max(nearMax, rows[k].ShadowCpu);
            }
            var sorted = rows.Select(r => r.ShadowCpu).OrderBy(v => v).ToList();
            double median = sorted.Count == 0 ? 0 : sorted[sorted.Count / 2];
            return new { frames = count, cpuMaxNear = nearMax, cpuMedian = median, ratio = median > 0 ? nearMax / median : 0 };
        }

        private static void WriteCsv(string path, List<FrameRow> rows, CounterLog log)
        {
            var text = new StringBuilder();
            text.Append("segment,frame,s,wall,poll,record,bve_cpu,render,present,cpu_casters,cpu_glass,cpu_sun,cpu_overlay,cpu_ao,cpu_finish,cpu_other,shadow_cpu,gpu_fresh,gpu_bve,gpu_casters,gpu_glass,gpu_sun,gpu_overlay,gpu_ao,gpu_finish,gpu_other,shadow_gpu,records,casters,receivers,ao,glass,refresh0,refresh1,refresh2,refresh3,alloc_render,alloc_poll,probe_wait,reorigin");
            foreach (Counter c in log.Counters) text.Append(',').Append(c.Name);
            text.AppendLine();
            for (int i = 0; i < rows.Count; i++)
            {
                FrameRow r = rows[i];
                text.AppendFormat(CultureInfo.InvariantCulture,
                    "{0},{1},{2:0.00},{3:0.000},{4:0.000},{5:0.000},{6:0.000},{7:0.000},{8:0.000},{9:0.000},{10:0.000},{11:0.000},{12:0.000},{13:0.000},{14:0.000},{15:0.000},{16:0.000},{17},{18:0.000},{19:0.000},{20:0.000},{21:0.000},{22:0.000},{23:0.000},{24:0.000},{25:0.000},{26:0.000},{27},{28},{29},{30},{31},{32},{33},{34},{35},{36},{37},{38:0.000},{39}",
                    r.Segment, r.Frame, r.S, r.WallMs, r.PollMs, r.RecordMs, r.BveCpuMs, r.RenderMs, r.PresentMs,
                    r.Cpu0, r.Cpu1, r.Cpu2, r.Cpu3, r.Cpu4, r.Cpu5, r.CpuOther, r.ShadowCpu,
                    r.GpuFresh ? 1 : 0, r.GpuFresh ? r.GpuBve : 0, r.Gpu0, r.Gpu1, r.Gpu2, r.Gpu3, r.Gpu4, r.Gpu5, r.GpuOther, r.GpuFresh ? r.ShadowGpu : 0,
                    r.Records, r.Casters, r.Receivers, r.Ao, r.Glass, r.Refresh0, r.Refresh1, r.Refresh2, r.Refresh3, r.AllocRender, r.AllocPoll, r.ProbeWaitMs, r.Reorigin ? 1 : 0);
                for (int c = 0; c < log.Counters.Length; c++)
                    text.Append(',').Append(log.Get(i, c).ToString("0.###", CultureInfo.InvariantCulture));
                text.AppendLine();
            }
            File.WriteAllText(path, text.ToString());
        }

        // ---- 止まった場面の見た目と、遠くまで暗いか ----

        /// <summary>カメラを s に止めて数十フレーム描き (取り置き・判定のならしが落ち着くまで)、最後のフレームを読み戻します。</summary>
        private static void Settle(Driver driver, ShadowRenderer renderer, double s, Grabber grabber, Form form)
        {
            driver.OtherTrainHead = double.NaN;
            driver.ResetAnchor();
            renderer.NotifyJump();
            for (int f = 0; f < O.SettleFrames; f++)
            {
                driver.RenderFrame(renderer, s, f == 0, f == O.SettleFrames - 1 ? grabber : null);
                Pump(form);
            }
        }

        /// <summary>
        /// 止めた場所ごとに、(1) ini のままの設定で描いた画面 (変更の前後で見比べる画像)、(2) 太陽の影だけにした画面を保存し、
        /// (2) を基準 (4 枚のカスケードを描画距離まで、高い解像度、毎フレーム描き直す) と距離の帯ごとに比べます。
        /// </summary>
        private static void RunLook(Driver driver, Form form)
        {
            string[] shadowOnly = { "Preset=off", "AmbientOcclusion=0" };
            var looks = new List<object>();
            using (var grabber = new Grabber(driver.Device, O.Width, O.Height))
            {
                // 基準です。段階にかかわらず同じなので、止める場所ごとに 1 回だけ描きます。
                float far = (float)O.DrawDistance;
                ShadowSettings reference = MakeSettings("ultra", shadowOnly.Concat(new[]
                {
                    "Cascades=15," + (far * 0.07f).ToString("0", CultureInfo.InvariantCulture) + "," + (far * 0.3f).ToString("0", CultureInfo.InvariantCulture) + "," + far.ToString("0", CultureInfo.InvariantCulture),
                    "CascadeUpdateInterval=1", "StaticShadowCache=false", "ReceiverMinPixels=0", "FadeRange=0.05",
                    "Resolution=" + O.ReferenceResolution,
                    // あとの版の遠景の影マップとまとめ描きを切り、どの版でも同じ「4 枚のカスケードを描画距離まで、1 件ずつ重ねる」基準にします。
                    // 4a8441b には無いキーなので「不明なキー」の注意になりますが、値は使われず、基準は変わりません。
                    "FarShadow=off", "ReceiverBatchDistance=off",
                }).ToArray());
                var refFactor = new Dictionary<double, float[]>();
                var refMeters = new Dictionary<double, float[]>();
                using (ShadowRenderer renderer = CreateRenderer(reference))
                {
                    foreach (double s in O.Stops)
                    {
                        Settle(driver, renderer, s, grabber, form);
                        refFactor[s] = (float[])grabber.Factor.Clone();
                        refMeters[s] = (float[])grabber.Meters.Clone();
                        Images.SaveArgb(grabber.Final, O.Width, O.Height, Path.Combine(O.Output, $"ref-{s:0}.png"));
                        Images.SaveFactor(grabber, Path.Combine(O.Output, $"ref-factor-{s:0}.png"));
                        Images.SaveArgb(grabber.Plain, O.Width, O.Height, Path.Combine(O.Output, $"plain-{s:0}.png"));
                    }
                }
                foreach (string quality in O.Qualities)
                {
                    var stops = new List<object>();
                    using (ShadowRenderer renderer = CreateRenderer(MakeSettings(quality)))
                    {
                        foreach (double s in O.Stops)
                        {
                            Settle(driver, renderer, s, grabber, form);
                            Images.SaveArgb(grabber.Final, O.Width, O.Height, Path.Combine(O.Output, $"look-{quality}-{s:0}.png"));
                        }
                    }
                    using (ShadowRenderer renderer = CreateRenderer(MakeSettings(quality, shadowOnly)))
                    {
                        foreach (double s in O.Stops)
                        {
                            Settle(driver, renderer, s, grabber, form);
                            Images.SaveFactor(grabber, Path.Combine(O.Output, $"factor-{quality}-{s:0}.png"));
                            stops.Add(new { s, coverage = Coverage.Compare(grabber, refFactor[s], refMeters[s]) });
                        }
                    }
                    looks.Add(new { quality, stops });
                    Console.WriteLine($"{quality,-7} 見た目: {O.Stops.Length} か所を保存しました。");
                }
            }
            Report["look"] = looks;
        }

        // ---- 走行中のポップインとうねり ----

        /// <summary>
        /// 一定の速さで走りながら毎フレーム読み戻し、前のフレームの影を今のフレームへ再投影して、同じ点の影の変化を距離の帯ごとに数えます。
        /// まぶしさと絵作りは切ります (それ自体が時間で変わるため)。AO は残します (AO の打ち切りもポップインになるため)。
        /// いちばん大きく変わったフレームは、前後の画面と差の画像を保存します。
        /// </summary>
        private static void RunMotion(Driver driver, Form form)
        {
            var results = new List<object>();
            using (var grabber = new Grabber(driver.Device, O.Width, O.Height))
            {
                var lastFinal = new int[O.Width * O.Height];
                foreach (string quality in O.Qualities)
                {
                    var stats = new MotionStats(O.Width, O.Height);
                    // 0.25 秒 (15 フレーム) 離れたフレームどうしも比べます。1 フレームでは小さくても、ゆっくり形が変わる (うねる) 影を拾うためです。
                    var slow = new MotionStats(O.Width, O.Height);
                    // --reorigin: 原点を移したフレームの、60 m より遠くで急に変わった区画の数です。
                    var reoriginPops = new List<int>();
                    // 自列車の影は自列車と一緒に動くので (正しい変化)、ここでは描きません。
                    string[] motionKeys = { "Preset=off", "OwnTrainShadow=false" };
                    ShadowSettings motionSettings = MakeSettings(quality, motionKeys);
                    Switcher switcher = MakeSwitcher("motion", quality, motionSettings, motionKeys);
                    using (ShadowRenderer renderer = CreateRenderer(motionSettings))
                    {
                        driver.OtherTrainHead = double.NaN;
                        driver.ResetAnchor();
                        renderer.NotifyJump();
                        double step = O.Speed * Options.FrameSeconds;
                        const int lead = 30;
                        for (int f = -lead; f < O.MotionFrames; f++)
                        {
                            double s = O.MotionStart + f * step;
                            if (switcher != null && f >= 0) switcher.Apply(f, renderer);
                            driver.RenderFrame(renderer, s, f == -lead, f >= -1 ? grabber : null);
                            Pump(form);
                            if (f < -1) continue;
                            int pops = stats.Add(grabber, driver, s);
                            if (driver.LastReorigin && pops >= 0) reoriginPops.Add(pops);
                            if (f >= O.DumpFrom && f <= O.DumpTo)
                            {
                                // コマ送りで見るための画像です (画面、影の割合、前のフレームとの差)。
                                Images.SaveArgb(grabber.Final, O.Width, O.Height, Path.Combine(O.Output, $"frame-{quality}-{f:0000}.png"));
                                Images.SaveArgb(grabber.Plain, O.Width, O.Height, Path.Combine(O.Output, $"frame-{quality}-{f:0000}-plain.png"));
                                Images.SaveFactor(grabber, Path.Combine(O.Output, $"frame-{quality}-{f:0000}-factor.png"));
                                stats.SaveDelta(grabber.Final, Path.Combine(O.Output, $"frame-{quality}-{f:0000}-delta.png"));
                            }
                            if (f % 15 == 0) slow.Add(grabber, driver, s);
                            if (pops > stats.WorstPops)
                            {
                                stats.WorstPops = pops;
                                stats.WorstFrame = f;
                                stats.WorstS = s;
                                Images.SaveArgb(lastFinal, O.Width, O.Height, Path.Combine(O.Output, $"motion-{quality}-worst-a.png"));
                                Images.SaveArgb(grabber.Final, O.Width, O.Height, Path.Combine(O.Output, $"motion-{quality}-worst-b.png"));
                                stats.SaveDelta(grabber.Final, Path.Combine(O.Output, $"motion-{quality}-worst-delta.png"));
                            }
                            Array.Copy(grabber.Final, lastFinal, lastFinal.Length);
                        }
                    }
                    File.WriteAllText(Path.Combine(O.Output, "motion-" + quality + ".csv"), stats.Csv.ToString());
                    results.Add(new { quality, stats = stats.ToReport(), stats15 = slow.ToReport(),
                        reorigin = new { frames = reoriginPops.Count, farPopsMax = reoriginPops.Count > 0 ? reoriginPops.Max() : 0, farPops = reoriginPops } });
                    Console.WriteLine($"{quality,-7} 走行中の変化: 60 m より遠くで急に変わった区画 最大 {stats.WorstPops} (フレーム {stats.WorstFrame}, {stats.WorstS:0} m)");
                }
            }
            Report["motion"] = results;
        }
    }
}
