using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// パスとパターンの比べ方です (仕様 2.3)。パターンを \ で区切り、実際のパスの末尾の同じ数の部分と 1 つずつ比べます。
    /// 1 つの部分の中では * が 0 文字以上、? が 1 文字に当たり、* は区切りをまたぎません。大文字と小文字は区別しません。
    /// 全角と半角はそろえません。読み込み時にだけ使います。
    /// </summary>
    public static class PathPattern
    {
        /// <summary>
        /// 実際のパスを整えます: 前後の空白を除き、/ を \ にそろえ、続いた \ を 1 つにして、Path.GetFullPath で整えます
        /// (失敗したらそのまま使います)。null は null のままです。
        /// </summary>
        public static string Normalize(string path)
        {
            string text = NormalizePattern(path);
            if (string.IsNullOrEmpty(text)) return text;
            try
            {
                return Path.GetFullPath(text);
            }
            catch (ArgumentException)
            {
            }
            catch (NotSupportedException)
            {
            }
            catch (PathTooLongException)
            {
            }
            catch (SecurityException)
            {
            }
            return text;
        }

        /// <summary>
        /// パターンを整えます: 前後の空白を除き、/ を \ にそろえ、続いた \ を 1 つにします (先頭の \\ はネットワークのパスとして残します)。
        /// Path.GetFullPath は使いません (相対のパターンを今のフォルダーで解決しないため)。
        /// </summary>
        public static string NormalizePattern(string pattern)
        {
            if (pattern is null) return null;
            string text = pattern.Trim().Replace('/', '\\');
            if (text.IndexOf("\\\\", StringComparison.Ordinal) < 0) return text;

            var result = new StringBuilder(text.Length);
            int i = 0;
            bool lastWasSeparator = false;
            if (text.StartsWith("\\\\", StringComparison.Ordinal))
            {
                result.Append("\\\\");
                lastWasSeparator = true;
                i = 2;
            }
            for (; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\')
                {
                    if (lastWasSeparator) continue;
                    lastWasSeparator = true;
                }
                else
                {
                    lastWasSeparator = false;
                }
                result.Append(c);
            }
            return result.ToString();
        }

        /// <summary>
        /// パターンがパスの末尾に当たるかどうかです。パターンがドライブ名 (G:) で始まるときだけ、パス全体と比べます。
        /// パスは Normalize で整えたものを渡してください (ここでは / と続いた \ と空白だけを整えます)。
        /// </summary>
        public static bool MatchSuffix(string pattern, string path)
        {
            if (string.IsNullOrEmpty(pattern) || string.IsNullOrEmpty(path)) return false;
            List<string> patternParts = Split(NormalizePattern(pattern));
            List<string> pathParts = Split(NormalizePattern(path));
            if (patternParts.Count == 0 || patternParts.Count > pathParts.Count) return false;

            bool whole = IsDriveSegment(patternParts[0]);
            if (whole && patternParts.Count != pathParts.Count) return false;

            int offset = pathParts.Count - patternParts.Count;
            for (int i = 0; i < patternParts.Count; i++)
                if (!MatchWhole(patternParts[i], pathParts[offset + i])) return false;
            return true;
        }

        /// <summary>パターンのどれかがパスの末尾に当たるかどうかです。</summary>
        public static bool MatchAnySuffix(IEnumerable<string> patterns, string path)
        {
            if (patterns is null) return false;
            foreach (string pattern in patterns) if (MatchSuffix(pattern, path)) return true;
            return false;
        }

        /// <summary>
        /// パターンが文字列全体に当たるかどうかです。* は 0 文字以上、? は 1 文字に当たります。大文字と小文字は区別しません。
        /// 区切りを特別に扱わないので、パスの 1 つの部分や、キーと駅の名前に使います。確保はしません。
        /// </summary>
        public static bool MatchWhole(string pattern, string text)
        {
            if (pattern is null || text is null) return false;
            int p = 0, t = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    mark = t;
                }
                else if (p < pattern.Length && (pattern[p] == '?' || SameChar(pattern[p], text[t])))
                {
                    p++;
                    t++;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    t = ++mark;
                }
                else
                {
                    return false;
                }
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        /// <summary>パターンに .. の部分があるかどうかです (RailSim の相対パスを写したときの誤り。警告に使います)。</summary>
        public static bool HasParentSegment(string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) return false;
            foreach (string part in Split(NormalizePattern(pattern)))
                if (part == "..") return true;
            return false;
        }

        /// <summary>\ で区切ります。空の部分と . の部分は除きます。</summary>
        private static List<string> Split(string path)
        {
            var parts = new List<string>();
            if (string.IsNullOrEmpty(path)) return parts;
            foreach (string part in path.Split('\\'))
            {
                if (part.Length == 0 || part == ".") continue;
                parts.Add(part);
            }
            return parts;
        }

        private static bool IsDriveSegment(string part)
            => part.Length == 2 && part[1] == ':' && ((part[0] >= 'A' && part[0] <= 'Z') || (part[0] >= 'a' && part[0] <= 'z'));

        private static bool SameChar(char a, char b) => a == b || char.ToLowerInvariant(a) == char.ToLowerInvariant(b);
    }
}
