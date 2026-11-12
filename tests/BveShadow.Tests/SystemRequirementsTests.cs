using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using BveShadow.Core;
using Xunit;

namespace BveShadow.Tests
{
    /// <summary>起動時の PC の様子の判定 (SystemRequirements) です。</summary>
    public class SystemRequirementsTests
    {
        private static GpuAdapterInfo Gpu(string name, int vendor, long dedicatedMB, long sharedMB = 8192)
            => new GpuAdapterInfo { Name = name, VendorId = vendor, DeviceId = 1, DedicatedMB = dedicatedMB, SharedMB = sharedMB };

        private static PcSpecs Pc(GpuAdapterInfo gpu, int threads, long ramMB, int shader = 30, string cpu = "CPU")
            => new PcSpecs
            {
                CapsRead = true,
                Gpu = gpu,
                PixelShader = shader,
                VertexShader = shader,
                MaxTextureSize = 16384,
                FloatTarget = true,
                DepthTarget = true,
                CpuName = cpu,
                LogicalCores = threads,
                RamMB = ramMB,
                Windows = "Windows 11 (26100)",
                DetectMs = 42,
            };

        private static SpecVerdict Judge(PcSpecs specs) => SystemRequirements.Evaluate(specs, 2048, 2048);

        private const int Nvidia = 0x10DE, Amd = 0x1002, Intel = 0x8086;

        private static PcSpecs HighEnd() => Pc(Gpu("NVIDIA GeForce RTX 3060 Laptop GPU", Nvidia, 6 * 1024 - 100), 16, 32 * 1024 - 300, cpu: "11th Gen Intel(R) Core(TM) i7-11800H @ 2.30GHz");

        [Fact]
        public void HighEndPcIsRecommended()
        {
            SpecVerdict verdict = Judge(HighEnd());
            Assert.Equal(SpecTier.Recommended, verdict.Tier);
            Assert.Empty(verdict.Missing);
            Assert.Empty(verdict.Short);
            Assert.Null(SystemRequirements.NoticeText(verdict, null, "medium"));
            Assert.Null(SystemRequirements.StatusText(verdict, null));
        }

        [Fact]
        public void MidRangePcMeetsTheMinimum()
        {
            SpecVerdict verdict = Judge(Pc(Gpu("NVIDIA GeForce GTX 1050 Ti", Nvidia, 4096), 4, 8192));
            Assert.Equal(SpecTier.Minimum, verdict.Tier);
            Assert.Null(SystemRequirements.NoticeText(verdict, null, "medium"));
        }

        [Fact]
        public void RecentIntegratedGpuMeetsTheMinimum()
        {
            SpecVerdict verdict = Judge(Pc(Gpu("Intel(R) Iris(R) Xe Graphics", Intel, 128), 8, 16384));
            Assert.True(verdict.Integrated);
            Assert.Equal(SpecTier.Minimum, verdict.Tier);
        }

        [Fact]
        public void OldIntegratedGpuIsBelowTheMinimum()
        {
            SpecVerdict verdict = Judge(Pc(Gpu("Intel(R) UHD Graphics 620", Intel, 128), 8, 8192));
            Assert.Equal(SpecTier.BelowMinimum, verdict.Tier);
            Assert.Single(verdict.Short);
            Assert.StartsWith("GPU の速さ (Intel(R) UHD Graphics 620。", verdict.Short[0]);
        }

        [Fact]
        public void VeryOldPcIsBelowTheMinimumOrUnsupported()
        {
            // シェーダー 3.0 はあるが遅く、メモリも少ない PC です。
            SpecVerdict old = Judge(Pc(Gpu("NVIDIA GeForce GT 220", Nvidia, 1024), 2, 2048));
            Assert.Equal(SpecTier.BelowMinimum, old.Tier);
            Assert.Equal(2, old.Short.Count);
            Assert.Contains(old.Short, s => s.StartsWith("メモリ (2 GB。", StringComparison.Ordinal));

            // シェーダー 2.0 までの GPU では影を出せません。
            SpecVerdict ancient = Judge(Pc(Gpu("Mobile Intel(R) 945 Express Chipset Family", Intel, 64), 2, 2048, shader: 20));
            Assert.Equal(SpecTier.Unsupported, ancient.Tier);
            Assert.Equal(new[] { "頂点シェーダー 3.0", "ピクセルシェーダー 3.0" }, ancient.Missing);
        }

