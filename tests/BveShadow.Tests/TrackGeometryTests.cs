using System;
using System.Collections.Generic;
using System.Diagnostics;

using BveShadow.Core.Sun;

using Xunit;

namespace BveShadow.Tests
{
    public class TrackGeometryTests
    {
        private static TrackGeometry Build(params double[] locationAndCurvature)
        {
            var locations = new List<double>();
            var curvatures = new List<double>();
            for (int i = 0; i + 1 < locationAndCurvature.Length; i += 2)
            {
                locations.Add(locationAndCurvature[i]);
                curvatures.Add(locationAndCurvature[i + 1]);
            }
            return TrackGeometry.Build(locations, curvatures);
        }

        private static void AssertPosition(TrackGeometry track, double location, double x, double z, double tolerance)
        {
            track.PositionAt(location, out double gotX, out double gotZ);
            Assert.True(Math.Abs(gotX - x) <= tolerance && Math.Abs(gotZ - z) <= tolerance,
                $"距離程 {location}: ({gotX:R}, {gotZ:R})、期待 ({x:R}, {z:R})");
        }

        [Fact]
        public void StraightLine()
        {
            // 節が無い路線は、どこまでもまっすぐです。
            TrackGeometry empty = Build();
            Assert.Equal(0, empty.NodeCount);
            Assert.Equal(0, empty.HeadingAt(12345.6));
            Assert.Equal(0, empty.CurvatureAt(100));
            AssertPosition(empty, 12345.6, 0, 12345.6, 0);
            AssertPosition(empty, -50, 0, -50, 0);

            // 曲率 0 の節だけでも同じです。
            TrackGeometry straight = Build(0, 0, 500, 0, 2000, 0);
            Assert.Equal(3, straight.NodeCount);
            Assert.Equal(0, straight.FirstLocation);
            Assert.Equal(2000, straight.LastLocation);
            Assert.Equal(0, straight.HeadingAt(1500));
            AssertPosition(straight, 1500, 0, 1500, 1e-9);
            AssertPosition(straight, 30000, 0, 30000, 1e-9);
            AssertPosition(straight, -100, 0, -100, 1e-9);
        }

        [Fact]
        public void FullCircleCloses()
        {
            // 半径 400 m の右カーブを 1 周すると、元の位置に戻ります。
            const double radius = 400;
            double lap = 2 * Math.PI * radius;
            TrackGeometry circle = Build(0, 1 / radius);
            AssertPosition(circle, lap, 0, 0, 1e-6);
            Assert.Equal(2 * Math.PI, circle.HeadingAt(lap), 12);

            // 100 m ごとに節を刻んでも、1 周で閉じます (節ごとの誤差がたまらないこと)。
            var parts = new List<double>();
            for (double s = 0; s < lap; s += 100) { parts.Add(s); parts.Add(1 / radius); }
            TrackGeometry stepped = Build(parts.ToArray());
            AssertPosition(stepped, lap, 0, 0, 1e-6);

            // 4 分の 1 周で、右 (+X) へ半径ぶん、前 (+Z) へ半径ぶん進みます。
            AssertPosition(circle, lap / 4, radius, radius, 1e-6);
            Assert.Equal(Math.PI / 2, circle.HeadingAt(lap / 4), 12);
        }

        [Theory]
        [InlineData(1.0 / 300, 250.0)]
        [InlineData(-1.0 / 800, 1200.0)]
        [InlineData(1.0 / 160, 40.0)]
        [InlineData(1e-9, 5000.0)]
        public void ArcChordMatchesClosedForm(double curvature, double length)
        {
            // 距離程 1000 m から曲率が一定の円弧です。弦は、円の中心から求めた式と一致します。
            TrackGeometry track = Build(1000, curvature);
            double angle = curvature * length;
            double x = (1 - Math.Cos(angle)) / curvature;
            double z = 1000 + Math.Sin(angle) / curvature;
            AssertPosition(track, 1000 + length, x, z, 1e-6);
            Assert.Equal(angle, track.HeadingAt(1000 + length), 12);
            Assert.Equal(curvature, track.CurvatureAt(1000 + length));

            // 弦の長さは 2R sin(θ/2) です。
            track.PositionAt(1000, out double x0, out double z0);
            track.PositionAt(1000 + length, out double x1, out double z1);
            double chord = Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
            Assert.Equal(Math.Abs(2 / curvature * Math.Sin(angle / 2)), chord, 6);
        }

