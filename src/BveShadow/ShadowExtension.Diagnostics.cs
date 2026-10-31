using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using SlimDX.Direct3D9;

using BveTypes.ClassWrappers;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Rendering;

using NVector3 = System.Numerics.Vector3;

namespace BveShadow
{
    /// <summary>
    /// 路線の指定の調査の出力です (仕様 13.1、13.2、13.4)。
    /// - 読み込み時: Structure ごとの当たりをログに書きます。RouteDebug なら diagnostics\structures-&lt;日時&gt;.csv も書きます。
    /// - 毎フレーム (RouteDebug): 区間の出入りと、地下の区間で描いた灯りらしい材質のうち光源にしていないものを、ログに 1 回ずつ書きます。
    /// - 調査データ (capture.request、AutoCapture): scene.txt に、区間の重み、自列車の位置の値、ブロックごとの光の一覧を書きます。
    /// 毎フレームの経路は確保しません (文字列は、書くときにだけ作ります)。
    /// </summary>
    internal sealed partial class ShadowExtension
    {
        /// <summary>灯りらしいテクスチャの名前に含まれる語です (仕様 13.2)。トンネル灯の指定漏れを見つけるのに使います。</summary>
        private static readonly string[] LampWords = { "light", "lamp", "keikou" };

        /// <summary>地下の区間で描いた物を調べる間隔 [フレーム] です。</summary>
        private const int LampCheckInterval = 30;

        /// <summary>調査データを保存するフレームの、ブロックごとの光の記録です。</summary>
        private struct BlockLightRecord
        {
            /// <summary>ブロックの番号です。−1 は番号が分からない設定、−2 はほかの列車です。</summary>
            public int Block;
            public double Location;
            public float Dim;
            public float Flat;

            /// <summary>そのブロック (ほかの列車ならその列車) の距離程で求めたかどうかです。偽なら自列車の値です。</summary>
            public bool FromBlock;

            public NVector3 Diffuse;
            public NVector3 Ambient;
        }

        private readonly BlockLightRecord[] BlockLightRecords = new BlockLightRecord[256];
        private int BlockLightRecordCount;

        /// <summary>灯りらしいテクスチャを貼った材質です (RouteDebug)。</summary>
        private struct LampCandidate
        {
            public int Material;
            public string Texture;
        }

        /// <summary>ModelId → 灯りらしい材質です。RouteDebug のときだけ、最初の描画フレームで作ります。</summary>
        private Dictionary<int, LampCandidate[]> LampCandidates;

        /// <summary>知らせた (モデル, 材質) です。キーと番号ごとに 1 回だけ書きます。</summary>
        private readonly HashSet<long> ReportedLamps = new HashSet<long>();
        private int LampCheckCountdown;

        // ---- 調査データ (scene.txt) -------------------------------------------------------------

        /// <summary>そのブロックに当てた光を控えます。保存するフレームでだけ呼びます。配列は使い回すので確保しません。</summary>
        private void RecordBlockLight(int block, double location, float dim, float flat, in LightColors applied, bool fromBlock)
        {
            if (BlockLightRecordCount >= BlockLightRecords.Length) return;
            BlockLightRecords[BlockLightRecordCount++] = new BlockLightRecord
            {
                Block = block,
                Location = location,
                Dim = dim,
                Flat = flat,
                FromBlock = fromBlock,
                Diffuse = applied.Diffuse,
                Ambient = applied.Ambient,
            };
        }

        /// <summary>調査データを保存したときのログに添える、短いまとめです (マップ、距離程、重みのある Zone)。</summary>
        private string DescribeProfileSummary()
        {
            ProfileSession session = Session;
            var text = new StringBuilder();
            text.Append("マップ ").Append(session?.MapPath ?? PathPattern.Normalize(SelectedMapPath()) ?? "(分かりません)");
            double location = ReportLocation();
            if (!double.IsNaN(location)) text.Append($"、距離程 {location:0.0} m");
            ZoneOverlay overlay = session?.Overlay;
            if (overlay != null && TrainZoneValid)
            {
                var parts = new List<string>();
                for (int i = 0; i < overlay.ZoneCount; i++)
                {
                    float weight = overlay.LastWeight(i);
                    if (weight > 0) parts.Add($"{overlay.ZoneName(i)} {weight:0.00}");
                }
                text.Append("、区間 ").Append(parts.Count == 0 ? "なし" : string.Join("・", parts));
            }
            else
            {
                text.Append(session is null || session.Files.Count == 0 ? "、路線の指定なし" : "、区間の表なし");
            }
            if (!ProfileInUse) text.Append(" (路線の指定は切ってあります)");
            if (Renderer.SkippedSunShadows) text.Append("、影マップを省く芯");
            return text.ToString();
        }

