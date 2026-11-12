using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

using BveShadow.Core;

namespace BveShadowBenchmark
{
    /// <summary>60 fps のときに、影に使える時間がどれだけ残るかの 3 段階です。</summary>
    public enum FrameRoom
    {
        /// <summary>SystemRequirements.BudgetMs (60 Hz の 1 フレームの 1/4) 以内です。</summary>
        Plenty,

        /// <summary>BudgetMs の 2 倍 (1 フレームの半分) 以内です。</summary>
        Tight,

        /// <summary>それより長くかかります。</summary>
        Short,

        /// <summary>GPU の時間を測れませんでした (時刻の問い合わせを使えないドライバーなど)。</summary>
        Unknown,
    }

    /// <summary>1 つの画質を、昼か夜で測った値 [ms] です (BveShadow の工程の合計。GPU と CPU、平均と 95 パーセンタイル)。</summary>
    public sealed class LightRun
    {
        public int Frames;
        public int GpuFrames;
        public double GpuMeanMs;
        public double GpuP95Ms;
        public double CpuMeanMs;
        public double CpuP95Ms;

        /// <summary>GPU の時間を測れたかどうかです。ドライバーが時刻の問い合わせを使えないと、GPU の時間が 1 つも届きません。</summary>
        public bool GpuMeasured => GpuFrames > 0 && !double.IsNaN(GpuP95Ms);

        /// <summary>
        /// 1 フレームに増える時間の見込みです。GPU と CPU の 95 パーセンタイルの長いほうです。
        /// GPU の時間を測れなかったときは NaN です (BveShadow の重さはふつう GPU の時間なので、CPU の時間だけでは決めません)。
        /// </summary>
        public double CostMs => GpuMeasured ? Math.Max(GpuP95Ms, CpuP95Ms) : double.NaN;
    }

    /// <summary>1 つの画質の結果です。</summary>
    public sealed class LevelResult
    {
        public LevelResult(string quality, LightRun day, LightRun night)
        {
            Quality = quality;
            Day = day;
            Night = night;
        }

        public string Quality { get; }
        public LightRun Day { get; }
        public LightRun Night { get; }

        /// <summary>昼と夜の重いほうの、1 フレームに増える時間 [ms] です。測っていなければ NaN です。</summary>
        public double CostMs
        {
            get
            {
                if (Day is null && Night is null) return double.NaN;
                if (Day is null) return Night.CostMs;
                if (Night is null) return Day.CostMs;
                return Math.Max(Day.CostMs, Night.CostMs);
            }
        }

        public FrameRoom Room => BenchmarkReport.RoomOf(CostMs);
    }

    /// <summary>
    /// BveShadowBenchmark.exe の結果の判定と文です。決まりの値は SystemRequirements (起動時の知らせと README と同じもの) から取ります。
    /// </summary>
    public static class BenchmarkReport
    {
        /// <summary>測る画質です (軽い順)。</summary>
        public static readonly string[] Qualities = { "low", "medium", "high", "ultra" };

        /// <summary>「ぎりぎり」の上限 [ms] です。60 Hz の 1 フレームの半分です。</summary>
        public static double TightLimitMs => SystemRequirements.BudgetMs * 2;

        /// <summary>1 フレームに増える時間から、60 fps のときの余裕を決めます。NaN (GPU の時間を測れなかった) は Unknown です。</summary>
        public static FrameRoom RoomOf(double costMs)
        {
            if (double.IsNaN(costMs)) return FrameRoom.Unknown;
            if (costMs > TightLimitMs) return FrameRoom.Short;
            return costMs <= SystemRequirements.BudgetMs ? FrameRoom.Plenty : FrameRoom.Tight;
        }

        public static string RoomText(FrameRoom room)
        {
            switch (room)
            {
                case FrameRoom.Plenty: return "60 fps でも余裕があります";
                case FrameRoom.Tight: return "60 fps だとぎりぎりです";
                case FrameRoom.Short: return "60 fps には足りません";
                default: return "GPU の時間を測れませんでした";
            }
        }

        /// <summary>表の「60 fps のとき」の列の短い文です。</summary>
        public static string RoomShortText(FrameRoom room)
        {
            switch (room)
            {
                case FrameRoom.Plenty: return "余裕があります";
                case FrameRoom.Tight: return "ぎりぎりです";
                case FrameRoom.Short: return "足りません";
                default: return "測れませんでした";
            }
        }

