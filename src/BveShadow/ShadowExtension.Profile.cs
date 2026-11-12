using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;

using BveTypes.ClassWrappers;
using FastMember;
using ObjectiveHarmonyPatch;

using BveEx.PluginHost;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Rendering;

namespace BveShadow
{
    /// <summary>
    /// 路線の指定 (docs/author-syntax.md) を読んで当てる部分です (仕様 1.3)。
    /// - マップの読み込み中: ストラクチャーリストのパス、そのリストで決まったキー、各モデルの .x のパスを記録します。
    /// - マップを読み終えたとき (ScenarioCreated): ファイルを探して読み、Target を判定し、停車場リストで Zone の範囲を決めて区間の表を作ります。
    /// - 最初の描画フレーム: ストラクチャーと材質の表を作り、ChangeMaterial と ChangeAlpha を当てます (ShadowExtension.ReadStructureNames から)。
    /// - 毎フレーム: 自列車の距離程で区間の値を求め、ChangeAlpha のアルファを書き直します。
    /// - シナリオを閉じたとき: 書き換えた材質を戻し、区間の表を捨てます。
    /// </summary>
    internal sealed partial class ShadowExtension
    {
        /// <summary>1 つのシナリオで使う路線の指定です。ScenarioCreated で作り、シナリオを閉じたら捨てます。</summary>
        private sealed class ProfileSession
        {
            /// <summary>実際に読み込んだマップのパス (整えたもの) です。</summary>
            public string MapPath;

            public string ScenarioPath;
            public string RouteTitle;

            /// <summary>Target に当たって使うファイルです (層の順、層の中のファイルの順)。</summary>
            public readonly List<RouteProfileFile> Files = new List<RouteProfileFile>();

            public List<ResolvedZone> Zones = new List<ResolvedZone>();

            /// <summary>区間の表です。使える Zone が無ければ null です。</summary>
            public ZoneOverlay Overlay;
        }

        /// <summary>拡張機能のフォルダー (BveShadow.dll のあるフォルダー) です。</summary>
        private string ExtensionDirectory;

        // ---- マップの読み込み中の記録 -----------------------------------------------

        /// <summary>いま記録している読み込みの、BVE の MapLoader の実体です (読み込みの画面を引くため)。</summary>
        private object LoadingMapLoader;

        /// <summary>いま記録している読み込みの、BVE の Map の実体です。別の Map への読み込みが来たら、新しいマップとして記録を始め直します。</summary>
        private object LoadingMap;
        private string LoadingMapPath;
        private string LoadingMapDirectory;

        /// <summary>LoadStructureList の前に写した、キー → モデルの実体です。後で比べて、そのリストで増えた (替わった) キーを知ります。</summary>
        private Dictionary<string, object> StructureSnapshot;

        /// <summary>読み込んだストラクチャーリストのパス (整えたもの) です。読んだ順です。</summary>
        private readonly List<string> LoadedStructureLists = new List<string>();

        /// <summary>キー → そのキーを定義したリストのパスです (同じキーを複数のリストが定義したときは、後に読んだリスト)。</summary>
        private readonly Dictionary<string, string> StructureKeyLists = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>キー → リストの右の列の .x のパスです (Model.FromXFile の記録が無いときの予備)。</summary>
        private readonly Dictionary<string, string> StructureKeyXFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>BVE のモデルの実体 → 読み込んだ .x のフルパスです (Model.FromXFile の記録)。</summary>
        private readonly ConditionalWeakTable<object, string> ModelFiles = new ConditionalWeakTable<object, string>();

        // ---- シナリオごとの状態 -------------------------------------------------------

        private ProfileSession Session;

        /// <summary>
        /// 路線の指定を使っているかどうかです (RouteProfile が off でなく、走行中の例外で止めていない)。
        /// 区間の表 (Overlay) を使うか、ストラクチャーの表を L3 だけのものにするかを、これで決めます。
        /// </summary>
        private bool ProfileInUse;

        /// <summary>走行中に路線の指定の処理で例外が起きたかどうかです。真ならそのシナリオでは路線の指定を止めます (影の描画は続けます)。</summary>
        private bool ProfileFailed;

        /// <summary>BVE の読み込みエラーの一覧に書けなかったかどうかです。真なら以後はログだけに書きます。</summary>
        private bool ErrorListClosed;

        /// <summary>L1・L2・L3 (rules.txt)・L4 を合わせたストラクチャーの表です。</summary>
        private StructureRuleTable FullStructureRules = StructureRuleTable.Empty;

        /// <summary>L3 (rules.txt) だけのストラクチャーの表です。路線の指定を切ったときに使います。</summary>
        private StructureRuleTable LegacyStructureRules = StructureRuleTable.Empty;

        /// <summary>いま当てるストラクチャーの表です。</summary>
        private IStructureRules ActiveStructureRules => ProfileInUse ? (IStructureRules)FullStructureRules : LegacyStructureRules;

        /// <summary>自列車の距離程で重ねた区間の値です。フレームの描き始めに埋めます (TrainZoneValid が偽なら区間の外の値)。</summary>
        private ZoneState TrainZone;
        private bool TrainZoneValid;
        private double LastZoneLocation = double.NaN;
        private long LastZoneTicks;
        private double ZoneSpeed;

