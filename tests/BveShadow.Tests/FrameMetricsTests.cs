using System.Globalization;
using Xunit;

namespace BveShadow.Tests
{
    public class FrameMetricsTests
    {
        private static FrameSample Shadowed(double interval, double record, double casters, int draws, double[] gpu = null)
        {
            var cpu = new double[FrameMetrics.PhaseCount];
            cpu[0] = casters;
            return new FrameSample
            {
                IntervalMs = interval,
                Shadowed = true,
                RecordMs = record,
                // 記録の内訳です。前処理と読み戻しが 4 分の 1 ずつ、フックが半分とします。
                RecordPreludeMs = record * 0.25,
                RecordPollMs = record * 0.25,
                RecordHookMs = record * 0.5,
                PhaseCpuMs = cpu,
                PhaseGpuMs = gpu,
                Records = draws,
                CasterDraws = draws * 3,
                ReceiverDraws = draws * 2,
                AoDraws = draws,
                GlassDraws = 0,
                BveDrawMs = 0,
                OutsideMs = 0,
                GpuBveMs = double.NaN,
            };
        }

        [Fact]
        public void ReportsFrameIntervalsAndPhaseTimesAfterConfiguredInterval()
        {
            var metrics = new FrameMetrics(10, 1000);
            Assert.Null(metrics.AddFrame(1000, Shadowed(10, 1, 2, 10)));
            Assert.Null(metrics.AddFrame(10999, Shadowed(20, 2, 4, 20)));
            string report = metrics.AddFrame(11000, Shadowed(30, 3, 6, 30));
            Assert.Contains("影あり 3 / 影なし 0 フレーム", report);
            Assert.Contains("フレームの間隔 平均 20.0 ms (50.0 fps) / 95% 点 30.0 ms / 最大 30.0 ms / 16.7 ms 超え 67%", report);
            // CPU は記録と工程の合計の平均です。記録の内訳 (前処理・読み戻し・フック) も添えます。
            Assert.Contains("BveShadow の CPU 平均 6.00 ms (記録 2.00 = 前処理 0.50 + 読み戻し 0.50 + フック 1.00、影マップ 4.00", report);
            Assert.Contains("GPU の時間は取れませんでした", report);
            Assert.Contains("記録 20、影マップ 60、ガラス 0、重ね描き 40、AO 20", report);
            Assert.Null(metrics.AddFrame(11001, Shadowed(10, 1, 1, 1)));
        }

        [Fact]
        public void RecordingTimeIsSplitIntoPreludeReadbackAndHooks()
        {
            var metrics = new FrameMetrics(1, 1000);
            FrameSample a = Shadowed(16, 1.5, 0, 1);
            a.RecordPreludeMs = 0.2;
            a.RecordPollMs = 0.9;
            a.RecordHookMs = 0.4;
            FrameSample b = Shadowed(16, 0.5, 0, 1);
            b.RecordPreludeMs = 0.2;
            b.RecordPollMs = 0.1;
            b.RecordHookMs = 0.2;
            metrics.AddFrame(0, a);
            string report = metrics.AddFrame(1000, b);
            // 合計 (記録) は今までどおりで、内訳はそれぞれの平均です。
            Assert.Contains("(記録 1.00 = 前処理 0.20 + 読み戻し 0.50 + フック 0.30、影マップ 0.00", report);
        }

        [Fact]
        public void LongIntervalsAreTreatedAsPausesAndPlainFramesAreCounted()
        {
            var metrics = new FrameMetrics(1, 1000);
            metrics.AddFrame(0, new FrameSample { IntervalMs = 16, Shadowed = false });
            metrics.AddFrame(500, new FrameSample { IntervalMs = 5000, Shadowed = false });
            string report = metrics.AddFrame(1000, new FrameSample { IntervalMs = 18, Shadowed = false });
            Assert.Contains("影あり 0 / 影なし 3 フレーム", report);
            Assert.Contains("平均 17.0 ms", report);
            Assert.Contains("最大 18.0 ms", report);
            Assert.DoesNotContain("BveShadow の CPU", report);
        }

        [Fact]
        public void GpuTimesAverageOnlyOverFramesWithResults()
        {
            var metrics = new FrameMetrics(1, 1000);
            var gpu = new double[FrameMetrics.PhaseCount];
            gpu[4] = 3;
            metrics.AddFrame(0, Shadowed(16, 0, 0, 1, gpu));
            string report = metrics.AddFrame(1000, Shadowed(16, 0, 0, 1));
            Assert.Contains("GPU 平均 3.00 ms (影マップ 0.00、ガラス 0.00、太陽 0.00、重ね描き 0.00、AO 3.00、仕上げ 0.00)", report);
        }

        [Fact]
        public void ReportsHowOftenEachCascadeWasRedrawn()
        {
            var metrics = new FrameMetrics(1, 1000);
            FrameSample a = Shadowed(16, 0, 0, 1);
            a.CascadeRefresh = new[] { 1, 1, 1, 4 };
            FrameSample b = Shadowed(16, 0, 0, 1);
            b.CascadeRefresh = new[] { 1, 1, 0, 3 };
            metrics.AddFrame(0, a);
            string report = metrics.AddFrame(1000, b);
            Assert.Contains("影マップの描き直し: 0: 100%、1: 100%、2: 50%、3: 100% (光 0、余白 1、無し 1)", report);
            Assert.DoesNotContain("先に", report);
        }

        [Fact]
        public void ReportsCascadesRedrawnAhead()
        {
            // 余白が尽きる前に先に描き直したカスケード (5) は、描き直したフレームに数え、理由に「先に」を出します。
            var metrics = new FrameMetrics(1, 1000);
            FrameSample a = Shadowed(16, 0, 0, 1);
            a.CascadeRefresh = new[] { 3, 5, 0, 0 };
            FrameSample b = Shadowed(16, 0, 0, 1);
            b.CascadeRefresh = new[] { 0, 0, 0, 0 };
            metrics.AddFrame(0, a);
            string report = metrics.AddFrame(1000, b);
            Assert.Contains("影マップの描き直し: 0: 50% (光 0、余白 1、無し 0)、1: 50% (光 0、余白 0、無し 0、先に 1)、2: 0%、3: 0%", report);
        }

        [Fact]
        public void DisabledMetricsNeverReport()
        {
            var metrics = new FrameMetrics(0, 1000);
            Assert.False(metrics.Enabled);
            Assert.Null(metrics.AddFrame(0, Shadowed(10, 1, 1, 1)));
            Assert.Null(metrics.AddFrame(long.MaxValue, Shadowed(10, 1, 1, 1)));
        }

        [Fact]
        public void ResetDiscardsPreviousScenario()
        {
            var metrics = new FrameMetrics(1, 1000);
            metrics.AddFrame(0, Shadowed(100, 100, 0, 100));
            metrics.Reset();
            Assert.Null(metrics.AddFrame(1000, Shadowed(20, 2, 0, 5)));
            Assert.Contains("記録 2.00", metrics.AddFrame(2000, Shadowed(20, 2, 0, 5)));
        }

        [Fact]
        public void OutputUsesInvariantDecimalSeparator()
        {
            CultureInfo previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                var metrics = new FrameMetrics(1, 1000);
                metrics.AddFrame(0, Shadowed(15, 1, 0, 1));
                Assert.Contains("平均 15.5 ms", metrics.AddFrame(1000, Shadowed(16, 2, 0, 2)));
            }
            finally { CultureInfo.CurrentCulture = previous; }
        }
    }
}
