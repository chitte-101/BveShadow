using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

namespace ShadowBench
{
    /// <summary>
    /// 2 回の測定 (変更前 A と変更後 B) を比べます。BveShadow.Bench.exe compare A B [--out dir]
    /// 時間は平均と 95%・99% 点の差を、画像は同じ名前の PNG の画素の差を出します。B が A より遅い項目には SLOWER を付けます。
    /// </summary>
    internal static class ReportCompare
    {
        private static readonly StringBuilder Text = new StringBuilder();

        /// <summary>
        /// 遅くなったとみなす幅です。同じ版を交互に 3 組測ったとき (runs/aa-4a8441b) の比の中央値は、
        /// 影の合計の平均で 0.97〜1.04、95% 点で 0.98〜1.06、工程ごとの平均で 0.91〜1.32 (小さな値ほど揺れる) でした。それより広く取ります。
        /// </summary>
        private static bool IsSlower(string metric, string stat, double ratio, double diff)
        {
            if (metric == "shadowTotal")
                return stat == "mean" ? ratio > 1.05 && diff > 0.03 : ratio > 1.08 && diff > 0.1;
            return ratio > 1.10 && diff > 0.03;
        }

        public static int Run(string[] args)
        {
            string a = Path.GetFullPath(args[1]), b = Path.GetFullPath(args[2]);
            string output = Path.Combine(b, "compare");
            for (int i = 3; i < args.Length; i++) if (args[i] == "--out") output = Path.GetFullPath(args[++i]);
            Directory.CreateDirectory(output);
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var ra = (Dictionary<string, object>)serializer.DeserializeObject(File.ReadAllText(Path.Combine(a, "report.json")));
            var rb = (Dictionary<string, object>)serializer.DeserializeObject(File.ReadAllText(Path.Combine(b, "report.json")));
            Line($"A: {a} ({Get(ra, "label")})");
            Line($"B: {b} ({Get(rb, "label")})");
            ListNotes("A", ra);
            ListNotes("B", rb);
            int slower = 0;
            slower += CompareTiming(ra, rb);
            CompareMotion(ra, rb);
            CompareLook(ra, rb);
            CompareImages(a, b, output);
            Line(slower == 0 ? "判定: B は A より遅い項目がありません。" : $"判定: B が A より遅い項目が {slower} 件あります (SLOWER)。");
            File.WriteAllText(Path.Combine(output, "compare.txt"), Text.ToString(), Encoding.UTF8);
            Console.Write(Text.ToString());
            return slower == 0 ? 0 : 2;
        }