        /// <summary>
        /// scene.txt に書く、路線の指定の様子です (仕様 13.4): マップのパス、距離程、Zone ごとの重み、K_U・C_U・S・D・TunnelAmbient、
        /// 最終の色温度と Tint、明るさ、FlatLight、芯と作り直しの段、ブロックごとの光の一覧 (番号、距離程、dim、flat)。
        /// </summary>
        private string DescribeProfileForCapture()
        {
            var text = new StringBuilder();
            ProfileSession session = Session;
            text.AppendLine("路線の指定 (仕様 13.4):");
            text.AppendLine($"  マップ: {session?.MapPath ?? PathPattern.Normalize(SelectedMapPath()) ?? "(分かりません)"}");
            if (session is null)
            {
                text.AppendLine($"  このシナリオでは路線の指定のファイルを読んでいません (BveShadow.ini の RouteProfile = {FileSettings.RouteProfile})。");
            }
            else if (session.Files.Count == 0)
            {
                text.AppendLine("  このシナリオに当たる路線の指定のファイルはありません。");
            }
            else
            {
                var files = new List<string>();
                foreach (RouteProfileFile file in session.Files) files.Add($"{file.FileName} ({ProfileCatalog.LayerName(file.Layer)}、{file.EncodingName})");
                text.AppendLine("  使うファイル: " + string.Join("、", files));
            }
            text.AppendLine($"  路線の指定: {(ProfileInUse ? "使っています" : "切ってあります")}{(ProfileFailed ? " (走行中の例外で止めました)" : string.Empty)}、"
                + $"RouteWhiteBalance {Settings.RouteWhiteBalance:0.##}、RouteLight {Settings.RouteLight:0.##}");

            double location = ReportLocation();
            text.AppendLine($"  距離程: {(double.IsNaN(location) ? "(分かりません)" : location.ToString("0.0") + " m")}、速さ {ZoneSpeed * 3.6:0} km/h");

            ZoneOverlay overlay = session?.Overlay;
            if (overlay != null && TrainZoneValid)
            {
                var parts = new List<string>();
                for (int i = 0; i < overlay.ZoneCount; i++) parts.Add($"{overlay.ZoneName(i)} {overlay.LastWeight(i):0.000}");
                text.AppendLine("  Zone の重み (重ねる順): " + string.Join("、", parts));
            }
            else
            {
                text.AppendLine("  Zone の重み: 区間の表がありません (区間の外の値です)。");
            }

            ZoneState zone = Renderer.Zone;
            TrainFrame frame = FrameValues;
            text.AppendLine($"  地上らしさ: SunProbe の判定 {FrameProbeAbove:0.000}、K_U {zone.SunlitK:0.000}、C_U {zone.SunlitC:0.000} → 地下の度合い U {frame.Underground:0.000}");
            text.AppendLine($"  駅らしさ: S {frame.Station:0.000} (K_S {zone.PlatformK:0.000}、C_S {zone.PlatformC:0.000})");
            text.AppendLine($"  暗さ: D {frame.Dark:0.000} (ini の TunnelLighting = {Settings.TunnelLighting}{(frame.RouteDark ? "、路線の指定の値" : string.Empty)})、"
                + $"局所光のトンネルの度合い {frame.TunnelLight:0.000}");
            string zoneAmbient = float.IsNaN(zone.TunnelAmbient) ? "なし" : zone.TunnelAmbient.ToString("0.000");
            string iniAmbient = Settings.TunnelAmbientIsAuto ? "auto" : Settings.TunnelAmbient.ToString("0.000");
            text.AppendLine($"  TunnelAmbient: 区間 {zoneAmbient}、ini {iniAmbient}、使う値 {BlockLight.TunnelAmbient(in TrainLightSample, in LightParams, frame.RouteDark):0.000}");
            ColorGradeInputs grade = frame.Grade;
            text.AppendLine($"  画面の色: {grade.Kelvin:0} K、Tint {grade.Tint:0.000}、明るさ ×{grade.ExposureGain:0.000} (区間の Exposure {zone.Exposure:0.00} EV)、"
                + $"彩度 ×{grade.SaturationScale:0.000}、コントラスト ×{grade.ContrastScale:0.000}、Bloom ×{grade.BloomScale:0.000}");
            text.AppendLine($"  FlatLight: 自列車の区間 {zone.FlatLight:0.000} (ブロックの光には × RouteLight)");
            text.AppendLine($"  濃さ: 太陽の影 {frame.ShadowStrength:0.000}、AO {frame.AoStrength:0.000}、まぶしさ ×{frame.GlareScale:0.000}、局所光 ×{frame.LocalLightScale:0.000}");
            int stage = Renderer.CascadeResumeStage;
            text.AppendLine($"  影マップを省く芯: {(zone.SunlessCore ? "芯の中" : "芯の外")} (描画は{(Renderer.SkippedSunShadows ? "太陽の影マップを省きました" : "省いていません")})、"
                + $"作り直し {(stage >= 0 ? $"カスケード {stage} から" : "していません")}");

            text.AppendLine($"  ブロックごとの光: {(PerBlockLight ? "ブロックごとに求めました" : "画面全体で自列車の値です")}、自列車のブロック {TrainBlockIndex}、"
                + $"ブロックの長さ {(BlockLengthOk ? "25 m に合っています" : "25 m に合いません")}、設定 {BlockLightRecordCount} 回");
            if (BlockLightRecordCount > 0)
            {
                text.AppendLine("    番号    距離程 [m]   dim     flat    直射光 (Diffuse)       空の光 (Ambient)");
                for (int i = 0; i < BlockLightRecordCount; i++)
                {
                    BlockLightRecord r = BlockLightRecords[i];
                    string block = r.Block == -2 ? "列車" : r.Block < 0 ? "−" : r.Block.ToString();
                    string where = r.FromBlock ? $"{r.Location,10:0.0}" : $"{"(自列車)",10}";
                    text.AppendLine($"    {block,6}  {where}   {r.Dim:0.000}   {r.Flat:0.000}   {Rgb(r.Diffuse)}   {Rgb(r.Ambient)}");
                }
                if (BlockLightRecordCount >= BlockLightRecords.Length) text.AppendLine($"    (記録は {BlockLightRecords.Length} 回までです)");
            }
            return text.ToString();
        }

