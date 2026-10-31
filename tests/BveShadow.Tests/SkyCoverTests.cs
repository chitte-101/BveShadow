using System;
using System.Numerics;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>上から見た覆い (SkyCover) の、地図の範囲・調べる点・地下とみなす判定の試験です。</summary>
    public class SkyCoverTests
    {
        /// <summary>まっすぐな線路の点です (レールは高さ rail、点はその 2 m 上、z = from から 25 m ごと)。</summary>
        private static Vector3[] StraightTrack(float rail, float from, int count, float grade = 0)
        {
            var points = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                float z = from + i * 25f;
                points[i] = new Vector3(0, rail + 2 + z * grade, z);
            }
            return points;
        }

        private static Vector3 MapPoint(in CascadeFit map, Vector3 stable)
        {
            Vector3 clip = Vector3.Transform(stable, map.StableToClip);
            return new Vector3(0.5f + 0.5f * clip.X, 0.5f - 0.5f * clip.Y, clip.Z);
        }

        /// <summary>
        /// SunProbe.hlsl と同じ数え方です。地図の深度は、どの場所でもいちばん高い物が高さ height にあるとして求めます
        /// (height が NaN なら何も無い所で、深度は 1 です)。上端より上の物は、影の元のシェーダーと同じく深度 0 で止めます。
        /// </summary>
        private static float Coverage(Vector4[] taps, in CascadeFit map, float top, Func<Vector2, float> height)
        {
            int counted = 0, covered = 0;
            foreach (Vector4 tap in taps)
            {
                if (tap.X < 0) continue;
                counted++;
                float h = height(new Vector2(tap.X, tap.Y));
                float d = float.IsNaN(h) ? 1 : Math.Max(0, (top - h) / map.DepthRange);
                if (d >= 1) d = 1;
                if (d < tap.Z && d >= tap.W) covered++;
            }
            return counted >= SkyCover.MinTaps ? covered / (float)counted : 0;
        }

        [Fact]
        public void TopDownMapLooksStraightDown()
        {
            var cab = new Vector3(10.3f, 5f, -20.7f);
            CascadeFit map = SkyCover.FitMap(cab, Matrix4x4.Identity);
            float top = cab.Y + SkyCover.ClearanceAboveCab + SkyCover.MapTopMargin;

            Assert.Equal(SkyCover.MapHalfExtent, map.HalfExtent);
            Assert.Equal(SkyCover.MapDepthRange, map.DepthRange);

            // 深度は高さだけで決まり、上端で 0、覆いの下限 (目の高さ + 1.5 m) で MapTopMargin ÷ MapDepthRange です。
            Assert.Equal(0f, Vector3.Transform(new Vector3(cab.X, top, cab.Z), map.StableToClip).Z, 4);
            Assert.Equal(SkyCover.MapTopMargin / SkyCover.MapDepthRange,
                Vector3.Transform(new Vector3(cab.X + 30, cab.Y + SkyCover.ClearanceAboveCab, cab.Z - 50), map.StableToClip).Z, 4);

            // 運転台は地図のほぼ中心 (1 テクセル以内) で、+X は右、+Z は上 (v が小さい方) です。
            float texel = 1f / SkyCover.MapResolution;
            Vector3 center = MapPoint(in map, cab);
            Assert.InRange(center.X, 0.5f - texel, 0.5f + texel);
            Assert.InRange(center.Y, 0.5f - texel, 0.5f + texel);
            Vector3 east = MapPoint(in map, cab + new Vector3(40, 0, 0));
            Vector3 north = MapPoint(in map, cab + new Vector3(0, 0, 40));
            Assert.Equal(center.X + 0.25f, east.X, 4);
            Assert.Equal(center.Y - 0.25f, north.Y, 4);

            // 中心は 1 テクセル単位にそろえます (少し動いても、同じ物は同じテクセルに落ちます)。
            CascadeFit moved = SkyCover.FitMap(cab + new Vector3(0.1f, 0, 0.1f), Matrix4x4.Identity);
            Assert.Equal(map.StableToClip.M41, moved.StableToClip.M41, 6);
            Assert.Equal(map.StableToClip.M42, moved.StableToClip.M42, 6);
        }

        [Fact]
        public void TapsFollowTheTrackAheadAndBehind()
        {
            Vector3[] track = StraightTrack(0, -100, 13);
            var cab = new Vector3(0, 2.5f, 0);
            CascadeFit map = SkyCover.FitMap(cab, Matrix4x4.Identity);
            var taps = new Vector4[SkyCover.TapCount];

            int valid = SkyCover.BuildTaps(track, track.Length, cab, Vector3.UnitZ, in map, taps);

            Assert.Equal(SkyCover.TapCount, valid);
            float floor = cab.Y + SkyCover.ClearanceAboveCab;
            // 運転台の上と左右、前 8〜72 m、後ろ 12〜48 m です。
            var expected = new[]
            {
                new Vector3(0, floor, 0), new Vector3(1.2f, floor, 0), new Vector3(-1.2f, floor, 0),
                new Vector3(0, floor, 8), new Vector3(0, floor, 16), new Vector3(0, floor, 24), new Vector3(0, floor, 32), new Vector3(0, floor, 40),
                new Vector3(0, floor, 48), new Vector3(0, floor, 56), new Vector3(0, floor, 64), new Vector3(0, floor, 72),
                new Vector3(0, floor, -12), new Vector3(0, floor, -24), new Vector3(0, floor, -36), new Vector3(0, floor, -48),
            };
            float reach = (SkyCover.CoverReach - SkyCover.ClearanceAboveCab) / SkyCover.MapDepthRange;
            for (int i = 0; i < expected.Length; i++)
            {
                Vector3 at = MapPoint(in map, expected[i]);
                Assert.Equal(at.X, taps[i].X, 4);
                Assert.Equal(at.Y, taps[i].Y, 4);
                Assert.Equal(at.Z, taps[i].Z, 4);
                Assert.Equal(at.Z - reach, taps[i].W, 4);
            }
        }

        [Fact]
        public void TapsGoTheWayTheCameraLooks()
        {
            // 線路の点の並びと逆向きに走っているとき (後ろ向きの運転台) は、番号の小さい方が前です。
            Vector3[] track = StraightTrack(0, -100, 13);
            var cab = new Vector3(0, 2.5f, 0);
            CascadeFit map = SkyCover.FitMap(cab, Matrix4x4.Identity);
            var taps = new Vector4[SkyCover.TapCount];

            SkyCover.BuildTaps(track, track.Length, cab, -Vector3.UnitZ, in map, taps);

            Vector3 ahead = MapPoint(in map, new Vector3(0, 4, -8));
            Vector3 behind = MapPoint(in map, new Vector3(0, 4, 12));
            Assert.Equal(ahead.Y, taps[3].Y, 4);
            Assert.Equal(behind.Y, taps[12].Y, 4);
        }

        [Fact]
        public void TapsFollowCurvesAndGrades()
        {
            // 半径 200 m の曲線で、40‰ の上り勾配です。点は線路に沿った距離で並び、覆いの下限は線路の高さに合わせて上がります。
            const float radius = 200f;
            var track = new Vector3[16];
            for (int i = 0; i < track.Length; i++)
            {
                float s = (i - 4) * 25f;
                float angle = s / radius;
                track[i] = new Vector3(radius - radius * (float)Math.Cos(angle), 2 + 0.04f * s, radius * (float)Math.Sin(angle));
            }
            var cab = new Vector3(0, 2.5f, 0);
            CascadeFit map = SkyCover.FitMap(cab, Matrix4x4.Identity);
            var taps = new Vector4[SkyCover.TapCount];

            int valid = SkyCover.BuildTaps(track, track.Length, cab, Vector3.UnitZ, in map, taps);
            Assert.Equal(SkyCover.TapCount, valid);

            // 前 72 m の点は、曲線の上 (弦で結んだ点の上) にあり、まっすぐ前より右へ 13 m ほどずれます。
            float angle72 = 72f / radius;
            var onCurve = new Vector3(radius - radius * (float)Math.Cos(angle72), 0, radius * (float)Math.Sin(angle72));
            Vector3 at = MapPoint(in map, onCurve);
            float texel = 1f / SkyCover.MapResolution;
            Assert.InRange(taps[11].X, at.X - texel, at.X + texel);
            Assert.InRange(taps[11].Y, at.Y - texel, at.Y + texel);

            // 覆いの下限は 72 m 先で 2.9 m (40‰) ほど高く、深度ではそのぶん小さくなります。
            float rise = (taps[0].Z - taps[11].Z) * SkyCover.MapDepthRange;
            Assert.InRange(rise, 2.7f, 3.0f);
        }

        [Fact]
        public void TapsWithoutTrackUseOnlyTheCab()
        {
            var cab = new Vector3(0, 2.5f, 0);
            CascadeFit map = SkyCover.FitMap(cab, Matrix4x4.Identity);
            var taps = new Vector4[SkyCover.TapCount];

            Assert.Equal(3, SkyCover.BuildTaps(new Vector3[0], 0, cab, Vector3.UnitZ, in map, taps));
            for (int i = 3; i < taps.Length; i++) Assert.True(taps[i].X < 0);

            // 線路が運転台から離れているとき (外から見る視点など) も、線路の点は使いません。
            Vector3[] far = StraightTrack(0, -100, 13);
            for (int i = 0; i < far.Length; i++) far[i].X += 50;
            Assert.Equal(3, SkyCover.BuildTaps(far, far.Length, cab, Vector3.UnitZ, in map, taps));

            // 3 点だけでは覆いの割合を出しません (覆いは 0)。
            Assert.Equal(0f, Coverage(taps, in map, cab.Y + 49.5f, p => 6f));
        }

        [Fact]
        public void TapsOutsideTheMapAreNotUsed()
        {
            Vector3[] track = StraightTrack(0, -100, 13);
            var cab = new Vector3(0, 2.5f, 0);
            // 地図を描いてから 60 m 進んだとき (描き直しが遅れたとき) は、地図の外の点を使いません。
            CascadeFit map = SkyCover.FitMap(cab - new Vector3(0, 0, 60), Matrix4x4.Identity);
            var taps = new Vector4[SkyCover.TapCount];

            int valid = SkyCover.BuildTaps(track, track.Length, cab, Vector3.UnitZ, in map, taps);
            Assert.InRange(valid, SkyCover.MinTaps, SkyCover.TapCount - 1);
            Assert.True(taps[11].X < 0);
            Assert.True(taps[15].X >= 0);
        }

        [Theory]
        [InlineData(5.5f, 1f)]      // トンネルの天井 (レールの 5.5 m 上) です。
        [InlineData(3.6f, 0f)]      // 車両の屋根の高さ (目 + 1.5 m より下) は覆いではありません。
        [InlineData(41f, 1f)]       // 目の高さから 38.5 m 上 (40 m 以内) は覆いです。
        [InlineData(45f, 0f)]       // 目の高さから 42.5 m 上 (空や雲の板) は覆いではありません。
        [InlineData(200f, 0f)]      // 地図の上端より上 (深度 0 で止めた物) も覆いではありません。
        [InlineData(float.NaN, 0f)] // 何も無い所です。
        public void CoverCountsOnlyWhatIsAboveTheCab(float ceiling, float expected)
        {
            Vector3[] track = StraightTrack(0, -100, 13);
            var cab = new Vector3(0, 2.5f, 0);
            CascadeFit map = SkyCover.FitMap(cab, Matrix4x4.Identity);
            var taps = new Vector4[SkyCover.TapCount];
            SkyCover.BuildTaps(track, track.Length, cab, Vector3.UnitZ, in map, taps);
            float top = cab.Y + SkyCover.ClearanceAboveCab + SkyCover.MapTopMargin;

            Assert.Equal(expected, Coverage(taps, in map, top, p => ceiling));
        }

        [Fact]
        public void PortalAheadOpensTheCover()
        {
            // 前 44 m から先が開けている (坑口) とき、覆いは 0.8 を下回ります。駅の屋根 (前後 30 m だけ覆われている) も同じです。
            Vector3[] track = StraightTrack(0, -100, 13);
            var cab = new Vector3(0, 2.5f, 0);
            CascadeFit map = SkyCover.FitMap(cab, Matrix4x4.Identity);
            var taps = new Vector4[SkyCover.TapCount];
            SkyCover.BuildTaps(track, track.Length, cab, Vector3.UnitZ, in map, taps);
            float top = cab.Y + SkyCover.ClearanceAboveCab + SkyCover.MapTopMargin;
            Vector3 origin = MapPoint(in map, Vector3.Zero);
            float metersPerUv = SkyCover.MapHalfExtent * 2;

            float portal = Coverage(taps, in map, top, p => (origin.Y - p.Y) * metersPerUv < 44 ? 6f : float.NaN);
            float roof = Coverage(taps, in map, top, p => Math.Abs((origin.Y - p.Y) * metersPerUv) < 30 ? 6f : float.NaN);
            Assert.True(portal < SkyCoverJudge.ReleaseCover, portal.ToString());
            Assert.True(roof < SkyCoverJudge.ReleaseCover, roof.ToString());
        }

        [Fact]
        public void BuildTapsDoesNotAllocate()
        {
            Vector3[] track = StraightTrack(0, -100, 13);
            var cab = new Vector3(0, 2.5f, 0);
            CascadeFit map = SkyCover.FitMap(cab, Matrix4x4.Identity);
            var taps = new Vector4[SkyCover.TapCount];
            var judge = new SkyCoverJudge();
            float sink = SkyCover.BuildTaps(track, track.Length, cab, Vector3.UnitZ, in map, taps);
            judge.Update(1, 0);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
            {
                cab.Z = (i % 50) * 0.1f;
                map = SkyCover.FitMap(cab, Matrix4x4.Identity);
                sink += SkyCover.BuildTaps(track, track.Length, cab, Vector3.UnitZ, in map, taps);
                judge.Update((i % 7) / 6f, i * 0.5);
                sink += taps[5].Y + (float)judge.CoveredDistance;
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
            Assert.False(float.IsNaN(sink));
        }

        // ---- 地下とみなす判定 ----

        [Fact]
        public void FullyCoveredRunCountsAsUnderground()
        {
            var judge = new SkyCoverJudge();
            judge.Update(0.2f, 0);
            // 覆われたまま 40 m 進んだら地下とみなします。止まっている間は進んだ距離が増えません。
            for (int i = 0; i < 10; i++) Assert.False(judge.Update(1, 0));
            Assert.False(judge.Underground);
            Assert.Equal(0, judge.CoveredDistance);
            Assert.False(judge.Update(0.95f, 25));
            Assert.False(judge.Update(1, 39));
            Assert.True(judge.Update(1, 40.5));
            Assert.True(judge.Underground);
            Assert.Equal(40.5, judge.CoveredDistance, 6);
        }

        [Fact]
        public void ShortCoverKeepsTheProbe()
        {
            // 駅の屋根や高架下のように、ほぼ全部覆われるのが 40 m に満たない所では地下とみなしません。
            var judge = new SkyCoverJudge();
            judge.Update(0.3f, 0);
            for (double x = 5; x <= 30; x += 5) judge.Update(1, x);
            judge.Update(0.6f, 35);
            for (double x = 40; x <= 70; x += 5) judge.Update(0.97f, x);
            Assert.False(judge.Underground);
            Assert.Equal(35, judge.CoveredDistance, 6);
        }

        [Fact]
        public void ReleasesWhenAnOpeningComes()
        {
            var judge = new SkyCoverJudge();
            judge.Update(0.3f, 0);
            for (double x = 10; x <= 60; x += 10) judge.Update(1, x);
            Assert.True(judge.Underground);

            // 0.8 以上のうちは続け (ためを持たせます)、下回ったらやめます。
            Assert.False(judge.Update(0.85f, 70));
            Assert.True(judge.Underground);
            Assert.True(judge.Update(0.75f, 80));
            Assert.False(judge.Underground);
            Assert.Equal(0, judge.CoveredDistance);

            // やめたあとは、また 40 m 覆われたまま進むまで地下とみなしません。
            Assert.False(judge.Update(1, 90));
            Assert.False(judge.Update(1, 110));
            Assert.True(judge.Update(1, 130));
        }

        [Fact]
        public void StartInsideCoverCountsAtOnce()
        {
            // 読み込み直後 (地下駅から始まるシナリオ) は、ほぼ全部覆われた読み戻しが 2 回続けば、動かなくても地下とみなします。
            var judge = new SkyCoverJudge();
            Assert.False(judge.Update(1, 1000));
            Assert.True(judge.Update(1, 1000));
            Assert.True(judge.Underground);

            // 始めが覆われていなければ、そのあとは動いた距離で決めます。
            judge.Reset();
            judge.Update(0.5f, 1000);
            judge.Update(1, 1000);
            judge.Update(1, 1000);
            Assert.False(judge.Underground);
        }

        [Fact]
        public void JumpStartsOver()
        {
            var judge = new SkyCoverJudge();
            judge.Update(1, 0);
            judge.Update(1, 0);
            Assert.True(judge.Underground);

            // 100 m を超えて跳んだら、前の場所の判定を持ち越さず、跳んだ先で 2 回続けて覆われていれば地下とみなします。
            Assert.True(judge.Update(1, 5000));
            Assert.False(judge.Underground);
            Assert.True(judge.Update(1, 5000));
            Assert.True(judge.Underground);

            Assert.True(judge.Update(0.1f, 9000));
            Assert.False(judge.Underground);
            Assert.False(judge.Update(0.1f, 9000));
        }

        [Fact]
        public void BadValuesCountAsUncovered()
        {
            var judge = new SkyCoverJudge();
            judge.Update(float.NaN, double.NaN);
            Assert.Equal(0f, judge.Covered);
            judge.Update(3f, double.NaN);
            Assert.Equal(1f, judge.Covered);
            judge.Update(-1f, double.NaN);
            Assert.Equal(0f, judge.Covered);
            Assert.False(judge.Underground);
        }
    }
}