        [Fact]
        public void TransitionCurveMatchesNumericIntegration()
        {
            // BVE は緩和曲線を 1 m ごとの節で持ちます。200 m かけて曲率を 0 から 1/400 まで直線的に増やし、そのあと 300 m の円弧です。
            const int length = 200;
            const double final = 1.0 / 400;
            var parts = new List<double>();
            for (int i = 0; i < length; i++) { parts.Add(500 + i); parts.Add(final * i / length); }
            parts.Add(500 + length); parts.Add(final);
            TrackGeometry track = Build(parts.ToArray());

            // 同じ階段状の曲率を、細かい刻み (1 mm) で数値積分します。
            double heading = 0, x = 0, z = 500;
            const double step = 0.001;
            int steps = (int)Math.Round((length + 300) / step);
            for (int i = 0; i < steps; i++)
            {
                double s = i * step;
                int node = Math.Min((int)Math.Floor(s + 1e-9), length);
                double k = node < length ? final * node / length : final;
                double mid = heading + k * step / 2;
                x += Math.Sin(mid) * step;
                z += Math.Cos(mid) * step;
                heading += k * step;
            }

            AssertPosition(track, 500 + length + 300, x, z, 1e-4);
            Assert.Equal(heading, track.HeadingAt(500 + length + 300), 9);

            // 途中 (緩和曲線の中) の向きは、階段の和と一致します。
            double expected = 0;
            for (int i = 0; i < 120; i++) expected += final * i / length;
            Assert.Equal(expected + final * 120 / length * 0.5, track.HeadingAt(500 + 120.5), 12);

            // 連続な緩和曲線 (クロソイド) の向き k·L/2 とは、1 m 刻みの階段のぶん (半刻み) だけ違います。
            Assert.Equal(final * length / 2, track.HeadingAt(500 + length) + final / 2, 9);
        }

        [Fact]
        public void TurnIsAShortSharpArc()
        {
            // Curve.Turn は、短い円弧 (ここでは 25 m で 0.05 rad) として入ります。その先は向きが変わったまっすぐな線路です。
            const double slope = 0.05;
            TrackGeometry track = Build(1000, slope / 25, 1025, 0);
            Assert.Equal(0, track.HeadingAt(999));
            Assert.Equal(slope, track.HeadingAt(1025), 12);
            Assert.Equal(slope, track.HeadingAt(5000), 12);

            track.PositionAt(1025, out double x0, out double z0);
            AssertPosition(track, 2025, x0 + 1000 * Math.Sin(slope), z0 + 1000 * Math.Cos(slope), 1e-6);
        }

        [Fact]
        public void OutOfOrderNodesAreSorted()
        {
            TrackGeometry ordered = Build(100, 0.001, 400, 0, 900, -0.002, 1200, 0);
            TrackGeometry shuffled = Build(900, -0.002, 100, 0.001, 1200, 0, 400, 0);

            Assert.Equal(ordered.NodeCount, shuffled.NodeCount);
            foreach (double location in new[] { -50.0, 0, 100, 250, 400, 650, 900, 1000, 1200, 3000 })
            {
                Assert.Equal(ordered.HeadingAt(location), shuffled.HeadingAt(location), 12);
                ordered.PositionAt(location, out double x, out double z);
                AssertPosition(shuffled, location, x, z, 1e-9);
            }

            // 100〜400 m が右カーブ、900〜1200 m が左カーブです。
            Assert.Equal(0.3, ordered.HeadingAt(400), 12);
            Assert.Equal(0.3 - 0.6, ordered.HeadingAt(1200), 12);
        }

        [Fact]
        public void LaterOfTwoEqualLocationsWins()
        {
            // 同じ距離程に 2 回書かれたら、後のほうだけが効きます。並べ直しが入る場合も同じです。
            TrackGeometry twice = Build(100, 0.001, 100, 0.004, 600, 0);
            Assert.Equal(2, twice.NodeCount);
            Assert.Equal(0.004, twice.CurvatureAt(300));
            Assert.Equal(0.004 * 500, twice.HeadingAt(600), 12);

            TrackGeometry shuffled = Build(600, 0, 100, 0.001, 50, 0, 100, 0.004, 100, 0.002);
            Assert.Equal(3, shuffled.NodeCount);
            Assert.Equal(0.002, shuffled.CurvatureAt(300));
            Assert.Equal(0.002 * 500, shuffled.HeadingAt(600), 12);
        }

        [Fact]
        public void SeedNodeAndBadValuesAreSkipped()
        {
            // BVE が並びの頭に置く見張りの節 (距離程 −8.99e307、曲率 0) と、数でない値は使いません。
            TrackGeometry track = Build(-8.99e307, 0, 200, 0.001, double.NaN, 0.5, 300, double.PositiveInfinity, 700, 0);
            Assert.Equal(2, track.NodeCount);
            Assert.Equal(200, track.FirstLocation);
            Assert.Equal(0.5, track.HeadingAt(700), 12);
            AssertPosition(track, 100, 0, 100, 1e-9);
        }

