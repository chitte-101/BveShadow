using System;
using System.Collections.Generic;
using System.IO;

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
    }

    /// <summary>
    /// BveShadow.rules.txt の内容です。ふだんは不要で、特定のストラクチャーだけ影から外したいときに使います。
    /// 1 行に「ストラクチャー名 = キーワード」を書きます。名前には * を使えます。
    /// キーワードは RailSim に合わせて NoCastShadow / NoReceiveShadow / NoShadow です。
    /// </summary>
    public sealed class ShadowRules
    {
        private readonly List<KeyValuePair<string, ShadowFlags>> Patterns = new List<KeyValuePair<string, ShadowFlags>>();

        public static ShadowRules Empty => new ShadowRules();

        public int Count => Patterns.Count;

        public static ShadowRules Load(string path, ICollection<string> warnings)
        {
            if (!File.Exists(path)) return Empty;
            try
            {
                return Parse(File.ReadAllLines(path), warnings);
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
                        case "alwaysreceiveshadow": flags |= ShadowFlags.AlwaysReceiveShadow; break;
                        default:
                            warnings?.Add($"{lineNumber} 行目: 不明なキーワード「{word}」があるため、この行を適用しません。");
                            ok = false;
                            break;
                    }
                }

                if (ok && flags == ShadowFlags.None)
                    warnings?.Add($"{lineNumber} 行目: キーワードが空のため、この行を適用しません。");
                if (ok && flags != ShadowFlags.None) rules.Patterns.Add(new KeyValuePair<string, ShadowFlags>(pattern, flags));
            }

            return rules;
        }

        /// <summary>ストラクチャー名に当てはまる指定をまとめて返します。</summary>
        public ShadowFlags GetFlags(string structureName)
        {
            if (string.IsNullOrEmpty(structureName) || Patterns.Count == 0) return ShadowFlags.None;

            ShadowFlags flags = ShadowFlags.None;
            foreach (KeyValuePair<string, ShadowFlags> pattern in Patterns)
            {
                if (Matches(pattern.Key, structureName)) flags |= pattern.Value;
            }
            return flags;
        }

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
