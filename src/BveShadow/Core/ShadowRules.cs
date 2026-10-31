using System;
using System.Collections.Generic;
using System.IO;

using BveShadow.Core.Profile;

namespace BveShadow.Core
{
    /// <summary>ストラクチャーごとに影の扱いを変える指定です。</summary>
    [Flags]
    public enum ShadowFlags
    {
        None = 0,
        NoCastShadow = 1,
        NoReceiveShadow = 2,
        NoShadow = NoCastShadow | NoReceiveShadow,

        /// <summary>自動の除外を無視して、必ず影を落とします。</summary>
        AlwaysCastShadow = 4,

        /// <summary>自動の除外を無視して、必ず影を受けます。</summary>
        AlwaysReceiveShadow = 8,

        /// <summary>
        /// 自動の判定を無視して、必ずアルファテストで硬く抜かせます。
        /// 柵や架線柱など、縁をはっきりさせたいストラクチャーに使います。
        /// </summary>
        HardCutout = 16,

        /// <summary>
        /// 自動の判定を無視して、BVE の描き方のままにします。
        /// ホームドアのガラスのように、わざと薄くしてある面を守ります。
        /// </summary>
        NoHardCutout = 32,

        /// <summary>
        /// 光源 (自己発光物) として扱います。自分は影も AO も受けず、影と AO は周りに落とします。
        /// 自己発光が最大 (0.95 以上) の面は、指定しなくてもこの扱いです。それより弱い自己発光の灯りに使います。
        /// </summary>
        LightSource = 64,

        /// <summary>
        /// 自己発光が最大でも、光源ではない普通の物として影を受けます。板ごと自己発光にした支柱などに使います。
        /// LightSource と両方当てはまるときは、こちらが勝ちます。
        /// </summary>
        NotLightSource = 128,

        /// <summary>
        /// RailSim の Transparent と同じく、影を落とさず受けもせず、ほかの物を描き終えてから描きます。
        /// BVE では、その面を 2 回目 (半透明の面と同じく深度を書かない描画) へ移します。光芒の板などに使います。
        /// 路線のファイルは変えず、影を切っている間は元に戻します。奥行きを書かないので、立体に使うと自分の奥の面が透けます。
        /// </summary>
        Transparent = 256,

        /// <summary>
        /// RailSim の AlphaZeroTest です。アルファが 0 の画素を捨てて奥行きを書かせない指定ですが、
        /// BVE はもとから 1 回目の描画でそうしているので、何も変わりません。RailSim の定義を写せるように受け付けます。
        /// </summary>
        AlphaZeroTest = 512,
    }

    /// <summary>
    /// BveShadow.rules.txt の内容です。ふだんは不要で、特定のストラクチャーだけ影から外したいときに使います。
    /// 1 行に「ストラクチャー名 = キーワード」を書きます。名前には * を使えます。
    /// キーワードは RailSim に合わせて NoCastShadow / NoReceiveShadow / NoShadow / Transparent などです。
    /// 名前のあとに [0, 2] のように材質番号 (RailSim の MaterialID と同じ、0 から数えた番号) を書くと、その面だけに効きます。
    /// </summary>
    public sealed class ShadowRules
    {
        private sealed class Rule
        {
            public string Pattern;
            public ShadowFlags Flags;

            /// <summary>効かせる材質番号です。null ならモデル全体です。</summary>
            public HashSet<int> Materials;

            /// <summary>書いた行です (路線の指定の書式へ移したときの知らせに使います)。</summary>
            public int Line;
        }

        /// <summary>モデル全体にしか効かない指定です。BVE はモデルを 1 回の呼び出しで描くので、面ごとには変えられません。</summary>
        private const ShadowFlags WholeModelOnly = ShadowFlags.HardCutout | ShadowFlags.NoHardCutout;

        private readonly List<Rule> Patterns = new List<Rule>();

        public static ShadowRules Empty => new ShadowRules();

        public int Count => Patterns.Count;

        /// <summary>Transparent (2 回目へ移す) を指定した行があるかどうかです。</summary>
        public bool HasTransparent { get; private set; }

        /// <summary>読んだファイルのパスです。Parse で作ったときは null です。</summary>
        public string SourcePath { get; private set; }

        public static ShadowRules Load(string path, ICollection<string> warnings)
        {
            if (!File.Exists(path)) return Empty;
            try
            {
                ShadowRules rules = Parse(File.ReadAllLines(path), warnings);
                rules.SourcePath = path;
                return rules;
            }
            catch (IOException ex)
            {
                warnings?.Add($"ルールファイルを読めないため、個別の指定を適用しません。{ex.Message}");
                return Empty;
            }
            catch (UnauthorizedAccessException ex)
            {
                warnings?.Add($"ルールファイルへのアクセスが拒否されたため、個別の指定を適用しません。{ex.Message}");
                return Empty;
            }
        }