        /// <summary>
        /// 交互に測った何組か (A1 B1 A2 B2 ...) の時間を比べます。BveShadow.Bench.exe pairs A1 B1 A2 B2 ... [--out file]
        /// このPCでは、同じ版を数分あけて測っても 20〜40% 揺れることがあります (並行して動くほかの処理、GPU のクロック)。
        /// 組ごとの比 (B ÷ A) の中央値で判定し、組ごとの目安 (CPU の計算の時間、BVE の景色の GPU 時間) の比も並べます。
        /// 目安の比が幅 (IsSteady) の外の組は、段階と区間ごとに中央値から除きます。
        /// </summary>
        public static int RunPairs(string[] args)
        {
            var dirs = new List<string>();
            string outFile = null;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--out") outFile = Path.GetFullPath(args[++i]);
                else dirs.Add(Path.GetFullPath(args[i]));
            }
            if (dirs.Count < 2 || dirs.Count % 2 != 0) throw new ArgumentException("A と B を組にして並べてください (A1 B1 A2 B2 ...)。");
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var reports = dirs.Select(d => (Dictionary<string, object>)serializer.DeserializeObject(File.ReadAllText(Path.Combine(d, "report.json")))).ToList();
            int pairs = dirs.Count / 2;
            Line($"組の数: {pairs} (A: {Get(reports[0], "label")}、B: {Get(reports[1], "label")})");
            ListNotes("A", reports[0]);
            ListNotes("B", reports[1]);
            int slower = 0;
            foreach (string quality in Qualities(reports[0], "timing"))
            {
                Line($"-- {quality}");
                foreach (string segment in new[] { "run", "stop", "jump" })
                {
                    var cal = new List<string>();
                    var used = new List<int>();
                    for (int p = 0; p < pairs; p++)
                    {
                        Dictionary<string, object> qa = ByQuality(Get(reports[2 * p], "timing"), quality), qb = ByQuality(Get(reports[2 * p + 1], "timing"), quality);
                        double ca = (Get(qa, "calibrationCpuMs") as object[] ?? new object[] { 0.0 }).Select(Num).Average();
                        double cb = (Get(qb, "calibrationCpuMs") as object[] ?? new object[] { 0.0 }).Select(Num).Average();
                        double cpuRef = ca > 0 ? cb / ca : double.NaN;
                        double gpuRef = GpuReference(qa, qb, segment), runGpuRef = GpuReference(qa, qb, "run");
                        bool steady = IsSteady(cpuRef) && IsSteady(runGpuRef, RunGpuTolerance) && (segment == "run" || IsSteady(gpuRef, SegmentGpuTolerance));
                        if (steady) used.Add(p);
                        cal.Add(string.Format(CultureInfo.InvariantCulture, "CPU {0:0.00}・GPU {1:0.00}{2}", cpuRef, gpuRef, steady ? "" : " (除く)"));
                    }
                    Line($"  {segment}: 目安の比 (B÷A) {string.Join(" / ", cal)}");
                    // 目安の比が 1 から離れた組は、測っている間に PC の状態が変わった組です (このPCでは、GPU の目安が急に 2 倍になることがあります)。
                    // そういう組を除いた中央値で判定します。全部の組が外れたときは、全部を使い、測り直すよう書きます。
                    if (used.Count == 0)
                    {
                        for (int p = 0; p < pairs; p++) used.Add(p);
                        Line("    注意: 目安の比が幅に入った組がありません。全部の組で比べますが、当てにならないので測り直してください。");
                    }
                    else if (used.Count < pairs)
                    {
                        Line($"    目安の比が幅に入った {used.Count} 組だけで比べます。");
                    }
                    foreach (string kind in new[] { "cpuMs", "gpuMs" })
                    {
                        Dictionary<string, object> first = Dict(Get(Dict(Get(Dict(Get(ByQuality(Get(reports[0], "timing"), quality), "segments")), segment)), kind));
                        if (first is null) continue;
                        foreach (string metric in first.Keys)
                        {
                            if (metric == "wall" || metric == "present" || metric == "bveSceneApprox" || metric == "bveScene" || metric == "recordApprox") continue;
                            foreach (string stat in new[] { "mean", "p95" })
                            {
                                if (stat != "mean" && metric != "shadowTotal") continue;
                                var ratios = new List<double>();
                                var diffs = new List<double>();
                                double sumA = 0, sumB = 0;
                                foreach (int p in used)
                                {
                                    double x = Num(Get(Dict(Get(Dict(Get(Dict(Get(Dict(Get(ByQuality(Get(reports[2 * p], "timing"), quality), "segments")), segment)), kind)), metric)), stat));
                                    double y = Num(Get(Dict(Get(Dict(Get(Dict(Get(Dict(Get(ByQuality(Get(reports[2 * p + 1], "timing"), quality), "segments")), segment)), kind)), metric)), stat));
                                    if (double.IsNaN(x) || double.IsNaN(y)) continue;
                                    ratios.Add(x > 0 ? y / x : 1);
                                    diffs.Add(y - x);
                                    sumA += x;
                                    sumB += y;
                                }
                                if (ratios.Count == 0) continue;
                                double medianRatio = Median(ratios), medianDiff = Median(diffs);
                                bool worse = IsSlower(metric, stat, medianRatio, medianDiff);
                                if (worse) slower++;
                                if (sumA / ratios.Count < 0.005 && sumB / ratios.Count < 0.005) continue;
                                Line(string.Format(CultureInfo.InvariantCulture, "    {0,-3} {1,-14} {2,-4} A {3,7:0.000} → B {4,7:0.000}  比の中央値 {5:0.000} (最小 {6:0.000}、最大 {7:0.000}) {8}",
                                    kind == "cpuMs" ? "CPU" : "GPU", metric, stat, sumA / ratios.Count, sumB / ratios.Count, medianRatio, ratios.Min(), ratios.Max(), worse ? "SLOWER" : ""));
                            }
                        }
                    }
                }
            }
            Line(slower == 0 ? "判定: 比の中央値で、B が A より遅い項目はありません。" : $"判定: 比の中央値で、B が A より遅い項目が {slower} 件あります (SLOWER)。");
            if (outFile != null) File.WriteAllText(outFile, Text.ToString(), Encoding.UTF8);
            Console.Write(Text.ToString());
            return slower == 0 ? 0 : 2;
        }

