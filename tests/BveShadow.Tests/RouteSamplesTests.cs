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
    /// 路線の指定の見本 (samples\BveShadow.Routes) の試験です。どのファイルも警告なしに読め、Sun{} を書いた見本は北の向きか場所を決められることを確かめます。
    /// 座標を地図と比べた結果 (北の向き、距離の比、点のずれ) は、RouteProfileCheck を BveTs のマップに当てて確かめます。
    /// </summary>
    public class RouteSamplesTests : ProfileTestBase
    {
        private static string SampleDirectory => Path.Combine(AppContext.BaseDirectory, "BveShadow.Routes");

        private static IEnumerable<string> SampleFiles => Directory.GetFiles(SampleDirectory, "*.txt").OrderBy(p => p, StringComparer.Ordinal);

        /// <summary>Sun{} を有効にしてある見本です。見本はどれも Sun{} を有効にして配ります (// を付けたひな形にはしません)。</summary>
        private static readonly string[] ActiveSun =
        {
            "KTKH_浅草線.txt",
            "YellowLine_Jakarta.txt",
            "りんかい線_TWR.txt",
            "中央西線_kuusemi.txt",
            "京成本線_se.txt",
            "副都心線_shuttle.txt",
            "南海高野線_Semboku.txt",
            "新京成線_Shin_Keisei.txt",
            "有楽町線_40winks.txt",
            "東京モノレール_shuttle.txt",
            "東武東上線_tobu_TJ.txt",
            "東海道線_70s.txt",
            "武蔵野線・京葉線_maihime.txt",
            "西武池袋線_nanakuro.txt",
            "阪和線_iz.txt",
            "阪急神戸線_BVE56.txt",
        };

        private static RouteProfileFile Load(byte[] bytes, string path, out ProfileDiagnostics diag)
        {
            diag = new ProfileDiagnostics();
            return ProfileCompiler.Load(bytes, path, ProfileLayer.L2Distribution, diag);
        }

        private static string Problems(ProfileDiagnostics diag)
            => string.Join(Environment.NewLine, diag.Messages.Where(m => m.Severity != ProfileSeverity.Info).Select(m => m.ToString()));

        [Fact]
        public void EverySampleReadsWithoutWarnings()
        {
            Assert.True(SampleFiles.Count() >= 16);
            foreach (string path in SampleFiles)
            {
                RouteProfileFile file = Load(File.ReadAllBytes(path), path, out ProfileDiagnostics diag);
                Assert.True(file != null, Path.GetFileName(path) + ": " + Problems(diag));
                Assert.True(!diag.Messages.Any(m => m.Severity != ProfileSeverity.Info), Path.GetFileName(path) + ": " + Problems(diag));
                Assert.Equal("Route", file.Header.Type);
                Assert.NotEmpty(file.Target.Map);
            }
        }

        [Fact]
        public void ActiveSunBlocksAreTheCheckedRoutes()
        {
            var active = new List<string>();
            foreach (string path in SampleFiles)
            {
                RouteProfileFile file = Load(File.ReadAllBytes(path), path, out _);
                if (file.Suns.Count > 0) active.Add(Path.GetFileName(path));
            }
            Assert.Equal(ActiveSun.OrderBy(n => n, StringComparer.Ordinal), active.OrderBy(n => n, StringComparer.Ordinal));
        }

        [Fact]
        public void EveryActiveSunDecidesNorthOrSite()
        {
            foreach (string name in ActiveSun)
            {
                string path = Path.Combine(SampleDirectory, name);
                RouteProfileFile file = Load(File.ReadAllBytes(path), path, out _);
                Assert.NotEmpty(file.Suns);
                foreach (SunSpec sun in file.Suns) CheckSun(name, sun);
            }
        }

        [Fact]
        public void KtkhSunJoinsTheLongestEndsFirst()
        {
            string path = Path.Combine(SampleDirectory, "KTKH_浅草線.txt");
            RouteProfileFile file = Load(File.ReadAllBytes(path), path, out ProfileDiagnostics diag);
            Assert.Empty(Problems(diag));
            Assert.Equal(2, file.Suns.Count);

            // ファイルの頭の Sun: 駅ごとの点と、北を決める Line。初めの Line は長いシナリオの両端 (京成高砂〜金沢文庫) です。
            SunSpec top = file.Suns[0];
            Assert.Null(top.MapCondition);
            Assert.True(top.Points.Count >= 70, top.Points.Count.ToString());
            Assert.Equal("『高砂』〜『金沢文庫』", top.Lines[0].DisplayName);
            Assert.True(top.Lines.Count >= 20);
            Assert.Equal(SunFit.Ends, top.Fit);
            Assert.Equal(9, top.UtcOffset);

            // 650H_MapB は空港線の駅が仮の位置なので、京急蒲田までの駅だけで決めます。
            SunSpec mapB = file.Suns[1];
            Assert.True(mapB.MapCondition.Matches(@"g:\bvets\scenarios\nanakuro\ktkh\650h_mapb.txt"));
            Assert.Equal("『泉岳寺』〜『京急蒲田』", Assert.Single(mapB.Lines).DisplayName);
        }

        /// <summary>駅ごとに点を書き、北を決める 2 駅を Line で結んだ見本です。初めの Line は、いちばん長いシナリオの両端です。</summary>
        public static IEnumerable<object[]> LinedSamples => new[]
        {
            new object[] { "京成本線_se.txt", "『青砥』〜『成田空港*』", 45 },
            new object[] { "南海高野線_Semboku.txt", "『和泉中央』〜『なんば』", 16 },
            new object[] { "新京成線_Shin_Keisei.txt", "『松戸』〜『京成津田沼』", 24 },
            new object[] { "東京モノレール_shuttle.txt", "『モノレール浜松町』〜『羽田空港第2ビル』", 11 },
            new object[] { "東海道線_70s.txt", "『東京』〜『沼津』", 42 },
            new object[] { "武蔵野線・京葉線_maihime.txt", "『府中本町』〜『南船橋』", 80 },
            new object[] { "西武池袋線_nanakuro.txt", "『池袋』〜『保谷』", 15 },
            new object[] { "阪和線_iz.txt", "『天王寺』〜『和歌山』", 37 },
            new object[] { "阪急神戸線_BVE56.txt", "『*新開地』〜『*梅田』", 26 },
            new object[] { "YellowLine_Jakarta.txt", "『Jatinegara』〜『Kampung Bandan』", 6 },
            new object[] { "東武東上線_tobu_TJ.txt", "『池袋』〜『川越』", 8 },
        };

        [Theory]
        [MemberData(nameof(LinedSamples))]
        public void LinedSamplesJoinTheEndsOfTheLongestScenarioFirst(string name, string firstLine, int minPoints)
        {
            string path = Path.Combine(SampleDirectory, name);
            RouteProfileFile file = Load(File.ReadAllBytes(path), path, out ProfileDiagnostics diag);
            Assert.Empty(Problems(diag));
            SunSpec sun = Assert.Single(file.Suns);
            Assert.True(sun.Points.Count >= minPoints, name + ": " + sun.Points.Count);
            Assert.Equal(firstLine, sun.Lines[0].DisplayName);
            Assert.Equal(SunFit.Ends, sun.Fit);
        }

        [Fact]
        public void NoSampleShipsACommentedSunTemplate()
        {
            // 見本は、マップの形が地図と違っても Sun{} を有効にして配ります (ずれる区間は見本の頭に書きます)。
            foreach (string path in SampleFiles)
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                Assert.False(TryUncommentSun(text, out _), Path.GetFileName(path));
            }
            Assert.Equal(SampleFiles.Count(), ActiveSun.Length);
        }

        /// <summary>点が 2 つ以上 (駅名はどれも違う)、点 1 つと Bearing、North、または場所だけ (緯度と経度) のどれかであることを確かめます。</summary>
        private static void CheckSun(string name, SunSpec sun)
        {
            if (sun.Points.Count >= 2)
            {
                Assert.True(sun.Points.Select(p => p.Station ?? p.Location?.ToString()).Distinct().Count() == sun.Points.Count, name);
                foreach (SunPointSpec point in sun.Points)
                {
                    Assert.InRange(point.Latitude, -90, 90);
                    Assert.InRange(point.Longitude, -180, 180);
                }
                return;
            }
            if (sun.Points.Count == 1 && sun.Bearings.Count > 0) return;
            if (sun.North.HasValue) return;
            Assert.True(sun.Points.Count == 0 && sun.Latitude.HasValue && sun.Longitude.HasValue && sun.UtcOffset.HasValue, name + ": Sun に点が足りません。");
        }

        /// <summary>「// Sun{」から「// }」までの行の頭の「// 」を外します。そういう行が無ければ false です。</summary>
        private static bool TryUncommentSun(string text, out string result)
        {
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            int start = Array.FindIndex(lines, l => l.TrimEnd() == "// Sun{");
            result = null;
            if (start < 0) return false;
            int end = Array.FindIndex(lines, start + 1, l => l.TrimEnd() == "// }");
            Assert.True(end > start);
            for (int i = start; i <= end; i++)
            {
                if (lines[i].StartsWith("// ", StringComparison.Ordinal)) lines[i] = lines[i].Substring(3);
            }
            result = string.Join("\n", lines);
            return true;
        }
    }
}
