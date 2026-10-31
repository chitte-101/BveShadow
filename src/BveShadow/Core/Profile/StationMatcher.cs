using System;
using System.Collections.Generic;
using System.Text;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 駅名の比べ方です (仕様 2.4)。停車場リストの 2 列目 (駅名) と、そこから末尾の括弧書き「(…)」「（…）」を除いた名前の、
    /// どちらかがパターン全体に当たれば当たりです。* と ? を使え、大文字と小文字は区別しません。
    /// 停車場リストの 1 列目のキー (A20 など) とは比べません。読み込み時にだけ使います。
    ///
    /// 仕様に足したこと: 比べる前に、パターンと駅名の両方から空白 (半角・全角・タブ) を除き、全角の英数字と記号を半角にそろえます。
    /// 末尾の括弧書きは「(…)」「（…）」のほかに「&lt;…&gt;」「[…]」「【…】」「〈…〉」(と全角の形) も除きます。
    /// BVE の路線の停車場リスト 936 個を調べると、表示をそろえるために「目　黒」「新 前 橋」「品  川(1)」のように空白を入れた駅名が
    /// 2530 あり (東急目黒線、福岡市営地下鉄など)、「丸　亀２」「ＪＲ俊徳道」のような全角の英数字、
    /// 「明治神宮前&lt;原宿&gt;」(副都心線)、「成　増 [3]」もありました。仕様どおりに比べると、作者はこれらを空白まで写さないと書けません。
    /// 空白と文字の幅だけが違う駅名は同じ駅なので、そろえても別の駅に当たることはありません。
    /// </summary>
    public static class StationMatcher
    {
        /// <summary>駅名がパターンに当たるかどうかです。"押上" は「押上」にも「押上(A20)」にも当たり、「泉岳寺引上げ線」や「北品川」には当たりません。</summary>
        public static bool Matches(string pattern, string stationName)
        {
            if (string.IsNullOrEmpty(pattern) || stationName is null) return false;
            string key = Key(pattern);
            if (key.Length == 0) return false;
            string name = Key(stationName);
            if (PathPattern.MatchWhole(key, name)) return true;
            string baseName = Key(BaseName(stationName));
            return baseName.Length != name.Length && PathPattern.MatchWhole(key, baseName);
        }

        /// <summary>
        /// 末尾の括弧書き「(…)」「（…）」「&lt;…&gt;」「[…]」「【…】」「〈…〉」を 1 つ除いた名前です ("押上(A20)" → "押上")。
        /// 括弧書きが無いか、除くと空になるときは、前後の空白を除いた名前そのものを返します。
        /// </summary>
        public static string BaseName(string stationName)
        {
            if (stationName is null) return null;
            string name = stationName.Trim();
            if (name.Length < 2) return name;

            char open = OpenerOf(name[name.Length - 1]);
            if (open == '\0') return name;
            // 半角と全角の括弧を組にしてもよいことにします (「(A09）」のような書き間違い)。
            char other = Fold(open) == open ? Unfold(open) : Fold(open);
            int start = name.LastIndexOf(open, name.Length - 2);
            if (other != '\0') start = Math.Max(start, name.LastIndexOf(other, name.Length - 2));
            if (start <= 0) return name;
            string baseName = name.Substring(0, start).TrimEnd(' ', '　', '\t');
            return baseName.Length == 0 ? name : baseName;
        }

        /// <summary>
        /// 比べるための形です。空白 (半角・全角・タブ) を除き、全角の英数字と記号 (U+FF01〜U+FF5E) を半角にします。
        /// </summary>
        public static string Key(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            bool plain = true;
            foreach (char c in text)
                if (c == ' ' || c == '　' || c == '\t' || (c >= '！' && c <= '～'))
                {
                    plain = false;
                    break;
                }
            if (plain) return text;

            var key = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == ' ' || c == '　' || c == '\t') continue;
                key.Append(Fold(c));
            }
            return key.ToString();
        }

        /// <summary>
        /// 見つからない駅名に添える「もしかして」の駅名を返します (例: "品川駅" → "品川(KK01)")。近いものが無ければ null です。
        /// 括弧書きを除いた名前との編集距離が 2 以内か、どちらかがもう一方を含むものから、いちばん近いものを選びます。
        /// </summary>
        public static string Suggest(string name, IEnumerable<string> names)
        {
            if (names is null || string.IsNullOrEmpty(name)) return null;
            string key = Key(name).Replace("*", string.Empty).Replace("?", string.Empty);
            if (key.Length == 0) return null;

            string best = null;
            double bestScore = double.MaxValue;
            foreach (string candidate in names)
            {
                if (string.IsNullOrEmpty(candidate)) continue;
                string full = candidate.Trim();
                string fullKey = Key(full);
                string baseKey = Key(BaseName(full));
                int distance = Math.Min(EditDistance.Compute(key, baseKey), EditDistance.Compute(key, fullKey));
                bool partial = Contains(baseKey, key) || Contains(key, baseKey);
                if (!partial && (distance > 2 || distance >= key.Length)) continue;

                double score = distance - (partial ? 0.5 : 0);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = full;
                }
            }
            return best;
        }

        /// <summary>text が part を含むかどうかです。1 文字の部分では比べません (「川」が「品川駅」に含まれる、のような当たりを避けるため)。</summary>
        private static bool Contains(string text, string part)
            => part.Length >= 2 && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        private static char Fold(char c) => c >= '！' && c <= '～' ? (char)(c - 0xFEE0) : c;

        /// <summary>半角の括弧を全角にします。全角の形が無いもの (【 〈) は '\0' です。</summary>
        private static char Unfold(char c) => c >= '!' && c <= '~' ? (char)(c + 0xFEE0) : '\0';

        /// <summary>閉じ括弧に対応する開き括弧です。閉じ括弧でなければ '\0' です。</summary>
        private static char OpenerOf(char close)
        {
            switch (close)
            {
                case ')': return '(';
                case '）': return '（';
                case '>': return '<';
                case '＞': return '＜';
                case ']': return '[';
                case '］': return '［';
                case '】': return '【';
                case '〉': return '〈';
                default: return '\0';
            }
        }
    }
}