        /// <summary>
        /// 組の目安の比 (B ÷ A) が、PC の状態が変わっていないとみなせる幅に入るかどうかです。ab.ps1 の測り直しと同じ決まりです。
        /// CPU の目安は 0.95〜1.05、走行 (1800 フレーム) の GPU の目安は 0.90〜1.10、停車とジャンプ (300 フレーム、それ自体が ±5% ほど揺れる) の
        /// GPU の目安は 0.85〜1.15 で見ます。GPU の幅を広く取るのは、BveShadow の描画の命令が減ると、次のフレームの景色の描画
        /// (CPU が命令を積む時間と、それに沿って進む GPU の時間) も 3〜7% 短くなり、景色の GPU 時間が A と B で同じ仕事にならないためです (段階 3)。
        /// 途中で GPU の目安が 1.5〜2 倍になったような組は、この幅でも除けます。
        /// </summary>
        private static bool IsSteady(double ratio, double tolerance = 0.05) => ratio >= 1 - tolerance && ratio <= 1 + tolerance;

        private const double RunGpuTolerance = 0.10;
        private const double SegmentGpuTolerance = 0.15;

        /// <summary>区間の、BVE の代わりに描く景色の GPU 時間の比 (B ÷ A) です。測れていなければ NaN です。</summary>
        private static double GpuReference(Dictionary<string, object> qa, Dictionary<string, object> qb, string segment)
        {
            double ga = Num(Get(Dict(Get(Dict(Get(Dict(Get(Dict(Get(qa, "segments")), segment)), "gpuMs")), "bveScene")), "mean"));
            double gb = Num(Get(Dict(Get(Dict(Get(Dict(Get(Dict(Get(qb, "segments")), segment)), "gpuMs")), "bveScene")), "mean"));
            return ga > 0 ? gb / ga : double.NaN;
        }

        /// <summary>設定を読んだときの注意 (古い版で「不明なキー」になった物など) と、BenchAccess が名前で探せなかった物を並べます。</summary>
        private static void ListNotes(string side, Dictionary<string, object> report)
        {
            foreach (object w in Get(report, "settingsWarnings") as object[] ?? new object[0]) Line($"  {side} の設定の注意: {w}");
            foreach (object n in Get(report, "accessNotes") as object[] ?? new object[0]) Line($"  {side} の測定道具の注意: {n}");
            if (Get(report, "fatal") is string fatal) Line($"  {side} は途中で止まりました: {fatal.Split('\n')[0]}");
        }

        private static double Median(List<double> values)
        {
            var v = values.OrderBy(x => x).ToList();
            return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
        }

        private static void Line(string s) => Text.AppendLine(s);

        private static object Get(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out object v) ? v : null;

        private static Dictionary<string, object> Dict(object o) => o as Dictionary<string, object>;

        private static double Num(object o) => o is null ? double.NaN : Convert.ToDouble(o, CultureInfo.InvariantCulture);

        private static Dictionary<string, object> ByQuality(object list, string quality)
        {
            if (!(list is object[] items)) return null;
            foreach (object item in items)
            {
                Dictionary<string, object> d = Dict(item);
                if (d != null && (string)Get(d, "quality") == quality) return d;
            }
            return null;
        }

        private static IEnumerable<string> Qualities(Dictionary<string, object> r, string section)
            => (Get(r, section) as object[] ?? new object[0]).Select(x => (string)Get(Dict(x), "quality"));

