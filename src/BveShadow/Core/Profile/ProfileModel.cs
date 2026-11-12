using System;
using System.Collections.Generic;
using System.Text;

namespace BveShadow.Core.Profile
{
    /// <summary>路線の指定の層です (仕様 1.1)。下の値ほど弱い層です。</summary>
    public enum ProfileLayer
    {
        /// <summary>読み込んだマップと同じフォルダーの BveShadow.txt と BveShadow.*.txt (路線の作者)。</summary>
        L1Author,

        /// <summary>&lt;拡張&gt;\BveShadow.Routes\ の下の *.txt (利用者が入れる、他人の路線に足す指定)。Target が必須です。</summary>
        L2Distribution,

        /// <summary>&lt;拡張&gt;\BveShadow.rules.txt (今の形式)。この書式のファイルではありません。</summary>
        L3Rules,

        /// <summary>&lt;拡張&gt;\BveShadow.user.txt (利用者)。</summary>
        L4User,
    }

    /// <summary>ファイルの頭 (PluginHeader) の中身です。</summary>
    public sealed class ProfileHeader
    {
        /// <summary>BveShadowVersion です。</summary>
        public double Version;

        /// <summary>PluginType です (Route か User)。</summary>
        public string Type;

        public string Name;
        public string Author;

        /// <summary>Description の行です。</summary>
        public string[] Description = new string[0];
    }

    /// <summary>
    /// Map ブロックで絞る条件です (仕様 2.2)。入れ子の Map ブロックは Parent でたどり、全部を満たすときだけ当たります。
    /// </summary>
    public sealed class MapCondition
    {
        public MapCondition(string[] include, string[] exclude, MapCondition parent)
        {
            Include = include ?? new string[0];
            Exclude = exclude ?? new string[0];
            Parent = parent;
        }

        /// <summary>Map "パターン", … のパターンです (どれかに当たれば当たり)。</summary>
        public string[] Include { get; }

        /// <summary>その Map ブロックの中に書いた ExcludeMap のパターンです (どれかに当たれば外す)。</summary>
        public string[] Exclude { get; }

        /// <summary>外側の Map ブロックの条件です。無ければ null です。</summary>
        public MapCondition Parent { get; }

        /// <summary>実際に読み込んだマップ (整えたフルパス) が、この条件と外側の条件をすべて満たすかどうかです。</summary>
        public bool Matches(string mapPath)
        {
            for (MapCondition c = this; c != null; c = c.Parent)
            {
                if (c.Include.Length > 0 && !PathPattern.MatchAnySuffix(c.Include, mapPath)) return false;
                if (PathPattern.MatchAnySuffix(c.Exclude, mapPath)) return false;
            }
            return true;
        }
    }

    /// <summary>当てるシナリオ (Target) です (仕様 2.1)。違う欄は「かつ」、同じ欄に並べた値は「または」、書かなかった欄は調べません。</summary>
    public sealed class TargetSpec
    {
        public string[] RouteTitle = new string[0];
        public string[] Scenario = new string[0];
        public string[] Map = new string[0];
        public string[] ExcludeMap = new string[0];
        public string[] StructureList = new string[0];
        public int Line;

        /// <summary>欄を 1 つも書いていないかどうかです。</summary>
        public bool IsEmpty =>
            RouteTitle.Length == 0 && Scenario.Length == 0 && Map.Length == 0 && ExcludeMap.Length == 0 && StructureList.Length == 0;

