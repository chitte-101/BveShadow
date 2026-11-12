using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// README.md と docs (GUI-BETA.md、VALIDATION.md) に書いた場所・数・比が、コードと計測の記録に合っているかを確かめます。
    /// </summary>
    public class ReadmeAccuracyTests
    {
        private static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name), Encoding.UTF8);

        [Fact]
        public void FoldersAreNextToTheDll()
        {
            // BveShadow は BveShadow.dll と同じフォルダーで BveShadow.Routes・BveShadow.Vehicles・BveShadow.user.txt を探します
            // (ProfileCatalog、VehicleCatalog)。DLL だけを入れたときは Extensions の直下なので、「BveShadow\」を前に付けた場所は書きません。
            string readme = Read("README.md");
            foreach (string name in new[] { ProfileCatalog.DistributionFolderName, ProfileCatalog.UserFileName, VehicleCatalog.DistributionFolderName })
            {
                Assert.DoesNotContain("`BveShadow\\" + name, readme);
                Assert.DoesNotContain("`BveShadow` フォルダーの中の `" + name, readme);
            }
            Assert.Contains("`Extensions\\" + ProfileCatalog.DistributionFolderName + "\\`", readme);
            Assert.Contains("`Extensions\\" + VehicleCatalog.DistributionFolderName + "\\" + VehicleCatalog.PresetFolderName + "\\`", readme);
            // zip の中の見本は BveShadow フォルダーの下の samples です (tools/package.ps1)。
            Assert.DoesNotContain("`samples\\", readme);
            Assert.Contains("`BveShadow\\samples\\" + ProfileCatalog.DistributionFolderName, readme);
        }

        [Fact]
        public void SpecRowIsOnTheFirstPage()
        {
            // 「この PC」の行は最初のページ (LevelBasic) の影の画質のすぐ下です (ShadowExtension.SpecCheck.cs UpdateSpecRow)。
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Source", "ShadowExtension.SpecCheck.cs"), Encoding.UTF8);
            Assert.Contains("RuntimeItemCatalog.ShadowGroup, RuntimeItemCatalog.LevelBasic, SpecRowOrder", source);

            string readme = Read("README.md");
            string first = readme.Split('\n').Single(l => l.StartsWith("| 最初のページ |", StringComparison.Ordinal));
            string detail = readme.Split('\n').Single(l => l.StartsWith("| 細かい調整 > 影と光 |", StringComparison.Ordinal));
            Assert.Contains("この PC", first);
            Assert.True(first.IndexOf("影の画質", StringComparison.Ordinal) < first.IndexOf("この PC", StringComparison.Ordinal));
            Assert.DoesNotContain("この PC", detail);

            string gui = Read("GUI-BETA.md");
            Assert.Contains("この PC", gui.Split('\n').Single(l => l.StartsWith("- 最初のページ:", StringComparison.Ordinal)));
            Assert.DoesNotContain("この PC", gui.Split('\n').Single(l => l.StartsWith("- 細かい調整 > 影と光:", StringComparison.Ordinal)));
        }

        [Fact]
        public void OldHubItemCountMatchesTheCatalog()
        {
            // 古い hub (版 1) に渡す項目の数です (RuntimeControls.RegisterVisualToolItems と同じ選び方)。
            int count = RuntimeItemCatalog.Items.Count(x => x.Level <= RuntimeItemCatalog.LevelDetail
                && (x.Kind == RuntimeItemKind.Toggle || x.Kind == RuntimeItemKind.Choice)
                && x.Condition != RuntimeCondition.VehicleRead && x.Condition != RuntimeCondition.VehicleLampsRead);
            Assert.Contains($"今までのページの形で {count} 項目を出します", Read("README.md"));
            Assert.Contains($"最初のページと細かい調整の{count}項目を", Read("GUI-BETA.md"));
        }

        [Fact]
        public void LegacyExceptionsAreWritten()
        {
            // SunNorthMode = legacy では北の向きの補正が効かず、ini か legacy では Sun{} の場所も使いません (ShadowRenderer、SunYaw)。
            string[] readme = Read("README.md").Split('\n');
            Assert.Contains("legacy", readme.Single(l => l.StartsWith("| `SunNorthTrim` |", StringComparison.Ordinal)));
            foreach (string key in new[] { "SunLatitude", "SunLongitude", "TimeZoneMeridian" })
                Assert.Contains("`ini` か `legacy` のときを除きます", readme.Single(l => l.StartsWith("| `" + key + "` |", StringComparison.Ordinal)));
            string ini = Read("BveShadow.ini");
            Assert.DoesNotContain("(SunNorthMode = ini のときを除きます)", ini);
            Assert.Contains("(SunNorthMode が ini か legacy のときを除きます)", ini);
        }

        [Fact]
        public void SpeedRatiosMatchTheValidationTables()
        {
            // README の「37c3106 と比べて」の比は、VALIDATION.md の昼と夜の表 (37c3106 → 今の版) の平均の比の幅です。
            string[] validation = Read("VALIDATION.md").Split('\n');
            string day = Range(validation, "昼、37c3106 → 今の版:");
            string night = Range(validation, "夜、37c3106 → 今の版:");
            string expected = "昼は " + day + "、夜は " + night;
            string readme = Read("README.md");
            Assert.Equal(2, Regex.Matches(readme, Regex.Escape(expected)).Count);
        }

        [Fact]
        public void ShippedDocsHaveNoUnverifiedLines()
        {
            foreach (string name in new[] { "README.md", "GUI-BETA.md", "VALIDATION.md" })
            {
                string text = Read(name);
                foreach (string phrase in new[] { "未確認", "確かめていません", "動作確認していません", "保証していません" })
                    Assert.False(text.Contains(phrase), $"{name} に「{phrase}」があります。");
            }
        }

        /// <summary>表の CPU 平均と GPU 平均の比の幅を「CPU が a〜b 倍、GPU が c〜d 倍」にします。</summary>
        private static string Range(string[] lines, string title)
        {
            int start = Array.FindIndex(lines, l => l.TrimEnd('\r') == title);
            Assert.True(start >= 0, title);
            var cpu = new List<double>();
            var gpu = new List<double>();
            var ratio = new Regex(@"\(([0-9.]+)\)");
            for (int i = start + 1; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                if (!line.StartsWith("| ", StringComparison.Ordinal))
                {
                    if (cpu.Count > 0) break;
                    continue;
                }
                string[] cells = line.Split('|');
                if (cells.Length < 6 || !ratio.IsMatch(cells[2])) continue;
                cpu.Add(double.Parse(ratio.Match(cells[2]).Groups[1].Value, CultureInfo.InvariantCulture));
                gpu.Add(double.Parse(ratio.Match(cells[4]).Groups[1].Value, CultureInfo.InvariantCulture));
            }
            Assert.Equal(4, cpu.Count);
            string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
            return $"CPU が {F(cpu.Min())}〜{F(cpu.Max())} 倍、GPU が {F(gpu.Min())}〜{F(gpu.Max())} 倍";
        }
    }
}
