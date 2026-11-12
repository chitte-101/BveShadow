using System;
using System.Collections.Generic;

namespace BveShadow.Core.Sun
{
    /// <summary>
    /// マップの線路 (自線) の形です。カーブの節 (距離程と曲率) を積み上げて、どの距離程でも線路の向きと位置を求めます。
    /// 向きは「路線の初めの直線の向き」を 0 として、上から見て時計回り (+Z から +X へ) に測ります。BVE がブロックを置くときと同じ積み上げ方です。
    /// シナリオを読み込むときに 1 回作り、あとは読むだけです (HeadingAt と PositionAt はメモリを確保しません)。
    /// </summary>
    internal sealed class TrackGeometry
    {
        // 節の距離程 [m]、曲率 [1/m]、その節での向き [rad]、位置 [m] です。距離程の小さい順に並び、同じ距離程はありません。
        private readonly double[] locations;
        private readonly double[] curvatures;
        private readonly double[] headings;
        private readonly double[] xs;
        private readonly double[] zs;

        private TrackGeometry(double[] locations, double[] curvatures, double[] headings, double[] xs, double[] zs)
        {
            this.locations = locations;
            this.curvatures = curvatures;
            this.headings = headings;
            this.xs = xs;
            this.zs = zs;
        }

        /// <summary>節の数です。同じ距離程の節は 1 つに数えます。</summary>
        public int NodeCount => locations.Length;

        /// <summary>初めの節の距離程 [m] です。節が無ければ 0 です。</summary>
        public double FirstLocation => locations.Length > 0 ? locations[0] : 0;

        /// <summary>最後の節の距離程 [m] です。節が無ければ 0 です。</summary>
        public double LastLocation => locations.Length > 0 ? locations[locations.Length - 1] : 0;

        /// <summary>
        /// 節の並びから線路の形を作ります。locations は距離程 [m]、curvatures は曲率 [1/m] (右カーブが正) で、同じ番号どうしが 1 つの節です。
        /// 距離程の順に並んでいなくても並べ直します。同じ距離程の節が 2 つあれば、後に書かれたほうを使います (BVE と同じ)。
        /// 数でない値と、BVE が並びの頭に置く見張りの節 (距離程 −8.99e307) は飛ばします。
        /// </summary>
        public static TrackGeometry Build(IReadOnlyList<double> locations, IReadOnlyList<double> curvatures)
        {
            if (locations is null) throw new ArgumentNullException(nameof(locations));
            if (curvatures is null) throw new ArgumentNullException(nameof(curvatures));
            int count = Math.Min(locations.Count, curvatures.Count);

            double[] s = new double[count];
            double[] k = new double[count];
            int n = 0;
            bool sorted = true;
            for (int i = 0; i < count; i++)
            {
                double location = locations[i];
                double curvature = curvatures[i];
                if (!IsUsable(location) || double.IsNaN(curvature) || double.IsInfinity(curvature)) continue;
                if (n > 0 && location < s[n - 1]) sorted = false;
                s[n] = location;
                k[n] = curvature;
                n++;
            }

            if (!sorted)
            {
                // 距離程の順に並べ直します。同じ距離程では書かれた順を保ちます (あとで後のほうを残すため)。
                int[] order = new int[n];
                for (int i = 0; i < n; i++) order[i] = i;
                double[] keys = s;
                Array.Sort(order, (a, b) =>
                {
                    int byLocation = keys[a].CompareTo(keys[b]);
                    return byLocation != 0 ? byLocation : a.CompareTo(b);
                });
                double[] sortedS = new double[n];
                double[] sortedK = new double[n];
                for (int i = 0; i < n; i++)
                {
                    sortedS[i] = s[order[i]];
                    sortedK[i] = k[order[i]];
                }
                s = sortedS;
                k = sortedK;
            }

            // 同じ距離程の節は、後のほうだけを残します。
            int m = 0;
            for (int i = 0; i < n; i++)
            {
                if (m > 0 && s[i] == s[m - 1])
                {
                    k[m - 1] = k[i];
                    continue;
                }
                s[m] = s[i];
                k[m] = k[i];
                m++;
            }

            double[] nodeS = new double[m];
            double[] nodeK = new double[m];
            Array.Copy(s, nodeS, m);
            Array.Copy(k, nodeK, m);

            double[] theta = new double[m];
            double[] x = new double[m];
            double[] z = new double[m];
            if (m > 0)
            {
                // 初めの節より手前は、向き 0 のまっすぐな線路です。距離程 0 を原点に置きます。
                theta[0] = 0;
                x[0] = 0;
                z[0] = nodeS[0];
                for (int i = 0; i + 1 < m; i++)
                {
                    double d = nodeS[i + 1] - nodeS[i];
                    Advance(theta[i], nodeK[i], d, out double dx, out double dz);
                    theta[i + 1] = theta[i] + nodeK[i] * d;
                    x[i + 1] = x[i] + dx;
                    z[i + 1] = z[i] + dz;
                }
            }

            return new TrackGeometry(nodeS, nodeK, theta, x, z);
        }