        /// <summary>1 回ずつの測定を比べます。幅は IsSlower と同じですが、1 回ずつでは揺れが大きいので、時間の判定には pairs を使ってください。</summary>
        private static int CompareTiming(Dictionary<string, object> ra, Dictionary<string, object> rb)
        {
            int slower = 0;
            Line("");
            Line("== 時間 [ms] (A → B、差、差%) ==");
            foreach (string quality in Qualities(ra, "timing"))
            {
                Dictionary<string, object> qa = ByQuality(Get(ra, "timing"), quality), qb = ByQuality(Get(rb, "timing"), quality);
                if (qb is null) continue;
                Line($"-- {quality}: A {Get(qa, "cascades")} / B {Get(qb, "cascades")}");
                double calA = (Get(qa, "calibrationCpuMs") as object[] ?? new object[] { double.NaN }).Select(Num).Average();
                double calB = (Get(qb, "calibrationCpuMs") as object[] ?? new object[] { double.NaN }).Select(Num).Average();
                if (Math.Abs(calB / calA - 1) > 0.1)
                    Line(string.Format(CultureInfo.InvariantCulture, "  注意: CPU の目安が A {0:0.00} ms、B {1:0.00} ms で 10% 以上違います。交互に何組か測り、pairs で比べてください。", calA, calB));
                CompareReset(qa, qb);
                foreach (string segment in new[] { "run", "stop", "jump", "reset" })
                {
                    Dictionary<string, object> sa = Dict(Get(Dict(Get(qa, "segments")), segment)), sb = Dict(Get(Dict(Get(qb, "segments")), segment));
                    if (sa is null || sb is null) continue;
                    CompareAllocations(segment, sa, sb);
                    CompareCounters(segment, sa, sb);
                    foreach (string kind in new[] { "cpuMs", "gpuMs" })
                    {
                        Dictionary<string, object> ka = Dict(Get(sa, kind)), kb = Dict(Get(sb, kind));
                        foreach (string metric in ka.Keys)
                        {
                            if (metric == "wall" || metric == "present" || metric == "bveSceneApprox" || metric == "bveScene") continue;
                            foreach (string stat in new[] { "mean", "p95", "p99" })
                            {
                                if (stat != "mean" && metric != "shadowTotal") continue;
                                double x = Num(Get(Dict(Get(ka, metric)), stat)), y = Num(Get(Dict(Get(kb, metric)), stat));
                                double diff = y - x, pct = x > 0 ? diff / x * 100 : 0;
                                // 作り直しのあとは 120 フレームしかなく、最初の数フレームで全部を描き直すので、遅さの判定には使いません。
                                bool worse = segment != "reset" && IsSlower(metric, stat, x > 0 ? y / x : 1, diff);
                                if (worse) slower++;
                                if (Math.Abs(diff) < 0.005 && !worse) continue;
                                Line(string.Format(CultureInfo.InvariantCulture, "  {0,-5} {1,-4} {2,-14} {3,-4} {4,8:0.000} → {5,8:0.000}  {6,8:+0.000;-0.000}  {7,7:+0.0;-0.0}% {8}",
                                    segment, kind == "cpuMs" ? "CPU" : "GPU", metric, stat, x, y, diff, pct, worse ? "SLOWER" : ""));
                            }
                        }
                    }
                    Dictionary<string, object> da = Dict(Get(sa, "draws")), db = Dict(Get(sb, "draws"));
                    if (da != null && db != null)
                        Line(string.Format(CultureInfo.InvariantCulture, "  {0,-5} 描画回数 影マップ {1:0} → {2:0}、重ね描き {3:0} → {4:0}、AO {5:0} → {6:0}",
                            segment, Num(Get(da, "casters")), Num(Get(db, "casters")), Num(Get(da, "receivers")), Num(Get(db, "receivers")), Num(Get(da, "ao")), Num(Get(db, "ao"))));
                }
            }
            return slower;
        }

