using System;
using System.Numerics;

using BveShadow.Core;
using BveShadow.Core.Sun;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>路線の光から北を推定する計算 (設計 6) と、描画に使う向き (SunYaw)、地面に固定した座標系の向き (AnchorHeading) の試験です。</summary>
    public class SunInferenceTests
    {
        private const double ToRadians = Math.PI / 180;
        private const double Latitude = 35.68, Longitude = 139.77, Utc = 9;
        private const string IniTail = "BveShadow.ini の SunNorth (0 度) を使います。";

        private static double AngleDifference(double a, double b) => Math.Abs(SunPath.Wrap180(a - b));

        // 高さ elevation 度、地面に固定した座標系での向き yaw 度から来る光の、進む向きです。
        private static SunInferenceSnapshot Snapshot(double elevation, double yaw, double anchorHeading, double clock)
        {
            double h = elevation * ToRadians, y = yaw * ToRadians;
            return new SunInferenceSnapshot(false, false,
                -Math.Cos(h) * Math.Sin(y), -Math.Sin(h), -Math.Cos(h) * Math.Cos(y), anchorHeading, clock, 13020);
        }

        [Theory]
        [InlineData(33.7, 0.0, 6.7, 0.0)]
        [InlineData(33.7, 140.3, 6.7, 0.0)]
        [InlineData(250.0, -75.5, 9.5, 23.44)]
        [InlineData(0.0, 10.0, 15.25, -23.44)]
        [InlineData(359.5, 359.0, 12.0, double.NaN)]
        public void LightAtTheComputedSunGivesNorthBack(double north, double anchorHeading, double clock, double season)
        {
            // 始まりの時刻の太陽を求め、真北が BVE の向きで north 度の世界で、その太陽の向きから光を当てます。
            double declination = double.IsNaN(season) ? 0 : season;
            SunPath.Compute(SunPath.SolarHours(clock, Longitude, 15 * Utc), declination, Latitude, out double elevation, out double azimuth);
            Assert.InRange(elevation, 2, 80);
            SunInferenceSnapshot snapshot = Snapshot(elevation, north + azimuth - anchorHeading, anchorHeading, clock);

            SunInferenceResult result = SunInference.Infer(snapshot, Latitude, Longitude, Utc, season, 0);

            Assert.True(result.Ok, result.Message);
            Assert.Equal(SunInferenceReason.None, result.Reason);
            Assert.True(AngleDifference(result.North, north) < 1e-9, $"{result.North} 度、期待 {north} 度");
            Assert.InRange(result.North, 0, 360);
            Assert.Equal(elevation, result.LightElevation, 9);
            Assert.Equal(elevation, result.SunElevation, 9);
            Assert.Equal(azimuth, result.SunAzimuth, 9);
            Assert.Null(result.Note);
        }

        [Fact]
        public void SuccessMessage()
        {
            // 春分の東京、時計 6:42。太陽は東の低い所にあります。路線の光は高さ 30 度です。
            SunPath.Compute(SunPath.SolarHours(6.7, Longitude, 15 * Utc), 0, Latitude, out double elevation, out double azimuth);
            SunInferenceSnapshot snapshot = Snapshot(30, 33.7 + azimuth, 0, 6.7);

            SunInferenceResult result = SunInference.Infer(snapshot, Latitude, Longitude, Utc, 0, 0);

            Assert.True(result.Ok);
            Assert.Equal(
                "太陽の北: 路線の光 (Light.Direction) から推定しました。"
                + $"始まりの時刻 6:42 の太陽 (方位 {azimuth:0.0} 度、高さ {elevation:0.0} 度) が路線の光の向き (高さ 30.0 度) にあるとして、"
                + "真北は BVE の向きで 33.7 度です。実際の向きにするには、路線の指定に Sun{ Point = …; } を書きます。", result.Message);
            Assert.Null(result.Note);
            Assert.True(AngleDifference(result.North, 33.7) < 1e-9);
        }

        [Fact]
        public void ElevationMismatchAddsANote()
        {
            // 路線の光は高さ 60 度、始まりの時刻の太陽は 9 度ほどです。
            SunPath.Compute(SunPath.SolarHours(6.45, Longitude, 15 * Utc), 0, Latitude, out double elevation, out double azimuth);
            Assert.Equal(9, Math.Round(elevation));
            SunInferenceSnapshot snapshot = Snapshot(60, 100 + azimuth, 0, 6.45);

            SunInferenceResult result = SunInference.Infer(snapshot, Latitude, Longitude, Utc, 0, 0);

            Assert.True(result.Ok);
            Assert.True(AngleDifference(result.North, 100) < 1e-9);
            Assert.Equal("路線の光の高さ (60 度) と始まりの時刻の太陽の高さ (9 度) が大きく違います。推定した北は当てにならないかもしれません。", result.Note);

            // 差が 30 度までなら添えません。
            Assert.Null(SunInference.Infer(Snapshot(elevation + 29, azimuth, 0, 6.45), Latitude, Longitude, Utc, 0, 0).Note);
        }

        [Fact]
        public void UnusableCases()
        {
            // 直射光の無い路線。
            var flat = new SunInferenceSnapshot(true, false, 0, -1, 0, 0, 10, 0);
            SunInferenceResult result = SunInference.Infer(flat, Latitude, Longitude, Utc, 0, 0);
            Assert.False(result.Ok);
            Assert.Equal(SunInferenceReason.FlatRoute, result.Reason);
            Assert.Equal("太陽の北: 路線に向きのある光が無いので推定できません。" + IniTail, result.Message);

            // 路線が光の向きを決めていない (BVE の既定の高さ 60 度・向き 30 度)。
            SunInference.LightDirection(60, 30, out double x, out double y, out double z);
            var byDefault = new SunInferenceSnapshot(false, true, x, y, z, 0, 10, 0);
            result = SunInference.Infer(byDefault, Latitude, Longitude, Utc, 0, 0);
            Assert.Equal(SunInferenceReason.DefaultLight, result.Reason);
            Assert.Equal("太陽の北: 路線が光の向きを決めていない (BVE の既定の向き) ので推定できません。" + IniTail, result.Message);

            // Light.Direction(90, 0): 真上から。
            SunInference.LightDirection(90, 0, out x, out y, out z);
            result = SunInference.Infer(new SunInferenceSnapshot(false, false, x, y, z, 0, 10, 0), Latitude, Longitude, Utc, 0, 0);
            Assert.Equal(SunInferenceReason.LightFromAbove, result.Reason);
            Assert.Equal("太陽の北: 路線の光が真上から当たるので、北を推定できません。" + IniTail, result.Message);
            Assert.Equal(90, result.LightElevation, 6);

            // Light.Direction(0, 0): 水平。下から当たる光も同じです。
            SunInference.LightDirection(0, 0, out x, out y, out z);
            result = SunInference.Infer(new SunInferenceSnapshot(false, false, x, y, z, 0, 10, 0), Latitude, Longitude, Utc, 0, 0);
            Assert.Equal(SunInferenceReason.LightHorizontal, result.Reason);
            Assert.Equal("太陽の北: 路線の光が水平に近いので、北を推定できません。" + IniTail, result.Message);
            SunInference.LightDirection(-20, 50, out x, out y, out z);
            Assert.Equal(SunInferenceReason.LightHorizontal,
                SunInference.Infer(new SunInferenceSnapshot(false, false, x, y, z, 0, 10, 0), Latitude, Longitude, Utc, 0, 0).Reason);

            // 夜明け前に始まるシナリオ。
            result = SunInference.Infer(Snapshot(30, 100, 0, 4 + 52 / 60.0), Latitude, Longitude, Utc, 0, 0);
            Assert.Equal(SunInferenceReason.SunBelowHorizon, result.Reason);
            Assert.Equal("太陽の北: 始まりの時刻 (4:52) は太陽が地平線の下にあり、北を推定できません。" + IniTail, result.Message);
            Assert.True(result.SunElevation < 0);

            // 太陽が真上に近い (赤道の近くの春分の正午)。
            result = SunInference.Infer(Snapshot(60, 100, 0, 12), 1.0, 105, 7, 0, 0);
            Assert.Equal(SunInferenceReason.SunNearZenith, result.Reason);
            Assert.Equal("太陽の北: 始まりの時刻の太陽が真上に近いので、北を推定できません。" + IniTail, result.Message);

            // 地上に出ないまま 30 分が過ぎた (記録が取れなかった)。
            result = SunInference.Infer(default(SunInferenceSnapshot), Latitude, Longitude, Utc, 0, 12.5);
            Assert.False(result.Ok);
            Assert.Equal(SunInferenceReason.NoSnapshot, result.Reason);
            Assert.Equal("太陽の北: 地上を走らないうちに推定をあきらめました。BveShadow.ini の SunNorth (12.5 度) を使います。", result.Message);
            // 推定できないときの北は、ini の値です。
            Assert.Equal(12.5, result.North);
        }

        [Fact]
        public void SouthernSiteUsesTheLocalSeason()
        {
            // シドニーの夏 (赤緯 −23.44 度) の朝 9 時。北半球の夏のまま計算すると、太陽の方位が 40 度ほど違います。
            const double latitude = -33.87, longitude = 151.21, utc = 10;
            SunPath.Compute(SunPath.SolarHours(9, longitude, 15 * utc), -23.44, latitude, out double elevation, out double azimuth);
            SunInferenceSnapshot snapshot = Snapshot(elevation, 200 + azimuth - 30, 30, 9);

            SunInferenceResult result = SunInference.Infer(snapshot, latitude, longitude, utc, 23.44, 0);

            Assert.True(result.Ok, result.Message);
            Assert.True(AngleDifference(result.North, 200) < 1e-9, $"{result.North}");
        }

        [Fact]
        public void DefaultTransformIsRecognized()
        {
            Matrix4x4 standard = Matrix4x4.CreateRotationX((float)(60 * ToRadians)) * Matrix4x4.CreateRotationY((float)(30 * ToRadians));
            Assert.True(IsDefault(standard));

            // 既定の行列で (0, 0, 1) を回した向きが、LightDirection(60, 30) です (高さ 60 度から、線路の右前 30 度へ進む光)。
            Vector3 direction = Vector3.TransformNormal(Vector3.UnitZ, standard);
            SunInference.LightDirection(60, 30, out double x, out double y, out double z);
            Assert.Equal(direction.X, x, 6);
            Assert.Equal(direction.Y, y, 6);
            Assert.Equal(direction.Z, z, 6);
            Assert.Equal(-Math.Sin(60 * ToRadians), y, 12);

            // 路線が書いた向き (70s_tokaido の Light.Direction(70, 200) など) は、既定ではありません。
            Assert.False(IsDefault(Matrix4x4.CreateRotationX((float)(70 * ToRadians)) * Matrix4x4.CreateRotationY((float)(200 * ToRadians))));
            Assert.False(IsDefault(Matrix4x4.CreateRotationX((float)(60 * ToRadians)) * Matrix4x4.CreateRotationY((float)(30.5 * ToRadians))));
            Assert.False(IsDefault(Matrix4x4.CreateRotationX((float)(59.5 * ToRadians)) * Matrix4x4.CreateRotationY((float)(30 * ToRadians))));
            Assert.False(IsDefault(Matrix4x4.Identity));
        }

        private static bool IsDefault(Matrix4x4 m)
            => SunInference.IsDefaultTransform(m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33);

        [Fact]
        public void TrackRelativeLightFollowsTheStartPoint()
        {
            // 路線の光は線路に付いて回ります。同じ Light.Direction(40, 120) でも、線路の向きが 50 度違う所から始めると、推定する北も 50 度違います。
            SunInference.LightDirection(40, 120, out double x, out double y, out double z);
            // 列車のいるブロックの向きを座標系の向きにした場合 (ブロックの座標 = 地面に固定した座標系) です。
            SunInferenceResult a = SunInference.Infer(new SunInferenceSnapshot(false, false, x, y, z, 10, 9, 0), Latitude, Longitude, Utc, 0, 0);
            SunInferenceResult b = SunInference.Infer(new SunInferenceSnapshot(false, false, x, y, z, 60, 9, 5000), Latitude, Longitude, Utc, 0, 0);

            Assert.True(a.Ok && b.Ok);
            Assert.Equal(40, a.LightElevation, 9);
            Assert.True(AngleDifference(b.North - a.North, 50) < 1e-9);
            // 光の来る向きは、進む向きの反対 (向き 120 + 180 度) です。
            Assert.True(AngleDifference(a.North, 10 + 300 - a.SunAzimuth) < 1e-9);
        }

        // ---- 地面に固定した座標系の向き ---------------------------------------------------

        [Theory]
        [InlineData(151.0, 10.7)]
        [InlineData(0.0, 0.0)]
        [InlineData(-35.0, 170.0)]
        [InlineData(725.0, -120.0)]
        public void AnchorHeadingFromBaseToAnchor(double baseHeading, double yaw)
        {
            // BaseToAnchor が RotationY(yaw) のとき、ブロックの +Z は座標系の中で yaw 度を向いています。座標系の +Z の向きは baseHeading − yaw です。
            Matrix4x4 baseToAnchor = Matrix4x4.CreateRotationY((float)(yaw * ToRadians)) * Matrix4x4.CreateTranslation(120, 3, -40);
            Vector3 blockForward = Vector3.TransformNormal(Vector3.UnitZ, baseToAnchor);
            Assert.Equal(Math.Sin(yaw * ToRadians), blockForward.X, 5);
            Assert.Equal(Math.Cos(yaw * ToRadians), blockForward.Z, 5);

            double heading = AnchorHeading.FromBaseToAnchor(baseHeading, baseToAnchor.M31, baseToAnchor.M33);

            Assert.True(AngleDifference(heading, baseHeading - yaw) < 1e-4, $"{heading}");
        }

        [Fact]
        public void AnchorHeadingSelfCheckAgrees()
        {
            // 列車のいるブロックの向き 151 度、遠くのブロックの向き 163 度 (右カーブの先)。座標系は、ブロックから 10.7 度回っています。
            const double baseHeading = 151, farHeading = 163, yaw = 10.7;
            Matrix4x4 baseToAnchor = Matrix4x4.CreateRotationY((float)(yaw * ToRadians));
            // BVE は右カーブを RotationY(+角度) で積み上げます。遠くのブロックの座標は、列車のブロックから見て 12 度回っています。
            Matrix4x4 far = Matrix4x4.CreateRotationY((float)((farHeading - baseHeading) * ToRadians)) * Matrix4x4.CreateTranslation(30, 0, 400) * baseToAnchor;

            AnchorHeadingResult result = AnchorHeading.Check(baseHeading, baseToAnchor.M31, baseToAnchor.M33, farHeading, far.M31, far.M33);

            Assert.True(result.Verified);
            Assert.False(result.Flipped);
            Assert.True(AngleDifference(result.Heading, baseHeading - yaw) < 1e-4);
            Assert.True(result.Difference < 0.01, $"差 {result.Difference}");
        }

        [Fact]
        public void AnchorHeadingSelfCheckDetectsAFlippedSign()
        {
            // 行列の回る向きが想定と逆 (右カーブが RotationY(−角度)) の世界です。
            const double baseHeading = 151, farHeading = 163, yaw = 10.7;
            Matrix4x4 baseToAnchor = Matrix4x4.CreateRotationY((float)(-yaw * ToRadians));
            Matrix4x4 far = Matrix4x4.CreateRotationY((float)(-(farHeading - baseHeading) * ToRadians)) * baseToAnchor;

            AnchorHeadingResult result = AnchorHeading.Check(baseHeading, baseToAnchor.M31, baseToAnchor.M33, farHeading, far.M31, far.M33);

            Assert.True(result.Verified);
            Assert.True(result.Flipped);
            Assert.True(AngleDifference(result.Heading, baseHeading - yaw) < 1e-4, $"{result.Heading}");
            Assert.Equal(AnchorHeading.FromBaseToAnchorFlipped(baseHeading, baseToAnchor.M31, baseToAnchor.M33), result.Heading);
            Assert.Equal("線路の向きの符号が想定と逆でした。カーブの向きを逆にして、線路の形と北の向きを求め直します。", AnchorHeading.FlippedMessage);

            // 線路の向きの符号を逆にして (線路の形を反転して) 確かめ直すと、想定どおりの式で合います。向きは、反転した世界での値です。
            AnchorHeadingResult again = AnchorHeading.Check(-baseHeading, baseToAnchor.M31, baseToAnchor.M33, -farHeading, far.M31, far.M33);
            Assert.True(again.Verified);
            Assert.False(again.Flipped);
            Assert.True(AngleDifference(again.Heading, -(baseHeading - yaw)) < 1e-4, $"{again.Heading}");
        }

        [Fact]
        public void AnchorHeadingSelfCheckKeepsTheNormalSignWhenItCannotTell()
        {
            Matrix4x4 baseToAnchor = Matrix4x4.CreateRotationY((float)(20 * ToRadians));

            // まっすぐな線路では、遠くのブロックも同じ向きなので、どちらの符号でも合います。想定どおりのほうを使います。
            AnchorHeadingResult straight = AnchorHeading.Check(40, baseToAnchor.M31, baseToAnchor.M33, 40, baseToAnchor.M31, baseToAnchor.M33);
            Assert.True(straight.Verified);
            Assert.False(straight.Flipped);
            Assert.True(AngleDifference(straight.Heading, 20) < 1e-4);

            // どちらの符号でも合わない (線路の形とブロックの置き方が食い違う) ときは、想定どおりの向きを返して、確かめられなかったと伝えます。
            Matrix4x4 odd = Matrix4x4.CreateRotationY((float)(75 * ToRadians));
            AnchorHeadingResult mismatch = AnchorHeading.Check(40, baseToAnchor.M31, baseToAnchor.M33, 43, odd.M31, odd.M33);
            Assert.False(mismatch.Verified);
            Assert.False(mismatch.Flipped);
            Assert.True(AngleDifference(mismatch.Heading, 20) < 1e-4);
            Assert.True(mismatch.Difference > AnchorHeading.Tolerance);

            // 0.5 度までの差は、合っているとみなします (360 度をまたいでも)。
            Matrix4x4 near = Matrix4x4.CreateRotationY((float)(20.3 * ToRadians));
            Assert.True(AnchorHeading.Check(40, baseToAnchor.M31, baseToAnchor.M33, 400, near.M31, near.M33).Verified);
        }

        // ---- 描画に使う向き ----------------------------------------------------------------

        [Fact]
        public void LegacyYawIsExactlyTheOldFormula()
        {
            // 今までの式は Settings.SunNorth (float) + azimuth (double) です。north・trim・anchorHeading は使いません。
            float[] norths = { 0f, 12.5f, -47.25f, 139.7f };
            double[] azimuths = { 0, 98.87654321, 180, 261.123456789, 359.999 };
            foreach (float legacyNorth in norths)
                foreach (double azimuth in azimuths)
                {
                    double old = legacyNorth + azimuth;
                    Assert.Equal(old, SunYaw.Compute(SunSource.Legacy, 77.7, 3.3, azimuth, 140.3, legacyNorth));
                    Assert.Equal(old, SunYaw.ComputeInBlock(SunSource.Legacy, 77.7, 3.3, azimuth, 151.0, legacyNorth));
                }
        }

        [Theory]
        [InlineData("Profile")]
        [InlineData("Inferred")]
        [InlineData("Ini")]
        public void RouteFrameYawWithNorthAtTheAnchorReproducesTheOldValue(string sourceName)
        {
            var source = (SunSource)Enum.Parse(typeof(SunSource), sourceName);
            // 真北が、地面に固定した座標系の +Z と同じ向きにあれば (ψ = θ_A)、今までの SunNorth = 0 と同じ太陽です。1 ビットも変わりません。
            foreach (double anchorHeading in new[] { 0.0, 140.3, -75.5, 1234.5 })
                foreach (double azimuth in new[] { 0.0, 98.87654321, 261.123456789 })
                {
                    double old = 0f + azimuth;
                    Assert.Equal(old, SunYaw.Compute(source, anchorHeading, 0, azimuth, anchorHeading, 0));
                    Assert.Equal(old, SunYaw.Compute(SunSource.Legacy, anchorHeading, 0, azimuth, anchorHeading, 0));
                }

            // 走り始めに座標系の向きが 0 (路線の初めの直線) のときの ini の値は、今までの式と同じです (測定道具の場合)。
            Assert.Equal(12.5f + 98.5, SunYaw.Compute(source, 12.5f, 0, 98.5, 0, 12.5f));
        }

        [Fact]
        public void RouteFrameYawDoesNotDependOnTheAnchor()
        {
            // 駅へジャンプして座標系を作り直しても (θ_A が変わっても)、太陽は地図の同じ向きにあります。
            const double north = 31.2, azimuth = 121.5, trim = 2.5;
            foreach (double anchorHeading in new[] { 0.0, 140.3, 275.0 })
            {
                double yaw = SunYaw.Compute(SunSource.Profile, north, trim, azimuth, anchorHeading, 99);
                // 座標系の中の向き + 座標系の向き = BVE の向き (路線の初めの直線から)。
                Assert.True(AngleDifference(yaw + anchorHeading, north + trim + azimuth) < 1e-9);
            }

            // 補正は、どの出どころにもそのまま足します。
            Assert.Equal(SunYaw.Compute(SunSource.Inferred, north, 0, azimuth, 10, 0) + 5, SunYaw.Compute(SunSource.Inferred, north, 5, azimuth, 10, 0), 12);
        }

        [Fact]
        public void TrackBearingForTheSceneReport()
        {
            // 線路の向きが BVE で 151.0 度、真北が 31.2 度なら、線路は真北から 119.8 度 (東南東) を向いています。
            Assert.Equal(119.8, SunYaw.BearingOf(151.0, 31.2, 0), 9);
            Assert.Equal("東南東", SunYaw.CompassName(119.8));
            Assert.Equal(350, SunYaw.BearingOf(10, 20, 0), 9);
            Assert.Equal(117.8, SunYaw.BearingOf(151.0, 31.2, 2), 9);

            Assert.Equal("北", SunYaw.CompassName(0));
            Assert.Equal("北", SunYaw.CompassName(355));
            Assert.Equal("北北東", SunYaw.CompassName(22.5));
            Assert.Equal("東", SunYaw.CompassName(90));
            Assert.Equal("南", SunYaw.CompassName(-180));
            Assert.Equal("西", SunYaw.CompassName(270));
            Assert.Equal("北北西", SunYaw.CompassName(337.5));
        }
    }
}
