using System;
using System.Collections.Generic;
using BveShadow.Core;
using BveShadowBenchmark;
using Xunit;

namespace BveShadow.Tests
{
    /// <summary>BveShadowBenchmark.exe の結果の判定と文 (tools/BveShadowBenchmark/BenchmarkReport.cs) です。</summary>
    public class BenchmarkReportTests
    {
        private static LightRun Run(double gpuP95, double cpuP95 = 0.5)
            => new LightRun { Frames = 1800, GpuFrames = 1790, GpuMeanMs = gpuP95 * 0.8, GpuP95Ms = gpuP95, CpuMeanMs = cpuP95 * 0.8, CpuP95Ms = cpuP95 };

        private static List<LevelResult> Results(double low, double medium, double high, double ultra)
            => new List<LevelResult>
            {
                new LevelResult("low", Run(low), Run(low * 0.9)),
                new LevelResult("medium", Run(medium), Run(medium * 0.9)),
                new LevelResult("high", Run(high), Run(high * 0.9)),
                new LevelResult("ultra", Run(ultra), Run(ultra * 0.9)),
            };

        private static PcSpecs Pc() => new PcSpecs
        {
            CapsRead = true,
            Gpu = new GpuAdapterInfo { Name = "NVIDIA GeForce RTX 3060 Laptop GPU", VendorId = 0x10DE, DeviceId = 1, DedicatedMB = 6 * 1024 - 100, SharedMB = 16000 },
            PixelShader = 30,
            VertexShader = 30,
            MaxTextureSize = 16384,
            FloatTarget = true,
            DepthTarget = true,
            CpuName = "11th Gen Intel(R) Core(TM) i7-11800H @ 2.30GHz",
            LogicalCores = 16,
            RamMB = 32 * 1024 - 300,
            Windows = "Windows 11 (26100)",
        };

        [Fact]
        public void RoomUsesTheBudgetOfSystemRequirements()
        {
            double budget = SystemRequirements.BudgetMs;
            Assert.Equal(FrameRoom.Plenty, BenchmarkReport.RoomOf(0.1));
            Assert.Equal(FrameRoom.Plenty, BenchmarkReport.RoomOf(budget));
            Assert.Equal(FrameRoom.Tight, BenchmarkReport.RoomOf(budget + 0.01));
            Assert.Equal(FrameRoom.Tight, BenchmarkReport.RoomOf(budget * 2));
            Assert.Equal(FrameRoom.Short, BenchmarkReport.RoomOf(budget * 2 + 0.01));
            Assert.Equal(FrameRoom.Unknown, BenchmarkReport.RoomOf(double.NaN));
            Assert.Equal(budget * 2, BenchmarkReport.TightLimitMs, 9);
        }

        /// <summary>GPU の時間が 1 つも届かない PC (時刻の問い合わせを使えないドライバー) では、「足りない」とは言わず、測れなかったと伝えます。</summary>
        [Fact]
        public void MissingGpuTimesAreReportedAsNotMeasured()
        {
            LightRun cpuOnly() => new LightRun { Frames = 1800, GpuFrames = 0, GpuMeanMs = double.NaN, GpuP95Ms = double.NaN, CpuMeanMs = 0.4, CpuP95Ms = 0.5 };
            var results = new List<LevelResult>();
            foreach (string quality in BenchmarkReport.Qualities) results.Add(new LevelResult(quality, cpuOnly(), cpuOnly()));

            Assert.False(results[0].Day.GpuMeasured);
            Assert.True(double.IsNaN(results[0].CostMs));
            Assert.Equal(FrameRoom.Unknown, results[0].Room);
            Assert.Null(BenchmarkReport.Recommend(results));
            Assert.Equal("分かりません", BenchmarkReport.RecommendLabel(results));
            Assert.Equal(SpecTier.Unknown, BenchmarkReport.MeasuredTier(results));
            Assert.Equal("測れませんでした", BenchmarkReport.RoomShortText(FrameRoom.Unknown));
            string note = BenchmarkReport.RecommendNote(results);
            Assert.DoesNotContain("足りません", note);
            Assert.Contains("測れませんでした", note);
            Assert.Contains("おすすめ「分かりません」", BenchmarkReport.CopyLine(Pc(), results, 1920, 1080, "0.1.9"));
            Assert.Contains("GPU の時間: 測れませんでした", BenchmarkReport.Details(Pc(), SystemRequirements.Evaluate(Pc()), results, 1920, 1080, "0.1.9", 60));

            // 一部の画質だけ測れたときは、測れた画質から決めます。
            results[0] = new LevelResult("low", Run(1), Run(1));
            Assert.Equal("low", BenchmarkReport.Recommend(results));
        }