        // ---- 割り込み ---------------------------------------------------------------------

        /// <summary>マップを読む処理 (ストラクチャーリストと .x の読み込み) に割り込み、シナリオの読み終わりを受けます。拡張機能を読み込んだときに 1 回だけ呼びます。</summary>
        private void PatchProfileLoading()
        {
            try
            {
                FastMethod load = BveHacker.BveTypes.GetClassInfoOf<MapLoader>().GetSourceMethodOf(nameof(MapLoader.LoadStructureList));
                AddPatch(load, PatchType.Prefix, OnStructureListLoading);
                AddPatch(load, PatchType.Postfix, OnStructureListLoaded);
            }
            catch (Exception ex)
            {
                Log.Write("ストラクチャーリストの読み込みに割り込めません。路線の指定の StructureList の条件は、どのキーにも当たりません。", ex);
            }

            try
            {
                FastMethod fromXFile = BveHacker.BveTypes.GetClassInfoOf<Model>().GetSourceMethodOf(nameof(Model.FromXFile));
                AddPatch(fromXFile, PatchType.Postfix, OnXFileLoaded);
            }
            catch (Exception ex)
            {
                Log.Write(".x の読み込みに割り込めません。路線の指定の XFile の条件は、ストラクチャーリストの右の列で調べます。", ex);
            }

            try
            {
                if (!MaterialOverrides.TryInstallFastSetter(BveHacker.BveTypes.GetClassInfoOf<MaterialInfo>(), out string error))
                    Log.Write("材質を直接書く口を作れなかったので、BveTypes の口で書きます (ChangeAlpha を書くたびに少しメモリを確保します): " + error);
            }
            catch (Exception ex)
            {
                Log.Write("材質を直接書く口を作れなかったので、BveTypes の口で書きます。", ex);
            }

            BveHacker.ScenarioCreated += OnScenarioCreated;
        }

