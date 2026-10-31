using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using BveShadow.Core;
using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>区間の表 (仕様 6.4〜6.8) の試験です。</summary>
    public class ZoneOverlayTests : ProfileTestBase
    {
        private const string KtkhFolder = @"G:\Documents\BveTs\Scenarios\nanakuro\KTKH\";
        private static readonly float NeutralMired = ColorTemperature.ToMired(ColorTemperature.Neutral);

        private static List<ResolvedZone> Resolve(string body, IReadOnlyList<StationPoint> stations = null)
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = ProfileCompiler.Load(
                Encoding.UTF8.GetBytes("PluginHeader{ BveShadowVersion = 1.00; PluginType = Route; }\n" + body),
                @"G:\Route\BveShadow.txt", ProfileLayer.L1Author, diag);
            Assert.NotNull(file);
            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { file }, stations ?? new StationPoint[0], @"G:\Route\a_Map.txt", diag);
            Assert.Equal(0, diag.Count(ProfileSeverity.Warning));
            return zones;
        }

        private static ZoneOverlay Build(string body, double[] stops = null)
            => ZoneOverlay.Build(Resolve(body), stops ?? new double[0], 210, 120, NeutralMired, 0);

        private static ZoneState Eval(ZoneOverlay overlay, double x, double speed = 0)
        {
            var s = new ZoneState();
            overlay.Evaluate(x, speed, ref s);
            return s;
        }

        private static ZoneOverlay BuildSample(string fixture, string map)
        {
            var diag = new ProfileDiagnostics();
            List<StationPoint> stations = ZoneResolverTests.LoadStations(fixture);
            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { ZoneResolverTests.LoadSample(diag) }, stations, map, diag);
            return ZoneOverlay.Build(zones, stations.Select(s => s.Location).ToArray(), 210, 120, NeutralMired, 0);
        }

        private static double Smooth(double t) => t * t * (3 - 2 * t);

        // ---- 重み (仕様 6.4) ---------------------------------------------------------------

        [Theory]
        [InlineData("inside", 1000, 0.0)]
        [InlineData("inside", 1025, 0.15625)]
        [InlineData("inside", 1050, 0.5)]
        [InlineData("inside", 1100, 1.0)]
        [InlineData("inside", 1950, 0.5)]
        [InlineData("inside", 2000, 0.0)]
        [InlineData("center", 950, 0.0)]
        [InlineData("center", 1000, 0.5)]
        [InlineData("center", 1050, 1.0)]
        [InlineData("center", 2000, 0.5)]
        [InlineData("center", 2050, 0.0)]
        [InlineData("outside", 900, 0.0)]
        [InlineData("outside", 950, 0.5)]
        [InlineData("outside", 1000, 1.0)]
        [InlineData("outside", 2000, 1.0)]
        [InlineData("outside", 2050, 0.5)]
        [InlineData("outside", 2100, 0.0)]
        public void WeightFollowsSmoothstepAndPosition(string position, double x, double expected)
        {
            ZoneOverlay overlay = Build("Zone \"z\"{ From = 1000; To = 2000; Fade = 100, " + position + "; FlatLight = 1; }\n");
            Assert.Equal(expected, Eval(overlay, x).FlatLight, 5);
        }

        [Fact]
        public void OpenSideHasNoFade()
        {
            var stations = new[] { new StationPoint("A", 1000, false), new StationPoint("B", 2000, false) };
            List<ResolvedZone> zones = Resolve("Zone \"z\"{ From = MapEnd, \"A\"; To = \"B\"; Fade = 100; FlatLight = 1; }\n", stations);
            ZoneOverlay overlay = ZoneOverlay.Build(zones, new double[0], 210, 120, NeutralMired, 0);

            Assert.Equal(1.0, Eval(overlay, -1e7).FlatLight, 6);
            Assert.Equal(1.0, Eval(overlay, 1900).FlatLight, 6);
            Assert.Equal(0.5, Eval(overlay, 1950).FlatLight, 6);
            Assert.Equal(0.0, Eval(overlay, 2000).FlatLight, 6);
        }

        [Fact]
        public void ShortInsideRangeShrinksFade()
        {
            // 範囲 80 m で Fade 60 inside は、F = 40 m に縮めます。真ん中で重み 1 になります。
            ZoneOverlay overlay = Build("Zone \"z\"{ From = 1000; To = 1080; Fade = 60; FlatLight = 1; }\n");
            Assert.Equal(1.0, Eval(overlay, 1040).FlatLight, 6);
            Assert.Equal(0.5, Eval(overlay, 1020).FlatLight, 6);
            Assert.Equal(0.5, Eval(overlay, 1060).FlatLight, 6);
        }

        [Fact]
        public void OverlappingRangesOfOneZoneUseLargerWeight()
        {
            ZoneOverlay overlay = Build("Zone \"z\"{ Range{ From = 1000; To = 2000; } Range{ From = 1900; To = 3000; } Fade = 100; FlatLight = 1; }\n");
            // 1950 では、前の範囲の立ち下がり (0.5) と後の範囲の立ち上がり (0.5) が重なります。大きい方 (0.5) を使い、足しません。
            Assert.Equal(0.5, Eval(overlay, 1950).FlatLight, 6);
            Assert.Equal(1.0, Eval(overlay, 2050).FlatLight, 6);
        }

        // ---- 重ね方 (仕様 6.6) --------------------------------------------------------------

        [Fact]
        public void LaterZonesAreStrongerInWrittenOrder()
        {
            ZoneOverlay overlay = Build(
                "Zone \"a\"{ From = 0; To = 10000; Fade = 0; Exposure = 1; }\n"
                + "Zone \"b\"{ From = 5000; To = 6000; Fade = 100; Exposure = -1; }\n");

            // b の重みが 0.5 の所: v = 1 → 1 + 0.5 × (−1 − 1) = 0。
            Assert.Equal(0.0, Eval(overlay, 5050).Exposure, 6);
            Assert.Equal(-1.0, Eval(overlay, 5500).Exposure, 6);
            Assert.Equal(1.0, Eval(overlay, 7000).Exposure, 6);
            // 書かなかった項目には何もしません。
            Assert.Equal(1.0, Eval(overlay, 5500).Saturation, 6);
        }

        [Fact]
        public void AutoIsMixedAsAffineKC()
        {
            ZoneOverlay overlay = Build(
                "Zone \"a\"{ From = 0; To = 10000; Fade = 0; Underground = yes; Platform = yes; }\n"
                + "Zone \"b\"{ From = 5000; To = 6000; Fade = 100; Underground = auto; Platform = no; }\n");

            ZoneState s = Eval(overlay, 5050);
            // Underground (地上らしさ): yes で K = 0、C = 0。auto を 0.5 で混ぜる: K ← 0.5 × 0 + 0.5、C ← 0.5 × 0。
            Assert.Equal(0.5f, s.SunlitK, 6);
            Assert.Equal(0f, s.SunlitC, 6);
            Assert.Equal(0.25f, s.Above(0.5f), 6);
            // Platform: yes で K = 0、C = 1。no (0) を 0.5 で混ぜる: K ← 0、C ← 0.5 × 1 + 0.5 × 0。
            Assert.Equal(0f, s.PlatformK, 6);
            Assert.Equal(0.5f, s.PlatformC, 6);

            ZoneState outside = Eval(overlay, 20000);
            Assert.Equal(1f, outside.SunlitK);
            Assert.Equal(0f, outside.SunlitC);
            Assert.Equal(0.7f, outside.Above(0.7f), 6);
        }

        [Fact]
        public void WhiteBalanceMixesInMired()
        {
            ZoneOverlay overlay = Build(
                "Zone \"screen\"{ From = 1000; To = 2000; Fade = 100; WhiteBalance = 3200; }\n"
                + "Zone \"light\"{ From = 3000; To = 4000; Fade = 100; WhiteBalance = 4000, 0.5, Light; }\n");

            ZoneState half = Eval(overlay, 1050);
            Assert.Equal(NeutralMired + 0.5f * (1e6f / 3200 - NeutralMired), half.ScreenMired, 3);
            Assert.True(half.HasScreenWb);
            Assert.False(half.HasLightWb);
            // Tint を書かなかったので、区間の外の値 (0) のままです。
            Assert.Equal(0f, half.ScreenTint);

            ZoneState light = Eval(overlay, 3500);
            Assert.Equal(1e6f / 4000, light.LightMired, 3);
            Assert.Equal(0.5f, light.LightTint, 6);
            Assert.Equal(NeutralMired, light.ScreenMired, 3);
            Assert.True(light.HasLightWb);
        }

        [Fact]
        public void TunnelAmbientIsNaNOutsideAndMixesFromDefault()
        {
            ZoneOverlay overlay = Build("Zone \"z\"{ From = 1000; To = 2000; Fade = 100; TunnelAmbient = 0.15; TunnelLighting = dark; }\n");

            Assert.True(float.IsNaN(Eval(overlay, 500).TunnelAmbient));
            Assert.Equal(0f, Eval(overlay, 500).Dark);
            Assert.Equal(0.15f, Eval(overlay, 1500).TunnelAmbient, 6);
            Assert.Equal(ShadowSettings.DefaultTunnelAmbient + 0.5f * (0.15f - ShadowSettings.DefaultTunnelAmbient), Eval(overlay, 1050).TunnelAmbient, 6);
            Assert.Equal(0.5f, Eval(overlay, 1050).Dark, 6);
        }

        // ---- 添字とジャンプ ------------------------------------------------------------------

        [Fact]
        public void CursorAndBinarySearchGiveSameValues()
        {
            ZoneOverlay walking = BuildSample("KTKH_1110K_MapC", KtkhFolder + "1110K_MapC.txt");
            ZoneOverlay jumping = BuildSample("KTKH_1110K_MapC", KtkhFolder + "1110K_MapC.txt");
            var a = new ZoneState();
            var b = new ZoneState();
            for (double x = 85000; x < 116000; x += 7.3)
            {
                walking.Evaluate(x, 20, ref a);
                // 毎回 100 m より大きく跳んでから戻るので、こちらは毎回二分探索します。
                jumping.Evaluate(x + 5000, 20, ref b);
                jumping.Evaluate(x, 20, ref b);
                Assert.Equal(a, b);
            }
            // 逆向きにたどっても同じです。
            for (double x = 116000; x > 85000; x -= 11.9)
            {
                walking.Evaluate(x, 20, ref a);
                jumping.Evaluate(x - 5000, 20, ref b);
                jumping.Evaluate(x, 20, ref b);
                Assert.Equal(a, b);
            }
        }

        // ---- 芯 (仕様 6.8) -----------------------------------------------------------------

        [Fact]
        public void CoreShrinksWithSpeed()
        {
            ZoneOverlay overlay = BuildSample("KTKH_810H_Map", KtkhFolder + "810H_Map.txt");

            // 芯は 87050 + 60 + L 〜 99475 − 60 − L。時速 120 km 以下なら L = 50 m。
            Assert.False(Eval(overlay, 87159, 10).SunlessCore);
            Assert.True(Eval(overlay, 87161, 10).SunlessCore);
            Assert.True(Eval(overlay, 99364, 10).SunlessCore);
            Assert.False(Eval(overlay, 99366, 10).SunlessCore);

            // 時速 180 km (50 m/s) なら L = 75 m で、芯が縮みます。
            Assert.False(Eval(overlay, 87170, 50).SunlessCore);
            Assert.True(Eval(overlay, 87186, 50).SunlessCore);

            // 地下駅 (Underground を書いていない) は芯を切りません。
            ZoneState platform = Eval(overlay, 89700, 10);
            Assert.True(platform.SunlessCore);
            Assert.Equal(0.7f, platform.FlatLight, 6);
        }

        [Fact]
        public void LaterUndergroundZoneBreaksCore()
        {
            ZoneOverlay overlay = Build(
                "Zone \"地下\"{ From = 0; To = 10000; Underground = yes; }\n"
                + "Zone \"明かり取り\"{ From = 5000; To = 5200; Fade = 50; Underground = auto; }\n");

            Assert.True(Eval(overlay, 4000).SunlessCore);
            Assert.False(Eval(overlay, 5010).SunlessCore);
            Assert.False(Eval(overlay, 5100).SunlessCore);
            Assert.True(Eval(overlay, 5300).SunlessCore);
        }

        // ---- 仕様 14.2.3 の表 ----------------------------------------------------------------

        [Fact]
        public void Ktkh810HPlacesMatchSpecTable()
        {
            ZoneOverlay overlay = BuildSample("KTKH_810H_Map", KtkhFolder + "810H_Map.txt");

            // 曳舟〜坑口 (地上): 区間の外の値。
            ZoneState ground = Eval(overlay, 86500);
            Assert.Equal(1f, ground.SunlitK);
            Assert.Equal(0f, ground.SunlitC);
            Assert.Equal(NeutralMired, ground.ScreenMired, 3);
            Assert.False(ground.SunlessCore);

            // 押上の手前 (駅間): 地下、暗い、空の光 12 %。
            ZoneState tunnel = Eval(overlay, 87160);
            Assert.Equal(0f, tunnel.Above(1f), 6);
            Assert.Equal(1f, tunnel.Dark, 6);
            Assert.Equal(0.12f, tunnel.TunnelAmbient, 6);
            Assert.Equal(0f, tunnel.Station(1f), 6);

            // 押上のホーム: 3200 K、+0.4 EV、彩度 0.85 倍、局所光 0.3 倍、駅。
            ZoneState platform = Eval(overlay, 87350);
            Assert.Equal(1e6f / 3200, platform.ScreenMired, 3);
            Assert.Equal(0.4f, platform.Exposure, 6);
            Assert.Equal(0.85f, platform.Saturation, 6);
            Assert.Equal(0.3f, platform.LocalLightScale, 6);
            Assert.Equal(0.7f, platform.FlatLight, 6);
            Assert.Equal(1f, platform.Station(0f), 6);

            // 87222〜87272 で 3200 K へ (Fade 50 outside の真ん中で半分)。
            Assert.Equal(0.2f, Eval(overlay, 87247).Exposure, 5);

            // 品川方 (地上)。
            Assert.Equal(1f, Eval(overlay, 99500).Above(1f), 6);
        }

        [Fact]
        public void LightFadeIsWiderThanVisualFade()
        {
            ZoneOverlay overlay = BuildSample("KTKH_810H_Map", KtkhFolder + "810H_Map.txt");
            var b = new BlockLightSample();

            // 光は 100 m で移るので、坑口の内側 50 m では半分です (見た目は 60 m で移るので、内側 45 m では 0.84)。
            overlay.EvaluateLight(87100, ref b);
            Assert.Equal(0.5f, 1 - b.Above(1f), 5);
            Assert.True(b.DeclaredZone);
            Assert.Equal(0.84375f, 1 - Eval(overlay, 87095).Above(1f), 5);

            // ホームの光は外側 100 m で移ります (押上の停止位置 87432、Before 160 → 87272)。
            overlay.EvaluateLight(87222, ref b);
            Assert.Equal(0.7f * 0.5f, b.FlatLight, 5);
            overlay.EvaluateLight(87300, ref b);
            Assert.Equal(0.7f, b.FlatLight, 5);
            Assert.Equal(1f, b.Station(), 5);
        }

        [Fact]
        public void AdjacentBlocksChangeLightGradually()
        {
            // 光のぼかし (100 m 以上) で、25 m ごとのブロックの光が急に変わらないこと。
            // 坑口では Underground と TunnelLighting が同じ Zone で移るので、暗さ dim = U × D は w² で変わります。
            // smoothstep の w² の 25 m あたりの変化の最大は約 0.47 です (100 m のぼかしで 4 ブロック)。
            // 計画では「0.4 以下」としていましたが、仕様 6.7 の式 (dim = U × D) のままではそこまで下がらないので、0.5 以下で確かめます。
            ZoneOverlay overlay = BuildSample("KTKH_1110K_MapC", KtkhFolder + "1110K_MapC.txt");
            BlockLightParams p = BlockLightParams.Neutral;
            p.IniDark = float.NaN;
            var bve = new LightColors(new System.Numerics.Vector3(0.8f), new System.Numerics.Vector3(0.5f));
            var b = new BlockLightSample();
            double maxStep = 0, maxDim = 0;
            for (double offset = 0; offset < 25; offset += 5)
            {
                float previous = float.NaN;
                for (double x = 85000 + offset; x < 116000; x += 25)
                {
                    overlay.EvaluateLight(x, ref b);
                    BlockLight.Compute(in bve, in b, 0f, false, overlay.AnyUndergroundZone, in p, out LightColors undimmed, out LightColors applied, out float dim, out float flat);
                    if (!float.IsNaN(previous)) maxStep = Math.Max(maxStep, Math.Abs(dim - previous));
                    maxDim = Math.Max(maxDim, dim);
                    previous = dim;
                }
            }
            Assert.Equal(1.0, maxDim, 5);
            Assert.InRange(maxStep, 0.3, 0.5);
        }

        // ---- 自動の駅の範囲 -----------------------------------------------------------------

        [Fact]
        public void AutoStationFactorMatchesOldFormula()
        {
            double[] stops = { 87432, 88244, 88994, 89794, 90544, 1000, 1100 };
            ZoneOverlay overlay = ZoneOverlay.Build(new List<ResolvedZone>(), stops, 210, 120, NeutralMired, 0);

            for (double x = 0; x < 92000; x += 3.7)
            {
                // 今の UpdateStationFactor の式 (全部の駅を調べる) と比べます。
                double best = 0;
                foreach (double stop in stops)
                {
                    double start = stop - 210;
                    double end = stop + 30;
                    double outside = x < start ? start - x : x > end ? x - end : 0;
                    double inside = 1 - Math.Min(1, outside / Math.Max(1, 120.0));
                    if (inside > best) best = inside;
                }
                float expected = (float)(best * best * (3 - 2 * best));
                Assert.Equal(expected, overlay.AutoStationFactor(x), 6);
            }
            Assert.Equal(0f, ZoneOverlay.Build(null, null, 210, 120, NeutralMired, 0).AutoStationFactor(1000));
        }

        // ---- 確保しないこと --------------------------------------------------------------------

        [Fact]
        public void EvaluateDoesNotAllocate()
        {
            ZoneOverlay overlay = BuildSample("KTKH_1110K_MapC", KtkhFolder + "1110K_MapC.txt");
            var s = new ZoneState();
            var b = new BlockLightSample();
            BlockLightParams p = BlockLightParams.Neutral;
            p.IniDark = float.NaN;
            p.UndoWeatherUnderground = true;
            var bve = new LightColors(new System.Numerics.Vector3(0.8f), new System.Numerics.Vector3(0.5f));
            float sink = 0;

            // 一度ずつ呼んで、JIT と静的な初期化を済ませます。
            overlay.Evaluate(87000, 20, ref s);
            overlay.EvaluateLight(87000, ref b);
            BlockLight.Compute(in bve, in b, 0.5f, true, true, in p, out LightColors u0, out LightColors a0);
            while (overlay.TryGetTransition(out string ignored)) { }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
            {
                double x = 85000 + i * 3.1;
                overlay.Evaluate(x, 25, ref s);
                // 1 フレームに数十回呼ばれるブロックの光です。
                overlay.EvaluateLight(x + (i % 40) * 25 - 500, ref b);
                BlockLight.Compute(in bve, in b, 0.5f, (i & 1) == 0, overlay.AnyUndergroundZone, in p, out LightColors undimmed, out LightColors applied);
                sink += s.Exposure + applied.Diffuse.X + overlay.AutoStationFactor(x);
            }
            // 1 回だけ大きく跳びます (二分探索の経路)。
            overlay.Evaluate(200000, 0, ref s);
            overlay.Evaluate(87000, 0, ref s);
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.Equal(0, after - before);
            Assert.False(float.IsNaN(sink));
        }

        [Fact]
        public void LightWhiteBalanceDoesNotAllocate()
        {
            // Light の WhiteBalance の倍率 (色温度ごとに求め直す) も確保しません。
            ZoneOverlay overlay = Build("Zone \"z\"{ From = 1000; To = 3000; Fade = 200; WhiteBalance = 3200, 0.2, Light; FlatLight = 0.5; Underground = yes; TunnelLighting = dark; }\n");
            var b = new BlockLightSample();
            BlockLightParams p = BlockLightParams.Neutral;
            p.IniDark = float.NaN;
            var bve = new LightColors(new System.Numerics.Vector3(0.8f), new System.Numerics.Vector3(0.5f));
            overlay.EvaluateLight(1100, ref b);
            BlockLight.Compute(in bve, in b, 1f, false, true, in p, out LightColors u0, out LightColors a0);
            Assert.True(b.HasLightWb);

            float sink = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
            {
                overlay.EvaluateLight(900 + (i % 500) * 5, ref b);
                BlockLight.Compute(in bve, in b, 1f, false, true, in p, out LightColors undimmed, out LightColors applied);
                sink += applied.Ambient.Z;
            }
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.Equal(0, after - before);
            Assert.False(float.IsNaN(sink));
        }

        // ---- 出入りの知らせ ------------------------------------------------------------------

        [Fact]
        public void TransitionsAreReportedOnce()
        {
            ZoneOverlay overlay = BuildSample("KTKH_810H_Map", KtkhFolder + "810H_Map.txt");
            var s = new ZoneState();
            var texts = new List<string>();
            for (double x = 86000; x <= 100000; x += 5)
            {
                overlay.Evaluate(x, 10, ref s);
                while (overlay.TryGetTransition(out string text)) texts.Add(text);
            }

            // 5 m おきに調べたので、重みが 0 でなくなった最初の点 (87055) で入り、芯 (87160〜99365) の外の最初の点で芯を出ます。
            Assert.Equal("87055 m: Zone『浅草線 地下』に入りました。", texts[0]);
            Assert.Contains("87160 m: Zone『浅草線 地下』の芯に入りました。影マップを省きます。", texts);
            Assert.Contains("99370 m: Zone『浅草線 地下』の芯を出ました。影マップを再開します。", texts);
            Assert.Equal("99475 m: Zone『浅草線 地下』を出ました。", texts[texts.Count - 1]);
            // 地下駅は 14 駅ぶん出入りします。
            Assert.Equal(14, texts.Count(t => t.Contains("Zone『地下駅』に入りました。")));
            Assert.Equal(14, texts.Count(t => t.Contains("Zone『地下駅』を出ました。")));
            Assert.False(overlay.TryGetTransition(out string none));
            Assert.Null(none);
        }
    }
}
