using System;
using System.Collections.Generic;
using System.IO;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>運転台の明暗を運転台にかかる影に合わせる計算 (CabShadow) と、その設定の試験です。</summary>
    public class CabShadeTests
    {
        [Fact]
        public void WeightNeedsShadeDayAndGround()
        {
            Assert.Equal(1f, CabShade.Weight(0, 1, 1, 1));
            Assert.Equal(0f, CabShade.Weight(1, 1, 1, 1));       // 日なたなら変えません。
            Assert.Equal(0f, CabShade.Weight(0, 0, 1, 1));       // 夜は変えません。
            Assert.Equal(0f, CabShade.Weight(0, 1, 0, 1));       // 地下は変えません (路線の明るさと局所光に任せます)。
            Assert.Equal(0f, CabShade.Weight(0, 1, 1, 0));       // 影の出ない天候 (雨や雪のマップ) では変えません。
            Assert.Equal(0.5f * 0.8f * 0.5f, CabShade.Weight(0.5f, 0.8f, 1, 0.5f), 6);
            // 範囲の外と NaN は 0〜1 に収めます (NaN は 0 です)。
            Assert.Equal(1f, CabShade.Weight(-1, 2, 3, 4));
            Assert.Equal(0f, CabShade.Weight(0, float.NaN, 1, 1));
        }

        [Theory]
        [InlineData(CabShadowMode.Shadow, 1f, false, 0.75f)]
        [InlineData(CabShadowMode.Shadow, 0.5f, false, 0.875f)]
        [InlineData(CabShadowMode.Shadow, 1f, true, 0.75f)]      // 影に連動では、路線が書いた所でも掛けます。
        [InlineData(CabShadowMode.RouteFirst, 1f, false, 0.75f)]
        [InlineData(CabShadowMode.RouteFirst, 1f, true, 1f)]     // 路線を優先では、路線が書いた所は路線の値のままです。
        [InlineData(CabShadowMode.Route, 1f, false, 1f)]         // 路線のままでは掛けません。
        [InlineData(CabShadowMode.Shadow, 0f, false, 1f)]
        public void FactorFollowsTheMode(CabShadowMode mode, float weight, bool routeSet, float expected)
        {
            Assert.Equal(expected, CabShade.Factor(mode, weight, 0.75f, routeSet), 6);
        }

        [Fact]
        public void LimitCombinesTheDayCycle()
        {
            // 時刻による上限が無く、影の倍率も 1 なら、変えません (NaN)。
            Assert.True(double.IsNaN(CabShade.Limit(double.NaN, 1f)));
            Assert.Equal(0.8, CabShade.Limit(double.NaN, 0.8f), 6);
            // 時刻による上限に掛けます: 上限 × lerp(1, CabShadowDim, 1 − 日なた)。
            Assert.Equal(0.6 * 0.75, CabShade.Limit(0.6, 0.75f), 6);
            Assert.Equal(0.6, CabShade.Limit(0.6, 1f), 6);
        }

        [Fact]
        public void RouteSetsCabWhenEitherIsDarker()
        {
            Assert.False(CabShade.RouteSetsCab(1f, 1.0));
            Assert.True(CabShade.RouteSetsCab(0.5f, 1.0));     // マップの CabIlluminance で暗くした区間です。
            Assert.True(CabShade.RouteSetsCab(1f, 0.25));      // BVE が渡そうとしている値が暗い所です。
        }

        [Fact]
        public void FollowSmoothsTheReadback()
        {
            // 時定数 0.2 秒で寄せます。1 秒で 99% 以上寄ります。
            float value = 1;
            for (int i = 0; i < 60; i++) value = CabShade.Follow(value, 0, 1 / 60f, 0.2f);
            Assert.InRange(value, 0f, 0.01f);
            Assert.Equal(0.4f, CabShade.Follow(0.4f, 1, 0, 0.2f));                 // 時間が進まなければ変えません。
            Assert.Equal(1f, CabShade.Follow(float.NaN, 1, 1 / 60f, 0.2f));        // 前の値が無ければ、すぐその値です。
            Assert.Equal(1f, CabShade.Follow(0.4f, 1, 1 / 60f, 0f));                // 時定数 0 ならすぐです。
            // 長い一時停止のあとでも、1 秒より先へは進めません (行き過ぎません)。
            float after = CabShade.Follow(0, 1, 100f, 0.2f);
            Assert.InRange(after, 0.99f, 1f);
        }

        [Fact]
        public void ShadeDoesNotAllocate()
        {
            float sink = CabShade.Factor(CabShadowMode.RouteFirst, 0.5f, 0.75f, false);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
            {
                float w = CabShade.Weight((i % 10) / 10f, 1, 0.9f, 1);
                w = CabShade.Follow(w, 0.3f, 1 / 60f, 0.2f);
                bool route = CabShade.RouteSetsCab((i % 3) / 2f, 1.0);
                sink += (float)CabShade.Limit(0.9, CabShade.Factor((CabShadowMode)(i % 3), w, 0.75f, route));
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
            Assert.False(float.IsNaN(sink));
        }

        // ---- 設定 ----

        [Fact]
        public void DefaultsFollowTheShadow()
        {
            ShadowSettings defaults = ShadowSettings.Default;
            Assert.Equal("shadow", defaults.CabShadow);
            Assert.Equal(CabShadowMode.Shadow, defaults.CabShadowMode);
            Assert.Equal(0.75f, defaults.CabShadowDim);
            Assert.True(defaults.SkyCover);
        }

        [Theory]
        [InlineData("route", CabShadowMode.Route)]
        [InlineData("Shadow", CabShadowMode.Shadow)]
        [InlineData(" ROUTEFIRST ", CabShadowMode.RouteFirst)]
        public void ReadsCabShadow(string text, CabShadowMode expected)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "CabShadow = " + text, "CabShadowDim = 0.6", "SkyCover = false" }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(expected, settings.CabShadowMode);
            Assert.Equal(CabShade.ModeName(expected), settings.CabShadow);
            Assert.Equal(0.6f, settings.CabShadowDim);
            Assert.False(settings.SkyCover);

            // 運転中の切り替え (CopyFrom) でも、列挙の値が一緒に写ります。
            var copy = ShadowSettings.Default;
            copy.CopyFrom(settings);
            Assert.Equal(expected, copy.CabShadowMode);
        }

        [Fact]
        public void RejectsUnknownCabShadow()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "CabShadow = dim", "CabShadowDim = 3" }, warnings);

            Assert.Single(warnings);
            Assert.Equal("shadow", settings.CabShadow);
            Assert.Equal(CabShadowMode.Shadow, settings.CabShadowMode);
            Assert.Equal(1f, settings.CabShadowDim);
        }

        [Fact]
        public void RuntimeChoiceOverridesTheFile()
        {
            // TS HUD の「運転台の明暗」で選んだ値は、ini の行に重ねて読み直します。
            var file = new[] { "[Shadow]", "CabShadow = route" };
            List<string> lines = ShadowSettings.Overlay(file, new[] { new KeyValuePair<string, string>("CabShadow", "routefirst") });
            ShadowSettings settings = ShadowSettings.Parse(lines, null);
            Assert.Equal(CabShadowMode.RouteFirst, settings.CabShadowMode);
            Assert.Contains("CabShadow", settings.ExplicitKeys);
        }

        [Fact]
        public void BundledIniKeepsTheDefaults()
        {
            string[] lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BveShadow.ini"));
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(lines, warnings);

            Assert.Empty(warnings);
            Assert.Equal(ShadowSettings.Default.CabShadow, settings.CabShadow);
            Assert.Equal(ShadowSettings.Default.CabShadowDim, settings.CabShadowDim);
            Assert.Equal(ShadowSettings.Default.SkyCover, settings.SkyCover);
            Assert.Contains("CabShadow", settings.ExplicitKeys);
            Assert.Contains("SkyCover", settings.ExplicitKeys);
        }
    }
}