        /// <summary>
        /// シナリオに当たるかどうかを調べます。reason には、どの欄のどのパターンで当たったか・外れたかを書きます (ログに出すため)。
        /// パスは PathPattern.Normalize で整えたものを渡してください。
        /// </summary>
        public bool Matches(string routeTitle, string scenarioPath, string mapPath, IEnumerable<string> structureLists, out string reason)
        {
            var hits = new List<string>();

            if (RouteTitle.Length > 0)
            {
                string title = routeTitle?.Trim() ?? string.Empty;
                string hit = null;
                foreach (string pattern in RouteTitle)
                    if (PathPattern.MatchWhole(pattern, title))
                    {
                        hit = pattern;
                        break;
                    }
                if (hit is null)
                {
                    reason = $"RouteTitle が「{title}」に当たりません。";
                    return false;
                }
                hits.Add($"RouteTitle「{hit}」");
            }

            if (!MatchField("Scenario", Scenario, scenarioPath, hits, out reason)) return false;
            if (!MatchField("Map", Map, mapPath, hits, out reason)) return false;

            foreach (string pattern in ExcludeMap)
                if (PathPattern.MatchSuffix(pattern, mapPath))
                {
                    reason = $"ExcludeMap「{pattern}」が {mapPath} に当たったので外しました。";
                    return false;
                }

            if (StructureList.Length > 0)
            {
                string hit = null;
                if (structureLists != null)
                    foreach (string list in structureLists)
                    {
                        foreach (string pattern in StructureList)
                            if (PathPattern.MatchSuffix(pattern, list))
                            {
                                hit = $"StructureList「{pattern}」が {list}";
                                break;
                            }
                        if (hit != null) break;
                    }
                if (hit is null)
                {
                    reason = "StructureList のどのパターンも、このマップが読み込んだストラクチャーリストに当たりません。";
                    return false;
                }
                hits.Add(hit);
            }

            reason = hits.Count == 0 ? "Target の欄が無いので、すべてのシナリオに当たります。" : string.Join("、", hits) + " に当たりました。";
            return true;
        }

        private static bool MatchField(string field, string[] patterns, string path, List<string> hits, out string reason)
        {
            reason = null;
            if (patterns.Length == 0) return true;
            foreach (string pattern in patterns)
                if (PathPattern.MatchSuffix(pattern, path))
                {
                    hits.Add($"{field}「{pattern}」が {path}");
                    return true;
                }
            reason = $"{field} のどのパターンも {path ?? "(無し)"} に当たりません。";
            return false;
        }
    }

    /// <summary>範囲の端の書き方です (仕様 6.2)。</summary>
    public enum EdgeKind
    {
        /// <summary>マップの距離程 [m] です。</summary>
        Number,

        /// <summary>その駅の停止位置です。</summary>
        Station,

        /// <summary>「駅」から「方の駅」の方へ距離 [m] ずらした所です (負なら反対へ)。</summary>
        Offset,

        /// <summary>もう一方の端から見て「駅」のある側の、マップの端です。</summary>
        MapEnd,
    }

    /// <summary>範囲の端の 1 つの候補です。</summary>
    public struct EdgeSpec
    {
        public EdgeKind Kind;

        /// <summary>距離程です (Kind が Number のとき)。</summary>
        public double Number;

        /// <summary>駅の名前のパターンです (Station、Offset、MapEnd のとき)。</summary>
        public string Station;

        /// <summary>ずらす向きを決める「方の駅」の名前のパターンです (Offset のとき)。</summary>
        public string Toward;

        /// <summary>ずらす距離 [m] です (Offset のとき)。</summary>
        public double Offset;

        public int Line;

        /// <summary>ログに出す形です。</summary>
        public override string ToString()
        {
            switch (Kind)
            {
                case EdgeKind.Number: return ProfileText.FormatNumber(Number);
                case EdgeKind.Station: return $"\"{Station}\"";
                case EdgeKind.Offset: return $"\"{Station}\", \"{Toward}\", {ProfileText.FormatNumber(Offset)}";
                default: return $"MapEnd, \"{Station}\"";
            }
        }
    }

    /// <summary>1 つの範囲 (From と To の組、または Range = All) です。From と To は上から順に試す候補です。</summary>
    public sealed class RangeSpec
    {
        public List<EdgeSpec> From = new List<EdgeSpec>();
        public List<EdgeSpec> To = new List<EdgeSpec>();

        /// <summary>マップ全体 (Range = All;) かどうかです。</summary>
        public bool All;

        public int Line;
    }

    /// <summary>駅のホームの範囲 (Stations、Within、Before、After) です (仕様 6.3)。</summary>
    public sealed class StationsSpec
    {
        public const double DefaultBefore = 200;
        public const double DefaultAfter = 30;

        /// <summary>Stations の駅の名前のパターンです。書いていなければ null です (上の層から Before・After だけを書き換えるとき)。</summary>
        public string[] Patterns;

        /// <summary>Within の Zone の名前です。書いていなければ null です。</summary>
        public string[] Within;

        /// <summary>停止位置の手前 [m] です。書いていなければ null (既定 200) です。</summary>
        public double? Before;