        [Fact]
        public void MissingFormatsAndSmallVramAreHardFailures()
        {
            PcSpecs specs = Pc(Gpu("NVIDIA GeForce 8400 GS", Nvidia, 256), 2, 4096);
            specs.FloatTarget = false;
            specs.MaxTextureSize = 1024;
            SpecVerdict verdict = Judge(specs);
            Assert.Equal(SpecTier.Unsupported, verdict.Tier);
            Assert.Equal(new[] { "R32F の描画先", "2048px のテクスチャ", "VRAM (影に約 436 MB、この GPU は 256 MB)" }, verdict.Missing);
        }

        [Fact]
        public void HybridLaptopIsNotJudged()
        {
            // BVE の Direct3D 9 が内蔵の GPU を見せていても、もう 1 枚の GPU で描いていることがあります。分からないときは知らせません。
            PcSpecs specs = Pc(Gpu("Intel(R) UHD Graphics 620", Intel, 128), 8, 16384);
            specs.OtherGpus.Add(Gpu("NVIDIA GeForce RTX 3050 Laptop GPU", Nvidia, 4096, 8000));
            SpecVerdict verdict = Judge(specs);
            Assert.True(verdict.Hybrid);
            Assert.Equal(SpecTier.Unknown, verdict.Tier);
            Assert.Null(SystemRequirements.NoticeText(verdict, null, "medium"));
        }

        [Fact]
        public void UnreadCapsAreNotJudged()
        {
            Assert.Equal(SpecTier.Unknown, Judge(new PcSpecs()).Tier);
            Assert.Equal(SpecTier.Unknown, SystemRequirements.Evaluate(null, 2048, 2048).Tier);
        }

        [Theory]
        [InlineData("NVIDIA GeForce RTX 4090", Nvidia, 24576, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce GTX 1650", Nvidia, 4096, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce GTX 1060 6GB", Nvidia, 6144, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce GTX 970", Nvidia, 4096, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce GTX 1050", Nvidia, 2048, GpuClass.Minimum)]
        [InlineData("NVIDIA GeForce GTX 960", Nvidia, 2048, GpuClass.Minimum)]
        [InlineData("NVIDIA GeForce GTX 750 Ti", Nvidia, 2048, GpuClass.BelowMinimum)]
        [InlineData("NVIDIA GeForce MX450", Nvidia, 2048, GpuClass.Minimum)]
        [InlineData("NVIDIA GeForce MX250", Nvidia, 2048, GpuClass.BelowMinimum)]
        [InlineData("NVIDIA GeForce GT 1030", Nvidia, 2048, GpuClass.BelowMinimum)]
        [InlineData("AMD Radeon RX 6600", Amd, 8192, GpuClass.Recommended)]
        [InlineData("Radeon RX 580 Series", Amd, 8192, GpuClass.Recommended)]
        [InlineData("AMD Radeon RX 560", Amd, 4096, GpuClass.Minimum)]
        [InlineData("AMD Radeon RX 550", Amd, 2048, GpuClass.BelowMinimum)]
        [InlineData("AMD Radeon 780M Graphics", Amd, 512, GpuClass.Minimum)]
        [InlineData("AMD Radeon(TM) Graphics", Amd, 512, GpuClass.BelowMinimum)]
        [InlineData("AMD Radeon(TM) Vega 8 Graphics", Amd, 512, GpuClass.BelowMinimum)]
        [InlineData("Intel(R) Arc(TM) A770 Graphics", Intel, 16384, GpuClass.Recommended)]
        [InlineData("Intel(R) Arc(TM) A380 Graphics", Intel, 6144, GpuClass.Minimum)]
        [InlineData("Intel(R) Arc(TM) Graphics", Intel, 128, GpuClass.Minimum)]
        [InlineData("Intel(R) Iris(R) Xe Graphics", Intel, 128, GpuClass.Minimum)]
        [InlineData("Intel(R) HD Graphics 4600", Intel, 128, GpuClass.BelowMinimum)]
        [InlineData("Some Future GPU", 0x1234, 8192, GpuClass.Recommended)]
        [InlineData("Some Future GPU", 0x1234, 512, GpuClass.BelowMinimum)]
        [InlineData("Some Future iGPU", 0x1234, 128, GpuClass.Unknown)]
        public void GpuNamesAreClassified(string name, int vendor, long dedicated, GpuClass expected)
            => Assert.Equal(expected, SystemRequirements.ClassifyGpu(Gpu(name, vendor, dedicated)));