        /// <summary>
        /// おすすめの画質です。「低」から順に上がり、余裕のある画質が続く間の一番高いものです。
        /// 途中に余裕の無い画質があれば、その上の画質は (測った値に余裕があっても) 選びません。測った差は小さく、
        /// 揺れで上の画質だけ速く出ることがあるので、「低」でぎりぎりなのに「中」をすすめることはしません。
        /// どれも余裕が無ければ「低」にします。測っていない画質は飛ばします。何も測っていないときと、
        /// GPU の時間をどの画質でも測れなかったときは null です。
        /// </summary>
        public static string Recommend(IList<LevelResult> results)
        {
            if (results is null || results.Count == 0) return null;
            string best = null;
            bool measured = false;
            bool blocked = false;
            foreach (string quality in Qualities)
            {
                LevelResult result = Find(results, quality);
                if (result is null || result.Room == FrameRoom.Unknown) continue;
                measured = true;
                if (result.Room != FrameRoom.Plenty) blocked = true;
                else if (!blocked) best = quality;
            }
            if (!measured) return null;
            return best ?? SystemRequirements.LowQuality;
        }

        /// <summary>1 フレームの長さ [ms] です (60 fps)。</summary>
        public static double FrameMs => 1000.0 / 60.0;

        /// <summary>
        /// 影を入れたときの fps の目安です。BVE が影のほかに 1 フレームの 3/4 (FrameMs - BudgetMs) を使う、
        /// 60 fps で動く場面を考えます。影の時間が BudgetMs までなら 60 です。測っていなければ NaN です。
        /// </summary>
        public static double ExpectedFps(double costMs)
        {
            if (double.IsNaN(costMs)) return double.NaN;
            double frame = FrameMs - SystemRequirements.BudgetMs + Math.Max(0, costMs);
            return Math.Min(60.0, 1000.0 / frame);
        }

        /// <summary>fps の目安の表示です (「60 fps」か「約 52 fps」)。測っていなければ「-」です。</summary>
        public static string FpsText(double costMs)
        {
            double fps = ExpectedFps(costMs);
            if (double.IsNaN(fps)) return "-";
            if (costMs <= SystemRequirements.BudgetMs) return "60 fps";
            // 余裕の無い画質は、切り捨てて 59 以下で出します (「ぎりぎり」の隣に 60 と出さないように)。
            return "約 " + Math.Min(59.0, Math.Floor(fps)).ToString("0", CultureInfo.InvariantCulture) + " fps";
        }

        /// <summary>おすすめの画質の表示です。決められないときは「分かりません」です。</summary>
        public static string RecommendLabel(IList<LevelResult> results)
        {
            string recommended = Recommend(results);
            return recommended is null ? "分かりません" : SystemRequirements.QualityLabel(recommended);
        }

        /// <summary>おすすめの画質の下に書く 1 文です。</summary>
        public static string RecommendNote(IList<LevelResult> results)
        {
            LevelResult low = Find(results, SystemRequirements.LowQuality);
            if (low is null) return string.Empty;
            switch (low.Room)
            {
                case FrameRoom.Plenty: return "画質は、BVE の一時停止の画面で変えられます。";
                case FrameRoom.Tight: return "画質「低」でも 60 fps だとぎりぎりです。重いときは Ctrl+S で影を切れます。";
                case FrameRoom.Short: return "この PC では、影を入れると 60 fps に足りません。重いときは Ctrl+S で影を切れます。";
                default: return "この PC の GPU では、描く時間を測れませんでした。CPU の時間は「くわしく」にあります。";
            }
        }

        /// <summary>測れなかったときの文です。わけの文が「測れませんでした」で終わっていても、重ねて書きません。</summary>
        public static string FailureText(string reason)
        {
            const string head = "測れませんでした。";
            string text = (reason ?? string.Empty).Trim();
            if (text.Length == 0) return head;
            return text.EndsWith(head, StringComparison.Ordinal) ? text : head + text;
        }

        /// <summary>
        /// GPU が 2 つある PC (ノート PC など) で、この道具と BVE が別の GPU で描くかもしれないときの注意です。無ければ null です。
        /// この道具は Direct3D 9 のアダプター 0 で描くので、BveTs.exe だけを速い GPU にしていると、遅いほうの GPU を測ってしまいます。
        /// </summary>
        public static string HybridNote(SpecVerdict verdict)
        {
            if (verdict is null || !verdict.Hybrid) return null;
            return "この PC には GPU が 2 つあります。BVE と同じ GPU で測るため、Windows の設定 (システム > ディスプレイ > グラフィック) で、"
                + "BveShadowBenchmark.exe を BveTs.exe と同じ GPU にしてから測ってください。";
        }

