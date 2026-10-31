using System;
using System.Collections.Generic;
using System.Numerics;
using BveShadow.Core;
using Xunit;

namespace BveShadow.Tests
{
    public class ColorTemperatureTests
    {
        private static Vector3 Gray(Matrix4x4 m)
            => new Vector3(m.M11 + m.M12 + m.M13, m.M21 + m.M22 + m.M23, m.M31 + m.M32 + m.M33);

        private static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

        [Fact]
        public void NeutralChangesNothing()
        {
            Matrix4x4 m = ColorTemperature.Matrix(6500, 0);

            Assert.Equal(1f, m.M11, 3);
            Assert.Equal(1f, m.M22, 3);
            Assert.Equal(1f, m.M33, 3);
            Assert.Equal(0f, m.M12, 3);
            Assert.Equal(0f, m.M31, 3);
        }

        [Fact]
        public void LowTemperatureIsBlueAndHighIsWarm()
        {
            // カメラのホワイトバランスと同じ数え方なので、低いほど青く、高いほど黄色く (暖かく) なります。
            Vector3 low = Gray(ColorTemperature.Matrix(2000, 0));
            Vector3 high = Gray(ColorTemperature.Matrix(9000, 0));

            Assert.True(low.Z > 3 && low.X < 0.5f);
            Assert.True(high.X > 1 && high.Z < 1);
        }

        [Fact]
        public void StepsChangeMonotonically()
        {
            float previous = float.MaxValue;
            foreach (float kelvin in new[] { 2000f, 3000f, 4000f, 5000f, 6000f, 6500f, 8000f, 10000f })
            {
                Vector3 gray = Gray(ColorTemperature.Matrix(kelvin, 0));
                float blueOverRed = gray.Z / Math.Max(gray.X, 1e-3f);
                Assert.True(blueOverRed < previous, $"{kelvin} K");
                previous = blueOverRed;
            }
        }

        [Theory]
        [InlineData(3000f, 0f)]
        [InlineData(12000f, 0f)]
        [InlineData(6500f, 0.8f)]
        [InlineData(5000f, -0.5f)]
        public void GrayKeepsLuminance(float kelvin, float tint)
        {
            Assert.Equal(1f, Luminance(Gray(ColorTemperature.Matrix(kelvin, tint))), 3);
        }

        [Fact]
        public void PositiveTintIsMagenta()
        {
            Vector3 gray = Gray(ColorTemperature.Matrix(6500, 1));

            Assert.True(gray.Y < gray.X && gray.Y < gray.Z);
        }

        [Fact]
        public void CombineAddsShiftsInMired()
        {
            Assert.Equal(6500f, ColorTemperature.Combine(6500, 6500), 1);
            Assert.Equal(5000f, ColorTemperature.Combine(5000, 6500), 1);
            Assert.Equal(5000f, ColorTemperature.Combine(6500, 5000), 1);

            // 作者が 5500 (青く)、利用者が 7000 (暖かく) なら、ずれが打ち消し合って 5500 と 6500 の間になります。
            float combined = ColorTemperature.Combine(7000, 5500);
            Assert.InRange(combined, 5600f, 6400f);
        }

        [Fact]
        public void CombineStaysInTheSupportedRange()
        {
            Assert.Equal(ColorTemperature.MinKelvin, ColorTemperature.Combine(2000, 2000));
            Assert.Equal(ColorTemperature.MaxKelvin, ColorTemperature.Combine(20000, 20000));
        }

        [Theory]
        [InlineData(2500f)]
        [InlineData(3000f)]
        [InlineData(4000f)]
        [InlineData(10000f)]
        [InlineData(20000f)]
        public void GrayStaysInGamutFrom2500(float kelvin)
        {
            // 2500 K 以上なら、灰色は色域の外へ出ません (それより低い分はシェーダーで色域へ戻します)。
            Vector3 gray = Gray(ColorTemperature.Matrix(kelvin, 0));
            Assert.True(gray.X >= 0 && gray.Y >= 0 && gray.Z >= 0, $"{kelvin} K: {gray}");
        }

        [Fact]
        public void MiredRoundTrips()
        {
            Assert.Equal(5000f, ColorTemperature.FromMired(ColorTemperature.ToMired(5000)), 2);
            Assert.Equal(200f, ColorTemperature.ToMired(5000), 3);
        }