        public static ShadowRules Parse(IEnumerable<string> lines, ICollection<string> warnings)
        {
            var rules = new ShadowRules();
            int lineNumber = 0;

            foreach (string rawLine in lines)
            {
                lineNumber++;
                int comment = rawLine.IndexOfAny(new[] { ';', '#' });
                string line = (comment < 0 ? rawLine : rawLine.Substring(0, comment)).Trim();
                if (line.Length == 0) continue;

                int separator = line.IndexOf('=');
                if (separator <= 0)
                {
                    warnings?.Add($"{lineNumber} 行目: 「ストラクチャー名 = キーワード」の形式ではありません。");
                    continue;
                }

                string pattern = line.Substring(0, separator).Trim();
                HashSet<int> materials = null;
                if (pattern.EndsWith("]", StringComparison.Ordinal))
                {
                    int open = pattern.LastIndexOf('[');
                    if (open < 0 || !TryParseMaterials(pattern.Substring(open + 1, pattern.Length - open - 2), out materials))
                    {
                        warnings?.Add($"{lineNumber} 行目: 材質番号は「名前[0, 2]」のように、0 以上の整数をカンマで区切って書きます。この行を適用しません。");
                        continue;
                    }
                    pattern = pattern.Substring(0, open).Trim();
                }
                if (pattern.Length == 0)
                {
                    warnings?.Add($"{lineNumber} 行目: ストラクチャー名が空のため、この行を適用しません。");
                    continue;
                }
                ShadowFlags flags = ShadowFlags.None;
                bool ok = true;

                foreach (string word in line.Substring(separator + 1).Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    switch (word.ToLowerInvariant())
                    {
                        case "nocastshadow": flags |= ShadowFlags.NoCastShadow; break;
                        case "noreceiveshadow": flags |= ShadowFlags.NoReceiveShadow; break;
                        case "noshadow": flags |= ShadowFlags.NoShadow; break;
                        case "alwayscastshadow": flags |= ShadowFlags.AlwaysCastShadow; break;
                        case "hardcutout": flags |= ShadowFlags.HardCutout; break;
                        case "nohardcutout": flags |= ShadowFlags.NoHardCutout; break;
                        case "alwaysreceiveshadow": flags |= ShadowFlags.AlwaysReceiveShadow; break;
                        case "lightsource": flags |= ShadowFlags.LightSource; break;
                        case "notlightsource": flags |= ShadowFlags.NotLightSource; break;
                        // RailSim と同じく、影を落とさず受けもしません。
                        case "transparent": flags |= ShadowFlags.Transparent | ShadowFlags.NoShadow; break;
                        case "alphazerotest": flags |= ShadowFlags.AlphaZeroTest; break;
                        default:
                            warnings?.Add($"{lineNumber} 行目: 不明なキーワード「{word}」があるため、この行を適用しません。");
                            ok = false;
                            break;
                    }
                }

                if (ok && materials != null && (flags & WholeModelOnly) != 0)
                {
                    warnings?.Add($"{lineNumber} 行目: HardCutout と NoHardCutout はモデル全体にしか指定できません (BVE はモデルを 1 回で描くため)。材質番号を外してください。この行を適用しません。");
                    ok = false;
                }
                if (ok && flags == ShadowFlags.None)
                    warnings?.Add($"{lineNumber} 行目: キーワードが空のため、この行を適用しません。");
                if (ok && flags != ShadowFlags.None)
                {
                    rules.Patterns.Add(new Rule { Pattern = pattern, Flags = flags, Materials = materials, Line = lineNumber });
                    if ((flags & ShadowFlags.Transparent) != 0) rules.HasTransparent = true;
                }
            }

            return rules;
        }

        private static bool TryParseMaterials(string text, out HashSet<int> materials)
        {
            materials = new HashSet<int>();
            foreach (string part in text.Split(','))
            {
                if (!int.TryParse(part.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int id))
                {
                    materials = null;
                    return false;
                }
                materials.Add(id);
            }
            return true;
        }

        /// <summary>ストラクチャー名に当てはまる、モデル全体への指定 (材質番号の無い行) をまとめて返します。</summary>
        public ShadowFlags GetFlags(string structureName)
        {
            if (string.IsNullOrEmpty(structureName) || Patterns.Count == 0) return ShadowFlags.None;

            ShadowFlags flags = ShadowFlags.None;
            foreach (Rule rule in Patterns)
            {
                if (rule.Materials is null && Matches(rule.Pattern, structureName)) flags |= rule.Flags;
            }
            return flags;
        }

        /// <summary>
        /// 1 つの面 (材質番号 material) に効く指定を返します。モデル全体への指定も含みます。
        /// 材質番号は、BVE が読み込んだマテリアルの並び (X ファイルの Material の順、0 から) です。
        /// </summary>
        public ShadowFlags GetFlags(string structureName, int material)
        {
            if (string.IsNullOrEmpty(structureName) || Patterns.Count == 0) return ShadowFlags.None;

            ShadowFlags flags = ShadowFlags.None;
            foreach (Rule rule in Patterns)
            {
                if ((rule.Materials is null || rule.Materials.Contains(material)) && Matches(rule.Pattern, structureName)) flags |= rule.Flags;
            }
            return flags & ~WholeModelOnly;
        }