        /// <summary>
        /// 曲率の符号を逆にした (左右を反転した) 線路の形です。向きは符号が逆に、位置は X だけ符号が逆になります。
        /// BVE の曲率の符号が想定と逆だと分かったとき (AnchorHeading の確かめ) に、作り直す代わりに使います。
        /// </summary>
        public TrackGeometry Mirrored()
        {
            int count = locations.Length;
            double[] k = new double[count];
            double[] theta = new double[count];
            double[] x = new double[count];
            for (int i = 0; i < count; i++)
            {
                k[i] = -curvatures[i];
                theta[i] = -headings[i];
                x[i] = -xs[i];
            }
            return new TrackGeometry(locations, k, theta, x, zs);
        }

        /// <summary>
        /// 距離程 location [m] での線路の向き [rad] です。路線の初めの直線の向きが 0 で、右へ曲がると増えます。
        /// 何周もする路線では 2π を超えます (丸めません)。最後の節より先は、最後の節の曲率のまま続くとします。
        /// </summary>
        public double HeadingAt(double location)
        {
            int i = FindNode(location);
            if (i < 0) return 0;
            return headings[i] + curvatures[i] * (location - locations[i]);
        }

        /// <summary>距離程 location [m] での線路の向き [度] です。HeadingAt と同じ測り方です。</summary>
        public double HeadingDegreesAt(double location) => HeadingAt(location) * (180 / Math.PI);

        /// <summary>距離程 location [m] での曲率 [1/m] です。初めの節より手前は 0 です。</summary>
        public double CurvatureAt(double location)
        {
            int i = FindNode(location);
            return i < 0 ? 0 : curvatures[i];
        }

        /// <summary>
        /// 距離程 location [m] での線路の位置 [m] です。路線の初めの直線を +Z、その右を +X とした座標で、距離程 0 を
        /// (初めの節が 0 以上なら) 原点に置きます。高さ (勾配) は含みません。
        /// </summary>
        public void PositionAt(double location, out double x, out double z)
        {
            int i = FindNode(location);
            if (i < 0)
            {
                x = 0;
                z = location;
                return;
            }

            Advance(headings[i], curvatures[i], location - locations[i], out double dx, out double dz);
            x = xs[i] + dx;
            z = zs[i] + dz;
        }

        // location 以下でいちばん近い節の番号です。無ければ −1 です。
        private int FindNode(double location)
        {
            int low = 0;
            int high = locations.Length - 1;
            int found = -1;
            while (low <= high)
            {
                int middle = low + ((high - low) >> 1);
                if (locations[middle] <= location)
                {
                    found = middle;
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }
            return found;
        }

        // 向き heading から、曲率 curvature のまま distance だけ進んだときの位置の差です。円弧の弦を、誤差なく求めます。
        private static void Advance(double heading, double curvature, double distance, out double dx, out double dz)
        {
            double half = curvature * distance * 0.5;
            double chord = distance * Sinc(half);
            dx = chord * Math.Sin(heading + half);
            dz = chord * Math.Cos(heading + half);
        }

        // sin(u) ÷ u です。u が小さいときは級数で求めます (0 で割らないため)。
        private static double Sinc(double u)
        {
            if (Math.Abs(u) < 1e-4)
            {
                double u2 = u * u;
                return 1 - u2 / 6 + u2 * u2 / 120;
            }
            return Math.Sin(u) / u;
        }

        // BVE は並びの頭に距離程 −8.99e307 の節を置きます。それと、数でない値は使いません。
        private static bool IsUsable(double location)
            => !double.IsNaN(location) && !double.IsInfinity(location) && Math.Abs(location) < 1e300;
    }
}
