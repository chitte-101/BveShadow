using System;
using System.Collections.Generic;
using System.Numerics;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    public class ShadowMathTests
    {
        private const int Resolution = 2048;

        // D3DXMatrixPerspectiveFovLH と同じ式です。
        private static Matrix4x4 PerspectiveFovLH(float fovY, float aspect, float near, float far)
        {
            float yScale = 1 / MathF.Tan(fovY / 2);
            float xScale = yScale / aspect;
            return new Matrix4x4(
                xScale, 0, 0, 0,
                0, yScale, 0, 0,
                0, 0, far / (far - near), 1,
                0, 0, -near * far / (far - near), 0);
        }

        private static Matrix4x4 PerspectiveFovRH(float fovY, float aspect, float near, float far)
        {
            float yScale = 1 / MathF.Tan(fovY / 2);
            float xScale = yScale / aspect;
            return new Matrix4x4(
                xScale, 0, 0, 0,
                0, yScale, 0, 0,
                0, 0, far / (near - far), -1,
                0, 0, near * far / (near - far), 0);
        }

        private static CameraProjection DefaultProjection()
        {
            Assert.True(CameraProjection.TryFrom(PerspectiveFovLH(MathF.PI / 4, 16f / 9, 0.1f, 2000), out CameraProjection projection));
            return projection;
        }

        private static IEnumerable<Vector3> SliceCorners(CameraProjection p, float near, float far)
        {
            foreach (float d in new[] { near, far })
            {
                foreach (float sx in new[] { -1f, 1f })
                {
                    foreach (float sy in new[] { -1f, 1f })
                    {
                        yield return new Vector3(sx * d / p.XScale, sy * d / p.YScale, d * p.Forward);
                    }
                }
            }
        }

        [Fact]
        public void ReadsLeftHandedProjection()
        {
            Assert.True(CameraProjection.TryFrom(PerspectiveFovLH(MathF.PI / 3, 2, 0.5f, 1500), out CameraProjection p));
            Assert.Equal(0.5f, p.Near, 3);
            Assert.Equal(1500f, p.Far, 0);
            Assert.Equal(1f, p.Forward);
            Assert.Equal(1 / MathF.Tan(MathF.PI / 6), p.YScale, 4);
            Assert.Equal(p.YScale / 2, p.XScale, 4);
        }

        [Fact]
        public void ReadsRightHandedProjection()
        {
            Assert.True(CameraProjection.TryFrom(PerspectiveFovRH(MathF.PI / 3, 2, 0.5f, 1500), out CameraProjection p));
            Assert.Equal(0.5f, p.Near, 3);
            Assert.Equal(1500f, p.Far, 0);
            Assert.Equal(-1f, p.Forward);
        }

        [Fact]
        public void RejectsOrthographicProjection()
        {
            Matrix4x4 ortho = Matrix4x4.CreateOrthographic(10, 10, 0.1f, 100);
            Assert.False(CameraProjection.TryFrom(ortho, out _));
        }

        [Theory]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        [InlineData(float.NegativeInfinity)]
        public void RejectsNonFiniteProjectionScales(float value)
        {
            Matrix4x4 projection = PerspectiveFovLH(MathF.PI / 3, 2, 0.5f, 1500);
            projection.M11 = value;
            Assert.False(CameraProjection.TryFrom(projection, out _));

            projection = PerspectiveFovLH(MathF.PI / 3, 2, 0.5f, 1500);
            projection.M44 = value;
            Assert.False(CameraProjection.TryFrom(projection, out _));
        }

        [Fact]
        public void RejectsProjectionWithInfiniteFarDistance()
        {
            Matrix4x4 projection = PerspectiveFovLH(MathF.PI / 3, 2, 0.5f, 1500);
            projection.M33 = projection.M34;
            Assert.False(CameraProjection.TryFrom(projection, out _));
        }

        [Theory]
        [InlineData(0.1f, 20f)]
        [InlineData(20f, 60f)]
        [InlineData(60f, 180f)]
        [InlineData(180f, 1000f)]
        public void SliceSphereContainsAllCorners(float near, float far)
        {
            CameraProjection p = DefaultProjection();
            BoundingSphere sphere = ShadowMath.SliceBoundingSphere(p, near, far);

            foreach (Vector3 corner in SliceCorners(p, near, far))
            {
                Assert.True(Vector3.Distance(corner, sphere.Center) <= sphere.Radius * 1.0001f);
            }
        }

        [Fact]
        public void ThinDistantSliceHasFiniteBounds()
        {
            var projection = new CameraProjection(100000f, 100000f, 0.1f, 1e21f, 1);
            BoundingSphere sphere = ShadowMath.SliceBoundingSphere(projection, 1e20f, 1.000001e20f);

            Assert.True(float.IsFinite(sphere.Center.Z));
            Assert.True(float.IsFinite(sphere.Radius));
            Assert.True(sphere.Radius > 0);
            foreach (Vector3 corner in SliceCorners(projection, 1e20f, 1.000001e20f))
            {
                Assert.True(Vector3.Distance(corner, sphere.Center) <= sphere.Radius * 1.0001f);
            }
        }

        [Fact]
        public void CascadeContainsSliceAndCastersTowardLight()
        {
            CameraProjection p = DefaultProjection();
            Vector3 travel = Vector3.Normalize(new Vector3(0.4f, -0.8f, 0.3f));
            Matrix4x4 rotation = ShadowMath.LightRotation(travel);
            Matrix4x4 stableFromCamera = Matrix4x4.CreateRotationY(0.7f) * Matrix4x4.CreateTranslation(123.4f, 5.6f, -789.1f);

            BoundingSphere sphere = ShadowMath.SliceBoundingSphere(p, 20, 60);
            CascadeFit fit = ShadowMath.FitCascade(sphere, stableFromCamera, rotation, Resolution, 150);

            Assert.True(Matrix4x4.Invert(stableFromCamera, out Matrix4x4 cameraFromStable));
            Vector3 travelCamera = Vector3.TransformNormal(travel, cameraFromStable);

            foreach (Vector3 corner in SliceCorners(p, 20, 60))
            {
                AssertInsideClip(Vector3.Transform(corner, fit.CameraToClip));

                // 光源側へ 150 m 離れた物体も影マップに入ります。
                AssertInsideClip(Vector3.Transform(corner - travelCamera * 150, fit.CameraToClip));
            }
        }

        [Theory]
        [InlineData(512)]
        [InlineData(2048)]
        [InlineData(4096)]
        public void TexelSnappingKeepsEntireFittedSphereInsideCascade(int resolution)
        {
            const float radius = 100;
            float originalTexel = 2 * radius / resolution;
            var sphere = new BoundingSphere(new Vector3(originalTexel * 0.9f, -originalTexel * 0.1f, 0), radius);
            CascadeFit fit = ShadowMath.FitCascade(sphere, Matrix4x4.Identity, Matrix4x4.Identity, resolution, 150);

            foreach (Vector3 axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            {
                AssertInsideClip(Vector3.Transform(sphere.Center + axis * radius, fit.CameraToClip));
                AssertInsideClip(Vector3.Transform(sphere.Center - axis * radius, fit.CameraToClip));
            }
        }

        private static void AssertInsideClip(Vector3 clip)
        {
            Assert.InRange(clip.X, -1.0001f, 1.0001f);
            Assert.InRange(clip.Y, -1.0001f, 1.0001f);
            Assert.InRange(clip.Z, -0.0001f, 1.0001f);
        }

        [Fact]
        public void LightRotationMapsTravelDirectionToPositiveZ()
        {
            foreach (Vector3 direction in new[] { new Vector3(0.3f, -0.9f, 0.2f), new Vector3(0, -1, 0), new Vector3(1, 0, 0) })
            {
                Vector3 travel = Vector3.Normalize(direction);
                Vector3 mapped = Vector3.TransformNormal(travel, ShadowMath.LightRotation(travel));
                Assert.Equal(0f, mapped.X, 5);
                Assert.Equal(0f, mapped.Y, 5);
                Assert.Equal(1f, mapped.Z, 5);
            }
        }

        [Fact]
        public void FixedPointMovesByWholeTexelsWhileCameraMoves()
        {
            // 走行中も、地面に固定された点は影マップ上で整数テクセルずつしか動きません。
            CameraProjection p = DefaultProjection();
            Matrix4x4 rotation = ShadowMath.LightRotation(Vector3.Normalize(new Vector3(0.5f, -0.7f, 0.2f)));
            BoundingSphere sphere = ShadowMath.SliceBoundingSphere(p, 0.1f, 20);
            Vector3 groundPoint = new Vector3(3.2f, 0, 41.7f);

            Vector2? previous = null;
            for (int frame = 0; frame < 50; frame++)
            {
                Matrix4x4 stableFromCamera = Matrix4x4.CreateTranslation(0.37f * frame, 0, 1.13f * frame);
                Assert.True(Matrix4x4.Invert(stableFromCamera, out Matrix4x4 cameraFromStable));

                CascadeFit fit = ShadowMath.FitCascade(sphere, stableFromCamera, rotation, Resolution, 150);
                Vector3 clip = Vector3.Transform(Vector3.Transform(groundPoint, cameraFromStable), fit.CameraToClip);
                Vector2 texel = new Vector2(clip.X, clip.Y) * (Resolution / 2f);

                if (previous.HasValue)
                {
                    Vector2 delta = texel - previous.Value;
                    Assert.Equal(MathF.Round(delta.X), delta.X, 2);
                    Assert.Equal(MathF.Round(delta.Y), delta.Y, 2);
                }
                previous = texel;
            }
        }

        [Fact]
        public void CascadeSizeDoesNotChangeWithCameraRotation()
        {
            CameraProjection p = DefaultProjection();
            Matrix4x4 rotation = ShadowMath.LightRotation(Vector3.Normalize(new Vector3(0.5f, -0.7f, 0.2f)));
            BoundingSphere sphere = ShadowMath.SliceBoundingSphere(p, 20, 60);

            float first = ShadowMath.FitCascade(sphere, Matrix4x4.Identity, rotation, Resolution, 150).HalfExtent;
            for (float yaw = 0; yaw < 6.3f; yaw += 0.3f)
            {
                Assert.Equal(first, ShadowMath.FitCascade(sphere, Matrix4x4.CreateRotationY(yaw), rotation, Resolution, 150).HalfExtent);
            }
        }

        [Fact]
        public void ClipToAtlasPlacesCascadesSideBySide()
        {
            Matrix4x4 m = ShadowMath.ClipToAtlas(1, 3);
            Vector3 topLeft = Vector3.Transform(new Vector3(-1, 1, 0.25f), m);
            Vector3 bottomRight = Vector3.Transform(new Vector3(1, -1, 0.75f), m);

            Assert.Equal(1f / 3, topLeft.X, 5);
            Assert.Equal(0f, topLeft.Y, 5);
            Assert.Equal(0.25f, topLeft.Z, 5);
            Assert.Equal(2f / 3, bottomRight.X, 5);
            Assert.Equal(1f, bottomRight.Y, 5);
            Assert.Equal(0.75f, bottomRight.Z, 5);
        }

        [Fact]
        public void ViewCullingKeepsVisibleAndDropsHiddenSpheres()
        {
            CameraProjection p = DefaultProjection();

            Assert.True(ShadowMath.IntersectsView(new BoundingSphere(new Vector3(0, 0, 50), 1), p, 180));
            Assert.False(ShadowMath.IntersectsView(new BoundingSphere(new Vector3(0, 0, -50), 1), p, 180));
            Assert.False(ShadowMath.IntersectsView(new BoundingSphere(new Vector3(0, 0, 300), 10), p, 180));
            Assert.False(ShadowMath.IntersectsView(new BoundingSphere(new Vector3(500, 0, 50), 1), p, 180));
            Assert.True(ShadowMath.IntersectsView(new BoundingSphere(new Vector3(0, 0, -5), 6), p, 180));
        }

        [Fact]
        public void CascadeCullingUsesLightSpaceBounds()
        {
            CameraProjection p = DefaultProjection();
            Vector3 travel = Vector3.Normalize(new Vector3(0, -1, 0.2f));
            CascadeFit fit = ShadowMath.FitCascade(ShadowMath.SliceBoundingSphere(p, 0.1f, 20), Matrix4x4.Identity, ShadowMath.LightRotation(travel), Resolution, 150);

            Assert.True(ShadowMath.IntersectsCascade(new BoundingSphere(new Vector3(0, 0, 10), 1), fit));
            // 真上 100 m の屋根は、画面外でも影を落とすので残します。
            Assert.True(ShadowMath.IntersectsCascade(new BoundingSphere(new Vector3(0, 100, 10 - 20), 1), fit));
            Assert.False(ShadowMath.IntersectsCascade(new BoundingSphere(new Vector3(500, 0, 10), 1), fit));
        }

        [Fact]
        public void BoundingSphereTransformUsesLargestScale()
        {
            var sphere = new BoundingSphere(new Vector3(1, 0, 0), 2);
            BoundingSphere transformed = sphere.Transform(Matrix4x4.CreateScale(1, 3, 1) * Matrix4x4.CreateTranslation(0, 0, 5));

            Assert.Equal(new Vector3(1, 0, 5), transformed.Center);
            Assert.Equal(6f, transformed.Radius, 5);
        }

        [Fact]
        public void BoundingSphereTransformContainsShearedGeometry()
        {
            var sphere = new BoundingSphere(Vector3.Zero, 1);
            Matrix4x4 shear = Matrix4x4.Identity;
            shear.M12 = 1;
            BoundingSphere transformed = sphere.Transform(shear);

            for (int i = 0; i < 360; i++)
            {
                float angle = MathF.PI * i / 180;
                Vector3 point = Vector3.Transform(new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0), shear);
                Assert.True(Vector3.Distance(point, transformed.Center) <= transformed.Radius * 1.00001f);
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void CascadeFitRejectsUnusableResolution(int resolution)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => ShadowMath.FitCascade(
                new BoundingSphere(Vector3.Zero, 10), Matrix4x4.Identity, Matrix4x4.Identity, resolution, 150));
        }

        [Fact]
        public void TiltTowardZenithRaisesTheLight()
        {
            // 高さ 35 度の太陽を 0.7 だけ真上へ寄せると、70 度より高くなります。真上へ寄せても方位は変わりません。
            float pitch = 35 * (float)Math.PI / 180;
            var toward = new Vector3((float)Math.Cos(pitch), (float)Math.Sin(pitch), 0);
            Vector3 tilted = ShadowMath.TiltTowardZenith(toward, 0.7f);

            Assert.Equal(1f, tilted.Length(), 4);
            Assert.True(Math.Asin(tilted.Y) * 180 / Math.PI > 70);
            Assert.Equal(0f, tilted.Z, 5);
            Assert.True(tilted.X > 0);
            Assert.Equal(toward, ShadowMath.TiltTowardZenith(toward, 0));
        }

        [Fact]
        public void TiltKeepsLightBelowTheHorizon()
        {
            // 夜の太陽 (地平線の下) を持ち上げると影が出てしまうので、寄せません。地平線のすぐ上では少しだけ寄せます。
            float below = -10 * (float)Math.PI / 180;
            var night = new Vector3((float)Math.Cos(below), (float)Math.Sin(below), 0);
            Assert.Equal(night, ShadowMath.TiltTowardZenith(night, 0.7f, Vector3.UnitY, 2));

            float low = 3 * (float)Math.PI / 180;
            var dusk = new Vector3((float)Math.Cos(low), (float)Math.Sin(low), 0);
            Vector3 partly = ShadowMath.TiltTowardZenith(dusk, 0.7f, Vector3.UnitY, 2);
            Vector3 fully = ShadowMath.TiltTowardZenith(dusk, 0.7f);
            Assert.True(partly.Y > dusk.Y && partly.Y < fully.Y);
        }

        [Fact]
        public void TiltFollowsTheGivenUp()
        {
            // カメラが下を向くと、カメラ空間の真上は +Y から傾きます。光はその真上へ寄せます。
            float pitch = 20 * (float)Math.PI / 180;
            var up = new Vector3(0, (float)Math.Cos(pitch), (float)Math.Sin(pitch));
            var toward = Vector3.Normalize(new Vector3(1, 0.7f, 0));
            Vector3 tilted = ShadowMath.TiltTowardZenith(toward, 1, up, 2);
            Assert.Equal(1f, Vector3.Dot(tilted, up), 4);
        }
    }
}
