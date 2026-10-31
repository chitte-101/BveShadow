using System;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 編集距離 (レーベンシュタイン距離) です。知らない指定と見つからない駅名に「もしかして」を添えるのに使います (仕様 12.3)。
    /// 読み込み時にだけ使います。
    /// </summary>
    public static class EditDistance
    {
        /// <summary>a を b にするのに要る、1 文字の挿入・削除・置き換えの最小の回数です。大文字と小文字は区別しません。</summary>
        public static int Compute(string a, string b)
        {
            if (a is null) a = string.Empty;
            if (b is null) b = string.Empty;
            if (a.Length == 0) return b.Length;
            if (b.Length == 0) return a.Length;

            var previous = new int[b.Length + 1];
            var current = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) previous[j] = j;

            for (int i = 1; i <= a.Length; i++)
            {
                current[0] = i;
                char ca = char.ToLowerInvariant(a[i - 1]);
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = ca == char.ToLowerInvariant(b[j - 1]) ? 0 : 1;
                    current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                }
                int[] swap = previous;
                previous = current;
                current = swap;
            }
            return previous[b.Length];
        }
    }
}
