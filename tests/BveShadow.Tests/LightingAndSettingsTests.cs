using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    public class LightingModelTests
    {
        private static readonly Vector3 Base = new Vector3(0.3f);
        private static readonly Vector3 Direct = new Vector3(0.7f);

        [Fact]
        public void SunlitSurfaceIsUnchanged()
        {
            Assert.Equal(Vector3.One, LightingModel.ShadowFactor(Base, Direct, 0.8f, 1, 1));
        }

        [Fact]
        public void FullShadowLeavesOnlyAmbient()
        {
            Vector3 factor = LightingModel.ShadowFactor(Base, Direct, 1, 0, 1);
            Assert.Equal(0.3f, factor.X, 5);
        }

        [Fact]
        public void StrengthScalesBlockedLight()
        {
            // 0.3 + 0.7 × (1 - 0.5) = 0.65
            Vector3 factor = LightingModel.ShadowFactor(Base, Direct, 1, 0, 0.5f);
            Assert.Equal(0.65f, factor.X, 5);
        }

        [Fact]
        public void SurfaceFacingAwayFromLightIsUnchanged()
        {
            Assert.Equal(Vector3.One, LightingModel.ShadowFactor(Base, Direct, -0.4f, 0, 1));
        }

        [Fact]
        public void SaturatedLightingIsHandledLikeFixedFunction()
        {
            // 固定機能は照明結果を 1 で頭打ちにします。0.6 + 0.9 = 1.5 → 1、影では 0.6。
            Vector3 factor = LightingModel.ShadowFactor(new Vector3(0.6f), new Vector3(0.9f), 1, 0, 1);
            Assert.Equal(0.6f, factor.X, 5);
        }

        [Fact]
        public void EmissiveSurfaceIsNotDarkened()
        {
            Vector3 baseTerm = LightingModel.BaseTerm(Vector3.One, new Vector3(0.5f), new Vector3(0.2f), new Vector3(0.1f));
            Vector3 factor = LightingModel.ShadowFactor(baseTerm, Direct, 1, 0, 1);
            Assert.Equal(Vector3.One, factor);
        }

        [Fact]
        public void FogBringsFactorBackToOne()
        {
            Vector3 factor = new Vector3(0.4f);
            Assert.Equal(0.4f, LightingModel.ApplyFade(factor, 1).X, 5);
            Assert.Equal(Vector3.One, LightingModel.ApplyFade(factor, 0));
            Assert.Equal(0.7f, LightingModel.ApplyFade(factor, 0.5f).X, 5);
        }

        [Fact]
        public void LinearFogVisibility()
        {
            Assert.Equal(1f, LightingModel.LinearFogVisibility(10, 50, 150));
            Assert.Equal(0.5f, LightingModel.LinearFogVisibility(100, 50, 150), 5);
            Assert.Equal(0f, LightingModel.LinearFogVisibility(200, 50, 150));
            Assert.Equal(1f, LightingModel.LinearFogVisibility(200, 0, 0));
        }
    }

    public class ShadowSettingsTests
    {
        [Fact]
        public void BundledIniMatchesDefaults()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Load(Path.Combine(AppContext.BaseDirectory, "BveShadow.ini"), warnings);
            ShadowSettings defaults = ShadowSettings.Default;

            Assert.Empty(warnings);
            Assert.Equal(defaults.Enabled, settings.Enabled);
            Assert.Equal(defaults.Resolution, settings.Resolution);
            Assert.Equal(defaults.CascadeDistances, settings.CascadeDistances);
            Assert.Equal(defaults.Strength, settings.Strength);
            Assert.Equal(defaults.Softness, settings.Softness);
            Assert.Equal(defaults.DepthBias, settings.DepthBias);
            Assert.Equal(defaults.NormalOffset, settings.NormalOffset);
            Assert.Equal(defaults.CasterBackDistance, settings.CasterBackDistance);
            Assert.Equal(defaults.FadeRange, settings.FadeRange);
            Assert.Equal(defaults.ReceiverDepthBias, settings.ReceiverDepthBias);
            Assert.Equal(defaults.ReceiverSlopeBias, settings.ReceiverSlopeBias);
            Assert.Equal(defaults.AlphaThreshold, settings.AlphaThreshold);
            Assert.Equal(defaults.CastFromTranslucent, settings.CastFromTranslucent);
            Assert.Equal(defaults.DebugView, settings.DebugView);
            Assert.Equal(defaults.ShowShadowMap, settings.ShowShadowMap);
            Assert.Equal(defaults.AutoCapture, settings.AutoCapture);
        }

        [Fact]
        public void ParsesValuesAndComments()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[]
            {
                "[Shadow]",
                "Enabled = off ; コメント",
                "resolution=1024",
                "Cascades = 10, 40.5, 120, 400",
                "# 行全体のコメント",
                "Strength = 1.5",
            }, warnings);

            Assert.Empty(warnings);
            Assert.False(settings.Enabled);
            Assert.Equal(1024, settings.Resolution);
            Assert.Equal(new[] { 10f, 40.5f, 120f, 400f }, settings.CascadeDistances);
            Assert.Equal(1f, settings.Strength);
        }

        [Fact]
        public void InvalidValuesKeepDefaultsAndWarn()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[]
            {
                "Cascades = 60, 20",
                "Resolution = big",
                "Unknown = 1",
                "no separator",
            }, warnings);

            Assert.Equal(4, warnings.Count);
            Assert.Equal(ShadowSettings.Default.CascadeDistances, settings.CascadeDistances);
            Assert.Equal(ShadowSettings.Default.Resolution, settings.Resolution);
        }

        [Fact]
        public void ClampsResolution()
        {
            ShadowSettings settings = ShadowSettings.Parse(new[] { "Resolution = 100000" }, null);
            Assert.Equal(4096, settings.Resolution);
        }
    }
}