        /// <summary>装置の作り直し (Reset) が両方で通ったかと、作り直したあとの 10 フレームの CPU の最大です。</summary>
        private static void CompareReset(Dictionary<string, object> qa, Dictionary<string, object> qb)
        {
            Dictionary<string, object> ra = Dict(Get(qa, "reset")), rb = Dict(Get(qb, "reset"));
            if (ra is null && rb is null) return;
            string Describe(Dictionary<string, object> r, Dictionary<string, object> q)
            {
                if (r is null) return "測っていません";
                double first = Num(Get(Dict(Get(Dict(Get(q, "segments")), "reset")), "firstTenFramesShadowCpuMax"));
                string state = Get(r, "ok") is bool ok && ok ? "成功" : "例外 " + Get(r, "exceptionCount") + " 件";
                return string.Format(CultureInfo.InvariantCulture, "{0}、Reset {1:0.0} ms、直後 10 フレームの CPU 最大 {2:0.00} ms", state, Num(Get(r, "resetMs")), first);
            }
            Line($"  装置の作り直し: A {Describe(ra, qa)} → B {Describe(rb, qb)}");
            foreach (object e in Get(rb, "exceptions") as object[] ?? new object[0]) Line("    B の例外: " + e);
        }

        /// <summary>renderer.Render と PollProbe の中の割り当て [byte/フレーム] を並べます。どちらかで 0 でなければ出します。</summary>
        private static void CompareAllocations(string segment, Dictionary<string, object> sa, Dictionary<string, object> sb)
        {
            Dictionary<string, object> aa = Dict(Get(sa, "allocBytes")), ab = Dict(Get(sb, "allocBytes"));
            if (aa is null || ab is null) return;
            foreach (string part in new[] { "render", "poll" })
            {
                Dictionary<string, object> x = Dict(Get(aa, part)), y = Dict(Get(ab, part));
                double meanA = Num(Get(x, "mean")), meanB = Num(Get(y, "mean")), maxA = Num(Get(x, "max")), maxB = Num(Get(y, "max"));
                if (meanA == 0 && meanB == 0 && maxA == 0 && maxB == 0) continue;
                Line(string.Format(CultureInfo.InvariantCulture, "  {0,-5} 割り当て {1,-6} 平均 {2:0} → {3:0} byte/フレーム、最大 {4:0} → {5:0} byte",
                    segment, part, meanA, meanB, maxA, maxB));
            }
        }

