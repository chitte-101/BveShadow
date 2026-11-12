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

        /// <summary>Sun{} を有効にしてある見本です。ほかの見本の Sun{} は // を付けたひな形です。</summary>
        private static readonly string[] ActiveSun =
        {
            "YellowLine_Jakarta.txt",
            "りんかい線_TWR.txt",
            "中央西線_kuusemi.txt",
            "副都心線_shuttle.txt",
            "有楽町線_40winks.txt",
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
                SunSpec sun = Assert.Single(file.Suns);
                CheckSun(name, sun);
            }
        }

        [Fact]
        public void TemplateSunBlocksReadWithoutWarningsWhenUncommented()
        {
            int templates = 0;
            foreach (string path in SampleFiles)
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                if (!TryUncommentSun(text, out string uncommented)) continue;
                templates++;
                string name = Path.GetFileName(path);
                bool placeholder = uncommented.Contains("緯度, 経度");
                // 座標をまだ書いていないひな形は、仮の数を入れて形だけを確かめます。
                if (placeholder) uncommented = uncommented.Replace("緯度, 経度", "35.0, 139.0");
                RouteProfileFile file = Load(Encoding.UTF8.GetBytes(uncommented), path, out ProfileDiagnostics diag);
                Assert.True(file != null, name + ": " + Problems(diag));
                Assert.True(!diag.Messages.Any(m => m.Severity != ProfileSeverity.Info), name + ": " + Problems(diag));
                SunSpec sun = Assert.Single(file.Suns);
                if (!placeholder) CheckSun(name, sun);
                else Assert.True(sun.Points.Count >= 2, name);
            }
            Assert.Equal(11, templates);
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
