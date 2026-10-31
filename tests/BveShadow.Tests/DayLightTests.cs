using System;
using System.Collections.Generic;
using System.Numerics;
using BveShadow.Core;
using Xunit;

namespace BveShadow.Tests
{
    public class DayLightTests
    {
        [Fact]
        public void NoonChangesNothing()
        {
            Vector3 sun = DayLight.SunGain(70);
            Vector3 sky = DayLight.AmbientGain(70);
            DayLight.SkyColors(70, out Vector3 horizon, out Vector3 zenith);

            Assert.Equal(1f, sun.X, 2);
            Assert.Equal(1f, sun.Z, 2);
            Assert.Equal(1f, sky.X, 2);
            Assert.Equal(1f, sky.Z, 2);
            Assert.Equal(Vector3.One, horizon);
            Assert.Equal(Vector3.One, zenith);
            Assert.True(DayLight.IsFullDay(70));
        }

        [Fact]
        public void SunFadesOutAtSunsetAndWarmsBefore()
        {
            Assert.Equal(0f, DayLight.SunPower(-3), 4);
            Assert.True(DayLight.SunPower(3) < DayLight.SunPower(20));
            Assert.True(DayLight.SunPower(20) < DayLight.SunPower(50));

            // 低い太陽ほど赤く (色温度が低く) なります。
            Vector3 low = DayLight.SunGain(4) / Math.Max(DayLight.SunPower(4), 1e-4f);
            Assert.True(low.X > low.Z * 1.3f);
            Assert.True(DayLight.SunKelvin(2) < DayLight.SunKelvin(15));
            Assert.True(DayLight.SunKelvin(15) < DayLight.SunKelvin(45));
        }

        [Fact]
        public void TwilightIsBlueAndNightIsDark()
        {
            Vector3 twilight = DayLight.AmbientGain(-5);
            Vector3 night = DayLight.AmbientGain(-20);

            Assert.True(twilight.Z > twilight.X);
            Assert.InRange(0.2126f * night.X + 0.7152f * night.Y + 0.0722f * night.Z, 0.05f, 0.2f);

            DayLight.SkyColors(-20, out Vector3 horizon, out Vector3 zenith);
            Assert.True(horizon.Y < 0.2f && zenith.Y < 0.2f);
            Assert.True(zenith.Z > zenith.X);
        }

        [Fact]
        public void SunsetGlowOnlyNearTheHorizon()
        {
            Assert.True(DayLight.SunsetGlow(2) > 0.8f);
            Assert.Equal(0f, DayLight.SunsetGlow(30), 4);
            Assert.Equal(0f, DayLight.SunsetGlow(-10), 4);
        }

        [Fact]
        public void CabTurnsToNightPanelAfterSunset()
        {
            // 運転台は日没の少し前から暗くなりはじめ、市民薄明の終わり (高さ −6 度) で夜の絵になります。
            Assert.Equal(1.0, DayLight.CabBrightness(10), 4);
            Assert.Equal(0.0, DayLight.CabBrightness(-8), 4);
            double dusk = DayLight.CabBrightness(-2);
            Assert.InRange(dusk, 0.2, 0.8);
        }

        [Fact]
        public void ParsesCabAndHeadlightKeys()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "CabDayCycle = false", "HeadlightBeam = low", "HeadlightSpacing = 1.5", "HeadlightShadow = false", "HeadlightKey = Shift+F7" }, warnings);

            Assert.Empty(warnings);
            Assert.False(settings.CabDayCycle);
            Assert.Equal("low", settings.HeadlightBeam);
            Assert.Equal(1.5f, settings.HeadlightSpacing);
            Assert.False(settings.HeadlightShadow);
            Assert.True(settings.HeadlightKeyShift);
            Assert.False(settings.HeadlightKeyCtrl);

            ShadowSettings wrong = ShadowSettings.Parse(new[] { "HeadlightBeam = dim" }, warnings);
            Assert.Single(warnings);
            Assert.Equal("high", wrong.HeadlightBeam);
        }

        [Theory]
        [InlineData("17:30", 17.5)]
        [InlineData("6:05", 6.0833333)]
        [InlineData("25:00", 25.0)]
        public void ParsesFixedSunClock(string text, double hours)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Sun]", "SunClock = " + text }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(hours, settings.SunClockHours, 4);
        }

        [Fact]
        public void ParsesClockModesAndRejectsUnknown()
        {
            var warnings = new List<string>();
            ShadowSettings timetable = ShadowSettings.Parse(new[] { "SunClock = timetable", "SunTimeOffset = 8", "Headlight = off" }, warnings);
            Assert.Empty(warnings);
            Assert.Equal("timetable", timetable.SunClock);
            Assert.True(double.IsNaN(timetable.SunClockHours));
            Assert.Equal(8f, timetable.SunTimeOffset);
            Assert.Equal("off", timetable.Headlight);

            ShadowSettings wrong = ShadowSettings.Parse(new[] { "SunClock = evening", "Headlight = bright" }, warnings);
            Assert.Equal(2, warnings.Count);
            Assert.Equal("bve", wrong.SunClock);
            Assert.Equal("auto", wrong.Headlight);
        }
    }
}
