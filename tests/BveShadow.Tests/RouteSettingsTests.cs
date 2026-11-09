using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

using BveShadow.Core;
using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>試験の土台 (ProfileTestBase と、出力フォルダーへ写したファイル) が使えることを確かめます。</summary>
    public class ProfileFoundationTests : ProfileTestBase
    {
        [Fact]
        public void Cp932IsAvailable()
        {
            // 路線のファイルの多くは Shift_JIS です。.NET 8 でも読めるように、土台で登録してあります。
            Encoding sjis = Encoding.GetEncoding(932);
            byte[] bytes = sjis.GetBytes("浅草線");

            Assert.Equal(6, bytes.Length);
            Assert.Equal("浅草線", sjis.GetString(bytes));
        }

        [Fact]
        public void FixturesAreCopied()
        {
            Assert.True(File.Exists(FixturePath("X", "inline_and_reference.x")));
            Assert.True(File.Exists(FixturePath("X", "binary_header.x")));

            // Shift_JIS で書いた .x は、cp932 で読めばテクスチャの名前がそのまま出ます。
            string text = Encoding.GetEncoding(932).GetString(File.ReadAllBytes(FixturePath("X", "cp932_texture.x")));
            Assert.Contains("\"照明.dds\"", text);
            Assert.Contains("\r\n", text);
        }

        [Fact]
        public void SettingsSourceIsCopied()
        {
            Assert.Contains("private bool Apply(string key, string value)", File.ReadAllText(SettingsSourcePath));
        }
    }

    public class RouteSettingsTests : ProfileTestBase
    {
        [Fact]
        public void TunnelLightingAndAmbientDefaultToAuto()
        {
            ShadowSettings defaults = ShadowSettings.Default;

            Assert.Equal("auto", defaults.TunnelLighting);
            Assert.True(defaults.TunnelAmbientIsAuto);
            Assert.True(float.IsNaN(defaults.TunnelAmbient));
            Assert.Equal(0.35f, defaults.TunnelAmbientOrDefault);
            Assert.Equal(0, defaults.IniVersion);
            Assert.Empty(defaults.ExplicitKeys);
            Assert.Empty(defaults.LegacyTemplateNotes);
        }

        [Fact]
        public void ParsesAutoRouteAndDark()
        {
            var warnings = new List<string>();
            ShadowSettings auto = ShadowSettings.Parse(new[] { "IniVersion = 2", "TunnelLighting = AUTO", "TunnelAmbient = auto" }, warnings);
            ShadowSettings route = ShadowSettings.Parse(new[] { "IniVersion = 2", "TunnelLighting = route", "TunnelAmbient = 0.2" }, warnings);
            ShadowSettings dark = ShadowSettings.Parse(new[] { "TunnelLighting = dark", "TunnelAmbient = 1.5" }, warnings);

            Assert.Empty(warnings);
            Assert.Equal("auto", auto.TunnelLighting);
            Assert.True(auto.TunnelAmbientIsAuto);
            Assert.Equal("route", route.TunnelLighting);
            Assert.Equal(0.2f, route.TunnelAmbient, 4);
            Assert.False(route.TunnelAmbientIsAuto);
            Assert.Equal("dark", dark.TunnelLighting);
            Assert.Equal(1f, dark.TunnelAmbient);
        }

        [Fact]
        public void UnknownTunnelLightingIsAWarning()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "TunnelLighting = bright" }, warnings);

            Assert.Single(warnings);
            Assert.Equal("auto", settings.TunnelLighting);
            Assert.DoesNotContain("TunnelLighting", settings.ExplicitKeys);
        }

        [Fact]
        public void OldTemplateValuesAreReadAsAuto()
        {
            // 今までのひな形には TunnelLighting = route と TunnelAmbient = 0.35 が書いてありました。利用者が選んだ値ではないとみなします。
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "TunnelLighting = route", "TunnelAmbient = 0.35   ; 説明" }, warnings);

            Assert.Empty(warnings);
            Assert.Equal("auto", settings.TunnelLighting);
            Assert.True(settings.TunnelAmbientIsAuto);
            Assert.Equal(2, settings.LegacyTemplateNotes.Count);
            Assert.Contains(settings.LegacyTemplateNotes, note => note.Contains("TunnelLighting = route を auto として読みました"));
            Assert.DoesNotContain("TunnelLighting", settings.ExplicitKeys);
            Assert.DoesNotContain("TunnelAmbient", settings.ExplicitKeys);
        }

        [Fact]
        public void IniVersion2KeepsTheTemplateValues()
        {
            ShadowSettings settings = ShadowSettings.Parse(new[] { "TunnelLighting = route", "TunnelAmbient = 0.35", "IniVersion = 2" }, null);

            Assert.Equal(2, settings.IniVersion);
            Assert.Equal("route", settings.TunnelLighting);
            Assert.Equal(0.35f, settings.TunnelAmbient, 4);
            Assert.Empty(settings.LegacyTemplateNotes);
            Assert.Contains("tunnellighting", settings.ExplicitKeys);
        }

        [Fact]
        public void OldTemplateWithOtherValuesIsKept()
        {
            // ひな形と違う値は、古い ini でも利用者が選んだ値です。
            ShadowSettings settings = ShadowSettings.Parse(new[] { "TunnelLighting = dark", "TunnelAmbient = 0.2" }, null);

            Assert.Equal("dark", settings.TunnelLighting);
            Assert.Equal(0.2f, settings.TunnelAmbient, 4);
            Assert.Empty(settings.LegacyTemplateNotes);
        }

        [Fact]
        public void RuntimeChoiceOfRouteIsNotReadAsTemplate()
        {
            string[] file = { "TunnelLighting = route", "TunnelAmbient = 0.35" };

            // 運転中 (TS HUD) に「路線のまま」を選んだら、古い ini でも route のままです。
            List<string> chosen = ShadowSettings.Overlay(file, new[] { new KeyValuePair<string, string>("TunnelLighting", "route") });
            ShadowSettings settings = ShadowSettings.Parse(chosen, null);
            Assert.Equal("route", settings.TunnelLighting);
            Assert.Contains("TunnelLighting", settings.ExplicitKeys);
            // ファイルに残った TunnelAmbient = 0.35 は、ひな形の値として読み替えます。
            Assert.True(settings.TunnelAmbientIsAuto);

            // ほかの項目を変えただけなら、ファイルのひな形の値は読み替えたままです。
            List<string> other = ShadowSettings.Overlay(file, new[] { new KeyValuePair<string, string>("AmbientOcclusion", "0") });
            ShadowSettings otherSettings = ShadowSettings.Parse(other, null);
            Assert.Equal("auto", otherSettings.TunnelLighting);
            Assert.Contains("AmbientOcclusion", otherSettings.ExplicitKeys);
        }

        [Fact]
        public void BundledIniFollowsTheRouteProfile()
        {
            string[] lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BveShadow.ini"));
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(lines, warnings);

            Assert.Empty(warnings);
            Assert.Equal("auto", settings.TunnelLighting);
            Assert.True(settings.TunnelAmbientIsAuto);

            // 新しいひな形 (IniVersion = 2) は、auto をそのまま書いているので、古いひな形の読み替えをしません。
            Assert.Equal(2, settings.IniVersion);
            Assert.Empty(settings.LegacyTemplateNotes);
            Assert.Contains("TunnelLighting", settings.ExplicitKeys);

            // 路線の指定のキーは、どれもひな形に書いてあり、既定の値と同じです。
            ShadowSettings defaults = ShadowSettings.Default;
            foreach (string key in new[] { "IniVersion", "RouteProfile", "RouteWhiteBalance", "RouteLight", "RouteProfileKey", "RouteDebug" })
                Assert.Contains(key, settings.ExplicitKeys);
            Assert.Equal(defaults.RouteProfile, settings.RouteProfile);
            Assert.Equal(defaults.RouteWhiteBalance, settings.RouteWhiteBalance);
            Assert.Equal(defaults.RouteLight, settings.RouteLight);
            Assert.Equal(defaults.RouteProfileKey, settings.RouteProfileKey, ignoreCase: true);
            Assert.Equal(defaults.RouteDebug, settings.RouteDebug);
        }

        [Fact]
        public void ExplicitKeysHoldWhatWasRead()
        {
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[]
            {
                "strength = 0.5", "Quality = high", "Foo = 1", "Darkness = abc", "Preset = nothing", "Weather = overcast",
            }, warnings);

            Assert.Contains("Strength", settings.ExplicitKeys);
            Assert.Contains("QUALITY", settings.ExplicitKeys);
            Assert.Contains("Weather", settings.ExplicitKeys);
            // 知らないキー、読めない値、分からない名前は含めません。
            Assert.DoesNotContain("Foo", settings.ExplicitKeys);
            Assert.DoesNotContain("Darkness", settings.ExplicitKeys);
            Assert.DoesNotContain("Preset", settings.ExplicitKeys);
            Assert.Equal(3, warnings.Count);

            // 運転中の上書きも含めます。
            List<string> lines = ShadowSettings.Overlay(new[] { "Strength = 0.5" }, new[] { new KeyValuePair<string, string>("Bloom", "0") });
            Assert.Contains("Bloom", ShadowSettings.Parse(lines, null).ExplicitKeys);
        }

        [Fact]
        public void IntensityThatIsNotANumberDoesNotThrow()
        {
            // 以前は、先に読む Intensity の値が数値でないと、例外で拡張機能ごと読み込めませんでした。
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[] { "Intensity = abc", "Strength = 0.5" }, warnings);

            Assert.Single(warnings);
            Assert.Contains("Intensity", warnings[0]);
            Assert.Equal(5f, settings.Intensity);
            Assert.Equal(0.5f, settings.Strength, 4);
            Assert.DoesNotContain("Intensity", settings.ExplicitKeys);
        }

        [Fact]
        public void ParsesRouteProfileKeys()
        {
            ShadowSettings defaults = ShadowSettings.Default;
            Assert.Equal("on", defaults.RouteProfile);
            Assert.Equal(1f, defaults.RouteWhiteBalance);
            Assert.Equal(1f, defaults.RouteLight);
            Assert.Equal("none", defaults.RouteProfileKey);
            Assert.Equal(0, defaults.RouteProfileKeyCode);
            Assert.False(defaults.RouteDebug);

            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Parse(new[]
            {
                "RouteProfile = USER", "RouteWhiteBalance = 1.5", "RouteLight = 0.5", "RouteProfileKey = Ctrl+Shift+R", "RouteDebug = true",
            }, warnings);

            Assert.Empty(warnings);
            Assert.Equal("user", settings.RouteProfile);
            Assert.Equal(1f, settings.RouteWhiteBalance);
            Assert.Equal(0.5f, settings.RouteLight, 4);
            Assert.Equal((int)'R', settings.RouteProfileKeyCode);
            Assert.True(settings.RouteProfileKeyCtrl);
            Assert.True(settings.RouteProfileKeyShift);
            Assert.False(settings.RouteProfileKeyAlt);
            Assert.True(settings.RouteDebug);

            ShadowSettings wrong = ShadowSettings.Parse(new[] { "RouteProfile = maybe" }, warnings);
            Assert.Single(warnings);
            Assert.Equal("on", wrong.RouteProfile);
        }

        [Fact]
        public void CopyFromCopiesTheNewValues()
        {
            ShadowSettings source = ShadowSettings.Parse(new[]
            {
                "IniVersion = 2", "TunnelLighting = dark", "RouteProfile = off", "RouteLight = 0.25", "Weather = overcast",
            }, null);
            ShadowSettings target = ShadowSettings.Default;
            target.CopyFrom(source);

            Assert.Equal(2, target.IniVersion);
            Assert.Equal("dark", target.TunnelLighting);
            Assert.True(target.TunnelAmbientIsAuto);
            Assert.Equal("off", target.RouteProfile);
            Assert.Equal(0.25f, target.RouteLight, 4);
            Assert.Same(source.WeatherEffect, target.WeatherEffect);
            Assert.Equal(source.WeatherDiffuseGain, target.WeatherDiffuseGain);
            Assert.Equal(source.WeatherLightTilt, target.WeatherLightTilt);
            Assert.Contains("RouteProfile", target.ExplicitKeys);
        }

        [Fact]
        public void WeatherEffectRecordsTheGains()
        {
            ShadowSettings route = ShadowSettings.Parse(new[] { "Weather = route" }, null);
            Assert.Same(WeatherEffect.None, route.WeatherEffect);
            Assert.Equal(1f, route.WeatherEffect.AoGain);
            Assert.Equal(0f, route.WeatherEffect.MiredShift);

            ShadowSettings overcast = ShadowSettings.Parse(new[] { "Weather = overcast" }, null);
            WeatherEffect effect = overcast.WeatherEffect;
            Assert.Equal(WeatherKind.Overcast, effect.Kind);
            Assert.Equal(overcast.WeatherDiffuseGain, effect.DiffuseGain);
            Assert.Equal(overcast.WeatherAmbientGain, effect.AmbientGain);
            Assert.Equal(0.7f, effect.LightTilt);
            Assert.Equal(1.3f, effect.AoGain, 4);
            Assert.Equal(0.9f, effect.SaturationGain, 4);
            Assert.Equal(0.95f, effect.ContrastGain, 4);
            Assert.Equal(0.6f, effect.BloomGain, 4);
            Assert.Equal(1f, effect.SoftnessShift, 4);
            Assert.Equal(11f, effect.MiredShift, 2);
            // 掛けた倍率で割れば、天候を当てる前の値に戻ります。
            Assert.Equal(ShadowSettings.Default.AmbientOcclusion, overcast.AmbientOcclusion / effect.AoGain, 4);
            Assert.Equal(ShadowSettings.Default.Bloom, overcast.Bloom / effect.BloomGain, 4);

            ShadowSettings clear = ShadowSettings.Parse(new[] { "Weather = clear" }, null);
            Assert.Equal(-5f, clear.WeatherEffect.MiredShift, 2);
            Assert.Equal(1f, clear.WeatherEffect.AoGain);
            Assert.Equal(1.12f, clear.WeatherEffect.SaturationGain, 4);
        }

        [Fact]
        public void WeatherEffectRecordsTheClampedGain()
        {
            // AO 2.5 を 1.3 倍すると 3 で頭打ちになります。実際に掛かったのは 1.2 倍です。
            ShadowSettings settings = ShadowSettings.Parse(new[] { "AmbientOcclusion = 2.5", "Weather = overcast" }, null);

            Assert.Equal(3f, settings.AmbientOcclusion);
            Assert.Equal(1.2f, settings.WeatherEffect.AoGain, 4);
            Assert.Equal(2.5f, settings.AmbientOcclusion / settings.WeatherEffect.AoGain, 4);
        }

        [Fact]
        public void WeatherEffectUndoReturnsToOneUnderground()
        {
            // 地下の度合いが 1 なら天候を当てる前の値、0 なら今のままです。
            Assert.Equal(2f, 2.6f * WeatherEffect.Undo(1.3f, 1), 4);
            Assert.Equal(1f, WeatherEffect.Undo(1.3f, 0), 5);
            Assert.Equal((1 + 0.3f * 0.5f) / 1.3f, WeatherEffect.Undo(1.3f, 0.5f), 5);
            // 0 倍にした値は戻せないので、何もしません。
            Assert.Equal(1f, WeatherEffect.Undo(0f, 1));
        }

        [Fact]
        public void IniKeyCatalogHasEveryKeyOfApply()
        {
            // 設定のキーを足したのに表に足し忘れると、作者のファイルに書いたときに「知らない指定」と言われてしまいます。
            string source = File.ReadAllText(SettingsSourcePath);
            int start = source.IndexOf("private bool Apply(string key, string value)", StringComparison.Ordinal);
            int end = source.IndexOf("default: return false;", start, StringComparison.Ordinal);
            Assert.True(start > 0 && end > start, "ShadowSettings.Apply が見つかりません。");

            var missing = new List<string>();
            int count = 0;
            foreach (Match match in Regex.Matches(source.Substring(start, end - start), "case \"([a-z0-9]+)\":"))
            {
                count++;
                if (!IniKeyCatalog.Contains(match.Groups[1].Value)) missing.Add(match.Groups[1].Value);
            }

            Assert.True(count > 100, $"Apply の case を読み取れていません ({count} 件)。");
            Assert.True(missing.Count == 0, "IniKeyCatalog に無いキー: " + string.Join(", ", missing));
        }

        [Fact]
        public void EveryCatalogKeyIsAnIniKey()
        {
            // 表のキーは、どれも BveShadow.ini で読めるキーです (綴りの誤りが無いこと)。
            var unknown = new List<string>();
            foreach (IniKeyInfo info in IniKeyCatalog.All)
            {
                var warnings = new List<string>();
                ShadowSettings.Parse(new[] { info.Name + " = 1" }, warnings);
                if (warnings.Exists(w => w.Contains("不明なキー"))) unknown.Add(info.Name);
                Assert.False(string.IsNullOrEmpty(info.AuthorMessage));
                Assert.Contains("『" + info.Name + "』", info.AuthorMessage);
            }
            Assert.True(unknown.Count == 0, "BveShadow.ini で読めないキー: " + string.Join(", ", unknown));
        }

        [Fact]
        public void IniKeyCatalogGivesTheReason()
        {
            Assert.True(IniKeyCatalog.TryGet("strength", out IniKeyInfo strength));
            Assert.Equal(IniKeyKind.Taste, strength.Kind);
            Assert.Equal("『Strength』は利用者が BveShadow.ini で決める好みの項目です。作者は Zone の StrengthScale (0〜1) で弱められます。", strength.AuthorMessage);

            Assert.Equal(IniKeyKind.Heavy, Kind("Quality"));
            Assert.Equal(IniKeyKind.Weather, Kind("Weather"));
            Assert.Equal(IniKeyKind.RouteFactLater, Kind("SunLatitude"));
            Assert.Equal(IniKeyKind.RouteColor, Kind("RouteTemperature"));
            Assert.Equal(IniKeyKind.Control, Kind("RouteWhiteBalance"));
            Assert.Equal(IniKeyKind.ZoneAllowed, Kind("TunnelLighting"));
            Assert.Equal(IniKeyKind.ZoneAllowed, Kind("TunnelAmbient"));
            Assert.False(IniKeyCatalog.TryGet("WhiteBalance", out _));
            Assert.False(IniKeyCatalog.TryGet(null, out _));
        }

        [Fact]
        public void VehicleLightKeysAreControls()
        {
            // 車両の灯火の新しいキー (車両の仕様 11.1) は、操作・調査の項目です (11.3)。
            foreach (string key in new[] { "VehicleProfile", "VehiclePanelHide", "HeadlightControl", "VehicleLamps", "VehicleOrigin", "VehicleProfileKey", "VehicleDebug", "VehiclePanelHideMethod" })
            {
                Assert.Equal(IniKeyKind.Control, Kind(key));
                Assert.True(IniKeyCatalog.TryGet(key, out IniKeyInfo info));
                Assert.Null(info.VehicleHint);
                Assert.Equal($"『{key}』は利用者と開発のための操作・調査の項目です。作者のファイルには書けません。", info.VehicleMessage);
            }
        }

        [Fact]
        public void HeadlightShapeAndOwnTrainSizePointToTheVehicleWords()
        {
            // 路線の指定での扱いは今までどおり好みの項目です。車両の指定に書いたときだけ、対応する車両の語を知らせます (車両の仕様 11.3)。
            var expected = new Dictionary<string, string>
            {
                { "HeadlightHeight", "車両の指定では Lamp の Position (と Mirror) で書きます。" },
                { "HeadlightSpacing", "車両の指定では Lamp の Position (と Mirror) で書きます。" },
                { "HeadlightAngle", "車両の指定では HighBeam{} と LowBeam{} の Angle・Range で書きます。" },
                { "HeadlightRange", "車両の指定では HighBeam{} と LowBeam{} の Angle・Range で書きます。" },
                { "HeadlightBeam", "車両の指定では HighBeam{} と LowBeam{} の Angle・Range で書きます。" },
                { "HeadlightColor", "車両の指定では Lamp の Color で書きます。" },
                { "OwnTrainNose", "車両の指定では Car の EyeToFront・Width・Height・Length で書きます。" },
                { "OwnTrainWidth", "車両の指定では Car の EyeToFront・Width・Height・Length で書きます。" },
                { "OwnTrainHeight", "車両の指定では Car の EyeToFront・Width・Height・Length で書きます。" },
                { "OwnTrainLength", "車両の指定では Car の EyeToFront・Width・Height・Length で書きます。" },
            };
            foreach (KeyValuePair<string, string> pair in expected)
            {
                Assert.True(IniKeyCatalog.TryGet(pair.Key, out IniKeyInfo info), pair.Key);
                Assert.Equal(IniKeyKind.Taste, info.Kind);
                Assert.Equal($"『{pair.Key}』は利用者が BveShadow.ini で決める好みの項目です。作者のファイルには書けません。", info.AuthorMessage);
                Assert.Equal(pair.Value, info.VehicleHint);
                Assert.Equal($"『{pair.Key}』は BveShadow.ini のキーです。{pair.Value}", info.VehicleMessage);
            }

            // 前照灯の好み (Headlight・HeadlightIntensity・HeadlightShadow) と局所光は、今の好みの文言のままです。
            // 路線の作者向けの添え書き (Zone の LocalLightScale) は、車両の指定では外します。
            foreach (string key in new[] { "Headlight", "HeadlightIntensity", "LocalLightIntensity" })
            {
                Assert.True(IniKeyCatalog.TryGet(key, out IniKeyInfo info), key);
                Assert.Null(info.VehicleHint);
                Assert.Equal($"『{key}』は利用者が BveShadow.ini で決める好みの項目です。作者は Zone の LocalLightScale (0〜1) で弱められます。", info.AuthorMessage);
                Assert.Equal($"『{key}』は利用者が BveShadow.ini で決める好みの項目です。車両の指定には書けません。", info.VehicleMessage);
            }
            Assert.True(IniKeyCatalog.TryGet("HeadlightShadow", out IniKeyInfo shadow));
            Assert.Equal(shadow.AuthorMessage, shadow.VehicleMessage);
            Assert.True(IniKeyCatalog.TryGet("LocalLights", out IniKeyInfo lights));
            Assert.Equal(IniKeyKind.Heavy, lights.Kind);
            Assert.Equal(lights.AuthorMessage, lights.VehicleMessage);
        }

        private static IniKeyKind Kind(string key)
        {
            Assert.True(IniKeyCatalog.TryGet(key, out IniKeyInfo info), key);
            return info.Kind;
        }
    }
}
