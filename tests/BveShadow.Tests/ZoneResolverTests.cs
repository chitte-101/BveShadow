using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 範囲の解決 (仕様 6.2〜6.6) の試験です。駅の表は、★nanakuro_KTKH★ と 都営浅草線・京急本線 のマップから
    /// Station[…].Put の距離程と停車場リストの駅名を写したもの (Fixtures/Routes/*.csv) です。
    /// </summary>
    public class ZoneResolverTests : ProfileTestBase
    {
        private const string KtkhFolder = @"G:\Documents\BveTs\Scenarios\nanakuro\KTKH\";
        private const string ToeiFolder = @"G:\Documents\BveTs\Scenarios\都営浅草線・京急本線\";
        private const double Inf = double.PositiveInfinity;

        /// <summary>Fixtures/Routes の駅の表を読みます (「駅名,距離程,通過」、# で始まる行は飛ばします)。</summary>
        internal static List<StationPoint> LoadStations(string fixture)
        {
            var stations = new List<StationPoint>();
            foreach (string raw in File.ReadAllLines(FixturePath("Routes", fixture + ".csv"), Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int last = line.LastIndexOf(',');
                int middle = line.LastIndexOf(',', last - 1);
                stations.Add(new StationPoint(
                    line.Substring(0, middle),
                    double.Parse(line.Substring(middle + 1, last - middle - 1), System.Globalization.CultureInfo.InvariantCulture),
                    line.Substring(last + 1) == "true"));
            }
            return stations;
        }

        internal static RouteProfileFile LoadSample(ProfileDiagnostics diag)
        {
            string path = SamplePath("KTKH_浅草線.txt");
            RouteProfileFile file = ProfileCompiler.Load(File.ReadAllBytes(path), path, ProfileLayer.L2Distribution, diag);
            Assert.NotNull(file);
            return file;
        }

        private static RouteProfileFile Compile(string text, string path, ProfileLayer layer, ProfileDiagnostics diag)
        {
            RouteProfileFile file = ProfileCompiler.Load(Encoding.UTF8.GetBytes(text), path, layer, diag);
            Assert.NotNull(file);
            return file;
        }

        private static string Header(ProfileLayer layer)
            => "PluginHeader{ BveShadowVersion = 1.00; PluginType = " + (layer == ProfileLayer.L4User ? "User" : "Route") + "; }\n"
               + (layer == ProfileLayer.L2Distribution ? "Target{ Map = \"*.txt\"; }\n" : string.Empty);

        private static List<ResolvedZone> ResolveSample(string fixture, string mapPath, out ProfileDiagnostics diag)
        {
            diag = new ProfileDiagnostics();
            RouteProfileFile sample = LoadSample(diag);
            return ZoneResolver.Resolve(new[] { sample }, LoadStations(fixture), mapPath, diag);
        }

        private static ResolvedZone Find(List<ResolvedZone> zones, string name) => zones.FirstOrDefault(z => z.Name == name);

        /// <summary>範囲が 1 つで、[a, b] (無限大は開いた側) であることを確かめます。</summary>
        private static void AssertRange(ResolvedZone zone, double a, double b)
        {
            Assert.NotNull(zone);
            ResolvedRange range = Assert.Single(zone.Ranges);
            if (double.IsInfinity(a))
            {
                Assert.True(range.OpenA, $"{zone.Name}: 始まりまで開いているはず ({range.Span})");
            }
            else
            {
                Assert.False(range.OpenA);
                Assert.Equal(a, range.A, 6);
            }
            if (double.IsInfinity(b))
            {
                Assert.True(range.OpenB, $"{zone.Name}: 終わりまで開いているはず ({range.Span})");
            }
            else
            {
                Assert.False(range.OpenB);
                Assert.Equal(b, range.B, 6);
            }
        }

        // ---- 仕様 14.2.4 の表 --------------------------------------------------------

        public static IEnumerable<object[]> Table()
        {
            // マップ, 浅草線 地下 (a, b), 大鳥居 地下 (a, b), 空港線 地下 (a, b), 地下駅の数。NaN は「—」(使わない)。
            const double N = double.NaN;
            yield return new object[] { "KTKH_810H_Map", KtkhFolder + "810H_Map.txt", 87050.0, 99475.0, N, N, N, N, 14 };
            yield return new object[] { "KTKH_1110K_MapC", KtkhFolder + "1110K_MapC.txt", 87050.0, 99475.0, 109697.0, 110097.0, 110790.0, Inf, 18 };
            yield return new object[] { "KTKH_1388K_Map", KtkhFolder + "1388K_Map.txt", 87050.0, 99475.0, 109697.0, 110097.0, 110790.0, Inf, 17 };
            yield return new object[] { "KTKH_1054K_Map", KtkhFolder + "1054K_Map.txt", 87050.0, Inf, N, N, N, N, 20 };
            yield return new object[] { "KTKH_920TH_Map", KtkhFolder + "920TH_Map.txt", -Inf, 106175.0, N, N, N, N, 20 };
            yield return new object[] { "KTKH_1780H_Map", KtkhFolder + "1780H_Map.txt", -Inf, 99475.0, N, N, N, N, 14 };
            yield return new object[] { "KTKH_1608A_Map", KtkhFolder + "1608A_Map.txt", -Inf, 99475.0, N, N, N, N, 1 };
            yield return new object[] { "KTKH_650H_Map", KtkhFolder + "650H_Map.txt", -Inf, 99475.0, 109697.0, 110097.0, 110790.0, Inf, 5 };
            yield return new object[] { "KTKH_650H_MapB", KtkhFolder + "650H_MapB.txt", -Inf, 99475.0, N, N, N, N, 1 };
            yield return new object[] { "KTKH_1682D_Map", KtkhFolder + "1682D_Map.txt", N, N, 109697.0, 110097.0, 110790.0, Inf, 3 };
            yield return new object[] { "KTKH_568_Map", KtkhFolder + "568_Map.txt", N, N, N, N, N, N, 0 };
            yield return new object[] { "Toei_1020N_Map", ToeiFolder + "1020N_Map.txt", -Inf, 99375.0, N, N, N, N, 14 };
            yield return new object[] { "Toei_1388K_Map", ToeiFolder + "1388K_Map.txt", -Inf, 99375.0, 109672.0, 110072.0, 110765.0, Inf, 17 };
            yield return new object[] { "Toei_1542T_Map", ToeiFolder + "1542T_Map.txt", -Inf, 99375.0, 109672.0, 110072.0, 110765.0, Inf, 18 };
            yield return new object[] { "Toei_1608A_Map", ToeiFolder + "1608A_Map.txt", -Inf, 99375.0, N, N, N, N, 1 };
            yield return new object[] { "Toei_920T_MapB", ToeiFolder + "920T_MapB.txt", -Inf, 106075.0, N, N, N, N, 20 };
            yield return new object[] { "Toei_614X_Map", ToeiFolder + "614X_Map.txt", N, N, N, N, N, N, 0 };
        }

        [Theory]
        [MemberData(nameof(Table))]
        public void SampleResolvesLikeSpecTable(string fixture, string map, double asakusaA, double asakusaB, double otoriiA, double otoriiB, double airportA, double airportB, int platforms)
        {
            List<ResolvedZone> zones = ResolveSample(fixture, map, out ProfileDiagnostics diag);

            CheckZone(zones, "浅草線 地下", asakusaA, asakusaB);
            CheckZone(zones, "大鳥居 地下", otoriiA, otoriiB);
            CheckZone(zones, "空港線 地下", airportA, airportB);

            ResolvedZone platform = Find(zones, "地下駅");
            if (platforms == 0)
            {
                Assert.Null(platform);
            }
            else
            {
                Assert.NotNull(platform);
                Assert.Equal(platforms, platform.Ranges.Count);
                Assert.True(platform.IsStations);
            }

            // 650H_MapB の仮の駅のほかに、警告は出ません (使わない区間は情報だけ)。
            if (fixture != "KTKH_650H_MapB")
                Assert.DoesNotContain(diag.Messages, m => m.Severity != ProfileSeverity.Info);
            Assert.Equal(0, diag.Count(ProfileSeverity.Fatal));
        }

        private static void CheckZone(List<ResolvedZone> zones, string name, double a, double b)
        {
            ResolvedZone zone = Find(zones, name);
            if (double.IsNaN(a))
            {
                Assert.True(zone is null, $"Zone『{name}』は使わないはず ({zone?.Summary})");
                return;
            }
            AssertRange(zone, a, b);
        }

        [Fact]
        public void Ktkh810HMatchesSpecLog()
        {
            List<ResolvedZone> zones = ResolveSample("KTKH_810H_Map", KtkhFolder + "810H_Map_2.txt", out ProfileDiagnostics diag);

            // 仕様 14.2.3 のログの例と同じ範囲と説明です。
            ResolvedZone asakusa = Find(zones, "浅草線 地下");
            Assert.Equal("押上(A20) から曳舟(KS46) の方へ 382 m 〜 泉岳寺(A07) から品川(KK01) の方へ 629 m", asakusa.Ranges[0].Description);
            Assert.Equal(14, asakusa.Stations.Count);
            Assert.StartsWith("Zone『浅草線 地下』: 87050〜99475 m (押上(A20) から曳舟(KS46) の方へ 382 m 〜 泉岳寺(A07) から品川(KK01) の方へ 629 m)、長さ 12.4 km、Fade 60 m inside (光は 100 m)、中の駅 14。", asakusa.Summary);
            Assert.Contains("影マップを省く芯 87160〜99365 m (時速 120 km 以下のとき)", asakusa.Summary);
            Assert.Equal(60, asakusa.Ranges[0].VisualFade);
            Assert.Equal(100, asakusa.Ranges[0].LightFade);

            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Info && m.Text == "このマップには糀谷・大鳥居・穴守稲荷が無いので、Zone『大鳥居 地下』を使いません。");
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Info && m.Text == "このマップには穴守稲荷・天空橋が無いので、Zone『空港線 地下』を使いません。");

            ResolvedZone platform = Find(zones, "地下駅");
            Assert.Equal(14, platform.Ranges.Count);
            Assert.Equal("押上(A20)", platform.Ranges[0].Description);
            Assert.Equal(87272, platform.Ranges[0].A);
            Assert.Equal(87447, platform.Ranges[0].B);
            Assert.Equal("泉岳寺(A07)", platform.Ranges[13].Description);
            Assert.Equal(98686, platform.Ranges[13].A);
            Assert.Equal(98861, platform.Ranges[13].B);
            Assert.Equal(new FadeSpec(50, FadePosition.Outside), platform.VisualFade);
            Assert.Equal(new FadeSpec(100, FadePosition.Outside), platform.LightFade);
            Assert.StartsWith("Zone『地下駅』: 14 駅。押上(A20) 87272〜87447 m、本所吾妻橋(A19) 88084〜88259 m、", platform.Summary);
            Assert.EndsWith("泉岳寺(A07) 98686〜98861 m (Fade 50 m outside、光は 100 m)。", platform.Summary);

            // 重ねる順は、ファイルに書いた順です。
            Assert.Equal(new[] { "浅草線 地下", "地下駅" }, zones.Select(z => z.Name));
            Assert.True(zones[0].Order < zones[1].Order);
        }

        [Fact]
        public void PullOutTrackIsReportedAsStationOutsideLists()
        {
            List<ResolvedZone> zones = ResolveSample("KTKH_1608A_Map", KtkhFolder + "1608A_Map.txt", out ProfileDiagnostics diag);

            // 「泉岳寺」は「泉岳寺引上げ線」に当たらないので、地下駅は泉岳寺の 1 駅だけです。引上げ線は情報で知らせます。
            ResolvedZone platform = Find(zones, "地下駅");
            Assert.Equal("泉岳寺", Assert.Single(platform.Ranges).Description);
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Info && m.Text == "Zone『浅草線 地下』の中に、Stations に書いていない駅『泉岳寺引上げ線』があります。");
        }

        [Fact]
        public void DummyStationsAreWarnedAndNotUsed()
        {
            List<ResolvedZone> zones = ResolveSample("KTKH_650H_MapB", KtkhFolder + "650H_MapB.txt", out ProfileDiagnostics diag);

            // 650H_MapB では、空港線の駅が京急本線の上に 1 m おきに置いてあります。
            List<ProfileMessage> warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).ToList();
            // 大鳥居 地下は From と To の両方、空港線 地下は From の候補が仮の駅です。
            Assert.True(warnings.Count == 3, string.Join(" / ", warnings.Select(m => m.Text)));
            Assert.Contains(warnings, m => m.Text == "駅『糀谷(KK12)』と『大鳥居(KK13)』の間が 1 m しかありません。仮の駅とみなし、この候補を使いません。");
            Assert.Contains(warnings, m => m.Text == "駅『穴守稲荷(KK14)』と『大鳥居(KK13)』の間が 1 m しかありません。仮の駅とみなし、この候補を使いません。");
            Assert.Contains(warnings, m => m.Text == "駅『穴守稲荷(KK14)』と『天空橋(KK15)』の間が 1 m しかありません。仮の駅とみなし、この候補を使いません。");
            Assert.Null(Find(zones, "大鳥居 地下"));
            Assert.Null(Find(zones, "空港線 地下"));

            // 京急川崎の位置にある仮の「羽空国際」は、Within で外れます (地上のまま)。
            ResolvedZone platform = Find(zones, "地下駅");
            Assert.Equal("泉岳寺(A07)", Assert.Single(platform.Ranges).Description);
        }

        [Fact]
        public void MistypedStationIsWarnedWithSuggestion()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = Compile(Header(ProfileLayer.L2Distribution)
                + "Zone \"浅草線 地下\"{\n"
                + "    From = \"押上\", \"曳舟\", 382;\n"
                + "    To = \"泉岳寺\", \"品川駅\", 629;\n"
                + "    Underground = yes;\n"
                + "}\n", @"C:\BveShadow.Routes\typo.txt", ProfileLayer.L2Distribution, diag);
            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { file }, LoadStations("KTKH_810H_Map"), KtkhFolder + "810H_Map.txt", diag);

            Assert.Empty(zones);
            ProfileMessage warning = Assert.Single(diag.Messages, m => m.Severity == ProfileSeverity.Warning);
            Assert.Equal("Zone『浅草線 地下』の To が決まりません。このマップに『品川駅』 (もしかして『品川(KK01)』) がありません。", warning.Text);
            Assert.Equal(5, warning.Line);
        }

        [Theory]
        [InlineData("KTKH_810H_Map")]
        [InlineData("KTKH_920TH_Map")]
        [InlineData("KTKH_1110K_MapC")]
        [InlineData("Toei_1388K_Map")]
        public void ReversedMapPointsToSamePlaces(string fixture)
        {
            // 上り向きのマップ (距離程を反転した駅の表) でも、同じ場所を指します。向きは 2 つの駅の距離程から決めるためです。
            const double Mirror = 200000;
            List<StationPoint> stations = LoadStations(fixture);
            List<StationPoint> reversed = stations.Select(s => new StationPoint(s.Name, Mirror - s.Location, s.Pass)).Reverse().ToList();

            var diagA = new ProfileDiagnostics();
            var diagB = new ProfileDiagnostics();
            List<ResolvedZone> forward = ZoneResolver.Resolve(new[] { LoadSample(diagA) }, stations, KtkhFolder + "x_Map.txt", diagA);
            List<ResolvedZone> backward = ZoneResolver.Resolve(new[] { LoadSample(diagB) }, reversed, KtkhFolder + "x_Map.txt", diagB);

            Assert.Equal(forward.Select(z => z.Name), backward.Select(z => z.Name));
            for (int i = 0; i < forward.Count; i++)
            {
                if (forward[i].IsStations) continue;
                ResolvedRange f = Assert.Single(forward[i].Ranges);
                ResolvedRange b = Assert.Single(backward[i].Ranges);
                Assert.Equal(f.OpenA, b.OpenB);
                Assert.Equal(f.OpenB, b.OpenA);
                if (!f.OpenA) Assert.Equal(f.A, Mirror - b.B, 6);
                if (!f.OpenB) Assert.Equal(f.B, Mirror - b.A, 6);
            }
            // 駅のホームは、どちら向きでも同じ駅に作ります (Before・After は列車の進む向きに対して決まります)。
            Assert.Equal(Find(forward, "地下駅")?.Ranges.Count, Find(backward, "地下駅")?.Ranges.Count);
        }

        // ---- 書き換え (仕様 6.6) ---------------------------------------------------------

        [Fact]
        public void SameNameInSameLayerDifferentFilesKeepsBoth()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile a = Compile(Header(ProfileLayer.L2Distribution)
                + "Zone \"地下駅\"{ Stations = \"押上\"; WhiteBalance = 3200; }\n", @"C:\Ext\BveShadow.Routes\KTKH_浅草線.txt", ProfileLayer.L2Distribution, diag);
            RouteProfileFile b = Compile(Header(ProfileLayer.L2Distribution)
                + "Zone \"地下駅\"{ Stations = \"蔵前\"; WhiteBalance = 4000; }\n", @"C:\Ext\BveShadow.Routes\other.txt", ProfileLayer.L2Distribution, diag);

            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { a, b }, LoadStations("KTKH_810H_Map"), KtkhFolder + "810H_Map.txt", diag);

            Assert.Equal(2, zones.Count);
            Assert.Equal("押上(A20)", zones[0].Ranges[0].Description);
            Assert.Equal("蔵前(A17)", zones[1].Ranges[0].Description);
            ProfileMessage warning = Assert.Single(diag.Messages, m => m.Severity == ProfileSeverity.Warning);
            Assert.Equal("ほかのファイル (KTKH_浅草線.txt) にも同じ名前の Zone『地下駅』があります。両方を使います。", warning.Text);
            Assert.Equal(@"C:\Ext\BveShadow.Routes\other.txt", warning.File);
        }

        [Fact]
        public void QualifiedNameOverridesOnlyThatFile()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile a = Compile(Header(ProfileLayer.L2Distribution)
                + "Zone \"地下駅\"{ Stations = \"押上\"; WhiteBalance = 3200; }\n", @"C:\Ext\BveShadow.Routes\KTKH_浅草線.txt", ProfileLayer.L2Distribution, diag);
            RouteProfileFile b = Compile(Header(ProfileLayer.L2Distribution)
                + "Zone \"地下駅\"{ Stations = \"蔵前\"; WhiteBalance = 4000; }\n", @"C:\Ext\BveShadow.Routes\other.txt", ProfileLayer.L2Distribution, diag);
            RouteProfileFile user = Compile(Header(ProfileLayer.L4User)
                + "Zone \"KTKH_浅草線.txt:地下駅\"{ WhiteBalance = 3600; Before = 100; }\n", @"C:\Ext\BveShadow.user.txt", ProfileLayer.L4User, diag);

            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { a, b, user }, LoadStations("KTKH_810H_Map"), KtkhFolder + "810H_Map.txt", diag);

            Assert.Equal(2, zones.Count);
            Assert.Equal(3600f, zones[0].Values.WhiteBalance.Value.Kelvin);
            Assert.Equal(87432 - 100, zones[0].Ranges[0].A);
            Assert.Equal(4000f, zones[1].Values.WhiteBalance.Value.Kelvin);
            Assert.Equal(89794 - 200, zones[1].Ranges[0].A);
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Info && m.Text == "Zone『地下駅』(KTKH_浅草線.txt:3) を書き換えました。");
        }

        [Fact]
        public void UpperLayerOverridesValuesAndKeepsOrderAndRange()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile sample = LoadSample(diag);
            RouteProfileFile user = Compile(Header(ProfileLayer.L4User)
                + "Zone \"地下駅\"{ WhiteBalance = 3600; Exposure = 0; }\n"
                + "Zone \"KTKH_浅草線.txt:空港線 地下\"{ Active = no; }\n"
                + "Zone \"新しい区間\"{ From = 90000; To = 91000; FlatLight = 0.5; }\n"
                + "Zone \"範囲の無い区間\"{ FlatLight = 0.5; }\n", @"C:\Ext\BveShadow.user.txt", ProfileLayer.L4User, diag);

            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { sample, user }, LoadStations("KTKH_1110K_MapC"), KtkhFolder + "1110K_MapC.txt", diag);

            // 空港線 地下は止め、地下駅は値だけを書き換え (範囲と並びの位置はそのまま)、新しい区間は最後に足します。
            Assert.Equal(new[] { "浅草線 地下", "大鳥居 地下", "地下駅", "新しい区間" }, zones.Select(z => z.Name));
            ResolvedZone platform = zones[2];
            Assert.Equal(3600f, platform.Values.WhiteBalance.Value.Kelvin);
            Assert.Equal(0f, platform.Values.Exposure.Value);
            Assert.Equal(0.7f, platform.Values.FlatLight.Value);
            Assert.Equal(0.85f, platform.Values.SaturationScale.Value);
            // 空港線 地下を止めたので、空港線の駅は Within から外れます。
            Assert.Equal(14 + 1, platform.Ranges.Count);
            Assert.Contains(platform.Ranges, r => r.Description == "大鳥居(KK13)");

            Assert.Contains(diag.Messages, m => m.Text == "Zone『空港線 地下』は Active = no なので使いません。");
            Assert.Contains(diag.Messages, m => m.Text == "Zone『範囲の無い区間』には範囲の文が無く、書き換える下の層の Zone もありません。この Zone を使いません。");
            // 作者のファイルの Zone の値は書き換えません (解決ごとに合わせ直します)。
            Assert.Equal(3200f, sample.Zones[3].Values.WhiteBalance.Value.Kelvin);
        }

        [Fact]
        public void RangeStatementReplacesWholeRange()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile sample = LoadSample(diag);
            RouteProfileFile user = Compile(Header(ProfileLayer.L4User)
                + "Zone \"浅草線 地下\"{ From = \"浅草\"; To = \"蔵前\"; }\n"
                + "Zone \"地下駅\"{ Stations = \"押上\", \"西馬込\"; }\n", @"C:\Ext\BveShadow.user.txt", ProfileLayer.L4User, diag);

            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { sample, user }, LoadStations("KTKH_810H_Map"), KtkhFolder + "810H_Map.txt", diag);

            ResolvedZone asakusa = Find(zones, "浅草線 地下");
            AssertRange(asakusa, 88994, 89794);
            // 値は作者のまま、Fade も作者のままです。
            Assert.Equal(ZoneSwitch.Yes, asakusa.Values.Underground.Value);
            // Stations を書いたので、作者の駅の並びと Within は丸ごと置き換わります (Before・After は作者の値のまま)。
            ResolvedZone platform = Find(zones, "地下駅");
            ResolvedRange only = Assert.Single(platform.Ranges);
            Assert.Equal("押上(A20)", only.Description);
            Assert.Equal(87432 - 160, only.A);
            Assert.Equal(87432 + 15, only.B);
        }

        [Fact]
        public void SameFileRepeatedNameMergesIntoEarlierZone()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = Compile(Header(ProfileLayer.L1Author)
                + "Zone \"A\"{ From = \"押上\"; To = \"蔵前\"; Exposure = 0.5; }\n"
                + "Zone \"B\"{ From = \"押上\"; To = \"浅草\"; }\n"
                + "Zone \"A\"{ SaturationScale = 0.5; Fade = 30, center; }\n", @"G:\Route\BveShadow.txt", ProfileLayer.L1Author, diag);

            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { file }, LoadStations("KTKH_810H_Map"), KtkhFolder + "810H_Map.txt", diag);

            Assert.Equal(new[] { "A", "B" }, zones.Select(z => z.Name));
            Assert.Equal(0.5f, zones[0].Values.Exposure.Value);
            Assert.Equal(0.5f, zones[0].Values.SaturationScale.Value);
            Assert.Equal(new FadeSpec(30, FadePosition.Center), zones[0].VisualFade);
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Info && m.Text == "Zone『A』を書き換えました (BveShadow.txt:2)。" && m.Line == 4);
        }

        [Fact]
        public void WithinUnknownZoneIsWarned()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = Compile(Header(ProfileLayer.L1Author)
                + "Zone \"駅\"{ Stations = \"押上\"; Within = \"地下\"; }\n", @"G:\Route\BveShadow.txt", ProfileLayer.L1Author, diag);

            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { file }, LoadStations("KTKH_810H_Map"), KtkhFolder + "810H_Map.txt", diag);

            Assert.Empty(zones);
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Warning && m.Text == "Within の Zone『地下』が、同じファイルにも下の層にもありません。");
        }

        [Fact]
        public void MapBlockAndExcludeMapSelectZones()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = Compile(Header(ProfileLayer.L2Distribution)
                + "Map \"nanakuro\\KTKH\\810H_Map*.txt\"{\n"
                + "    Zone \"蔵前の調整\"{ From = 89600; To = 89830; AmbientOcclusionScale = 0.8; }\n"
                + "}\n"
                + "Zone \"本線\"{ Range = All; ExcludeMap = \"*_Map_2.txt\"; Exposure = 0.1; }\n", @"C:\Ext\BveShadow.Routes\x.txt", ProfileLayer.L2Distribution, diag);
            List<StationPoint> stations = LoadStations("KTKH_810H_Map");

            List<ResolvedZone> on810 = ZoneResolver.Resolve(new[] { file }, stations, KtkhFolder + "810H_Map.txt", diag);
            Assert.Equal(new[] { "蔵前の調整", "本線" }, on810.Select(z => z.Name));
            AssertRange(on810[0], 89600, 89830);
            AssertRange(on810[1], -Inf, Inf);

            List<ResolvedZone> onMap2 = ZoneResolver.Resolve(new[] { file }, stations, KtkhFolder + "810H_Map_2.txt", diag);
            Assert.Equal(new[] { "蔵前の調整" }, onMap2.Select(z => z.Name));

            List<ResolvedZone> on1388 = ZoneResolver.Resolve(new[] { file }, LoadStations("KTKH_1388K_Map"), KtkhFolder + "1388K_Map.txt", diag);
            Assert.Equal(new[] { "本線" }, on1388.Select(z => z.Name));
        }

        [Fact]
        public void ShortInsideFadeShrinksAndUndergroundHasMinimumFade()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = Compile(Header(ProfileLayer.L1Author)
                + "Zone \"短い\"{ From = 1000; To = 1080; Fade = 60; }\n"
                + "Zone \"地下\"{ From = 2000; To = 5000; Fade = 5; Underground = yes; }\n", @"G:\Route\BveShadow.txt", ProfileLayer.L1Author, diag);

            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { file }, new StationPoint[0], @"G:\Route\a_Map.txt", diag);

            // inside で範囲 (80 m) が 2F より短いので、F を範囲の半分 (40 m) にします。光も同じです。
            Assert.Equal(40, zones[0].Ranges[0].VisualFade);
            Assert.Equal(40, zones[0].Ranges[0].LightFade);
            // Underground の Zone は 20 m 未満にしても 20 m、光は 100 m です。
            Assert.Equal(20, zones[1].Ranges[0].VisualFade);
            Assert.Equal(100, zones[1].Ranges[0].LightFade);
        }

        [Fact]
        public void LongUndergroundZoneIsWarned()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = Compile(Header(ProfileLayer.L1Author)
                + "Zone \"長い\"{ From = \"高砂\"; To = \"神奈川新町\"; Underground = yes; }\n", @"G:\Route\BveShadow.txt", ProfileLayer.L1Author, diag);

            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { file }, LoadStations("KTKH_810H_Map"), KtkhFolder + "810H_Map.txt", diag);

            Assert.Single(zones);
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Warning && m.Text.StartsWith("Zone『長い』: Underground の区間が 30 km を超えます (39.4 km)。"));
        }

        [Fact]
        public void PatternMatchingSeveralStationsUsesSmallestLocationAndWarns()
        {
            var stations = new List<StationPoint>
            {
                new StationPoint("品川(1)", 1200, false),
                new StationPoint("品川(2)", 1000, false),
                new StationPoint("大井町", 3000, false),
            };
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = Compile(Header(ProfileLayer.L1Author)
                + "Zone \"x\"{ From = \"品川\"; To = \"大井町\"; }\n", @"G:\Route\BveShadow.txt", ProfileLayer.L1Author, diag);

            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { file }, stations, @"G:\Route\a_Map.txt", diag);

            AssertRange(Assert.Single(zones), 1000, 3000);
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Warning && m.Text == "駅『品川』に 2 つの駅が当たりました。距離程の小さい方 (品川(2) 1000 m) を使います。");
        }

        [Fact]
        public void MapEndNeedsOtherEdgeAsPoint()
        {
            var stations = new List<StationPoint> { new StationPoint("A", 1000, false), new StationPoint("B", 2000, false) };
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = Compile(Header(ProfileLayer.L1Author)
                // From は MapEnd が先、To も MapEnd が先。両方を MapEnd にはできないので、To は後の点の候補で決まります。
                + "Zone \"x\"{ From = MapEnd, \"A\"; To = MapEnd, \"B\"; To = \"B\", \"A\", 100; }\n", @"G:\Route\BveShadow.txt", ProfileLayer.L1Author, diag);

            List<ResolvedZone> zones = ZoneResolver.Resolve(new[] { file }, stations, @"G:\Route\a_Map.txt", diag);

            AssertRange(Assert.Single(zones), -Inf, 1900);
        }
    }
}
