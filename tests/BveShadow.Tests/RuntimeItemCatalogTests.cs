using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BveShadow.Core;
using BveShadow.Core.Profile;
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

        /// <summary>変更を ini の行にします。運転中だけのキー (HeadlightFollow など) は ini には書かないので、行にしません。</summary>
        private static string[] Lines(IEnumerable<KeyValuePair<string, string>> changes)
            => new[] { "IniVersion = 2" }.Concat(changes.Where(c => !RuntimeItemCatalog.IsRuntimeKey(c.Key)).Select(c => c.Key + " = " + c.Value)).ToArray();

        /// <summary>変更を当てたあとの値を読みます。ini のキーは行に重ねて読み、運転中だけのキーは変更の値をそのまま返します (RuntimeControls と同じ)。</summary>
        private static Func<string, string> Applied(IEnumerable<KeyValuePair<string, string>> changes)
        {
            var list = changes.ToList();
            Func<string, string> read = Reader(Lines(list));
            return key =>
            {
                foreach (KeyValuePair<string, string> change in list)
                    if (RuntimeItemCatalog.IsRuntimeKey(key) && change.Key == key) return change.Value;
                return read(key);
            };
        }

        /// <summary>base の値に、いくつかのキーの値を重ねて読みます (運転中の状態をまねるため)。</summary>
        private static Func<string, string> With(Func<string, string> read, params string[] pairs)
        {
            var values = new Dictionary<string, string>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) values[pairs[i]] = pairs[i + 1];
            return key => values.TryGetValue(key, out string value) ? value : read(key);
        }

        private static double Parse(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

        [Fact]
        public void IdsDoNotOverlapAndBelongToBveShadow()
        {
            Assert.Equal(Items.Count(), Items.Select(x => x.Id).Distinct().Count());
            foreach (RuntimeItem item in Items)
            {
                // Unregister("bveshadow") でまとめて消せるように、id の頭はどれも bveshadow です。
                Assert.True(item.Id == RuntimeItemCatalog.Prefix || item.Id.StartsWith(RuntimeItemCatalog.Prefix + ".", StringComparison.Ordinal), item.Id);
                Assert.Contains(item.Group, RuntimeItemCatalog.Groups.Select(g => g.Id));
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
            // 細かい調整 > 影と光 は 13 項目 (遠くの影を含む) と「設定ファイルの値に戻す」、前照灯と灯り は 4 項目です (設定の設計 6.7。急行灯・尾灯の光と車両の灯火の指定は、車両に指定があるときだけ出ます)。
            Assert.Equal(13, Items.Count(x => x.Group == RuntimeItemCatalog.ShadowGroup && x.Level == RuntimeItemCatalog.LevelDetail && x.Kind != RuntimeItemKind.Action));
            Assert.Equal(RuntimeItemKind.Action, RuntimeItemCatalog.Find(RuntimeItemCatalog.ResetId).Kind);
            Assert.Equal(new[] { "bveshadow.lights", "bveshadow.headcolor", "bveshadow.marker", "bveshadow.vehicle" },
                Items.Where(x => x.Group == RuntimeItemCatalog.LightsGroup && x.Level == RuntimeItemCatalog.LevelDetail).OrderBy(x => x.Order).Select(x => x.Id).ToArray());
            // 数値で調整は、影と光が 28 行 (北の向きの補正を含む)、前照灯と灯りが 5 行です。
            Assert.Equal(28, Items.Count(x => x.Group == RuntimeItemCatalog.ShadowGroup && x.Level == RuntimeItemCatalog.LevelNumbers));
            Assert.Equal(5, Items.Count(x => x.Group == RuntimeItemCatalog.LightsGroup && x.Level == RuntimeItemCatalog.LevelNumbers));
            // 古い hub (版 1) に渡す項目は、今までの 20 項目から運転台の 2 項目を 1 つにした 19 項目に、遠くの影を足した 20 項目です。
            // 車両に指定があるときだけの 2 行は、版 1 の hub では隠せないので渡しません (RuntimeControls.RegisterVisualToolItems)。
            Assert.Equal(20, Items.Count(x => x.Level <= RuntimeItemCatalog.LevelDetail
                && (x.Kind == RuntimeItemKind.Toggle || x.Kind == RuntimeItemKind.Choice)
                && x.Condition != RuntimeCondition.VehicleRead && x.Condition != RuntimeCondition.VehicleLampsRead));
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
            Assert.True(RuntimeItemCatalog.VehicleUnreadReason.Length <= 50);
            Assert.True(RuntimeItemCatalog.VehicleLampsUnreadReason.Length <= 50);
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
                        Assert.Equal(i, RuntimeItemCatalog.ChoiceIndex(item, Applied(changes)));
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

            List<KeyValuePair<string, string>> low = RuntimeItemCatalog.ChoiceChanges(headlight, 2, fileOff);
            Assert.Contains(new KeyValuePair<string, string>("Headlight", "auto"), low);
            Assert.Contains(new KeyValuePair<string, string>("HeadlightBeam", "low"), low);
            Assert.Contains(new KeyValuePair<string, string>("HeadlightFollow", "false"), low);
            Assert.Contains(new KeyValuePair<string, string>("Headlight", "on"), RuntimeItemCatalog.ChoiceChanges(headlight, 1, fileOn));
            // 車両に合わせるときも、点け方は ini に戻します。向きは書きません (車両の状態が分からない車両では、今の向きのままです)。
            Assert.Equal(new[] { new KeyValuePair<string, string>("Headlight", "auto"), new KeyValuePair<string, string>("HeadlightFollow", "true") },
                RuntimeItemCatalog.ChoiceChanges(headlight, 0, fileOff));
            // 消すときは向きも固定も変えません (点け直したときに、元の向きに戻ります)。
            Assert.Equal(new[] { new KeyValuePair<string, string>("Headlight", "off") }, RuntimeItemCatalog.ChoiceChanges(headlight, 3, fileOn));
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
        public void HeadlightFollowsTheVehicleByDefault()
        {
            // 車両の灯火を入れたので、前照灯に「車両に合わせる」の段を足し、既定にしました (設定の設計 6.7)。
            // 設定ファイルの値としては、HeadlightControl が bveshadow でなければ車両に合わせます。
            RuntimeItem headlight = RuntimeItemCatalog.Find(RuntimeItemCatalog.HeadlightId);
            Assert.Equal(new[] { "車両に合わせる", "ハイビーム", "ロービーム", "消す" }, headlight.Steps);
            Assert.Equal("車両に合わせる", headlight.Default);
            Assert.Equal(RuntimeItemCatalog.LevelBasic, headlight.Level);
            Assert.Equal(RuntimeCondition.LocalLights, headlight.Condition);
            // 車両に従っている間は Ctrl+H が効かないことを、説明に書きます。
            Assert.Contains("Ctrl+H", headlight.Help);
            Assert.Equal(0, RuntimeItemCatalog.ChoiceIndex(headlight, Reader(ShadowSettings.Default)));
            Assert.Equal(1, RuntimeItemCatalog.ChoiceIndex(headlight, Reader(new[] { "HeadlightControl = bveshadow" })));
            Assert.Equal(2, RuntimeItemCatalog.ChoiceIndex(headlight, Reader(new[] { "HeadlightControl = bveshadow", "HeadlightBeam = low" })));

            // 運転中の表示: 消すなら「消す」、車両に従っていれば「車両に合わせる」、それ以外 (固定・状態の分からない車両) は今のビームです (車両の仕様 11.2)。
            Func<string, string> running = Reader(ShadowSettings.Default);
            Assert.Equal(0, RuntimeItemCatalog.ChoiceIndex(headlight, With(running, "HeadlightFollow", "true", "HeadlightBeam", "low")));
            Assert.Equal(2, RuntimeItemCatalog.ChoiceIndex(headlight, With(running, "HeadlightFollow", "false", "HeadlightBeam", "low")));
            Assert.Equal(1, RuntimeItemCatalog.ChoiceIndex(headlight, With(running, "HeadlightFollow", "false", "HeadlightBeam", "high")));
            Assert.Equal(3, RuntimeItemCatalog.ChoiceIndex(headlight, With(running, "HeadlightFollow", "true", "Headlight", "off")));

            // ハイとローは、向きと「車両に合わせない」を一緒に書きます (固定にするか BveShadow の切り替えにするかは RuntimeControls が決めます)。
            List<KeyValuePair<string, string>> high = RuntimeItemCatalog.ChoiceChanges(headlight, 1, running);
            Assert.Contains(new KeyValuePair<string, string>("HeadlightBeam", "high"), high);
            Assert.Contains(new KeyValuePair<string, string>("HeadlightFollow", "false"), high);
            Assert.DoesNotContain(RuntimeItemCatalog.ChoiceChanges(headlight, 0, running), c => c.Key == "HeadlightBeam");
        }

        [Fact]
        public void RuntimeKeysAreNotWrittenToTheIni()
        {
            // 車両に合わせる (HeadlightFollow) と急行灯・尾灯の「点ける」(VehicleLampChoice) は運転中だけの値で、ini のキーではありません。
            foreach (string key in new[] { RuntimeItemCatalog.HeadlightFollowKey, RuntimeItemCatalog.VehicleLampChoiceKey })
            {
                Assert.True(RuntimeItemCatalog.IsRuntimeKey(key));
                var warnings = new List<string>();
                ShadowSettings.Parse(new[] { key + " = true" }, warnings);
                Assert.Single(warnings);
            }
            foreach (RuntimeItem item in Items)
                if (item.Key != null) Assert.False(RuntimeItemCatalog.IsRuntimeKey(item.Key), item.Id);

            // 設定ファイルの値として読むと、前照灯は HeadlightControl で決まり、急行灯・尾灯は車両に合わせるです。
            Assert.Equal("true", RuntimeItemCatalog.ReadValue(ShadowSettings.Default, RuntimeItemCatalog.HeadlightFollowKey));
            Assert.Equal("false", RuntimeItemCatalog.ReadValue(ShadowSettings.Parse(new[] { "HeadlightControl = bveshadow" }, null), RuntimeItemCatalog.HeadlightFollowKey));
            Assert.Equal("vehicle", RuntimeItemCatalog.ReadValue(ShadowSettings.Default, RuntimeItemCatalog.VehicleLampChoiceKey));
        }

        [Fact]
        public void VehicleItemSetsProfileAndPanelHideTogether()
        {
            // 設定の設計 6.7 の表: 1 つの項目で VehicleProfile と VehiclePanelHide を決めます。bveshadow.panelhide は作りません。
            RuntimeItem vehicle = RuntimeItemCatalog.Find(RuntimeItemCatalog.VehicleId);
            Assert.Equal("車両の灯火の指定", vehicle.Label);
            Assert.Equal(new[] { "使う", "光の絵を隠さずに使う", "使わない" }, vehicle.Steps);
            Assert.Equal("使う", vehicle.Default);
            Assert.Equal(RuntimeItemCatalog.LightsGroup, vehicle.Group);
            Assert.Equal(RuntimeItemCatalog.LevelDetail, vehicle.Level);
            Assert.Equal(RuntimeCondition.VehicleRead, vehicle.Condition);
            Assert.Null(RuntimeItemCatalog.Find(RuntimeItemCatalog.Prefix + ".panelhide"));

            string Pair(int index, params string[] file)
            {
                Dictionary<string, string> changes = RuntimeItemCatalog.ChoiceChanges(vehicle, index, Reader(file)).ToDictionary(c => c.Key, c => c.Value);
                Assert.Equal(2, changes.Count);
                return changes["VehicleProfile"] + "/" + changes["VehiclePanelHide"];
            }
            // 使う: VehicleProfile は ini の値、VehiclePanelHide は ini の値 (off なら auto)。
            Assert.Equal("on/auto", Pair(0));
            Assert.Equal("user/profile", Pair(0, "VehicleProfile = user", "VehiclePanelHide = profile"));
            Assert.Equal("on/auto", Pair(0, "VehiclePanelHide = off"));
            // 光の絵を隠さずに使う: VehicleProfile は ini の値、VehiclePanelHide = off。
            Assert.Equal("on/off", Pair(1));
            Assert.Equal("user/off", Pair(1, "VehicleProfile = user"));
            // 使わない: VehicleProfile = off、VehiclePanelHide は ini の値。
            Assert.Equal("off/profile", Pair(2, "VehiclePanelHide = profile"));
            // user は段に無いので選べませんが、ini の user は「使う」で壊しません。
            Assert.DoesNotContain(vehicle.Steps, s => s.Contains("利用者"));

            Assert.Equal(0, RuntimeItemCatalog.ChoiceIndex(vehicle, Reader(new[] { "VehicleProfile = user", "VehiclePanelHide = profile" })));
            Assert.Equal(1, RuntimeItemCatalog.ChoiceIndex(vehicle, Reader(new[] { "VehiclePanelHide = off" })));
            Assert.Equal(2, RuntimeItemCatalog.ChoiceIndex(vehicle, Reader(new[] { "VehicleProfile = off", "VehiclePanelHide = off" })));
        }

        [Fact]
        public void MarkerItemFollowsTheVehicleAndCanForceOrHide()
        {
            RuntimeItem marker = RuntimeItemCatalog.Find(RuntimeItemCatalog.MarkerId);
            Assert.Equal("急行灯・尾灯の光", marker.Label);
            Assert.Equal(new[] { "車両に合わせる", "点ける", "消す" }, marker.Steps);
            Assert.Equal("車両に合わせる", marker.Default);
            Assert.Equal(RuntimeItemCatalog.LightsGroup, marker.Group);
            Assert.Equal(RuntimeItemCatalog.LevelDetail, marker.Level);
            Assert.Equal(RuntimeCondition.VehicleLampsRead, marker.Condition);

            Func<string, string> file = Reader(ShadowSettings.Default);
            // 消すは ini の VehicleLamps = false です。ini で切ってあれば「消す」と出ます。
            Assert.Equal(new[] { new KeyValuePair<string, string>("VehicleLamps", "false") }, RuntimeItemCatalog.ChoiceChanges(marker, 2, file));
            Assert.Equal(2, RuntimeItemCatalog.ChoiceIndex(marker, Reader(new[] { "VehicleLamps = false" })));
            // 点けるは運転中だけの値で、VehicleLamps も入れ直します。
            Assert.Equal(new[] { new KeyValuePair<string, string>("VehicleLamps", "true"), new KeyValuePair<string, string>("VehicleLampChoice", "on") },
                RuntimeItemCatalog.ChoiceChanges(marker, 1, file));
            Assert.Equal(1, RuntimeItemCatalog.ChoiceIndex(marker, With(file, "VehicleLampChoice", "on")));
            Assert.Equal(2, RuntimeItemCatalog.ChoiceIndex(marker, With(file, "VehicleLampChoice", "on", "VehicleLamps", "false")));
            Assert.Equal(0, RuntimeItemCatalog.ChoiceIndex(marker, file));
        }

        [Fact]
        public void VehicleRowsAreShownPerVehicle()
        {
            // 車両の灯火の行は、路線の指定の行と同じく、シナリオ (車両) ごとに出すか隠すかを RuntimeControls が渡し直します。
            Assert.True(RuntimeItemCatalog.IsSessionRow(RuntimeCondition.ProfileRead));
            Assert.True(RuntimeItemCatalog.IsSessionRow(RuntimeCondition.VehicleRead));
            Assert.True(RuntimeItemCatalog.IsSessionRow(RuntimeCondition.VehicleLampsRead));
            Assert.False(RuntimeItemCatalog.IsSessionRow(RuntimeCondition.LocalLights));

            // 出しているときは、車両の灯火の指定は影と光、急行灯・尾灯の光はさらに灯りの光がオフなら変えられません。
            RuntimeItem vehicle = RuntimeItemCatalog.Find(RuntimeItemCatalog.VehicleId);
            RuntimeItem marker = RuntimeItemCatalog.Find(RuntimeItemCatalog.MarkerId);
            Assert.True(RuntimeItemCatalog.Available(vehicle, Reader(new[] { "LocalLights = false" })));
            Assert.False(RuntimeItemCatalog.Available(vehicle, Reader(new[] { "Enabled = false" })));
            Assert.False(RuntimeItemCatalog.Available(marker, Reader(new[] { "LocalLights = false" })));
            Assert.True(RuntimeItemCatalog.Available(marker, Reader(ShadowSettings.Default)));
            Assert.Equal(RuntimeItemCatalog.Reason(RuntimeCondition.LocalLights), RuntimeItemCatalog.Reason(RuntimeCondition.VehicleLampsRead));
        }

        [Fact]
        public void ResetTextDependsOnWhetherTheIniExists()
        {
            // ini があるときは今までどおり「設定ファイルの値に戻す」です。登録の表の項目も同じ文です。
            RuntimeItem reset = RuntimeItemCatalog.Find(RuntimeItemCatalog.ResetId);
            Assert.Equal("設定ファイルの値に戻す", RuntimeItemCatalog.ResetLabel(true));
            Assert.Equal("BveShadow.ini の値に戻します。前照灯と灯りの項目も戻ります。", RuntimeItemCatalog.ResetHelp(true));
            Assert.Equal(reset.Label, RuntimeItemCatalog.ResetLabel(true));
            Assert.Equal(reset.Help, RuntimeItemCatalog.ResetHelp(true));

            // BveShadow.dll だけを入れたとき (ini が無いとき) は、初期値に戻します。
            Assert.Equal("初期値に戻す", RuntimeItemCatalog.ResetLabel(false));
            Assert.Equal("BveShadow.ini が無いので、初期値に戻します。前照灯と灯りの項目も戻ります。", RuntimeItemCatalog.ResetHelp(false));
            Assert.True(RuntimeItemCatalog.ResetHelp(false).Length <= 50);
            Assert.Equal("設定ファイル (BveShadow.ini) が無いので、初期値で動きます。", RuntimeItemCatalog.MissingIniLine);
        }

        [Fact]
        public void SaveLogActionFollowsTheReset()
        {
            // 「ログを保存」は、影と光の細かい調整の最後 (設定ファイルの値に戻す の次) に置く操作です (dropin-and-merge A4)。
            RuntimeItem save = RuntimeItemCatalog.Find(RuntimeItemCatalog.SaveLogId);
            RuntimeItem reset = RuntimeItemCatalog.Find(RuntimeItemCatalog.ResetId);
            Assert.Equal("bveshadow.savelog", save.Id);
            Assert.Equal(RuntimeItemKind.Action, save.Kind);
            Assert.Equal("ログを保存", save.Label);
            Assert.Equal(RuntimeItemCatalog.ShadowGroup, save.Group);
            Assert.Equal(RuntimeItemCatalog.LevelDetail, save.Level);
            Assert.Equal(910, save.Order);
            Assert.True(reset.Order < save.Order);
            Assert.Equal(save, Items.Where(x => x.Group == RuntimeItemCatalog.ShadowGroup && x.Level == RuntimeItemCatalog.LevelDetail).OrderBy(x => x.Order).Last());
            Assert.Null(save.Key);
            Assert.Equal("", RuntimeItemCatalog.PersistOf(save));
            Assert.Equal("BveShadow.dll と同じ所に BveShadow.log を書き、このあとも書き足します。", save.Help);

            // 条件は持ちません (影と光がオフでも押せます)。行を出すのは、ログをファイルに書かずに持っている間だけで、
            // それは RuntimeControls が SetCondition(id, () => Log.InMemory, "", 隠す) で渡します。
            Assert.Equal(RuntimeCondition.None, save.Condition);
            Assert.False(RuntimeItemCatalog.IsSessionRow(save.Condition));
            Assert.True(RuntimeItemCatalog.Available(save, Reader(new[] { "Enabled = false" })));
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

        [Fact]
        public void GroupsAreRegisteredBetweenMotionBlurAndVolume()
        {
            // 組は bveshadow (影と光) と lights (前照灯と灯り) の 2 つで、どの項目もそのどちらかに入ります。
            Assert.Equal(new[] { "bveshadow", "lights" }, RuntimeItemCatalog.Groups.Select(g => g.Id).ToArray());
            Assert.Equal(new[] { "影と光", "前照灯と灯り" }, RuntimeItemCatalog.Groups.Select(g => g.Label).ToArray());
            foreach (RuntimeItem item in Items)
                Assert.Contains(item.Group, RuntimeItemCatalog.Groups.Select(g => g.Id));
            // 並びの順は、BVE Visual Tool のモーションブラー (30) と音量 (60) の間で、表の順に大きくなります。
            int previous = 30;
            foreach (RuntimeGroup group in RuntimeItemCatalog.Groups)
            {
                Assert.True(group.Order > previous, group.Id);
                previous = group.Order;
            }
            Assert.True(previous < 60);
        }

        [Fact]
        public void FarShadowRowSitsBetweenBehindAndStation()
        {
            RuntimeItem far = RuntimeItemCatalog.Find("bveshadow.far");
            Assert.Equal("遠くの影", far.Label);
            Assert.Equal("FarShadow", far.Key);
            Assert.Equal(RuntimeItemCatalog.LevelDetail, far.Level);
            Assert.Equal(125, far.Order);
            Assert.True(RuntimeItemCatalog.Find("bveshadow.behind").Order < far.Order && far.Order < RuntimeItemCatalog.Find("bveshadow.station").Order);
            Assert.Equal(new[] { "描画距離まで", "出さない" }, far.Steps);

            Assert.Equal(0, RuntimeItemCatalog.ChoiceIndex(far, Reader(ShadowSettings.Default)));
            Assert.Equal(1, RuntimeItemCatalog.ChoiceIndex(far, Reader(new[] { "FarShadow = off" })));
            // 距離で書いたときは、どの段にも当たりません (hub は「—」と出します)。
            Assert.Equal("800", RuntimeItemCatalog.ReadValue(ShadowSettings.Parse(new[] { "FarShadow = 800" }, null), "FarShadow"));
            Assert.Equal(-1, RuntimeItemCatalog.ChoiceIndex(far, Reader(new[] { "FarShadow = 800" })));

            List<KeyValuePair<string, string>> off = RuntimeItemCatalog.ChoiceChanges(far, 1, Reader(ShadowSettings.Default));
            Assert.False(ShadowSettings.Parse(Lines(off), null).FarShadowEnabled);
            List<KeyValuePair<string, string>> on = RuntimeItemCatalog.ChoiceChanges(far, 0, Reader(new[] { "FarShadow = off" }));
            Assert.True(ShadowSettings.Parse(Lines(on), null).FarShadowEnabled);
        }

        [Fact]
        public void QualityHelpSaysEveryLevelReachesTheDrawDistance()
        {
            string help = RuntimeItemCatalog.Find("bveshadow.quality").Help;
            Assert.Contains("描画距離まで", help);
            Assert.DoesNotContain("遠くまで", help);
        }

        [Fact]
        public void ShadowMapKeysCoverQualityAndFarKeys()
        {
            // 影の画質がまとめて決めるキーと、遠景の影マップのキー (Far で始まるもの) を変えたら、影マップを描き直します。
            foreach (string key in ShadowSettings.QualityKeys)
                Assert.True(RuntimeItemCatalog.TouchesShadowMap(key), key);
            foreach (string key in IniKeyCatalog.All.Select(k => k.Name).Where(n => n.StartsWith("Far", StringComparison.Ordinal) || n.StartsWith("OwnTrain", StringComparison.Ordinal)))
                Assert.True(RuntimeItemCatalog.TouchesShadowMap(key), key);
            Assert.True(RuntimeItemCatalog.TouchesShadowMap("Quality"));
            Assert.True(RuntimeItemCatalog.TouchesShadowMap("softness"));
            // 抜けのある絵の描かせ方は、影を抜く境目 (記録する AlphaRef) を変えます。後ろの描画距離は、影の元になる物を変えます。
            foreach (string key in new[] { "CutoutRender", "CutoutRenderAlpha", "ShadowBackDistance", "CutoutShadow", "AlphaThreshold" })
                Assert.True(RuntimeItemCatalog.TouchesShadowMap(key), key);
            // 運転中の切り替えの項目 (透過物の縁、透過の境目、後ろの建物の影も出す) のキーです。
            foreach (string id in new[] { "bveshadow.behind" })
                Assert.True(RuntimeItemCatalog.TouchesShadowMap(RuntimeItemCatalog.Find(id).Key), id);
            // どれも設定のキーです。
            foreach (string key in RuntimeItemCatalog.ShadowMapKeys)
                Assert.True(IniKeyCatalog.Contains(key), key);
            // 影マップに関わらないキーでは描き直しません (TS HUD で色温度を変えても、遠くの影は描き直されません)。
            Assert.False(RuntimeItemCatalog.TouchesShadowMaps(new[] { "Temperature", "HeadlightColor", "Weather", "SunSeason", "Bloom", RuntimeItemCatalog.HeadlightFollowKey }));
            Assert.True(RuntimeItemCatalog.TouchesShadowMaps(new[] { "Temperature", "Resolution" }));
            Assert.False(RuntimeItemCatalog.TouchesShadowMaps(null));
        }

        [Fact]
        public void LightDirectionKeysDropTheFarShadowMap()
        {
            // 季節や時刻のずれを変えると、光の向きが跳びます。遠景の影マップを出したまま描き直すと、描き終えたフレームで遠くの影の向きが跳ぶので、捨てます。
            foreach (string key in new[] { "SunSeason", "SunTimeOffset", "SunClock", "SunNorth", "SunNorthMode", "SunNorthTrim", "SunLatitude", "SunLongitude", "TimeZoneMeridian", "LightOverride", "LightPitch", "LightYaw", "Weather" })
                Assert.True(RuntimeItemCatalog.TouchesLightDirection(key), key);
            Assert.True(RuntimeItemCatalog.TouchesLightDirection("sunseason"));
            Assert.True(RuntimeItemCatalog.TouchesLightDirection(new[] { "Temperature", "SunSeason" }));
            // 運転中の切り替えの項目 (季節、時刻のずれ、天候) のキーです。
            foreach (RuntimeItem item in RuntimeItemCatalog.Items)
                if (item.Key == "SunSeason" || item.Key == "SunTimeOffset" || item.Key == "SunNorthTrim" || item.Key == "Weather")
                    Assert.True(RuntimeItemCatalog.TouchesLightDirection(item.Key), item.Id);
            // 色や明るさだけのキーと、向きを変えない時刻による変化の入り切りでは捨てません。
            Assert.False(RuntimeItemCatalog.TouchesLightDirection(new[] { "Temperature", "HeadlightColor", "Bloom", "DayCycle", "Quality", "FarShadow" }));
            Assert.False(RuntimeItemCatalog.TouchesLightDirection((string)null));
            Assert.False(RuntimeItemCatalog.TouchesLightDirection((System.Collections.Generic.IEnumerable<string>)null));
            // どれも設定のキーで、影マップを描き直すキーとは重なりません (描き直しは別に頼みます)。
            foreach (string key in RuntimeItemCatalog.LightDirectionKeys)
            {
                Assert.True(IniKeyCatalog.Contains(key), key);
                Assert.False(RuntimeItemCatalog.TouchesShadowMap(key), key);
            }

            // 切り替えを当てる所と、設定ファイルの値に戻す所の両方で、遠景の影マップを捨てます。捨てるだけで、手前の取っておいた影は捨てません。
            string controls = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RuntimeControls.cs"));
            Assert.Contains("if (lightJumps) Renderer.DropFarShadows();", controls);
            Assert.Contains("if (light) Renderer.DropFarShadows();", controls);
            string renderer = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ShadowRenderer.cs"));
            Assert.Contains("public void DropFarShadows() => InvalidateFar();", renderer);
        }
    }
}