        [Fact]
        public void FailureTextSaysItOnce()
        {
            Assert.Equal("測れませんでした。Direct3D の装置を何度も失いました (画面のロックや GPU の切り替えなど)。",
                BenchmarkReport.FailureText("Direct3D の装置を何度も失いました (画面のロックや GPU の切り替えなど)。"));
            Assert.Equal("Direct3D の装置を作り直せず、測れませんでした。", BenchmarkReport.FailureText("Direct3D の装置を作り直せず、測れませんでした。"));
            Assert.Equal("測れませんでした。", BenchmarkReport.FailureText(null));
            // 道具の中の例外の文は、「測れませんでした」で終えません (重ならないように)。
            string source = System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "BenchmarkSource", "Measurement.cs"), System.Text.Encoding.UTF8);
            Assert.DoesNotContain("測れませんでした。\")", source);
        }

        [Fact]
        public void HybridPcGetsANoteAboutTheGpuSetting()
        {
            PcSpecs specs = Pc();
            specs.Gpu = new GpuAdapterInfo { Name = "Intel(R) UHD Graphics 620", VendorId = 0x8086, DeviceId = 2, DedicatedMB = 128, SharedMB = 8000 };
            specs.OtherGpus.Add(new GpuAdapterInfo { Name = "NVIDIA GeForce GTX 1650", VendorId = 0x10DE, DeviceId = 3, DedicatedMB = 4096, SharedMB = 8000 });
            SpecVerdict verdict = SystemRequirements.Evaluate(specs);
            Assert.True(verdict.Hybrid);
            string note = BenchmarkReport.HybridNote(verdict);
            Assert.Contains("BveTs.exe と同じ GPU", note);
            Assert.Contains(note, BenchmarkReport.Details(specs, verdict, Results(1, 2, 3, 4), 1920, 1080, "0.1.9", 60));
            Assert.Null(BenchmarkReport.HybridNote(SystemRequirements.Evaluate(Pc())));
        }

        [Fact]
        public void RoomTextsArePlain()
        {
            Assert.Equal("60 fps でも余裕があります", BenchmarkReport.RoomText(FrameRoom.Plenty));
            Assert.Equal("60 fps だとぎりぎりです", BenchmarkReport.RoomText(FrameRoom.Tight));
            Assert.Equal("60 fps には足りません", BenchmarkReport.RoomText(FrameRoom.Short));
            Assert.Equal("余裕があります", BenchmarkReport.RoomShortText(FrameRoom.Plenty));
            Assert.Equal("ぎりぎりです", BenchmarkReport.RoomShortText(FrameRoom.Tight));
            Assert.Equal("足りません", BenchmarkReport.RoomShortText(FrameRoom.Short));
            Assert.Equal("GPU の時間を測れませんでした", BenchmarkReport.RoomText(FrameRoom.Unknown));
        }

        [Fact]
        public void CostIsTheSlowerOfGpuAndCpuAndOfDayAndNight()
        {
            var level = new LevelResult("low", Run(1.0, 0.4), Run(1.5, 2.0));
            Assert.Equal(2.0, level.CostMs, 9);
            Assert.Equal(1.0, new LevelResult("low", Run(1.0, 0.4), null).CostMs, 9);
            Assert.Equal(1.5, new LevelResult("low", null, Run(1.5, 0.4)).CostMs, 9);
            Assert.True(double.IsNaN(new LevelResult("low", null, null).CostMs));
        }

        [Fact]
        public void RecommendsTheHighestLevelWithRoom()
        {
            Assert.Equal("ultra", BenchmarkReport.Recommend(Results(1, 1.1, 1.2, 1.3)));
            Assert.Equal("medium", BenchmarkReport.Recommend(Results(3, 4, 5, 6)));
            Assert.Equal("low", BenchmarkReport.Recommend(Results(4, 5, 6, 7)));
            // どれも余裕が無ければ「低」です。
            Assert.Equal("low", BenchmarkReport.Recommend(Results(6, 7, 9, 10)));
            Assert.Equal("low", BenchmarkReport.Recommend(Results(20, 21, 22, 23)));
            Assert.Null(BenchmarkReport.Recommend(new List<LevelResult>()));
        }

        [Fact]
        public void RecommendNoteDependsOnLow()
        {
            Assert.Equal("画質は、BVE の一時停止の画面で変えられます。", BenchmarkReport.RecommendNote(Results(1, 2, 3, 4)));
            Assert.Contains("ぎりぎり", BenchmarkReport.RecommendNote(Results(6, 7, 8, 9)));
            Assert.Contains("Ctrl+S", BenchmarkReport.RecommendNote(Results(20, 21, 22, 23)));
        }

        [Fact]
        public void MeasuredTierFollowsTheMinimumAndRecommendedRules()
        {
            Assert.Equal(SpecTier.Recommended, BenchmarkReport.MeasuredTier(Results(1, 2, 5, 6)));
            Assert.Equal(SpecTier.Minimum, BenchmarkReport.MeasuredTier(Results(3, 5, 6, 7)));
            Assert.Equal(SpecTier.BelowMinimum, BenchmarkReport.MeasuredTier(Results(5, 6, 7, 8)));
            Assert.Equal(SpecTier.Unknown, BenchmarkReport.MeasuredTier(new List<LevelResult>()));
            Assert.Equal("推奨を満たします", BenchmarkReport.MeasuredTierText(SpecTier.Recommended));
            Assert.Equal("最低限を満たします (推奨には届きません)", BenchmarkReport.MeasuredTierText(SpecTier.Minimum));
            Assert.Equal("最低限に届きません", BenchmarkReport.MeasuredTierText(SpecTier.BelowMinimum));
        }

        [Fact]
        public void CopyLineIsOneLineWithTheSpecsFirst()
        {
            PcSpecs specs = Pc();
            string before = BenchmarkReport.CopyLine(specs, null, 1920, 1080, "0.1.9");
            Assert.Equal(SystemRequirements.SpecLine(specs) + " / BveShadowBenchmark 0.1.9", before);

            string after = BenchmarkReport.CopyLine(specs, Results(2.31, 2.4, 2.46, 5.0), 1920, 1080, "0.1.9");
            Assert.Equal(SystemRequirements.SpecLine(specs)
                + " / 測定 1920×1080: 低 2.3 ms、中 2.4 ms、高 2.5 ms、最高 5.0 ms、おすすめ「高」 / BveShadowBenchmark 0.1.9", after);
            Assert.DoesNotContain("\n", after);
            Assert.DoesNotContain("\r", after);
        }

        [Fact]
        public void DetailsListEveryRunAndTheVerdicts()
        {
            PcSpecs specs = Pc();
            SpecVerdict verdict = SystemRequirements.Evaluate(specs);
            string text = BenchmarkReport.Details(specs, verdict, Results(1, 2, 3, 4), 1920, 1080, "0.1.9", 61.6);
            Assert.Contains("GPU などからの判定: 推奨を満たします", text);
            Assert.Contains("測った大きさ: 1920×1080、かかった時間 62 秒", text);
            Assert.Contains("測った速さの判定: 推奨を満たします", text);
            Assert.Contains("おすすめの画質: 最高", text);
            int rows = 0;
            foreach (string line in text.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries))
                if (line.Contains("  昼  ") || line.Contains("  夜  ")) rows++;
            Assert.Equal(8, rows);
        }

        [Fact]
        public void PercentileAndMeanMatchShadowBench()
        {
            var values = new double[] { 5, 1, 4, 2, 3, 9, 9 };
            Assert.Equal(3.0, BenchmarkReport.Mean(values, 5), 9);
            // ShadowBench の Pct: 並べて、件数 × p の切り上げ番目 (5 件の 95% は 5 番目)。
            Assert.Equal(5.0, BenchmarkReport.Percentile(values, 5, 0.95), 9);
            Assert.Equal(2.0, BenchmarkReport.Percentile(new double[] { 3, 1, 2, 4 }, 4, 0.5), 9);
            Assert.True(double.IsNaN(BenchmarkReport.Percentile(values, 0, 0.95)));
            Assert.True(double.IsNaN(BenchmarkReport.Mean(values, 0)));
        }

        [Fact]
        public void MeasureSizeIsTheScreenUpTo1080p()
        {
            BenchmarkReport.MeasureSize(1920, 1080, out int w, out int h);
            Assert.Equal((1920, 1080), (w, h));
            BenchmarkReport.MeasureSize(1366, 768, out w, out h);
            Assert.Equal((1366, 768), (w, h));
            BenchmarkReport.MeasureSize(3840, 2160, out w, out h);
            Assert.Equal((1920, 1080), (w, h));
            BenchmarkReport.MeasureSize(2560, 1080, out w, out h);
            Assert.Equal((1920, 1080), (w, h));
            BenchmarkReport.MeasureSize(0, 0, out w, out h);
            Assert.Equal((1920, 1080), (w, h));
        }

        [Fact]
        public void SecondsLeftIsRounded()
        {
            Assert.Equal("あと約 45 秒", BenchmarkReport.SecondsLeftText(41.2));
            Assert.Equal("あと約 10 秒", BenchmarkReport.SecondsLeftText(10));
            Assert.Equal("あと少し", BenchmarkReport.SecondsLeftText(3));
            Assert.Equal(string.Empty, BenchmarkReport.SecondsLeftText(double.NaN));
        }
    }
}
