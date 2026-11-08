namespace BveShadow.Core
{
    /// <summary>
    /// 取っておいた影マップに古い形 (遅れて読み込まれたテクスチャの物や、ChangeAlpha で影を落とすかどうかが変わった物) が残っているとき、
    /// どのカスケードをこのフレームで描き直すかを決めます。カスケードは番号の bit (1 &lt;&lt; 番号) で表します。
    /// 同じ物が範囲にかかるカスケードどうしは「つながり」として覚え、いっしょに描き直します。
    /// 片方だけ描き直すと、その物の影が、手前のカスケードでは新しい形、奥では古い形になり、境目で数フレームずれて見えるからです。
    /// </summary>
    public static class StaleCascades
    {
        /// <summary>同じ物が範囲にかかるカスケードの組 (mask) を、組のどのカスケードのつながりにも足します。</summary>
        public static void Link(int[] links, int mask)
        {
            for (int c = 0; c < links.Length; c++)
            {
                if ((mask & (1 << c)) != 0) links[c] |= mask;
            }
        }

        /// <summary>start のカスケードから、つながりをたどって届くカスケードをすべて集めた bit を返します (start を含みます)。</summary>
        public static int Group(int[] links, int start, int count)
        {
            int group = 1 << start;
            int previous;
            do
            {
                previous = group;
                for (int c = 0; c < count; c++)
                {
                    if ((group & (1 << c)) != 0) group |= links[c];
                }
            }
            while (group != previous);
            int all = (1 << count) - 1;
            return group & all;
        }

        /// <summary>
        /// このフレームで描き直すカスケードの bit を返します。いちばん手前 (描く物が少ない) が古ければすぐに描き直し、
        /// ほかは古いもののうちいちばん近い 1 枚を選びます。どちらも、つながったカスケードをいっしょに含めます。
        /// stale に無いカスケード (もう描き直した物) は含めません。
        /// </summary>
        public static int Pick(int stale, int[] links, int count)
        {
            int pick = 0;
            if ((stale & 1) != 0) pick |= Group(links, 0, count);
            for (int c = 1; c < count; c++)
            {
                int bit = 1 << c;
                if ((stale & bit) == 0 || (pick & bit) != 0) continue;
                pick |= Group(links, c, count);
                break;
            }
            return pick & stale;
        }
    }
}