        private static string Rgb(NVector3 v) => $"{v.X:0.000} {v.Y:0.000} {v.Z:0.000}";

        /// <summary>自列車の距離程です。区間の表が無いときも、調査の出力のために BVE から読みます。</summary>
        private double ReportLocation()
        {
            if (!double.IsNaN(TrainLocation)) return TrainLocation;
            try
            {
                return BveHacker.IsScenarioCreated ? BveHacker.Scenario.VehicleLocation.Location : double.NaN;
            }
            catch (Exception)
            {
                return double.NaN;
            }
        }

        // ---- RouteDebug: 区間の出入り ----------------------------------------------------------

        /// <summary>区間の出入り (入った・出た、芯に入った・出た) をログに書きます (仕様 13.2)。</summary>
        private static void LogZoneTransitions(ZoneOverlay overlay)
        {
            while (overlay.TryGetTransition(out string text)) Log.Write("路線の指定: " + text);
        }

        // ---- 読み込み時: Structure ごとの当たり ----------------------------------------------------

        /// <summary>
        /// 路線の指定の Structure ごとに、当たったキーとモデルと材質の数をログに書きます (仕様 13.1)。rules.txt (L3) の行は書きません。
        /// テクスチャで選ぶ指定があって .x を読めるときは、当てた材質のテクスチャの名前も添えます。
        /// </summary>
        private static void LogStructureHits(List<StructureKeyInfo> keys, List<LayerSpecs> layers, string mapPath,
            Func<string, XMaterialTable> xTables, Func<int, int> materialCount)
        {
            Func<int, int, string> textureOf = null;
            if (xTables != null)
            {
                var files = ModelXFiles(keys);
                textureOf = (id, material) =>
                {
                    XMaterialTable table = files.TryGetValue(id, out string path) ? xTables(path) : null;
                    return table != null && material < table.Count ? table[material].TextureFile : null;
                };
            }
            foreach (LayerSpecs layer in layers)
            {
                if (layer.Layer == ProfileLayer.L3Rules) continue;
                foreach (StructureSpec spec in layer.Specs)
                {
                    string line = StructureHitReport.Describe(spec, layer.Layer, keys, mapPath, xTables, materialCount, textureOf);
                    if (line != null) Log.Write("路線の指定: " + line);
                }
            }
        }

