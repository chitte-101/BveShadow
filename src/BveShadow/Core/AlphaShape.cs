namespace BveShadow.Core
{
    /// <summary>
    /// テクスチャのアルファを測った結果と、「抜き」かどうかの判断です。
    ///
    /// 抜きの絵では、中間のアルファはふちの 1〜2 画素にしか現れず、どの画素も
    /// すぐ隣に透明か不透明を持ちます。
    /// ホームドアのガラスのように、わざと薄くしてある面では、その内側の画素は
    /// 上下左右とも中間になります。ここを数えれば両者を分けられます。
    ///
    /// 判断を外したときに、どの数値で外したのかが分からないと直しようがないので、
    /// 測った値をそのまま残し、調査データ (textures.csv) に書き出します。
    /// </summary>
    public class AlphaShape
    {
        /// <summary>これ未満を透明とみなします。</summary>
        public const int ClearLevel = 16;

        /// <summary>これを超えると不透明とみなします。</summary>
        public const int SolidLevel = 239;

        public int Width;
        public int Height;

        /// <summary>透明な画素の数です。</summary>
        public int Clear;

        /// <summary>透明でも不透明でもない画素の数です。</summary>
        public int Middle;

        /// <summary>
        /// そのうち、上下左右のどれもが中間だった画素の数です。
        /// ふちではなく、面として薄い場所にだけ現れます。
        /// </summary>
        public int Inside;

        public int Total => Width * Height;

        public float ClearRatio => Total == 0 ? 0 : (float)Clear / Total;
        public float MiddleRatio => Total == 0 ? 0 : (float)Middle / Total;
        public float InsideRatio => Total == 0 ? 0 : (float)Inside / Total;

        /// <summary>中間の画素のうち、面の内側だったものの割合です。</summary>
        public float InsideOfMiddle => Middle == 0 ? 0 : (float)Inside / Middle;

        /// <summary>硬く抜いてよいテクスチャかどうかです。</summary>
        public bool IsStencil;

        /// <summary>
        /// わざとぼかした、または薄くした絵かどうかです。汚れやグラデーションの板が当たります。
        /// 抜けている画素が少なくても、中間の画素が面の内側に広がっていれば真です。
        /// </summary>
        public bool IsSoft => Middle > 0 && (InsideOfMiddle > 0.25f || MiddleRatio >= 0.35f);

        /// <summary>なぜそう決めたのかです。</summary>
        public string Reason = "";

        /// <summary>アルファの並びを測り、抜きかどうかまで決めます。</summary>
        public static AlphaShape Of(byte[] alpha, int width, int height)
        {
            var shape = new AlphaShape { Width = width, Height = height };
            shape.Scan(alpha);
            return shape;
        }

        /// <summary>
        /// 大きさを入れたあとに呼びます。アルファの並びを測り、抜きかどうかまで決めます。
        /// </summary>
        public void Scan(byte[] alpha)
        {
            Measure(alpha);
            Decide();
        }

        private void Measure(byte[] alpha)
        {
            for (int y = 0; y < Height; y++)
            {
                int row = y * Width;
                for (int x = 0; x < Width; x++)
                {
                    byte value = alpha[row + x];
                    if (value < ClearLevel) { Clear++; continue; }
                    if (value > SolidLevel) continue;

                    Middle++;

                    bool edge =
                        IsEdge(alpha, x - 1, y) || IsEdge(alpha, x + 1, y)
                        || IsEdge(alpha, x, y - 1) || IsEdge(alpha, x, y + 1);
                    if (!edge) Inside++;
                }
            }
        }

        private bool IsEdge(byte[] alpha, int x, int y)
        {
            // 絵の外は、切れている側として数えます。
            if (x < 0 || y < 0 || x >= Width || y >= Height) return true;

            byte value = alpha[y * Width + x];
            return value < ClearLevel || value > SolidLevel;
        }

        /// <summary>測った形から、硬く抜いてよいテクスチャかどうかを決めます。</summary>
        public void Decide()
        {
            // 抜けている画素がないなら、そもそも抜きではありません。
            if (ClearRatio <= 0.02f)
            {
                Reason = "clear=" + ClearRatio.ToString("0.000");
                return;
            }

            // 中間の画素の多くが面の内側なら、わざと薄くしてある絵です。
            // 絶対量ではなく割合で見ます。小さなガラス 1 枚でも、内側は中間ばかりになるためです。
            if (InsideOfMiddle > 0.25f)
            {
                Reason = "inside/middle=" + InsideOfMiddle.ToString("0.000");
                return;
            }

            // ふちだとしても多すぎるものは、ぼかした絵として扱います。
            if (MiddleRatio >= 0.35f)
            {
                Reason = "middle=" + MiddleRatio.ToString("0.000");
                return;
            }

            IsStencil = true;
            Reason = "stencil";
        }
    }
}