        // ---- 画質の決まり ------------------------------------------------------------------------

        [Fact]
        public void BelowMinimumStartsLowOnlyWithTheDefaultQuality()
        {
            Assert.Equal("low", SystemRequirements.StartQuality(SpecTier.BelowMinimum, "medium", false));
            Assert.Equal("low", SystemRequirements.StartQuality(SpecTier.BelowMinimum, " Medium ", false));
            // ini で選んだ画質 (既定と違う) は、そのままにします。
            Assert.Null(SystemRequirements.StartQuality(SpecTier.BelowMinimum, "high", false));
            Assert.Null(SystemRequirements.StartQuality(SpecTier.BelowMinimum, "low", false));
            // 一時停止の画面などで画質を選んだあとも、そのままにします。
            Assert.Null(SystemRequirements.StartQuality(SpecTier.BelowMinimum, "medium", true));
            // 目安を満たす PC と、判定できない PC では変えません。
            foreach (SpecTier tier in new[] { SpecTier.Unknown, SpecTier.Unsupported, SpecTier.Minimum, SpecTier.Recommended })
                Assert.Null(SystemRequirements.StartQuality(tier, "medium", false));
        }

        [Fact]
        public void DefaultQualityIsTheShippedOne()
        {
            Assert.Equal(SystemRequirements.DefaultQuality, ShadowSettings.Default.Quality);
            string[] shipped = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BveShadow.ini"));
            Assert.Equal(SystemRequirements.DefaultQuality, ShadowSettings.Parse(shipped, null).Quality);
            foreach (string quality in new[] { "low", "medium", "high", "ultra" })
                Assert.Equal(ShadowSettings.Parse(new[] { "Quality = " + quality }, null).CascadeDistances.Count, SystemRequirements.CascadesOf(quality));
        }

        // ---- SpecCheck の切り替え ------------------------------------------------------------------

        [Fact]
        public void SpecCheckKeyIsAutoByDefaultAndCanBeTurnedOff()
        {
            Assert.Equal("auto", ShadowSettings.Default.SpecCheck);
            string[] shipped = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BveShadow.ini"));
            Assert.Equal("auto", ShadowSettings.Parse(shipped, null).SpecCheck);
            Assert.Equal("off", ShadowSettings.Parse(new[] { "SpecCheck = Off" }, null).SpecCheck);

            var warnings = new List<string>();
            Assert.Equal("auto", ShadowSettings.Parse(new[] { "SpecCheck = maybe" }, warnings).SpecCheck);
            Assert.Single(warnings);

            // 細かい設定の [Debug] に置き、一時停止の画面の項目にはしません。
            int debug = Array.FindIndex(shipped, l => l.Trim() == "[Debug]");
            int key = Array.FindIndex(shipped, l => l.StartsWith("SpecCheck", StringComparison.Ordinal));
            int sun = Array.FindIndex(shipped, l => l.Trim() == "[Sun]");
            Assert.True(debug >= 0 && debug < key && key < sun, $"[Debug] {debug}、SpecCheck {key}、[Sun] {sun}");
            Assert.DoesNotContain(RuntimeItemCatalog.Items, item => string.Equals(item.Key, "SpecCheck", StringComparison.OrdinalIgnoreCase));
        }

        // ---- 毎フレームの処理 (ソースを読んで確かめます) ---------------------------------------------

