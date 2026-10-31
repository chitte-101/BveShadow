using System;
using System.Collections.Generic;

using BveShadow.Core;
using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>自列車の位置で画面全体に決まる値 (仕様 6.7 の 3〜11) の試験です。</summary>
    public class TrainFrameTests
    {
        private static ShadowSettings Parse(params string[] lines)
        {
            var warnings = new List<string>();
            var all = new List<string> { "[Shadow]", "IniVersion = 2" };
            all.AddRange(lines);
            ShadowSettings settings = ShadowSettings.Parse(all, warnings);
            Assert.Empty(warnings);
            return settings;
        }

        private static ZoneState Outside(ShadowSettings settings)
            => ZoneState.Outside(ColorTemperature.ToMired(settings.RouteTemperature), settings.RouteTint);

        [Theory]
        [InlineData(new string[0], 1f, 0f)]
        [InlineData(new[] { "Temperature = 5600", "RouteTemperature = 7200", "Tint = 0.1", "RouteTint = -0.05" }, 0.7f, 0.4f)]
        [InlineData(new[] { "TunnelLighting = dark", "StationShadow = 0.3", "Strength = 0.7" }, 0.2f, 0.8f)]
        [InlineData(new[] { "TunnelLighting = route", "RouteWhiteBalance = 0.5", "RouteLight = 0" }, 0f, 1f)]
        public void WithoutProfileMatchesCurrentValues(string[] lines, float probeAbove, float autoStation)
        {
            ShadowSettings settings = Parse(lines);
            ZoneState zone = Outside(settings);
            TrainFrame frame = TrainFrame.Compute(settings, in zone, probeAbove, autoStation);

            // 今の UndergroundFactor・StationFactor・影の濃さ・局所光のトンネルの度合いと同じ値です。
            float underground = 1 - probeAbove;
            Assert.Equal(underground, frame.Underground);
            Assert.Equal(autoStation, frame.Station);
            Assert.Equal(1f, frame.SunlitK);
            Assert.Equal(0f, frame.SunlitC);
            Assert.Equal(settings.Strength * (1 - autoStation * (1 - settings.StationShadow)), frame.ShadowStrength);
            Assert.Equal(settings.AmbientOcclusion, frame.AoStrength);
            Assert.Equal(1f, frame.GlareScale);
            Assert.Equal(1f, frame.LocalLightScale);
            float dark = settings.TunnelLighting == "dark" ? 1f : 0f;
            Assert.Equal(Math.Max(settings.TunnelLights, dark) * underground, frame.TunnelLight);
            Assert.False(frame.SunlessCore);

            // 画面の色は ColorGradeInputs.FromSettings と 1 ビットも違いません (Weather = route なので、地下でも同じです)。
            ColorGradeInputs expected = ColorGradeInputs.FromSettings(settings);
            Assert.Equal(expected.Kelvin, frame.Grade.Kelvin);
            Assert.Equal(expected.Tint, frame.Grade.Tint);
            Assert.Equal(1f, frame.Grade.ExposureGain);
            Assert.Equal(1f, frame.Grade.SaturationScale);
            Assert.Equal(1f, frame.Grade.ContrastScale);
            Assert.Equal(1f, frame.Grade.BloomScale);
        }

        [Theory]
        [InlineData("clear")]
        [InlineData("overcast")]
        public void ScreenWeatherMultipliersReturnToOneUnderground(string weather)
        {
            // 路線の指定が無くても、地下 (U = 1) では天候の画面の倍率を 1 に戻します (仕様 6.7 の 11)。
            ShadowSettings withWeather = Parse("Weather = " + weather);
            ShadowSettings route = Parse("Weather = route");
            ZoneState zone = Outside(withWeather);

            TrainFrame underground = TrainFrame.Compute(withWeather, in zone, 0f, 0f);
            Assert.Equal(1f, underground.Underground);
            Assert.Equal(route.Contrast, withWeather.Contrast * underground.Grade.ContrastScale, 4);
            Assert.Equal(route.Saturation, withWeather.Saturation * underground.Grade.SaturationScale, 4);
            Assert.Equal(route.Bloom, withWeather.Bloom * underground.Grade.BloomScale, 4);
            Assert.Equal(route.AmbientOcclusion, underground.AoStrength, 4);
            Assert.Equal(ColorGradeInputs.FromSettings(route).Kelvin, underground.Grade.Kelvin, 0);

            // 地上 (U = 0) では、天候の倍率をそのまま掛けます (倍率 1 のまま、設定の値を使います)。
            TrainFrame ground = TrainFrame.Compute(withWeather, in zone, 1f, 0f);
            Assert.Equal(1f, ground.Grade.ContrastScale);
            Assert.Equal(1f, ground.Grade.SaturationScale);
            Assert.Equal(1f, ground.Grade.BloomScale);
            Assert.Equal(withWeather.AmbientOcclusion, ground.AoStrength);
            Assert.Equal(ColorGradeInputs.FromSettings(withWeather).Kelvin, ground.Grade.Kelvin);

            // 半分地下なら、倍率は半分だけ戻ります (ミレッドのずれも半分)。
            TrainFrame half = TrainFrame.Compute(withWeather, in zone, 0.5f, 0f);
            float shift = withWeather.WeatherEffect.MiredShift;
            float expectedMired = ColorTemperature.ToMired(ColorGradeInputs.FromSettings(withWeather).Kelvin) - shift * 0.5f;
            Assert.Equal(expectedMired, ColorTemperature.ToMired(half.Grade.Kelvin), 2);
        }

        [Fact]
        public void ZoneColorFollowsRouteWhiteBalance()
        {
            // 仕様 6.7 の 10 の例: 区間 3200 K、RouteWhiteBalance 1 なら 3200 K、0.5 なら約 4290 K。
            ShadowSettings full = Parse();
            ShadowSettings half = Parse("RouteWhiteBalance = 0.5");
            ZoneState zone = Outside(full);
            zone.ScreenMired = ColorTemperature.ToMired(3200);
            zone.HasScreenWb = true;

            Assert.Equal(3200f, TrainFrame.Compute(full, in zone, 1f, 0f).Grade.Kelvin, 0);
            Assert.InRange(TrainFrame.Compute(half, in zone, 1f, 0f).Grade.Kelvin, 4280f, 4300f);

            // 明るさは 2 の (Exposure × RouteLight) 乗、彩度は 1 − RouteWhiteBalance × (1 − SaturationScale) です。
            ShadowSettings dim = Parse("RouteLight = 0.5", "RouteWhiteBalance = 0.5");
            zone.Exposure = 0.5f;
            zone.Saturation = 0.8f;
            TrainFrame frame = TrainFrame.Compute(dim, in zone, 1f, 0f);
            Assert.Equal((float)Math.Pow(2, 0.25), frame.Grade.ExposureGain, 5);
            Assert.Equal(0.9f, frame.Grade.SaturationScale, 5);
        }

        [Fact]
        public void DeclaredUndergroundAndCore()
        {
            ShadowSettings settings = Parse();
            ZoneState zone = Outside(settings);
            // Underground = yes を重み 1 で重ねた値です。SunProbe が地上と判定していても地下です。
            zone.SunlitK = 0;
            zone.SunlitC = 0;
            zone.Dark = 1;
            zone.StrengthScale = 0.5f;
            zone.LocalLightScale = 0.4f;

            TrainFrame frame = TrainFrame.Compute(settings, in zone, 1f, 0f);
            Assert.Equal(1f, frame.Underground);
            Assert.Equal(0f, frame.GlareScale);
            Assert.True(frame.RouteDark);
            Assert.Equal(1f, frame.Dark);
            Assert.Equal(1f, frame.TunnelLight);
            Assert.Equal(0.4f, frame.LocalLightScale);
            Assert.Equal(settings.Strength * 0.5f, frame.ShadowStrength, 5);

            // 芯では影マップを描かないので、影もまぶしさも 0 です。
            zone.SunlessCore = true;
            frame = TrainFrame.Compute(settings, in zone, 1f, 0f);
            Assert.True(frame.SunlessCore);
            Assert.Equal(0f, frame.ShadowStrength);
            Assert.Equal(0f, frame.GlareScale);

            // 利用者が ini で選んだ TunnelLighting は、区間の値より強く効きます。
            ShadowSettings route = Parse("TunnelLighting = route");
            frame = TrainFrame.Compute(route, in zone, 1f, 0f);
            Assert.False(frame.RouteDark);
            Assert.Equal(0f, frame.Dark);
            Assert.Equal(route.TunnelLights, frame.TunnelLight);
        }

        [Fact]
        public void FrameAndBlockLightDoNotAllocate()
        {
            // フレームの描き始めの計算 (TrainFrame) とブロックごとの光 (BlockLight) は、毎フレーム呼ぶので確保しません。
            ShadowSettings settings = Parse("Weather = overcast", "SunSeason = summer");
            ZoneState zone = Outside(settings);
            zone.SunlitK = 0.3f;
            zone.Exposure = 0.4f;
            BlockLightParams p = BlockLightParams.FromSettings(settings, false);
            p.FlatSun = true;
            var bve = new LightColors(new System.Numerics.Vector3(0.7f), new System.Numerics.Vector3(0.6f));
            BlockLightSample sample = BlockLightSample.Outside(0.2f);
            sample.HasLightWb = true;
            sample.LightMired = ColorTemperature.ToMired(4000);
            float sink = 0;

            // 最初の呼び出しで JIT などが確保する分を除きます。
            sink += TrainFrame.Compute(settings, in zone, 0.5f, 0.3f).Grade.Kelvin;
            BlockLight.Compute(in bve, in sample, 0.5f, false, true, in p, out LightColors u, out LightColors a);
            sink += a.Diffuse.X;

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
            {
                float probe = (i % 100) / 100f;
                sink += TrainFrame.Compute(settings, in zone, probe, 0.3f).Grade.Kelvin;
                BlockLight.Compute(in bve, in sample, probe, (i & 1) == 0, true, in p, out u, out a);
                sink += a.Ambient.Y + u.Diffuse.Z;
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
            Assert.False(float.IsNaN(sink));
        }

        [Fact]
        public void PlatformMixesAutoStation()
        {
            ShadowSettings settings = Parse();
            ZoneState zone = Outside(settings);
            // Platform = yes を重み 0.5 で重ねた値です (K = 0.5、C = 0.5)。
            zone.PlatformK = 0.5f;
            zone.PlatformC = 0.5f;
            Assert.Equal(0.5f, TrainFrame.Compute(settings, in zone, 1f, 0f).Station, 5);
            Assert.Equal(0.8f, TrainFrame.Compute(settings, in zone, 1f, 0.6f).Station, 5);
        }
    }
}
