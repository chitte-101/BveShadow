using System;
using System.Numerics;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>遠景の影マップと、その影マップを引く受け手の計算 (FarShadowMath) と、中心のずれた投影の視野の判定の試験です。</summary>
    public class FarShadowTests
    {
        // 利用者の運転台の投影 (2026-10 の調査データ) です。横 2、縦 2.7119、中心のずれ M31 0.139、M32 0.4545。
        private static Matrix4x4 UserProjection(float near = 1, float far = 1000)
        {
            float q = far / (far - near);
            return new Matrix4x4(
                2f, 0, 0, 0,
                0, 2.7119f, 0, 0,
                0.139f, 0.4545f, q, 1,
                0, 0, -near * q, 0);
        }

        private static CameraProjection User(float near = 1, float far = 1000)
        {
            Assert.True(CameraProjection.TryFrom(UserProjection(near, far), out CameraProjection projection));
            return projection;
        }

        [Fact]
        public void ProjectionReadsTheShift()
        {
            CameraProjection p = User();
            Assert.Equal(0.139f, p.ShiftX, 5);
            Assert.Equal(0.4545f, p.ShiftY, 5);
        }

        [Fact]
        public void FarTileStartsAtTheLastBand()
        {
            // 最後の値 − (最後の値 − その手前の値) × blend です (手前のカスケードの重なりの規則なら 1 m ほどから始まってしまいます)。
            Assert.Equal(158f, FarShadowMath.FarStart(new[] { 20f, 60f, 200f }, 0.3f), 3);
            Assert.Equal(423f, FarShadowMath.FarStart(new[] { 20f, 60f, 180f, 450f }, 0.1f), 3);
            Assert.Equal(70f, FarShadowMath.FarStart(new[] { 100f }, 0.3f), 3);
            Assert.True(FarShadowMath.FarStart(new[] { 20f, 60f, 200f }, 0.3f) >= 60f);
        }

        [Theory]
        [InlineData(158f, 1000f)]
        [InlineData(158f, 800f)]
        [InlineData(441f, 1500f)]
        public void FarSphereContainsTheOffCentreCorners(float near, float far)
        {
            Matrix4x4 matrix = UserProjection(1, far);
            CameraProjection p = User(1, far);
            BoundingSphere sphere = FarShadowMath.FarSphere(p, near, far);
            BoundingSphere plain = ShadowMath.SliceBoundingSphere(p, near, far);
            Assert.True(Matrix4x4.Invert(matrix, out Matrix4x4 inverse));

            bool plainMisses = false;
            foreach (float d in new[] { near, far })
            {
                // 前方距離 d の深度 (0〜1) です。
                float zNdc = (d * matrix.M33 + matrix.M43) / d;
                foreach (float x in new[] { -1f, 1f })
                {
                    foreach (float y in new[] { -1f, 1f })
                    {
                        Vector4 camera = Vector4.Transform(new Vector4(x, y, zNdc, 1), inverse);
                        var corner = new Vector3(camera.X, camera.Y, camera.Z) / camera.W;
                        // 逆行列の丸めで数 cm ずれるので、その分を許します。
                        float tolerance = 0.05f + d * 2e-4f;
                        Assert.InRange(corner.Z, d - tolerance, d + tolerance);
                        Assert.True(Vector3.Distance(corner, sphere.Center) <= sphere.Radius + tolerance, $"角 ({x}, {y}, {d}) が球から出ています。");
                        if (Vector3.Distance(corner, plain.Center) > plain.Radius + 1) plainMisses = true;
                    }
                }
            }
            // 中心のずれを入れないと、角がはみ出します (広げる意味があります)。
            Assert.True(plainMisses);
            Assert.True(sphere.Radius >= plain.Radius);
        }

        [Fact]
        public void RadiusIsQuantisedWithHysteresis()
        {
            float q = FarShadowMath.QuantizeRadius(500);
            Assert.True(q >= 500 && q < 500 * FarShadowMath.RadiusStep);
            // 刻みの値はそのままです。
            Assert.Equal(q, FarShadowMath.QuantizeRadius(q), 2);
            // 少し小さくなっても、2 刻みの内なら変えません。
            Assert.Equal(q, FarShadowMath.KeepRadius(q, q * 0.99f));
            Assert.Equal(q, FarShadowMath.KeepRadius(q, q / 1.1f));
            // 足りなくなったら大きくし、大きすぎたら小さくします。
            Assert.True(FarShadowMath.KeepRadius(q, q * 1.01f) > q);
            Assert.True(FarShadowMath.KeepRadius(q, q / 1.2f) < q);
            Assert.Equal(FarShadowMath.QuantizeRadius(321), FarShadowMath.KeepRadius(0, 321));

            // 描画距離は 5 % を超えて変わったときだけ変えます。
            Assert.Equal(1000f, FarShadowMath.KeepDistance(1000, 1040));
            Assert.Equal(1000f, FarShadowMath.KeepDistance(1000, 960));
            Assert.Equal(1060f, FarShadowMath.KeepDistance(1000, 1060));
            Assert.Equal(800f, FarShadowMath.KeepDistance(0, 800));
        }

        [Fact]
        public void SubTilesSplitTheFitOnTheSameGrid()
        {
            CameraProjection p = User();
            BoundingSphere sphere = FarShadowMath.FarSphere(p, 158, 1000);
            Matrix4x4 rotation = ShadowMath.LightRotation(Vector3.Normalize(new Vector3(0.3f, -0.6f, 0.5f)));
            CascadeFit fit = ShadowMath.FitCascade(new BoundingSphere(sphere.Center, sphere.Radius * 1.15f), Matrix4x4.Identity, rotation, 2048, 150, 1);
            int tiles = FarShadowMath.SubTiles;

            var random = new Random(7);
            for (int n = 0; n < 500; n++)
            {
                // 影マップの中の点を取り、小さな球がどの四角にかかるかと、その四角の位置合わせで -1〜1 に入るかを比べます。
                float cx = (float)(random.NextDouble() * 1.9 - 0.95);
                float cy = (float)(random.NextDouble() * 1.9 - 0.95);
                Assert.True(Matrix4x4.Invert(fit.CameraToClip, out Matrix4x4 toCamera));
                Vector3 point = Vector3.Transform(new Vector3(cx, cy, 0.5f), toCamera);
                var small = new BoundingSphere(point, 0.01f);
                Assert.True(FarShadowMath.SubTileRange(in small, in fit, tiles, out int x0, out int y0, out int x1, out int y1));
                Assert.Equal(x0, x1);
                Assert.Equal(y0, y1);
                CascadeFit tile = FarShadowMath.SubTileFit(in fit, x0, y0, tiles);
                Vector3 inTile = Vector3.Transform(point, tile.CameraToClip);
                Assert.InRange(inTile.X, -1.001f, 1.001f);
                Assert.InRange(inTile.Y, -1.001f, 1.001f);
                Assert.Equal(Vector3.Transform(point, fit.CameraToClip).Z, inTile.Z, 4);
                // テクセルの大きさは元と同じです (解像度を 1/4 にして描きます)。
                Assert.Equal(fit.TexelSize(2048), tile.TexelSize(2048 / tiles), 4);
            }

            // 大きな球はいくつもの四角にかかり、範囲の外の球はどれにもかかりません。
            Assert.True(Matrix4x4.Invert(fit.CameraToClip, out Matrix4x4 inverse));
            Vector3 middle = Vector3.Transform(new Vector3(0, 0, 0.5f), inverse);
            var big = new BoundingSphere(middle, fit.HalfExtent * 0.3f);
            Assert.True(FarShadowMath.SubTileRange(in big, in fit, tiles, out int bx0, out int by0, out int bx1, out int by1));
            Assert.Equal(1, bx0);
            Assert.Equal(2, bx1);
            Assert.Equal(1, by0);
            Assert.Equal(2, by1);
            Vector3 away = Vector3.Transform(new Vector3(3, 0, 0.5f), inverse);
            Assert.False(FarShadowMath.SubTileRange(new BoundingSphere(away, 1), in fit, tiles, out _, out _, out _, out _));
        }

        [Fact]
        public void SizeWeightRampsSmoothly()
        {
            const float scale = 1000;  // 半径 r の物が距離 d で r × 1000 / d 画素
            const float minPixels = 2;
            const float from = 60;
            // 近くは大きさによらず 1 です。
            Assert.Equal(1f, FarShadowMath.ReceiverSizeWeight(0.01f, 50, scale, minPixels, from));
            // 遠くでは N 画素未満で 0、1.5 N 画素以上で 1 です。
            Assert.Equal(0f, FarShadowMath.ReceiverSizeWeight(0.19f, 100, scale, minPixels, from));
            Assert.Equal(1f, FarShadowMath.ReceiverSizeWeight(0.3f, 100, scale, minPixels, from));
            // 大きさに対して増えるだけです。
            float previous = -1;
            for (int i = 0; i <= 200; i++)
            {
                float radius = 0.15f + i * 0.001f;
                float weight = FarShadowMath.ReceiverSizeWeight(radius, 100, scale, minPixels, from);
                Assert.InRange(weight, 0f, 1f);
                Assert.True(weight >= previous);
                previous = weight;
            }
            // 60 m の門も、60〜90 m でなめらかに効き始めます (小さな物の重みは距離とともに減るだけです)。
            previous = 2;
            for (int i = 0; i <= 100; i++)
            {
                float distance = 55 + i * 0.5f;
                float weight = FarShadowMath.ReceiverSizeWeight(0.05f, distance, scale, minPixels, from);
                Assert.True(weight <= previous);
                previous = weight;
            }
            Assert.Equal(0f, FarShadowMath.ReceiverSizeWeight(0.05f, 95, scale, minPixels, from));
            // ReceiverMinPixels = 0 なら省きません。
            Assert.Equal(1f, FarShadowMath.ReceiverSizeWeight(0.001f, 900, scale, 0, from));
        }

        [Fact]
        public void DepthBiasMatchesTheOldValueNearAndStaysUsableFar()
        {
            const float old = 0.00002f;
            const float near = 1;
            for (float z = 0.5f; z <= 50; z += 0.5f)
            {
                Assert.Equal(old, FarShadowMath.ReceiverDepthBias(z, near, old));
            }
            float previous = float.MaxValue;
            float ulp20 = 20f / (1 << 24);
            for (float z = 1; z <= 800; z += 1)
            {
                float bias = FarShadowMath.ReceiverDepthBias(z, near, old);
                Assert.True(bias <= previous, $"{z} m で増えました。");
                Assert.True(bias >= ulp20, $"{z} m で 24 ビットの深度の 20 刻みより小さくなりました ({bias})。");
                previous = bias;
            }
            // 200 m では 0.2 m、800 m では 0.8 m までしか通しません (今までは 0.8 m と 12.8 m)。
            Assert.Equal(0.2f * near / (200f * 200f), FarShadowMath.ReceiverDepthBias(200, near, old), 9);
            Assert.Equal(0.8f * near / (800f * 800f), FarShadowMath.ReceiverDepthBias(800, near, old), 10);
        }

        [Fact]
        public void FadeIsShortAtTheDrawDistance()
        {
            // FarShadowMax や FarShadow の距離で切るときは、最後のカスケードからの FadeRange の割合です。
            Assert.Equal(120f, FarShadowMath.FadeLength(800, 200, 0.2f, false), 3);
            // 描画距離かフォグの終わりで切るときは 50 m までです。短いときはそのままです。
            Assert.Equal(FarShadowMath.SceneEdgeFade, FarShadowMath.FadeLength(800, 200, 0.2f, true));
            Assert.Equal(10f, FarShadowMath.FadeLength(300, 250, 0.2f, true), 3);
            Assert.Equal(0f, FarShadowMath.FadeLength(100, 200, 0.2f, true));
        }

        [Fact]
        public void SignalKeepShareFadesAtTheEdge()
        {
            Assert.Equal(1f, FarShadowMath.SignalKeepShare(100, 600));
            Assert.Equal(1f, FarShadowMath.SignalKeepShare(540, 600));
            Assert.Equal(0f, FarShadowMath.SignalKeepShare(600, 600));
            Assert.Equal(0f, FarShadowMath.SignalKeepShare(700, 600));
            float middle = FarShadowMath.SignalKeepShare(570, 600);
            Assert.InRange(middle, 0.4f, 0.6f);
            Assert.Equal(0f, FarShadowMath.SignalKeepShare(10, 0));
        }

        [Fact]
        public void ViewTestUsesTheOffCentreFrustum()
        {
            CameraProjection p = User();
            var view = new ViewCull(p);
            const float d = 100;
            // 左と下の縁のすぐ内側の物は、視野の中です (中心のずれを入れないと外と判定され、画面の縁で影がちらつきました)。
            float left = (-1 - p.ShiftX) * d / p.XScale;
            float bottom = (-1 - p.ShiftY) * d / p.YScale;
            var insideLeft = new BoundingSphere(new Vector3(left + 0.3f, 0, d), 0.1f);
            var insideBottom = new BoundingSphere(new Vector3(0, bottom + 0.3f, d), 0.1f);
            Assert.True(ShadowMath.IntersectsView(insideLeft, p, 1000));
            Assert.True(ShadowMath.IntersectsView(insideBottom, p, 1000));
            Assert.True(view.Intersects(in insideLeft, 1000));
            Assert.True(view.Intersects(in insideBottom, 1000));

            // 右と上の縁のすぐ外の物は、視野の外です。
            float right = (1 - p.ShiftX) * d / p.XScale;
            float top = (1 - p.ShiftY) * d / p.YScale;
            var outsideRight = new BoundingSphere(new Vector3(right + 0.5f, 0, d), 0.1f);
            var outsideTop = new BoundingSphere(new Vector3(0, top + 0.5f, d), 0.1f);
            Assert.False(ShadowMath.IntersectsView(outsideRight, p, 1000));
            Assert.False(ShadowMath.IntersectsView(outsideTop, p, 1000));
            Assert.False(view.Intersects(in outsideRight, 1000));
            Assert.False(view.Intersects(in outsideTop, 1000));
        }

        [Fact]
        public void ViewTestIsUnchangedWithoutShift()
        {
            var p = new CameraProjection(1.3f, 1.7f, 0.5f, 900, 1);
            var view = new ViewCull(p);
            float xNorm = MathF.Sqrt(1.3f * 1.3f + 1);
            float yNorm = MathF.Sqrt(1.7f * 1.7f + 1);
            var random = new Random(3);
            for (int i = 0; i < 2000; i++)
            {
                var c = new Vector3((float)(random.NextDouble() * 400 - 200), (float)(random.NextDouble() * 400 - 200), (float)(random.NextDouble() * 1000 - 100));
                float r = (float)(random.NextDouble() * 20);
                var sphere = new BoundingSphere(c, r);
                // 今までの式です。
                bool expected = !(c.Z + r < 0.5f) && !(c.Z - r > 500)
                    && !((Math.Abs(c.X) * 1.3f - c.Z) / xNorm > r) && !((Math.Abs(c.Y) * 1.7f - c.Z) / yNorm > r);
                Assert.Equal(expected, ShadowMath.IntersectsView(sphere, p, 500));
                Assert.Equal(expected, view.Intersects(in sphere, 500));
            }
        }
    }
}
