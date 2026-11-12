using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Sun;

namespace BveShadow.RouteProfileCheck
{
    /// <summary>確かめる 1 つのマップと、そのマップを読むシナリオです。</summary>
    internal sealed class MapJob
    {
        public string MapPath;
        public readonly List<ScenarioFile> Scenarios = new List<ScenarioFile>();
    }

    /// <summary>1 つのマップを確かめた結果です (最後の表と、駅の停止位置のずれに使います)。</summary>
    internal sealed class MapResult
    {
        public MapJob Job;
        public MapData Data;
        public List<RouteProfileFile> Files = new List<RouteProfileFile>();
        public List<ResolvedZone> Zones = new List<ResolvedZone>();
        public int Fatal, Warnings, Infos;

        /// <summary>このマップで Sun{} を解いた結果です。当たる Sun{} が無ければ null です。</summary>
        public SunSite Sun;
    }

    /// <summary>
    /// マップごとに、BveShadow がシナリオを開いたときと同じ順 (ファイルを探す → Target → 範囲の解決 → ストラクチャーの表) で路線の指定を解き、
    /// 結果と手がかりを書きます (仕様 13.3)。BVE の代わりに、マップと停車場リストとストラクチャーリストを自分で読みます。
    /// </summary>
    internal sealed class Checker
    {
        /// <summary>手がかりとして並べるコメントの語です。</summary>
        private static readonly Regex ClueComment = new Regex("地上|地下|トンネル|隧道|坑口|駅|ホーム|高架|tunnel", RegexOptions.IgnoreCase);

        /// <summary>CabIlluminance の明滅とみなす、続けて変わる間隔の上限 [m] と、最小の回数です。</summary>
        private const double FlickerGap = 60;
        private const int FlickerCount = 6;

        private readonly Options Options;
        private readonly Report Out;
        private readonly List<MapResult> Results = new List<MapResult>();
        private ShadowRules Rules;
        private string ScenarioRoot;

        public Checker(Options options, Report report)
        {
            Options = options;
            Out = report;
        }

        public int Run()
        {
            List<MapJob> jobs = CollectJobs();
            List<ProfileFileRef> explicitFiles = ResolveProfiles();
            LoadRules();
            Out.Line($"BveShadow RouteProfileCheck: マップ {jobs.Count} 個、指定した路線の指定のファイル {explicitFiles.Count} 個"
                + (Rules != null ? $"、rules.txt {Rules.Count} 行 ({Rules.SourcePath})" : string.Empty) + "。路線のファイルは読むだけです。");
            foreach (ProfileFileRef file in explicitFiles) Out.Line($"  {ProfileCatalog.LayerName(file.Layer)}: {file.Path}");
            Out.Line();

            foreach (MapJob job in jobs) CheckMap(job, explicitFiles);

            WriteTable();
            WriteSunTable();
            WriteStationDrift();
            int fatal = Results.Sum(r => r.Fatal);
            Out.Line();
            Out.Line($"終わり: マップ {Results.Count} 個、致命的 {fatal} 件、警告 {Results.Sum(r => r.Warnings)} 件、情報 {Results.Sum(r => r.Infos)} 件。");
            return fatal > 0 ? 1 : 0;
        }

        // ---- 確かめる物を集める ---------------------------------------------------------------

        private List<MapJob> CollectJobs()
        {
            var jobs = new Dictionary<string, MapJob>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(Options.Scenarios))
            {
                ScenarioRoot = PathPattern.Normalize(Path.GetFullPath(Options.Scenarios));
                SearchOption depth = Options.Recurse ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                foreach (string file in Directory.GetFiles(ScenarioRoot, "*.txt", depth))
                {
                    ScenarioFile scenario = ScenarioFile.TryRead(file);
                    if (scenario is null) continue;
                    foreach (string map in scenario.Maps) Job(jobs, map).Scenarios.Add(scenario);
                }
            }
            foreach (string pattern in Options.Maps)
                foreach (string map in ExpandMaps(pattern)) Job(jobs, map);

