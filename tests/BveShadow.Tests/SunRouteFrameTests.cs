using System;
using System.Collections.Generic;
using System.Linq;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Sun;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 太陽の向きを路線の初めの直線から測る切り替え (設計 7) の試験です。北の向きの決め方 (SunNorthMode) と補正 (SunNorthTrim)、
    /// 描画側が使う向きの決め方 (SunYaw)、距離程に沿った北の向きの変わり方、一時停止の画面の「北の向きの補正」です。
    /// </summary>
    public class SunRouteFrameTests
    {
        private const string MapPath = @"C:\Routes\test\map.txt";
        private static readonly SunIniValues Ini = new SunIniValues(12.5, 35.7, 139.7, 135);

        private static TrackGeometry StraightTrack() => TrackGeometry.Build(new double[0], new double[0]);

        private static SunSite IniSite() => SunResolver.Resolve(null, StraightTrack(), null, MapPath, Ini, null);

        private static double AngleDifference(double a, double b) => Math.Abs(SunPath.Wrap180(a - b));

        // ---- 設定 ---------------------------------------------------------------------------

        [Fact]
        public void SunNorthModeAndTrimAreParsedAndClamped()
        {
            Assert.Equal("auto", ShadowSettings.Default.SunNorthMode);
            Assert.Equal(0f, ShadowSettings.Default.SunNorthTrim);

            foreach (string mode in new[] { "auto", "noinfer", "ini", "legacy" })
            {
                var warnings = new List<string>();
                ShadowSettings settings = ShadowSettings.Parse(new[] { "SunNorthMode = " + mode.ToUpperInvariant(), "SunNorthTrim = -12.5" }, warnings);
                Assert.Empty(warnings);
                Assert.Equal(mode, settings.SunNorthMode);
                Assert.Equal(-12.5f, settings.SunNorthTrim);
            }

            // 分からない決め方は知らせて、既定 (auto) のままにします。
            var bad = new List<string>();
            ShadowSettings unknown = ShadowSettings.Parse(new[] { "SunNorthMode = north" }, bad);
            Assert.Equal("auto", unknown.SunNorthMode);
            Assert.Single(bad);
            Assert.Contains("auto、noinfer、ini、legacy", bad[0]);

            Assert.Equal(180f, ShadowSettings.Parse(new[] { "SunNorthTrim = 400" }, null).SunNorthTrim);
            Assert.Equal(-180f, ShadowSettings.Parse(new[] { "SunNorthTrim = -181" }, null).SunNorthTrim);

            // 写した設定にも入ります (運転中の切り替えは CopyFrom で当てます)。
            ShadowSettings target = ShadowSettings.Parse(new string[0], null);
            target.CopyFrom(ShadowSettings.Parse(new[] { "SunNorthMode = legacy", "SunNorthTrim = 7" }, null));
            Assert.Equal(ShadowSettings.SunNorthLegacy, target.SunNorthMode);
            Assert.Equal(7f, target.SunNorthTrim);
        }

        [Fact]
        public void NewKeysAreUserKeysOfTheWeatherKind()
        {
            foreach (string key in new[] { "SunNorthMode", "SunNorthTrim" })
            {
                Assert.True(IniKeyCatalog.TryGet(key, out IniKeyInfo info), key);
                Assert.Equal(IniKeyKind.Weather, info.Kind);
            }
        }

        // ---- 描画に使う向き -----------------------------------------------------------------

        [Fact]
        public void LegacyModeGivesExactlyTheOldYaw()
        {
            // SunNorthMode = legacy では、場所の値があっても、座標系の向きが分かっていても、今までの式 (SunNorth + 方位、LightYaw そのまま) です。
            SunSite site = IniSite();
            site.SetFallbackNorth(SunSource.Inferred, 77.7, "x");
            foreach (float legacyNorth in new[] { 0f, 12.5f, -47.25f })
                foreach (double azimuth in new[] { 0.0, 98.87654321, 261.123456789 })
                    foreach (double heading in new[] { 0.0, 140.3, double.NaN })
                    {
                        bool routeFrame = SunYaw.UsesRouteFrame(true, site, heading);
                        Assert.False(routeFrame);
                        Assert.Equal(legacyNorth + azimuth, SunYaw.SeasonYaw(routeFrame, site, 1000, 3.3, azimuth, heading, legacyNorth));
                        Assert.Equal(215.0, SunYaw.OverrideYaw(routeFrame, 215f, heading));
                    }
        }

        [Fact]
        public void TheOldFormulaIsUsedWhenTheRouteFrameIsUnknown()
        {
            SunSite site = IniSite();
            // 場所の値が無い (BVE の外で動かすときなど)。
            Assert.False(SunYaw.UsesRouteFrame(false, null, 0));
            // 座標系の向きが分からない (線路の形は読めたが、ブロックを追えなかったフレーム)。
            Assert.False(SunYaw.UsesRouteFrame(false, site, double.NaN));
            // 線路の形を読めなかったシナリオです (出どころが「従来」)。
            SunSite unread = SunResolver.Resolve(null, null, null, MapPath, Ini, null);
            Assert.Equal(SunSource.Legacy, unread.Source);
            Assert.False(SunYaw.UsesRouteFrame(false, unread, 0));
            Assert.Equal(12.5f + 98.5, SunYaw.SeasonYaw(false, unread, 0, 9, 98.5, 0, 12.5f));

            Assert.True(SunYaw.UsesRouteFrame(false, site, 0));
            Assert.True(SunYaw.UsesRouteFrame(false, site, 140.3));
        }

        [Fact]
        public void IniNorthInTheRouteFrameEqualsTheOldValueWhenTheAnchorPointsAlongTheFirstStraight()
        {
            // 測定道具と、路線の初めの直線の上で始まるシナリオの場合です。座標系の向きが 0 なら、ini の SunNorth は今までと同じ太陽になります。
            SunSite site = IniSite();
            Assert.Equal(SunSource.Ini, site.Source);
            foreach (double azimuth in new[] { 0.0, 98.87654321, 261.123456789 })
                Assert.Equal(12.5f + azimuth, SunYaw.SeasonYaw(true, site, 0, 0, azimuth, 0, 12.5f));
            Assert.Equal(215.0, SunYaw.OverrideYaw(true, 215f, 0));
        }

        [Fact]
        public void AutoFallsBackToIniNorthInTheRouteFrameWhenTheInferenceFails()
        {
            // 路線の光が BVE の既定の向きのままなので、推定できません (設計 6)。北は ini の SunNorth で、路線の初めの直線から測ります。
            SunSite site = IniSite();
            var snapshot = new SunInferenceSnapshot(false, true, 0, -1, 0, 140.3, 9.5, 1000);
            SunInferenceResult result = SunInference.Infer(snapshot, 35.7, 139.7, 9, -23.44, Ini.North);
            Assert.False(result.Ok);
            Assert.Equal(12.5, result.North);
            Assert.Equal(SunSource.Ini, site.Source);

            const double azimuth = 121.5, anchorHeading = 140.3;
            double yaw = SunYaw.SeasonYaw(SunYaw.UsesRouteFrame(false, site, anchorHeading), site, 1000, 0, azimuth, anchorHeading, 12.5f);
            // 座標系の中の向き + 座標系の向き = 路線の初めの直線から測った向き = SunNorth + 方位。
            Assert.True(AngleDifference(yaw + anchorHeading, 12.5 + azimuth) < 1e-9);
            // 駅へ跳んで座標系が別の向きになっても、同じ向きです (今までの式では anchorHeading のぶん回っていました)。
            double jumped = SunYaw.SeasonYaw(true, site, 9000, 0, azimuth, 275, 12.5f);
            Assert.True(AngleDifference(jumped + 275, 12.5 + azimuth) < 1e-9);

            // 推定できたときは、その北です。あとで推定できなくなったら (季節を変えて日の出前になったなど)、ini の値に戻せます。
            site.SetFallbackNorth(SunSource.Inferred, 33.7, "m");
            Assert.Equal(SunSource.Inferred, site.Source);
            Assert.True(AngleDifference(SunYaw.SeasonYaw(true, site, 0, 2, azimuth, 0, 12.5f), 33.7 + 2 + azimuth) < 1e-9);
            site.SetFallbackNorth(SunSource.Ini, Ini.North, null);
            Assert.Equal(SunSource.Ini, site.Source);
            Assert.Equal(12.5, site.NorthAt(0));
        }

        [Fact]
        public void LightYawIsMeasuredFromTheFirstStraight()
        {
            // LightOverride と直射光の無い路線の LightYaw は、座標系の向きを引いて使います。座標系を作り直しても、地図の同じ向きです。
            foreach (double anchorHeading in new[] { 0.0, 140.3, 275.0 })
                Assert.True(AngleDifference(SunYaw.OverrideYaw(true, 215f, anchorHeading) + anchorHeading, 215) < 1e-9);
            Assert.Equal(215.0, SunYaw.OverrideYaw(false, 215f, 140.3));
        }

        // ---- 距離程に沿った北の向き ---------------------------------------------------------

        [Fact]
        public void NorthChangesAlongTheRouteNoFasterThanTheKnotSlopes()
        {
            // Fit = Local の節です。区間ごとの向きを折れ線でつなぐので、1 m あたりの変わり方は、節の間の傾きのいちばん大きいものを超えません。
            double[] knots = { 2000, 7000, 15000, 30000 };
            double[] values = { 30.0, 31.5, 29.0, 33.0 };
            var site = new SunSite();
            site.SetProfileNorth(SunNorthMethod.Points, 31.0, knots, values);
            Assert.True(site.NorthVaries);

            double maxSlope = 0;
            for (int i = 1; i < knots.Length; i++)
                maxSlope = Math.Max(maxSlope, Math.Abs(values[i] - values[i - 1]) / (knots[i] - knots[i - 1]));

            double worst = 0, worstYaw = 0;
            double previous = site.NorthAt(-500), previousYaw = SunYaw.SeasonYaw(true, site, -500, 1.5, 120, 40, 0);
            for (double location = -499; location <= 32000; location += 1)
            {
                double north = site.NorthAt(location);
                double yaw = SunYaw.SeasonYaw(true, site, location, 1.5, 120, 40, 0);
                worst = Math.Max(worst, Math.Abs(north - previous));
                worstYaw = Math.Max(worstYaw, Math.Abs(yaw - previousYaw));
                previous = north;
                previousYaw = yaw;
            }
            Assert.True(worst <= maxSlope * 1 + 1e-9, $"{worst} > {maxSlope}");
            Assert.True(worstYaw <= maxSlope * 1 + 1e-9, $"{worstYaw} > {maxSlope}");
            // 端の外は端の値のままです (向きが跳びません)。
            Assert.Equal(30.0, site.NorthAt(-500));
            Assert.Equal(30.0, site.NorthAt(double.NaN));
            Assert.Equal(33.0, site.NorthAt(1e9));
            // 25 m/s で走ると、いちばん急な区間でも 1 秒に 0.01 度も動きません (時刻で動く太陽と同じくらいの速さです)。
            Assert.True(maxSlope * 25 < 0.01);
        }

        [Fact]
        public void NorthIsFollowedNoFasterThanTheLimit()
        {
            // まだ追っていないときは、その場の値です。
            Assert.Equal(31.5, SunYaw.Follow(double.NaN, 31.5, 0.001));
            // 1 フレームに動くのは上限までで、届く所まで来たら求めた値そのものになります。
            Assert.Equal(30.001, SunYaw.Follow(30, 31.5, 0.001), 12);
            Assert.Equal(29.999, SunYaw.Follow(30, 28, 0.001), 12);
            Assert.Equal(30.0004, SunYaw.Follow(30, 30.0004, 0.001));
            // 一時停止 (フレームの長さ 0) では動きません。
            Assert.Equal(30, SunYaw.Follow(30, 31.5, 0));

            // 10 km で 3 度変わる区間を 25 m/s で走ると、求めた北は 1 秒に 0.0075 度動きます。描画が追う速さは上限 (1 秒に 0.002 度) までです。
            const double dt = 1.0 / 60;
            double followed = 30, worstStep = 0;
            for (int frame = 1; frame <= 60 * 60; frame++)
            {
                double target = 30 + 3.0 / 10000 * 25 * frame * dt;
                double next = SunYaw.Follow(followed, target, SunYaw.NorthFollowRate * dt);
                worstStep = Math.Max(worstStep, Math.Abs(next - followed));
                followed = next;
            }
            Assert.True(worstStep <= SunYaw.NorthFollowRate * dt + 1e-12);
            Assert.Equal(30 + SunYaw.NorthFollowRate * 60, followed, 9);
            // 太陽そのものが空を動く速さ (1 時間に 15 度) の半分より遅い上限です。
            Assert.True(SunYaw.NorthFollowRate <= 15.0 / 3600 / 2);

            // 10 km で 0.8 度までの変化には、25 m/s で遅れずに付いていきます。
            followed = 30;
            for (int frame = 1; frame <= 600; frame++)
            {
                double target = 30 + 0.75 / 10000 * 25 * frame * dt;
                followed = SunYaw.Follow(followed, target, SunYaw.NorthFollowRate * dt);
                Assert.Equal(target, followed);
            }

            // 北を先に求めて渡す形は、場所の値から読む形と同じ向きです。
            var site = new SunSite();
            site.SetProfileNorth(SunNorthMethod.Points, 31.0, new[] { 0.0, 10000.0 }, new[] { 30.0, 33.0 });
            Assert.Equal(SunYaw.SeasonYaw(true, site, 5000, 1.5, 120, 40, 7),
                SunYaw.SeasonYaw(true, site.Source, site.NorthAt(5000), 1.5, 120, 40, 7));
            Assert.Equal(7 + 120.0, SunYaw.SeasonYaw(false, site.Source, site.NorthAt(5000), 1.5, 120, 40, 7));
        }

        [Fact]
        public void PerFrameSunValuesDoNotAllocate()
        {
            double[] knots = { 0, 10000, 20000 };
            var site = new SunSite { UtcOffsetHours = 9 };
            site.SetProfileNorth(SunNorthMethod.Points, 31.0, knots, new[] { 30.0, 31.5, 29.0 });
            site.SetSite(knots, new[] { 35.6, 35.65, 35.7 }, new[] { 139.7, 139.75, 139.8 });

            double sum = 0;
            for (int i = 0; i < 100; i++) sum += FrameYaw(site, i * 13.0);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++) sum += FrameYaw(site, i * 2.5);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
            Assert.False(double.IsNaN(sum));
        }

        // 描画側 (ShadowRenderer) が 1 フレームに行う計算と同じ並びです。
        private static double FrameYaw(SunSite site, double location)
        {
            bool routeFrame = SunYaw.UsesRouteFrame(false, site, 140.3);
            double latitude = site.LatitudeAt(location);
            double solarHours = site.SolarHoursAt(7.2, location);
            SunPath.Compute(solarHours, SunSeasonMath.Declination(-23.44, latitude), latitude, out double elevation, out double azimuth);
            return elevation + SunYaw.SeasonYaw(routeFrame, site, location, 1.5, azimuth, 140.3, 0) + SunYaw.OverrideYaw(routeFrame, 215, 140.3);
        }

        // ---- 一時停止の画面 -----------------------------------------------------------------

        [Fact]
        public void TrimRowIsOnTheNumbersPage()
        {
            RuntimeItem item = RuntimeItemCatalog.Find(RuntimeItemCatalog.SunNorthTrimId);
            Assert.NotNull(item);
            Assert.Equal("北の向きの補正", item.Label);
            Assert.Equal(RuntimeItemKind.Number, item.Kind);
            Assert.Equal("SunNorthTrim", item.Key);
            Assert.Equal(RuntimeItemCatalog.ShadowGroup, item.Group);
            Assert.Equal(RuntimeItemCatalog.LevelNumbers, item.Level);
            Assert.Equal(-180, item.Min);
            Assert.Equal(180, item.Max);
            Assert.Equal(1, item.Step);
            Assert.Equal(RuntimeItemCatalog.SunNorthTrimBaseHelp, item.Help);
            // 時刻のずれのすぐ後ろに並びます。
            RuntimeItem[] page = RuntimeItemCatalog.Items
                .Where(x => x.Group == RuntimeItemCatalog.ShadowGroup && x.Level == RuntimeItemCatalog.LevelNumbers).OrderBy(x => x.Order).ToArray();
            Assert.Equal("SunTimeOffset", page[Array.IndexOf(page, item) - 1].Key);

            // 値の読み書きです。
            Func<string, string> read = key => RuntimeItemCatalog.ReadValue(ShadowSettings.Parse(new[] { "SunNorthTrim = -3" }, null), key);
            Assert.Equal(-3, RuntimeItemCatalog.NumberValue(item, read));
            KeyValuePair<string, string> change = RuntimeItemCatalog.NumberChanges(item, 4).Single();
            Assert.Equal("SunNorthTrim", change.Key);
            Assert.Equal(4f, ShadowSettings.Parse(new[] { change.Key + " = " + change.Value }, null).SunNorthTrim);

            // 影マップを描き直すキーではありません (光が動いた分は、光の向きの許容で描き直されます)。向きが跳ぶので、遠景の影マップは捨てます。
            Assert.False(RuntimeItemCatalog.TouchesShadowMap("SunNorthTrim"));
            Assert.True(RuntimeItemCatalog.TouchesLightDirection("SunNorthTrim"));
            Assert.True(RuntimeItemCatalog.TouchesLightDirection("SunNorthMode"));
        }

        [Fact]
        public void TrimHelpNamesTheActiveSource()
        {
            SunSite site = IniSite();
            Assert.Equal("ini", site.SourceName);
            Assert.Equal("北の向きを回して直します。今の北: ini (ini の SunNorthTrim)。", RuntimeItemCatalog.SunNorthTrimHelp(site.SourceName, false));
            site.SetFallbackNorth(SunSource.Inferred, 33.7, "m");
            Assert.Equal("北の向きを回して直します。今の北: 推定 (ini の SunNorthTrim)。", RuntimeItemCatalog.SunNorthTrimHelp(site.SourceName, false));
            Assert.Equal("北の向きを回して直します。今の北: 路線の指定 (ini の SunNorthTrim)。", RuntimeItemCatalog.SunNorthTrimHelp("路線の指定", false));
            Assert.Equal(RuntimeItemCatalog.SunNorthTrimBaseHelp, RuntimeItemCatalog.SunNorthTrimHelp(null, false));
            // 今までの式で描いているときは、補正が効きません。
            Assert.Equal("今は北を従来の決め方で決めているので、効きません。", RuntimeItemCatalog.SunNorthTrimHelp("従来", true));

            foreach (string source in new[] { "路線の指定", "推定", "ini", "従来", null })
                foreach (bool legacy in new[] { false, true })
                {
                    string help = RuntimeItemCatalog.SunNorthTrimHelp(source, legacy);
                    Assert.True(help.Length <= 50, $"{help.Length} 字「{help}」");
                }
        }

        [Fact]
        public void TrialSettingsShowTheTrimInsteadOfTheNorth()
        {
            TrialSetting trim = TrialSettingsCatalog.Items.Single(x => x.Key == "SunNorthTrim");
            Assert.Equal("北の向きの補正（度）", trim.Label);
            Assert.DoesNotContain(TrialSettingsCatalog.Items, x => x.Key == "SunNorth");

            var changes = new List<string>();
            var model = new TrialSettingsModel(new[] { "IniVersion = 2", "SunNorthTrim = 5" }, (k, v) => changes.Add(k + "=" + v));
            Assert.Equal("5", model.Get(trim));
            model.Set(trim, "-7.5");
            Assert.Equal(new[] { "SunNorthTrim=-7.5" }, changes);
        }

        [Theory]
        [InlineData(-33.9, 7.2)]
        [InlineData(-33.9, 12.0)]
        [InlineData(-33.9, 16.5)]
        [InlineData(35.7, 9.0)]
        public void LegacyKeepsTheNorthernDeclinationInTheSouth(double latitude, double clock)
        {
            // SunNorthMode = legacy は今までの式です (54f9df9): 南の SunLatitude でも、季節の赤緯をそのまま使います。
            const double summer = SunSeasonMath.Tilt;
            Assert.Equal(summer, SunSeasonMath.Declination(summer, latitude, true));
            Assert.Equal(latitude < 0 ? -summer : summer, SunSeasonMath.Declination(summer, latitude, false));

            // ChangeAlpha の昼夜 (AlphaSunSin) も、今までの式 (時計 + (経度 − 基準の経度) ÷ 15、赤緯はそのまま) と同じ値です。
            const double longitude = 151.2, meridian = 150;
            float legacy = MaterialAlpha.SunSin(clock, summer, latitude, longitude, meridian, true);
            float old = MaterialAlpha.SunSin(clock + (longitude - meridian) / 15.0, summer, latitude);
            Assert.Equal(old, (double)legacy, 5);
            float local = MaterialAlpha.SunSin(clock, summer, latitude, longitude, meridian);
            if (latitude < 0) Assert.True(Math.Abs(old - local) > 0.01, $"{old} {local}");
            else Assert.Equal(old, (double)local, 5);
        }

        [Theory]
        [InlineData(0.0, 35.0, 0.3)]
        [InlineData(215.0, 20.0, -0.25)]
        [InlineData(90.0, 60.0, 12.0)]
        public void RotateYawTurnsTheLightLikeAYawChange(double yaw, double pitch, double degrees)
        {
            // 距離程で変わる北を追った分を、取っておいた影マップと比べる前に戻すときの回し方です (ShadowRenderer.NorthDriftFree)。
            System.Numerics.Vector3 Toward(double y)
                => new System.Numerics.Vector3((float)(Math.Cos(pitch * Math.PI / 180) * Math.Sin(y * Math.PI / 180)), (float)Math.Sin(pitch * Math.PI / 180),
                    (float)(Math.Cos(pitch * Math.PI / 180) * Math.Cos(y * Math.PI / 180)));

            System.Numerics.Vector3 turned = SunYaw.RotateYaw(Toward(yaw), degrees);
            System.Numerics.Vector3 expected = Toward(yaw + degrees);
            Assert.True(System.Numerics.Vector3.Distance(turned, expected) < 1e-5f, $"{turned} {expected}");
            System.Numerics.Vector3 back = SunYaw.RotateYaw(turned, -degrees);
            Assert.True(System.Numerics.Vector3.Distance(back, Toward(yaw)) < 1e-5f);
        }
    }
}