        [Fact]
        public void AgreesWithBveDirectionRecurrence()
        {
            // BVE は節を足すたびに Direction = 前の Direction + 前の曲率 × 距離 と積み上げ、GetDirectionAt(int) はその節から延ばします。
            var random = new Random(20261111);
            var locations = new List<double>();
            var curvatures = new List<double>();
            var directions = new List<double>();
            double location = 0, direction = 0, previousCurvature = 0, previousLocation = 0;
            for (int i = 0; i < 2000; i++)
            {
                location += 1 + random.Next(0, 400);
                double curvature = random.Next(0, 3) == 0 ? 0 : (random.NextDouble() - 0.5) / 100;
                direction += previousCurvature * (location - previousLocation);
                locations.Add(location);
                curvatures.Add(curvature);
                directions.Add(direction);
                previousCurvature = curvature;
                previousLocation = location;
            }

            TrackGeometry track = TrackGeometry.Build(locations, curvatures);
            for (int i = 0; i < locations.Count; i++)
                Assert.Equal(directions[i], track.HeadingAt(locations[i]), 9);

            // GetDirectionAt(i × 25) (ブロックの向き) と同じ値です。
            for (int block = 0; block * 25 < location; block += 37)
            {
                int at = block * 25;
                int node = -1;
                for (int i = 0; i < locations.Count && locations[i] <= at; i++) node = i;
                double expected = node < 0 ? 0 : directions[node] + curvatures[node] * (at - locations[node]);
                Assert.Equal(expected, track.HeadingAt(at), 9);
            }
        }

        [Fact]
        public void HeadingIsTheDirectionOfTravel()
        {
            // 向きは、位置を距離程で微分した向きと一致します (+Z から +X へ時計回り)。
            TrackGeometry track = Build(0, 0.002, 300, -0.001, 800, 0.0005, 1500, 0);
            foreach (double location in new[] { 10.0, 299, 301, 640, 1200, 1700 })
            {
                track.PositionAt(location - 0.01, out double x0, out double z0);
                track.PositionAt(location + 0.01, out double x1, out double z1);
                double yaw = Math.Atan2(x1 - x0, z1 - z0);
                double difference = Math.IEEERemainder(yaw - track.HeadingAt(location), 2 * Math.PI);
                Assert.True(Math.Abs(difference) < 1e-6, $"距離程 {location}: 差 {difference}");
                Assert.Equal(track.HeadingAt(location) * 180 / Math.PI, track.HeadingDegreesAt(location), 9);
            }
        }

        [Fact]
        public void LargeRouteBuildsQuickly()
        {
            // 150 km の路線で、緩和曲線の中が 1 m ごとの節になると 10 万個ほどになります。読み込みのときに数 ms で作れることを確かめます。
            const int count = 100000;
            var locations = new double[count];
            var curvatures = new double[count];
            for (int i = 0; i < count; i++)
            {
                locations[i] = i * 1.5;
                curvatures[i] = Math.Sin(i * 0.001) / 600;
            }

            TrackGeometry.Build(locations, curvatures);   // JIT のぶんを除きます。
            double best = double.MaxValue;
            TrackGeometry track = null;
            for (int round = 0; round < 5; round++)
            {
                Stopwatch watch = Stopwatch.StartNew();
                track = TrackGeometry.Build(locations, curvatures);
                watch.Stop();
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }

            Assert.Equal(count, track.NodeCount);
            Assert.True(best < 50, $"10 万個の節に {best:0.0} ms かかりました。");

            // 引くほうも、節の数に比例しません (二分探索)。
            Stopwatch query = Stopwatch.StartNew();
            double sum = 0;
            for (int i = 0; i < 100000; i++)
            {
                track.PositionAt(i * 1.37, out double x, out double z);
                sum += x + z + track.HeadingAt(i * 1.37);
            }
            query.Stop();
            Assert.False(double.IsNaN(sum));
            Assert.True(query.Elapsed.TotalMilliseconds < 200, $"10 万回の問い合わせに {query.Elapsed.TotalMilliseconds:0.0} ms かかりました。");
        }

        [Fact]
        public void QueriesDoNotAllocate()
        {
            TrackGeometry track = Build(0, 0.002, 300, -0.001, 800, 0.0005, 1500, 0);
            track.PositionAt(100, out _, out _);
            track.HeadingAt(100);

            long before = GC.GetAllocatedBytesForCurrentThread();
            double sum = 0;
            for (int i = 0; i < 10000; i++)
            {
                track.PositionAt(i * 0.2, out double x, out double z);
                sum += x + z + track.HeadingAt(i * 0.2) + track.CurvatureAt(i * 0.2);
            }
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.False(double.IsNaN(sum));
            Assert.Equal(0, after - before);
        }
    }
}
