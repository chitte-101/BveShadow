using System;
using System.Numerics;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>VehicleDebug の灯の目印 (VehicleMarkerGeometry。車両の仕様 12.2) の試験です。</summary>
    public class VehicleMarkerGeometryTests : VehicleTestBase
    {
        /// <summary>目がレールから 2.6 m 上にいる、線路にそろったカメラです。</summary>
        private static VehicleSpace Space(VehicleOrigin origin)
            => VehicleSpace.Create(true, Matrix4x4.CreateTranslation(0, 2.6f, 0), 1f, in origin);

        /// <summary>左手系の透視投影 (縦横 90°、近い面 0.5 m、遠い面 1000 m) です。</summary>
        private static Matrix4x4 LeftHanded()
        {
            // D3DXMatrixPerspectiveFovLH と同じ形です (行ベクトル規約、w = z)。
            const float near = 0.5f, far = 1000f;
            return new Matrix4x4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, far / (far - near), 1,
                0, 0, -near * far / (far - near), 0);
        }

        [Fact]
        public void MarksTheFrontFaceAndEveryLamp()
        {
            VehicleLightPlan plan = Plan("Lamp \"前照灯\"{ Type = Headlight; Position = 1.05, 3.23, -0.62; Mirror = yes; }\n"
                + "Lamp \"急行灯\"{ Type = Marker; Position = 0.95, 1.55, -0.30; Mirror = yes; }", out _);
            VehicleOrigin origin = VehicleOrigin.FromSettings(ShadowSettings.Default);
            VehicleSpace space = Space(origin);
            var segments = new MarkerSegment[VehicleMarkerGeometry.MaxSegments];

            int count = VehicleMarkerGeometry.Build(plan.Lamps, 1 << 0, true, in space, 0.006f, 2.9f, 3.7f, segments);
            Assert.Equal(5 + 4 * 4, count);

            // 前の端の面の枠は、レール面から車体の高さまでで、中心線の左右に幅の半分ずつです。
            Assert.Equal(space.FrontPoint(new Vector3(-1.45f, 0, 0)), segments[0].From);
            Assert.Equal(space.FrontPoint(new Vector3(1.45f, 0, 0)), segments[0].To);
            Assert.Equal(VehicleMarkerGeometry.FaceColor, segments[0].Color);

            // 1 つ目の灯の十字の真ん中は、灯の位置です。点いている灯は明るい色、点いていない灯は暗い色です。
            Vector3 lamp = space.FrontPoint(plan.Lamps[0].Position);
            Assert.Equal(lamp, (segments[5].From + segments[5].To) * 0.5f);
            Assert.Equal(VehicleMarkerGeometry.HeadlightColor, segments[5].Color);
            Assert.Equal(VehicleMarkerGeometry.HeadlightDim, segments[9].Color);
            // 前照灯の光軸の線は、ビームの向きに 5 m です。
            Assert.Equal(lamp, segments[8].From);
            Assert.True(Vector3.Distance(lamp + space.BeamAxis(0.006f) * 5, segments[8].To) < 1e-4f);
            Assert.Equal(VehicleMarkerGeometry.MarkerDim, segments[13].Color);

            // 点灯が分からないとき (指定の無い車両) は、どれも点いている色です。
            VehicleMarkerGeometry.Build(plan.Lamps, 0, false, in space, 0.006f, 2.9f, 3.7f, segments);
            Assert.Equal(VehicleMarkerGeometry.MarkerColor, segments[13].Color);
        }

        [Fact]
        public void ProjectsAndClipsSegments()
        {
            Matrix4x4 projection = LeftHanded();
            // 正面 10 m 先の点は、ビューポートの真ん中に写ります。
            var ahead = new MarkerSegment { From = new Vector3(0, 0, 10), To = new Vector3(1, 0, 10) };
            Assert.True(VehicleMarkerGeometry.Project(in ahead, projection, 1, 0.5f, 0, 0, 800, 600, out Vector2 a, out Vector2 b));
            Assert.Equal(400, a.X, 3);
            Assert.Equal(300, a.Y, 3);
            Assert.True(b.X > a.X);

            // カメラの後ろだけの線分は描きません。
            var behind = new MarkerSegment { From = new Vector3(0, 0, -5), To = new Vector3(0, 1, -1) };
            Assert.False(VehicleMarkerGeometry.Project(in behind, projection, 1, 0.5f, 0, 0, 800, 600, out _, out _));

            // 近い面をまたぐ線分は、近い面で切ります (後ろの端は画面の外へ伸びず、ビューポートの中に収まります)。
            var crossing = new MarkerSegment { From = new Vector3(0, -1, 5), To = new Vector3(0, -1, -5) };
            Assert.True(VehicleMarkerGeometry.Project(in crossing, projection, 1, 0.5f, 0, 0, 800, 600, out a, out b));
            Assert.InRange(b.Y, 0, 600);
            Assert.InRange(a.Y, 300, 600);

            // 画面の外だけの線分は描きません。
            var outside = new MarkerSegment { From = new Vector3(50, 0, 10), To = new Vector3(60, 0, 10) };
            Assert.False(VehicleMarkerGeometry.Project(in outside, projection, 1, 0.5f, 0, 0, 800, 600, out _, out _));
        }

        [Fact]
        public void BuildAndProjectDoNotAllocate()
        {
            VehicleLightPlan plan = Plan("", out _);
            VehicleOrigin origin = VehicleOrigin.FromSettings(ShadowSettings.Default);
            VehicleSpace space = Space(origin);
            Matrix4x4 projection = LeftHanded();
            var segments = new MarkerSegment[VehicleMarkerGeometry.MaxSegments];
            float sum = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 0; frame < 200; frame++)
            {
                int count = VehicleMarkerGeometry.Build(plan.Lamps, frame, true, in space, 0.006f, 2.9f, 3.7f, segments);
                for (int i = 0; i < count; i++)
                    if (VehicleMarkerGeometry.Project(in segments[i], projection, 1, 0.5f, 0, 0, 1920, 1080, out Vector2 a, out Vector2 b)) sum += a.X + b.Y;
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.True(sum != 0);
        }
    }
}
