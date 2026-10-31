using System;
using System.Collections.Generic;
using System.Globalization;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>HidePanel が当たったものの 1 つです。Section はパネルファイルの節 (分からなければ null)、Element は実行時の部品の番号 (無ければ -1) です。</summary>
    public struct HidePanelHit
    {
        public HidePanelHit(PanelSection section, int element)
        {
            Section = section;
            Element = element;
        }

        public PanelSection Section;
        public int Element;
    }

    /// <summary>HidePanel 1 つを、このパネルに当てた結果です (ログと診断のため)。</summary>
    public sealed class HidePanelResult
    {
        public HidePanelPlan Plan;

        /// <summary>隠す部品に入れたかどうかです。偽なら Reason に理由があります。</summary>
        public bool Used;

        /// <summary>使わなかった理由です (使ったときは null)。</summary>
        public string Reason;

        /// <summary>Subject だけの指定なので、自動で Coverage = 25 を足したかどうかです。</summary>
        public bool AutoCoverage;

        /// <summary>使った Coverage の下限 [%] です。無ければ null です。</summary>
        public double? Coverage;

        /// <summary>
        /// 隠す節と部品です (Used のときだけ)。部品の一覧を渡さなかったとき (BVE の外の道具) は、節だけで Element は -1 です。
        /// </summary>
        public readonly List<HidePanelHit> Hits = new List<HidePanelHit>();

        /// <summary>自動の Coverage で残したもの (同じ Subject の表示灯など) です。</summary>
        public readonly List<HidePanelHit> Narrowed = new List<HidePanelHit>();

        /// <summary>どの灯の代わりかです。Replaces = "Lamp の名前" は、その灯の種類 (Headlight・Marker・Tail) に直してあります。</summary>
        public ReplacesKind Follows;

        /// <summary>入れた HidePanelTable.Groups の番号です。入れていなければ -1 です。</summary>
        public int Group = -1;

        public override string ToString() => $"{Plan?.Name}: {(Used ? Hits.Count + " 個" : Reason)}";
    }

    /// <summary>隠す部品の組の 1 つです。Replaces (灯の種類か Always) とプリセットかどうかで分けます。</summary>
    public sealed class HideGroup
    {
        /// <summary>Headlight・Marker・Tail・Always のどれかです (Lamp は灯の種類に直してあります)。</summary>
        public ReplacesKind Replaces;

        /// <summary>同梱のプリセット (V0) の HidePanel の組かどうかです。VehiclePanelHide = auto のときだけ使います。</summary>
        public bool FromPreset;

        /// <summary>マスクのビット (1 &lt;&lt; 番号) です。</summary>
        public int Bit;

        /// <summary>部品の番号 (PanelElementInfo の一覧の添字。小さい順、重なり無し) です。</summary>
        public int[] Elements = new int[0];

        /// <summary>この組に入れた HidePanel の名前です (ログのため)。</summary>
        public string[] Names = new string[0];

        public override string ToString() => $"{Replaces}{(FromPreset ? " (プリセット)" : string.Empty)}: {Elements.Length} 個";
    }

    /// <summary>
    /// 隠す部品の表です (車両の仕様 8.6)。組 (Replaces とプリセットかどうか) ごとの部品の番号と、組の組み合わせごとの和集合を、作るときに全部求めておきます
    /// (組は多くて 8 個なので、組み合わせは多くて 256 個)。毎フレームは MaskFor と IndicesFor で引くだけで、確保しません。
    /// シナリオを開いたときに 1 回作り、そのあとは書き換えません。
    /// </summary>
    public sealed class HidePanelTable
    {
        private static readonly int[] None = new int[0];
        private readonly int[][] Unions;

        /// <summary>隠すものが無い表です。</summary>
        public static readonly HidePanelTable Empty = new HidePanelTable(new HideGroup[0], new HidePanelResult[0], 0);

        internal HidePanelTable(HideGroup[] groups, HidePanelResult[] results, int totalElements)
        {
            Groups = groups;
            Results = results;
            TotalElements = totalElements;
            AllMask = (1 << groups.Length) - 1;
            Unions = new int[AllMask + 1][];
            Unions[0] = None;
            for (int mask = 1; mask <= AllMask; mask++)
            {
                var set = new SortedSet<int>();
                for (int g = 0; g < groups.Length; g++)
                    if ((mask & groups[g].Bit) != 0) set.UnionWith(groups[g].Elements);
                var union = new int[set.Count];
                set.CopyTo(union);
                Unions[mask] = union;
            }
        }

        /// <summary>組です (ビットの順)。</summary>
        public HideGroup[] Groups { get; }

        /// <summary>HidePanel ごとの結果です (計画の順)。</summary>
        public HidePanelResult[] Results { get; }

        /// <summary>25% の上限に使った部品の数です。</summary>
        public int TotalElements { get; }

        /// <summary>すべての組のビットです。</summary>
        public int AllMask { get; }

        /// <summary>隠す部品が 1 つも無いかどうかです。</summary>
        public bool IsEmpty => Groups.Length == 0;

        /// <summary>
        /// 今の状態で隠してよい組のマスクです (車両の仕様 8.6)。headlight は前照灯を BveShadow が描く設定か、marker・tail は急行灯・標識灯・尾灯を描く設定か、
        /// always は BveShadow が効いているかです (IsActive・車両の指定・VehiclePanelHide が off でないことは、呼ぶ側が先に調べます)。
        /// presets は VehiclePanelHide = auto (プリセットの HidePanel も使う) かどうかです。確保しません。
        /// </summary>
        public int MaskFor(bool headlight, bool marker, bool tail, bool always, bool presets)
        {
            int mask = 0;
            for (int g = 0; g < Groups.Length; g++)
            {
                HideGroup group = Groups[g];
                if (group.FromPreset && !presets) continue;
                bool on;
                switch (group.Replaces)
                {
                    case ReplacesKind.Headlight: on = headlight; break;
                    case ReplacesKind.Marker: on = marker; break;
                    case ReplacesKind.Tail: on = tail; break;
                    default: on = always; break;
                }
                if (on) mask |= group.Bit;
            }
            return mask;
        }

        /// <summary>マスクの組の和集合 (部品の番号、小さい順) です。前もって作った配列を返すだけで、確保しません。書き換えないでください。</summary>
        public int[] IndicesFor(int mask) => Unions[mask & AllMask];
    }

    /// <summary>
    /// HidePanel の選び方をパネルに当て、隠す部品を決めます (車両の仕様 5.9・8.5)。
    /// <list type="bullet">
    /// <item>違う欄は「かつ」、同じ欄の値は「または」です。Element は 1 から ([This] は数えない)、Line はその行を含む節です。Image は昼か夜の画像のどちらかに当たればよいです。</item>
    /// <item>Subject だけ (と Kind・Panel) で選んだ指定は、自動で Coverage = 25 を足します (同じ Subject の表示灯を残すため)。Coverage = 0 と書けば絞りません。</item>
    /// <item>守り: [This] と Subject = true の部品は隠しません。Needle と DigitalGauge は Element か Line で選んだときだけです。
    /// 1 つの HidePanel で隠せるのは 8 個まで、かつ部品の数の 25% までで、超えたらその HidePanel を使いません。
    /// Element・Line で指した節が Subject・Image・Kind と食い違えば、隠さずに警告します (パネルが直されて行がずれたときに、別の部品を消さないため)。</item>
    /// </list>
    /// 画像の大きさは、Coverage を使う指定の候補だけ読みます。シナリオを開いたときにだけ使います。
    /// </summary>
    public static class HidePanelResolver
    {
        /// <summary>1 つの HidePanel で隠せる部品の上限です。</summary>
        public const int MaxPerRule = 8;

        /// <summary>Subject だけの指定に足す Coverage [%] です。</summary>
        public const double AutoCoverage = 25;

        /// <summary>
        /// 計画の HidePanel をパネルに当てます。file はパネルファイル (読めなければ null)、elements は実行時の部品 (BVE の外では null) です。
        /// sizeOf は画像の大きさの求め方で、null なら ImageHeader で読みます (同じ画像は 1 回だけ)。
        /// </summary>
        public static HidePanelTable Resolve(VehicleLightPlan plan, PanelFile file, IReadOnlyList<PanelElementInfo> elements, Func<string, ImageSize> sizeOf, ProfileDiagnostics diag)
        {
            if (plan is null) return HidePanelTable.Empty;
            return Resolve(plan.HidePanels, plan.Lamps, file?.Path, file, elements, null, sizeOf, diag);
        }

        /// <summary>
        /// HidePanel をパネルに当てます。panelPath は Panel 欄と比べるパネルファイルのパス (null なら file の Path)、
        /// match は突き合わせの結果 (null なら ここで突き合わせます) です。
        /// </summary>
        public static HidePanelTable Resolve(IReadOnlyList<HidePanelPlan> hides, IReadOnlyList<LampPlan> lamps, string panelPath, PanelFile file,
            IReadOnlyList<PanelElementInfo> elements, PanelMatch match, Func<string, ImageSize> sizeOf, ProfileDiagnostics diag)
        {
            if (hides is null || hides.Count == 0) return HidePanelTable.Empty;
            if (sizeOf is null) sizeOf = new ImageHeader.Cache().SizeOf;
            if (diag is null) diag = new ProfileDiagnostics();
            if (match is null && file != null && elements != null) match = PanelElementMatcher.Match(file, elements);
            return new Run(hides, lamps ?? new LampPlan[0], panelPath ?? file?.Path, file, elements, match, sizeOf, diag).Execute();
        }

        /// <summary>
        /// 節 (か、節と結べない部品) の 1 コマが [This] の範囲に占める割合 [%] です。昼と夜の画像の大きい方で測ります。
        /// DigitalNumber の 1 コマは幅 × Interval、Needle は Origin (書かなければ画像の中心) を Location に合わせた画像、DigitalGauge は Radius の正方形です。
        /// 画像の大きさが分からなければ、結んだ部品の ImageRectangle の大きさを使います。それも無いか、[This] の範囲が分からなければ NaN です。
        /// </summary>
        public static double CoverageOf(PanelSection section, PanelElementInfo element, PanelFile file, Func<string, ImageSize> sizeOf)
        {
            if (sizeOf is null) sizeOf = new ImageHeader.Cache().SizeOf;
            if (!TryThisArea(file, sizeOf, out Box area)) return double.NaN;
            double best = double.NaN;
            if (section != null)
            {
                if (section.Kind == PanelSectionKind.DigitalGauge && section.Radius > 0)
                {
                    double r = section.Radius;
                    best = Share(new Box(section.X - r, section.Y - r, 2 * r, 2 * r), area);
                }
                best = Max(best, ImageShare(section, section.DaytimeImagePath, area, sizeOf));
                best = Max(best, ImageShare(section, section.NighttimeImagePath, area, sizeOf));
            }
            if (double.IsNaN(best) && element != null && element.Width > 0 && element.Height > 0)
            {
                double x = element.HasLocation ? element.X : section?.X ?? 0;
                double y = element.HasLocation ? element.Y : section?.Y ?? 0;
                best = Share(new Box(x, y, element.Width, element.Height), area);
            }
            return best;
        }

        // ---- 面積 -------------------------------------------------------------

        private struct Box
        {
            public Box(double x, double y, double width, double height)
            {
                X = x;
                Y = y;
                Width = width;
                Height = height;
            }

            public double X, Y, Width, Height;
        }

        private static double Max(double a, double b) => double.IsNaN(a) ? b : double.IsNaN(b) ? a : Math.Max(a, b);

        private static double ImageShare(PanelSection section, string path, Box area, Func<string, ImageSize> sizeOf)
        {
            if (string.IsNullOrWhiteSpace(path)) return double.NaN;
            ImageSize size = sizeOf(path);
            if (!size.IsKnown) return double.NaN;
            double width = size.Width, height = size.Height;
            double x = section.X, y = section.Y;
            switch (section.Kind)
            {
                case PanelSectionKind.DigitalNumber:
                    if (section.Interval > 0) height = Math.Min(height, section.Interval);
                    break;
                case PanelSectionKind.Needle:
                    x -= section.HasOrigin ? section.OriginX : width / 2;
                    y -= section.HasOrigin ? section.OriginY : height / 2;
                    break;
            }
            return Share(new Box(x, y, width, height), area);
        }

        private static double Share(Box frame, Box area)
        {
            double w = Math.Min(frame.X + frame.Width, area.X + area.Width) - Math.Max(frame.X, area.X);
            double h = Math.Min(frame.Y + frame.Height, area.Y + area.Height) - Math.Max(frame.Y, area.Y);
            if (w <= 0 || h <= 0) return 0;
            return 100.0 * w * h / (area.Width * area.Height);
        }

        /// <summary>
        /// [This] の範囲です: Left・Top・Right・Bottom、無ければ [This] の背景の絵の大きさ、それも無ければ Subject = true の PilotLamp のうち
        /// いちばん大きい絵 (京急600 のように運転台の絵を部品で出すパネル) です。
        /// </summary>
        private static bool TryThisArea(PanelFile file, Func<string, ImageSize> sizeOf, out Box area)
        {
            area = default(Box);
            if (file is null) return false;
            if (file.HasThisRect)
            {
                area = new Box(file.Left.Value, file.Top.Value, file.Right.Value - file.Left.Value, file.Bottom.Value - file.Top.Value);
                return true;
            }
            if (file.This != null)
            {
                ImageSize size = sizeOf(file.This.DaytimeImagePath ?? file.This.NighttimeImagePath);
                if (size.IsKnown)
                {
                    area = new Box(0, 0, size.Width, size.Height);
                    return true;
                }
            }
            double best = 0;
            foreach (PanelSection section in file.Elements)
            {
                if (section.Kind != PanelSectionKind.PilotLamp || !section.IsAlwaysOn) continue;
                ImageSize size = sizeOf(section.DaytimeImagePath ?? section.NighttimeImagePath);
                if (!size.IsKnown || (double)size.Width * size.Height <= best) continue;
                best = (double)size.Width * size.Height;
                area = new Box(section.X, section.Y, size.Width, size.Height);
            }
            return best > 0;
        }

        // ---- 当てる ---------------------------------------------------------------

        private struct Candidate
        {
            public PanelSection Section;
            public int Element;
            public PanelElementInfo Info;
        }

        private sealed class Run
        {
            private readonly IReadOnlyList<HidePanelPlan> Hides;
            private readonly IReadOnlyList<LampPlan> Lamps;
            private readonly string PanelPath;
            private readonly PanelFile File;
            private readonly IReadOnlyList<PanelElementInfo> Elements;
            private readonly Func<string, ImageSize> SizeOf;
            private readonly ProfileDiagnostics Diag;
            private readonly List<Candidate> Candidates = new List<Candidate>();
            private readonly int Total;

            public Run(IReadOnlyList<HidePanelPlan> hides, IReadOnlyList<LampPlan> lamps, string panelPath, PanelFile file,
                IReadOnlyList<PanelElementInfo> elements, PanelMatch match, Func<string, ImageSize> sizeOf, ProfileDiagnostics diag)
            {
                Hides = hides;
                Lamps = lamps;
                PanelPath = panelPath;
                File = file;
                Elements = elements;
                SizeOf = sizeOf;
                Diag = diag;

                // 候補: 部品になる節 (結んだ部品があればそれも) と、どの節とも結べなかった部品です。[This] と結んだ部品は候補にしません。
                if (file != null)
                    foreach (PanelSection section in file.Elements)
                    {
                        if (!section.CreatesElement) continue;
                        int element = match?.ElementOf(section) ?? -1;
                        Candidates.Add(new Candidate { Section = section, Element = element, Info = element >= 0 ? elements[element] : null });
                    }
                int thisElements = 0;
                if (elements != null)
                    for (int i = 0; i < elements.Count; i++)
                    {
                        PanelSection section = match?.SectionOf(i);
                        if (section != null)
                        {
                            if (section.Kind == PanelSectionKind.This) thisElements++;
                            continue;
                        }
                        if (elements[i] != null) Candidates.Add(new Candidate { Section = null, Element = i, Info = elements[i] });
                    }

                // 25% の上限に使う部品の数です。部品の一覧があればその数 ([This] の背景を除く)、無ければ部品になる節の数です。
                Total = elements != null ? elements.Count - thisElements : file?.ElementSectionCount ?? 0;
            }

            public HidePanelTable Execute()
            {
                var results = new HidePanelResult[Hides.Count];
                var groups = new List<HideGroup>();
                var groupElements = new List<SortedSet<int>>();
                var groupNames = new List<List<string>>();
                for (int i = 0; i < Hides.Count; i++)
                {
                    HidePanelResult result = Evaluate(Hides[i]);
                    results[i] = result;
                    if (!result.Used) continue;

                    var indices = new SortedSet<int>();
                    foreach (HidePanelHit hit in result.Hits) if (hit.Element >= 0) indices.Add(hit.Element);
                    if (indices.Count == 0) continue;

                    bool preset = result.Plan.Layer == VehicleLayer.V0Preset;
                    int g = 0;
                    while (g < groups.Count && !(groups[g].Replaces == result.Follows && groups[g].FromPreset == preset)) g++;
                    if (g == groups.Count)
                    {
                        groups.Add(new HideGroup { Replaces = result.Follows, FromPreset = preset, Bit = 1 << g });
                        groupElements.Add(new SortedSet<int>());
                        groupNames.Add(new List<string>());
                    }
                    groupElements[g].UnionWith(indices);
                    groupNames[g].Add(result.Plan.Name);
                    result.Group = g;
                }
                for (int g = 0; g < groups.Count; g++)
                {
                    var elements = new int[groupElements[g].Count];
                    groupElements[g].CopyTo(elements);
                    groups[g].Elements = elements;
                    groups[g].Names = groupNames[g].ToArray();
                }
                return new HidePanelTable(groups.ToArray(), results, Total);
            }

            // ---- 知らせ -------------------------------------------------------

            /// <summary>プリセット (V0) は利用者が書いたものではないので、警告ではなく情報にします。</summary>
            private void Warn(HidePanelPlan hide, string text)
            {
                if (hide.Layer == VehicleLayer.V0Preset) Diag.Info(hide.File, hide.Line, 0, text);
                else Diag.Warning(hide.File, hide.Line, 0, text);
            }

            private void Info(HidePanelPlan hide, string text) => Diag.Info(hide.File, hide.Line, 0, text);

            private static string Display(HidePanelPlan hide) => $"HidePanel「{hide.Name}」";

            private static string Label(Candidate c)
                => c.Section != null ? $"Element {c.Section.Element} ({c.Section.Describe()})" : $"部品 ({c.Info.Describe()})";

            private static string Number(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

            // ---- 1 つの HidePanel ---------------------------------------------------

            private HidePanelResult Evaluate(HidePanelPlan hide)
            {
                var result = new HidePanelResult { Plan = hide };
                string display = Display(hide);

                if (hide.Panels.Length > 0 && !PathPattern.MatchAnySuffix(hide.Panels, PanelPath))
                    return Skip(result, $"{display}の Panel がこのパネル ({PanelSection.FileNameOf(PanelPath) ?? "不明"}) に当たらないので、使いません。", false);

                if (!TryFollows(hide, out ReplacesKind follows, out string lampProblem))
                    return Skip(result, lampProblem, true);
                result.Follows = follows;

                bool explicitPick = hide.Elements.Length > 0 || hide.Lines.Length > 0;
                if (explicitPick && File is null)
                    return Skip(result, $"{display}は Element・Line で選んでいますが、パネルファイルを読めなかったので使いません。", true);

                bool subjectOnly = hide.Subjects.Length > 0 && !explicitPick && hide.Images.Length == 0 && !hide.Coverage.HasValue;
                double? coverage = hide.Coverage ?? (subjectOnly ? AutoCoverage : (double?)null);
                result.AutoCoverage = subjectOnly;
                result.Coverage = coverage;

                if (explicitPick) CheckExplicit(hide);

                var subjects = ParseSubjects(hide.Subjects);
                var hits = new List<HidePanelHit>();
                // 守りで外したもの (明示していない選び方で当たったもの) は、種類ごとに 1 行にまとめて知らせます。
                var alwaysOn = new List<string>();
                var gauges = new List<string>();
                var unbound = new List<string>();
                foreach (Candidate c in Candidates)
                {
                    if (hide.Elements.Length > 0 && (c.Section is null || !InRanges(hide.Elements, c.Section.Element))) continue;
                    if (hide.Lines.Length > 0 && (c.Section is null || !OverlapsLines(hide.Lines, c.Section))) continue;

                    if (hide.Subjects.Length > 0 && !SubjectMatches(subjects, c))
                    {
                        if (explicitPick)
                            Warn(hide, $"{display}が指す {Label(c)} は Subject が {c.Section.Subject ?? "なし"} で、Subject = {string.Join(", ", hide.Subjects)} と食い違います。"
                                + "パネルが直されて行や番号がずれたかもしれないので、隠しません。");
                        continue;
                    }
                    if (hide.Images.Length > 0 && !ImageMatches(hide.Images, c))
                    {
                        if (explicitPick)
                            Warn(hide, $"{display}が指す {Label(c)} は、画像が Image = {string.Join(", ", hide.Images)} に当たりません。"
                                + "パネルが直されて行や番号がずれたかもしれないので、隠しません。");
                        continue;
                    }
                    PanelElementKind? kind = c.Section?.ElementKind ?? c.Info?.Kind;
                    if (hide.Kinds.Length > 0 && !(kind.HasValue && Array.IndexOf(hide.Kinds, kind.Value) >= 0))
                    {
                        if (explicitPick)
                            Warn(hide, $"{display}が指す {Label(c)} は種類が {kind?.ToString() ?? "不明"} で、Kind = {string.Join(", ", hide.Kinds)} と食い違います。隠しません。");
                        continue;
                    }

                    // 守り: Subject = true の部品 (運転台の絵など) は隠しません。
                    if (IsAlwaysOn(c))
                    {
                        if (explicitPick) Warn(hide, $"{display}が指す {Label(c)} は Subject = true (運転台の絵など、いつも出す部品) なので、隠しません。");
                        else alwaysOn.Add(Label(c));
                        continue;
                    }
                    // 守り: Needle と DigitalGauge は Element か Line で選んだときだけ隠します。
                    if ((kind == PanelElementKind.Needle || kind == PanelElementKind.DigitalGauge) && !explicitPick)
                    {
                        gauges.Add(Label(c));
                        continue;
                    }
                    // 守り: パネルファイルの節と結べない部品は、Subject = true かどうか分からないので、atsN のものだけを使います。
                    if (c.Section is null && !c.Info.IsAts)
                    {
                        unbound.Add(Label(c));
                        continue;
                    }

                    if (coverage.HasValue && coverage.Value > 0)
                    {
                        double share = CoverageOf(c.Section, c.Info, File, SizeOf);
                        if (double.IsNaN(share) || share + 1e-9 < coverage.Value)
                        {
                            if (subjectOnly) result.Narrowed.Add(new HidePanelHit(c.Section, c.Element));
                            else if (explicitPick)
                                Info(hide, double.IsNaN(share)
                                    ? $"{display}が指す {Label(c)} は、画像の大きさか [This] の範囲が分からず Coverage を測れないので、隠しません。"
                                    : $"{display}が指す {Label(c)} は画面の {Number(share)}% を覆い、Coverage = {Number(coverage.Value)} より小さいので、隠しません。");
                            continue;
                        }
                    }

                    // 部品の一覧があるのに結べなかった節は、隠しようがありません (画像が無くて BVE が部品を作らなかったなど)。
                    if (Elements != null && c.Element < 0)
                    {
                        Warn(hide, $"{display}が当たった {Label(c)} に結び付く BVE の部品が見つかりません (画像が無いなど)。この節は隠せません。");
                        continue;
                    }
                    hits.Add(new HidePanelHit(c.Section, c.Element));
                }

                if (alwaysOn.Count > 0)
                    Info(hide, $"{display}が当たった {string.Join("、", alwaysOn)} は Subject = true (運転台の絵など、いつも出す部品) なので、隠しません。");
                if (gauges.Count > 0)
                    Info(hide, $"{display}が当たった {string.Join("、", gauges)} は Needle か DigitalGauge です。Needle と DigitalGauge は Element か Line で選んだときだけ隠します。");
                if (unbound.Count > 0)
                    Info(hide, $"{display}が当たった {string.Join("、", unbound)} は、パネルファイルの節と結び付かず、Subject = true かどうか分からないので隠しません。");

                if (hits.Count == 0)
                {
                    string why = subjectOnly && result.Narrowed.Count > 0
                        ? $" (Subject だけの指定なので画面の {Number(AutoCoverage)}% 以上を覆う絵だけに絞り、{NameList(result.Narrowed)} は残しました。絞らないなら Coverage = 0; と書きます)"
                        : string.Empty;
                    return Skip(result, $"{display}はこのパネルのどの部品にも当たりません{why}。", true);
                }

                // 守り: 1 つの HidePanel で隠せるのは 8 個まで、かつ部品の数の 25% までです。
                // 部品の少ないパネルでも 1 個は隠せるようにします (25% の切り捨てで 0 個になると、明示した指定まで使えなくなるため)。
                if (hits.Count > MaxPerRule || (hits.Count > 1 && hits.Count * 4 > Total))
                {
                    var list = new List<string>();
                    foreach (HidePanelHit hit in hits) list.Add(HitName(hit));
                    return Skip(result, $"{display}は {hits.Count} 個の部品に当たりました。1 つの HidePanel で隠せるのは {MaxPerRule} 個まで、かつ部品の数 ({Total} 個) の 25% までなので、"
                        + $"この HidePanel を使いません。当たった部品: {string.Join("、", list)}", true);
                }

                if (subjectOnly)
                {
                    string kept = result.Narrowed.Count == 0 ? string.Empty : $"{NameList(result.Narrowed)} は残しました。";
                    Info(hide, $"{display}は Subject だけで選んでいるので、画面の {Number(AutoCoverage)}% 以上を覆う絵だけに絞りました ({hits.Count} 個)。{kept}");
                }
                result.Hits.AddRange(hits);
                result.Used = true;
                return result;
            }

            private HidePanelResult Skip(HidePanelResult result, string reason, bool warn)
            {
                result.Used = false;
                result.Reason = reason;
                if (warn) Warn(result.Plan, reason);
                else Info(result.Plan, reason);
                return result;
            }

            /// <summary>
            /// Replaces を、隠す条件の種類 (Headlight・Marker・Tail・Always) に直します。名前で選んだ灯は、その灯の種類に従います。
            /// 代わりになる灯がこの車両に無ければ (前照灯をすべて Active = no で止めた、急行灯を書いていないなど)、使いません。
            /// BveShadow が何も描かないのに、車両の光の絵だけが消えてしまうためです。
            /// </summary>
            private bool TryFollows(HidePanelPlan hide, out ReplacesKind follows, out string problem)
            {
                follows = hide.Replaces;
                problem = null;
                if (hide.Replaces == ReplacesKind.Always) return true;
                if (hide.Replaces == ReplacesKind.Lamp)
                {
                    foreach (LampPlan lamp in Lamps)
                        if (string.Equals(lamp.Name, hide.ReplacesLamp, StringComparison.OrdinalIgnoreCase))
                        {
                            follows = lamp.Type == LampType.Headlight ? ReplacesKind.Headlight : lamp.Type == LampType.Marker ? ReplacesKind.Marker : ReplacesKind.Tail;
                            return true;
                        }
                    problem = $"{Display(hide)}の Replaces「{hide.ReplacesLamp}」という Lamp がありません。この HidePanel を使いません。";
                    return false;
                }
                LampType type = hide.Replaces == ReplacesKind.Headlight ? LampType.Headlight : hide.Replaces == ReplacesKind.Marker ? LampType.Marker : LampType.Tail;
                foreach (LampPlan lamp in Lamps)
                    if (lamp.Type == type) return true;
                problem = $"{Display(hide)}は Replaces = {hide.Replaces} ですが、この車両には Type = {type} の Lamp がありません (Active = no で止めた灯は数えません)。"
                    + "BveShadow が代わりの光を描かないので、この HidePanel を使いません。";
                return false;
            }

            /// <summary>Element・Line で指した番号と行が、パネルファイルにあるかを確かめます (無い番号と、部品にならない節は警告します)。</summary>
            private void CheckExplicit(HidePanelPlan hide)
            {
                string display = Display(hide);
                foreach (IntRange range in hide.Elements)
                {
                    if (range.To <= File.Elements.Count) continue;
                    var missing = new IntRange(Math.Max(range.From, File.Elements.Count + 1), range.To);
                    Warn(hide, $"{display}の Element {missing} の節がありません (このパネルの節は [This] を除いて {File.Elements.Count} 個です)。");
                }
                foreach (IntRange range in hide.Lines)
                {
                    bool any = false;
                    foreach (PanelSection section in File.Sections) if (Overlaps(range, section)) any = true;
                    if (!any) Warn(hide, $"{display}の Line {range} を含む節がありません (行は 1 から、エディターの行番号と同じに数えます)。");
                }
                foreach (PanelSection section in File.Sections)
                {
                    if (hide.Elements.Length > 0 && !InRanges(hide.Elements, section.Element)) continue;
                    if (hide.Lines.Length > 0 && !OverlapsLines(hide.Lines, section)) continue;
                    if (hide.Elements.Length == 0 && hide.Lines.Length == 0) continue;
                    if (section.Kind == PanelSectionKind.This)
                        Warn(hide, $"{display}の Line が指す {section.Describe()} は [This] (運転台の範囲と背景) です。[This] は隠しません。");
                    else if (!section.CreatesElement)
                        Warn(hide, $"{display}が指す Element {section.Element} ({section.Describe()}) は、BVE6 では部品になりません。");
                }
            }

            // ---- 選び方 ---------------------------------------------------------

            private struct SubjectKey
            {
                public string Name;
                public int Index;
            }

            private static List<SubjectKey> ParseSubjects(string[] subjects)
            {
                var keys = new List<SubjectKey>();
                foreach (string subject in subjects)
                    if (PanelSubject.TryParse(subject, out string name, out int index)) keys.Add(new SubjectKey { Name = name, Index = index });
                return keys;
            }

            private static bool SubjectMatches(List<SubjectKey> keys, Candidate c)
            {
                foreach (SubjectKey key in keys)
                {
                    if (c.Section != null)
                    {
                        if (c.Section.SubjectName == key.Name && c.Section.SubjectIndex == key.Index) return true;
                    }
                    else if (c.Info.IsAts && key.Name == PanelSubject.AtsName && c.Info.SubjectIndex == key.Index)
                    {
                        return true;
                    }
                }
                return false;
            }

            private static bool ImageMatches(string[] patterns, Candidate c)
            {
                string day = c.Section != null ? c.Section.DaytimeImagePath : c.Info.DaytimeImagePath;
                string night = c.Section != null ? c.Section.NighttimeImagePath : c.Info.NighttimeImagePath;
                foreach (string pattern in patterns)
                    if (PathPattern.MatchSuffix(pattern, day) || PathPattern.MatchSuffix(pattern, night)) return true;
                return false;
            }

            private static bool IsAlwaysOn(Candidate c)
                => c.Section != null ? c.Section.IsAlwaysOn : c.Info.SubjectArray == PanelSubjectArray.AlwaysTrue;

            private static bool InRanges(IntRange[] ranges, int value)
            {
                foreach (IntRange range in ranges) if (range.Contains(value)) return true;
                return false;
            }

            private static bool OverlapsLines(IntRange[] ranges, PanelSection section)
            {
                foreach (IntRange range in ranges) if (Overlaps(range, section)) return true;
                return false;
            }

            private static bool Overlaps(IntRange range, PanelSection section) => range.From <= section.EndLine && range.To >= section.HeaderLine;

            private static string HitName(HidePanelHit hit)
            {
                if (hit.Section != null) return $"Element {hit.Section.Element} ({hit.Section.HeaderLine} 行目 {hit.Section.ImageName ?? hit.Section.Name})";
                return "部品 " + hit.Element;
            }

            private static string NameList(List<HidePanelHit> hits)
            {
                var names = new List<string>();
                foreach (HidePanelHit hit in hits)
                {
                    string name = hit.Section?.ImageName ?? HitName(hit);
                    if (!names.Contains(name)) names.Add(name);
                }
                return string.Join("・", names);
            }
        }
    }
}