            var list = new List<MapJob>();
            foreach (MapJob job in jobs.Values)
            {
                if (Options.Filters.Count > 0 && !Options.Filters.Any(f => PathPattern.MatchSuffix(f, job.MapPath) || job.Scenarios.Any(s => PathPattern.MatchSuffix(f, s.Path))))
                    continue;
                list.Add(job);
            }
            list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.MapPath, b.MapPath));
            return list;
        }

        private static MapJob Job(Dictionary<string, MapJob> jobs, string mapPath)
        {
            string key = PathPattern.Normalize(mapPath);
            if (!jobs.TryGetValue(key, out MapJob job)) jobs.Add(key, job = new MapJob { MapPath = key });
            return job;
        }

        private static IEnumerable<string> ExpandMaps(string pattern)
        {
            // net48 の GetFullPath は * を受け付けないので、フォルダーとファイル名に分けてから整えます。
            string text = pattern.Trim().Replace('/', '\\');
            int separator = text.LastIndexOf('\\');
            string name = separator >= 0 ? text.Substring(separator + 1) : text;
            if (name.IndexOf('*') < 0 && name.IndexOf('?') < 0) return new[] { Path.GetFullPath(text) };
            string directory = Path.GetFullPath(separator >= 0 ? text.Substring(0, separator + 1) : ".");
            if (!Directory.Exists(directory)) return new string[0];
            // Windows のワイルドカードは 8.3 形式の名前にも当たるので、自分で比べ直します。
            return Directory.GetFiles(directory, "*").Where(f => PathPattern.MatchWhole(name, Path.GetFileName(f))).ToArray();
        }

        /// <summary>--profile と --extension のファイルです。マップのフォルダーの BveShadow.txt (L1) は、マップごとに探します。</summary>
        private List<ProfileFileRef> ResolveProfiles()
        {
            var files = new List<ProfileFileRef>();
            foreach (string given in Options.Profiles)
            {
                string path = FindProfile(given);
                if (path is null)
                {
                    Out.Line($"路線の指定のファイル「{given}」が見つかりません。");
                    continue;
                }
                files.Add(new ProfileFileRef(path, LayerOf(path)));
            }
            if (!string.IsNullOrEmpty(Options.Extension))
            {
                // 拡張機能のフォルダーの L2 と L4 です (L1 はマップごとに探すので、ここではマップのパスを渡しません)。
                var notes = new List<string>();
                foreach (ProfileFileRef file in ProfileCatalog.FindFiles(null, Path.GetFullPath(Options.Extension), "on", notes))
                    if (!files.Exists(f => string.Equals(f.Path, file.Path, StringComparison.OrdinalIgnoreCase))) files.Add(file);
                foreach (string note in notes) Out.Line(note);
            }
            return files;
        }

        /// <summary>
        /// 路線の指定のファイルを探します。書いたとおりのパス、--extension の BveShadow.Routes の下、
        /// この道具を置いたリポジトリの samples\BveShadow.Routes の下の順です。
        /// </summary>
        private string FindProfile(string given)
        {
            var candidates = new List<string> { given };
            if (!string.IsNullOrEmpty(Options.Extension))
                candidates.Add(Path.Combine(Options.Extension, ProfileCatalog.DistributionFolderName, given));
            string directory = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(directory); i++)
            {
                candidates.Add(Path.Combine(directory, "samples", ProfileCatalog.DistributionFolderName, given));
                directory = Path.GetDirectoryName(directory.TrimEnd('\\', '/'));
            }
            foreach (string candidate in candidates)
            {
                try
                {
                    if (File.Exists(candidate)) return PathPattern.Normalize(Path.GetFullPath(candidate));
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                {
                }
            }
            return null;
        }

        private static ProfileLayer LayerOf(string path)
        {
            string name = Path.GetFileName(path);
            if (name.Equals(ProfileCatalog.UserFileName, StringComparison.OrdinalIgnoreCase)) return ProfileLayer.L4User;
            if (name.Equals(ProfileCatalog.AuthorFileName, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("BveShadow.", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                return ProfileLayer.L1Author;
            return ProfileLayer.L2Distribution;
        }

        private void LoadRules()
        {
            string path = Options.Rules;
            if (string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(Options.Extension))
            {
                string candidate = Path.Combine(Options.Extension, "BveShadow.rules.txt");
                if (File.Exists(candidate)) path = candidate;
            }
            if (string.IsNullOrEmpty(path)) return;
            var warnings = new List<string>();
            Rules = ShadowRules.Load(Path.GetFullPath(path), warnings);
            foreach (string warning in warnings) Out.Line("rules.txt: " + warning);
        }

        // ---- 1 つのマップ ---------------------------------------------------------------------

        private void CheckMap(MapJob job, List<ProfileFileRef> explicitFiles)
        {
            MapData data = MapScan.Scan(job.MapPath, Options.WallPattern);
            var result = new MapResult { Job = job, Data = data };
            Results.Add(result);

            Out.Line("== " + Display(job.MapPath));
            if (job.Scenarios.Count > 0)
            {
                string names = string.Join("、", job.Scenarios.Take(3).Select(s => s.FileName));
                Out.Line($"  シナリオ {job.Scenarios.Count} 件: {names}{(job.Scenarios.Count > 3 ? $" ほか {job.Scenarios.Count - 3} 件" : string.Empty)}");
            }
            if (!data.Exists)
            {
                Out.Line("  マップのファイルがありません。");
                Out.Line();
                return;
            }
            Out.Line($"  {data.EncodingName}、読んだファイル {data.Files.Count} 個、距離程 {TextFiles.Number(data.FirstDistance)}〜{TextFiles.Number(data.LastDistance)} m、"
                + $"駅 {data.Stations.Count} 件 (停車場リスト {string.Join("、", data.StationLists.Select(Path.GetFileName))})、"
                + $"ストラクチャーリスト {data.StructureLists.Count} 個 (キー {data.StructureKeys.Count} 件)。");
            foreach (string note in data.Notes) Out.Line("  (読み取り) " + note);

            var diag = new ProfileDiagnostics();
            SelectFiles(result, explicitFiles, diag);
            if (result.Files.Count == 0)
            {
                Out.Line("  このマップに当たる路線の指定はありません。");
            }
            else
            {
                result.Zones = ZoneResolver.Resolve(result.Files, data.Stations, data.Path, diag);
                List<FlickerRun> flicker = FindFlicker(data);
                foreach (ResolvedZone zone in result.Zones)
                {
                    Out.Line("  " + zone.Summary);
                    if (zone.IsStations) continue;
                    foreach (ResolvedRange range in zone.Ranges)
                    {
                        string[] parts = (range.Description ?? string.Empty).Split(new[] { " 〜 " }, StringSplitOptions.None);
                        if (!range.OpenA) WriteClues(data, flicker, range.A, parts.Length > 0 ? parts[0] : string.Empty);
                        if (!range.OpenB) WriteClues(data, flicker, range.B, parts.Length > 1 ? parts[1] : string.Empty);
                    }
                }
                CheckStructures(result, diag);
                CheckSun(result, diag);
            }

            var summaries = new HashSet<string>(result.Zones.Select(z => z.Summary));
            foreach (ProfileMessage message in diag.Messages)
            {
                if (message.Severity == ProfileSeverity.Fatal) result.Fatal++;
                else if (message.Severity == ProfileSeverity.Warning) result.Warnings++;
                else result.Infos++;
                // Zone の範囲の情報は、上に手がかりと並べて書いたので繰り返しません。
                if (message.Severity == ProfileSeverity.Info && summaries.Contains(message.Text)) continue;
                foreach (string line in message.ToString().Split('\n')) Out.Line("  " + line.TrimEnd('\r'));
            }
            if (!string.IsNullOrEmpty(Options.FixtureDirectory)) WriteFixture(data);
            Out.Line();
        }

        /// <summary>
        /// 層の順 (L1 → L2 → L4) に、このマップで使うファイルを選びます。Target は最初のシナリオで判定し、
        /// ほかのシナリオで結果が違えば知らせます (RouteTitle や Scenario で絞るファイルのため)。
        /// </summary>
        private void SelectFiles(MapResult result, List<ProfileFileRef> explicitFiles, ProfileDiagnostics diag)
        {
            MapData data = result.Data;
            var notes = new List<string>();
            var refs = new List<ProfileFileRef>(ProfileCatalog.FindFiles(data.Path, null, "on", notes));
            foreach (ProfileFileRef file in explicitFiles)
                if (!refs.Exists(r => string.Equals(r.Path, file.Path, StringComparison.OrdinalIgnoreCase))) refs.Add(file);
            // 層の順に並べます (同じ層の中は見つけた順のまま)。
            refs = refs.Select((r, i) => new { r, i }).OrderBy(x => (int)x.r.Layer).ThenBy(x => x.i).Select(x => x.r).ToList();
            foreach (string note in notes) Out.Line("  " + note);

            ScenarioFile first = result.Job.Scenarios.Count > 0 ? result.Job.Scenarios[0] : null;
            foreach (ProfileFileRef reference in refs)
            {
                RouteProfileFile file = ProfileCatalog.Load(reference.Path, reference.Layer, out IReadOnlyList<ProfileMessage> messages);
                if (file is null)
                {
                    diag.AddRange(messages);
                    continue;
                }
                string place = $"{ProfileCatalog.PlaceName(file.Layer)}、{ProfileCatalog.LayerName(file.Layer)}、{file.EncodingName}";
                string reason = "Target が無いので、すべてのシナリオに当たります。";
                bool hit = file.Target is null || file.Target.Matches(first?.RouteTitle, first?.Path, data.Path, data.StructureLists, out reason);
                Out.Line($"  路線の指定「{file.FileName}」({place}): {reason}{(hit ? string.Empty : " このマップでは使いません。")}");
                if (file.Target != null)
                {
                    foreach (ScenarioFile other in result.Job.Scenarios.Skip(1))
                        if (file.Target.Matches(other.RouteTitle, other.Path, data.Path, data.StructureLists, out string otherReason) != hit)
                            Out.Line($"    シナリオ {other.FileName} では結果が違います: {otherReason}");
                }
                if (!hit) continue;
                diag.AddRange(messages);
                result.Files.Add(file);
            }
        }

        // ---- 範囲の端の手がかり -----------------------------------------------------------------

        private struct FlickerRun
        {
            public double Start, End, Min, Max;
            public int Count;
        }

        /// <summary>CabIlluminance が短い間隔で変わり続ける範囲 (トンネル灯の明滅) を探します。</summary>
        private static List<FlickerRun> FindFlicker(MapData data)
        {
            var cab = data.Clues.Where(c => c.Kind == ClueKind.CabIlluminance && !double.IsNaN(c.Value))
                .Select((c, i) => new { c, i }).OrderBy(x => x.c.Location).ThenBy(x => x.i).Select(x => x.c).ToList();
            var runs = new List<FlickerRun>();
            int start = 0;
            for (int i = 1; i <= cab.Count; i++)
            {
                if (i < cab.Count && cab[i].Location - cab[i - 1].Location <= FlickerGap) continue;
                int count = i - start;
                if (count >= FlickerCount)
                {
                    var values = cab.Skip(start).Take(count).Select(c => c.Value).ToList();
                    if (values.Distinct().Count() >= 2)
                        runs.Add(new FlickerRun { Start = cab[start].Location, End = cab[i - 1].Location, Min = values.Min(), Max = values.Max(), Count = count });
                }
                start = i;
            }
            return runs;
        }

        /// <summary>範囲の端の前後 (--window) にある霧・壁・コメント・CabIlluminance を、距離程の順に並べます。</summary>
        private void WriteClues(MapData data, List<FlickerRun> flicker, double edge, string label)
        {
            double lo = edge - Options.Window, hi = edge + Options.Window;
            Out.Line($"    端 {TextFiles.Number(edge)} m ({label}) の手がかり (±{TextFiles.Number(Options.Window)} m):");

            // 窓の手前で最後に設定した霧です (窓に入ったときの霧が分かるように)。
            MapClue? fogBefore = null;
            foreach (MapClue clue in data.Clues)
                if (clue.Kind == ClueKind.Fog && clue.Location < lo && (fogBefore is null || clue.Location >= fogBefore.Value.Location)) fogBefore = clue;
            if (fogBefore.HasValue) Out.Line(FormatClue(fogBefore.Value, edge, "手前の霧"));

            var inside = data.Clues
                .Select((c, i) => new { c, i })
                .Where(x => x.c.Location >= lo && x.c.Location <= hi && x.c.Kind != ClueKind.CabIlluminance
                    && (x.c.Kind != ClueKind.Comment || ClueComment.IsMatch(x.c.Text)))
                .OrderBy(x => x.c.Location).ThenBy(x => x.i).Select(x => x.c).ToList();
            foreach (MapClue clue in inside) Out.Line(FormatClue(clue, edge, KindName(clue.Kind)));

            bool anyRun = false;
            foreach (FlickerRun run in flicker)
            {
                if (run.End < lo || run.Start > hi) continue;
                anyRun = true;
                Out.Line($"      CabIlluminance の明滅 {TextFiles.Number(run.Start)}〜{TextFiles.Number(run.End)} m ({TextFiles.Number(run.Min)}〜{TextFiles.Number(run.Max)}、{run.Count} 回)");
            }
            if (!anyRun)
            {
                // 明滅でなければ、窓の中で値が変わった所を書きます。
                double last = double.NaN;
                int written = 0;
                foreach (MapClue clue in data.Clues)
                {
                    if (clue.Kind != ClueKind.CabIlluminance) continue;
                    if (clue.Location >= lo && clue.Location <= hi && !clue.Value.Equals(last) && written < 8)
                    {
                        Out.Line(FormatClue(clue, edge, "運転台"));
                        written++;
                    }
                    last = clue.Value;
                }
            }
            if (!fogBefore.HasValue && inside.Count == 0 && !anyRun) Out.Line("      (手がかりはありません)");
        }

        private static string FormatClue(MapClue clue, double edge, string kind)
        {
            double offset = clue.Location - edge;
            string sign = offset > 0 ? "+" : offset < 0 ? "−" : "±";
            return $"      {TextFiles.Number(clue.Location),9} m ({sign}{TextFiles.Number(Math.Abs(offset))})  {kind}  {clue.Text}  [{clue.File}:{clue.Line}]";
        }

        private static string KindName(ClueKind kind)
        {
            switch (kind)
            {
                case ClueKind.Fog: return "霧";
                case ClueKind.Wall: return "壁";
                case ClueKind.Comment: return "コメント";
                default: return "運転台";
            }
        }

        // ---- ストラクチャー -------------------------------------------------------------------

        /// <summary>
        /// マップのストラクチャーリストのキーに、Structure を当てます (BveShadow が最初の描画フレームで作る表と同じ)。
        /// モデルは .x のパスごとに 1 つとみなします (BVE は同じ .x を読んだキーでモデルを使い回すことがあるため)。
        /// 材質の数とテクスチャは .x を読んで決めます (BVE が読んだ材質と比べる確かめはできません)。
        /// </summary>
        private void CheckStructures(MapResult result, ProfileDiagnostics diag)
        {
            var layers = new List<LayerSpecs>();
            foreach (ProfileLayer layer in new[] { ProfileLayer.L1Author, ProfileLayer.L2Distribution, ProfileLayer.L4User })
            {
                var files = result.Files.Where(f => f.Layer == layer).ToList();
                if (files.Count > 0) layers.Add(LayerSpecs.FromFiles(layer, files));
            }
            var authored = layers.SelectMany(l => l.Specs.Select(s => new { Layer = l.Layer, Spec = s })).ToList();
            if (authored.Count == 0) return;
            if (Rules != null) layers.Add(new LayerSpecs(ProfileLayer.L3Rules, Rules.ToStructureSpecs()));

            var keys = new List<StructureKeyInfo>();
            var modelIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var modelFiles = new List<string>();
            foreach (MapStructureKey key in result.Data.StructureKeys)
            {
                string identity = key.XPath ?? "\u0001" + key.Key;
                if (!modelIds.TryGetValue(identity, out int id))
                {
                    id = modelFiles.Count;
                    modelIds.Add(identity, id);
                    modelFiles.Add(key.XPath);
                }
                keys.Add(new StructureKeyInfo(key.Key, key.ListPath, key.XPath, id));
            }
            Func<string, XMaterialTable> xTables = path => path != null && XMaterialTable.TryRead(path, out XMaterialTable table, out _) ? table : null;
            Func<int, int> materialCount = id =>
            {
                string path = id >= 0 && id < modelFiles.Count ? modelFiles[id] : null;
                XMaterialTable table = xTables(path);
                return table?.Count ?? -1;
            };

            StructureRuleTable full = StructureRuleTable.Build(keys, layers, result.Data.Path, xTables, materialCount, diag);

            // Structure ごとの当たりは、その Structure だけで作った表で数えます (ほかの指定と混ざらないように)。BveShadow のログと同じ文です。
            Func<int, int, string> textureOf = (id, m) =>
            {
                XMaterialTable table = id >= 0 && id < modelFiles.Count ? xTables(modelFiles[id]) : null;
                return table is null ? "(.x を読めません)" : m < table.Count ? table[m].TextureFile : null;
            };
            foreach (var item in authored)
            {
                string line = StructureHitReport.Describe(item.Spec, item.Layer, keys, result.Data.Path, xTables, materialCount, textureOf);
                if (line != null) Out.Line("  " + line);
            }

            if (!Options.ShowStructures) return;
            foreach (KeyValuePair<int, ModelRules> pair in full.Entries.OrderBy(p => p.Key))
            {
                ModelRules rules = pair.Value;
                bool authoredHit = rules.Sources.Any(s => authored.Any(a => s == $"{Path.GetFileName(a.Spec.SourceFile)}:{a.Spec.Line}"));
                if (!authoredHit) continue;
                string file = modelFiles[pair.Key];
                XMaterialTable table = xTables(file);
                string keyText = string.Join("、", rules.Keys.Take(4)) + (rules.Keys.Count > 4 ? $" ほか {rules.Keys.Count - 4} 件" : string.Empty);
                Out.Line($"    {keyText}: {(file is null ? "(.x 不明)" : Path.GetFileName(file))}、材質 {rules.MaterialCount} 個、全体 {rules.Model}、指定 {string.Join(" ", rules.Sources)}");
                for (int m = 0; m < rules.MaterialCount; m++)
                {
                    RuleAxes axes = rules.GetMaterial(m);
                    ChangeFields change = rules.GetChange(m);
                    if (axes.IsEmpty && (change is null || change.IsEmpty)) continue;
                    string texture = table != null && m < table.Count ? table[m].TextureFile ?? "(テクスチャ無し)" : "?";
                    Out.Line($"      {m,3}: {texture}  {axes}{(change is null || change.IsEmpty ? string.Empty : "  " + change)}");
                }
            }
        }

        // ---- 太陽の向き -----------------------------------------------------------------------------

        /// <summary>Sun{} を解くときの BveShadow.ini の値です (初期値: 北 0 度、東京、日本標準時)。</summary>
        private static readonly SunIniValues DefaultSunIni = new SunIniValues(0, 35.68, 139.77, 135);

        /// <summary>
        /// 当たった路線の指定に Sun{} があれば、マップのカーブから線路の形を作って、BveShadow と同じ SunResolver で解きます。
        /// 北の向き、距離の比、点ごとのずれを書きます。カーブは Curve.* と Legacy.Curve / Legacy.Turn を自分で読んだものです。
        /// </summary>
        private void CheckSun(MapResult result, ProfileDiagnostics diag)
        {
            if (!result.Files.Any(f => f.Suns.Count > 0)) return;
            MapData data = result.Data;
            TrackGeometry track = TrackGeometry.Build(data.CurveLocations, data.Curvatures);
            SunSite site = SunResolver.Resolve(result.Files, track, data.Stations, data.Path, DefaultSunIni, diag);
            if (site.Spec is null) return;
            result.Sun = site;
            Out.Line($"  線路の形: カーブの文 {data.CurveStatements} 件、節 {track.NodeCount} 個。");
            Out.Line("  " + site.Describe());
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (SunSitePoint point in site.Points)
            {
                track.PositionAt(point.Location, out double x, out double z);
                Out.Line($"    {point.Name}: 距離程 {TextFiles.Number(Math.Round(point.Location, 1))} m、緯度 {point.Latitude.ToString("0.#####", inv)}、経度 {point.Longitude.ToString("0.#####", inv)}、"
                    + $"線路の上の位置 右 {x.ToString("0", inv)} m・前 {z.ToString("0", inv)} m、線路の向き {SunSite.Wrap360(track.HeadingDegreesAt(point.Location)).ToString("0.0", inv)} 度"
                    + (double.IsNaN(point.Residual) ? string.Empty : $"、ずれ {point.Residual.ToString("0", inv)} m"));
            }
        }

        /// <summary>Sun{} が当たったマップの、北の向き・距離の比・点のずれの表です。</summary>
        private void WriteSunTable()
        {
            List<MapResult> rows = Results.Where(r => r.Sun != null).ToList();
            if (rows.Count == 0) return;
            Out.Line();
            Out.Line("== 太陽の向き (Sun{} が当たったマップ)");
            Out.Line("  指定 | 決め方 | 点 | 真北 [度] | 全体の向き [度] | 北を決めた 2 点 | 2 点の間 [km] | 距離の比 | ずれ 最大 [m] | 区間の差 最大 [度] | マップ");
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (MapResult row in rows)
            {
                SunSite site = row.Sun;
                string method = site.Method == SunNorthMethod.Points ? BasisName(site) : site.Method == SunNorthMethod.Bearing ? "Bearing" : site.Method == SunNorthMethod.North ? "North" : "(場所だけ)";
                string north = site.HasProfileNorth
                    ? SunSite.Wrap360(site.Basis == SunNorthBasis.Local ? site.GlobalNorth : site.NorthAt(row.Data.FirstDistance)).ToString("0.00", inv) : "-";
                string global = double.IsNaN(site.GlobalNorth) ? "-" : SunSite.Wrap360(site.GlobalNorth).ToString("0.00", inv);
                string pair = site.PairFrom is null ? "-" : site.PairFrom + "〜" + site.PairTo;
                string chord = double.IsNaN(site.PairChord) ? "-" : (site.PairChord / 1000).ToString("0.0", inv);
                string scale = double.IsNaN(site.Scale) ? "-" : site.Scale.ToString("0.000", inv);
                string residual = double.IsNaN(site.MaxResidual) ? "-" : site.MaxResidual.ToString("0", inv);
                string section = double.IsNaN(site.MaxSectionOffset) ? "-" : site.MaxSectionOffset.ToString("0.0", inv);
                Out.Line($"  {site.FileName} | {method} | {site.Points.Count} | {north} | {global} | {pair} | {chord} | {scale} | {residual} | {section} | {Display(row.Job.MapPath)}");
            }
        }

        private static string BasisName(SunSite site)
        {
            switch (site.Basis)
            {
                case SunNorthBasis.Line: return "Line " + site.PairLine.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 行目";
                case SunNorthBasis.Ends: return "Ends";
                case SunNorthBasis.Local: return "Local";
                default: return "Global";
            }
        }

        // ---- 駅の表 -------------------------------------------------------------------------------

        /// <summary>単体試験の Fixtures/Routes と同じ形 (「駅名,距離程,通過」、# の出典の行、UTF-8、LF) で駅の表を書きます。</summary>
        private void WriteFixture(MapData data)
        {
            string folder = Path.GetFileName(Path.GetDirectoryName(data.Path));
            if (!Options.FixturePrefixes.TryGetValue(folder, out string prefix)) prefix = folder;
            string name = prefix + "_" + Path.GetFileNameWithoutExtension(data.Path) + ".csv";
            var text = new StringBuilder();
            text.Append("# ").Append(Display(data.Path)).Append(" の Station[…].Put の距離程と、停車場リストの駅名 (2 列目)・通過 (到着時刻が p)\n");
            foreach (StationPoint station in data.Stations)
                text.Append(station.Name).Append(',').Append(TextFiles.Number(station.Location)).Append(',').Append(station.Pass ? "true" : "false").Append('\n');
            Directory.CreateDirectory(Options.FixtureDirectory);
            File.WriteAllText(Path.Combine(Options.FixtureDirectory, name), text.ToString(), new UTF8Encoding(false));
            Out.Line($"  駅の表を書きました: {name}");
        }

        // ---- まとめ -------------------------------------------------------------------------------

        /// <summary>マップごとの範囲を、仕様 14.2.4 と同じ形の表にします。</summary>
        private void WriteTable()
        {
            var names = new List<string>();
            foreach (MapResult result in Results)
                foreach (RouteProfileFile file in result.Files)
                    foreach (ZoneSpec zone in file.Zones)
                        if (!names.Contains(zone.Name)) names.Add(zone.Name);
            if (names.Count == 0) return;

            Out.Line("== まとめ (仕様 14.2.4 の形。「—」は使わない Zone、駅の Zone は駅の数)");
            Out.Line("| マップ | " + string.Join(" | ", names) + " | 警告 |");
            Out.Line("|---|" + string.Concat(names.Select(_ => "---|")) + "---|");
            foreach (MapResult result in Results)
            {
                if (result.Files.Count == 0) continue;
                var cells = new List<string>();
                foreach (string name in names)
                {
                    ResolvedZone zone = result.Zones.FirstOrDefault(z => z.Name == name);
                    bool stations = result.Files.Any(f => f.Zones.Any(z => z.Name == name && z.Stations?.Patterns != null));
                    if (zone is null) cells.Add(stations ? "0" : "—");
                    else if (zone.IsStations) cells.Add(zone.Ranges.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    else cells.Add(string.Join(", ", zone.Ranges.Select(r => r.Span.Replace(" m", string.Empty))));
                }
                Out.Line($"| {Display(result.Job.MapPath)} | {string.Join(" | ", cells)} | {result.Warnings} |");
            }
            Out.Line();
        }

        /// <summary>範囲の端に使った駅 (--all-stations なら全部の駅) の停止位置が、マップごとにどれだけずれるかを書きます。</summary>
        private void WriteStationDrift()
        {
            var patterns = new List<string>();
            foreach (MapResult result in Results)
                foreach (RouteProfileFile file in result.Files)
                    foreach (ZoneSpec zone in file.Zones)
                        foreach (RangeSpec range in zone.Ranges)
                            foreach (EdgeSpec edge in range.From.Concat(range.To))
                            {
                                if (edge.Kind == EdgeKind.Number) continue;
                                if (edge.Station != null && !patterns.Contains(edge.Station)) patterns.Add(edge.Station);
                                if (edge.Kind == EdgeKind.Offset && edge.Toward != null && !patterns.Contains(edge.Toward)) patterns.Add(edge.Toward);
                            }
            if (Options.AllStations)
                foreach (MapResult result in Results)
                    foreach (StationPoint station in result.Data.Stations)
                        if (!patterns.Contains(station.Name)) patterns.Add(station.Name);
            if (patterns.Count == 0) return;

            Out.Line("== 駅の停止位置のマップごとのずれ (範囲の端は、ずれない駅で書きます。仕様 6.2)");
            foreach (string pattern in patterns)
            {
                var places = new SortedDictionary<double, List<string>>();
                foreach (MapResult result in Results)
                {
                    if (!result.Data.Exists) continue;
                    foreach (StationPoint station in result.Data.Stations)
                    {
                        if (!StationMatcher.Matches(pattern, station.Name)) continue;
                        if (!places.TryGetValue(station.Location, out List<string> maps)) places.Add(station.Location, maps = new List<string>());
                        // 同じ名前のマップが路線ごとにあるので、フォルダー名も付けます。
                        string map = Path.GetFileName(Path.GetDirectoryName(result.Job.MapPath)) + "\\" + Path.GetFileNameWithoutExtension(result.Job.MapPath);
                        if (!maps.Contains(map)) maps.Add(map);
                    }
                }
                if (places.Count == 0)
                {
                    Out.Line($"  「{pattern}」: どのマップにもありません。");
                    continue;
                }
                string mark = places.Count > 1 ? $"ずれ {TextFiles.Number(places.Keys.Last() - places.Keys.First())} m" : "ずれ無し";
                Out.Line($"  「{pattern}」 ({mark}): " + string.Join("、", places.Select(p =>
                    $"{TextFiles.Number(p.Key)} m ({p.Value.Count} マップ: {string.Join(" ", p.Value.Take(4))}{(p.Value.Count > 4 ? " …" : string.Empty)})")));
            }
        }

        /// <summary>シナリオのフォルダーからの相対パスです (フォルダーの外ならフルパス)。</summary>
        private string Display(string path)
        {
            if (ScenarioRoot != null && path.StartsWith(ScenarioRoot + "\\", StringComparison.OrdinalIgnoreCase)) return path.Substring(ScenarioRoot.Length + 1);
            return path;
        }
    }
}
