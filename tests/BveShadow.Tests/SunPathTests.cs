using System;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Sun;

using Xunit;

namespace BveShadow.Tests
{
    public class SunPathTests
    {
        private const double ToRadians = Math.PI / 180;

        // 書き換える前の式 (acos で方位を求める形) です。東京のような場所で、新しい式が同じ値を返すことを確かめるのに使います。
        private static void OldCompute(double hours, double declinationDegrees, double latitudeDegrees,
            out double elevationDegrees, out double azimuthDegrees)
        {
            double declination = declinationDegrees * ToRadians;
            double latitude = latitudeDegrees * ToRadians;
            double hourAngle = (hours - 12) * 15 * ToRadians;

            double sinElevation = Math.Sin(latitude) * Math.Sin(declination)
                + Math.Cos(latitude) * Math.Cos(declination) * Math.Cos(hourAngle);
            sinElevation = Math.Max(-1, Math.Min(1, sinElevation));
            double elevation = Math.Asin(sinElevation);

            double cosAzimuth = Math.Cos(latitude) * Math.Cos(elevation);
            if (Math.Abs(cosAzimuth) < 1e-6)
            {
                elevationDegrees = elevation / ToRadians;
                azimuthDegrees = 180;
                return;
            }

            cosAzimuth = (Math.Sin(declination) - sinElevation * Math.Sin(latitude)) / cosAzimuth;
            cosAzimuth = Math.Max(-1, Math.Min(1, cosAzimuth));
            double azimuth = Math.Acos(cosAzimuth) / ToRadians;
            if (hourAngle > 0) azimuth = 360 - azimuth;

            elevationDegrees = elevation / ToRadians;
            azimuthDegrees = azimuth;
        }

        private static double AngleDifference(double a, double b) => Math.Abs(SunPath.Wrap180(a - b));

        [Theory]
        [InlineData(0.0)]
        [InlineData(23.44)]
        [InlineData(-23.44)]
        public void Atan2FormMatchesTheOldFormAtTokyo(double declination)
        {
            for (int h = -179; h <= 179; h++)
            {
                double hours = 12 + h / 15.0;
                OldCompute(hours, declination, 35.7, out double oldElevation, out double oldAzimuth);
                SunPath.Compute(hours, declination, 35.7, out double elevation, out double azimuth);

                // 高さは同じ式なので、1 ビットも変わりません。
                Assert.Equal(oldElevation, elevation);
                Assert.True(AngleDifference(oldAzimuth, azimuth) < 1e-6, $"時角 {h} 度: 前 {oldAzimuth:R} 度 / 今 {azimuth:R} 度");
                Assert.InRange(azimuth, 0, 360);
                Assert.True(azimuth < 360);
            }
        }

        [Fact]
        public void HoursPastMidnightGiveTheSameSun()
        {
            // 太陽の時刻が 24 時を超えても (時計 23:50 に経度の差を足した場合など)、次の日の同じ時刻と同じ向きです。
            SunPath.Compute(0.3, 23.44, 35.7, out double elevation, out double azimuth);
            SunPath.Compute(24.3, 23.44, 35.7, out double wrappedElevation, out double wrappedAzimuth);
            Assert.Equal(elevation, wrappedElevation, 9);
            Assert.True(AngleDifference(azimuth, wrappedAzimuth) < 1e-9);

            // 真夜中を少し過ぎた太陽は、北の少し東にあります (前の式では 24.3 時が午後の扱いになり、西へ裏返っていました)。
            Assert.InRange(wrappedAzimuth, 0.1, 30);

            SunPath.Compute(-0.5, 0, 35.7, out _, out double before);
            SunPath.Compute(23.5, 0, 35.7, out _, out double same);
            Assert.True(AngleDifference(before, same) < 1e-9);
        }

        [Fact]
        public void SouthernNoonSunIsInTheNorth()
        {
            // 南緯 35 度の夏 (赤緯 −23.44 度) の正午は、太陽が真北の高い所にあります。
            SunPath.Compute(12, -23.44, -35, out double elevation, out double azimuth);
            Assert.True(AngleDifference(azimuth, 0) < 1e-9, $"方位 {azimuth}");
            Assert.Equal(90 - (35 - 23.44), elevation, 6);

            // 朝は東、夕方は西なのは北半球と同じです。
            SunPath.Compute(8, -23.44, -35, out _, out double morning);
            SunPath.Compute(16, -23.44, -35, out _, out double evening);
            Assert.InRange(morning, 0, 180);
            Assert.InRange(evening, 180, 360);
        }

        [Fact]
        public void PolarDayAndPolarNight()
        {
            // 北緯 80 度の夏は、真夜中も太陽が沈みません (白夜)。真夜中の太陽は真北です。
            SunPath.Compute(0, 23.44, 80, out double midnightElevation, out double midnightAzimuth);
            Assert.Equal(23.44 - 10, midnightElevation, 6);
            Assert.True(AngleDifference(midnightAzimuth, 0) < 1e-6, $"方位 {midnightAzimuth}");

            // 冬は、正午も太陽が昇りません (極夜)。
            SunPath.Compute(12, -23.44, 80, out double noonElevation, out _);
            Assert.True(noonElevation < 0, $"高さ {noonElevation}");
            Assert.Equal(10 - 23.44, noonElevation, 6);
        }

