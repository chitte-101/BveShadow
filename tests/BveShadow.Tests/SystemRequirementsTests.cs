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

        private static SpecVerdict Judge(PcSpecs specs) => SystemRequirements.Evaluate(specs);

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
            SpecVerdict verdict = Judge(Pc(Gpu("NVIDIA GeForce GTX 1660", Nvidia, 6144), 4, 8192));
            Assert.Equal(SpecTier.Minimum, verdict.Tier);
            Assert.Null(SystemRequirements.NoticeText(verdict, null, "medium"));
        }

        [Fact]
        public void IntegratedGpusAreJudgedBySpeed()
        {
            // 速い内蔵の GPU (Ryzen AI Max の Radeon 8060S) は推奨です。
            SpecVerdict fast = Judge(Pc(Gpu("AMD Radeon(TM) 8060S Graphics", Amd, 512), 16, 32768));
            Assert.True(fast.Integrated);
            Assert.Equal(SpecTier.Recommended, fast.Tier);

            // Iris Xe は画質「低」に要る速さ (測った GPU の約 0.56) に届きません。
            SpecVerdict iris = Judge(Pc(Gpu("Intel(R) Iris(R) Xe Graphics", Intel, 128), 8, 16384));
            Assert.True(iris.Integrated);
            Assert.Equal(SpecTier.BelowMinimum, iris.Tier);
        }

        /// <summary>AMD の古い APU の内蔵 GPU (「Radeon(TM) R5 Graphics」など) は、(TM) が付いても内蔵として見分けます。</summary>
        [Theory]
        [InlineData("AMD Radeon(TM) R5 Graphics")]
        [InlineData("AMD Radeon(TM) R7 Graphics")]
        [InlineData("AMD Radeon R7 Graphics")]
        [InlineData("AMD Radeon(TM) R2 Graphics")]
        public void OldAmdApusAreIntegrated(string name)
        {
            GpuAdapterInfo gpu = Gpu(name, Amd, 256);
            Assert.True(SystemRequirements.IsIntegrated(gpu), name);
            // 共有のメモリで描くので、VRAM (256 MB) を理由に影を切ったり、VRAM が足りないと言ったりしません。
            SpecVerdict verdict = Judge(Pc(gpu, 2, 4096));
            Assert.Equal(SpecTier.BelowMinimum, verdict.Tier);
            Assert.Empty(verdict.Missing);
            Assert.DoesNotContain(verdict.Short, s => s.StartsWith("VRAM", StringComparison.Ordinal));
            // 専用の GPU の「Radeon R7 250」などは内蔵ではありません。
            Assert.False(SystemRequirements.IsIntegrated(Gpu("AMD Radeon R7 250", Amd, 1024)));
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
        public void MissingFormatsAreHardFailures()
        {
            PcSpecs specs = Pc(Gpu("NVIDIA GeForce 8400 GS", Nvidia, 256), 2, 4096);
            specs.FloatTarget = false;
            specs.MaxTextureSize = 1024;
            SpecVerdict verdict = Judge(specs);
            Assert.Equal(SpecTier.Unsupported, verdict.Tier);
            Assert.Equal(new[] { "R32F の描画先", "2048px のテクスチャ" }, verdict.Missing);
        }

        /// <summary>
        /// VRAM が少なくても影は切りません (影マップは Pool.Default で、Windows が足りない分をメモリへ逃がせます)。
        /// 目安の 1 GB に届かなければ「低」で始めて知らせるだけです。判定は ini の Resolution などを見ないので、設定で重くしても影は切れません。
        /// </summary>
        [Fact]
        public void SmallVramIsASoftShortage()
        {
            SpecVerdict small = Judge(Pc(Gpu("NVIDIA GeForce 8400 GS", Nvidia, 256), 2, 4096));
            Assert.Equal(SpecTier.BelowMinimum, small.Tier);
            Assert.Empty(small.Missing);
            Assert.Contains("VRAM (256 MB。目安は 1 GB 以上)", small.Short);

            SpecVerdict oneGb = Judge(Pc(Gpu("NVIDIA GeForce GTX 750", Nvidia, 1024), 4, 8192));
            Assert.NotEqual(SpecTier.Unsupported, oneGb.Tier);
            Assert.Empty(oneGb.Missing);
            Assert.DoesNotContain(oneGb.Short, s => s.StartsWith("VRAM", StringComparison.Ordinal));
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
            Assert.Equal(SpecTier.Unknown, SystemRequirements.Evaluate(null).Tier);
        }

        [Theory]
        [InlineData("NVIDIA GeForce RTX 4090", Nvidia, 24576, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce RTX 3060 Laptop GPU", Nvidia, 6144, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce RTX 4050 Laptop GPU", Nvidia, 6144, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce RTX 2060", Nvidia, 6144, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce RTX 3050", Nvidia, 8192, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce RTX 3050 Laptop GPU", Nvidia, 4096, GpuClass.Minimum)]
        [InlineData("NVIDIA GeForce RTX 2050", Nvidia, 4096, GpuClass.BelowMinimum)]
        [InlineData("NVIDIA GeForce GTX 1660 SUPER", Nvidia, 6144, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce GTX 1660 Ti", Nvidia, 6144, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce GTX 1660", Nvidia, 6144, GpuClass.Minimum)]
        [InlineData("NVIDIA GeForce GTX 1650 SUPER", Nvidia, 4096, GpuClass.Minimum)]
        [InlineData("NVIDIA GeForce GTX 1650", Nvidia, 4096, GpuClass.BelowMinimum)]
        [InlineData("NVIDIA GeForce GTX 1080", Nvidia, 8192, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce GTX 1070", Nvidia, 8192, GpuClass.Recommended)]
        [InlineData("NVIDIA GeForce GTX 1060 6GB", Nvidia, 6144, GpuClass.BelowMinimum)]
        [InlineData("NVIDIA GeForce GTX 1050 Ti", Nvidia, 4096, GpuClass.BelowMinimum)]
        [InlineData("NVIDIA GeForce GTX 980 Ti", Nvidia, 6144, GpuClass.Minimum)]
        [InlineData("NVIDIA GeForce GTX 970", Nvidia, 4096, GpuClass.BelowMinimum)]
        [InlineData("NVIDIA GeForce GTX 950", Nvidia, 2048, GpuClass.BelowMinimum)]
        [InlineData("NVIDIA GeForce GTX 750 Ti", Nvidia, 2048, GpuClass.BelowMinimum)]
        [InlineData("NVIDIA GeForce MX450", Nvidia, 2048, GpuClass.BelowMinimum)]
        [InlineData("NVIDIA GeForce GT 1030", Nvidia, 2048, GpuClass.BelowMinimum)]
        [InlineData("AMD Radeon RX 9070 XT", Amd, 16384, GpuClass.Recommended)]
        [InlineData("AMD Radeon RX 6750 XT", Amd, 12288, GpuClass.Recommended)]
        [InlineData("AMD Radeon RX 6600", Amd, 8192, GpuClass.Recommended)]
        [InlineData("AMD Radeon RX 5600 XT", Amd, 6144, GpuClass.Recommended)]
        [InlineData("AMD Radeon RX 5500 XT", Amd, 8192, GpuClass.Minimum)]
        [InlineData("AMD Radeon RX 6400", Amd, 4096, GpuClass.BelowMinimum)]
        [InlineData("AMD Radeon RX 590", Amd, 8192, GpuClass.Minimum)]
        [InlineData("Radeon RX 580 Series", Amd, 8192, GpuClass.BelowMinimum)]
        [InlineData("AMD Radeon RX 560", Amd, 4096, GpuClass.BelowMinimum)]
        [InlineData("AMD Radeon 780M Graphics", Amd, 512, GpuClass.BelowMinimum)]
        [InlineData("AMD Radeon(TM) 8060S Graphics", Amd, 512, GpuClass.Recommended)]
        [InlineData("AMD Radeon(TM) Graphics", Amd, 512, GpuClass.BelowMinimum)]
        [InlineData("AMD Radeon(TM) Vega 8 Graphics", Amd, 512, GpuClass.BelowMinimum)]
        [InlineData("AMD Radeon(TM) R5 Graphics", Amd, 256, GpuClass.BelowMinimum)]
        [InlineData("Intel(R) Arc(TM) A770 Graphics", Intel, 16384, GpuClass.Recommended)]
        [InlineData("Intel(R) Arc(TM) A580 Graphics", Intel, 8192, GpuClass.Recommended)]
        [InlineData("Intel(R) Arc(TM) A770M Graphics", Intel, 16384, GpuClass.Recommended)]
        [InlineData("Intel(R) Arc(TM) A380 Graphics", Intel, 6144, GpuClass.BelowMinimum)]
        [InlineData("Intel(R) Arc(TM) Graphics", Intel, 128, GpuClass.BelowMinimum)]
        [InlineData("Intel(R) Iris(R) Xe Graphics", Intel, 128, GpuClass.BelowMinimum)]
        [InlineData("Intel(R) HD Graphics 4600", Intel, 128, GpuClass.BelowMinimum)]
        [InlineData("Some Future GPU", 0x1234, 8192, GpuClass.Recommended)]
        [InlineData("Some Future GPU", 0x1234, 4096, GpuClass.Unknown)]
        [InlineData("Some Future GPU", 0x1234, 512, GpuClass.BelowMinimum)]
        [InlineData("Some Future iGPU", 0x1234, 128, GpuClass.Unknown)]
        public void GpuNamesAreClassified(string name, int vendor, long dedicated, GpuClass expected)
            => Assert.Equal(expected, SystemRequirements.ClassifyGpu(Gpu(name, vendor, dedicated)));

        // ---- 画質の決まり ------------------------------------------------------------------------

        [Fact]
        public void BelowMinimumStartsLowOnlyWithTheDefaultQuality()
        {
            Assert.Equal("low", SystemRequirements.StartQuality(SpecTier.BelowMinimum, "medium", false, false));
            Assert.Equal("low", SystemRequirements.StartQuality(SpecTier.BelowMinimum, " Medium ", false, false));
            // ini で選んだ画質 (既定と違う) は、そのままにします。
            Assert.Null(SystemRequirements.StartQuality(SpecTier.BelowMinimum, "high", false, false));
            Assert.Null(SystemRequirements.StartQuality(SpecTier.BelowMinimum, "low", false, false));
            // 一時停止の画面などで画質を選んだあとも、そのままにします。
            Assert.Null(SystemRequirements.StartQuality(SpecTier.BelowMinimum, "medium", true, false));
            // 画質がまとめて決める項目 (Cascades など) を ini に書いているときも、そのままにします。
            Assert.Null(SystemRequirements.StartQuality(SpecTier.BelowMinimum, "medium", false, true));
            // 目安を満たす PC と、判定できない PC では変えません。
            foreach (SpecTier tier in new[] { SpecTier.Unknown, SpecTier.Unsupported, SpecTier.Minimum, SpecTier.Recommended })
                Assert.Null(SystemRequirements.StartQuality(tier, "medium", false, false));
        }

        /// <summary>
        /// 運転中に Quality を変えると、ini の Cascades や AoDistance などの行は外して読みます (ShadowSettings.Overlay)。
        /// 利用者がそれらを ini に書いているときに「低」で始めると、その値が消えるので、書いているかどうかを見分けます。
        /// </summary>
        [Fact]
        public void QualityKeysInTheIniKeepTheUsersChoice()
        {
            string[] shipped = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BveShadow.ini"));
            Assert.False(SystemRequirements.SetsQualityKeys(ShadowSettings.Parse(shipped, null)));
            Assert.False(SystemRequirements.SetsQualityKeys(ShadowSettings.Parse(new[] { "Quality = medium", "Resolution = 4096" }, null)));
            var custom = new List<string>(shipped) { "AoDistance = 120", "Cascades = 4" };
            ShadowSettings file = ShadowSettings.Parse(custom, null);
            Assert.True(SystemRequirements.SetsQualityKeys(file));
            Assert.Null(SystemRequirements.StartQuality(SpecTier.BelowMinimum, file.Quality, false, SystemRequirements.SetsQualityKeys(file)));

            // 「低」にしたときに Overlay が外す行 (ShadowSettings.QualityKeys) は、どれを書いていても見分けます。
            List<string> overlaid = ShadowSettings.Overlay(custom, new[] { new KeyValuePair<string, string>("Quality", "low") });
            Assert.DoesNotContain(overlaid, l => l.StartsWith("AoDistance", StringComparison.Ordinal));
            foreach (string key in ShadowSettings.QualityKeys)
            {
                string value = key == "Cascades" ? "20, 80, 300" : key == "CascadeUpdateInterval" ? "1, 2, 4" : key == "StaticCacheMargin" ? "1.2" : key == "FarCacheMargin" ? "1.2" : "100";
                var warnings = new List<string>();
                Assert.True(SystemRequirements.SetsQualityKeys(ShadowSettings.Parse(new[] { key + " = " + value }, warnings)), key + " " + string.Join(" ", warnings));
            }
        }

        [Fact]
        public void DefaultQualityIsTheShippedOne()
        {
            Assert.Equal(SystemRequirements.DefaultQuality, ShadowSettings.Default.Quality);
            string[] shipped = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BveShadow.ini"));
            Assert.Equal(SystemRequirements.DefaultQuality, ShadowSettings.Parse(shipped, null).Quality);
        }

        // ---- SpecCheck の切り替え ------------------------------------------------------------------

        [Fact]
        public void SpecCheckKeyIsAutoByDefaultAndCanBeTurnedOff()
        {
            Assert.Equal("auto", ShadowSettings.Default.SpecCheck);
            string[] shipped = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BveShadow.ini"));
            Assert.Equal("auto", ShadowSettings.Parse(shipped, null).SpecCheck);
            Assert.Equal("off", ShadowSettings.Parse(new[] { "SpecCheck = Off" }, null).SpecCheck);
            Assert.Equal("notice", ShadowSettings.Parse(new[] { "SpecCheck = notice" }, null).SpecCheck);

            // notice: 目安に届かない PC でも画質を「低」にしません (知らせは出します)。上げた画質を次の起動でも使うための値です。
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Source", "ShadowExtension.SpecCheck.cs"), Encoding.UTF8);
            Assert.Matches(@"SpecStartedQuality = FileSettings\.SpecCheck == ""notice"" \? null\s*:\s*SystemRequirements\.StartQuality\(", source);
            Assert.Contains("NoticeText(SpecResult, SpecStartedQuality, CurrentRaw(\"Quality\"), Environment.Is64BitProcess)", source);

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
                + "上げた画質は、BVE を閉じると「低」に戻ります (そのままにする方法は README の「起動したときの知らせ」にあります)。"
                + @"合う画質は、BveShadow の zip の tools\BveShadowBenchmark フォルダーにある BveShadowBenchmark.exe で調べられます。",
                SystemRequirements.NoticeText(below, "low", "low"));
            // 32 ビットの BVE 5.8 では、道具が BVE Trainsim 6 を入れた PC で動くことを書き添えます。
            Assert.EndsWith(@"tools\BveShadowBenchmark フォルダーにある BveShadowBenchmark.exe で調べられます (BVE Trainsim 6 を入れた PC で動きます)。",
                SystemRequirements.NoticeText(below, "low", "low", false));
            Assert.Equal(SystemRequirements.NoticeText(below, "low", "low"), SystemRequirements.NoticeText(below, "low", "low", true));
            Assert.Equal(
                "この PC は BveShadow の目安に届きません。足りないもの: GPU の速さ (Intel(R) UHD Graphics 620。目安は "
                + SystemRequirements.MinimumGpuExamples + " 以上)。影の画質は選んだまま (「高」) にしています。"
                + @"合う画質は、BveShadow の zip の tools\BveShadowBenchmark フォルダーにある BveShadowBenchmark.exe で調べられます。",
                SystemRequirements.NoticeText(below, null, "high"));
            Assert.Equal("目安に届かないので、画質「低」で始めました", SystemRequirements.StatusText(below, "low"));
            Assert.Equal("目安に届きません", SystemRequirements.StatusText(below, null));

            SpecVerdict unsupported = Judge(Pc(Gpu("Old GPU", 0x1234, 64, 0), 2, 4096, shader: 20));
            Assert.Equal(
                "この GPU では影を出せないので、影を切りました。無いもの: 頂点シェーダー 3.0、ピクセルシェーダー 3.0。",
                SystemRequirements.NoticeText(unsupported, null, "medium"));
            Assert.Equal("影を出せません (頂点シェーダー 3.0、ピクセルシェーダー 3.0 がありません)",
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
            Assert.Contains("tools", SystemRequirements.StatusHelp);
            // 知らせが書く道具の場所は、配布の zip を作る tools/package.ps1 が道具を置く所と同じです。
            string package = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "BenchmarkSource", "package.ps1"), Encoding.UTF8);
            Assert.Contains("Join-Path $runtime '" + SystemRequirements.BenchmarkToolFolder + "'", package);
            string all = string.Join("\n", new[]
            {
                SystemRequirements.NoticeText(Judge(Pc(Gpu("Intel(R) UHD Graphics 620", Intel, 128), 8, 8192)), "low", "low"),
                SystemRequirements.NoticeText(Judge(Pc(Gpu("Old", 0x1234, 64, 0), 2, 4096, shader: 20)), null, "medium"),
            });
            foreach (string phrase in new[] { "確かめていません", "動作確認していません", "!", "！", "ぜひ", "お楽しみ" })
                Assert.DoesNotContain(phrase, all);
        }

        [Fact]
        public void ReadmeShowsTheSameRequirements()
        {
            // README の「動かすのに必要なもの」の表は、このクラスの行と同じです。目安を変えたら README も直します。
            string readme = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "README.md"), Encoding.UTF8);
            foreach (string[] row in SystemRequirements.RequirementRows)
                Assert.Contains("| " + string.Join(" | ", row) + " |", readme);
            Assert.Contains(SystemRequirements.BenchmarkToolFolder + "\\" + SystemRequirements.BenchmarkToolName, readme);
            Assert.Contains("docs/images/benchmark-result.png", readme);
            // README に書いた測った時間の幅は、MeasuredCosts の GPU の 95% 点の幅です (下は切り捨て、上は切り上げ、0.1 ms 刻み)。
            double low = Math.Floor(SystemRequirements.MeasuredCosts.Min(c => c.GpuP95Ms) * 10) / 10;
            double high = Math.Ceiling(SystemRequirements.MeasuredCosts.Max(c => c.GpuP95Ms) * 10) / 10;
            string range = low.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "〜" + high.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            Assert.Contains("影に使う時間はどの画質も " + range + " ms でした", readme);
            foreach (string phrase in new[] { "確かめていません", "動作確認していません" })
                Assert.DoesNotContain(phrase, readme);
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
            double ultra = SystemRequirements.RequiredGpuSpeed("ultra");
            // low と medium は揺れの幅の中で同じ (この PC で 2.36 と 2.34 ms) です。ultra は low より重くなります。
            Assert.True(low > 0 && medium > 0 && Math.Abs(medium - low) < 0.05 && ultra > low && ultra < 1, $"low {low:0.00}、medium {medium:0.00}、ultra {ultra:0.00}");
            Assert.True(double.IsNaN(SystemRequirements.RequiredGpuSpeed("none")));
        }

        /// <summary>
        /// GPU の組の分け方 (ClassifyGpu の注) は、画質「低」に約 0.56、「中」に約 0.58 の速さが要るとして作っています。
        /// 測った時間を変えて、要る速さがこの幅から外れたら、GPU の表と例も見直してください。
        /// </summary>
        [Fact]
        public void GpuTableMatchesTheMeasuredCosts()
        {
            double low = SystemRequirements.RequiredGpuSpeed("low");
            double medium = SystemRequirements.RequiredGpuSpeed("medium");
            Assert.InRange(low, 0.50, 0.62);
            Assert.InRange(medium, 0.50, 0.65);
            // 測った大きさは、BveShadowBenchmark.exe が測る大きさ (1920×1080 まで) と同じです。
            Assert.Contains("1920×1080", SystemRequirements.MeasuredWith);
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