        /// <summary>停止位置の先 [m] です。書いていなければ null (既定 30) です。</summary>
        public double? After;
    }

    /// <summary>ぼかしの位置です (仕様 6.4)。</summary>
    public enum FadePosition
    {
        Inside,
        Center,
        Outside,
    }

    /// <summary>ぼかし (Fade) です。</summary>
    public struct FadeSpec
    {
        public static readonly FadeSpec Default = new FadeSpec(60, FadePosition.Inside);

        public FadeSpec(double length, FadePosition position)
        {
            Length = length;
            Position = position;
        }

        /// <summary>ぼかしの長さ [m] です (0〜500)。</summary>
        public double Length;

        public FadePosition Position;

        public override string ToString() => $"{ProfileText.FormatNumber(Length)} m {Position.ToString().ToLowerInvariant()}";
    }

    /// <summary>Underground と Platform の値です。</summary>
    public enum ZoneSwitch
    {
        No,
        Yes,

        /// <summary>自動の判定 (SunProbe、ini の駅の範囲) に任せます。</summary>
        Auto,
    }

    /// <summary>区間の TunnelLighting の値です (ini と同じ語・同じ意味)。</summary>
    public enum ZoneTunnelLighting
    {
        Route,
        Dark,
    }

    /// <summary>WhiteBalance の当て先です (仕様 6.5)。</summary>
    public enum WhiteBalanceMode
    {
        /// <summary>画面全体の色の補正です (既定)。</summary>
        Screen,

        /// <summary>BVE の光の色です (照らされた面だけ)。</summary>
        Light,
    }

    /// <summary>区間の WhiteBalance の値です。</summary>
    public struct WhiteBalanceValue
    {
        /// <summary>色温度 [K] です (2000〜20000)。</summary>
        public float Kelvin;

        /// <summary>緑〜マゼンタの補正です (−1〜1)。</summary>
        public float Tint;

        /// <summary>Tint を書いたかどうかです。書いていなければ、区間の外の値 (ini の RouteTint) のままにします。</summary>
        public bool HasTint;

        public WhiteBalanceMode Mode;
    }

    /// <summary>区間の値の 1 つの項目です。Set が偽なら、その Zone はこの項目を書いていません。</summary>
    public struct ZoneValue<T>
    {
        public bool Set;
        public T Value;

        /// <summary>書いた行です (ログに出すため)。</summary>
        public int Line;

        public ZoneValue(T value, int line)
        {
            Set = true;
            Value = value;
            Line = line;
        }
    }

    /// <summary>区間の値の 12 項目です (仕様 6.5)。書かなかった項目は Set が偽です。</summary>
    public sealed class ZoneValues
    {
        // 路線の事実
        public ZoneValue<ZoneSwitch> Underground;
        public ZoneValue<ZoneSwitch> Platform;
        public ZoneValue<ZoneTunnelLighting> TunnelLighting;
        public ZoneValue<float> TunnelAmbient;

        // 路線の見え方
        public ZoneValue<WhiteBalanceValue> WhiteBalance;
        public ZoneValue<float> SaturationScale;
        public ZoneValue<float> Exposure;
        public ZoneValue<float> FlatLight;

        // 好みを弱める倍率
        public ZoneValue<float> StrengthScale;
        public ZoneValue<float> AmbientOcclusionScale;
        public ZoneValue<float> GlareScale;
        public ZoneValue<float> LocalLightScale;

        /// <summary>1 つでも項目を書いたかどうかです。</summary>
        public bool Any =>
            Underground.Set || Platform.Set || TunnelLighting.Set || TunnelAmbient.Set
            || WhiteBalance.Set || SaturationScale.Set || Exposure.Set || FlatLight.Set
            || StrengthScale.Set || AmbientOcclusionScale.Set || GlareScale.Set || LocalLightScale.Set;
    }

    /// <summary>区間 (Zone) の指定です (仕様 6 章)。</summary>
    public sealed class ZoneSpec
    {
        /// <summary>Zone の名前です ("ファイル名:名前" のときは : の右)。</summary>
        public string Name;

        /// <summary>"KTKH_浅草線.txt:地下駅" のように書いたときの : の左 (ファイル名) です。書いていなければ null です。</summary>
        public string QualifierFile;

        /// <summary>この Zone を書いたファイルのパスです。</summary>
        public string SourceFile;

