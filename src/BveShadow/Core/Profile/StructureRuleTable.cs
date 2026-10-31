using System;
using System.Collections.Generic;

namespace BveShadow.Core.Profile
{
    /// <summary>1 つの層の Structure の指定です。層の中のファイルの順、ファイルの中で書いた順に並べます。</summary>
    public sealed class LayerSpecs
    {
        public LayerSpecs(ProfileLayer layer, IEnumerable<StructureSpec> specs)
        {
            Layer = layer;
            var list = new List<StructureSpec>();
            if (specs != null) foreach (StructureSpec spec in specs) if (spec != null) list.Add(spec);
            Specs = list;
        }

        public ProfileLayer Layer { get; }

        public IReadOnlyList<StructureSpec> Specs { get; }

        /// <summary>ファイルの順に、各ファイルの Structure を並べた層を作ります。</summary>
        public static LayerSpecs FromFiles(ProfileLayer layer, IEnumerable<RouteProfileFile> files)
        {
            var specs = new List<StructureSpec>();
            if (files != null)
                foreach (RouteProfileFile file in files)
                    if (file != null) specs.AddRange(file.Structures);
            return new LayerSpecs(layer, specs);
        }
    }

    /// <summary>
    /// ストラクチャーと材質の表です (仕様 7 章)。層ごとの Structure の指定を、マップのキーとモデルに当てて、
    /// モデルごとの扱い (<see cref="ModelRules"/>) にまとめます。シナリオの読み込み時に 1 回だけ作り、描画中は引くだけです。
    ///
    /// 合成の決まり (仕様 7.6):
    /// - 同じ層の中では、書いた旗を全部重ねます。食い違ったときは今の実装と同じく、「しない」が「必ず」に、
    ///   NotLightSource が LightSource に、BVE のまま (NoHardCutout) が硬く (HardCutout) に勝ちます (旗を使う側で決まります)。
    ///   AutoShadow は旗を立てないので、同じ層で何も書いていない軸だけが自動になります。
    /// - 層をまたぐときは、上の層が何か書いた軸だけ、下の層の値を置き換えます。AutoShadow は「自動」と書いたことになります。
    /// - ChangeMaterial は欄ごとに、上の層、同じ層なら後に書いた物が勝ちます。RestoreMaterial は下の層の欄をすべて消します。
    ///   ChangeAlpha は ChangeMaterial の欄の 1 つ (Alpha) として同じ決まりで合わせます (RestoreMaterial で一緒に消えます)。
    /// - BVE が同じモデルを使い回す複数のキーには、そのどれかに当たった指定を全部合わせて当てます。キーごとに見て食い違えば警告します。
    /// </summary>
    public sealed class StructureRuleTable : IStructureRules
    {
        /// <summary>材質の数が分からないモデルで、表に持つ材質番号の上限です (書いた番号の最大 + 1 で表を作ります)。</summary>
        public const int MaxUnknownMaterials = 1024;

        /// <summary>何の指定も無い表です。</summary>
        public static readonly StructureRuleTable Empty = new StructureRuleTable();

        private readonly Dictionary<int, ModelRules> Models = new Dictionary<int, ModelRules>();

        private StructureRuleTable()
        {
        }

        public ModelRules Get(int modelId) => Models.TryGetValue(modelId, out ModelRules rules) ? rules : ModelRules.Empty;

        public bool HasTransparent { get; private set; }

        /// <summary>何かの指定が当たったモデルの数です。</summary>
        public int Count => Models.Count;

        /// <summary>このマップで使った (Map の条件と ExcludeMap で外れなかった、誤りの無い) Structure の数です。</summary>
        public int SpecCount { get; private set; }

        /// <summary>指定が当たったモデルです (調査の出力用)。</summary>
        public IReadOnlyDictionary<int, ModelRules> Entries => Models;

