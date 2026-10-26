using System.Globalization;
using Xunit;

namespace BveShadow.Tests
{
    public class FrameMetricsTests
    {
        [Fact]
        public void ReportsMeanAndMaximumAfterConfiguredInterval()
        {
            var metrics = new FrameMetrics(10, 1000);
            Assert.Null(metrics.AddFrame(1000, 2, 10));
            Assert.Null(metrics.AddFrame(10999, 4, 20));
            string report = metrics.AddFrame(11000, 9, 30);
            Assert.Contains("3 フレーム", report);
            Assert.Contains("平均 5.000 ms / 最大 9.000 ms", report);
            Assert.Contains("平均 20.0 件 / 最大 30 件", report);
            Assert.Null(metrics.AddFrame(11001, 100, 200));
        }

        [Fact]
        public void DisabledMetricsNeverReport()
        {
            var metrics = new FrameMetrics(0, 1000);
            Assert.False(metrics.Enabled);
            Assert.Null(metrics.AddFrame(0, 100, 100));
            Assert.Null(metrics.AddFrame(long.MaxValue, 100, 100));
        }

        [Fact]
        public void ResetDiscardsPreviousScenario()
        {
            var metrics = new FrameMetrics(1, 1000);
            metrics.AddFrame(0, 100, 100);
            metrics.Reset();
            Assert.Null(metrics.AddFrame(1000, 2, 5));
            Assert.Contains("平均 2.000 ms", metrics.AddFrame(2000, 2, 5));
        }

        [Fact]
        public void OutputUsesInvariantDecimalSeparator()
        {
            CultureInfo previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                var metrics = new FrameMetrics(1, 1000);
                metrics.AddFrame(0, 1, 1);
                Assert.Contains("1.500 ms", metrics.AddFrame(1000, 2, 2));
            }
            finally { CultureInfo.CurrentCulture = previous; }
        }
    }
}
