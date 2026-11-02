using System;
using System.Numerics;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 取り置きの影マップの描き直しを散らす計算 (ShadowMath.FitLead・CoverSlack・CoversAhead) と、視野の判定を先に求めておく ViewCull のテストです。
    /// </summary>
    public class CascadeLeadTests
    {
        private const int Resolution = 2048;
        private const float CasterBack = 150;
        private const int FilterTexels = 1;

        private static CameraProjection Projection()
        {
            // 利用者の画面 (XScale 2、YScale 2.7119) と同じ画角です。
            return new CameraProjection(2f, 2.7119f, 0.1f, 2000, 1);
        }

        private static Matrix4x4 StableFromCamera(float yaw, Vector3 position)
            => Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(position);

        private static Vector3 Travel(Random random)
            => Vector3.Normalize(new Vector3((float)random.NextDouble() - 0.5f, -0.15f - (float)random.NextDouble(), (float)random.NextDouble() - 0.5f));

        [Fact]
        public void ZeroLeadGivesTodaysFit()
        {
            // 止まっているとき (速さ 0) は、ずらす量が 0 で、範囲はいままでの FitCascade とまったく同じです。
            var random = new Random(7);
            CameraProjection p = Projection();
            for (int n = 0; n < 50; n++)
            {
                Matrix4x4 rotation = ShadowMath.LightRotation(Travel(random));
                Matrix4x4 stableFromCamera = StableFromCamera((float)random.NextDouble() * 6.28f,
                    new Vector3((float)random.NextDouble() * 4000 - 2000, (float)random.NextDouble() * 50, (float)random.NextDouble() * 4000 - 2000));
                BoundingSphere slice = ShadowMath.SliceBoundingSphere(p, 0.1f, 20 + n * 10);
                var fitSphere = new BoundingSphere(slice.Center, slice.Radius * 1.1f);

                Vector3 lead = ShadowMath.FitLead(Vector3.Zero, rotation, slice.Radius, fitSphere.Radius, 120);
                Assert.Equal(Vector3.Zero, lead);

                CascadeFit today = ShadowMath.FitCascade(fitSphere, stableFromCamera, rotation, Resolution, CasterBack, FilterTexels);
                CascadeFit led = ShadowMath.FitCascade(fitSphere, lead, stableFromCamera, rotation, Resolution, CasterBack, FilterTexels);
                Assert.Equal(today.HalfExtent, led.HalfExtent);
                Assert.Equal(today.DepthRange, led.DepthRange);
                Assert.Equal(today.StableToClip, led.StableToClip);
                Assert.Equal(today.CameraToClip, led.CameraToClip);
            }
        }

        [Fact]
        public void LeadIsLimitedToShareOfSlackAndFollowsVelocity()
        {
            // 光源の空間の軸に沿って進むときは、余り (2 m) の 8 割です。
            Matrix4x4 identity = Matrix4x4.Identity;
            var velocity = new Vector3(0.3f, 0, 0);
            Vector3 lead = ShadowMath.FitLead(velocity, identity, 20, 22, 120);
            Assert.Equal(2 * ShadowMath.MaxFitLead, lead.Length(), 4);
            Assert.True(Vector3.Dot(Vector3.Normalize(lead), Vector3.Normalize(velocity)) > 0.9999f);

            // 斜め 45° に進むときは、その向きに測った余り (2 × √2 m) の 8 割です。
            Vector3 diagonal = ShadowMath.FitLead(new Vector3(0.2f, 0, 0.2f), identity, 20, 22, 120);
            Assert.Equal(2 * MathF.Sqrt(2) * ShadowMath.MaxFitLead, diagonal.Length(), 3);

            // ゆっくり動くときは、先読みのフレーム数分だけずらします。
            Vector3 slow = ShadowMath.FitLead(new Vector3(0.001f, 0, 0), identity, 20, 22, 120);
            Assert.Equal(0.12f, slow.Length(), 4);

            // 余りが無い、または値がおかしいときはずらしません。
            Assert.Equal(Vector3.Zero, ShadowMath.FitLead(velocity, identity, 20, 20, 120));
            Assert.Equal(Vector3.Zero, ShadowMath.FitLead(new Vector3(float.NaN, 0, 0), identity, 20, 22, 120));
        }

        [Fact]
        public void LedFitStillCoversTheSlice()
        {
            // ずらして描いた範囲も、いま要る距離帯の球を、ぼかしの余白と光源側の長さを残して覆います (CoversSphere が真)。
            var random = new Random(11);
            CameraProjection p = Projection();
            float[] cascades = { 15, 20, 45, 60, 120, 180, 200, 450, 600 };
            float[] margins = { 1.05f, 1.1f, 1.15f, 1.2f, 1.25f, 1.3f };
            int checkedCount = 0;
            for (int n = 0; n < 400; n++)
            {
                Matrix4x4 rotation = ShadowMath.LightRotation(Travel(random));
                Matrix4x4 stableFromCamera = StableFromCamera((float)random.NextDouble() * 6.28f,
                    new Vector3((float)random.NextDouble() * 4000 - 2000, (float)random.NextDouble() * 50, (float)random.NextDouble() * 4000 - 2000));
                float far = cascades[random.Next(cascades.Length)];
                float near = random.Next(2) == 0 ? 0.1f : far * 0.4f;
                BoundingSphere slice = ShadowMath.SliceBoundingSphere(p, near, far);
                float margin = margins[random.Next(margins.Length)];
                var fitSphere = new BoundingSphere(slice.Center, slice.Radius * margin);

                // 向きも速さもいろいろな動き (止まりかけから 1 フレームに数 m まで) です。
                var direction = Vector3.Normalize(new Vector3((float)random.NextDouble() - 0.5f, ((float)random.NextDouble() - 0.5f) * 0.3f, (float)random.NextDouble() - 0.5f));
                Vector3 velocity = direction * (float)Math.Pow(10, random.NextDouble() * 4 - 3);
                Vector3 lead = ShadowMath.FitLead(velocity, rotation, slice.Radius, fitSphere.Radius, 120);
                Assert.True(lead.Length() <= (fitSphere.Radius - slice.Radius) * ShadowMath.MaxFitLead * MathF.Sqrt(3) * 1.0001f);

                CascadeFit fit = ShadowMath.FitCascade(fitSphere, lead, stableFromCamera, rotation, Resolution, CasterBack, FilterTexels);
                Assert.True(ShadowMath.CoversSphere(fit, slice, Resolution, FilterTexels + 1, CasterBack));
                Vector3 centerStable = Vector3.Transform(slice.Center, stableFromCamera);
                Assert.True(ShadowMath.CoverSlack(fit, centerStable, slice.Radius, Resolution, FilterTexels + 1, CasterBack) >= 0);
                checkedCount++;
            }
            Assert.Equal(400, checkedCount);
        }

        [Fact]
        public void LeadMakesTheCacheLastLongerWhenMoving()
        {
            // 前へ進むカメラで、ずらして描いた範囲は、ずらさない範囲より長く距離帯を覆います (描き直しが減ります)。
            CameraProjection p = Projection();
            Matrix4x4 rotation = ShadowMath.LightRotation(Vector3.Normalize(new Vector3(0.4f, -0.6f, 0.3f)));
            BoundingSphere slice = ShadowMath.SliceBoundingSphere(p, 0.1f, 20);
            var fitSphere = new BoundingSphere(slice.Center, slice.Radius * 1.1f);
            var velocity = new Vector3(0, 0, 0.28f);   // 25 m/s、90 fps

            int plain = FramesCovered(fitSphere, slice, Vector3.Zero, velocity, rotation);
            int led = FramesCovered(fitSphere, slice, ShadowMath.FitLead(velocity, rotation, slice.Radius, fitSphere.Radius, 120), velocity, rotation);
            Assert.True(led >= plain * 1.5, $"ずらさない {plain} フレーム、ずらす {led} フレーム");
        }

        private static int FramesCovered(BoundingSphere fitSphere, BoundingSphere slice, Vector3 lead, Vector3 velocity, Matrix4x4 rotation)
        {
            CascadeFit fit = ShadowMath.FitCascade(fitSphere, lead, Matrix4x4.Identity, rotation, Resolution, CasterBack, FilterTexels);
            int frames = 0;
            while (frames < 10000)
            {
                Matrix4x4 stableFromCamera = Matrix4x4.CreateTranslation(velocity * (frames + 1));
                if (!ShadowMath.CoversSphere(fit.Rebase(stableFromCamera), slice, Resolution, FilterTexels + 1, CasterBack)) break;
                frames++;
            }
            return frames;
        }

        [Fact]
        public void SlackDecreasesMonotonicallyAwayFromTheCenter()
        {
            // 範囲の真ん中から、どの向きへ離れても、余りは減る一方です。1 m 動くと、余りは 1 m より多くは減りません。
            var random = new Random(3);
            for (int n = 0; n < 40; n++)
            {
                Matrix4x4 rotation = ShadowMath.LightRotation(Travel(random));
                var sphere = new BoundingSphere(new Vector3(0, 0, 60), 50);
                Matrix4x4 stableFromCamera = StableFromCamera((float)random.NextDouble() * 6.28f, new Vector3(100, 3, -200));
                CascadeFit fit = ShadowMath.FitCascade(new BoundingSphere(sphere.Center, sphere.Radius * 1.2f), stableFromCamera, rotation, Resolution, CasterBack, FilterTexels);

                // 範囲の真ん中 (光源のクリップ空間で x = y = 0、深さは光源の側と奥の余りが等しい所) を、地面に固定した座標系へ戻します。
                Assert.True(Matrix4x4.Invert(fit.StableToClip, out Matrix4x4 clipToStable));
                float middleZ = (1 + CasterBack / fit.DepthRange * 0.999f) / 2;
                Vector3 middle = Vector3.Transform(new Vector3(0, 0, middleZ), clipToStable);

                Vector3 direction = Vector3.Normalize(new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f));
                float previous = ShadowMath.CoverSlack(fit, middle, sphere.Radius, Resolution, FilterTexels + 1, CasterBack);
                for (float t = 0.25f; t < 40; t += 0.25f)
                {
                    float slack = ShadowMath.CoverSlack(fit, middle + direction * t, sphere.Radius, Resolution, FilterTexels + 1, CasterBack);
                    Assert.True(slack <= previous + 1e-3f, $"t = {t}: {slack} > {previous}");
                    Assert.True(previous - slack <= 0.25f + 1e-3f, $"t = {t}: {previous} → {slack}");
                    previous = slack;
                }
            }
        }

        [Fact]
        public void SlackSignMatchesCoversSphere()
        {
            // 余りが 0 以上かどうかと、CoversSphere の答えは (境目のごく近くを除いて) 同じです。
            var random = new Random(5);
            CameraProjection p = Projection();
            int covered = 0, uncovered = 0;
            for (int n = 0; n < 30; n++)
            {
                Matrix4x4 rotation = ShadowMath.LightRotation(Travel(random));
                BoundingSphere slice = ShadowMath.SliceBoundingSphere(p, 0.1f, 60);
                CascadeFit fit = ShadowMath.FitCascade(new BoundingSphere(slice.Center, slice.Radius * 1.2f), Matrix4x4.Identity, rotation, Resolution, CasterBack, FilterTexels);
                for (int i = 0; i < 200; i++)
                {
                    var offset = new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f) * 40;
                    Matrix4x4 stableFromCamera = Matrix4x4.CreateTranslation(offset);
                    float slack = ShadowMath.CoverSlack(fit, slice.Center + offset, slice.Radius, Resolution, FilterTexels + 1, CasterBack);
                    if (Math.Abs(slack) < 1e-3f) continue;
                    bool covers = ShadowMath.CoversSphere(fit.Rebase(stableFromCamera), slice, Resolution, FilterTexels + 1, CasterBack);
                    Assert.Equal(slack >= 0, covers);
                    if (covers) covered++; else uncovered++;
                }
            }
            Assert.True(covered > 100);
            Assert.True(uncovered > 100);
        }

        [Fact]
        public void CoversAheadLooksFramesAhead()
        {
            Matrix4x4 rotation = ShadowMath.LightRotation(Vector3.Normalize(new Vector3(0.2f, -0.9f, 0.1f)));
            var slice = new BoundingSphere(new Vector3(0, 0, 40), 40);
            CascadeFit fit = ShadowMath.FitCascade(new BoundingSphere(slice.Center, 48), Matrix4x4.Identity, rotation, Resolution, CasterBack, FilterTexels);
            float slack = ShadowMath.CoverSlack(fit, slice.Center, slice.Radius, Resolution, FilterTexels + 1, CasterBack);
            Assert.True(slack > 1);

            // 余りより少しだけ多く動く速さなら、8 フレーム先では覆わず、1 フレーム先ではまだ覆います。
            var velocity = new Vector3(1, 0, 0) * (slack / 6);
            Assert.True(ShadowMath.CoversAhead(fit, slice.Center, velocity, 1, slice.Radius, Resolution, FilterTexels + 1, CasterBack));
            Assert.False(ShadowMath.CoversAhead(fit, slice.Center, velocity, 8, slice.Radius, Resolution, FilterTexels + 1, CasterBack));
            Assert.True(ShadowMath.CoversAhead(fit, slice.Center, Vector3.Zero, 8, slice.Radius, Resolution, FilterTexels + 1, CasterBack));
        }

        [Fact]
        public void ViewCullGivesTheSameAnswerAsIntersectsView()
        {
            var random = new Random(99);
            int inside = 0, outside = 0;
            foreach (float forward in new[] { 1f, -1f })
            {
                for (int k = 0; k < 10; k++)
                {
                    var p = new CameraProjection(0.8f + (float)random.NextDouble() * 3, 0.8f + (float)random.NextDouble() * 3, 0.1f + (float)random.NextDouble(), 2000, forward);
                    var view = new ViewCull(p);
                    for (int i = 0; i < 1000; i++)
                    {
                        var sphere = new BoundingSphere(
                            new Vector3(((float)random.NextDouble() - 0.5f) * 400, ((float)random.NextDouble() - 0.5f) * 200, ((float)random.NextDouble() - 0.3f) * 600),
                            (float)random.NextDouble() * 30);
                        float distance = 50 + (float)random.NextDouble() * 400;
                        bool expected = ShadowMath.IntersectsView(sphere, p, distance);
                        Assert.Equal(expected, view.Intersects(in sphere, distance));
                        Assert.Equal(expected, ShadowMath.IntersectsView(in sphere, in view, distance));
                        if (expected) inside++; else outside++;
                    }
                }
            }
            Assert.True(inside > 1000);
            Assert.True(outside > 1000);
        }
    }
}