        /// <summary>
        /// 表を作ります。
        /// </summary>
        /// <param name="keys">マップが読み込んだストラクチャーのキーです。</param>
        /// <param name="layers">層ごとの Structure です (L1、L2、L3 = ShadowRules.ToStructureSpecs()、L4)。層の弱い順に並べ直します。同じ層が続けば 1 つの層として扱います。</param>
        /// <param name="mapPath">実際に読み込んだマップのパスです。Map ブロックと ExcludeMap の判定に使います (null なら Map ブロックの中の指定は使いません)。</param>
        /// <param name="xTables">.x のパスから材質の並びを返します。テクスチャで材質を選ぶのに使います。読めない .x や、BVE の読んだ材質と合わない .x は null を返します。</param>
        /// <param name="materialCount">モデル (ModelId) の材質の数を返します。分からなければ負の数を返します。</param>
        /// <param name="diag">警告と情報を書く先です。</param>
        public static StructureRuleTable Build(IReadOnlyList<StructureKeyInfo> keys, IReadOnlyList<LayerSpecs> layers, string mapPath,
            Func<string, XMaterialTable> xTables, Func<int, int> materialCount, ProfileDiagnostics diag)
        {
            var builder = new Builder(PathPattern.Normalize(mapPath), xTables, materialCount, diag ?? new ProfileDiagnostics());
            return builder.Run(keys, layers);
        }

        /// <summary>このマップで使う 1 つの Structure です。</summary>
        private sealed class UsedSpec
        {
            public StructureSpec Spec;
            public ProfileLayer Layer;

            /// <summary>層の順位です (弱い層ほど小さい)。同じ値の指定が同じ層です。</summary>
            public int Rank;

            /// <summary>どれかのキーに当たったかどうかです (何にも当たらない Structure を知らせるため)。</summary>
            public bool Hit;

            /// <summary>ログに出す場所 ("ファイル名:行") です。</summary>
            public string Source;
        }

        /// <summary>1 つのモデルに当たった Structure と、当たったキーです。</summary>
        private struct Hit
        {
            public UsedSpec Used;

            /// <summary>モデルのキーのうち、この Structure に当たったものの印です。</summary>
            public bool[] Keys;

            public bool AllKeys;
        }

        private sealed class Builder
        {
            private static readonly MaterialSelector AllMaterials = new MaterialSelector { All = true };

            private readonly string MapPath;
            private readonly Func<string, XMaterialTable> XTables;
            private readonly Func<int, int> MaterialCount;
            private readonly ProfileDiagnostics Diag;
            private readonly HashSet<string> Reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public Builder(string mapPath, Func<string, XMaterialTable> xTables, Func<int, int> materialCount, ProfileDiagnostics diag)
            {
                MapPath = mapPath;
                XTables = xTables;
                MaterialCount = materialCount;
                Diag = diag;
            }

            public StructureRuleTable Run(IReadOnlyList<StructureKeyInfo> keys, IReadOnlyList<LayerSpecs> layers)
            {
                var table = new StructureRuleTable();
                List<UsedSpec> used = CollectSpecs(layers);
                table.SpecCount = used.Count;
                if (used.Count == 0 || keys is null) return table;

                // キーをモデルごとにまとめます (最初に出てきた順)。
                var groups = new Dictionary<int, List<StructureKeyInfo>>();
                var order = new List<int>();
                foreach (StructureKeyInfo key in keys)
                {
                    if (key is null) continue;
                    if (!groups.TryGetValue(key.ModelId, out List<StructureKeyInfo> list))
                    {
                        list = new List<StructureKeyInfo>();
                        groups.Add(key.ModelId, list);
                        order.Add(key.ModelId);
                    }
                    list.Add(key);
                }

                foreach (int modelId in order)
                {
                    List<StructureKeyInfo> modelKeys = groups[modelId];
                    List<Hit> hits = FindHits(used, modelKeys);
                    if (hits.Count == 0) continue;

                    ModelRules rules = Compose(modelId, modelKeys, hits, true);
                    if (modelKeys.Count > 1) CheckSharedKeys(modelId, modelKeys, hits);
                    if (rules.IsEmpty) continue;
                    table.Models[modelId] = rules;
                    if (rules.HasTransparent) table.HasTransparent = true;
                }

                // rules.txt (L3) はすべての路線に当てる指定なので、当たらなくても知らせません。
                foreach (UsedSpec spec in used)
                    if (!spec.Hit && spec.Layer != ProfileLayer.L3Rules)
                        Diag.Info(spec.Spec.SourceFile, spec.Spec.Line, 0, $"{Describe(spec.Spec)} はこのマップのどのストラクチャーにも当たりません。");
                return table;
            }

