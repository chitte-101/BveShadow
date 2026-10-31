using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Reflection;
using System.Globalization;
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
            // Preset が決める項目はコメントにしてあります。説明として書いてある値が実装と
            // ずれないよう、「; 」を外した状態でも読み込んで突き合わせます。
            string[] lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BveShadow.ini"));
            var uncommented = new List<string>();
            foreach (string line in lines)
            {
                string text = line.TrimStart();
                uncommented.Add(Regex.IsMatch(text, @"^; [A-Za-z]\w* = ") ? text.Substring(2) : line);
            }

            ShadowSettings settings = ShadowSettings.Parse(uncommented, warnings);
            ShadowSettings defaults = ShadowSettings.Default;

            Assert.Empty(warnings);
            Assert.Equal(defaults.Enabled, settings.Enabled);
            Assert.Equal(defaults.Resolution, settings.Resolution);
            Assert.Equal(defaults.CascadeDistances, settings.CascadeDistances);
            Assert.Equal(defaults.Strength, settings.Strength);
            Assert.Equal(defaults.Darkness, settings.Darkness);
            Assert.Equal(defaults.AmbientDarkness, settings.AmbientDarkness);
            Assert.Equal(defaults.ShadowNormals, settings.ShadowNormals);
            Assert.Equal(defaults.ShadowTint, settings.ShadowTint);
            Assert.Equal(defaults.LightOverride, settings.LightOverride);
            Assert.Equal(defaults.LightPitch, settings.LightPitch);
            Assert.Equal(defaults.LightYaw, settings.LightYaw);
            Assert.Equal(defaults.MinBrightness, settings.MinBrightness);
            Assert.Equal(defaults.Softness, settings.Softness);
            Assert.Equal(defaults.DepthBiasTexels, settings.DepthBiasTexels);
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
            Assert.Equal(defaults.CutoutEdge, settings.CutoutEdge);
            Assert.Equal(defaults.CutoutRender, settings.CutoutRender);
            Assert.Equal(defaults.CutoutRenderAlpha, settings.CutoutRenderAlpha);
            Assert.Equal(defaults.CutoutBleed, settings.CutoutBleed);
            Assert.Equal(defaults.GlowKeepsLight, settings.GlowKeepsLight);
            Assert.Equal(defaults.GlowThreshold, settings.GlowThreshold);
            Assert.Equal(defaults.CastFromTranslucent, settings.CastFromTranslucent);
            Assert.Equal(defaults.DebugView, settings.DebugView);
            Assert.Equal(defaults.ShowShadowMap, settings.ShowShadowMap);
            Assert.Equal(defaults.AutoCapture, settings.AutoCapture);
            Assert.Equal(defaults.MetricsIntervalSeconds, settings.MetricsIntervalSeconds);

            // [Sun] の既定は Preset = game と同じ値です。設定ファイルの説明と実装がずれないようにします。
            Assert.Equal(defaults.SunGlare, settings.SunGlare);
            Assert.Equal(defaults.Bloom, settings.Bloom);
            Assert.Equal(defaults.BloomThreshold, settings.BloomThreshold);
            Assert.Equal(defaults.BloomSize, settings.BloomSize);
            Assert.Equal(defaults.ShadowCrush, settings.ShadowCrush);
            Assert.Equal(defaults.GlareCrush, settings.GlareCrush);
            Assert.Equal(defaults.GlareContrast, settings.GlareContrast);
            Assert.Equal(defaults.Whiteout, settings.Whiteout);
            Assert.Equal(defaults.WhiteoutAngle, settings.WhiteoutAngle);
            Assert.Equal(defaults.WhiteoutColor, settings.WhiteoutColor);
            Assert.Equal(defaults.SunDisc, settings.SunDisc);
            Assert.Equal(defaults.SunDiscSize, settings.SunDiscSize);
            Assert.Equal(defaults.StarRays, settings.StarRays);
            Assert.Equal(defaults.StarIntensity, settings.StarIntensity);
            Assert.Equal(defaults.StarLength, settings.StarLength);
            Assert.Equal(defaults.StarSharpness, settings.StarSharpness);
            Assert.Equal(defaults.StarAspect, settings.StarAspect);
            Assert.Equal(defaults.LensFlare, settings.LensFlare);
            Assert.Equal(defaults.LensFlareAngle, settings.LensFlareAngle);
            Assert.Equal(defaults.Twinkle, settings.Twinkle);
            Assert.Equal(defaults.Contrast, settings.Contrast);
            Assert.Equal(defaults.Brightness, settings.Brightness);
            Assert.Equal(defaults.Saturation, settings.Saturation);
            Assert.Equal(defaults.Lift, settings.Lift);
            Assert.Equal(defaults.WarmCool, settings.WarmCool);
            Assert.Equal(defaults.Vignette, settings.Vignette);

            // 前照灯と車両の灯火 (車両の仕様 11.1) です。
            Assert.Equal(defaults.HeadlightColor, settings.HeadlightColor);
            Assert.Equal(defaults.HeadlightKelvin, settings.HeadlightKelvin);
            Assert.Equal(defaults.VehicleProfile, settings.VehicleProfile);
            Assert.Equal(defaults.VehiclePanelHide, settings.VehiclePanelHide);
            Assert.Equal(defaults.HeadlightControl, settings.HeadlightControl);
            Assert.Equal(defaults.VehicleLamps, settings.VehicleLamps);
            Assert.Equal(defaults.VehicleOrigin, settings.VehicleOrigin);
            Assert.Equal(defaults.VehicleProfileKey, settings.VehicleProfileKey);
            Assert.Equal(defaults.VehicleDebug, settings.VehicleDebug);
            foreach (string key in new[] { "HeadlightColor", "VehicleProfile", "VehiclePanelHide", "HeadlightControl", "VehicleLamps", "VehicleOrigin", "VehicleProfileKey", "VehicleDebug" })
                Assert.Contains(key, settings.ExplicitKeys);
            // 確かめるためだけの隠しキーは、配る ini に書きません。
            Assert.DoesNotContain("VehiclePanelHideMethod", settings.ExplicitKeys);
        }

        [Fact]
        public void VehicleLightKeysHaveTheirDefaults()
        {
            ShadowSettings defaults = ShadowSettings.Default;
            Assert.Equal("on", defaults.VehicleProfile);
            Assert.Equal("auto", defaults.VehiclePanelHide);
            Assert.Equal("auto", defaults.HeadlightControl);
            Assert.False(defaults.HeadlightControlByBveShadow);
            Assert.True(defaults.VehicleLamps);
            Assert.Equal("auto", defaults.VehicleOrigin);
            Assert.Equal("none", defaults.VehicleProfileKey);
            Assert.Equal(0, defaults.VehicleProfileKeyCode);
            Assert.False(defaults.VehicleDebug);
            Assert.Equal("hook", defaults.VehiclePanelHideMethod);
            // 前照灯の色の既定は auto で、車両の指定に色が無ければハロゲン (3400 K) です。
            Assert.Equal("auto", defaults.HeadlightColor);
            Assert.True(defaults.HeadlightColorAuto);
            Assert.Equal(3400f, defaults.HeadlightKelvin);
        }

        [Fact]
        public void ParsesVehicleLightKeys()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[]
            {
                "VehicleProfile = USER",
                "VehiclePanelHide = Profile",
                "HeadlightControl = BveShadow",
                "VehicleLamps = false",
                "VehicleOrigin = ViewPoint",
                "VehicleProfileKey = Ctrl+Shift+V",
                "VehicleDebug = true",
                "VehiclePanelHideMethod = list",
                "HeadlightColor = hid",
            }, warnings);

            Assert.Empty(warnings);
            Assert.Equal("user", settings.VehicleProfile);
            Assert.Equal("profile", settings.VehiclePanelHide);
            Assert.Equal("bveshadow", settings.HeadlightControl);
            Assert.True(settings.HeadlightControlByBveShadow);
            Assert.False(settings.VehicleLamps);
            Assert.Equal("viewpoint", settings.VehicleOrigin);
            Assert.Equal("Ctrl+Shift+V", settings.VehicleProfileKey);
            Assert.Equal((int)'V', settings.VehicleProfileKeyCode);
            Assert.True(settings.VehicleProfileKeyCtrl && settings.VehicleProfileKeyShift && !settings.VehicleProfileKeyAlt);
            Assert.True(settings.VehicleDebug);
            Assert.Equal("list", settings.VehiclePanelHideMethod);
            Assert.False(settings.HeadlightColorAuto);
            Assert.Equal(4300f, settings.HeadlightKelvin);

            // 値を書いていないキーの行 (VehicleProfileKey =) は none と同じです。
            ShadowSettings empty = ShadowSettings.Parse(new[] { "VehicleProfileKey =" }, warnings);
            Assert.Empty(warnings);
            Assert.Equal("none", empty.VehicleProfileKey);
            Assert.Equal(0, empty.VehicleProfileKeyCode);

            // 古い ini の halogen はそのままハロゲンで、車両の色は使いません。
            ShadowSettings halogen = ShadowSettings.Parse(new[] { "HeadlightColor = halogen" }, warnings);
            Assert.False(halogen.HeadlightColorAuto);
            Assert.Equal(3400f, halogen.HeadlightKelvin);
            ShadowSettings auto = ShadowSettings.Parse(new[] { "HeadlightColor = led", "HeadlightColor = AUTO" }, warnings);
            Assert.True(auto.HeadlightColorAuto);
            Assert.Equal(3400f, auto.HeadlightKelvin);
        }

        [Theory]
        [InlineData("VehicleProfile = maybe")]
        [InlineData("VehiclePanelHide = on")]
        [InlineData("HeadlightControl = plugin")]
        [InlineData("VehicleLamps = sometimes")]
        [InlineData("VehicleOrigin = eye")]
        [InlineData("VehiclePanelHideMethod = patch")]
        [InlineData("VehicleDebug = 2")]
        public void UnknownVehicleLightValuesWarnAndKeepTheDefault(string line)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { line }, warnings);
            Assert.Single(warnings);
            ShadowSettings defaults = ShadowSettings.Default;
            Assert.Equal(defaults.VehicleProfile, settings.VehicleProfile);
            Assert.Equal(defaults.VehiclePanelHide, settings.VehiclePanelHide);
            Assert.Equal(defaults.HeadlightControl, settings.HeadlightControl);
            Assert.Equal(defaults.VehicleLamps, settings.VehicleLamps);
            Assert.Equal(defaults.VehicleOrigin, settings.VehicleOrigin);
            Assert.Equal(defaults.VehiclePanelHideMethod, settings.VehiclePanelHideMethod);
            Assert.Equal(defaults.VehicleDebug, settings.VehicleDebug);
        }

        [Fact]
        public void VehicleLightKeysSurviveCopyFrom()
        {
            // 運転中の切り替え (CopyFrom) でも、車両の灯火のキーが写ります。
            ShadowSettings source = ShadowSettings.Parse(new[] { "VehicleProfile = off", "VehicleOrigin = ini", "VehiclePanelHideMethod = list", "VehicleProfileKey = F8" }, null);
            ShadowSettings target = ShadowSettings.Default;
            target.CopyFrom(source);
            Assert.Equal("off", target.VehicleProfile);
            Assert.Equal("ini", target.VehicleOrigin);
            Assert.Equal("list", target.VehiclePanelHideMethod);
            Assert.Equal(0x77, target.VehicleProfileKeyCode);
        }

        [Theory]
        // 春分の東京では、正午の太陽はおよそ 54 度の高さに来ます。
        [InlineData(12.0, 0.0, 54.3, 180.0)]
        // 夏至の正午は真上に近づきます。
        [InlineData(12.0, 23.44, 77.7, 180.0)]
        // 冬至の正午は低いままです。
        [InlineData(12.0, -23.44, 30.9, 180.0)]
        // 朝は東、夕方は西にあります。
        [InlineData(7.0, 0.0, 12.1, 98.9)]
        [InlineData(17.0, 0.0, 12.1, 261.1)]
        public void ComputesSunPath(double hours, double declination, double elevation, double azimuth)
        {
            SunPath.Compute(hours, declination, 35.7, out double gotElevation, out double gotAzimuth);

            Assert.Equal(elevation, gotElevation, 1);
            Assert.Equal(azimuth, gotAzimuth, 1);
        }

        [Fact]
        public void SunPathRisesAndSetsThroughTheDay()
        {
            // 一日を通して、正午に最も高くなることを確かめます。
            double best = -90;
            double bestHour = 0;
            for (double h = 4; h <= 20; h += 0.25)
            {
                SunPath.Compute(h, 0, 35.7, out double elevation, out _);
                if (elevation > best) { best = elevation; bestHour = h; }
            }

            Assert.Equal(12.0, bestHour, 1);

            // 朝より夕方のほうが西寄りになります。
            SunPath.Compute(8, 0, 35.7, out _, out double morning);
            SunPath.Compute(16, 0, 35.7, out _, out double evening);
            Assert.True(morning < 180 && evening > 180, $"朝 {morning:0.#} 度 / 夕方 {evening:0.#} 度");
        }

        [Fact]
        public void ReadmeTableMatchesDefaults()
        {
            // 設定表の初期値が実装とずれると、読んだ人がそのまま書き写して別の絵になります。
            string path = Path.Combine(AppContext.BaseDirectory, "README.md");
            string[] lines = File.ReadAllLines(path);

            ShadowSettings defaults = ShadowSettings.Default;
            Type type = typeof(ShadowSettings);
            var mismatches = new List<string>();
            int checkedCount = 0;

            foreach (string line in lines)
            {
                Match row = Regex.Match(line, @"^\| `(\w+)`[^|]*\| `([^`]+)` \|");
                if (!row.Success) continue;

                PropertyInfo property = type.GetProperty(row.Groups[1].Value);
                if (property is null) continue;

                string written = row.Groups[2].Value;
                object actual = property.GetValue(defaults);
                checkedCount++;

                if (actual is float auto && float.IsNaN(auto))
                {
                    // NaN は auto (路線の指定に従う) です (TunnelAmbient)。
                    if (!string.Equals(written, "auto", StringComparison.OrdinalIgnoreCase)) mismatches.Add($"{property.Name}: README {written} / 実装 auto");
                }
                else if (actual is float number)
                {
                    if (!float.TryParse(written, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
                        || Math.Abs(parsed - number) > 1e-6f)
                    {
                        mismatches.Add($"{property.Name}: README {written} / 実装 {number}");
                    }
                }
                else if (actual is System.Collections.Generic.IReadOnlyList<int> list)
                {
                    // 整数の並びは「1, 1, 2, 4」の形で書いてあります。
                    string expected = string.Join(", ", list);
                    if (!string.Equals(expected, written, StringComparison.Ordinal)) mismatches.Add($"{property.Name}: README {written} / 実装 {expected}");
                }
                else if (actual is System.Collections.Generic.IReadOnlyList<float> floats)
                {
                    // 小数の並びも「1.1, 1.2, 1.25」の形で書いてあります。
                    string expected = string.Join(", ", System.Linq.Enumerable.Select(floats, v => v.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    if (!string.Equals(expected, written, StringComparison.Ordinal)) mismatches.Add($"{property.Name}: README {written} / 実装 {expected}");
                }
                else if (actual is Vector3 color)
                {
                    // 色は「1, 0.97, 0.92」の形で書いてあります。
                    string[] parts = written.Split(',');
                    bool same = parts.Length == 3
                        && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r)
                        && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float g)
                        && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float b)
                        && Math.Abs(r - color.X) < 1e-6f && Math.Abs(g - color.Y) < 1e-6f && Math.Abs(b - color.Z) < 1e-6f;
                    if (!same) mismatches.Add($"{property.Name}: README {written} / 実装 {color}");
                }
                else if (!string.Equals(Convert.ToString(actual, CultureInfo.InvariantCulture), written,
                    StringComparison.OrdinalIgnoreCase))
                {
                    mismatches.Add($"{property.Name}: README {written} / 実装 {actual}");
                }
            }

            Assert.True(checkedCount > 20, $"README の設定表を読み取れていません ({checkedCount} 件)。");
            Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
        }

        [Theory]
        [InlineData("match", CutoutEdgeMode.Match)]
        [InlineData("HARD", CutoutEdgeMode.Hard)]
        [InlineData("legacy", CutoutEdgeMode.Legacy)]
        public void ParsesCutoutEdge(string text, CutoutEdgeMode expected)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "CutoutEdge = " + text }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(expected, settings.CutoutEdge);
        }

        [Theory]
        [InlineData("bve", CutoutRenderMode.Bve)]
        [InlineData("CLIP", CutoutRenderMode.Clip)]
        [InlineData("all", CutoutRenderMode.All)]
        public void ParsesCutoutRender(string text, CutoutRenderMode expected)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "CutoutRender = " + text }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(expected, settings.CutoutRender);
        }

        [Fact]
        public void RejectsUnknownCutoutRender()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "CutoutRender = soft" }, warnings);

            Assert.Single(warnings);
            Assert.Equal(CutoutRenderMode.Clip, settings.CutoutRender);
        }

        [Fact]
        public void RejectsUnknownCutoutEdge()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "CutoutEdge = soft" }, warnings);

            Assert.Single(warnings);
            Assert.Equal(CutoutEdgeMode.Match, settings.CutoutEdge);
        }

        [Fact]
        public void GlowShareProtectsSelfLitSurfaces()
        {
            // 自分では光らない面です。守りません。
            Assert.Equal(0, LightingModel.GlowShare(Vector3.Zero, new Vector3(1, 1, 1), 0.5f), 4);

            // 光りきっている面です。蛍光灯や信号の現示がこれに当たります。
            Assert.Equal(1, LightingModel.GlowShare(new Vector3(1, 1, 1), new Vector3(1, 1, 1), 0.5f), 4);

            // 少しだけ発光している面は、しきい値を超えるまで守りません。
            Assert.Equal(0, LightingModel.GlowShare(new Vector3(0.3f, 0.3f, 0.3f), new Vector3(1, 1, 1), 0.5f), 4);

            // しきい値と 1 の間はなだらかに移ります。
            Assert.Equal(0.5f, LightingModel.GlowShare(new Vector3(0.75f, 0.75f, 0.75f), new Vector3(1, 1, 1), 0.5f), 4);

            // 真っ暗な面でゼロ除算しません。
            Assert.Equal(0, LightingModel.GlowShare(Vector3.Zero, Vector3.Zero, 0.5f), 4);
        }

        [Theory]
        [InlineData("Ctrl+S", 0x53, true, false, false)]
        [InlineData("ctrl + s", 0x53, true, false, false)]
        [InlineData("Shift+F5", 0x74, false, true, false)]
        [InlineData("F9", 0x78, false, false, false)]
        [InlineData("Alt+Shift+K", 0x4B, false, true, true)]
        [InlineData("none", 0, false, false, false)]
        [InlineData("", 0x53, true, false, false)]
        public void ParsesToggleKey(string text, int code, bool ctrl, bool shift, bool alt)
        {
            var lines = new List<string> { "[Shadow]" };
            if (text.Length > 0) lines.Add("ToggleKey = " + text);

            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(lines, warnings);

            Assert.Empty(warnings);
            Assert.Equal(code, settings.ToggleKeyCode);
            Assert.Equal(ctrl, settings.ToggleKeyCtrl);
            Assert.Equal(shift, settings.ToggleKeyShift);
            Assert.Equal(alt, settings.ToggleKeyAlt);
        }

        [Theory]
        [InlineData("low", 3, 120f)]
        [InlineData("medium", 3, 200f)]
        [InlineData("high", 4, 450f)]
        [InlineData("ultra", 4, 600f)]
        public void QualityLevelsSetPerformanceKnobs(string quality, int cascades, float farthest)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "Quality = " + quality }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(quality, settings.Quality);
            Assert.Equal(cascades, settings.CascadeDistances.Count);
            Assert.Equal(farthest, settings.CascadeDistances[cascades - 1]);
            Assert.Equal(cascades, settings.CascadeUpdateInterval.Count);
            Assert.Equal(cascades, settings.StaticCacheMargin.Count);
        }

        [Fact]
        public void ExplicitKeysOverrideQuality()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "Cascades = 30, 90", "Quality = low" }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(new[] { 30f, 90f }, settings.CascadeDistances);
            // 書いていない項目は段階のままです。
            Assert.Equal(3f, settings.ReceiverMinPixels);
        }

        [Fact]
        public void RouteWeatherChangesNothing()
        {
            var warnings = new List<string>();
            ShadowSettings route = ShadowSettings.Parse(new[] { "[Shadow]", "Weather = route", "Strength = 0.8" }, warnings);
            ShadowSettings plain = ShadowSettings.Parse(new[] { "[Shadow]", "Strength = 0.8" }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(WeatherKind.Route, route.Weather);
            Assert.Equal(plain.Strength, route.Strength);
            Assert.Equal(plain.Darkness, route.Darkness);
            Assert.Equal(System.Numerics.Vector3.One, route.WeatherDiffuseGain);
            Assert.Equal(System.Numerics.Vector3.One, route.WeatherAmbientGain);
        }

        [Fact]
        public void OvercastScalesTheUsersOwnValues()
        {
            // 天候は個別の指定のあとに倍率として掛けるので、書いた順に関係なく、書いた値からの倍率になります。
            var warnings = new List<string>();
            ShadowSettings overcast = ShadowSettings.Parse(new[] { "[Shadow]", "Weather = overcast", "Strength = 0.8", "Whiteout = 0.4" }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(WeatherKind.Overcast, overcast.Weather);
            Assert.Equal(0.8f * 0.85f, overcast.Strength, 4);
            Assert.Equal(0.4f * 0.15f, overcast.Whiteout, 4);
            Assert.True(overcast.WeatherDiffuseGain.X < 1f);
            Assert.True(overcast.WeatherAmbientGain.X < 1f);
            Assert.True(overcast.WeatherLightTilt > 0.5f);
        }

        [Fact]
        public void ClearStrengthensDirectLight()
        {
            var warnings = new List<string>();
            ShadowSettings clear = ShadowSettings.Parse(new[] { "[Shadow]", "Weather = clear" }, warnings);

            Assert.Empty(warnings);
            Assert.True(clear.WeatherDiffuseGain.Y > 1f);
            Assert.True(clear.WeatherAmbientGain.Y < 1f);
            Assert.True(clear.Darkness >= ShadowSettings.Default.Darkness);
        }

        [Fact]
        public void WeatherOverrideAndCopyFromSwitchAtRuntime()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "Weather = route", "Strength = 0.8" }, warnings);
            ShadowSettings switched = ShadowSettings.Parse(settings.SourceLines, warnings, "overcast");
            settings.CopyFrom(switched);

            Assert.Empty(warnings);
            Assert.Equal(WeatherKind.Overcast, settings.Weather);
            Assert.Equal(0.8f * 0.85f, settings.Strength, 4);
            Assert.Equal(WeatherKind.Clear, ShadowSettings.NextWeather(WeatherKind.Route));
            Assert.Equal(WeatherKind.Overcast, ShadowSettings.NextWeather(WeatherKind.Clear));
            Assert.Equal(WeatherKind.Route, ShadowSettings.NextWeather(WeatherKind.Overcast));
        }

        [Fact]
        public void UnknownWeatherWarns()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "Weather = rainy" }, warnings);

            Assert.Single(warnings);
            Assert.Equal(WeatherKind.Route, settings.Weather);
        }

        [Fact]
        public void DefaultsMatchMediumQuality()
        {
            // 既定は medium です。各項目の初期値が段階の値とずれると、Quality を書いたときだけ絵が変わります。
            var warnings = new List<string>();
            ShadowSettings medium = ShadowSettings.Parse(new[] { "[Shadow]", "Quality = medium" }, warnings);
            ShadowSettings defaults = ShadowSettings.Default;

            Assert.Empty(warnings);
            Assert.Equal("medium", defaults.Quality);
            Assert.Equal(medium.CascadeDistances, defaults.CascadeDistances);
            Assert.Equal(medium.CascadeUpdateInterval, defaults.CascadeUpdateInterval);
            Assert.Equal(medium.ReceiverMinPixels, defaults.ReceiverMinPixels);
            Assert.Equal(medium.AoDistance, defaults.AoDistance);
            Assert.Equal(medium.StaticCacheMargin, defaults.StaticCacheMargin);
        }

        [Fact]
        public void UnknownQualityWarns()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Shadow]", "Quality = extreme" }, warnings);

            Assert.Single(warnings);
            Assert.Equal("medium", settings.Quality);
        }

        [Theory]
        [InlineData("off")]
        [InlineData("natural")]
        [InlineData("real")]
        [InlineData("game")]
        [InlineData("cinema")]
        [InlineData("photo")]
        [InlineData("overcast")]
        [InlineData("sunset")]
        [InlineData("night")]
        [InlineData("clear-spring")]
        [InlineData("clear-summer")]
        [InlineData("clear-autumn")]
        [InlineData("clear-winter")]
        [InlineData("strong")]
        public void PresetsAreKnownAndDiffer(string preset)
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "[Sun]", "Preset = " + preset }, warnings);

            Assert.Empty(warnings);
            Assert.InRange(settings.Bloom, 0, 3);
            Assert.InRange(settings.GlareCrush, 0, 2);

            // natural は既定そのものです。それ以外は、どれかのつまみが違っていなければ選ぶ意味がありません。
            if (preset == "natural") return;
            ShadowSettings defaults = ShadowSettings.Default;
            Assert.True(
                settings.Bloom != defaults.Bloom
                || settings.Contrast != defaults.Contrast
                || settings.Saturation != defaults.Saturation
                || settings.GlareCrush != defaults.GlareCrush
                || settings.Whiteout != defaults.Whiteout
                || settings.SunSeason != defaults.SunSeason,
                $"Preset の {preset} が既定と同じ見た目です。");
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

        [Fact]
        public void MaterialRulesApplyOnlyToListedMaterials()
        {
            // RailSim と同じく、材質番号は 0 から数え、カンマで並べます。
            var warnings = new List<string>();
            ShadowRules rules = ShadowRules.Parse(new[]
            {
                "lamp*[1, 3] = LightSource",
                "pole = NotLightSource",
                "halo[0] = Transparent",
                "train_body[2] = AlphaZeroTest, NoCastShadow",
            }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(ShadowFlags.None, rules.GetFlags("lamp_a"));
            Assert.Equal(ShadowFlags.LightSource, rules.GetFlags("lamp_a", 1));
            Assert.Equal(ShadowFlags.LightSource, rules.GetFlags("LAMP_B", 3));
            Assert.Equal(ShadowFlags.None, rules.GetFlags("lamp_a", 0));
            Assert.Equal(ShadowFlags.NotLightSource, rules.GetFlags("pole"));
            Assert.Equal(ShadowFlags.NotLightSource, rules.GetFlags("pole", 7));
            Assert.Equal(ShadowFlags.Transparent | ShadowFlags.NoShadow, rules.GetFlags("halo", 0));
            Assert.Equal(ShadowFlags.None, rules.GetFlags("halo", 1));
            Assert.Equal(ShadowFlags.AlphaZeroTest | ShadowFlags.NoCastShadow, rules.GetFlags("train_body", 2));
            Assert.True(rules.HasTransparent);
        }

        [Fact]
        public void WholeModelFlagsAreNotReportedPerMaterial()
        {
            // 硬く抜く指定はモデル全体にしか効かないので、面ごとの問い合わせには出しません。
            var warnings = new List<string>();
            ShadowRules rules = ShadowRules.Parse(new[] { "fence = HardCutout, NoReceiveShadow" }, warnings);

            Assert.Empty(warnings);
            Assert.Equal(ShadowFlags.HardCutout | ShadowFlags.NoReceiveShadow, rules.GetFlags("fence"));
            Assert.Equal(ShadowFlags.NoReceiveShadow, rules.GetFlags("fence", 0));
            Assert.False(rules.HasTransparent);
        }

        [Theory]
        [InlineData("lamp[] = LightSource")]
        [InlineData("lamp[a] = LightSource")]
        [InlineData("lamp[-1] = LightSource")]
        [InlineData("lamp[0,] = LightSource")]
        [InlineData("lamp[0] = HardCutout")]
        [InlineData("[0] = LightSource")]
        public void MalformedMaterialRuleWarns(string line)
        {
            var warnings = new List<string>();
            ShadowRules rules = ShadowRules.Parse(new[] { line }, warnings);

            Assert.Single(warnings);
            Assert.Equal(0, rules.Count);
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