        /// <summary>
        /// 測った速さが、BveShadow の目安 (SystemRequirements) のどこにあたるかです。画質「低」が目安の時間 (BudgetMs) に収まれば最低限、
        /// 既定の画質「中」も収まれば推奨です。「低」を測っていなければ Unknown です。
        /// </summary>
        public static SpecTier MeasuredTier(IList<LevelResult> results)
        {
            LevelResult low = Find(results, SystemRequirements.LowQuality);
            if (low is null || double.IsNaN(low.CostMs)) return SpecTier.Unknown;
            if (low.CostMs > SystemRequirements.BudgetMs) return SpecTier.BelowMinimum;
            LevelResult medium = Find(results, SystemRequirements.DefaultQuality);
            return medium != null && medium.CostMs <= SystemRequirements.BudgetMs ? SpecTier.Recommended : SpecTier.Minimum;
        }

        public static string MeasuredTierText(SpecTier tier)
        {
            switch (tier)
            {
                case SpecTier.Recommended: return "推奨を満たします";
                case SpecTier.Minimum: return "最低限を満たします (推奨には届きません)";
                case SpecTier.BelowMinimum: return "最低限に届きません";
                default: return "判定できません";
            }
        }

        public static LevelResult Find(IList<LevelResult> results, string quality)
        {
            if (results is null) return null;
            foreach (LevelResult result in results)
                if (result != null && string.Equals(result.Quality, quality, StringComparison.OrdinalIgnoreCase)) return result;
            return null;
        }

        /// <summary>時間の表示です (0.1 ms 刻み)。</summary>
        public static string Ms(double ms)
            => double.IsNaN(ms) ? "-" : ms.ToString("0.0", CultureInfo.InvariantCulture) + " ms";

        /// <summary>くわしい表示の時間です (0.01 ms 刻み、単位なし)。</summary>
        private static string Ms2(double ms)
            => double.IsNaN(ms) ? "-" : ms.ToString("0.00", CultureInfo.InvariantCulture);

        /// <summary>
        /// 人に見せるための 1 行です。PC の様子 (SystemRequirements.SpecLine) のあとに、測った結果 (あれば) と道具の版を付けます。
        /// </summary>
        public static string CopyLine(PcSpecs specs, IList<LevelResult> results, int width, int height, string version)
        {
            var text = new StringBuilder(SystemRequirements.SpecLine(specs));
            if (results != null && results.Count > 0)
            {
                text.Append(" / 測定 ").Append(width.ToString(CultureInfo.InvariantCulture)).Append('×').Append(height.ToString(CultureInfo.InvariantCulture)).Append(": ");
                bool first = true;
                foreach (string quality in Qualities)
                {
                    LevelResult result = Find(results, quality);
                    if (result is null) continue;
                    if (!first) text.Append("、");
                    first = false;
                    text.Append(SystemRequirements.QualityLabel(quality)).Append(' ').Append(Ms(result.CostMs));
                }
                text.Append("、おすすめ「").Append(RecommendLabel(results)).Append("」");
            }
            text.Append(" / BveShadowBenchmark ").Append(string.IsNullOrWhiteSpace(version) ? "?" : version.Trim());
            return text.ToString();
        }

