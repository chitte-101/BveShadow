using System;
using System.Collections.Generic;
using System.Text;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 1 つのマップで決まった範囲です。距離程の小さい方が A、大きい方が B です。
    /// マップの端まで開いた側は無限大 (A = −∞、B = +∞) で、OpenA・OpenB が真です。その側のぼかしの項は 1 です (仕様 6.4)。
    /// </summary>
    public struct ResolvedRange
    {
        public double A;
        public double B;
        public bool OpenA;
        public bool OpenB;

        /// <summary>見た目 (自列車の位置で決まる値) のぼかし [m] です。inside で範囲が短いときに縮めた後の値です。</summary>
        public double VisualFade;

        /// <summary>BVE の光 (ブロックごとの値) のぼかし [m] です。100 m 以上に広げ、inside で範囲が短いときに縮めた後の値です。</summary>
        public double LightFade;

        /// <summary>ログに出す、範囲の決まり方です (例「押上(A20) から曳舟(KS46) の方へ 382 m 〜 泉岳寺(A07) から品川(KK01) の方へ 629 m」)。</summary>
        public string Description;

        /// <summary>範囲の長さ [m] です。開いた側があれば +∞ です。</summary>
        public double Length => OpenA || OpenB ? double.PositiveInfinity : B - A;

        /// <summary>距離程が範囲の中 (両端を含む) にあるかどうかです。ぼかしは見ません。</summary>
        public bool Contains(double location) => location >= A && location <= B;

        /// <summary>ログに出す形の範囲です (「87050〜99475 m」「始まり〜99475 m」)。</summary>
        public string Span => (OpenA ? "始まり" : ProfileText.FormatNumber(A)) + "〜" + (OpenB ? "終わり" : ProfileText.FormatNumber(B)) + " m";

        public override string ToString() => Span;
    }

    /// <summary>1 つのマップで使う Zone です。上の層からの書き換えを合わせた後の値と、決まった範囲を持ちます。</summary>
    public sealed class ResolvedZone
    {
        /// <summary>この Zone を最初に書いた文です (並びの位置と、知らせの行はこの文で決まります)。</summary>
        public ZoneSpec Spec;

        /// <summary>Zone の名前です。</summary>
        public string Name;

        /// <summary>最初に書いたファイルの層です。</summary>
        public ProfileLayer Layer;

        /// <summary>書き換えを合わせた後の区間の値です (仕様 6.6)。</summary>
        public ZoneValues Values;

        /// <summary>決まった範囲です。Stations の Zone では、当たった駅ごとに 1 つです。</summary>
        public List<ResolvedRange> Ranges = new List<ResolvedRange>();

        /// <summary>見た目のぼかしです (Underground の Zone は 20 m 以上)。範囲ごとの縮めは ResolvedRange.VisualFade にあります。</summary>
        public FadeSpec VisualFade;

        /// <summary>光のぼかしです (100 m 以上。位置は見た目と同じ)。</summary>
        public FadeSpec LightFade;

        /// <summary>重ねる順です (層の順 → 層の中のファイルの順 → ファイルの中で書いた順)。小さいほど先に重ね、後の Zone ほど強く効きます。</summary>
        public int Order;

        /// <summary>Stations で範囲を作った Zone かどうかです。</summary>
        public bool IsStations;

        /// <summary>範囲の Zone では範囲の中の駅、Stations の Zone では範囲を作った駅です (距離程の順)。</summary>
        public List<StationPoint> Stations = new List<StationPoint>();

        /// <summary>ログに出す、解決の結果の 1 行です。</summary>
        public string Summary;

        /// <summary>Underground = yes の Zone かどうかです。</summary>
        public bool IsUnderground => Values != null && Values.Underground.Set && Values.Underground.Value == ZoneSwitch.Yes;

        public override string ToString() => Summary ?? $"Zone『{Name}』";
    }

    /// <summary>
    /// 範囲の解決です (仕様 6.2〜6.6)。路線の指定のファイル (層の順、層の中のファイルの順に並べたもの) と、
    /// 読み込んだマップの駅から、そのマップで使う Zone とその範囲を決めます。シナリオを読み終えたときに 1 回だけ使います。
    ///
    /// 手順:
    /// (a) 書き換えの合成: 同じファイルの後の同じ名前は前の Zone の書き換え (情報)、同じ層の別のファイルの同じ名前は両方を使う (警告)、
    ///     上の層の Zone は下の層の同じ名前の Zone 全部 (か "ファイル名:名前" の 1 つ) の書き換えです。
    /// (b) Map ブロックの条件に当たらない Zone は無かったものとし、ExcludeMap に当たった Zone はこのマップで使いません。
    /// (c) 範囲の Zone の端を、候補を上から試して決めます。
    /// (d) Stations の Zone の範囲を、当たった駅ごとに作ります (Within は (c) の範囲で絞ります)。
    /// (e) ぼかしを決め、ログに出す説明を作ります。
    /// </summary>
    public static class ZoneResolver
    {
        /// <summary>「駅, 方の駅, 距離」の 2 つの駅がこれより近ければ、仮の駅とみなしてその候補を使いません [m]。</summary>
        public const double MinStationSpan = 30;

        /// <summary>Underground の区間がこれより長ければ警告します [m]。</summary>
        public const double LongUndergroundLength = 30000;

        /// <summary>Underground の Zone のぼかしの最小 [m] です。</summary>
        public const double MinUndergroundFade = 20;

        /// <summary>光のぼかしの最小 [m] です。BVE の光は 25 m のブロックごとなので、段差が目立たないよう広げます。</summary>
        public const double MinLightFade = 100;

        /// <summary>芯の説明 (ログ) に使う、時速 120 km のときの縮める長さ [m] です (仕様 6.8 の L = max(50 m, 速さ × 1.5 秒))。</summary>
        public const double CoreMargin = 50;

        /// <summary>
        /// そのマップで使う Zone を、重ねる順に並べて返します。使わない Zone (範囲が決まらない、Active = no など) は入れません。
        /// 理由は diag に情報・警告として書きます。mapPath は実際に読み込んだマップのパスです (ここで PathPattern.Normalize で整えます)。
        /// </summary>
        public static List<ResolvedZone> Resolve(IReadOnlyList<RouteProfileFile> files, IReadOnlyList<StationPoint> stations, string mapPath, ProfileDiagnostics diag)
        {
            var state = new Resolver(stations, PathPattern.Normalize(mapPath), diag ?? new ProfileDiagnostics());
            if (files != null)
                foreach (RouteProfileFile file in files)
                    if (file != null) state.Compose(file);
            return state.Finish();
        }

        /// <summary>書き換えを合わせた 1 つの Zone です (解決の途中だけで使います)。</summary>
        private sealed class Logical
        {
            public string Name;
            public string FileName;
            public string SourceFile;
            public ProfileLayer Layer;
            public int Order;
            public ZoneSpec Spec;
            public ZoneValues Values;
            public List<RangeSpec> Ranges = new List<RangeSpec>();
            public StationsSpec Stations;

            /// <summary>Within を書いたファイルとその層です (Within の名前を探す範囲を決めます)。</summary>
            public string WithinFile;
            public ProfileLayer WithinLayer;

            public FadeSpec? Fade;
            public bool Active = true;

            /// <summary>ExcludeMap に当たった、その文の行です。当たっていなければ 0 です。</summary>
            public int ExcludedLine;

            /// <summary>範囲の文を書いたファイルと行です (知らせに使います)。</summary>
            public string RangeFile;
            public int RangeLine;

            // 解決の結果
            public bool Used;
            public List<ResolvedRange> Resolved = new List<ResolvedRange>();
            public List<StationPoint> Inside = new List<StationPoint>();

            public bool IsStations => Stations != null && Stations.Patterns != null;
            public bool IsUnderground => Values.Underground.Set && Values.Underground.Value == ZoneSwitch.Yes;
            public string Label => $"Zone『{Name}』";
        }

        /// <summary>範囲の端の 1 つの候補を試した結果です。</summary>
        private sealed class Candidate
        {
            public EdgeSpec Edge;

            /// <summary>点の候補なら決まったかどうか、MapEnd なら駅があるかどうかです。</summary>
            public bool Ok;

            /// <summary>点の候補なら距離程、MapEnd なら駅の停止位置です。</summary>
            public double Value;

            public string Description;
            public StationPoint Station;

            /// <summary>この候補を試したときに出す警告です (実際に試した候補のぶんだけ出します)。</summary>
            public List<string> Warnings = new List<string>();

            /// <summary>マップに無かった駅のパターンです。</summary>
            public List<string> Missing = new List<string>();

            /// <summary>マップにある、基準の駅 (方の駅ではない方) があるかどうかです。</summary>
            public bool HasAnchor;

            public bool IsMapEnd => Edge.Kind == EdgeKind.MapEnd;
        }

        private sealed class Resolver
        {
            private readonly IReadOnlyList<StationPoint> Stations;
            private readonly string MapPath;
            private readonly ProfileDiagnostics Diag;
            private readonly List<Logical> Zones = new List<Logical>();

            /// <summary>ファイルと名前ごとに、その Zone が書き換える (か作った) Zone です。同じファイルの後の同じ名前に使います。</summary>
            private readonly Dictionary<string, List<Logical>> FileTargets = new Dictionary<string, List<Logical>>(StringComparer.OrdinalIgnoreCase);

            /// <summary>ファイルと名前ごとに、最後に書いた行です (書き換えの知らせに使います)。</summary>
            private readonly Dictionary<string, int> FileLines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            /// <summary>層ごとに、その名前の Zone を最初に書いたファイルです (同じ層の別のファイルの同じ名前を見つけるため)。</summary>
            private readonly Dictionary<string, string> LayerNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            private readonly string[] StationNames;

            public Resolver(IReadOnlyList<StationPoint> stations, string mapPath, ProfileDiagnostics diag)
            {
                Stations = stations ?? new StationPoint[0];
                MapPath = mapPath;
                Diag = diag;
                StationNames = new string[Stations.Count];
                for (int i = 0; i < Stations.Count; i++) StationNames[i] = Stations[i].Name;
            }

            // ---- (a)(b) 書き換えの合成 ---------------------------------------------

            public void Compose(RouteProfileFile file)
            {
                string fileName = file.FileName ?? System.IO.Path.GetFileName(file.Path ?? string.Empty);
                string fileKey = file.Path ?? fileName;

                foreach (ZoneSpec zone in file.Zones)
                {
                    if (zone is null || string.IsNullOrEmpty(zone.Name)) continue;
                    // Map ブロックの条件に当たらないときは、中身を無かったものとして扱います (仕様 2.2)。
                    if (zone.MapCondition != null && !zone.MapCondition.Matches(MapPath)) continue;

                    string source = zone.SourceFile ?? file.Path;
                    string name = zone.Name.Trim();
                    string excludePattern = FirstMatch(zone.ExcludeMap);
                    string fileNameKey = fileKey + "|" + name;

                    // 同じファイルの中で同じ名前が後に出てきたら、前の Zone (新しく作ったものか、下の層への書き換え) の書き換えです。
                    if (FileTargets.TryGetValue(fileNameKey, out List<Logical> previous)
                        && (zone.QualifierFile is null || SameFile(zone.QualifierFile, fileName) || SameTargets(previous, zone.QualifierFile)))
                    {
                        foreach (Logical target in previous) Merge(target, zone, file.Layer, excludePattern);
                        Diag.Info(source, zone.Line, 0, $"Zone『{name}』を書き換えました ({fileName}:{FileLines[fileNameKey]})。");
                        FileLines[fileNameKey] = zone.Line;
                        continue;
                    }

                    // 上の層の Zone は、下の層の同じ名前の Zone (どのファイルでも、"ファイル名:名前" ならそのファイルだけ) を書き換えます。
                    var lower = new List<Logical>();
                    foreach (Logical candidate in Zones)
                    {
                        if (candidate.Layer >= file.Layer || !string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                        if (zone.QualifierFile is null || SameFile(zone.QualifierFile, candidate.FileName)) lower.Add(candidate);
                    }

                    // 同じ層の別のファイルにある同じ名前は、書き換えにしません (仕様 6.6)。
                    string layerKey = (int)file.Layer + "|" + name;
                    string otherFile = null;
                    if (LayerNames.TryGetValue(layerKey, out string firstFile))
                    {
                        if (!SameFile(firstFile, fileName)) otherFile = firstFile;
                    }
                    else
                    {
                        LayerNames[layerKey] = fileName;
                    }

                    if (lower.Count > 0)
                    {
                        foreach (Logical target in lower) Merge(target, zone, file.Layer, excludePattern);
                        FileTargets[fileNameKey] = lower;
                        FileLines[fileNameKey] = zone.Line;
                        Diag.Info(source, zone.Line, 0, lower.Count == 1
                            ? $"Zone『{name}』({lower[0].FileName}:{lower[0].Spec.Line}) を書き換えました。"
                            : $"Zone『{name}』(下の層の {lower.Count} 個) を書き換えました。");
                        if (otherFile != null)
                            Diag.Warning(source, zone.Line, 0, $"ほかのファイル ({otherFile}) にも同じ名前の Zone『{name}』があります。どちらも下の層の Zone の書き換えとして、ファイルの順に当てます。");
                        continue;
                    }

                    if (!zone.HasRangeStatements)
                    {
                        if (zone.QualifierFile != null)
                            Diag.Info(source, zone.Line, 0, $"書き換える Zone『{zone.DisplayName}』が、下の層の「{zone.QualifierFile}」にありません。範囲の文も無いので、この Zone を使いません。");
                        else if (otherFile != null)
                            Diag.Warning(source, zone.Line, 0, $"Zone『{name}』には範囲の文がありません。同じ層のほかのファイル ({otherFile}) の Zone は書き換えられないので、この Zone を使いません。");
                        else
                            Diag.Info(source, zone.Line, 0, $"Zone『{name}』には範囲の文が無く、書き換える下の層の Zone もありません。この Zone を使いません。");
                        continue;
                    }

                    if (otherFile != null)
                        Diag.Warning(source, zone.Line, 0, $"ほかのファイル ({otherFile}) にも同じ名前の Zone『{name}』があります。両方を使います。");

                    var created = new Logical
                    {
                        Name = name,
                        FileName = fileName,
                        SourceFile = source,
                        Layer = file.Layer,
                        Order = Zones.Count,
                        Spec = zone,
                        Values = new ZoneValues(),
                    };
                    Merge(created, zone, file.Layer, excludePattern);
                    Zones.Add(created);
                    FileTargets[fileNameKey] = new List<Logical> { created };
                    FileLines[fileNameKey] = zone.Line;
                }
            }

            /// <summary>
            /// 書いた項目だけを置き換えます (仕様 6.6)。範囲の文を 1 つでも書けば範囲を丸ごと置き換え、Before・After・Fade だけなら下の範囲にその値を当てます。
            /// ExcludeMap は、どの層で書いても「当たったマップではこの Zone を使わない」とします (書き換えだけを外す、という読み方はしません。
            /// それには Map ブロックを使います)。
            /// </summary>
            private void Merge(Logical target, ZoneSpec zone, ProfileLayer layer, string excludePattern)
            {
                OverlayValues(target.Values, zone.Values);
                string source = zone.SourceFile ?? target.SourceFile;

                if (zone.HasRangeStatements)
                {
                    target.Ranges = zone.Ranges;
                    if (zone.Stations != null && zone.Stations.Patterns != null)
                    {
                        StationsSpec below = target.Stations;
                        target.Stations = new StationsSpec
                        {
                            Patterns = zone.Stations.Patterns,
                            Within = zone.Stations.Within,
                            Before = zone.Stations.Before ?? below?.Before,
                            After = zone.Stations.After ?? below?.After,
                        };
                        target.WithinFile = source;
                        target.WithinLayer = layer;
                    }
                    else
                    {
                        target.Stations = null;
                    }
                    target.RangeFile = source;
                    target.RangeLine = zone.Line;
                }
                else if (zone.Stations != null && (zone.Stations.Before.HasValue || zone.Stations.After.HasValue))
                {
                    if (target.Stations != null)
                    {
                        target.Stations = new StationsSpec
                        {
                            Patterns = target.Stations.Patterns,
                            Within = target.Stations.Within,
                            Before = zone.Stations.Before ?? target.Stations.Before,
                            After = zone.Stations.After ?? target.Stations.After,
                        };
                    }
                    else
                    {
                        Diag.Info(source, zone.Line, 0, $"Before と After は Stations の Zone に使います。Zone『{target.Name}』は範囲 (From・To) の Zone なので効きません。");
                    }
                }

                if (zone.Fade.HasValue) target.Fade = zone.Fade;
                if (zone.Active.HasValue) target.Active = zone.Active.Value;
                if (excludePattern != null && target.ExcludedLine == 0)
                {
                    target.ExcludedLine = Math.Max(1, zone.Line);
                    Diag.Info(source, zone.Line, 0, $"Zone『{target.Name}』の ExcludeMap「{excludePattern}」がこのマップに当たったので、このマップでは使いません。");
                }
            }

            private static void OverlayValues(ZoneValues target, ZoneValues source)
            {
                if (source is null) return;
                if (source.Underground.Set) target.Underground = source.Underground;
                if (source.Platform.Set) target.Platform = source.Platform;
                if (source.TunnelLighting.Set) target.TunnelLighting = source.TunnelLighting;
                if (source.TunnelAmbient.Set) target.TunnelAmbient = source.TunnelAmbient;
                if (source.WhiteBalance.Set) target.WhiteBalance = source.WhiteBalance;
                if (source.SaturationScale.Set) target.SaturationScale = source.SaturationScale;
                if (source.Exposure.Set) target.Exposure = source.Exposure;
                if (source.FlatLight.Set) target.FlatLight = source.FlatLight;
                if (source.StrengthScale.Set) target.StrengthScale = source.StrengthScale;
                if (source.AmbientOcclusionScale.Set) target.AmbientOcclusionScale = source.AmbientOcclusionScale;
                if (source.GlareScale.Set) target.GlareScale = source.GlareScale;
                if (source.LocalLightScale.Set) target.LocalLightScale = source.LocalLightScale;
            }

            private string FirstMatch(string[] patterns)
            {
                if (patterns is null) return null;
                foreach (string pattern in patterns)
                    if (PathPattern.MatchSuffix(pattern, MapPath)) return pattern;
                return null;
            }

            private static bool SameFile(string a, string b)
                => !(a is null) && !(b is null) && string.Equals(System.IO.Path.GetFileName(a.Trim()), System.IO.Path.GetFileName(b.Trim()), StringComparison.OrdinalIgnoreCase);

            private static bool SameTargets(List<Logical> targets, string qualifier)
            {
                foreach (Logical target in targets) if (!SameFile(qualifier, target.FileName)) return false;
                return targets.Count > 0;
            }

            // ---- (c)(d)(e) ---------------------------------------------------------

            public List<ResolvedZone> Finish()
            {
                // 範囲の Zone を先に解きます。Stations の Within は、その範囲で駅を絞ります。
                foreach (Logical zone in Zones)
                    if (!zone.IsStations) ResolveRangeZone(zone);
                foreach (Logical zone in Zones)
                    if (zone.IsStations) ResolveStationsZone(zone);

                ReportStationsOutsideLists();

                var result = new List<ResolvedZone>();
                foreach (Logical zone in Zones)
                {
                    if (!zone.Used) continue;
                    result.Add(Build(zone));
                }
                return result;
            }

            /// <summary>Active = no と ExcludeMap の Zone を外します。使わないなら偽です。</summary>
            private bool CheckUsable(Logical zone)
            {
                if (!zone.Active)
                {
                    Diag.Info(zone.SourceFile, zone.Spec.Line, 0, $"{zone.Label}は Active = no なので使いません。");
                    return false;
                }
                if (zone.ExcludedLine > 0) return false;
                return true;
            }

            private void ResolveRangeZone(Logical zone)
            {
                if (zone.Ranges is null || zone.Ranges.Count == 0) return;
                if (!CheckUsable(zone)) return;
                CurrentFile = zone.RangeFile ?? zone.SourceFile;

                foreach (RangeSpec range in zone.Ranges)
                {
                    if (range.All)
                    {
                        zone.Resolved.Add(new ResolvedRange
                        {
                            A = double.NegativeInfinity,
                            B = double.PositiveInfinity,
                            OpenA = true,
                            OpenB = true,
                            Description = "マップ全体 (Range = All)",
                        });
                        continue;
                    }
                    if (TryResolve(zone, range, out ResolvedRange resolved)) zone.Resolved.Add(resolved);
                }
                if (zone.Resolved.Count == 0) return;

                zone.Used = true;
                foreach (StationPoint station in SortedStations())
                    foreach (ResolvedRange range in zone.Resolved)
                        if (range.Contains(station.Location))
                        {
                            zone.Inside.Add(station);
                            break;
                        }

                if (zone.IsUnderground)
                {
                    double length = ClampedLength(zone.Resolved);
                    if (length > LongUndergroundLength)
                        Diag.Warning(zone.RangeFile ?? zone.SourceFile, zone.RangeLine > 0 ? zone.RangeLine : zone.Spec.Line, 0,
                            $"{zone.Label}: Underground の区間が 30 km を超えます ({FormatKm(length)})。範囲の端を確かめてください。");
                }
            }

            /// <summary>1 つの範囲の両端を決めます (仕様 6.2)。決まらなければ理由を書いて偽を返します。</summary>
            private bool TryResolve(Logical zone, RangeSpec range, out ResolvedRange resolved)
            {
                resolved = default(ResolvedRange);
                List<Candidate> from = Evaluate(range.From);
                List<Candidate> to = Evaluate(range.To);

                int pf = FirstPoint(from), mf = FirstMapEnd(from);
                int pt = FirstPoint(to), mt = FirstMapEnd(to);
                bool fromPoint = pf >= 0 && (mf < 0 || pf < mf);
                bool fromMapEnd = mf >= 0 && (pf < 0 || mf < pf);
                bool toPoint = pt >= 0 && (mt < 0 || pt < mt);
                bool toMapEnd = mt >= 0 && (pt < 0 || mt < pt);

                int chosenFrom = -1, chosenTo = -1;
                if (fromPoint && toPoint)
                {
                    chosenFrom = pf;
                    chosenTo = pt;
                }
                else if (fromPoint && toMapEnd)
                {
                    chosenFrom = pf;
                    chosenTo = mt;
                }
                else if (fromMapEnd && toPoint)
                {
                    chosenFrom = mf;
                    chosenTo = pt;
                }
                else if (fromMapEnd && toMapEnd)
                {
                    // 両方の端を MapEnd にはできないので、もう一方を後の候補の点で決めます (From の MapEnd を先にします)。
                    if (pt >= 0)
                    {
                        chosenFrom = mf;
                        chosenTo = pt;
                    }
                    else if (pf >= 0)
                    {
                        chosenFrom = pf;
                        chosenTo = mt;
                    }
                }

                // 実際に試した候補 (決まった候補とそれより上) の警告だけを出します。その端だけで決まる候補も無ければ、全部を出します。
                int preferredFrom = fromPoint ? pf : fromMapEnd ? mf : -1;
                int preferredTo = toPoint ? pt : toMapEnd ? mt : -1;
                EmitWarnings(from, chosenFrom >= 0 ? chosenFrom : preferredFrom);
                EmitWarnings(to, chosenTo >= 0 ? chosenTo : preferredTo);

                if (chosenFrom < 0 || chosenTo < 0)
                {
                    ReportUnresolved(zone, range, from, to, preferredFrom >= 0, preferredTo >= 0);
                    return false;
                }

                Candidate a = from[chosenFrom], b = to[chosenTo];
                double av, bv;
                string ad, bd;
                EdgeValue(a, b, out av, out ad);
                EdgeValue(b, a, out bv, out bd);
                resolved.Description = ad + " 〜 " + bd;
                if (av <= bv)
                {
                    resolved.A = av;
                    resolved.B = bv;
                }
                else
                {
                    resolved.A = bv;
                    resolved.B = av;
                }
                resolved.OpenA = double.IsNegativeInfinity(resolved.A);
                resolved.OpenB = double.IsPositiveInfinity(resolved.B);
                return true;
            }

            /// <summary>端の値です。MapEnd は、駅がもう一方の端より距離程が小さければマップの始まり、そうでなければ終わりです。</summary>
            private static void EdgeValue(Candidate edge, Candidate other, out double value, out string description)
            {
                if (!edge.IsMapEnd)
                {
                    value = edge.Value;
                    description = edge.Description;
                    return;
                }
                bool start = edge.Value < other.Value;
                value = start ? double.NegativeInfinity : double.PositiveInfinity;
                description = (start ? "マップの始まり" : "マップの終わり") + $" ({edge.Station.Name}の側)";
            }

            private static int FirstPoint(List<Candidate> candidates)
            {
                for (int i = 0; i < candidates.Count; i++) if (!candidates[i].IsMapEnd && candidates[i].Ok) return i;
                return -1;
            }

            private static int FirstMapEnd(List<Candidate> candidates)
            {
                for (int i = 0; i < candidates.Count; i++) if (candidates[i].IsMapEnd && candidates[i].Ok) return i;
                return -1;
            }

            private void EmitWarnings(List<Candidate> candidates, int chosen)
            {
                int last = chosen >= 0 ? chosen : candidates.Count - 1;
                for (int i = 0; i <= last && i < candidates.Count; i++)
                    foreach (string warning in candidates[i].Warnings)
                        Diag.Warning(CurrentFile, candidates[i].Edge.Line, 0, warning);
            }

            /// <summary>知らせに付けるファイルです (範囲を書いたファイル)。</summary>
            private string CurrentFile;

            private List<Candidate> Evaluate(List<EdgeSpec> edges)
            {
                var result = new List<Candidate>();
                if (edges is null) return result;
                foreach (EdgeSpec edge in edges)
                {
                    var candidate = new Candidate { Edge = edge };
                    switch (edge.Kind)
                    {
                        case EdgeKind.Number:
                            candidate.Ok = true;
                            candidate.Value = edge.Number;
                            candidate.Description = ProfileText.FormatNumber(edge.Number) + " m";
                            break;
                        case EdgeKind.Station:
                            if (FindForEdge(edge.Station, candidate, out StationPoint station))
                            {
                                candidate.Ok = true;
                                candidate.HasAnchor = true;
                                candidate.Value = station.Location;
                                candidate.Station = station;
                                candidate.Description = station.Name;
                            }
                            break;
                        case EdgeKind.Offset:
                            {
                                bool hasAnchor = FindForEdge(edge.Station, candidate, out StationPoint anchor);
                                bool hasToward = FindForEdge(edge.Toward, candidate, out StationPoint toward);
                                candidate.HasAnchor = hasAnchor;
                                if (!hasAnchor || !hasToward) break;
                                double delta = toward.Location - anchor.Location;
                                if (Math.Abs(delta) < MinStationSpan)
                                {
                                    candidate.Warnings.Add($"駅『{anchor.Name}』と『{toward.Name}』の間が {ProfileText.FormatNumber(Math.Abs(delta))} m しかありません。仮の駅とみなし、この候補を使いません。");
                                    break;
                                }
                                candidate.Ok = true;
                                candidate.Station = anchor;
                                candidate.Value = anchor.Location + Math.Sign(delta) * edge.Offset;
                                candidate.Description = $"{anchor.Name} から{toward.Name} の方へ {ProfileText.FormatNumber(edge.Offset)} m";
                                break;
                            }
                        case EdgeKind.MapEnd:
                            if (FindForEdge(edge.Station, candidate, out StationPoint end))
                            {
                                candidate.Ok = true;
                                candidate.HasAnchor = true;
                                candidate.Value = end.Location;
                                candidate.Station = end;
                            }
                            break;
                    }
                    result.Add(candidate);
                }
                return result;
            }

            /// <summary>範囲の端に使う駅を探します。複数に当たれば距離程の最も小さい駅を使い、警告します (仕様 2.4)。</summary>
            private bool FindForEdge(string pattern, Candidate candidate, out StationPoint station)
            {
                station = default(StationPoint);
                int count = 0;
                foreach (StationPoint point in Stations)
                {
                    if (!StationMatcher.Matches(pattern, point.Name)) continue;
                    if (count == 0 || point.Location < station.Location) station = point;
                    count++;
                }
                if (count == 0)
                {
                    if (!candidate.Missing.Contains(pattern)) candidate.Missing.Add(pattern);
                    return false;
                }
                if (count > 1)
                    candidate.Warnings.Add($"駅『{pattern}』に {count} つの駅が当たりました。距離程の小さい方 ({station.Name} {ProfileText.FormatNumber(station.Location)} m) を使います。");
                return true;
            }

            private void ReportUnresolved(Logical zone, RangeSpec range, List<Candidate> from, List<Candidate> to, bool fromOk, bool toOk)
            {
                string file = CurrentFile;
                int line = range.Line > 0 ? range.Line : zone.Spec.Line;
                string label = zone.Ranges.Count > 1 ? $"{zone.Label}の範囲 ({range.Line} 行目)" : zone.Label;

                bool anyAnchor = false;
                foreach (Candidate c in from) anyAnchor |= c.HasAnchor;
                foreach (Candidate c in to) anyAnchor |= c.HasAnchor;

                if (!anyAnchor)
                {
                    var missing = new List<string>();
                    AddMissing(missing, from);
                    AddMissing(missing, to);
                    if (missing.Count > 0)
                    {
                        // そのマップが通らない区間なので、普通のことです。
                        Diag.Info(file, line, 0, $"このマップには{string.Join("・", missing)}が無いので、{label}を使いません。");
                        return;
                    }
                }

                bool reported = false;
                if (!fromOk) reported |= ReportSide(label, "From", from, file, line);
                if (!toOk) reported |= ReportSide(label, "To", to, file, line);
                if (!reported)
                    Diag.Info(file, line, 0, $"{label}の範囲が決まらないので、このマップでは使いません。");
            }

            /// <summary>一部の駅だけがあって端が決まらないときの警告です (打ち間違いか、候補の書き漏れ)。</summary>
            private bool ReportSide(string label, string side, List<Candidate> candidates, string file, int line)
            {
                var missing = new List<string>();
                AddMissing(missing, candidates);
                if (missing.Count == 0) return false;
                // 知らせの行は、その端の最初の候補の行にします。
                if (candidates.Count > 0 && candidates[0].Edge.Line > 0) line = candidates[0].Edge.Line;

                var text = new StringBuilder();
                text.Append(label).Append("の ").Append(side).Append(" が決まりません。このマップに");
                for (int i = 0; i < missing.Count; i++)
                {
                    if (i > 0) text.Append('、');
                    text.Append('『').Append(missing[i]).Append('』');
                    string suggestion = StationMatcher.Suggest(missing[i], StationNames);
                    if (suggestion != null) text.Append(" (もしかして『").Append(suggestion).Append("』)");
                }
                text.Append(" がありません。");
                Diag.Warning(file, line, 0, text.ToString());
                return true;
            }

            private static void AddMissing(List<string> missing, List<Candidate> candidates)
            {
                foreach (Candidate c in candidates)
                    foreach (string pattern in c.Missing)
                        if (!missing.Contains(pattern)) missing.Add(pattern);
            }

            private void ResolveStationsZone(Logical zone)
            {
                if (!CheckUsable(zone)) return;
                CurrentFile = zone.RangeFile ?? zone.SourceFile;
                StationsSpec spec = zone.Stations;
                double before = spec.Before ?? StationsSpec.DefaultBefore;
                double after = spec.After ?? StationsSpec.DefaultAfter;

                List<Logical> within = null;
                if (spec.Within != null && spec.Within.Length > 0) within = FindWithin(zone, spec.Within);

                foreach (StationPoint station in SortedStations())
                {
                    bool hit = false;
                    foreach (string pattern in spec.Patterns)
                        if (StationMatcher.Matches(pattern, station.Name))
                        {
                            hit = true;
                            break;
                        }
                    if (!hit) continue;
                    if (within != null && !InsideAny(within, station.Location)) continue;

                    zone.Inside.Add(station);
                    zone.Resolved.Add(new ResolvedRange
                    {
                        A = station.Location - before,
                        B = station.Location + after,
                        Description = station.Name,
                    });
                }

                if (zone.Resolved.Count == 0)
                {
                    Diag.Info(CurrentFile, zone.RangeLine > 0 ? zone.RangeLine : zone.Spec.Line, 0,
                        within != null
                            ? $"{zone.Label}の駅が、このマップの Within の範囲にありません。この Zone を使いません。"
                            : $"{zone.Label}の駅が、このマップにありません。この Zone を使いません。");
                    return;
                }
                zone.Used = true;
            }

            /// <summary>
            /// Within の名前の Zone を探します。名前は、Within を書いたファイルか、それより下の層の Zone の名前です (仕様 6.3)。
            /// 使わない Zone (Active = no、このマップで範囲が決まらない) は範囲が無いものとして扱うので、見つかっても駅を通しません。
            /// </summary>
            private List<Logical> FindWithin(Logical zone, string[] names)
            {
                var found = new List<Logical>();
                foreach (string written in names)
                {
                    string qualifier = null, name = written.Trim();
                    int colon = name.IndexOf(':');
                    if (colon > 0 && name.Substring(0, colon).Trim().EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        qualifier = name.Substring(0, colon).Trim();
                        name = name.Substring(colon + 1).Trim();
                    }

                    bool any = false;
                    foreach (Logical candidate in Zones)
                    {
                        if (candidate == zone || !string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                        bool visible = string.Equals(candidate.SourceFile, zone.WithinFile, StringComparison.OrdinalIgnoreCase) || candidate.Layer < zone.WithinLayer;
                        if (!visible) continue;
                        if (qualifier != null && !SameFile(qualifier, candidate.FileName)) continue;
                        any = true;
                        if (candidate.IsStations)
                        {
                            Diag.Warning(zone.WithinFile, zone.RangeLine, 0, $"Within には範囲 (From・To・Range) の Zone を書きます。Stations の Zone『{candidate.Name}』は使いません。");
                            continue;
                        }
                        found.Add(candidate);
                    }
                    if (!any)
                        Diag.Warning(zone.WithinFile, zone.RangeLine, 0, $"Within の Zone『{written.Trim()}』が、同じファイルにも下の層にもありません。");
                }
                return found;
            }

            private static bool InsideAny(List<Logical> zones, double location)
            {
                foreach (Logical zone in zones)
                {
                    if (!zone.Used) continue;
                    foreach (ResolvedRange range in zone.Resolved)
                        if (range.Contains(location)) return true;
                }
                return false;
            }

            /// <summary>Underground の範囲の中にあって、どの Stations にも書いていない駅を、情報として書きます (地下駅の書き漏れを見つけるため)。</summary>
            private void ReportStationsOutsideLists()
            {
                var lists = new List<Logical>();
                foreach (Logical zone in Zones)
                    if (zone.IsStations && zone.Active && zone.ExcludedLine == 0) lists.Add(zone);
                if (lists.Count == 0) return;

                foreach (Logical zone in Zones)
                {
                    if (!zone.Used || zone.IsStations || !zone.IsUnderground) continue;
                    foreach (StationPoint station in zone.Inside)
                    {
                        bool listed = false;
                        foreach (Logical list in lists)
                        {
                            foreach (string pattern in list.Stations.Patterns)
                                if (StationMatcher.Matches(pattern, station.Name))
                                {
                                    listed = true;
                                    break;
                                }
                            if (listed) break;
                        }
                        if (!listed)
                            Diag.Info(zone.SourceFile, zone.Spec.Line, 0, $"{zone.Label}の中に、Stations に書いていない駅『{station.Name}』があります。");
                    }
                }
            }

            // ---- (e) ぼかしと説明 ------------------------------------------------------

            private ResolvedZone Build(Logical zone)
            {
                FadeSpec visual = zone.Fade ?? FadeSpec.Default;
                if (zone.IsUnderground && visual.Length < MinUndergroundFade) visual = new FadeSpec(MinUndergroundFade, visual.Position);
                var light = new FadeSpec(Math.Max(visual.Length, MinLightFade), visual.Position);

                var result = new ResolvedZone
                {
                    Spec = zone.Spec,
                    Name = zone.Name,
                    Layer = zone.Layer,
                    Values = zone.Values,
                    VisualFade = visual,
                    LightFade = light,
                    Order = zone.Order,
                    IsStations = zone.IsStations,
                };
                result.Stations.AddRange(zone.Inside);
                foreach (ResolvedRange source in zone.Resolved)
                {
                    ResolvedRange range = source;
                    range.VisualFade = Shrink(visual, range);
                    range.LightFade = Shrink(light, range);
                    result.Ranges.Add(range);
                }
                result.Summary = Describe(result);
                Diag.Info(zone.SourceFile, zone.Spec.Line, 0, result.Summary);
                return result;
            }

            /// <summary>inside で範囲がぼかしの 2 倍より短いときは、ぼかしを範囲の長さの半分に縮めます (仕様 6.4)。</summary>
            private static double Shrink(FadeSpec fade, ResolvedRange range)
            {
                double length = fade.Length;
                if (fade.Position == FadePosition.Inside && !(range.OpenA || range.OpenB) && range.B - range.A < 2 * length)
                    length = Math.Max(0, (range.B - range.A) / 2);
                return length;
            }

            private static string Describe(ResolvedZone zone)
            {
                var text = new StringBuilder();
                text.Append("Zone『").Append(zone.Name).Append("』: ");
                if (zone.IsStations)
                {
                    text.Append(zone.Ranges.Count).Append(" 駅。");
                    for (int i = 0; i < zone.Ranges.Count; i++)
                    {
                        if (i > 0) text.Append('、');
                        text.Append(zone.Ranges[i].Description).Append(' ').Append(zone.Ranges[i].Span);
                    }
                    text.Append(" (Fade ").Append(zone.VisualFade).Append("、光は ").Append(ProfileText.FormatNumber(zone.LightFade.Length)).Append(" m)。");
                    return text.ToString();
                }

                for (int i = 0; i < zone.Ranges.Count; i++)
                {
                    if (i > 0) text.Append('、');
                    text.Append(zone.Ranges[i].Span).Append(" (").Append(zone.Ranges[i].Description).Append(')');
                }
                double length = 0;
                bool open = false;
                foreach (ResolvedRange range in zone.Ranges)
                {
                    if (range.OpenA || range.OpenB) open = true;
                    else length += range.B - range.A;
                }
                text.Append(open ? "、マップの端まで" : "、長さ " + FormatKm(length));
                text.Append("、Fade ").Append(zone.VisualFade).Append(" (光は ").Append(ProfileText.FormatNumber(zone.LightFade.Length)).Append(" m)");
                text.Append("、中の駅 ").Append(zone.Stations.Count).Append('。');

                if (zone.IsUnderground)
                {
                    var cores = new List<string>();
                    foreach (ResolvedRange range in zone.Ranges)
                    {
                        WeightOne(range, range.VisualFade, zone.VisualFade.Position, out double a, out double b);
                        a += CoreMargin;
                        b -= CoreMargin;
                        if (a < b) cores.Add((double.IsNegativeInfinity(a) ? "始まり" : ProfileText.FormatNumber(a)) + "〜" + (double.IsPositiveInfinity(b) ? "終わり" : ProfileText.FormatNumber(b)) + " m");
                    }
                    if (cores.Count > 0) text.Append("影マップを省く芯 ").Append(string.Join("、", cores)).Append(" (時速 120 km 以下のとき)。");
                }
                return text.ToString();
            }

            /// <summary>重みが 1 になる範囲です (開いた側は無限大)。</summary>
            internal static void WeightOne(ResolvedRange range, double fade, FadePosition position, out double a, out double b)
            {
                double rise, fall;
                switch (position)
                {
                    case FadePosition.Center:
                        rise = fade / 2;
                        fall = fade / 2;
                        break;
                    case FadePosition.Outside:
                        rise = 0;
                        fall = 0;
                        break;
                    default:
                        rise = fade;
                        fall = fade;
                        break;
                }
                a = range.OpenA ? double.NegativeInfinity : range.A + rise;
                b = range.OpenB ? double.PositiveInfinity : range.B - fall;
            }

            private double ClampedLength(List<ResolvedRange> ranges)
            {
                double first = double.PositiveInfinity, last = double.NegativeInfinity;
                foreach (StationPoint station in Stations)
                {
                    first = Math.Min(first, station.Location);
                    last = Math.Max(last, station.Location);
                }
                double length = 0;
                foreach (ResolvedRange range in ranges)
                {
                    double a = range.A, b = range.B;
                    if (range.OpenA) a = Math.Min(first, b);
                    if (range.OpenB) b = Math.Max(last, a);
                    if (double.IsInfinity(a) || double.IsInfinity(b)) continue;
                    length += Math.Max(0, b - a);
                }
                return length;
            }

            /// <summary>駅を距離程の順に並べたものです。同じ距離程の駅は、マップに書いた順のままにします。</summary>
            private List<StationPoint> SortedStations()
            {
                var indexed = new List<KeyValuePair<int, StationPoint>>(Stations.Count);
                for (int i = 0; i < Stations.Count; i++) indexed.Add(new KeyValuePair<int, StationPoint>(i, Stations[i]));
                indexed.Sort((x, y) =>
                {
                    int c = x.Value.Location.CompareTo(y.Value.Location);
                    return c != 0 ? c : x.Key.CompareTo(y.Key);
                });
                var sorted = new List<StationPoint>(indexed.Count);
                foreach (KeyValuePair<int, StationPoint> pair in indexed) sorted.Add(pair.Value);
                return sorted;
            }

            private static string FormatKm(double meters) => (meters / 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km";

        }
    }
}