        /// <summary>囲んだ Map ブロックの条件です。Map ブロックの外なら null です。</summary>
        public MapCondition MapCondition;

        /// <summary>範囲です (Zone に直接書いた From・To は 1 つの範囲になります)。</summary>
        public List<RangeSpec> Ranges = new List<RangeSpec>();

        /// <summary>駅のホームの範囲です。Stations・Within・Before・After のどれも書いていなければ null です。</summary>
        public StationsSpec Stations;

        /// <summary>ぼかしです。書いていなければ null (既定 60 m inside) です。</summary>
        public FadeSpec? Fade;

        /// <summary>Active です。書いていなければ null (yes) です。</summary>
        public bool? Active;

        /// <summary>この Zone を使わないマップのパターンです。</summary>
        public string[] ExcludeMap = new string[0];

        public ZoneValues Values = new ZoneValues();

        /// <summary>
        /// 範囲の文 (From、To、Range、Stations、Within) を使える形で書いたかどうかです。
        /// 上の層からの書き換えで、真なら範囲を丸ごと置き換え、偽なら下の範囲のままにします (仕様 6.6)。
        /// </summary>
        public bool HasRangeStatements;

        public int Line;

        /// <summary>ログに出す名前です ("ファイル名:名前" の形も)。</summary>
        public string DisplayName => QualifierFile is null ? Name : QualifierFile + ":" + Name;

        public override string ToString() => $"Zone「{DisplayName}」({Line} 行目)";
    }

    /// <summary>モデル全体の抜き方 (HardCutout) です。</summary>
    public enum HardCutoutMode
    {
        /// <summary>ini の CutoutRender に従います。</summary>
        Auto,

        /// <summary>必ずアルファテストで硬く抜きます。</summary>
        Yes,

        /// <summary>BVE の描き方のままにします。</summary>
        No,
    }

    /// <summary>材質ごとの指定の語です (仕様 7.3)。</summary>
    public enum MaterialKeyword
    {
        NoCastShadow,
        NoReceiveShadow,
        NoShadow,
        Transparent,
        AlphaZeroTest,
        AlwaysCastShadow,
        AlwaysReceiveShadow,
        LightSource,
        NotLightSource,
        AutoShadow,
    }

    /// <summary>番号の範囲 (<c>9-11</c>) です。両端を含みます。</summary>
    public struct IntRange
    {
        public IntRange(int from, int to)
        {
            From = from;
            To = to;
        }

        public int From;
        public int To;

        public bool Contains(int value) => value >= From && value <= To;

        public override string ToString() => From == To ? From.ToString() : $"{From}-{To}";
    }

    /// <summary>
    /// 材質の選び方です (仕様 7.2)。番号、番号の範囲、All、テクスチャの名前のパターンを並べたもので、どれかに当たれば当たりです。
    /// テクスチャの名前は .x を読まないと分からないので、ここでは番号の分だけを Contains で調べます。
    /// </summary>
    public sealed class MaterialSelector
    {
        public List<int> Indices = new List<int>();
        public List<IntRange> Ranges = new List<IntRange>();
        public bool All;

        /// <summary>テクスチャのファイル名のパターンです (\ を含めばパスの末尾と比べます)。</summary>
        public List<string> TexturePatterns = new List<string>();

        /// <summary>何も選んでいないかどうかです。</summary>
        public bool IsEmpty => !All && Indices.Count == 0 && Ranges.Count == 0 && TexturePatterns.Count == 0;

        /// <summary>番号・範囲・All でその材質を選んでいるかどうかです (テクスチャの名前は見ません)。</summary>
        public bool ContainsIndex(int index)
        {
            if (All) return true;
            foreach (int i in Indices) if (i == index) return true;
            foreach (IntRange range in Ranges) if (range.Contains(index)) return true;
            return false;
        }

        /// <summary>ほかの選び方を足します (RestoreMaterial を何行も書いたとき)。</summary>
        public void AddFrom(MaterialSelector other)
        {
            if (other is null) return;
            All |= other.All;
            Indices.AddRange(other.Indices);
            Ranges.AddRange(other.Ranges);
            TexturePatterns.AddRange(other.TexturePatterns);
        }

        public override string ToString()
        {
            var parts = new List<string>();
            if (All) parts.Add("All");
            foreach (int i in Indices) parts.Add(i.ToString());
            foreach (IntRange range in Ranges) parts.Add(range.ToString());
            foreach (string pattern in TexturePatterns) parts.Add("\"" + pattern + "\"");
            return string.Join(", ", parts);
        }
    }