        /// <summary>
        /// 今の rules.txt の指定を、路線の指定の書式 (仕様 7.7) の Structure にします。rules.txt の層 (L3) として StructureRuleTable に渡すためです。
        /// 動きは変えません:
        /// - キーの名前は今と同じく * だけを使って比べます (LegacyKeyMatch。? はただの文字)。
        /// - 材質番号の無い行は All (モデル全体と全部の材質)、[0, 2] の行はその材質だけに当てます。
        /// - HardCutout と NoHardCutout を両方書いた行は 2 つの Structure にします (Structure には HardCutout を 1 つしか書けないため)。
        ///   同じ層なので、旗は今と同じく両方立ちます。
        /// </summary>
        public IEnumerable<StructureSpec> ToStructureSpecs()
        {
            var specs = new List<StructureSpec>();
            string file = SourcePath ?? "BveShadow.rules.txt";
            foreach (Rule rule in Patterns)
            {
                var selector = new MaterialSelector();
                if (rule.Materials is null)
                {
                    selector.All = true;
                }
                else
                {
                    selector.Indices.AddRange(rule.Materials);
                    selector.Indices.Sort();
                }

                var spec = new StructureSpec { KeyPatterns = new[] { rule.Pattern }, SourceFile = file, Line = rule.Line, LegacyKeyMatch = true };
                ShadowFlags flags = rule.Flags;
                if ((flags & ShadowFlags.Transparent) != 0)
                {
                    // Transparent は NoShadow を含みます。
                    spec.Ops.Add(new MaterialOp(MaterialKeyword.Transparent, selector, rule.Line));
                }
                else
                {
                    if ((flags & ShadowFlags.NoCastShadow) != 0) spec.Ops.Add(new MaterialOp(MaterialKeyword.NoCastShadow, selector, rule.Line));
                    if ((flags & ShadowFlags.NoReceiveShadow) != 0) spec.Ops.Add(new MaterialOp(MaterialKeyword.NoReceiveShadow, selector, rule.Line));
                }
                if ((flags & ShadowFlags.AlwaysCastShadow) != 0) spec.Ops.Add(new MaterialOp(MaterialKeyword.AlwaysCastShadow, selector, rule.Line));
                if ((flags & ShadowFlags.AlwaysReceiveShadow) != 0) spec.Ops.Add(new MaterialOp(MaterialKeyword.AlwaysReceiveShadow, selector, rule.Line));
                if ((flags & ShadowFlags.LightSource) != 0) spec.Ops.Add(new MaterialOp(MaterialKeyword.LightSource, selector, rule.Line));
                if ((flags & ShadowFlags.NotLightSource) != 0) spec.Ops.Add(new MaterialOp(MaterialKeyword.NotLightSource, selector, rule.Line));
                if ((flags & ShadowFlags.AlphaZeroTest) != 0) spec.Ops.Add(new MaterialOp(MaterialKeyword.AlphaZeroTest, selector, rule.Line));

                bool hard = (flags & ShadowFlags.HardCutout) != 0;
                bool noHard = (flags & ShadowFlags.NoHardCutout) != 0;
                if (hard) spec.HardCutout = HardCutoutMode.Yes;
                else if (noHard) spec.HardCutout = HardCutoutMode.No;
                specs.Add(spec);

                if (hard && noHard)
                {
                    specs.Add(new StructureSpec
                    {
                        KeyPatterns = new[] { rule.Pattern },
                        SourceFile = file,
                        Line = rule.Line,
                        LegacyKeyMatch = true,
                        HardCutout = HardCutoutMode.No,
                    });
                }
            }
            return specs;
        }

        /// <summary>今の rules.txt と同じ比べ方 (* だけを使い、大文字小文字を区別しない) で、ストラクチャー名がパターンに当たるかどうかです。名前が空なら偽です。</summary>
        internal static bool MatchesName(string pattern, string structureName)
            => !string.IsNullOrEmpty(pattern) && !string.IsNullOrEmpty(structureName) && Matches(pattern, structureName);

        /// <summary>* を任意の文字列として、大文字小文字を区別せずに照合します。</summary>
        private static bool Matches(string pattern, string value)
        {
            int p = 0, v = 0, star = -1, mark = 0;
            while (v < value.Length)
            {
                if (p < pattern.Length && (pattern[p] == '*'))
                {
                    star = p++;
                    mark = v;
                }
                else if (p < pattern.Length && char.ToLowerInvariant(pattern[p]) == char.ToLowerInvariant(value[v]))
                {
                    p++;
                    v++;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    v = ++mark;
                }
                else
                {
                    return false;
                }
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }
    }
}