        private PatchInvokationResult OnStructureListLoading(object sender, PatchInvokedEventArgs e)
        {
            try
            {
                MapLoader loader = MapLoader.FromSource(e.Instance);
                Map map = loader.Map;
                // Include で読むファイルが別の読み込みの実体になっても、同じ Map へ読むあいだは同じマップとして記録します。
                // Map が読めないときは、読み込みの実体で見分けます。
                object mapSource = map?.Src;
                bool newLoad = mapSource != null ? !ReferenceEquals(mapSource, LoadingMap) : !ReferenceEquals(e.Instance, LoadingMapLoader);
                if (newLoad) BeginMapRecording(e.Instance, mapSource);
                LoadingMapLoader = e.Instance;
                StructureSnapshot = SnapshotStructureModels(map);
            }
            catch (Exception)
            {
                StructureSnapshot = null;
            }
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>新しいマップの読み込みとして、記録を始め直します。mapLoader が null なら記録を捨てるだけです。</summary>
        private void BeginMapRecording(object mapLoader, object map)
        {
            LoadingMapLoader = mapLoader;
            LoadingMap = map;
            LoadedStructureLists.Clear();
            StructureKeyLists.Clear();
            StructureKeyXFiles.Clear();
            LoadingMapPath = null;
            LoadingMapDirectory = null;
            if (mapLoader is null) return;
            try
            {
                MapLoader loader = MapLoader.FromSource(mapLoader);
                LoadingMapPath = loader.FilePath;
                LoadingMapDirectory = loader.Directory;
            }
            catch (Exception)
            {
            }
            if (string.IsNullOrEmpty(LoadingMapDirectory) && !string.IsNullOrEmpty(LoadingMapPath))
            {
                try
                {
                    LoadingMapDirectory = Path.GetDirectoryName(LoadingMapPath);
                }
                catch (ArgumentException)
                {
                }
            }
        }

        private PatchInvokationResult OnStructureListLoaded(object sender, PatchInvokedEventArgs e)
        {
            Dictionary<string, object> before = StructureSnapshot;
            StructureSnapshot = null;
            try
            {
                string argument = e.Args.Length > 0 ? e.Args[0] as string : null;
                if (string.IsNullOrWhiteSpace(argument)) return PatchInvokationResult.DoNothing(e);
                string listPath = ResolveLoadingPath(argument);
                LoadedStructureLists.Remove(listPath);
                LoadedStructureLists.Add(listPath);

                // このリストで増えたキーと、モデルが替わったキーは、このリストで定義したキーです。
                var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Map map = MapLoader.FromSource(e.Instance).Map;
                var models = map.StructureModels;
                foreach (string key in models.Keys)
                {
                    present.Add(key);
                    object source = models[key]?.Src;
                    if (before is null || !before.TryGetValue(key, out object old) || !ReferenceEquals(old, source)) StructureKeyLists[key] = listPath;
                }

                // 同じ .x を読み直して同じモデルになったキーも、後に読んだリストを採るよう、リストに書いてあるキーを読みます (BVE と同じ)。
                // リストの右の列は、Model.FromXFile の記録が無いときの .x のパスにも使います。
                if (StructureListFile.TryRead(listPath, out List<StructureListEntry> entries, out string reason))
                {
                    foreach (StructureListEntry entry in entries)
                    {
                        if (!present.Contains(entry.Key)) continue;
                        StructureKeyLists[entry.Key] = listPath;
                        StructureKeyXFiles[entry.Key] = entry.XPath;
                    }
                }
                else if (Settings.RouteDebug)
                {
                    Log.Write($"ストラクチャーリスト {listPath} を読み直せませんでした ({reason})。キーはモデルの増え方で決めます。");
                }
            }
            catch (Exception ex)
            {
                if (Settings.RouteDebug) Log.Write("ストラクチャーリストの記録に失敗しました。", ex);
            }
            return PatchInvokationResult.DoNothing(e);
        }

        private PatchInvokationResult OnXFileLoaded(object sender, PatchInvokedEventArgs e)
        {
            try
            {
                object model = e.ReturnValue;
                string path = e.Args.Length > 0 ? e.Args[0] as string : null;
                if (model is null || string.IsNullOrWhiteSpace(path)) return PatchInvokationResult.DoNothing(e);
                // 相対のパスは、どのフォルダーから解決したか分からないので記録しません (リストの右の列を使います)。
                if (!Path.IsPathRooted(path.Trim())) return PatchInvokationResult.DoNothing(e);
                ModelFiles.Remove(model);
                ModelFiles.Add(model, PathPattern.Normalize(path));
            }
            catch (Exception)
            {
            }
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>
        /// LoadStructureList に渡されたパスを整えます。相対ならマップのフォルダーから解決します
        /// (Include したファイルの中の Structure.Load の基準フォルダーは確かめていません。計画の 0 番 (c))。
        /// </summary>
        private string ResolveLoadingPath(string path)
        {
            string text = path.Trim();
            try
            {
                if (!Path.IsPathRooted(text) && !string.IsNullOrEmpty(LoadingMapDirectory)) text = Path.Combine(LoadingMapDirectory, text);
            }
            catch (ArgumentException)
            {
            }
            return PathPattern.Normalize(text);
        }

        private static Dictionary<string, object> SnapshotStructureModels(Map map)
        {
            var snapshot = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (map is null) return snapshot;
            var models = map.StructureModels;
            foreach (string key in models.Keys) snapshot[key] = models[key]?.Src;
            return snapshot;
        }

        // ---- マップを読み終えたとき ---------------------------------------------------------

        private void OnScenarioCreated(ScenarioCreatedEventArgs e)
        {
            // PC の様子の知らせは、BVE の起動ごとに 1 回、最初のシナリオの読み込みエラーの一覧に出します。
            ShowSpecNotice();
            Session = null;
            TrainZoneValid = false;
            LastZoneLocation = double.NaN;
            ProfileFailed = false;
            ProfileInUse = Settings.RouteProfile != "off";

            // 前のシナリオの記録が残っていないか確かめます (このシナリオで Structure.Load が 1 つも無かったとき)。
            try
            {
                object map = e.Scenario?.Map?.Src;
                if (map != null && LoadingMap != null && !ReferenceEquals(map, LoadingMap)) BeginMapRecording(null, map);
            }
            catch (Exception)
            {
            }

            // ファイルを読むかどうかは、ini に書いた RouteProfile だけで決めます (運転中に切っても、次のシナリオでは読みます)。
            ResetSunSession();
            if (FileSettings.RouteProfile == "off")
            {
                Log.Write("BveShadow.ini の RouteProfile = off なので、路線の指定のファイルを探しません (BveShadow.rules.txt は効きます)。");
                // 路線の指定が無くても、線路の形と BveShadow.ini の値から太陽の向きの値を作ります。
                ResolveSun(e.Scenario, null, null, PathPattern.Normalize(SelectedMapPath()), null);
                return;
            }

            try
            {
                Session = BuildProfileSession(e.Scenario);
            }
            catch (Exception ex)
            {
                Session = null;
                Log.Write("路線の指定を読めませんでした。このシナリオでは路線の指定を使いません。", ex);
            }
            if (!SunResolved) ResolveSun(e.Scenario, null, null, PathPattern.Normalize(SelectedMapPath()), null);
        }

        private ProfileSession BuildProfileSession(Scenario scenario)
        {
            var session = new ProfileSession
            {
                MapPath = PathPattern.Normalize(SelectedMapPath()),
            };
            try
            {
                ScenarioInfo info = BveHacker.ScenarioInfo;
                session.ScenarioPath = PathPattern.Normalize(info?.Path);
                session.RouteTitle = info?.RouteTitle;
            }
            catch (Exception)
            {
            }

            var notes = new List<string>();
            List<ProfileFileRef> found = ProfileCatalog.FindFiles(session.MapPath, ExtensionDirectory, FileSettings.RouteProfile, notes);
            foreach (string note in notes) Log.Write("路線の指定: " + note);
            Log.Write($"路線の指定: 読み込んだマップは {session.MapPath ?? "(分かりません)"} です。見つけたファイル {found.Count} 件。");

            var diag = new ProfileDiagnostics();
            foreach (ProfileFileRef reference in found)
            {
                RouteProfileFile file = ProfileCatalog.Load(reference.Path, reference.Layer, out IReadOnlyList<ProfileMessage> messages);
                if (file is null)
                {
                    // 致命的なエラーは、Target を判定できないので、どのシナリオでも知らせます。
                    diag.AddRange(messages);
                    continue;
                }

                string place = $"{ProfileCatalog.PlaceName(file.Layer)}、{ProfileCatalog.LayerName(file.Layer)}、{file.EncodingName}";
                string reason = "Target が無いので、すべてのシナリオに当たります。";
                if (file.Target != null && !file.Target.Matches(session.RouteTitle, session.ScenarioPath, session.MapPath, LoadedStructureLists, out reason))
                {
                    // 当たらないファイルの警告は、ほかの路線のためのものなので出しません。
                    Log.Write($"路線の指定「{file.FileName}」({place}): {reason} このシナリオでは使いません。");
                    continue;
                }
                diag.AddRange(messages);
                Log.Write($"路線の指定「{file.FileName}」({place}): {reason}");
                session.Files.Add(file);
            }

            List<StationPoint> stations = null;
            if (session.Files.Count > 0)
            {
                stations = ReadStationPoints(scenario?.Map);
                // Zone ごとの範囲とその決まり方 (仕様 13.1) は、ZoneResolver が情報として diag に書き、下でログに出します。
                session.Zones = ZoneResolver.Resolve(session.Files, stations, session.MapPath, diag);
                if (session.Zones.Count > 0)
                {
                    var stops = new double[stations.Count];
                    for (int i = 0; i < stops.Length; i++) stops[i] = stations[i].Location;
                    // 区間の外の色は ini の RouteTemperature・RouteTint です。画面の色の計算 (TrainFrame) と同じ式でミレッドにします。
                    session.Overlay = ZoneOverlay.Build(session.Zones, stops, Settings.StationLength, Settings.StationFade,
                        ColorTemperature.ToMired(Settings.RouteTemperature), Settings.RouteTint);
                }
            }

            // 太陽の向き (真北の向き、緯度と経度、UTC との差) です。路線の指定に Sun{} が無くても、BveShadow.ini の値で作ります。
            ResolveSun(scenario, session.Files, stations, session.MapPath, diag);

            ReportProfileDiagnostics(diag, true);
            return session;
        }

        /// <summary>
        /// 実際に読み込んだマップのパスです。シナリオの「Route =」から選ばれたもの (ScenarioInfo.RouteFiles.SelectedFile) を先に使い、
        /// 取れなければ、読み込み中に控えた MapLoader.FilePath、BveHacker.MapLoader.FilePath の順に使います。
        /// </summary>
        private string SelectedMapPath()
        {
            try
            {
                ScenarioInfo info = BveHacker.ScenarioInfo;
                string selected = info?.RouteFiles?.SelectedFile?.Path;
                if (!string.IsNullOrWhiteSpace(selected))
                {
                    string text = selected.Trim();
                    if (!Path.IsPathRooted(text) && !string.IsNullOrEmpty(info.DirectoryName)) text = Path.Combine(info.DirectoryName, text);
                    return text;
                }
            }
            catch (Exception)
            {
            }
            if (!string.IsNullOrWhiteSpace(LoadingMapPath)) return LoadingMapPath;
            try
            {
                return BveHacker.MapLoader?.FilePath;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>マップの駅 (停車場リストの駅名と、Station[…].Put の距離程) です。</summary>
        private static List<StationPoint> ReadStationPoints(Map map)
        {
            var points = new List<StationPoint>();
            if (map is null) return points;
            try
            {
                StationList stations = map.Stations;
                for (int i = 0; i < stations.Count; i++)
                {
                    Station station = Station.FromSource(stations[i].Src);
                    points.Add(new StationPoint(StripQuotes(station.Name), station.Location, station.Pass));
                }
            }
            catch (Exception ex)
            {
                Log.Write("駅を読み取れませんでした。駅で決める Zone の範囲は決まりません。", ex);
            }
            return points;
        }

        /// <summary>
        /// 駅名を囲んだ引用符 ("…") を外します。一部の停車場リストは駅名を "…" で囲んでいます。BVE がその引用符を名前に残すかは
        /// 確かめていないので (BVE を起動していないため)、残っていてもいなくても同じ名前で比べられるよう、ここで外します。
        /// </summary>
        private static string StripQuotes(string name)
        {
            if (name is null) return string.Empty;
            string text = name.Trim();
            if (text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"') text = text.Substring(1, text.Length - 2).Trim();
            return text;
        }

        /// <summary>
        /// 知らせをログに書きます。toErrorList が真なら、致命的なもの (RouteDebug なら警告も) を BVE の読み込みエラーの一覧にも出します。
        /// 一覧が受け付けなければ、以後はログだけにします (仕様 12.1)。
        /// </summary>
        private void ReportProfileDiagnostics(ProfileDiagnostics diag, bool toErrorList)
        {
            foreach (ProfileMessage message in diag.Messages)
            {
                Log.Write("路線の指定 " + message);
                if (!toErrorList) continue;
                if (message.Severity == ProfileSeverity.Fatal || message.Severity == ProfileSeverity.Warning && Settings.RouteDebug) ThrowLoadError(message);
            }
        }

        private void ThrowLoadError(ProfileMessage message)
            => ThrowLoadErrorText(message.Text, message.File ?? string.Empty, message.Line, message.Column);

        /// <summary>BVE の読み込みエラーの一覧に「BveShadow: 文」を書きます。書けなければ、以後はログだけにします。</summary>
        private void ThrowLoadErrorText(string text, string file, int line, int column)
        {
            if (ErrorListClosed) return;
            try
            {
                LoadingProgressForm form = null;
                try
                {
                    if (LoadingMapLoader != null) form = MapLoader.FromSource(LoadingMapLoader).LoadingProgressForm;
                }
                catch (Exception)
                {
                    form = null;
                }
                if (form is null) form = BveHacker.LoadingProgressForm;
                if (form is null) throw new InvalidOperationException("読み込みの画面がありません。");
                form.ThrowError(new LoadError("BveShadow: " + text, file ?? string.Empty, Math.Max(0, line), Math.Max(0, column)));
            }
            catch (Exception ex)
            {
                ErrorListClosed = true;
                Log.Write("BVE の読み込みエラーの一覧に書けなかったので、以後は BveShadow.log にだけ書きます。", ex);
            }
        }

        // ---- 最初の描画フレーム: ストラクチャーと材質の表 -------------------------------------

        /// <summary>
        /// マップのストラクチャーのモデルをまとめ (同じモデルを使い回すキーは 1 つに)、ストラクチャーと材質の表を作って、
        /// ChangeMaterial と ChangeAlpha を当てます (仕様 7 章)。モデルの一覧を返します (面の情報に名前と表の番号を付けるため)。
        /// </summary>
        private List<StructureModelNames> BuildStructureRules(Map map)
        {
            var models = new List<StructureModelNames>();
            var bySource = new Dictionary<object, StructureModelNames>(new ReferenceComparer());
            var keys = new List<StructureKeyInfo>();
            int missingList = 0, missingX = 0;

            var structureModels = map.StructureModels;
            foreach (string key in structureModels.Keys)
            {
                Model model = structureModels[key];
                object source = model?.Src;
                if (source is null) continue;
                if (!bySource.TryGetValue(source, out StructureModelNames names))
                {
                    names = new StructureModelNames(source, model, models.Count);
                    models.Add(names);
                    bySource.Add(source, names);
                }
                names.Keys.Add(key);

                StructureKeyLists.TryGetValue(key, out string listPath);
                if (!ModelFiles.TryGetValue(source, out string xPath)) StructureKeyXFiles.TryGetValue(key, out xPath);
                if (listPath is null) missingList++;
                if (xPath is null) missingX++;
                keys.Add(new StructureKeyInfo(key, listPath, xPath, names.ModelId));
            }

            string mapPath = Session?.MapPath ?? PathPattern.Normalize(SelectedMapPath());
            var legacyLayers = new List<LayerSpecs> { new LayerSpecs(ProfileLayer.L3Rules, Rules.ToStructureSpecs()) };
            var layers = new List<LayerSpecs>();
            bool anyProfileStructure = false;
            if (Session != null)
            {
                foreach (ProfileLayer layer in new[] { ProfileLayer.L1Author, ProfileLayer.L2Distribution, ProfileLayer.L4User })
                {
                    var files = Session.Files.FindAll(f => f.Layer == layer);
                    if (files.Count == 0) continue;
                    LayerSpecs specs = LayerSpecs.FromFiles(layer, files);
                    if (specs.Specs.Count > 0) anyProfileStructure = true;
                    layers.Add(specs);
                }
            }
            layers.AddRange(legacyLayers);

            Func<int, int> materialCount = id => id >= 0 && id < models.Count ? (models[id].Model.Materials?.Length ?? -1) : -1;
            var diag = new ProfileDiagnostics();
            LegacyStructureRules = StructureRuleTable.Build(keys, legacyLayers, mapPath, null, materialCount, diag);
            if (anyProfileStructure)
            {
                // テクスチャの名前で材質を選ぶ指定があるときだけ、.x を読みます。
                Func<string, XMaterialTable> xTables = UsesTextures(layers) ? CreateXTableLookup(keys, models) : null;
                FullStructureRules = StructureRuleTable.Build(keys, layers, mapPath, xTables, materialCount, diag);
                // Structure ごとに当たったキーと材質の数です (仕様 13.1)。
                LogStructureHits(keys, layers, mapPath, xTables, materialCount);
                if (missingList > 0 || missingX > 0)
                    Log.Write($"路線の指定: ストラクチャーのキー {keys.Count} 件のうち、リストのパスが分からないキー {missingList} 件 (StructureList の条件に当たりません)、"
                        + $".x のパスが分からないキー {missingX} 件 (XFile の条件に当たりません) があります。");
            }
            else
            {
                FullStructureRules = LegacyStructureRules;
            }
            ReportProfileDiagnostics(diag, false);

            ApplyChangeMaterials(models);
            if (anyProfileStructure)
                Log.Write($"路線の指定: Structure {FullStructureRules.SpecCount - LegacyStructureRules.SpecCount} 件を、モデル {FullStructureRules.Count} 個に当てました"
                    + (ProfileInUse ? "。" : " (いまは RouteProfile = off なので、rules.txt の指定だけを使います)。"));
            // RouteDebug のときは、材質番号とテクスチャを決めるための一覧を書き、灯りらしい材質を集めます (仕様 13.2)。
            LampCandidates = null;
            if (Settings.RouteDebug)
            {
                try
                {
                    WriteRouteDebugStructures(models, keys);
                }
                catch (Exception ex)
                {
                    LampCandidates = null;
                    Log.Write("路線の指定 (RouteDebug): ストラクチャーと材質の一覧を作れませんでした。", ex);
                }
            }
            return models;
        }

        /// <summary>テクスチャの名前で材質を選ぶ指定があるかどうかです。</summary>
        private static bool UsesTextures(List<LayerSpecs> layers)
        {
            foreach (LayerSpecs layer in layers)
                foreach (StructureSpec spec in layer.Specs)
                {
                    foreach (MaterialOp op in spec.Ops) if (op.Selector.TexturePatterns.Count > 0) return true;
                    if (spec.Restore != null && spec.Restore.TexturePatterns.Count > 0) return true;
                    foreach (ChangeMaterialSpec change in spec.Changes) if (change.Target.TexturePatterns.Count > 0) return true;
                    foreach (ChangeAlphaSpec alpha in spec.Alphas) if (alpha.Target.TexturePatterns.Count > 0) return true;
                }
            return false;
        }

        /// <summary>
        /// .x のパスから材質の並びを返す口です。必要になったときに 1 回だけ読み、BVE が読んだモデルの材質の数とテクスチャの有無で
        /// 並びが合うか確かめます (合わなければ null で、テクスチャでは選びません)。
        /// </summary>
        private static Func<string, XMaterialTable> CreateXTableLookup(List<StructureKeyInfo> keys, List<StructureModelNames> models)
        {
            var firstModel = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (StructureKeyInfo key in keys)
                if (key.XPath != null && !firstModel.ContainsKey(key.XPath)) firstModel.Add(key.XPath, key.ModelId);

            var memo = new Dictionary<string, XMaterialTable>(StringComparer.OrdinalIgnoreCase);
            return path =>
            {
                if (path is null) return null;
                if (memo.TryGetValue(path, out XMaterialTable known)) return known;
                XMaterialTable table = null;
                if (XMaterialTable.TryRead(path, out XMaterialTable read, out _))
                {
                    table = read;
                    if (firstModel.TryGetValue(path, out int id))
                    {
                        MaterialInfo[] materials = models[id].Model.Materials;
                        if (materials != null)
                        {
                            var hasTexture = new bool[materials.Length];
                            for (int i = 0; i < materials.Length; i++) hasTexture[i] = materials[i]?.Texture != null;
                            if (!read.CheckAgainst(materials.Length, hasTexture)) table = null;
                        }
                    }
                }
                memo[path] = table;
                return table;
            };
        }

        /// <summary>
        /// 表の ChangeMaterial と ChangeAlpha を、BVE の材質に当てます。面の情報を作る前 (Cache.SetNames の前) に呼びます。
        /// BVE が同じ材質を別のモデルと共有していれば、そちらにも及ぶので、その件数をログに書きます (仕様 7.5)。
        /// </summary>
        private void ApplyChangeMaterials(List<StructureModelNames> models)
        {
            MaterialOverrides.SetChangeMaterialActive(ProfileInUse);
            bool any = false;
            foreach (KeyValuePair<int, ModelRules> pair in FullStructureRules.Entries)
                if (pair.Value.HasChanges) any = true;
            if (!any) return;

            // 材質の実体 → それを使うモデルです (共有している別のキーを数えるため)。
            var owners = new Dictionary<object, List<int>>(new ReferenceComparer());
            foreach (StructureModelNames names in models)
            {
                MaterialInfo[] materials = names.Model.Materials;
                if (materials is null) continue;
                foreach (MaterialInfo material in materials)
                {
                    if (material?.Src is null) continue;
                    if (!owners.TryGetValue(material.Src, out List<int> list)) owners.Add(material.Src, list = new List<int>());
                    if (!list.Contains(names.ModelId)) list.Add(names.ModelId);
                }
            }

            int changed = 0, alphas = 0;
            var sharedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<int, ModelRules> pair in FullStructureRules.Entries)
            {
                ModelRules rules = pair.Value;
                if (!rules.HasChanges || pair.Key < 0 || pair.Key >= models.Count) continue;
                StructureModelNames names = models[pair.Key];
                MaterialInfo[] materials = names.Model.Materials;
                if (materials is null) continue;
                for (int i = 0; i < materials.Length; i++)
                {
                    ChangeFields change = rules.GetChange(i);
                    if (change is null || change.IsEmpty || materials[i] is null) continue;
                    if (!MaterialOverrides.SetChangeMaterial(materials[i], change, out bool conflict)) continue;
                    changed++;
                    if (change.Alpha != null) alphas++;
                    if (conflict)
                        Log.Write($"路線の指定: 「{names.Keys[0]}」の材質 {i} は、ほかのモデルと共有している材質で、別の ChangeMaterial・ChangeAlpha が当たっています。後の指定を使います。");
                    if (owners.TryGetValue(materials[i].Src, out List<int> users))
                        foreach (int other in users)
                            if (other != names.ModelId) foreach (string key in models[other].Keys) sharedKeys.Add(key);
                }
            }
            if (changed == 0) return;
            Log.Write($"路線の指定: ChangeMaterial・ChangeAlpha で材質 {changed} 面を書き換えます (うち ChangeAlpha {alphas} 面)。"
                + (sharedKeys.Count > 0 ? $"BVE が同じ材質を共有している別のキー {sharedKeys.Count} 件にも及びます。" : string.Empty)
                + (ProfileInUse ? string.Empty : "いまは RouteProfile = off なので当てていません。"));
        }

        // ---- 毎フレーム -----------------------------------------------------------------------

        /// <summary>
        /// フレームの描き始めに、自列車の距離程で区間の値を求め、ChangeAlpha のアルファを書き直します。確保しません。
        /// 例外が起きたら、そのシナリオでは路線の指定だけを止めます (影の描画は続けます。仕様 12.1)。
        /// </summary>
        private void UpdateProfileFrame()
        {
            if (ProfileFailed) return;
            try
            {
                UpdateTrainZone();
                if (ProfileInUse && MaterialOverrides.AlphaCount > 0)
                {
                    var inputs = new AlphaInputs
                    {
                        SunSin = AlphaSunSin(),
                        NightFactor = Renderer.SceneNightFactor,
                        Underground = EffectiveUnderground(),
                    };
                    float threshold = Settings.CastFromTranslucent ? 0.05f : Settings.AlphaThreshold;
                    // 影を落とすかどうかの境をまたいだ面があれば、その面を持つ物が範囲にかかる影マップを描き直します。
                    if (MaterialOverrides.UpdateAlphas(inputs, threshold)) Renderer.InvalidateForAlphaChange();
                }
            }
            catch (Exception ex)
            {
                StopProfile("路線の指定の処理で例外が起きました。", ex);
            }
        }

        /// <summary>
        /// 自列車の距離程と速さで区間の値を求めます (仕様 6.7 の 1、2)。速さは前のフレームとの差から求め、100 m を超えて動いたフレームは
        /// ジャンプとして数えず、0〜200 km/h に収めます。区間の表が無いか、路線の指定を使っていなければ、区間の外の値です。
        /// </summary>
        private void UpdateTrainZone()
        {
            ZoneOverlay overlay = Session?.Overlay;
            ZoneJumped = false;
            if (overlay is null || !ProfileInUse || !BveHacker.IsScenarioCreated)
            {
                TrainZoneValid = false;
                LastZoneLocation = double.NaN;
                TrainLocation = double.NaN;
                TrainBlockIndex = -1;
                return;
            }

            VehicleLocation vehicle = BveHacker.Scenario.VehicleLocation;
            double location = vehicle.Location;
            long now = Stopwatch.GetTimestamp();
            if (!double.IsNaN(LastZoneLocation))
            {
                double seconds = (now - LastZoneTicks) / (double)Stopwatch.Frequency;
                double moved = Math.Abs(location - LastZoneLocation);
                if (moved <= ZoneOverlay.JumpDistance && seconds > 1e-4) ZoneSpeed = Math.Min(moved / seconds, 200 / 3.6);
                ZoneJumped = moved > ZoneOverlay.JumpDistance;
            }
            LastZoneLocation = location;
            LastZoneTicks = now;
            TrainLocation = location;
            overlay.Evaluate(location, ZoneSpeed, ref TrainZone);
            TrainZoneValid = true;
            // RouteDebug のときは、区間の出入りをログに書きます (仕様 13.2)。文字列は出入りがあったときだけ作ります。
            if (Settings.RouteDebug) LogZoneTransitions(overlay);

            // ブロックごとに光を求めるときは、自列車のいるブロックの番号と起点も読みます (仕様 6.7 の 12)。
            if (overlay.HasBlockLight) ReadTrainBlock(vehicle, location);
            else TrainBlockIndex = -1;
        }

        /// <summary>
        /// 地下の度合い U です。SunProbe の判定 (地上らしさ) に、自列車の位置の区間の Underground (K、C) を重ねます (仕様 6.7 の 3)。
        /// 区間が無ければ SunProbe の判定のままです。
        /// </summary>
        private float EffectiveUnderground()
        {
            float above = Renderer.ProbeAbove;
            return TrainZoneValid ? MaterialAlpha.Underground(above, TrainZone.SunlitK, TrainZone.SunlitC) : MaterialAlpha.Underground(above, 1, 0);
        }

        /// <summary>
        /// 路線の指定に色・明るさ・暗いトンネルの区間があれば、次の描画で、色の補正と局所光の面とシェーダーを先に用意させます (仕様 1.3)。
        /// シナリオを読み込んだあとの最初のフレームと、装置を作り直したあとの最初のフレームに呼びます。最初の坑口で引っかからないようにするためです。
        /// </summary>
        private void RequestProfilePrewarm()
        {
            ZoneOverlay overlay = Session?.Overlay;
            if (overlay is null || !ProfileInUse) return;
            if (overlay.HasScreenGrade || overlay.HasDarkZone) Renderer.RequestPrewarm();
        }

        /// <summary>
        /// ChangeAlpha の昼夜に使う sin(太陽の高さ) です。季節 (SunSeason) を選んでいればその太陽、選んでいなければシナリオの時刻と
        /// 春分・秋分の太陽 (赤緯 0 度) で求めます。場所 (緯度と経度、UTC との差) は、路線の指定の Sun{} で決まっていればその値、
        /// 無ければ BveShadow.ini の値です。時刻が分からなければ NaN (昼とみなします) です。
        /// </summary>
        private float AlphaSunSin()
        {
            double hours = ReadSceneHours();
            if (double.IsNaN(hours)) return float.NaN;
            // 時計 (標準時) を太陽の時刻に直し、南半球ではその場所の季節に直します。描画側 (季節の太陽) と同じ式です。
            // SunNorthMode = legacy では、今までどおり BveShadow.ini の場所で、南半球でも季節を直しません。
            bool legacy = Settings.SunNorthMode == ShadowSettings.SunNorthLegacy;
            Core.Sun.SunSite site = legacy ? null : Site;
            if (site != null)
            {
                double location = LastFrameLocation;
                return MaterialAlpha.SunSin(hours, Settings.SunDeclination, site.LatitudeAt(location), site.LongitudeAt(location), 15 * site.UtcOffsetHours);
            }
            return MaterialAlpha.SunSin(hours, Settings.SunDeclination, Settings.SunLatitude, Settings.SunLongitude, Settings.TimeZoneMeridian, legacy);
        }

        // ---- 入り切り -----------------------------------------------------------------------

        /// <summary>運転中の切り替えのあとで、実効の RouteProfile が変わっていれば当て直します。</summary>
        private void UpdateProfileActivation()
        {
            bool wanted = Settings.RouteProfile != "off" && !ProfileFailed;
            if (wanted != ProfileInUse) ApplyProfileActivation(wanted);
        }

        /// <summary>
        /// 路線の指定を入り切りします (仕様 9.4): 区間の表を使うか、ストラクチャーの表を L3 だけのものと切り替えて作り済みの面に当て直し、
        /// ChangeMaterial と ChangeAlpha を当てるか戻し、取っておいた影マップを捨てます。Transparent の増減は開き直したときに反映します。
        /// </summary>
        private void ApplyProfileActivation(bool on)
        {
            ProfileInUse = on;
            TrainZoneValid = false;
            LastZoneLocation = double.NaN;
            try
            {
                if (NamesReady) Cache.Reconfigure(ActiveStructureRules);
                MaterialOverrides.SetChangeMaterialActive(on);
                if (NamesReady) Cache.RefreshMaterialCopies();
            }
            catch (Exception ex)
            {
                Log.Write("路線の指定の入り切りで、ストラクチャーの扱いを当て直せませんでした。", ex);
            }
            Renderer.InvalidateCascadeCache();

            if (!on)
            {
                Log.Write("路線の指定を止めました。BveShadow.rules.txt の指定だけを使います。");
            }
            else if (Session != null && Session.Files.Count > 0)
            {
                Log.Write("路線の指定を使います。");
            }
            else if (FileSettings.RouteProfile == "off")
            {
                Log.Write("路線の指定を入れましたが、BveShadow.ini の RouteProfile = off なので、このシナリオでは路線の指定のファイルを読んでいません (ファイルを読むかは ini の RouteProfile で決まります)。");
            }
            else
            {
                Log.Write("路線の指定を入れました (このシナリオに当たる路線の指定のファイルはありません)。");
            }
            if (!ReferenceEquals(FullStructureRules, LegacyStructureRules) && (FullStructureRules.HasTransparent || LegacyStructureRules.HasTransparent))
                Log.Write("Transparent の指定の増減は、シナリオを開き直したときに反映します。");
        }

        /// <summary>走行中の例外で、そのシナリオでは路線の指定を止めます。</summary>
        private void StopProfile(string message, Exception ex)
        {
            ProfileFailed = true;
            Log.Write(message + " このシナリオでは路線の指定を止めます (影の描画は続けます)。", ex);
            try
            {
                if (ProfileInUse) ApplyProfileActivation(false);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>シナリオを閉じたときに、路線の指定の状態を捨てます。読み込み中の記録は、次のマップの読み込みで始め直します。</summary>
        private void ResetProfileSession()
        {
            MaterialOverrides.RestoreAll();
            Session = null;
            FullStructureRules = StructureRuleTable.Empty;
            LegacyStructureRules = StructureRuleTable.Empty;
            TrainZoneValid = false;
            LastZoneLocation = double.NaN;
            ZoneSpeed = 0;
            ProfileFailed = false;
            ProfileInUse = Settings.RouteProfile != "off";
            Renderer.SceneLightOverride = null;
            Renderer.RouteBaseLight = null;
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