    /// <summary>材質ごとの指定の 1 文 (<c>LightSource = "light.dds";</c>) です。</summary>
    public sealed class MaterialOp
    {
        public MaterialOp(MaterialKeyword keyword, MaterialSelector selector, int line)
        {
            Keyword = keyword;
            Selector = selector;
            Line = line;
        }

        public MaterialKeyword Keyword { get; }
        public MaterialSelector Selector { get; }
        public int Line { get; }
    }

    /// <summary>ChangeMaterial の 1 つのブロックです (仕様 7.5)。書いていない欄は null です。</summary>
    public sealed class ChangeMaterialSpec
    {
        public MaterialSelector Target;

        /// <summary>拡散色 (赤・緑・青・アルファ、0〜1) です。</summary>
        public float[] Diffuse;

        /// <summary>環境光の色 (赤・緑・青、0〜1) です。</summary>
        public float[] Ambient;

        /// <summary>鏡面反射の色 (赤・緑・青、0〜1) です。</summary>
        public float[] Specular;

        /// <summary>自己発光の色 (赤・緑・青、0〜1) です。</summary>
        public float[] Emissive;

        /// <summary>鏡面反射の鋭さ (0〜1000) です。</summary>
        public float? Power;

        public int Line;
    }

    /// <summary>
    /// ChangeAlpha の値の種類です (仕様 7.5.1)。RailSim II の CAlphaChanger (数、DayAlpha、NightAlpha) に、
    /// BveShadow 独自の DarkAlpha と TunnelAlpha を足したものです。
    /// </summary>
    public enum AlphaKind
    {
        /// <summary>決まった数 (0〜1) です。</summary>
        Constant,

        /// <summary>昼の度合いです。RailSim と同じく clamp((sin(太陽の高さ) − NightThreshold) × 10, 0, 1) で、路線の光が暗い (夜の度合い) ときも夜とみなします。</summary>
        DayAlpha,

        /// <summary>夜の度合いです (1 − DayAlpha)。</summary>
        NightAlpha,

        /// <summary>BveShadow 独自。夜か、トンネル・地下の中で 1 になります (max(NightAlpha, 地下の度合い))。</summary>
        DarkAlpha,

        /// <summary>BveShadow 独自。トンネル・地下の中でだけ 1 になります (地下の度合い)。</summary>
        TunnelAlpha,
    }

    /// <summary>ChangeAlpha の 1 文 (<c>ChangeAlpha = 3, NightAlpha;</c>) です (仕様 7.5.1)。</summary>
    public sealed class ChangeAlphaSpec
    {
        /// <summary>書き換える材質です (最後の値より前に並べたもの)。</summary>
        public MaterialSelector Target;

        public AlphaKind Kind;

        /// <summary>Kind が Constant のときのアルファ (0〜1) です。</summary>
        public float Value;

        /// <summary>DayAlpha と NightAlpha の境 (sin(太陽の高さ)、−1〜1) です。ファイルの頭の NightThreshold (書かなければ 0) を写します。</summary>
        public float NightThreshold;

        public int Line;
    }

    /// <summary>ストラクチャーと材質の指定 (Structure) です (仕様 7 章)。</summary>
    public sealed class StructureSpec
    {
        /// <summary>ストラクチャーリストの左の列 (キー) のパターンです。空なら全部のキーです。</summary>
        public string[] KeyPatterns = new string[0];

        /// <summary>キーを定義したリストのパスのパターンです (末尾の一致)。</summary>
        public string[] StructureList = new string[0];

        /// <summary>リストに書いてある .x のパスのパターンです (末尾の一致)。</summary>
        public string[] XFile = new string[0];

        /// <summary>この Structure を使わないマップのパターンです。</summary>
        public string[] ExcludeMap = new string[0];

        /// <summary>囲んだ Map ブロックの条件です。Map ブロックの外なら null です。</summary>
        public MapCondition MapCondition;

        /// <summary>この Structure を書いたファイルのパスです。</summary>
        public string SourceFile;

        /// <summary>CastShadow = no; (NoCastShadow = All と同じ) を書いたかどうかです。</summary>
        public bool CastShadowNo;

