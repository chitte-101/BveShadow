using System;

using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>VehicleDebug の「押した ATS キーと変わったパネルの番号」(PanelChangeLog。車両の仕様 12.2) の試験です。時刻は 1 秒 = 1000 で進めます。</summary>
    public class PanelChangeLogTests : VehicleStateTestBase
    {
        private const long Second = 1000;
        private const int KeyBitE = 1 << KeyE;
        private const int KeyBitL = 1 << KeyL;
        private static readonly int[] DefaultKeys = { 0x20, 0x2D, 0x2E, 0x24, 0x23, 0x21, 0x22, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x30 };

        /// <summary>1 フレーム進めます。知らせの文ができれば返し、無ければ null です。</summary>
        private static string Frame(PanelChangeLog log, int[] panel, int pressed, long now)
            => log.Update(panel, pressed, now, out string report) ? report : null;

        [Fact]
        public void ReportsPanelChangesWithinOneSecondOfAKeyPress()
        {
            var log = new PanelChangeLog(Second, new[] { 213, 214 }, KeyBitE, DefaultKeys);
            Assert.Null(Frame(log, PanelValues(213, 1), 0, 0));
            Assert.Null(Frame(log, PanelValues(213, 1), 0, 16));

            // E (3 キー) を押すと、プラグインは次のフレームで下向から上向に変えます。
            Assert.Null(Frame(log, PanelValues(213, 1), KeyBitE, 33));
            Assert.True(log.IsWatching);
            Assert.Null(Frame(log, PanelValues(214, 1), 0, 50));
            Assert.Null(Frame(log, PanelValues(214, 1), 0, 1000));
            Assert.Equal("ATS E (3 キー) を押しました → 1 秒以内に ats213 1 → 0、ats214 0 → 1。", Frame(log, PanelValues(214, 1), 0, 1040));
            Assert.False(log.IsWatching);
        }

        [Fact]
        public void CountsAChangeMadeInTheSameFrameAsThePress()
        {
            // プラグインが同じフレームの中でキーに応えたときも、押す前 (前のフレーム) の値と比べます。
            var log = new PanelChangeLog(Second, new int[0], 0, null);
            Frame(log, PanelValues(45, 0), 0, 0);
            Frame(log, PanelValues(45, 1), KeyBitL, 16);
            Assert.Equal("ATS L を押しました → 1 秒以内に ats45 0 → 1。", Frame(log, PanelValues(45, 1), 0, 1100));
        }

        [Fact]
        public void TellsWhenTheHeadlightNumberDidNotChange()
        {
            var log = new PanelChangeLog(Second, new[] { 45 }, KeyBitL, DefaultKeys);
            Frame(log, PanelValues(), 0, 0);
            Frame(log, PanelValues(), KeyBitL, 16);
            string report = Frame(log, PanelValues(), 0, 2000);
            Assert.Equal("ATS L (0 キー) を押しました → 1 秒以内に変わったパネルの番号はありません。"
                + " 前照灯の状態の番号 (ats45) は変わりませんでした。HeadlightState の番号かキーが、この車両のプラグインと合っていないかもしれません。", report);

            // 前照灯の状態のキーでなければ、番号のことは添えません。
            Frame(log, PanelValues(), KeyBitE, 2100);
            Assert.Equal("ATS E (3 キー) を押しました → 1 秒以内に変わったパネルの番号はありません。", Frame(log, PanelValues(), 0, 3200));
        }

        [Fact]
        public void LeavesOutNumbersThatKeepChanging()
        {
            // ats100 は時計のように、押す前から毎フレーム変わっています。
            var log = new PanelChangeLog(Second, new int[0], 0, null);
            for (int f = 0; f < 30; f++) Frame(log, PanelValues(100, f), 0, f * 16);
            Frame(log, PanelValues(100, 30, 213, 1), KeyBitE, 30 * 16);
            for (int f = 31; f < 40; f++) Frame(log, PanelValues(100, f, 213, 1), 0, f * 16);
            string report = Frame(log, PanelValues(100, 99, 213, 1), 0, 30 * 16 + 1200);
            Assert.Equal("ATS E を押しました → 1 秒以内に ats213 0 → 1。 (押す前から変わり続けていた ats100 などは省きました。)", report);
        }

        [Fact]
        public void ShowsValuesThatWentBackWithinTheSecond()
        {
            var log = new PanelChangeLog(Second, new int[0], 0, null);
            Frame(log, PanelValues(5, 0), 0, 0);
            Frame(log, PanelValues(5, 0), KeyBitE, 2000);
            Frame(log, PanelValues(5, 1), 0, 2100);
            Frame(log, PanelValues(5, 0), 0, 2200);
            Assert.Equal("ATS E を押しました → 1 秒以内に ats5 0 → 1 → 0。", Frame(log, PanelValues(5, 0), 0, 3100));
        }

        [Fact]
        public void WithoutAPluginItSaysTheValuesAreUnknown()
        {
            var log = new PanelChangeLog(Second, new int[0], 0, DefaultKeys);
            Assert.Null(Frame(log, null, 0, 0));
            Assert.Equal("ATS E (3 キー)・ATS L (0 キー) を押しました (ATS プラグインのパネルの値が無いので、変わった番号は分かりません)。",
                Frame(log, null, KeyBitE | KeyBitL, 16));
        }

        [Fact]
        public void CancelDropsTheOpenWindow()
        {
            var log = new PanelChangeLog(Second, new int[0], 0, null);
            Frame(log, PanelValues(), KeyBitE, 0);
            log.Cancel();
            Assert.Null(Frame(log, PanelValues(7, 1), 0, 2000));
        }

        [Fact]
        public void DoesNotAllocateWhileWatching()
        {
            var log = new PanelChangeLog(Second, new[] { 45 }, KeyBitL, DefaultKeys);
            int[] a = PanelValues(45, 0, 100, 1);
            int[] b = PanelValues(45, 1, 100, 2);
            Frame(log, a, 0, 0);
            Frame(log, b, 0, 1);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 500; i++)
            {
                // キーを押してから 1 秒たつまでは、文を作らないので確保しません。
                log.Update((i & 1) == 0 ? a : b, i == 10 ? KeyBitL : 0, 100 + i, out string report);
                Assert.Null(report);
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
