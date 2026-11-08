using System.Collections.Generic;
using BveShadow.Core;
using Xunit;

namespace BveShadow.Tests
{
    public class RuntimeOverlayTests
    {
        private static readonly string[] File =
        {
            "; コメントはそのまま残ります",
            "Quality = low",
            "Cascades = 10, 30",
            "ReceiverBatchDistance = 30",
            "AmbientOcclusion = 1.5",
            "weather = clear",
        };

        [Fact]
        public void OverrideReplacesTheFileLine()
        {
            List<string> lines = ShadowSettings.Overlay(File, new[] { new KeyValuePair<string, string>("AmbientOcclusion", "0") });
            ShadowSettings settings = ShadowSettings.Parse(lines, null);

            Assert.Equal(0f, settings.AmbientOcclusion);
            Assert.Contains(File[0], lines);
            Assert.Single(lines, line => line.Contains("AmbientOcclusion"));
            // ほかの行は変わりません。
            Assert.Equal(new[] { 10f, 30f }, settings.CascadeDistances);
            Assert.Equal(WeatherKind.Clear, settings.Weather);
        }

        [Fact]
        public void QualityOverrideAlsoDropsTheValuesItDecides()
        {
            // ファイルに個別の Cascades があっても、運転中に選んだ画質がそのまま効きます。
            List<string> lines = ShadowSettings.Overlay(File, new[] { new KeyValuePair<string, string>("Quality", "high") });
            ShadowSettings settings = ShadowSettings.Parse(lines, null);

            Assert.Equal("high", settings.Quality);
            Assert.Equal(4, settings.CascadeDistances.Count);
            Assert.Equal(450f, settings.CascadeDistances[3]);
            // まとめて描き始める距離も段階が決める項目なので、ファイルの値は外れます。
            Assert.Equal(120f, settings.ReceiverBatchDistance);
        }

        [Fact]
        public void WeatherKeyIsMatchedWithoutCase()
        {
            List<string> lines = ShadowSettings.Overlay(File, new[] { new KeyValuePair<string, string>("Weather", "overcast") });
            ShadowSettings settings = ShadowSettings.Parse(lines, null);

            Assert.Equal(WeatherKind.Overcast, settings.Weather);
            Assert.Equal(WeatherKind.Overcast, ShadowSettings.ParseWeatherName(ShadowSettings.WeatherName(settings.Weather)));
            Assert.Equal(WeatherKind.Route, ShadowSettings.ParseWeatherName("snow"));
        }
    }
}