            /// <summary>層を弱い順に並べ、このマップで使う Structure を集めます。</summary>
            private List<UsedSpec> CollectSpecs(IReadOnlyList<LayerSpecs> layers)
            {
                var ordered = new List<LayerSpecs>();
                if (layers != null) foreach (LayerSpecs layer in layers) if (layer != null) ordered.Add(layer);
                // 同じ層の中の順を保つよう、挿入の並べ替えで層の順にします。
                for (int i = 1; i < ordered.Count; i++)
                {
                    LayerSpecs item = ordered[i];
                    int j = i - 1;
                    while (j >= 0 && ordered[j].Layer > item.Layer)
                    {
                        ordered[j + 1] = ordered[j];
                        j--;
                    }
                    ordered[j + 1] = item;
                }

                var used = new List<UsedSpec>();
                int rank = -1;
                ProfileLayer? last = null;
                foreach (LayerSpecs layer in ordered)
                {
                    if (last != layer.Layer)
                    {
                        rank++;
                        last = layer.Layer;
                    }
                    foreach (StructureSpec spec in layer.Specs)
                    {
                        if (spec.Invalid) continue;
                        if (spec.MapCondition != null && !spec.MapCondition.Matches(MapPath)) continue;
                        if (PathPattern.MatchAnySuffix(spec.ExcludeMap, MapPath)) continue;
                        used.Add(new UsedSpec { Spec = spec, Layer = layer.Layer, Rank = rank, Source = SourceText(spec.SourceFile, spec.Line) });
                    }
                }
                return used;
            }

            /// <summary>モデルのキーのどれかに当たる Structure を、層の順のまま集めます。</summary>
            private static List<Hit> FindHits(List<UsedSpec> used, List<StructureKeyInfo> modelKeys)
            {
                var hits = new List<Hit>();
                foreach (UsedSpec spec in used)
                {
                    bool[] matched = null;
                    bool all = true;
                    for (int k = 0; k < modelKeys.Count; k++)
                    {
                        if (MatchesKey(spec.Spec, modelKeys[k]))
                        {
                            if (matched is null) matched = new bool[modelKeys.Count];
                            matched[k] = true;
                        }
                        else
                        {
                            all = false;
                        }
                    }
                    if (matched is null) continue;
                    spec.Hit = true;
                    hits.Add(new Hit { Used = spec, Keys = matched, AllKeys = all });
                }
                return hits;
            }

            /// <summary>Structure の選ぶ条件 (キー、StructureList、XFile) をすべて満たすかどうかです (仕様 7.1)。</summary>
            private static bool MatchesKey(StructureSpec spec, StructureKeyInfo key)
            {
                if (spec.KeyPatterns.Length > 0)
                {
                    bool hit = false;
                    foreach (string pattern in spec.KeyPatterns)
                    {
                        if (spec.LegacyKeyMatch ? ShadowRules.MatchesName(pattern, key.Key) : PathPattern.MatchWhole(pattern, key.Key))
                        {
                            hit = true;
                            break;
                        }
                    }
                    if (!hit) return false;
                }
                if (spec.StructureList.Length > 0 && !PathPattern.MatchAnySuffix(spec.StructureList, key.ListPath)) return false;
                if (spec.XFile.Length > 0 && !PathPattern.MatchAnySuffix(spec.XFile, key.XPath)) return false;
                return true;
            }