        [Fact]
        public void AtThePoleTheAzimuthFollowsTheHourAngle()
        {
            // 北極では高さが赤緯と同じで、方位は時角 + 180 度 (その場所の子午線から測った向き) です。
            for (int h = -170; h <= 170; h += 17)
            {
                SunPath.Compute(12 + h / 15.0, 23.44, 90, out double elevation, out double azimuth);
                Assert.Equal(23.44, elevation, 6);
                Assert.True(AngleDifference(azimuth, h + 180) < 1e-6, $"時角 {h} 度: 方位 {azimuth}");
            }

            // 南極では −時角です。
            SunPath.Compute(12 + 30 / 15.0, -23.44, -90, out double southElevation, out double southAzimuth);
            Assert.Equal(23.44, southElevation, 6);
            Assert.True(AngleDifference(southAzimuth, -30) < 1e-6, $"方位 {southAzimuth}");
        }

        [Fact]
        public void ZenithSunHasNoNaN()
        {
            // 赤道の春分・秋分の正午は、太陽が真上に来ます。方位は決まりませんが、NaN にはなりません。
            SunPath.Compute(12, 0, 0, out double elevation, out double azimuth);
            Assert.Equal(90, elevation, 6);
            Assert.False(double.IsNaN(azimuth));
            Assert.InRange(azimuth, 0, 360);

            // その前後では、東から西へ移ります。
            SunPath.Compute(11.9, 0, 0, out _, out double before);
            SunPath.Compute(12.1, 0, 0, out _, out double after);
            Assert.Equal(90, before, 6);
            Assert.Equal(270, after, 6);

            // 北回帰線の夏の正午も同じです。
            SunPath.Compute(12, 23.44, 23.44, out double tropic, out double tropicAzimuth);
            Assert.Equal(90, tropic, 6);
            Assert.False(double.IsNaN(tropicAzimuth));
        }

        [Fact]
        public void EveryLatitudeAndHourIsFinite()
        {
            for (int latitude = -90; latitude <= 90; latitude += 5)
            {
                foreach (double declination in new[] { -23.44, 0, 23.44 })
                {
                    for (double hours = -6; hours <= 30; hours += 0.5)
                    {
                        SunPath.Compute(hours, declination, latitude, out double elevation, out double azimuth);
                        Assert.InRange(elevation, -90, 90);
                        Assert.True(azimuth >= 0 && azimuth < 360, $"緯度 {latitude}、{hours} 時: 方位 {azimuth}");
                    }
                }
            }
        }

        [Fact]
        public void SolarTimeAtTokyoIsUnchanged()
        {
            // 東京 (経度 139.7、基準 135) では、前の式 (時計 + (経度 − 基準) ÷ 15) と 1 ビットも変わりません。
            float longitude = 139.7f, meridian = 135f;
            foreach (double clock in new[] { 0.0, 7.2, 12.0, 15.0, 23.99 })
            {
                double old = clock + (longitude - meridian) / 15.0;
                Assert.Equal(old, SunPath.SolarHours(clock, longitude, meridian));
            }
        }

        [Theory]
        // フィジー (西経 179.9 度、UTC+12 = 基準の経度 180 度): 太陽は時計より 0.4 分早いだけです (前の式では 1 日ぶんずれていました)。
        [InlineData(-179.9, 180.0, 0.1 / 15)]
        // キリバスのライン諸島 (西経 157.4 度、UTC+14 = 基準 210 度): 時計より 30 分ほど遅れます。
        [InlineData(-157.4, 210.0, -7.4 / 15)]
        // トンガ (西経 175.2 度、UTC+13 = 基準 195 度)。
        [InlineData(-175.2, 195.0, -10.2 / 15)]
        // 日付変更線の西側 (東経 179.5 度、UTC−12 = 基準 −180 度)。
        [InlineData(179.5, -180.0, -0.5 / 15)]
        // ロンドン、ニューヨーク。
        [InlineData(-0.1, 0.0, -0.1 / 15)]
        [InlineData(-74.0, -75.0, 1.0 / 15)]
        public void SolarTimeWrapsAcrossTheAntimeridian(double longitude, double meridian, double offsetHours)
        {
            Assert.Equal(12 + offsetHours, SunPath.SolarHours(12, longitude, meridian), 9);
        }