        /// <summary>モデル (ModelId) ごとの、最初に分かった .x のパスです。</summary>
        private static Dictionary<int, string> ModelXFiles(List<StructureKeyInfo> keys)
        {
            var files = new Dictionary<int, string>();
            foreach (StructureKeyInfo key in keys)
                if (key.XPath != null && !files.ContainsKey(key.ModelId)) files.Add(key.ModelId, key.XPath);
            return files;
        }

        // ---- RouteDebug: structures.csv と灯りらしい材質 -------------------------------------------

        /// <summary>
        /// diagnostics\structures-&lt;日時&gt;.csv を書き (仕様 13.2)、灯りらしいテクスチャの材質を集めます。RouteDebug のときだけ、最初の描画フレームで呼びます。
        /// 列は、キー、共有しているキー、リスト、.x、材質番号、アルファ 0 の印、テクスチャ、Diffuse、Emissive、最終の扱い、効いた指定です。
        /// テクスチャの名前は .x を読んで決めます (材質の数が BVE の読んだものと合わない .x では空にします)。
        /// </summary>
        private void WriteRouteDebugStructures(List<StructureModelNames> models, List<StructureKeyInfo> keys)
        {
            LampCandidates = new Dictionary<int, LampCandidate[]>();
            ReportedLamps.Clear();
            Dictionary<int, string> xFiles = ModelXFiles(keys);
            var csv = new StringBuilder();
            csv.AppendLine("key,shared_keys,list,x_file,material,alpha_zero,texture,diffuse,emissive,treatment,source");
            IStructureRules rules = ActiveStructureRules;
            foreach (StructureModelNames names in models)
            {
                MaterialInfo[] materials = names.Model.Materials;
                if (materials is null) continue;
                string key = names.Keys.Count > 0 ? names.Keys[0] : string.Empty;
                string shared = names.Keys.Count > 1 ? string.Join(" ", names.Keys.GetRange(1, names.Keys.Count - 1)) : string.Empty;
                StructureKeyLists.TryGetValue(key, out string listPath);
                xFiles.TryGetValue(names.ModelId, out string xPath);
                XMaterialTable table = null;
                if (xPath != null && XMaterialTable.TryRead(xPath, out XMaterialTable read, out _) && read.Count == materials.Length) table = read;

                ModelRules modelRules = rules.Get(names.ModelId);
                string sources = string.Join(" ", modelRules.Sources);
                var lamps = new List<LampCandidate>();
                for (int i = 0; i < materials.Length; i++)
                {
                    MaterialInfo info = materials[i];
                    if (info is null) continue;
                    Material material = MaterialOverrides.Original(info);
                    string texture = table?[i].TextureFile ?? (info.Texture != null ? "(あり)" : string.Empty);
                    ShadowFlags flags = modelRules.ToFlags(i) | modelRules.ToModelFlags();
                    ChangeFields change = modelRules.GetChange(i);
                    string treatment = (flags == ShadowFlags.None ? "自動" : flags.ToString().Replace(", ", " "))
                        + (change is null || change.IsEmpty ? string.Empty : " / " + change);
                    string changeSources = change is null || change.IsEmpty ? string.Empty : ChangeSources(change);
                    csv.AppendLine(string.Join(",",
                        Csv(key), Csv(shared), Csv(listPath), Csv(xPath), i.ToString(), material.Diffuse.Alpha <= 0 ? "alpha0" : string.Empty, Csv(texture),
                        Csv($"{material.Diffuse.Red:0.###} {material.Diffuse.Green:0.###} {material.Diffuse.Blue:0.###} {material.Diffuse.Alpha:0.###}"),
                        Csv($"{material.Emissive.Red:0.###} {material.Emissive.Green:0.###} {material.Emissive.Blue:0.###}"),
                        Csv(treatment), Csv((sources + " " + changeSources).Trim())));

                    if (table != null && LooksLikeLamp(table[i].TextureFile)) lamps.Add(new LampCandidate { Material = i, Texture = table[i].TextureFile });
                }
                if (lamps.Count > 0) LampCandidates[names.ModelId] = lamps.ToArray();
            }

            try
            {
                Directory.CreateDirectory(Capture.FolderPath);
                string path = Path.Combine(Capture.FolderPath, "structures-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv");
                File.WriteAllText(path, csv.ToString(), new UTF8Encoding(true));
                Log.Write($"路線の指定 (RouteDebug): ストラクチャーと材質の一覧を書きました: {path}");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Write("路線の指定 (RouteDebug): ストラクチャーと材質の一覧を書けませんでした。", ex);
            }
        }