            /// <summary>
            /// BVE が同じモデルを使い回すキーについて、キーごとに当てたときの扱いを比べ、食い違えば警告します。
            /// 当てるのは全部のキーの指定を合わせたものです (Compose)。
            /// </summary>
            private void CheckSharedKeys(int modelId, List<StructureKeyInfo> modelKeys, List<Hit> hits)
            {
                Hit partial = default(Hit);
                bool anyPartial = false;
                foreach (Hit hit in hits)
                {
                    if (hit.AllKeys) continue;
                    partial = hit;
                    anyPartial = true;
                    break;
                }
                if (!anyPartial) return;

                ModelRules first = null;
                bool differ = false;
                for (int k = 0; k < modelKeys.Count && !differ; k++)
                {
                    var keyHits = new List<Hit>();
                    foreach (Hit hit in hits) if (hit.Keys[k]) keyHits.Add(hit);
                    ModelRules rules = Compose(modelId, new List<StructureKeyInfo> { modelKeys[k] }, keyHits, false);
                    if (first is null) first = rules;
                    else if (!first.SameAs(rules)) differ = true;
                }
                if (!differ) return;

                var matchedNames = new List<string>();
                var otherNames = new List<string>();
                for (int k = 0; k < modelKeys.Count; k++) (partial.Keys[k] ? matchedNames : otherNames).Add("「" + modelKeys[k].Key + "」");
                StructureSpec spec = partial.Used.Spec;
                Diag.Warning(spec.SourceFile, spec.Line, 0,
                    $"{string.Join("", matchedNames)}と{string.Join("", otherNames)}は、BVE が同じモデル ({XName(modelKeys)}) を使い回しています。"
                    + $"{Describe(spec)} は{string.Join("", matchedNames)}にだけ当たりますが、モデルを共有する{string.Join("", otherNames)}にも及びます"
                    + $" (キーごとの指定が食い違うので、全部のキーの指定を合わせて当てます)。");
            }

            /// <summary>1 つのモデルに当たった Structure を、層の順に合成します。report が偽なら知らせを書きません (キーごとの比べ直し)。</summary>
            private ModelRules Compose(int modelId, List<StructureKeyInfo> modelKeys, List<Hit> hits, bool report)
            {
                var context = new ModelContext(this, modelId, modelKeys, hits, report);

                var accum = new RuleAxes[context.Count];
                RuleAxes accumModel = default(RuleAxes), accumOthers = default(RuleAxes);
                ChangeFields[] changes = null;
                var sources = new List<string>();

                int start = 0;
                while (start < hits.Count)
                {
                    int end = start;
                    while (end < hits.Count && hits[end].Used.Rank == hits[start].Used.Rank) end++;

                    var layer = new RuleAxes[context.Count];
                    RuleAxes layerModel = default(RuleAxes), layerOthers = default(RuleAxes);
                    bool[] restore = null;
                    ChangeFields[] layerChanges = null;

                    for (int h = start; h < end; h++)
                    {
                        UsedSpec used = hits[h].Used;
                        StructureSpec spec = used.Spec;
                        if (!sources.Contains(used.Source)) sources.Add(used.Source);

                        if (spec.HardCutout.HasValue) layerModel.Add(CutoutFlags(spec.HardCutout.Value), RuleAxis.Cutout);
                        if (spec.CastShadowNo) ApplyOp(context, spec, MaterialKeyword.NoCastShadow, AllMaterials, spec.Line, layer, ref layerModel, ref layerOthers);
                        foreach (MaterialOp op in spec.Ops) ApplyOp(context, spec, op.Keyword, op.Selector, op.Line, layer, ref layerModel, ref layerOthers);

                        if (spec.Restore != null)
                        {
                            bool[] selected = context.Select(spec, spec.Restore, spec.Line);
                            if (restore is null) restore = new bool[context.Count];
                            for (int m = 0; m < selected.Length; m++) if (selected[m]) restore[m] = true;
                        }

                        foreach (ChangeMaterialSpec change in spec.Changes)
                        {
                            bool[] selected = context.Select(spec, change.Target, change.Line);
                            string source = SourceText(spec.SourceFile, change.Line);
                            for (int m = 0; m < selected.Length; m++)
                            {
                                if (!selected[m]) continue;
                                if (layerChanges is null) layerChanges = new ChangeFields[context.Count];
                                if (layerChanges[m] is null) layerChanges[m] = new ChangeFields();
                                layerChanges[m].Overlay(change, source);
                            }
                        }

                        // ChangeAlpha は ChangeMaterial の欄の 1 つ (Alpha) として重ねます。同じ層なら後に書いた物が勝ちます。
                        foreach (ChangeAlphaSpec alpha in spec.Alphas)
                        {
                            bool[] selected = context.Select(spec, alpha.Target, alpha.Line);
                            string source = SourceText(spec.SourceFile, alpha.Line);
                            for (int m = 0; m < selected.Length; m++)
                            {
                                if (!selected[m]) continue;
                                if (layerChanges is null) layerChanges = new ChangeFields[context.Count];
                                if (layerChanges[m] is null) layerChanges[m] = new ChangeFields();
                                layerChanges[m].Overlay(alpha, source);
                            }
                        }
                    }

                    // 上の層が書いた軸だけ、下の層の値を置き換えます。
                    accumModel = RuleAxes.Merge(accumModel, layerModel);
                    accumOthers = RuleAxes.Merge(accumOthers, layerOthers);
                    for (int m = 0; m < accum.Length; m++) accum[m] = RuleAxes.Merge(accum[m], layer[m]);

                    // RestoreMaterial は下の層の ChangeMaterial を消し、そのあとで同じ層の ChangeMaterial を重ねます。
                    if (restore != null && changes != null)
                        for (int m = 0; m < restore.Length; m++) if (restore[m]) changes[m] = null;
                    if (layerChanges != null)
                    {
                        if (changes is null) changes = new ChangeFields[context.Count];
                        for (int m = 0; m < layerChanges.Length; m++)
                        {
                            if (layerChanges[m] is null) continue;
                            if (changes[m] is null) changes[m] = new ChangeFields();
                            changes[m].Overlay(layerChanges[m]);
                        }
                    }
                    start = end;
                }

                var keyNames = new string[modelKeys.Count];
                for (int k = 0; k < keyNames.Length; k++) keyNames[k] = modelKeys[k].Key;
                return new ModelRules(accumModel, accumOthers, accum, changes, keyNames, sources.ToArray());
            }