        /// <summary>ShadowRenderer の数 (描画の回数など) のうち、A と B で平均が違うもの、片方にしか無いものを並べます。</summary>
        private static void CompareCounters(string segment, Dictionary<string, object> sa, Dictionary<string, object> sb)
        {
            Dictionary<string, object> ca = Dict(Get(sa, "counters")), cb = Dict(Get(sb, "counters"));
            if (ca is null || cb is null) return;
            foreach (string name in ca.Keys.Union(cb.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                double x = Num(Get(ca, name)), y = Num(Get(cb, name));
                if (x == y || double.IsNaN(x) && double.IsNaN(y)) continue;
                Line(string.Format(CultureInfo.InvariantCulture, "  {0,-5} 数 {1,-26} {2} → {3}", segment, name,
                    double.IsNaN(x) ? "なし" : x.ToString("0.###", CultureInfo.InvariantCulture), double.IsNaN(y) ? "なし" : y.ToString("0.###", CultureInfo.InvariantCulture)));
            }
        }

        /// <summary>
        /// JSON から読んだ 2 つの値 (数、文字列、配列、辞書) の、違う数の個数です。片方にしか無い物も 1 個と数えます。
        /// 同じ版どうしで走行中の変化や基準と比べた暗さが同じかを確かめるために使います。
        /// </summary>
        private static int CountDifferences(object a, object b)
        {
            if (a is Dictionary<string, object> da && b is Dictionary<string, object> db)
            {
                int n = 0;
                foreach (string key in da.Keys.Union(db.Keys))
                    n += da.ContainsKey(key) && db.ContainsKey(key) ? CountDifferences(da[key], db[key]) : 1;
                return n;
            }
            if (a is object[] xa && b is object[] xb)
            {
                int n = Math.Abs(xa.Length - xb.Length);
                for (int i = 0; i < Math.Min(xa.Length, xb.Length); i++) n += CountDifferences(xa[i], xb[i]);
                return n;
            }
            if (a is null || b is null) return a is null && b is null ? 0 : 1;
            if (a is string || b is string) return Equals(a, b) ? 0 : 1;
            return Num(a) == Num(b) ? 0 : 1;
        }

        /// <summary>報告の 1 つの節 (motion、look) が、A と B ですべて同じ数かどうかを 1 行で書きます。</summary>
        private static void SummarizeSame(Dictionary<string, object> ra, Dictionary<string, object> rb, string section, string what)
        {
            object a = Get(ra, section), b = Get(rb, section);
            if (a is null && b is null) return;
            int n = CountDifferences(a, b);
            Line(n == 0 ? $"  {what}の数は、A と B ですべて同じです。" : $"  {what}の数のうち {n} 個が、A と B で違います。");
        }

        private static void CompareMotion(Dictionary<string, object> ra, Dictionary<string, object> rb)
        {
            Line("");
            Line("== 走行中の変化 (同じ点の影の差の平均。小さいほどうねりが少ない / 1 フレームあたりの急な変化の区画数 / 暗い区画の割合) ==");
            SummarizeSame(ra, rb, "motion", "走行中の変化");
            foreach (string quality in Qualities(ra, "motion"))
            {
                foreach (string key in new[] { "stats", "stats15" })
                {
                    Dictionary<string, object> qa = Dict(Get(ByQuality(Get(ra, "motion"), quality), key));
                    Dictionary<string, object> qb = Dict(Get(ByQuality(Get(rb, "motion"), quality), key));
                    if (qa is null || qb is null) continue;
                    Line($"-- {quality} ({(key == "stats" ? "続く 2 フレーム" : "0.25 秒離れたフレーム")}): 遠くで急に変わった区画 最大 {Get(qa, "farPopsMax")} → {Get(qb, "farPopsMax")}、99% 点 {Get(qa, "farPopsP99")} → {Get(qb, "farPopsP99")}、4 区画以上のフレーム {Get(qa, "framesWithFarPops4OrMore")} → {Get(qb, "framesWithFarPops4OrMore")}");
                    object[] ba = Get(qa, "bands") as object[], bb = Get(qb, "bands") as object[];
                    for (int i = 0; i < Math.Min(ba.Length, bb.Length); i++)
                    {
                        Dictionary<string, object> x = Dict(ba[i]), y = Dict(bb[i]);
                        Line(string.Format(CultureInfo.InvariantCulture, "  {0,-9} 差 {1:0.0000} → {2:0.0000}  急な変化 {3:0.00} → {4:0.00}  暗い割合 {5:0.000} → {6:0.000}",
                            Get(x, "band"), Num(Get(x, "meanDelta")), Num(Get(y, "meanDelta")), Num(Get(x, "popsPerFrame")), Num(Get(y, "popsPerFrame")),
                            Num(Get(x, "darkFraction")), Num(Get(y, "darkFraction"))));
                    }
                }
            }
        }

        private static void CompareLook(Dictionary<string, object> ra, Dictionary<string, object> rb)
        {
            Line("");
            Line("== 基準と比べた暗さ (基準の暗い画素のうち暗くできた割合 / 基準の明るい画素を暗くした割合) ==");
            SummarizeSame(ra, rb, "look", "基準と比べた暗さ");
            foreach (string quality in Qualities(ra, "look"))
            {
                object[] sa = Get(ByQuality(Get(ra, "look"), quality), "stops") as object[];
                object[] sb = Get(ByQuality(Get(rb, "look"), quality), "stops") as object[];
                if (sa is null || sb is null) continue;
                for (int i = 0; i < Math.Min(sa.Length, sb.Length); i++)
                {
                    Line($"-- {quality} @ {Get(Dict(sa[i]), "s")} m");
                    object[] ca = Get(Dict(sa[i]), "coverage") as object[], cb = Get(Dict(sb[i]), "coverage") as object[];
                    for (int k = 0; k < Math.Min(ca.Length, cb.Length); k++)
                    {
                        Dictionary<string, object> x = Dict(ca[k]), y = Dict(cb[k]);
                        Line(string.Format(CultureInfo.InvariantCulture, "  {0,-9} 暗くできた {1:0.000} → {2:0.000}  余計に暗い {3:0.000} → {4:0.000}  差の平均 {5:0.000} → {6:0.000}",
                            Get(x, "band"), Num(Get(x, "darkRecall")), Num(Get(y, "darkRecall")), Num(Get(x, "falseDarkRate")), Num(Get(y, "falseDarkRate")),
                            Num(Get(x, "meanAbsFactorDiff")), Num(Get(y, "meanAbsFactorDiff"))));
                    }
                }
            }
        }

        /// <summary>同じ名前の PNG を、A | B | 差 (4 倍) の 1 枚にして保存し、差の大きさを出します。</summary>
        private static void CompareImages(string a, string b, string output)
        {
            Line("");
            Line("== 画像 (画素の差の平均 [0〜255]、8 を超えて違う画素の割合、少しでも違う画素の数、いちばん大きい差、2 を超えて違う画素の割合) ==");
            int images = 0, identical = 0;
            var differing = new List<string>();
            foreach (string path in Directory.GetFiles(a, "*.png").OrderBy(p => p))
            {
                string name = Path.GetFileName(path);
                string other = Path.Combine(b, name);
                if (!File.Exists(other)) { Line($"  {name}: B にありません"); continue; }
                images++;
                using (var ia = new Bitmap(path))
                using (var ib = new Bitmap(other))
                {
                    if (ia.Size != ib.Size) { Line($"  {name}: 大きさが違います"); differing.Add(name); continue; }
                    int w = ia.Width, h = ia.Height;
                    int[] pa = Pixels(ia), pb = Pixels(ib);
                    var outPixels = new int[w * 3 * h];
                    double sum = 0;
                    long changed = 0, any = 0, overTwo = 0;
                    int largest = 0;
                    for (int y = 0; y < h; y++)
                    {
                        for (int x = 0; x < w; x++)
                        {
                            int ca = pa[y * w + x], cb = pb[y * w + x];
                            int dr = Math.Abs(((ca >> 16) & 0xFF) - ((cb >> 16) & 0xFF));
                            int dg = Math.Abs(((ca >> 8) & 0xFF) - ((cb >> 8) & 0xFF));
                            int db = Math.Abs((ca & 0xFF) - (cb & 0xFF));
                            int d = Math.Max(dr, Math.Max(dg, db));
                            sum += (dr + dg + db) / 3.0;
                            if (d > 8) changed++;
                            if (d > 2) overTwo++;
                            if (d > 0) any++;
                            if (d > largest) largest = d;
                            int v = Math.Min(255, d * 4);
                            outPixels[y * w * 3 + x] = ca & 0xFFFFFF;
                            outPixels[y * w * 3 + w + x] = cb & 0xFFFFFF;
                            outPixels[y * w * 3 + 2 * w + x] = (v << 16) | (v << 8) | v;
                        }
                    }
                    Line(string.Format(CultureInfo.InvariantCulture, "  {0,-34} 差の平均 {1,6:0.00}  変わった画素 {2,6:0.00}%  {3}", name, sum / (w * h), 100.0 * changed / (w * h),
                        any == 0 ? "一致" : string.Format(CultureInfo.InvariantCulture, "違う画素 {0} (いちばん大きい差 {1}、2 を超える画素 {2:0.000}%)", any, largest, 100.0 * overTwo / (w * h))));
                    if (any == 0) identical++;
                    else differing.Add(name);
                    if (any > 0) Images.SaveArgb(outPixels, w * 3, h, Path.Combine(output, "cmp-" + name));
                }
            }
            Line(differing.Count == 0
                ? $"  画像 {images} 枚のすべてが、画素まで一致しました。"
                : $"  画像 {images} 枚のうち {identical} 枚が一致し、{differing.Count} 枚が違います: {string.Join(", ", differing)}");
        }

        private static int[] Pixels(Bitmap bitmap)
        {
            var result = new int[bitmap.Width * bitmap.Height];
            BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int y = 0; y < bitmap.Height; y++) Marshal.Copy(bits.Scan0 + y * bits.Stride, result, y * bitmap.Width, bitmap.Width);
            }
            finally
            {
                bitmap.UnlockBits(bits);
            }
            return result;
        }
    }
}