        [Fact]
        public void PerFrameCheckIsOneFlagAfterTheResultIsUsed()
        {
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Source", "ShadowExtension.SpecCheck.cs"), Encoding.UTF8);
            Match body = Regex.Match(source, @"private void UpdateSpecCheck\(\)\s*\{\s*(?<first>[^\r\n]+)\s*(?<second>[^\r\n]+)\s*(?<third>[^\r\n]+)\s*\}");
            Assert.True(body.Success, "UpdateSpecCheck が見つかりません。");
            Assert.Equal("if (SpecHandled) return;", body.Groups["first"].Value.Trim());
            // 判定するまでも、タスクの IsCompleted を見るだけで、確保しません。
            Assert.Equal("if (SpecTask is null || !SpecTask.IsCompleted) return;", body.Groups["second"].Value.Trim());
            Assert.Equal("HandleSpecResult();", body.Groups["third"].Value.Trim());

            string extension = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Source", "ShadowExtension.cs"), Encoding.UTF8);
            Assert.Equal(2, Regex.Matches(extension, @"UpdateSpecCheck\(\);").Count);   // Tick とフレームの描き始め
            Assert.Contains("!SpecBlocked", extension);                                    // 影を出せない GPU では IsActive が偽
            // 調べるのは別のスレッドで、読み込み時に 1 回だけです。
            Assert.Contains("Task.Run((Func<PcSpecs>)SpecProbe.Detect)", source);
            Assert.DoesNotContain("ManagementObject", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Source", "SpecProbe.cs"), Encoding.UTF8));
        }

        // ---- 文 ------------------------------------------------------------------------------------

        [Fact]
        public void SpecLineSnapshot()
        {
            Assert.Equal(
                "GPU: NVIDIA GeForce RTX 3060 Laptop GPU (VRAM 6 GB) / シェーダー 3.0 / CPU: 11th Gen Intel(R) Core(TM) i7-11800H @ 2.30GHz (16 スレッド) / メモリ: 32 GB / Windows 11 (26100)",
                SystemRequirements.SpecLine(HighEnd()));

            PcSpecs laptop = Pc(Gpu("Intel(R) UHD Graphics 620", Intel, 128), 8, 8000, cpu: "Intel(R) Core(TM) i5-8250U CPU @ 1.60GHz");
            laptop.OtherGpus.Add(Gpu("NVIDIA GeForce MX150", Nvidia, 2048));
            Assert.Equal(
                "GPU: Intel(R) UHD Graphics 620 (内蔵)、ほかに NVIDIA GeForce MX150 (VRAM 2 GB) / シェーダー 3.0 / CPU: Intel(R) Core(TM) i5-8250U CPU @ 1.60GHz (8 スレッド) / メモリ: 8 GB / Windows 11 (26100)",
                SystemRequirements.SpecLine(laptop));
        }

        [Fact]
        public void LogLineSnapshot()
        {
            Assert.Equal(
                "PC の様子 (調べた時間 42 ms): GPU: NVIDIA GeForce RTX 3060 Laptop GPU (VRAM 6 GB) / シェーダー 3.0 / CPU: 11th Gen Intel(R) Core(TM) i7-11800H @ 2.30GHz (16 スレッド) / メモリ: 32 GB / Windows 11 (26100)。判定: 推奨を満たします。",
                SystemRequirements.LogLine(HighEnd(), Judge(HighEnd())));
        }

        [Fact]
        public void NoticeSnapshots()
        {
            SpecVerdict below = Judge(Pc(Gpu("Intel(R) UHD Graphics 620", Intel, 128), 8, 8192));
            Assert.Equal(
                "この PC は BveShadow の目安に届きません。足りないもの: GPU の速さ (Intel(R) UHD Graphics 620。目安は "
                + SystemRequirements.MinimumGpuExamples + " 以上)。影の画質を「低」で始めました。一時停止の画面で変えられます。"
                + "合う画質は BveShadowBenchmark.exe で調べられます。",
                SystemRequirements.NoticeText(below, "low", "low"));
            Assert.Equal(
                "この PC は BveShadow の目安に届きません。足りないもの: GPU の速さ (Intel(R) UHD Graphics 620。目安は "
                + SystemRequirements.MinimumGpuExamples + " 以上)。影の画質は選んだまま (「高」) にしています。"
                + "合う画質は BveShadowBenchmark.exe で調べられます。",
                SystemRequirements.NoticeText(below, null, "high"));
            Assert.Equal("目安に届かないので、画質「低」で始めました", SystemRequirements.StatusText(below, "low"));
            Assert.Equal("目安に届きません", SystemRequirements.StatusText(below, null));

            SpecVerdict unsupported = Judge(Pc(Gpu("Old GPU", 0x1234, 64, 0), 2, 4096, shader: 20));
            Assert.Equal(
                "この GPU では影を出せないので、影を切りました。無いもの: 頂点シェーダー 3.0、ピクセルシェーダー 3.0、VRAM (影に約 436 MB、この GPU は 64 MB)。"
                + "PC の様子は BveShadowBenchmark.exe で調べられます。",
                SystemRequirements.NoticeText(unsupported, null, "medium"));
            Assert.Equal("影を出せません (頂点シェーダー 3.0、ピクセルシェーダー 3.0、VRAM (影に約 436 MB、この GPU は 64 MB) がありません)",
                SystemRequirements.StatusText(unsupported, null));

            Assert.Equal("PC: GPU: Intel(R) UHD Graphics 620 (内蔵) / シェーダー 3.0 / CPU: CPU (8 スレッド) / メモリ: 8 GB / Windows 11 (26100) / 判定: 最低限に届きません (GPU の速さ (Intel(R) UHD Graphics 620。目安は "
                + SystemRequirements.MinimumGpuExamples + " 以上)) / 画質を「低」で始めました",
                SystemRequirements.SceneLine(Pc(Gpu("Intel(R) UHD Graphics 620", Intel, 128), 8, 8192), below, "low"));
        }

        [Fact]
        public void UserFacingTextIsShortAndPlain()
        {
            Assert.True(SystemRequirements.StatusHelp.Length <= 50, SystemRequirements.StatusHelp);
            Assert.Contains(SystemRequirements.BenchmarkToolName, SystemRequirements.StatusHelp);
            Assert.Equal("BveShadowBenchmark.exe", SystemRequirements.BenchmarkToolName);
            string all = string.Join("\n", new[]
            {
                SystemRequirements.NoticeText(Judge(Pc(Gpu("Intel(R) UHD Graphics 620", Intel, 128), 8, 8192)), "low", "low"),
                SystemRequirements.NoticeText(Judge(Pc(Gpu("Old", 0x1234, 64, 0), 2, 4096, shader: 20)), null, "medium"),
            });
            foreach (string phrase in new[] { "確かめていません", "動作確認していません", "!", "！", "ぜひ", "お楽しみ" })
                Assert.DoesNotContain(phrase, all);
        }

        // ---- 測った時間と目安 -----------------------------------------------------------------------

        [Fact]
        public void MeasuredCostsDefineTheLevels()
        {
            Assert.Equal(new[] { "low", "medium", "high", "ultra" }, SystemRequirements.MeasuredCosts.Select(c => c.Quality));
            foreach (LevelCost cost in SystemRequirements.MeasuredCosts)
            {
                Assert.True(cost.GpuMeanMs > 0 && cost.GpuP95Ms >= cost.GpuMeanMs, cost.Quality);
                Assert.True(cost.CpuMeanMs > 0 && cost.CpuP95Ms >= cost.CpuMeanMs, cost.Quality);
                // 測った PC では、どの画質も目安の時間に収まります。
                Assert.True(cost.GpuP95Ms < SystemRequirements.BudgetMs, cost.Quality);
            }
            double low = SystemRequirements.RequiredGpuSpeed("low");
            double medium = SystemRequirements.RequiredGpuSpeed("medium");
            Assert.True(low > 0 && low < medium && medium < 1, $"low {low:0.00}、medium {medium:0.00}");
            Assert.True(double.IsNaN(SystemRequirements.RequiredGpuSpeed("none")));
        }

        [Fact]
        public void ShadowMemoryEstimate()
        {
            Assert.Equal(308, SystemRequirements.EstimateShadowMemoryMB(2048, 3, 2048, 1920, 1080));
            Assert.Equal(368,SystemRequirements.EstimateShadowMemoryMB(2048, 4, 2048, 1920, 1080));
        }

        [Fact]
        public void SizesAreShownPlainly()
        {
            Assert.Equal("6 GB", SystemRequirements.FormatMB(6 * 1024 - 100));
            Assert.Equal("1.5 GB", SystemRequirements.FormatMB(1536));
            Assert.Equal("256 MB", SystemRequirements.FormatMB(256));
            Assert.Equal("32 GB", SystemRequirements.FormatRam(32342));
            Assert.Equal("4 GB", SystemRequirements.FormatRam(3900));
        }
    }
}