            /// <summary>材質ごとの指定の 1 文を、その層の表に当てます。All で選んだ指定は、モデル全体と表の外の材質にも当てます。</summary>
            private static void ApplyOp(ModelContext context, StructureSpec spec, MaterialKeyword keyword, MaterialSelector selector, int line,
                RuleAxes[] layer, ref RuleAxes layerModel, ref RuleAxes layerOthers)
            {
                KeywordFlags(keyword, out ShadowFlags flags, out RuleAxis axes);
                if (selector.All)
                {
                    layerModel.Add(flags, axes);
                    layerOthers.Add(flags, axes);
                    for (int m = 0; m < layer.Length; m++) layer[m].Add(flags, axes);
                    return;
                }
                bool[] selected = context.Select(spec, selector, line);
                for (int m = 0; m < selected.Length; m++) if (selected[m]) layer[m].Add(flags, axes);
            }

            /// <summary>
            /// 材質ごとの語の旗と、その語が書く軸です (仕様 7.3)。
            /// AlwaysReceiveShadow は「光源としての扱いもやめる」ので光源の軸も書きます。LightSource は光源が影を受けないので受ける軸も書きます。
            /// こうすると、上の層の LightSource が下の層の AlwaysReceiveShadow に (その逆も) 勝ちます。
            /// AutoShadow は影と光源の軸を書いて旗を立てません。描く順 (Transparent) は取り消しません (読み込み時だけ当てる指定のため)。
            /// </summary>
            private static void KeywordFlags(MaterialKeyword keyword, out ShadowFlags flags, out RuleAxis axes)
            {
                switch (keyword)
                {
                    case MaterialKeyword.NoCastShadow:
                        flags = ShadowFlags.NoCastShadow;
                        axes = RuleAxis.Cast;
                        return;
                    case MaterialKeyword.NoReceiveShadow:
                        flags = ShadowFlags.NoReceiveShadow;
                        axes = RuleAxis.Receive;
                        return;
                    case MaterialKeyword.NoShadow:
                        flags = ShadowFlags.NoShadow;
                        axes = RuleAxis.Cast | RuleAxis.Receive;
                        return;
                    case MaterialKeyword.Transparent:
                        // RailSim と同じく、影を落とさず受けもしません (rules.txt と同じ旗)。
                        flags = ShadowFlags.Transparent | ShadowFlags.NoShadow;
                        axes = RuleAxis.Order | RuleAxis.Cast | RuleAxis.Receive;
                        return;
                    case MaterialKeyword.AlphaZeroTest:
                        flags = ShadowFlags.AlphaZeroTest;
                        axes = RuleAxis.AlphaZero;
                        return;
                    case MaterialKeyword.AlwaysCastShadow:
                        flags = ShadowFlags.AlwaysCastShadow;
                        axes = RuleAxis.Cast;
                        return;
                    case MaterialKeyword.AlwaysReceiveShadow:
                        flags = ShadowFlags.AlwaysReceiveShadow;
                        axes = RuleAxis.Receive | RuleAxis.Light;
                        return;
                    case MaterialKeyword.LightSource:
                        flags = ShadowFlags.LightSource;
                        axes = RuleAxis.Light | RuleAxis.Receive;
                        return;
                    case MaterialKeyword.NotLightSource:
                        flags = ShadowFlags.NotLightSource;
                        axes = RuleAxis.Light;
                        return;
                    default:
                        flags = ShadowFlags.None;
                        axes = RuleAxis.Cast | RuleAxis.Receive | RuleAxis.Light;
                        return;
                }
            }

