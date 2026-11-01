using System;
using System.Numerics;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    public class DirtyRectsTests
    {
        private const int Tile = 2048;

        [Fact]
        public void ClipRangeMapsToTilePixelsWithPadding()
        {
            // 2 枚目のカスケード (左端 2048 px) の、真ん中の 0.1 × 0.1 の範囲です。1 クリップ単位は 1024 px です。
            PixelRect rect = DirtyRects.FromClip(-0.05f, -0.05f, 0.05f, 0.05f, Tile, 0, Tile, 0);
            Assert.Equal(new PixelRect(Tile + 972, 972, Tile + 1076, 1076), rect);

            // 広げる分は四方に足します。
            PixelRect padded = DirtyRects.FromClip(-0.05f, -0.05f, 0.05f, 0.05f, Tile, 0, Tile, 3);
            Assert.Equal(new PixelRect(Tile + 969, 969, Tile + 1079, 1079), padded);
        }

        [Fact]
        public void ClipYGrowsUpwardButPixelsCountFromTheTop()
        {
            // クリップ空間の上の端 (y = 1) は、画素の上の端 (0) です。ShadowMath.ClipToAtlas と同じ向きです。
            PixelRect top = DirtyRects.FromClip(-1, 0.5f, 1, 1, 0, 0, Tile, 0);
            Assert.Equal(0, top.Top);
            Assert.Equal(512, top.Bottom);
            Assert.Equal(0, top.Left);
            Assert.Equal(Tile, top.Right);
        }

        [Fact]
        public void RangesAreClampedToTheTile()
        {
            // 1 枚からはみ出す分は切り、隣のカスケードへは出しません。
            PixelRect rect = DirtyRects.FromClip(0.9f, -2, 3, -0.9f, Tile * 2, 0, Tile, 4);
            Assert.Equal(Tile * 2 + 1941, rect.Left);
            Assert.Equal(Tile * 3, rect.Right);
            Assert.Equal(1941, rect.Top);
            Assert.Equal(Tile, rect.Bottom);

            // 1 枚にかからない範囲は空です。
            Assert.True(DirtyRects.FromClip(1.5f, 1.5f, 2, 2, 0, 0, Tile, 4).IsEmpty);
            Assert.True(DirtyRects.FromClip(-3, -3, -1.1f, -1.1f, 0, 0, Tile, 2).IsEmpty);
            // 裏返った範囲と NaN も空です。
            Assert.True(DirtyRects.FromClip(0.5f, 0, -0.5f, 0.1f, 0, 0, Tile, 2).IsEmpty);
            Assert.True(DirtyRects.FromClip(float.NaN, 0, 0.5f, 0.1f, 0, 0, Tile, 2).IsEmpty);
        }

        [Fact]
        public void PaddingAtTheEdgeStaysInsideTheTile()
        {
            PixelRect rect = DirtyRects.FromClip(-1, -1, -0.999f, -0.999f, 0, 0, Tile, 10);
            Assert.Equal(0, rect.Left);
            Assert.Equal(Tile, rect.Bottom);
            Assert.True(DirtyRects.Tile(0, 0, Tile).Contains(rect));
        }

        [Fact]
        public void SphereRangeUsesTheProjectionScaleOnEachAxis()
        {
            // 半幅 10 m の正射影を 90 度回したものです。半径 1 m の球は ±0.1 に広がります。
            Matrix4x4 m = Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateScale(0.1f) * Matrix4x4.CreateTranslation(0.2f, -0.3f, 0.5f);
            DirtyRects.SphereToClip(new BoundingSphere(new Vector3(0, 0, 0), 1), m, out float minX, out float minY, out float maxX, out float maxY);
            Assert.Equal(0.1f, minX, 4);
            Assert.Equal(0.3f, maxX, 4);
            Assert.Equal(-0.4f, minY, 4);
            Assert.Equal(-0.2f, maxY, 4);
        }

        [Fact]
        public void PointsRangeCoversEveryCorner()
        {
            var corners = new[] { new Vector3(-1, 0, 2), new Vector3(3, -2, 0), new Vector3(0, 5, -1) };
            Assert.True(DirtyRects.PointsToClip(corners, 3, Matrix4x4.Identity, out float minX, out float minY, out float maxX, out float maxY));
            Assert.Equal(-1, minX);
            Assert.Equal(3, maxX);
            Assert.Equal(-2, minY);
            Assert.Equal(5, maxY);
            Assert.False(DirtyRects.PointsToClip(corners, 0, Matrix4x4.Identity, out _, out _, out _, out _));
        }

        [Fact]
        public void ListSkipsEmptyAndContainedRectangles()
        {
            var list = new DirtyRectList();
            list.Add(default);
            Assert.Equal(0, list.Count);

            list.Add(new PixelRect(10, 10, 20, 20));
            list.Add(new PixelRect(12, 12, 18, 18));
            Assert.Equal(1, list.Count);

            // 前の物を含む長方形は、前の物と入れ替えます。
            list.Add(new PixelRect(0, 0, 30, 30));
            Assert.Equal(1, list.Count);
            Assert.Equal(new PixelRect(0, 0, 30, 30), list[0]);
        }

        [Fact]
        public void OverflowMeansTheWholeTileIsCopied()
        {
            var list = new DirtyRectList();
            for (int i = 0; i < DirtyRectList.Capacity; i++) list.Add(new PixelRect(i * 10, 0, i * 10 + 5, 5));
            Assert.Equal(DirtyRectList.Capacity, list.Count);
            Assert.False(list.Overflowed);

            list.Add(new PixelRect(1000, 1000, 1001, 1001));
            Assert.True(list.Overflowed);
            // あふれたら、どの画素も写し戻す範囲に入っているとみなします。
            Assert.True(list.Covers(1999, 1999));

            list.Clear();
            Assert.False(list.Overflowed);
            Assert.Equal(0, list.Count);
            Assert.False(list.Covers(0, 0));
        }

        [Fact]
        public void UnionOfTwoFramesCoversBothFrames()
        {
            var previous = new DirtyRectList();
            previous.Add(new PixelRect(100, 100, 200, 160));
            previous.Add(new PixelRect(400, 0, 420, 2048));
            var current = new DirtyRectList();
            current.Add(new PixelRect(110, 105, 210, 165));
            current.Add(new PixelRect(400, 0, 420, 2048));

            var both = new DirtyRectList();
            both.AddRange(previous);
            both.AddRange(current);
            Assert.Equal(3, both.Count);
            foreach (DirtyRectList frame in new[] { previous, current })
            {
                for (int i = 0; i < frame.Count; i++)
                {
                    PixelRect r = frame[i];
                    for (int y = r.Top; y < r.Bottom; y += 7)
                        for (int x = r.Left; x < r.Right; x += 7)
                            Assert.True(both.Covers(x, y));
                }
            }
            Assert.False(both.Covers(300, 300));

            // あふれた一覧を足すと、あふれたことになります。
            var full = new DirtyRectList();
            for (int i = 0; i <= DirtyRectList.Capacity; i++) full.Add(new PixelRect(i * 3, 0, i * 3 + 1, 1));
            both.AddRange(full);
            Assert.True(both.Overflowed);
        }

        [Fact]
        public void CoalesceMergesOnlyWhenItCopiesNoMorePixels()
        {
            var list = new DirtyRectList();
            // ほぼ重なる 2 つはまとめます (囲む面積 110 × 60 = 6600 ≦ 6000 + 6000)。
            list.Add(new PixelRect(0, 0, 100, 60));
            list.Add(new PixelRect(10, 0, 110, 60));
            // 遠く離れた細い 2 つはまとめません。
            list.Add(new PixelRect(500, 0, 501, 100));
            list.Add(new PixelRect(900, 0, 901, 100));
            list.Coalesce();
            Assert.Equal(3, list.Count);
            Assert.True(list.Covers(105, 30));
            Assert.True(list.Covers(500, 50));
            Assert.True(list.Covers(900, 50));
            Assert.False(list.Covers(700, 50));
        }

        [Fact]
        public void SignatureComparesValuesBitsAndReferences()
        {
            var a = new FrameSignature();
            var b = new FrameSignature();
            object texture = new object();
            a.Add(Matrix4x4.CreateTranslation(1, 2, 3));
            a.Add(0.5f);
            a.AddReference(texture);
            b.Add(Matrix4x4.CreateTranslation(1, 2, 3));
            b.Add(0.5f);
            b.AddReference(texture);
            Assert.True(a.SameAs(b));

            // 参照は同じ物かどうかで比べます。
            b.Clear();
            b.Add(Matrix4x4.CreateTranslation(1, 2, 3));
            b.Add(0.5f);
            b.AddReference(new object());
            Assert.False(a.SameAs(b));

            // −0 と 0 はビットが違うので、違うものとします。
            var zero = new FrameSignature();
            var negativeZero = new FrameSignature();
            zero.Add(0f);
            negativeZero.Add(-0f);
            Assert.False(zero.SameAs(negativeZero));

            // 長さが違えば違います。
            var shorter = new FrameSignature();
            shorter.Add(Matrix4x4.CreateTranslation(1, 2, 3));
            Assert.False(a.SameAs(shorter));
        }

        [Fact]
        public void SignatureGrowsWithoutLosingValues()
        {
            var a = new FrameSignature();
            var b = new FrameSignature();
            for (int i = 0; i < 1000; i++)
            {
                a.Add(i);
                b.Add(i);
                a.AddReference(a);
                b.AddReference(a);
            }
            Assert.True(a.SameAs(b));
            b.Add(1);
            Assert.False(a.SameAs(b));
        }
    }
}