        [Fact]
        public void Wrap180KeepsValuesInRange()
        {
            Assert.Equal(-180, SunPath.Wrap180(180));
            Assert.Equal(-180, SunPath.Wrap180(-180));
            Assert.Equal(179.5, SunPath.Wrap180(179.5));
            Assert.Equal(-170, SunPath.Wrap180(190), 9);
            Assert.Equal(170, SunPath.Wrap180(-190), 9);
            Assert.Equal(10, SunPath.Wrap180(730), 9);
            Assert.Equal(0.25, SunPath.Wrap180(0.25));
        }

        [Fact]
        public void MaterialAlphaUsesTheLocalSeasonAndTheWrappedLongitude()
        {
            // 北半球の設定では、前の呼び方と同じ値です。
            float tokyo = MaterialAlpha.SunSin(7.2, 23.44f, 35.7f, 139.7f, 135f);
            Assert.Equal(MaterialAlpha.SunSin(7.2 + (139.7f - 135f) / 15.0, 23.44f, 35.7f), tokyo);

            // 季節を選んでいなければ、春分・秋分の太陽です。
            Assert.Equal(MaterialAlpha.SunSin(12, 0, 35.7), MaterialAlpha.SunSin(12, double.NaN, 35.7, 135, 135));

            // 南半球の夏は、正午の太陽が高くなります (赤緯を逆にしないと、冬の低い太陽になります)。
            float sydneySummer = MaterialAlpha.SunSin(12, 23.44, -33.9, 150, 150);
            Assert.Equal(Math.Sin((90 - (33.9 - 23.44)) * ToRadians), sydneySummer, 5);

            // 時刻が分からなければ NaN (昼とみなす) のままです。
            Assert.True(float.IsNaN(MaterialAlpha.SunSin(double.NaN, 0, 35.7, 139.7, 135)));
        }

        [Fact]
        public void LatitudeSettingAcceptsThePoles()
        {
            Assert.Equal(-90f, ShadowSettings.Parse(new[] { "SunLatitude = -95" }, new System.Collections.Generic.List<string>()).SunLatitude);
            Assert.Equal(90f, ShadowSettings.Parse(new[] { "SunLatitude = 120" }, new System.Collections.Generic.List<string>()).SunLatitude);
            Assert.Equal(-33.9f, ShadowSettings.Parse(new[] { "SunLatitude = -33.9" }, new System.Collections.Generic.List<string>()).SunLatitude);
            Assert.Equal(78.2f, ShadowSettings.Parse(new[] { "SunLatitude = 78.2" }, new System.Collections.Generic.List<string>()).SunLatitude);
        }
    }

    public class SunSeasonMathTests
    {
        [Fact]
        public void SeasonNamesMeanTheLocalSeason()
        {
            // 北半球はそのまま、南半球は逆です。
            Assert.Equal(23.44, SunSeasonMath.Declination("summer", 35.7));
            Assert.Equal(-23.44, SunSeasonMath.Declination("winter", 35.7));
            Assert.Equal(-23.44, SunSeasonMath.Declination("summer", -33.9));
            Assert.Equal(23.44, SunSeasonMath.Declination("winter", -33.9));
            Assert.Equal(0, SunSeasonMath.Declination("spring", -33.9));
            Assert.Equal(0, SunSeasonMath.Declination("autumn", 35.7));
            Assert.Equal(23.44, SunSeasonMath.Declination(" Summer ", 35.7));
        }

        [Fact]
        public void EquatorUsesTheNorthernConvention()
        {
            Assert.Equal(23.44, SunSeasonMath.Declination("summer", 0));
            Assert.Equal(23.44, SunSeasonMath.Declination(23.44, 0.0));
            Assert.Equal(23.44, SunSeasonMath.Declination(23.44, -0.0));
            Assert.False(SunSeasonMath.IsSouthern(0));
            Assert.True(SunSeasonMath.IsSouthern(-0.001));
        }

        [Fact]
        public void NoSeasonStaysNaN()
        {
            Assert.True(double.IsNaN(SunSeasonMath.Declination("off", 35.7)));
            Assert.True(double.IsNaN(SunSeasonMath.Declination((string)null, -35.7)));
            Assert.True(double.IsNaN(SunSeasonMath.Declination(double.NaN, -35.7)));
            Assert.True(double.IsNaN(SunSeasonMath.Declination(float.NaN, 35.7)));
        }

        [Fact]
        public void SettingsValueIsMappedWithoutChangingNorthernSites()
        {
            // 設定の値 (float) を渡したとき、北半球では値がそのまま返ります (東京の絵が変わらないこと)。
            ShadowSettings settings = ShadowSettings.Parse(new[] { "SunSeason = summer" }, new System.Collections.Generic.List<string>());
            Assert.Equal((double)settings.SunDeclination, SunSeasonMath.Declination(settings.SunDeclination, settings.SunLatitude));

            ShadowSettings south = ShadowSettings.Parse(new[] { "SunSeason = summer", "SunLatitude = -33.9" }, new System.Collections.Generic.List<string>());
            Assert.Equal(-(double)south.SunDeclination, SunSeasonMath.Declination(south.SunDeclination, south.SunLatitude));
        }
    }
}