        /// <summary>HardCutout です。書いていなければ null です。</summary>
        public HardCutoutMode? HardCutout;

        /// <summary>材質ごとの指定を書いた順に並べたものです。</summary>
        public List<MaterialOp> Ops = new List<MaterialOp>();

        public List<ChangeMaterialSpec> Changes = new List<ChangeMaterialSpec>();

        /// <summary>ChangeAlpha を書いた順に並べたものです。</summary>
        public List<ChangeAlphaSpec> Alphas = new List<ChangeAlphaSpec>();

        /// <summary>RestoreMaterial で選んだ材質です。書いていなければ null です。</summary>
        public MaterialSelector Restore;

        /// <summary>選ぶ条件に誤りがあるなどで、この Structure を使わないかどうかです。</summary>
        public bool Invalid;

        /// <summary>
        /// rules.txt (L3) から作った指定かどうかです (ShadowRules.ToStructureSpecs)。真なら、キーの名前を今の rules.txt と同じ比べ方
        /// (* だけを使い、? はただの文字) で比べます。rules.txt の動きを変えないためです。
        /// </summary>
        public bool LegacyKeyMatch;

        public int Line;

        /// <summary>選ぶ条件 (キー、StructureList、XFile) を 1 つも書いていないかどうかです (全部のキーに当たります)。</summary>
        public bool SelectsAll => KeyPatterns.Length == 0 && StructureList.Length == 0 && XFile.Length == 0;

        public override string ToString()
        {
            var text = new StringBuilder("Structure");
            if (KeyPatterns.Length > 0) text.Append(" \"").Append(string.Join("\", \"", KeyPatterns)).Append('"');
            text.Append(" (").Append(Line).Append(" 行目)");
            return text.ToString();
        }
    }

    /// <summary>点が 2 つ以上あり、どの Line も使えないときの、北の向きの決め方 (Sun の Fit) です。</summary>
    public enum SunFit
    {
        /// <summary>隣り合う点の区間ごとに向きを決め、距離程に沿ってなめらかにつなぎます。</summary>
        Local,

        /// <summary>すべての点から 1 つの向きを決めます。</summary>
        Global,

        /// <summary>マップにある点のうち、線路の上でいちばん離れた 2 点 (両端) を結んで 1 つの向きを決めます (既定)。</summary>
        Ends,
    }

    /// <summary>
    /// Sun の Line (北の向きを決めるのに結ぶ 2 つの Point) です。マップごとに、両方の点がそのマップにある初めの Line を使います。
    /// </summary>
    public sealed class SunLineSpec
    {
        /// <summary>結ぶ点です (同じ Sun の Point)。</summary>
        public SunPointSpec A;
        public SunPointSpec B;

        public int Line;

        /// <summary>知らせに出す形です (『高砂』〜『金沢文庫』)。</summary>
        public string DisplayName => $"『{A.DisplayName}』〜『{B.DisplayName}』";
    }

    /// <summary>Sun の Point (線路の上の場所と、その場所の地図の緯度・経度) です。</summary>
    public sealed class SunPointSpec
    {
        /// <summary>距離程 [m] です。駅の名前で書いたときは null です。</summary>
        public double? Location;

        /// <summary>駅の名前のパターンです。距離程で書いたときは null です。</summary>
        public string Station;

        /// <summary>緯度 [度] です。南緯は負の数です。</summary>
        public double Latitude;

        /// <summary>経度 [度] (−180〜180) です。西経は負の数です。</summary>
        public double Longitude;

        /// <summary>場所を書いたとおりの形です (知らせに使います)。</summary>
        public string SourceText;

        public int Line;

        /// <summary>知らせに出す名前です (駅の名前か、距離程)。</summary>
        public string DisplayName => Station ?? (ProfileText.FormatNumber(Location ?? 0) + " m");
    }

    /// <summary>Sun の Bearing (その場所で距離程が増える向きの、真北から時計回りの方位) です。</summary>
    public sealed class SunBearingSpec
    {
        /// <summary>測った場所の距離程 [m] です。駅の名前で書いたときと、場所を書かなかったときは null です。</summary>
        public double? Location;

        /// <summary>測った場所の駅の名前のパターンです。無ければ null です。</summary>
        public string Station;

        /// <summary>方位 [度] (0 以上 360 未満) です。</summary>
        public double Degrees;