            private static ShadowFlags CutoutFlags(HardCutoutMode mode)
            {
                switch (mode)
                {
                    case HardCutoutMode.Yes: return ShadowFlags.HardCutout;
                    case HardCutoutMode.No: return ShadowFlags.NoHardCutout;
                    default: return ShadowFlags.None;
                }
            }

            /// <summary>1 度だけ知らせます (同じ鍵の知らせは 2 回目から書きません)。</summary>
            private void ReportOnce(ProfileSeverity severity, string key, string file, int line, string text)
            {
                if (!Reported.Add(key)) return;
                Diag.Add(severity, file, line, 0, text);
            }

            /// <summary>1 つのモデルの材質の数と .x の材質の並びです。材質の選び方 (番号、範囲、All、テクスチャ) を表の番号へ広げます。</summary>
            private sealed class ModelContext
            {
                private readonly Builder Owner;
                private readonly int ModelId;
                private readonly List<StructureKeyInfo> Keys;
                private readonly bool Report;

                /// <summary>BVE の材質の数です。分からなければ負の数です。</summary>
                private int KnownCount;

                private XMaterialTable Table;
                private string TableProblem;
                private bool TableLoaded;

                public ModelContext(Builder owner, int modelId, List<StructureKeyInfo> keys, List<Hit> hits, bool report)
                {
                    Owner = owner;
                    ModelId = modelId;
                    Keys = keys;
                    Report = report;

                    KnownCount = owner.MaterialCount != null ? owner.MaterialCount(modelId) : -1;
                    // .x を読むのは、テクスチャの名前で選ぶときか、材質の数が分からないときだけです
                    // (rules.txt の * のような広い指定で、マップの全部の .x を読まないように)。
                    if (KnownCount < 0) EnsureTable();
                    Count = KnownCount >= 0 ? KnownCount : UnknownCount(hits);
                }

                /// <summary>.x の材質の並びを 1 回だけ読み、BVE の材質の数と比べます。</summary>
                private void EnsureTable()
                {
                    if (TableLoaded) return;
                    TableLoaded = true;
                    int count = KnownCount;
                    XMaterialTable table = null;
                    bool anyPath = false;
                    foreach (StructureKeyInfo key in Keys)
                    {
                        if (key.XPath is null) continue;
                        anyPath = true;
                        if (Owner.XTables is null) break;
                        table = Owner.XTables(key.XPath);
                        if (table != null) break;
                    }
                    if (count < 0 && table != null) count = table.Count;
                    if (table != null && table.Count != count)
                    {
                        TableProblem = $"材質の数が BVE の読んだものと合いません (.x は {table.Count} 個、BVE は {count} 個)";
                        table = null;
                    }
                    else if (table is null)
                    {
                        TableProblem = anyPath ? "テキスト形式の .x として読めないか、材質の並びが BVE の読んだものと合いません" : ".x のパスが分かりません";
                    }
                    Table = table;
                    KnownCount = count;
                }

                /// <summary>表に持つ材質の数です。</summary>
                public int Count { get; }

