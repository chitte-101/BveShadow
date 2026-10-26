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
            Assert.Equal(defaults.Darkness, settings.Darkness);
            Assert.Equal(defaults.AmbientDarkness, settings.AmbientDarkness);
            Assert.Equal(defaults.ShadowTint, settings.ShadowTint);
            Assert.Equal(defaults.LightOverride, settings.LightOverride);
            Assert.Equal(defaults.LightPitch, settings.LightPitch);
            Assert.Equal(defaults.LightYaw, settings.LightYaw);
            Assert.Equal(defaults.MinBrightness, settings.MinBrightness);
            Assert.Equal(defaults.Softness, settings.Softness);
            Assert.Equal(defaults.DepthBias, settings.DepthBias);
            Assert.Equal(defaults.NormalOffset, settings.NormalOffset);
            Assert.Equal(defaults.SignalReceivesShadow, settings.SignalReceivesShadow);
            Assert.Equal(defaults.OwnTrainShadow, settings.OwnTrainShadow);
            Assert.Equal(defaults.OwnTrainLength, settings.OwnTrainLength);
            Assert.Equal(defaults.OwnTrainWidth, settings.OwnTrainWidth);
            Assert.Equal(defaults.OwnTrainHeight, settings.OwnTrainHeight);
            Assert.Equal(defaults.OwnTrainNose, settings.OwnTrainNose);
            Assert.Equal(defaults.NearExtension, settings.NearExtension);
            Assert.Equal(defaults.CasterBackDistance, settings.CasterBackDistance);
            Assert.Equal(defaults.CasterMaxHeight, settings.CasterMaxHeight);
            Assert.Equal(defaults.FadeRange, settings.FadeRange);
            Assert.Equal(defaults.ReceiverDepthBias, settings.ReceiverDepthBias);
            Assert.Equal(defaults.ReceiverSlopeBias, settings.ReceiverSlopeBias);
            Assert.Equal(defaults.AlphaThreshold, settings.AlphaThreshold);
            Assert.Equal(defaults.CutoutShadow, settings.CutoutShadow);
            Assert.Equal(defaults.CastFromTranslucent, settings.CastFromTranslucent);
            Assert.Equal(defaults.DebugView, settings.DebugView);
            Assert.Equal(defaults.ShowShadowMap, settings.ShowShadowMap);
            Assert.Equal(defaults.AutoCapture, settings.AutoCapture);
            Assert.Equal(defaults.MetricsIntervalSeconds, settings.MetricsIntervalSeconds);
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

        [Theory]
        [InlineData("20,,60")]
        [InlineData(",20,60")]
        [InlineData("20,60,")]
        [InlineData("20,NaN")]
        [InlineData("20,Infinity")]
        [InlineData("0,20")]
        [InlineData("1,2,3,4,5")]
        public void InvalidCascadeListKeepsPreviousValue(string value)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "Cascades = 10,40", "Cascades = " + value }, warnings);

            Assert.Single(warnings);
            Assert.Contains("2 行目", warnings[0]);
            Assert.Equal(new[] { 10f, 40f }, settings.CascadeDistances);
        }

        [Theory]
        [InlineData("NaN")]
        [InlineData("Infinity")]
        [InlineData("1e100")]
        public void NonFiniteSettingKeepsPreviousValue(string value)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "Strength = 0.25", "Strength = " + value }, warnings);

            Assert.Single(warnings);
            Assert.Equal(0.25f, settings.Strength);
        }

        [Theory]
        [InlineData(-1, 0)]
        [InlineData(0, 0)]
        [InlineData(10, 10)]
        [InlineData(3600, 3600)]
        [InlineData(3601, 3600)]
        public void MetricsIntervalAcceptsDisabledAndClampsRange(int value, int expected)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "MetricsIntervalSeconds = " + value }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(expected, settings.MetricsIntervalSeconds);
        }

        [Fact]
        public void CascadeListCannotBeChangedAfterParsing()
        {
            ShadowSettings settings = ShadowSettings.Parse(new[] { "Cascades = 10,40" }, null);
            Assert.Throws<NotSupportedException>(() => ((IList<float>)settings.CascadeDistances)[0] = 999);
            Assert.Throws<NotSupportedException>(() => ((IList<float>)ShadowSettings.Default.CascadeDistances)[0] = 999);
        }

        [Fact]
        public void LockedConfigurationFilesUseDefaultsAndWarn()
        {
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "Enabled = false");
                using (var lockedFile = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var settingsWarnings = new List<string>();
                    Assert.True(ShadowSettings.Load(path, settingsWarnings).Enabled);
                    Assert.Single(settingsWarnings);

                    var rulesWarnings = new List<string>();
                    Assert.Equal(0, ShadowRules.Load(path, rulesWarnings).Count);
                    Assert.Single(rulesWarnings);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    public class ShadowRulesTests
    {
        [Fact]
        public void MatchingRulesCombineWildcardAndExactNames()
        {
            var warnings = new List<string>();
            ShadowRules rules = ShadowRules.Parse(new[]
            {
                "TREE* = NoCastShadow",
                "*small = NoReceiveShadow",
                "tree_small = AlwaysCastShadow, AlwaysReceiveShadow ; コメント",
                "架線**柱 = NoShadow",
            }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(4, rules.Count);
            Assert.Equal(ShadowFlags.NoShadow | ShadowFlags.AlwaysCastShadow | ShadowFlags.AlwaysReceiveShadow, rules.GetFlags("Tree_Small"));
            Assert.Equal(ShadowFlags.NoCastShadow, rules.GetFlags("tree"));
            Assert.Equal(ShadowFlags.NoShadow, rules.GetFlags("架線柱"));
            Assert.Equal(ShadowFlags.NoShadow, rules.GetFlags("架線_複線_柱"));
            Assert.Equal(ShadowFlags.None, rules.GetFlags("other"));
            Assert.Equal(ShadowFlags.None, rules.GetFlags(null));
        }

        [Theory]
        [InlineData("  = NoShadow")]
        [InlineData("sky = ")]
        [InlineData("sky = NoCastShadow, Unknown")]
        public void MalformedRuleWarnsAndDoesNotPartiallyApply(string line)
        {
            var warnings = new List<string>();
            ShadowRules rules = ShadowRules.Parse(new[] { line, "valid = NoReceiveShadow" }, warnings);

            Assert.Single(warnings);
            Assert.Contains("1 行目", warnings[0]);
            Assert.Equal(1, rules.Count);
            Assert.Equal(ShadowFlags.None, rules.GetFlags("sky"));
            Assert.Equal(ShadowFlags.NoReceiveShadow, rules.GetFlags("valid"));
        }
    }
}