        private static string ChangeSources(ChangeFields change)
        {
            var sources = new List<string>();
            foreach (ChangeField field in (ChangeField[])Enum.GetValues(typeof(ChangeField)))
            {
                string source = change.SourceOf(field);
                if (!string.IsNullOrEmpty(source) && !sources.Contains(source)) sources.Add(source);
            }
            return string.Join(" ", sources);
        }

        private static bool LooksLikeLamp(string texture)
        {
            if (string.IsNullOrEmpty(texture)) return false;
            string name = Path.GetFileName(texture);
            foreach (string word in LampWords)
                if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static string Csv(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (value.IndexOf(',') < 0 && value.IndexOf('"') < 0 && value.IndexOf('\n') < 0) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>
        /// Underground の区間を走っている間に描いた物のうち、テクスチャの名前に light・lamp・keikou を含み、光源に指定していない材質を、
        /// キーと番号ごとに 1 回ログに書きます (仕様 13.2。トンネル灯の指定漏れを見つけるため)。RouteDebug のときだけ、30 フレームに 1 回調べます。
        /// 文字列は書くときにだけ作ります。
        /// </summary>
        private void CheckUndergroundLamps()
        {
            if (LampCandidates is null || LampCandidates.Count == 0 || !ProfileInUse || !TrainZoneValid) return;
            if (--LampCheckCountdown > 0) return;
            LampCheckCountdown = LampCheckInterval;
            // Underground = yes の区間の重みが半分を超えた所だけを調べます (K_U と C_U がどちらも小さい所)。
            if (TrainZone.SunlitK >= 0.5f || TrainZone.SunlitC >= 0.5f) return;

            IReadOnlyList<DrawRecord> draws = Recorder.Draws;
            for (int d = 0; d < draws.Count; d++)
            {
                ModelInfo model = draws[d].Model;
                if (model is null || model.ModelId < 0) continue;
                if (!LampCandidates.TryGetValue(model.ModelId, out LampCandidate[] lamps)) continue;
                SubsetInfo[] subsets = model.Subsets;
                for (int c = 0; c < lamps.Length; c++)
                {
                    int material = lamps[c].Material;
                    for (int s = 0; s < subsets.Length; s++)
                    {
                        SubsetInfo subset = subsets[s];
                        if (subset.Index != material || subset.IsLightSource || subset.IsHidden) continue;
                        long reported = ((long)model.ModelId << 20) | (uint)material;
                        if (!ReportedLamps.Add(reported)) break;
                        string texture = Path.GetFileName(lamps[c].Texture);
                        Log.Write($"路線の指定 (RouteDebug): 地下の区間 ({TrainLocation:0} m) で、光源に指定していない灯りらしい材質を描きました: "
                            + $"「{model.Name}」の材質 {material} ({texture})。トンネル灯なら Structure \"{model.Name}\"{{ LightSource = {material}; }} "
                            + $"か、テクスチャで LightSource = \"{texture}\"; と書きます。");
                        break;
                    }
                }
            }
        }
    }
}