                /// <summary>材質の選び方を、表の番号ごとの印に広げます。範囲外の番号とテクスチャで選べないことを 1 回だけ知らせます。</summary>
                public bool[] Select(StructureSpec spec, MaterialSelector selector, int line)
                {
                    var selected = new bool[Count];
                    if (selector is null) return selected;
                    if (selector.All)
                    {
                        for (int m = 0; m < selected.Length; m++) selected[m] = true;
                        return selected;
                    }

                    foreach (int index in selector.Indices)
                    {
                        if (index < Count) selected[index] = true;
                        else OutOfRange(spec, line, index.ToString());
                    }
                    foreach (IntRange range in selector.Ranges)
                    {
                        int to = Math.Min(range.To, Count - 1);
                        for (int m = range.From; m <= to; m++) selected[m] = true;
                        if (range.To >= Count) OutOfRange(spec, line, range.From >= Count ? range.ToString() : $"{Count}-{range.To} ({range})");
                    }
                    if (selector.TexturePatterns.Count > 0)
                    {
                        EnsureTable();
                        if (Table is null)
                        {
                            if (Report)
                            {
                                string patterns = "\"" + string.Join("\", \"", selector.TexturePatterns) + "\"";
                                Owner.ReportOnce(ProfileSeverity.Warning, "texture|" + ModelId, spec.SourceFile, line,
                                    $"『{Keys[0].Key}』の .x ({XName(Keys)}) の材質の並びを使えないので、テクスチャの名前 ({patterns}) で材質を選べません ({TableProblem})。番号の指定は使います。");
                            }
                        }
                        else
                        {
                            foreach (string pattern in selector.TexturePatterns)
                                for (int m = 0; m < selected.Length; m++)
                                    if (!selected[m] && Table.MatchesTexture(m, pattern)) selected[m] = true;
                        }
                    }
                    return selected;
                }

                private void OutOfRange(StructureSpec spec, int line, string text)
                {
                    // 材質の数が分からないときは、書いた番号の最大で表を作るので範囲外になりません (上限を超えた分だけ黙って無視します)。
                    if (!Report || KnownCount < 0) return;
                    Owner.ReportOnce(ProfileSeverity.Info, $"range|{spec.SourceFile}|{line}|{ModelId}|{text}", spec.SourceFile, line,
                        $"材質番号 {text} は『{Keys[0].Key}』({XName(Keys)}、材質 {KnownCount} 個) の範囲外です。");
                }

                /// <summary>材質の数が分からないときの表の大きさ (書いた番号の最大 + 1。上限 MaxUnknownMaterials) です。</summary>
                private static int UnknownCount(List<Hit> hits)
                {
                    int max = -1;
                    foreach (Hit hit in hits)
                    {
                        StructureSpec spec = hit.Used.Spec;
                        foreach (MaterialOp op in spec.Ops) max = Math.Max(max, MaxIndex(op.Selector));
                        if (spec.Restore != null) max = Math.Max(max, MaxIndex(spec.Restore));
                        foreach (ChangeMaterialSpec change in spec.Changes) max = Math.Max(max, MaxIndex(change.Target));
                        foreach (ChangeAlphaSpec alpha in spec.Alphas) max = Math.Max(max, MaxIndex(alpha.Target));
                    }
                    return Math.Min(max + 1, MaxUnknownMaterials);
                }

                private static int MaxIndex(MaterialSelector selector)
                {
                    int max = -1;
                    if (selector is null) return max;
                    foreach (int index in selector.Indices) max = Math.Max(max, index);
                    foreach (IntRange range in selector.Ranges) max = Math.Max(max, range.To);
                    return Math.Min(max, MaxUnknownMaterials - 1);
                }
            }
        }

        /// <summary>ログに出す .x の名前 (最初に分かったキーの .x のファイル名) です。</summary>
        private static string XName(List<StructureKeyInfo> keys)
        {
            foreach (StructureKeyInfo key in keys)
                if (key.XPath != null) return FileNameOf(key.XPath);
            return ".x 不明";
        }

        private static string Describe(StructureSpec spec)
            => spec.KeyPatterns.Length > 0 ? "Structure \"" + string.Join("\", \"", spec.KeyPatterns) + "\"" : "Structure";

        private static string SourceText(string file, int line) => (FileNameOf(file) ?? "(ファイル不明)") + ":" + line;

        private static string FileNameOf(string path)
        {
            if (path is null) return null;
            string normalized = PathPattern.NormalizePattern(path);
            int separator = normalized.LastIndexOf('\\');
            return separator < 0 ? normalized : normalized.Substring(separator + 1);
        }
    }
}