        /// <summary>くわしい結果の文です (「くわしく」と「結果を保存」で使います)。</summary>
        public static string Details(PcSpecs specs, SpecVerdict verdict, IList<LevelResult> results, int width, int height, string version, double seconds)
        {
            var text = new StringBuilder();
            string nl = Environment.NewLine;
            text.Append("BveShadowBenchmark ").Append(version).Append(nl);
            text.Append("PC: ").Append(SystemRequirements.SpecLine(specs)).Append(nl);
            text.Append("GPU などからの判定: ").Append(SystemRequirements.TierText(verdict)).Append(nl);
            string hybrid = HybridNote(verdict);
            if (hybrid != null) text.Append(hybrid).Append(nl);
            if (results != null && results.Count > 0)
            {
                text.Append(nl);
                text.Append("測った大きさ: ").Append(width.ToString(CultureInfo.InvariantCulture)).Append('×').Append(height.ToString(CultureInfo.InvariantCulture));
                if (seconds > 0) text.Append("、かかった時間 ").Append(seconds.ToString("0", CultureInfo.InvariantCulture)).Append(" 秒");
                text.Append(nl);
                text.Append("目安: 60 fps の 1 フレーム (16.7 ms) のうち、影に ").Append(Ms(SystemRequirements.BudgetMs))
                    .Append(" までなら余裕あり、").Append(Ms(TightLimitMs)).Append(" までならぎりぎり").Append(nl);
                text.Append("fps の目安: BVE が影のほかに ").Append(Ms(FrameMs - SystemRequirements.BudgetMs))
                    .Append(" を使って 60 fps で動く場面に、影の時間を足したときの fps").Append(nl);
                text.Append("fps の目安 (画質ごと): ");
                bool firstFps = true;
                foreach (string quality in Qualities)
                {
                    LevelResult result = Find(results, quality);
                    if (result is null) continue;
                    if (!firstFps) text.Append("、");
                    firstFps = false;
                    text.Append(SystemRequirements.QualityLabel(quality)).Append(' ').Append(FpsText(result.CostMs));
                }
                text.Append(nl);
                text.Append("測った速さの判定: ").Append(MeasuredTierText(MeasuredTier(results))).Append(nl);
                text.Append("おすすめの画質: ").Append(RecommendLabel(results)).Append(nl);
                if (Recommend(results) is null) text.Append("GPU の時間: 測れませんでした (ドライバーが Direct3D 9 の時刻の問い合わせを使えません)").Append(nl);
                text.Append(nl);
                text.Append("BveShadow の時間 [ms] (95% は 95 パーセンタイル)").Append(nl);
                text.Append("画質   昼/夜  GPU 平均  GPU 95%  CPU 平均  CPU 95%  フレーム数").Append(nl);
                foreach (string quality in Qualities)
                {
                    LevelResult result = Find(results, quality);
                    if (result is null) continue;
                    AppendRun(text, quality, "昼", result.Day, nl);
                    AppendRun(text, quality, "夜", result.Night, nl);
                }
            }
            return text.ToString();
        }

        private static void AppendRun(StringBuilder text, string quality, string light, LightRun run, string nl)
        {
            if (run is null) return;
            text.Append(SystemRequirements.QualityLabel(quality).PadRight(4, '　')).Append("  ").Append(light).Append("   ")
                .Append(Ms2(run.GpuMeanMs).PadLeft(8)).Append(Ms2(run.GpuP95Ms).PadLeft(9))
                .Append(Ms2(run.CpuMeanMs).PadLeft(10)).Append(Ms2(run.CpuP95Ms).PadLeft(9))
                .Append(run.Frames.ToString(CultureInfo.InvariantCulture).PadLeft(9)).Append(nl);
        }

        /// <summary>95 パーセンタイルです (ShadowBench と同じ取り方: 小さい順に並べて、件数 × 0.95 の切り上げ番目)。values は並べ替えます。</summary>
        public static double Percentile(double[] values, int count, double p)
        {
            if (values is null || count <= 0) return double.NaN;
            Array.Sort(values, 0, count);
            int index = Math.Min(count - 1, Math.Max(0, (int)Math.Ceiling(count * p) - 1));
            return values[index];
        }

        public static double Mean(double[] values, int count)
        {
            if (values is null || count <= 0) return double.NaN;
            double sum = 0;
            for (int i = 0; i < count; i++) sum += values[i];
            return sum / count;
        }

        /// <summary>測る大きさです。画面が 1920×1080 より大きければ 1920×1080 にします。</summary>
        public static void MeasureSize(int screenWidth, int screenHeight, out int width, out int height)
        {
            if (screenWidth <= 0 || screenHeight <= 0 || (long)screenWidth * screenHeight > 1920L * 1080)
            {
                width = 1920;
                height = 1080;
                return;
            }
            width = screenWidth;
            height = screenHeight;
        }

        /// <summary>残りの時間の表示です。</summary>
        public static string SecondsLeftText(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 0) return string.Empty;
            if (seconds < 10) return "あと少し";
            int rounded = (int)(Math.Ceiling(seconds / 5.0) * 5);
            return "あと約 " + rounded.ToString(CultureInfo.InvariantCulture) + " 秒";
        }
    }
}
