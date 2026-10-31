using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BveShadow.Core;
using Xunit;

namespace BveShadow.Tests
{
    /// <summary>BVE Visual Tool に登録する項目の表 (RuntimeItemCatalog) です。</summary>
    public class RuntimeItemCatalogTests
    {
        private static IEnumerable<RuntimeItem> Items => RuntimeItemCatalog.Items;

        /// <summary>設定を読んだ値を、キー → 値 (小文字) で返します。天候だけは天候を掛けた設定から読みます (運転中と同じです)。</summary>
        private static Func<string, string> Reader(IEnumerable<string> lines)
        {
            ShadowSettings settings = ShadowSettings.Parse(lines, null);
            ShadowSettings unweathered = ShadowSettings.Parse(lines, null, "route");
            return key => RuntimeItemCatalog.ReadValue(key == "Weather" ? settings : unweathered, key);
        }

        private static Func<string, string> Reader(ShadowSettings settings)
            => key => RuntimeItemCatalog.ReadValue(settings, key);

        private static string[] Lines(IEnumerable<KeyValuePair<string, string>> changes)
            => new[] { "IniVersion = 2" }.Concat(changes.Select(c => c.Key + " = " + c.Value)).ToArray();

        private static double Parse(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

        [Fact]
        public void IdsDoNotOverlapAndBelongToBveShadow()
        {
            Assert.Equal(Items.Count(), Items.Select(x => x.Id).Distinct().Count());
            foreach (RuntimeItem item in Items)
            {
                // Unregister("bveshadow") でまとめて消せるように、id の頭はどれも bveshadow です。
                Assert.True(item.Id == RuntimeItemCatalog.Prefix || item.Id.StartsWith(RuntimeItemCatalog.Prefix + ".", StringComparison.Ordinal), item.Id);
                Assert.Contains(item.Group, new[] { RuntimeItemCatalog.ShadowGroup, RuntimeItemCatalog.LightsGroup });
                Assert.InRange(item.Level, RuntimeItemCatalog.LevelBasic, RuntimeItemCatalog.LevelNumbers);
                Assert.False(string.IsNullOrWhiteSpace(item.Label), item.Id);
            }
            // 同じページの中で並びの順が重なりません。
            foreach (var page in Items.GroupBy(x => x.Group + "/" + x.Level))
                Assert.Equal(page.Count(), page.Select(x => x.Order).Distinct().Count());
        }

        [Fact]
        public void BasicHasFiveItems()
        {
            Assert.Equal(new[] { "bveshadow", "bveshadow.weather", "bveshadow.season", "bveshadow.quality", "bveshadow.headlight" },
                Items.Where(x => x.Level == RuntimeItemCatalog.LevelBasic).Select(x => x.Id).ToArray());
            Assert.Equal(new[] { "影と光", "天候", "季節", "影の画質", "前照灯" },
                Items.Where(x => x.Level == RuntimeItemCatalog.LevelBasic).Select(x => x.Label).ToArray());
        }

        [Fact]
        public void PagesHaveTheDesignedRows()
        {
            // 細かい調整 > 影と光 は 12 項目と「設定ファイルの値に戻す」、前照灯と灯り は 2 項目です。
            Assert.Equal(12, Items.Count(x => x.Group == RuntimeItemCatalog.ShadowGroup && x.Level == RuntimeItemCatalog.LevelDetail && x.Kind != RuntimeItemKind.Action));
            Assert.Equal(RuntimeItemKind.Action, RuntimeItemCatalog.Find(RuntimeItemCatalog.ResetId).Kind);
            Assert.Equal(2, Items.Count(x => x.Group == RuntimeItemCatalog.LightsGroup && x.Level == RuntimeItemCatalog.LevelDetail));
            // 数値で調整は、影と光が 27 行、前照灯と灯りが 5 行です。
            Assert.Equal(27, Items.Count(x => x.Group == RuntimeItemCatalog.ShadowGroup && x.Level == RuntimeItemCatalog.LevelNumbers));
            Assert.Equal(5, Items.Count(x => x.Group == RuntimeItemCatalog.LightsGroup && x.Level == RuntimeItemCatalog.LevelNumbers));
            // 古い hub (版 1) に渡す項目は、今までの 20 項目から運転台の 2 項目を 1 つにした 19 項目です。
            Assert.Equal(19, Items.Count(x => x.Level <= RuntimeItemCatalog.LevelDetail
                && (x.Kind == RuntimeItemKind.Toggle || x.Kind == RuntimeItemKind.Choice)));
        }

        [Fact]
        public void EveryHelpAndReasonIsAtMostFiftyCharacters()
        {
            foreach (RuntimeItem item in Items)
            {
                Assert.False(string.IsNullOrWhiteSpace(item.Help), item.Id);
                Assert.True(item.Help.Length <= 50, $"{item.Id}: {item.Help.Length} 字「{item.Help}」");
            }
            foreach (RuntimeCondition condition in Enum.GetValues(typeof(RuntimeCondition)))
            {
                string reason = RuntimeItemCatalog.Reason(condition);
                if (condition == RuntimeCondition.None) Assert.Null(reason);
                else Assert.True(reason.Length <= 50, $"{condition}: {reason.Length} 字「{reason}」");
            }
            Assert.True(RuntimeItemCatalog.ProfileUnreadReason.Length <= 50);
        }

        [Fact]
        public void NumberPageHelpNamesTheIniKey()
        {
            foreach (RuntimeItem item in Items.Where(x => x.Level == RuntimeItemCatalog.LevelNumbers))
                Assert.Contains(item.Key, item.Help);
            // 数値は範囲も書きます。
            foreach (RuntimeItem item in Items.Where(x => x.Kind == RuntimeItemKind.Number))
                Assert.Contains("〜", item.Help);
        }

        [Fact]
        public void EveryStepParsesWithoutWarningsAndReadsBack()
        {
            Func<string, string> file = Reader(ShadowSettings.Default);
            foreach (RuntimeItem item in Items)
            {
                if (item.Kind == RuntimeItemKind.Toggle)
                {
                    foreach (bool on in new[] { false, true })
                    {
                        List<KeyValuePair<string, string>> changes = RuntimeItemCatalog.ToggleChanges(item, on, file);
                        Assert.NotEmpty(changes);
                        var warnings = new List<string>();
                        ShadowSettings.Parse(Lines(changes), warnings);
                        Assert.Empty(warnings);
                        Assert.Equal(on, RuntimeItemCatalog.ToggleState(item, Reader(Lines(changes))));
                    }
                }
                else if (item.Kind == RuntimeItemKind.Choice)
                {
                    Assert.NotNull(item.Steps);
                    if (item.Rule == RuntimeValueRule.Plain) Assert.Equal(item.Steps.Length, item.Values.Length);
                    for (int i = 0; i < item.Steps.Length; i++)
                    {
                        List<KeyValuePair<string, string>> changes = RuntimeItemCatalog.ChoiceChanges(item, i, file);
                        Assert.NotEmpty(changes);
                        var warnings = new List<string>();
                        ShadowSettings.Parse(Lines(changes), warnings);
                        Assert.Empty(warnings);
                        Assert.Equal(i, RuntimeItemCatalog.ChoiceIndex(item, Reader(Lines(changes))));
                    }
                    // 範囲の外の段は何も書きません。
                    Assert.Empty(RuntimeItemCatalog.ChoiceChanges(item, -1, file));
                    Assert.Empty(RuntimeItemCatalog.ChoiceChanges(item, item.Steps.Length, file));
                }
                else if (item.Kind == RuntimeItemKind.Number)
                {
                    foreach (double value in new[] { item.Min, item.Max, Parse(item.Default), (item.Min + item.Max) / 2 })
                    {
                        List<KeyValuePair<string, string>> changes = RuntimeItemCatalog.NumberChanges(item, value);
                        Assert.Single(changes);
                        var warnings = new List<string>();
                        ShadowSettings.Parse(Lines(changes), warnings);
                        Assert.Empty(warnings);
                        Assert.Equal(Parse(changes[0].Value), RuntimeItemCatalog.NumberValue(item, Reader(Lines(changes))), 4);
                    }
                }
            }
        }

        [Fact]
        public void NumberRangesAreInsideTheClamp()
        {
            foreach (RuntimeItem item in Items.Where(x => x.Kind == RuntimeItemKind.Number))
            {
                Assert.True(item.Min < item.Max, item.Id);
                // 下限と上限を書いても ShadowSettings が丸めなければ、範囲は Clamp の内側です。
                foreach (double edge in new[] { item.Min, item.Max })
                {
                    string text = edge.ToString("0.######", CultureInfo.InvariantCulture);
                    var warnings = new List<string>();
                    Func<string, string> read = Reader(new[] { "IniVersion = 2", item.Key + " = " + text });
                    Assert.Equal(edge, RuntimeItemCatalog.NumberValue(item, read), 4);
                }
                // 範囲は刻みで割り切れ、既定は範囲の中で刻みに乗ります。
                double steps = (item.Max - item.Min) / item.Step;
                Assert.Equal(Math.Round(steps), steps, 6);
                double value = Parse(item.Default);
                Assert.InRange(value, item.Min, item.Max);
                double fromMin = (value - item.Min) / item.Step;
                Assert.Equal(Math.Round(fromMin), fromMin, 6);
                Assert.False(string.IsNullOrEmpty(item.Format), item.Id);
                Assert.False(string.IsNullOrEmpty(string.Format(CultureInfo.InvariantCulture, item.Format, value)));
            }
        }

        [Fact]
        public void DefaultsMatchShadowSettingsAndTheDistributedIni()
        {
            string[] ini = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BveShadow.ini"));
            foreach (Func<string, string> read in new[] { Reader(ShadowSettings.Default), Reader(ini) })
            {
                foreach (RuntimeItem item in Items)
                {
                    switch (item.Kind)
                    {
                        case RuntimeItemKind.Toggle:
                            Assert.Equal(item.Default, RuntimeItemCatalog.ToggleState(item, read) ? RuntimeItemCatalog.On : RuntimeItemCatalog.Off);
                            break;
                        case RuntimeItemKind.Choice:
                            int index = RuntimeItemCatalog.ChoiceIndex(item, read);
                            Assert.True(index >= 0, item.Id);
                            Assert.Equal(item.Default, item.Steps[index]);
                            break;
                        case RuntimeItemKind.Number:
                            Assert.Equal(Parse(item.Default), RuntimeItemCatalog.NumberValue(item, read), 4);
                            break;
                        default:
                            Assert.Null(item.Default);
                            break;
                    }
                }
            }
            // 設計の表の既定の書き方 (0.90、1.00 m など) と、表示の書式が合います。
            Assert.Equal("0.90", Shown("bveshadow.num.strength", "0.9"));
            Assert.Equal("1.00 m", Shown("bveshadow.num.aoradius", "1"));
            Assert.Equal("6500 K", Shown("bveshadow.num.temperature", "6500"));
            Assert.Equal("1.2", Shown("bveshadow.num.headlightintensity", "1.2"));
        }

        private static string Shown(string id, string value)
            => string.Format(CultureInfo.InvariantCulture, RuntimeItemCatalog.Find(id).Format, Parse(value));

        [Fact]
        public void CabStepsRoundTrip()
        {
            RuntimeItem cab = RuntimeItemCatalog.Find("bveshadow.cab");
            Assert.Equal(new[] { "路線のまま", "時刻に合わせる", "日陰に合わせる", "時刻と日陰に合わせる" }, cab.Steps);
            foreach (string file in new[] { "route", "shadow", "routefirst" })
            {
                for (int index = 0; index < 4; index++)
                {
                    RuntimeItemCatalog.CabValues(index, file, out bool dayCycle, out string cabShadow);
                    Assert.Equal(index, RuntimeItemCatalog.CabChoice(dayCycle, cabShadow));
                    // 日陰に合わせる段では、ini の routefirst を壊しません。
                    if (index >= 2) Assert.Equal(file == "routefirst" ? "routefirst" : "shadow", cabShadow);
                    else Assert.Equal("route", cabShadow);
                }

                // ini で書けるどの組み合わせも段で表示でき、その段を選び直しても ini の値のままです。
                foreach (bool day in new[] { false, true })
                {
                    int shown = RuntimeItemCatalog.CabChoice(day, file);
                    RuntimeItemCatalog.CabValues(shown, file, out bool dayCycle, out string cabShadow);
                    Assert.Equal(day, dayCycle);
                    Assert.Equal(file, cabShadow);
                }
            }
            Assert.Equal("時刻と日陰に合わせる", cab.Steps[RuntimeItemCatalog.CabChoice(true, "shadow")]);
            Assert.Equal("路線のまま", cab.Steps[RuntimeItemCatalog.CabChoice(false, "route")]);
        }

        [Fact]
        public void TogglesThatTurnOffANumberRestoreTheFileValue()
        {
            RuntimeItem ao = RuntimeItemCatalog.Find("bveshadow.ao");
            RuntimeItem station = RuntimeItemCatalog.Find("bveshadow.station");
            Func<string, string> file = Reader(new[] { "AmbientOcclusion = 1.5", "StationShadow = 0.3" });
            Func<string, string> fileOff = Reader(new[] { "AmbientOcclusion = 0", "StationShadow = 1" });

            Assert.Equal("0", RuntimeItemCatalog.ToggleChanges(ao, false, file)[0].Value);
            Assert.Equal("1.5", RuntimeItemCatalog.ToggleChanges(ao, true, file)[0].Value);
            // 設定ファイルでも切れていれば、代わりの値で入れます。
            Assert.Equal("2", RuntimeItemCatalog.ToggleChanges(ao, true, fileOff)[0].Value);
            // 駅の影は 1 で切れます (薄くしない)。
            Assert.Equal("1", RuntimeItemCatalog.ToggleChanges(station, false, file)[0].Value);
            Assert.Equal("0.3", RuntimeItemCatalog.ToggleChanges(station, true, file)[0].Value);
            Assert.Equal("0.5", RuntimeItemCatalog.ToggleChanges(station, true, fileOff)[0].Value);
            Assert.False(RuntimeItemCatalog.ToggleState(station, fileOff));
            Assert.True(RuntimeItemCatalog.ToggleState(station, file));
        }

        [Fact]
        public void RouteProfileComesBackToTheIniValue()
        {
            RuntimeItem profile = RuntimeItemCatalog.Find(RuntimeItemCatalog.ProfileId);
            Assert.Equal("user", RuntimeItemCatalog.ToggleChanges(profile, true, Reader(new[] { "RouteProfile = user" }))[0].Value);
            Assert.Equal("on", RuntimeItemCatalog.ToggleChanges(profile, true, Reader(new[] { "RouteProfile = off" }))[0].Value);
            Assert.Equal("off", RuntimeItemCatalog.ToggleChanges(profile, false, Reader(new[] { "RouteProfile = user" }))[0].Value);
            Assert.True(RuntimeItemCatalog.ToggleState(profile, Reader(new[] { "RouteProfile = user" })));
        }

        [Fact]
        public void HeadlightUsesTheIniWayOfLighting()
        {
            RuntimeItem headlight = RuntimeItemCatalog.Find("bveshadow.headlight");
            Func<string, string> fileOff = Reader(new[] { "Headlight = off" });
            Func<string, string> fileOn = Reader(new[] { "Headlight = on" });

            List<KeyValuePair<string, string>> low = RuntimeItemCatalog.ChoiceChanges(headlight, 1, fileOff);
            Assert.Contains(new KeyValuePair<string, string>("Headlight", "auto"), low);
            Assert.Contains(new KeyValuePair<string, string>("HeadlightBeam", "low"), low);
            Assert.Contains(new KeyValuePair<string, string>("Headlight", "on"), RuntimeItemCatalog.ChoiceChanges(headlight, 0, fileOn));
            // 消すときは向きを変えません (点け直したときに、元の向きに戻ります)。
            Assert.Equal(new[] { new KeyValuePair<string, string>("Headlight", "off") }, RuntimeItemCatalog.ChoiceChanges(headlight, 2, fileOn));
        }

        [Fact]
        public void HeadlightColorFollowsTheVehicleByDefault()
        {
            // HeadlightColor = auto を足したので、前照灯の色に「車両に合わせる」の段を足し、既定にしました (設定の設計 6.7)。
            RuntimeItem headcolor = RuntimeItemCatalog.Find("bveshadow.headcolor");
            Assert.Equal(new[] { "車両に合わせる", "ハロゲン", "HID", "LED" }, headcolor.Steps);
            Assert.Equal(new[] { "auto", "halogen", "hid", "led" }, headcolor.Values);
            Assert.Equal("車両に合わせる", headcolor.Default);
            Assert.Equal(RuntimeItemCatalog.LightsGroup, headcolor.Group);
            Assert.Equal(RuntimeItemCatalog.LevelDetail, headcolor.Level);

            Assert.Equal(0, RuntimeItemCatalog.ChoiceIndex(headcolor, Reader(ShadowSettings.Default)));
            Assert.Equal(0, RuntimeItemCatalog.ChoiceIndex(headcolor, Reader(new[] { "HeadlightColor = auto" })));
            // 古い ini (halogen) のままの人には、ハロゲンの段が出ます。
            Assert.Equal(1, RuntimeItemCatalog.ChoiceIndex(headcolor, Reader(new[] { "HeadlightColor = halogen" })));
            Assert.Equal(new[] { new KeyValuePair<string, string>("HeadlightColor", "auto") },
                RuntimeItemCatalog.ChoiceChanges(headcolor, 0, Reader(new[] { "HeadlightColor = led" })));
            Assert.Equal(new[] { new KeyValuePair<string, string>("HeadlightColor", "hid") },
                RuntimeItemCatalog.ChoiceChanges(headcolor, 2, Reader(ShadowSettings.Default)));
        }

        [Fact]
        public void ValuesBetweenStepsShowTheNearestStepAndUnknownValuesShowNone()
        {
            Assert.Equal(1, RuntimeItemCatalog.ChoiceIndex(RuntimeItemCatalog.Find("bveshadow.routelight"), Reader(new[] { "RouteLight = 0.6" })));
            Assert.Equal(2, RuntimeItemCatalog.ChoiceIndex(RuntimeItemCatalog.Find("bveshadow.num.resolution"), Reader(new[] { "Resolution = 3000" })));
            Assert.Equal(4, RuntimeItemCatalog.ChoiceIndex(RuntimeItemCatalog.Find("bveshadow.num.tunnelambient"), Reader(new[] { "IniVersion = 2", "TunnelAmbient = 0.32" })));
            Assert.Equal(0, RuntimeItemCatalog.ChoiceIndex(RuntimeItemCatalog.Find("bveshadow.num.tunnelambient"), Reader(new[] { "TunnelAmbient = auto" })));
            // 色温度で書いた前照灯の色は、どの段にも当たりません (hub は「—」と出します)。
            Assert.Equal(-1, RuntimeItemCatalog.ChoiceIndex(RuntimeItemCatalog.Find("bveshadow.headcolor"), Reader(new[] { "HeadlightColor = 4000" })));
        }

        [Fact]
        public void NumbersAreSnappedToTheStepAndWrittenAsTheIniReadsThem()
        {
            RuntimeItem strength = RuntimeItemCatalog.Find("bveshadow.num.strength");
            RuntimeItem count = RuntimeItemCatalog.Find("bveshadow.num.locallightcount");
            RuntimeItem tint = RuntimeItemCatalog.Find("bveshadow.num.tint");

            Assert.Equal("0.3", RuntimeItemCatalog.NumberText(strength, 0.1 + 0.2));
            Assert.Equal("0.95", RuntimeItemCatalog.NumberText(strength, 0.93));
            Assert.Equal("1", RuntimeItemCatalog.NumberText(strength, 7));
            Assert.Equal("0", RuntimeItemCatalog.NumberText(strength, -3));
            // 整数で読むキーには小数点を付けません。
            Assert.Equal("16", RuntimeItemCatalog.NumberText(count, 16.0000001));
            Assert.Equal("0", RuntimeItemCatalog.NumberText(tint, -0.00001));
            Assert.Equal("-0.05", RuntimeItemCatalog.NumberText(tint, -0.05));
            Assert.Null(RuntimeItemCatalog.NumberText(strength, double.NaN));
            Assert.Empty(RuntimeItemCatalog.NumberChanges(strength, double.PositiveInfinity));
        }

        [Fact]
        public void ConditionsFollowTheItemsTheyDependOn()
        {
            Func<string, string> Raw(params string[] lines) => Reader(lines);
            RuntimeItem weather = RuntimeItemCatalog.Find("bveshadow.weather");
            RuntimeItem dayCycle = RuntimeItemCatalog.Find("bveshadow.daycycle");
            RuntimeItem headcolor = RuntimeItemCatalog.Find("bveshadow.headcolor");
            RuntimeItem ambientDarkness = RuntimeItemCatalog.Find("bveshadow.num.ambientdarkness");

            Assert.True(RuntimeItemCatalog.Available(RuntimeItemCatalog.Find(RuntimeItemCatalog.EnabledId), Raw("Enabled = false")));
            Assert.True(RuntimeItemCatalog.Available(RuntimeItemCatalog.Find(RuntimeItemCatalog.ResetId), Raw("Enabled = false")));
            Assert.True(RuntimeItemCatalog.Available(weather, Raw()));
            Assert.False(RuntimeItemCatalog.Available(weather, Raw("Enabled = false")));

            Assert.False(RuntimeItemCatalog.Available(dayCycle, Raw("SunSeason = off")));
            Assert.True(RuntimeItemCatalog.Available(dayCycle, Raw("SunSeason = winter")));
            Assert.False(RuntimeItemCatalog.Available(dayCycle, Raw("SunSeason = winter", "Enabled = false")));

            Assert.False(RuntimeItemCatalog.Available(headcolor, Raw("LocalLights = false")));
            Assert.True(RuntimeItemCatalog.Available(headcolor, Raw("LocalLights = true")));

            Assert.False(RuntimeItemCatalog.Available(ambientDarkness, Raw("ShadowNormals = auto")));
            Assert.True(RuntimeItemCatalog.Available(ambientDarkness, Raw("ShadowNormals = mesh")));

            // 変えられないときの理由は、条件ごとに決まった文です。
            foreach (RuntimeItem item in Items.Where(x => x.Condition != RuntimeCondition.None))
                Assert.False(string.IsNullOrEmpty(RuntimeItemCatalog.Reason(item.Condition)));
            Assert.Equal(RuntimeCondition.ProfileRead, RuntimeItemCatalog.Find(RuntimeItemCatalog.ProfileId).Condition);
        }

        [Fact]
        public void WeatherIsReadAfterTheWeatherIsApplied()
        {
            // 天候の段は、天候を掛けた設定の Weather から読みます。数値は天候を掛ける前の値です。
            string[] lines = { "Weather = overcast", "Strength = 0.9" };
            Func<string, string> read = Reader(lines);
            Assert.Equal(2, RuntimeItemCatalog.ChoiceIndex(RuntimeItemCatalog.Find("bveshadow.weather"), read));
            Assert.Equal(0.9, RuntimeItemCatalog.NumberValue(RuntimeItemCatalog.Find("bveshadow.num.strength"), read), 4);
            Assert.True(ShadowSettings.Parse(lines, null).Strength < 0.85f);
        }

        [Fact]
        public void OnlyTheResetActionHasNoSaveSentence()
        {
            // 値を持つ項目には「BVE を閉じると元に戻ります。」を付けます。設定ファイルの値に戻す操作は、閉じても取り消されないので付けません。
            Assert.Equal("", RuntimeItemCatalog.PersistOf(RuntimeItemCatalog.Find(RuntimeItemCatalog.ResetId)));
            foreach (RuntimeItem item in Items.Where(x => x.Kind != RuntimeItemKind.Action))
                Assert.Equal(RuntimeItemCatalog.Persist, RuntimeItemCatalog.PersistOf(item));
            Assert.Equal("session", RuntimeItemCatalog.Persist);
        }
    }
}