        public int Line;

        /// <summary>場所を書いたかどうかです。書いていなければ、1 つだけある Point の場所で測ったものとします。</summary>
        public bool HasPlace => Location.HasValue || Station != null;
    }

    /// <summary>
    /// 太陽の向きを決める路線の事実 (Sun ブロック) です。線路の上の点と地図の緯度・経度の組から、真北の向きと場所 (緯度・経度・時差) が決まります。
    /// 駅の名前は、読み込んだマップごとに SunResolver が距離程に直します。
    /// </summary>
    public sealed class SunSpec
    {
        /// <summary>書いたファイルのフルパスです。</summary>
        public string SourceFile;

        public ProfileLayer Layer;

        /// <summary>Map ブロックの中に書いたときの条件です。ファイルの頭に書いたときは null です。</summary>
        public MapCondition MapCondition;

        public List<SunPointSpec> Points = new List<SunPointSpec>();
        public List<SunBearingSpec> Bearings = new List<SunBearingSpec>();

        /// <summary>北の向きを決めるのに結ぶ点の組 (書いた順) です。マップごとに、両方の点がある初めの組を使います。</summary>
        public List<SunLineSpec> Lines = new List<SunLineSpec>();

        /// <summary>点を書かないときの場所 (Latitude、Longitude) [度] です。書いていなければ null です。</summary>
        public double? Latitude;
        public double? Longitude;

        /// <summary>TimeZone (UTC との差 [時間]) です。書いていなければ null (経度から見当を付けます)。</summary>
        public double? UtcOffset;

        /// <summary>North (BVE の向きでの真北 [度]。路線の初めの直線から時計回り) です。書いていなければ null です。</summary>
        public double? North;

        /// <summary>
        /// どの Line も使えないマップでの、北の向きの決め方です。既定は Ends (両端の 2 点) です。
        /// マップの形が地図と違う路線では、Local だと北が距離程で大きく変わり、駅へのジャンプで北が変わるためです。
        /// </summary>
        public SunFit Fit = SunFit.Ends;

        /// <summary>North、Latitude、Longitude を書いた行です (知らせに使います)。書いていなければ 0 です。</summary>
        public int NorthLine;
        public int LatitudeLine;
        public int LongitudeLine;

        public int Line;

        /// <summary>使える欄が 1 つも無いかどうかです。</summary>
        public bool IsEmpty
            => Points.Count == 0 && Bearings.Count == 0 && !Latitude.HasValue && !Longitude.HasValue && !UtcOffset.HasValue && !North.HasValue;

        public override string ToString() => $"Sun ({Line} 行目)";
    }

    /// <summary>1 つの路線の指定のファイルを読んだ結果です。</summary>
    public sealed class RouteProfileFile
    {
        /// <summary>ファイルのフルパスです。</summary>
        public string Path;

        /// <summary>ファイル名です ("ファイル名:Zone の名前" の書き換えで使います)。</summary>
        public string FileName;

        public ProfileLayer Layer;

        /// <summary>どの文字コードで読んだかです (ログに書くため)。</summary>
        public string EncodingName;

        public ProfileHeader Header = new ProfileHeader();

        /// <summary>Target です。書いていなければ null です。</summary>
        public TargetSpec Target;

        /// <summary>
        /// ファイルの頭に書いた NightThreshold (RailSim と同じく sin(太陽の高さ)、−1〜1) です。書いていなければ null (0 として使います)。
        /// このファイルの ChangeAlpha の DayAlpha・NightAlpha の境にだけ効きます。
        /// </summary>
        public double? NightThreshold;

        /// <summary>Zone を書いた順に並べたものです。使わない Zone (名前が _ で始まる、Track が 0 でない) は入れません。</summary>
        public List<ZoneSpec> Zones = new List<ZoneSpec>();

        /// <summary>Structure を書いた順に並べたものです。誤りのある Structure も Invalid を立てて入れます。</summary>
        public List<StructureSpec> Structures = new List<StructureSpec>();

        /// <summary>
        /// Sun を書いた順に並べたものです。ファイルの頭に 1 つと、Map ブロックごとに 1 つまでです。使える欄の無い Sun は入れません。
        /// </summary>
        public List<SunSpec> Suns = new List<SunSpec>();

        public override string ToString() => $"{FileName} ({Layer})";
    }
}