        [Fact]
        public void ParsesTemperatureKeysAndClamps()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[]
            {
                "[Shadow]", "Temperature = 1000", "RouteTemperature = 5500", "Tint = 3", "RouteTint = -0.2", "WhitePreserve = 0.4",
            }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(2000f, settings.Temperature);
            Assert.Equal(5500f, settings.RouteTemperature);
            Assert.Equal(1f, settings.Tint);
            Assert.Equal(-0.2f, settings.RouteTint, 4);
            Assert.Equal(0.4f, settings.WhitePreserve, 4);
        }

        [Fact]
        public void WeatherShiftsWhiteBalanceInMired()
        {
            // 晴れは暖かく (ホワイトバランスを高く)、曇りは青く (低く) します。
            var warnings = new List<string>();
            ShadowSettings clear = ShadowSettings.Parse(new[] { "[Shadow]", "Weather = clear" }, warnings);
            ShadowSettings overcast = ShadowSettings.Parse(new[] { "[Shadow]", "Weather = overcast" }, warnings);
            ShadowSettings route = ShadowSettings.Parse(new[] { "[Shadow]", "Weather = route" }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(ColorTemperature.Neutral, route.Temperature);
            Assert.True(clear.Temperature > route.Temperature);
            Assert.True(overcast.Temperature < route.Temperature);
            Assert.InRange(overcast.Temperature, 5900f, 6200f);
        }

        [Fact]
        public void BalanceCacheMatchesTheMatrix()
        {
            var cache = new BalanceCache();

            Assert.Equal(ColorTemperature.Matrix(3200, 0), cache.Get(3200, 0));
            // 6500 K・Tint 0 は (ほぼ) 単位行列のままです。
            Assert.Equal(ColorTemperature.Matrix(6500, 0), cache.Get(6500, 0));
            Assert.Equal(1f, cache.Get(6500, 0).M11, 3);
            Assert.Equal(ColorTemperature.Matrix(4290, 0.3f), cache.Get(4290, 0.3f));
        }

        [Fact]
        public void BalanceCacheComputesOnlyWhenTheKeyChanges()
        {
            var cache = new BalanceCache();
            Matrix4x4 first = cache.Get(3200, 0);
            Assert.Equal(1, cache.Computations);

            // 0.25 ミレッド・Tint 0.002 より細かい変化では、同じ行列を返します。
            float kelvin = ColorTemperature.FromMired(ColorTemperature.ToMired(3200) + 0.1f);
            Assert.Equal(first, cache.Get(kelvin, 0.0009f));
            Assert.Equal(1, cache.Computations);

            // 見て分かる差なら求め直します。
            float shifted = ColorTemperature.FromMired(ColorTemperature.ToMired(3200) + 1f);
            Assert.NotEqual(first, cache.Get(shifted, 0));
            Assert.Equal(2, cache.Computations);
            cache.Get(shifted, 0.01f);
            Assert.Equal(3, cache.Computations);

            cache.Clear();
            cache.Get(shifted, 0.01f);
            Assert.Equal(4, cache.Computations);
        }

        [Fact]
        public void BalanceCacheDoesNotAllocateForTheSameKey()
        {
            var cache = new BalanceCache();
            cache.Get(3200, 0.1f);

            long before = GC.GetAllocatedBytesForCurrentThread();
            float sum = 0;
            for (int i = 0; i < 10000; i++) sum += cache.Get(3200, 0.1f).M11;
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.Equal(0, after - before);
            Assert.True(sum > 0);
        }

        [Fact]
        public void GradeInputsFromSettingsKeepTheOldColor()
        {
            // 路線の指定が無いときは、今までどおり ini の Temperature と RouteTemperature を合わせた色です。
            ShadowSettings settings = ShadowSettings.Parse(new[] { "Temperature = 6000", "RouteTemperature = 5500", "Tint = 0.2", "RouteTint = 0.1" }, null);
            ColorGradeInputs inputs = ColorGradeInputs.FromSettings(settings);

            Assert.Equal(ColorTemperature.Combine(6000, 5500), inputs.Kelvin);
            Assert.Equal(0.3f, inputs.Tint, 4);
            Assert.Equal(1f, inputs.ExposureGain);
            Assert.Equal(1f, inputs.SaturationScale);
            Assert.False(inputs.IsNeutralColor);

            Assert.True(ColorGradeInputs.FromSettings(ShadowSettings.Default).IsNeutralColor);
            var brighter = new ColorGradeInputs(ColorTemperature.Neutral, 0, (float)Math.Pow(2, 0.4), 1);
            Assert.False(brighter.IsNeutralColor);
        }
    }
}
