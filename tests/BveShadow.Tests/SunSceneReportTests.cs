using System;
using System.Globalization;
using System.Text;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Sun;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>調査データ (scene.txt) の「[太陽の向き]」(設計 8) と、記録が取れなかったときの推定の文の試験です。</summary>
    public class SunSceneReportTests
    {
        private const double ToRadians = Math.PI / 180;
        private const string MapPath = @"C:\Routes\test\map.txt";
        private static readonly SunIniValues Ini = new SunIniValues(12.5, 35.7, 139.7, 135);

        private static TrackGeometry StraightTrack() => TrackGeometry.Build(new double[0], new double[0]);

        private static string N(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        private static string[] Lines(string text) => text.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);

        private static SunSceneValues Values(double location, double trainHeading, double anchorHeading)
            => new SunSceneValues
            {
                TrainLocation = location,
                TrainHeading = trainHeading,
                AnchorHeading = anchorHeading,
                AnchorEpoch = 7,
                AnchorCheck = new AnchorHeadingResult { Heading = anchorHeading, Verified = true, Difference = 0.012 },
                ClockHours = double.NaN,
                SeasonDeclination = double.NaN,
                SeasonName = "off",
                DrawnInRouteFrame = true,
                NorthInUse = double.NaN,
            };

        // まっすぐな線路 (BVE の向き 0 度) が、真北から 330 度の向きへ 10 km 延びている世界の Sun{} です。真北は BVE の向きで 30 度です。
        private static SunSite ProfileSite(double lat0, double lon0, string extra = "")
        {
            const double R = SunResolver.EarthRadius;
            double north = 10000 * Math.Cos(330 * ToRadians), east = 10000 * Math.Sin(330 * ToRadians);
            double lat1 = lat0 + north / R / ToRadians;
            double lon1 = lon0 + east / (R * Math.Cos((lat0 + lat1) / 2 * ToRadians)) / ToRadians;
            string body = "PluginHeader{ BveShadowVersion = 1.00; PluginType = User; }\nSun{\n"
                + "    Point = 0, " + N(lat0) + ", " + N(lon0) + ";\n"
                + "    Point = 10000, " + N(lat1) + ", " + N(lon1) + ";\n" + extra + "}\n";
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = ProfileCompiler.Load(Encoding.UTF8.GetBytes(body), "BveShadow.user.txt", ProfileLayer.L4User, diag);
            Assert.NotNull(file);
            SunSite site = SunResolver.Resolve(new[] { file }, StraightTrack(), null, MapPath, Ini, diag);
            Assert.Empty(diag.Messages);
            return site;
        }

        [Fact]
        public void ProfileSiteShowsTheTrackBearing()
        {
            SunSite site = ProfileSite(35.0, 139.0, "    TimeZone = 9;\n");
            Assert.Equal(SunSource.Profile, site.Source);

            SunSceneValues v = Values(5000, 0, 140.3);
            v.ClockHours = 7.2;
            v.SeasonDeclination = -23.44;
            v.SeasonName = "winter";
            string[] lines = Lines(SunSceneReport.Build(site, in v));

            Assert.Equal("[太陽の向き]", lines[0]);
            Assert.Equal("出どころ: 路線の指定 (BveShadow.user.txt 2 行目、点 2 つ、Fit = Ends)", lines[1]);
            Assert.Equal("真北の BVE の向き: 30.0 度、補正 SunNorthTrim 0 度", lines[2]);
            Assert.StartsWith("場所: 北緯 35.03", lines[3]);
            Assert.EndsWith("、UTC+9 (書いた値)", lines[3]);
            Assert.Contains("、東経 138.97", lines[3]);
            // 線路は BVE の向きで 0 度、真北は 30 度にあるので、線路は真北から 330 度 (北北西) を向いています。
            Assert.Equal("自列車: 距離程 5000.0 m、線路の向き BVE 0.0 度 = 真北から 330.0 度 (北北西)", lines[4]);
            Assert.Equal("地面に固定した座標系: BVE の向き 140.3 度 (epoch 7、確かめ 0.01 度)", lines[5]);
            Assert.StartsWith("太陽 (この場所で求めた値): 時計 7:12、太陽の時刻 7:28、赤緯 -23.44 (winter、北半球)、方位 ", lines[6]);
            Assert.EndsWith(" 度", lines[6]);
            Assert.StartsWith("点: 0 m 35.0000/139.0000 ずれ 0 m | 10000 m 35.0779/138.94", lines[7]);
            Assert.Equal("北の決め方: 北は両端の点『0 m』〜『10000 m』(Fit = Ends) で決めました (地図で 10.0 km、マップで 10.0 km)。", lines[8]);
            Assert.Equal("区間の向きの差 (最大 0.0 度): 0 m〜10000 m 0.0 度", lines[9]);
            Assert.Equal(10, lines.Length);

            // 太陽の行の数は、同じ場所で求めた太陽と同じです。
            SunPath.Compute(site.SolarHoursAt(7.2, 5000), -23.44, site.LatitudeAt(5000), out double elevation, out double azimuth);
            Assert.Contains("方位 " + azimuth.ToString("0.0", CultureInfo.InvariantCulture) + " 度、高さ "
                + elevation.ToString("0.0", CultureInfo.InvariantCulture) + " 度", lines[6]);
        }

        [Fact]
        public void FitThatFellBackToGlobalIsShownAsGlobal()
        {
            // 点が 2 つでは区間が 1 つしか無いので、Fit = Local は Global になります。出どころの行と北の決め方の行は、同じ Global を書きます。
            SunSite site = ProfileSite(35.0, 139.0, "    Fit = Local;\n");
            Assert.Equal(SunNorthBasis.Global, site.Basis);
            string[] lines = Lines(SunSceneReport.Build(site, Values(5000, 0, 140.3)));
            Assert.Equal("出どころ: 路線の指定 (BveShadow.user.txt 2 行目、点 2 つ、Fit = Global (書いたのは Local))", lines[1]);
            Assert.Equal("北の決め方: 北はすべての点 (Fit = Global) で決めました (いちばん遠い『0 m』〜『10000 m』が地図で 10.0 km、マップで 10.0 km)。"
                + "Fit = Local の区間が 1 つだけなので、Global にしました。", lines[lines.Length - 2]);

            // 戻していなければ、書いた Fit だけです。
            SunSite global = ProfileSite(35.0, 139.0, "    Fit = Global;\n");
            string[] globalLines = Lines(SunSceneReport.Build(global, Values(5000, 0, 140.3)));
            Assert.Equal("出どころ: 路線の指定 (BveShadow.user.txt 2 行目、点 2 つ、Fit = Global)", globalLines[1]);
            Assert.EndsWith("km)。", globalLines[globalLines.Length - 2]);
        }

        [Fact]
        public void LineAndSectionOffsetsAreWritten()
        {
            SunSite site = ProfileSite(35.0, 139.0, "    Line = 0, 10000;\n");
            string[] lines = Lines(SunSceneReport.Build(site, Values(5000, 0, 140.3)));
            Assert.Equal("出どころ: 路線の指定 (BveShadow.user.txt 2 行目、点 2 つ、Line 5 行目)", lines[1]);
            Assert.Equal("北の決め方: 北は Line『0 m』〜『10000 m』(5 行目) で決めました (地図で 10.0 km、マップで 10.0 km)。", lines[lines.Length - 2]);
            Assert.Equal("区間の向きの差 (最大 0.0 度): 0 m〜10000 m 0.0 度", lines[lines.Length - 1]);

            // 区間の向きの差は、決めた北からの差を符号付きで書きます。ログの 1 行 (Describe) にも、点のずれと一緒に入ります。
            site.Sections = new[]
            {
                new SunSiteSection { From = "高砂", To = "押上", Offset = -42.44 },
                new SunSiteSection { From = "押上", To = "泉岳寺", Offset = 3.06 },
                new SunSiteSection { From = "泉岳寺", To = "品川", Offset = 0.02 },
            };
            Assert.Equal(42.44, site.MaxSectionOffset, 9);
            Assert.Equal("高砂〜押上 -42.4 度 | 押上〜泉岳寺 +3.1 度 | 泉岳寺〜品川 0.0 度", site.SectionList(" | "));
            lines = Lines(SunSceneReport.Build(site, Values(5000, 0, 140.3)));
            Assert.Equal("区間の向きの差 (最大 42.4 度): 高砂〜押上 -42.4 度 | 押上〜泉岳寺 +3.1 度 | 泉岳寺〜品川 0.0 度", lines[lines.Length - 1]);
            Assert.Contains("北は Line『0 m』〜『10000 m』(5 行目) で決めました (地図で 10.0 km、マップで 10.0 km)。点のずれ: 0 m 0 m、10000 m 0 m。"
                + "区間の向きの差: 高砂〜押上 -42.4 度、押上〜泉岳寺 +3.1 度、泉岳寺〜品川 0.0 度。", site.Describe());
        }

        [Fact]
        public void TrimMovesTheBearingAndIsWritten()
        {
            SunSite site = ProfileSite(35.0, 139.0);
            SunSceneValues v = Values(5000, 0, 140.3);
            v.Trim = 2.5;
            string[] lines = Lines(SunSceneReport.Build(site, in v));
            Assert.Equal("真北の BVE の向き: 30.0 度、補正 SunNorthTrim 2.5 度", lines[2]);
            // 補正を足した北 (32.5 度) から測るので、線路は真北から 327.5 度です。
            Assert.Equal("自列車: 距離程 5000.0 m、線路の向き BVE 0.0 度 = 真北から 327.5 度 (北北西)", lines[4]);
        }

        [Fact]
        public void NorthStillBeingFollowedIsWritten()
        {
            // 3 点で Fit = Local のときは、北が距離程で変わります。描画が追い付いていないあいだは、描画に使っている向きも書きます。
            var site = new SunSite();
            site.SetProfileNorth(SunNorthMethod.Points, 31.0, new[] { 0.0, 10000.0 }, new[] { 30.0, 33.0 });
            SunSceneValues v = Values(5000, 0, 140.3);
            v.NorthInUse = 30.9;
            string[] lines = Lines(SunSceneReport.Build(site, in v));
            Assert.Equal("真北の BVE の向き: 31.5 度 (この距離程)、描画に使っている向き 30.9 度 (ゆっくり追っています)、補正 SunNorthTrim 0 度", lines[2]);
            // 追い付いていれば書きません。
            v.NorthInUse = 31.5;
            lines = Lines(SunSceneReport.Build(site, in v));
            Assert.Equal("真北の BVE の向き: 31.5 度 (この距離程)、補正 SunNorthTrim 0 度", lines[2]);
        }

        [Fact]
        public void LegacyModeAndFramesDrawnTheOldWayAreWritten()
        {
            // SunNorthMode = legacy のときは、北の向きを書きません。
            SunSite site = SunResolver.Resolve(null, StraightTrack(), null, MapPath, Ini, null);
            site.SetFallbackNorth(SunSource.Legacy, Ini.North, null);
            SunSceneValues v = Values(100, 10, 20);
            v.LegacyMode = true;
            v.DrawnInRouteFrame = false;
            string[] lines = Lines(SunSceneReport.Build(site, in v));
            Assert.Equal("出どころ: 従来 (SunNorthMode = legacy なので、走り始めの線路の向きから測ります)", lines[1]);
            Assert.Equal("真北の BVE の向き: 決めていません (今までどおり、走り始めの線路の向きから測ります)", lines[2]);
            Assert.Equal("自列車: 距離程 100.0 m、線路の向き BVE 10.0 度", lines[4]);

            // 北の向きは決まっているのに、座標系の向きが分からず今までの式で描いたフレームは、そのことを書きます。
            site = SunResolver.Resolve(null, StraightTrack(), null, MapPath, Ini, null);
            v = Values(100, 10, double.NaN);
            v.DrawnInRouteFrame = false;
            lines = Lines(SunSceneReport.Build(site, in v));
            Assert.Equal(SunSceneReport.DrawnLegacy, lines[2]);
            Assert.Equal("真北の BVE の向き: 12.5 度、補正 SunNorthTrim 0 度", lines[3]);
        }

        [Fact]
        public void SouthernSiteIsWrittenAsSouthAndWest()
        {
            SunSite site = ProfileSite(-33.9, -70.6);
            SunSceneValues v = Values(0, 0, 0);
            v.ClockHours = 12;
            v.SeasonDeclination = 23.44;
            v.SeasonName = "summer";
            string[] lines = Lines(SunSceneReport.Build(site, in v));
            Assert.StartsWith("場所: 南緯 33.9000、西経 70.6000、UTC-5 (経度から推定)", lines[3]);
            // 南半球の夏は、赤緯が −23.44 度です。
            Assert.Contains("赤緯 -23.44 (summer、南半球)", lines[6]);
        }

        [Fact]
        public void IniSiteWaitingForTheInference()
        {
            SunSite site = SunResolver.Resolve(null, StraightTrack(), null, MapPath, Ini, null);
            Assert.Equal(SunSource.Ini, site.Source);

            SunSceneValues v = Values(double.NaN, double.NaN, double.NaN);
            v.InferencePending = true;
            string[] lines = Lines(SunSceneReport.Build(site, in v));
            Assert.Equal("出どころ: ini (BveShadow.ini の SunNorth 12.5 度)。路線の光からの推定は、地上を走り始めてから決めます", lines[1]);
            Assert.Equal("真北の BVE の向き: 12.5 度、補正 SunNorthTrim 0 度", lines[2]);
            Assert.Equal("場所: 北緯 35.7000、東経 139.7000、UTC+9 (BveShadow.ini)", lines[3]);
            Assert.Equal("自列車: 距離程 (分かりません)、線路の向き (分かりません)", lines[4]);
            Assert.Equal("地面に固定した座標系: 向きが分かりません", lines[5]);
            Assert.Equal("太陽: 季節を選んでいないので、求めていません (路線の光のままです)。", lines[6]);
            Assert.Equal(7, lines.Length);
        }

        [Fact]
        public void InferredSiteShowsTheSnapshotAndTheMessage()
        {
            SunSite site = SunResolver.Resolve(null, StraightTrack(), null, MapPath, Ini, null);
            // 冬の 9 時 30 分の太陽の向きから当たる光です。真北が BVE の向きで 33.7 度の世界にします。
            SunPath.Compute(SunPath.SolarHours(9.5, 139.7, 135), -23.44, 35.7, out double elevation, out double azimuth);
            double h = elevation * ToRadians, yaw = (33.7 + azimuth - 20) * ToRadians;
            var snapshot = new SunInferenceSnapshot(false, false, -Math.Cos(h) * Math.Sin(yaw), -Math.Sin(h), -Math.Cos(h) * Math.Cos(yaw), 20, 9.5, 13020);
            SunInferenceResult result = SunInference.Infer(snapshot, 35.7, 139.7, 9, -23.44, Ini.North);
            Assert.True(result.Ok);
            Assert.Equal(33.7, result.North, 6);
            site.SetFallbackNorth(SunSource.Inferred, result.North, result.Message);

            SunSceneValues v = Values(13500, 45, 20);
            v.Snapshot = snapshot;
            v.InferenceMessage = result.Message;
            v.AnchorCheck = new AnchorHeadingResult { Heading = 20, Verified = false, Difference = 3.2 };
            string[] lines = Lines(SunSceneReport.Build(site, in v));
            Assert.Equal("出どころ: 推定 (路線の光、9:30、距離程 13020 m)", lines[1]);
            Assert.Equal("真北の BVE の向き: 33.7 度、補正 SunNorthTrim 0 度", lines[2]);
            Assert.Equal("自列車: 距離程 13500.0 m、線路の向き BVE 45.0 度 = 真北から 11.3 度 (北北東)", lines[4]);
            Assert.Equal("地面に固定した座標系: BVE の向き 20.0 度 (epoch 7、遠くのブロックとの差 3.20 度で確かめられていません)", lines[5]);
            Assert.Equal("推定: " + result.Message, lines[7]);

            // 高さが大きく違うときの文も、続けて書きます。
            v.InferenceNote = "路線の光の高さ (60 度) と始まりの時刻の太陽の高さ (9 度) が大きく違います。推定した北は当てにならないかもしれません。";
            lines = Lines(SunSceneReport.Build(site, in v));
            Assert.Equal("推定: " + v.InferenceNote, lines[8]);
        }

        [Fact]
        public void LegacySiteHasNoNorth()
        {
            // 線路の形を読めなかったときです。
            SunSite site = SunResolver.Resolve(null, null, null, MapPath, Ini, null);
            Assert.Equal(SunSource.Legacy, site.Source);
            SunSceneValues v = Values(100, double.NaN, double.NaN);
            string[] lines = Lines(SunSceneReport.Build(site, in v));
            Assert.Equal("出どころ: 従来 (線路の形を読めなかったので、走り始めの線路の向きから測ります)", lines[1]);
            Assert.Equal("真北の BVE の向き: 決めていません (今までどおり、走り始めの線路の向きから測ります)", lines[2]);
            Assert.Equal("自列車: 距離程 100.0 m、線路の向き (分かりません)", lines[4]);
        }

        [Fact]
        public void FlippedSignIsShown()
        {
            SunSite site = SunResolver.Resolve(null, StraightTrack(), null, MapPath, Ini, null);
            SunSceneValues v = Values(0, 0, 350);
            v.AnchorCheck = new AnchorHeadingResult { Heading = 350, Verified = true, Flipped = true, Difference = 0.2 };
            string[] lines = Lines(SunSceneReport.Build(site, in v));
            Assert.Equal("地面に固定した座標系: BVE の向き 350.0 度 (epoch 7、確かめ 0.20 度、線路の向きの符号が逆だったので、線路の形を反転して求めています)", lines[5]);
        }

        [Fact]
        public void NoSiteStillWritesTheSection()
        {
            SunSceneValues v = Values(0, 0, 0);
            string[] lines = Lines(SunSceneReport.Build(null, in v));
            Assert.Equal(new[] { "[太陽の向き]", "太陽の向きの値がありません (シナリオを読み込んだときに決められませんでした)。" }, lines);
        }

        [Fact]
        public void NotCapturedMessages()
        {
            SunInferenceResult late = SunInference.NotCaptured(false, 12.5);
            Assert.False(late.Ok);
            Assert.Equal(SunInferenceReason.NoSnapshot, late.Reason);
            Assert.Equal(12.5, late.North);
            Assert.Equal("太陽の北: 地上を走らないうちに推定をあきらめました。BveShadow.ini の SunNorth (12.5 度) を使います。", late.Message);
            // 記録を渡さずに Infer を呼んだときと同じ文です。
            Assert.Equal(SunInference.Infer(default(SunInferenceSnapshot), 35.7, 139.7, 9, 0, 12.5).Message, late.Message);

            SunInferenceResult jumped = SunInference.NotCaptured(true, 0);
            Assert.False(jumped.Ok);
            Assert.Equal(SunInferenceReason.Jumped, jumped.Reason);
            Assert.Equal("太陽の北: 地上を走り始める前にジャンプしたので、推定できません。BveShadow.ini の SunNorth (0 度) を使います。", jumped.Message);
        }

        [Fact]
        public void AnchorHeadingPerFrameWorkDoesNotAllocate()
        {
            // 本体が毎フレーム (向きを作り直すフレームを含めて) 行う計算です: ブロックの向き、座標系の向きの確かめ、自列車の所の線路の向き。
            TrackGeometry track = TrackGeometry.Build(new[] { 0.0, 3000, 6000, 12000, 16000 }, new[] { 0.0, 1.0 / 2000, 0, -1.0 / 3000, 0 });
            AnchorHeading.Check(track.HeadingDegreesAt(25), 0, 1, track.HeadingDegreesAt(1000), 0.1, 0.9);

            long before = GC.GetAllocatedBytesForCurrentThread();
            double sum = 0;
            for (int i = 0; i < 20000; i++)
            {
                int block = i % 700;
                AnchorHeadingResult result = AnchorHeading.Check(track.HeadingDegreesAt(25.0 * block), 0.2, 0.9,
                    track.HeadingDegreesAt(25.0 * (block + 60)), Math.Sin(i * 1e-3), Math.Cos(i * 1e-3));
                sum += result.Heading + result.Difference + track.HeadingDegreesAt(i * 0.9);
            }
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.False(double.IsNaN(sum));
            Assert.Equal(0, after - before);
        }

        [Fact]
        public void ClockText()
        {
            Assert.Equal("6:42", SunSceneReport.Clock(6.7));
            Assert.Equal("0:00", SunSceneReport.Clock(23.9999));
            Assert.Equal("23:30", SunSceneReport.Clock(-0.5));
        }
    }
}
