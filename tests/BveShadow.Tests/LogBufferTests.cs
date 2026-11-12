using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>ファイルに書かずに持つログ (dropin-and-merge A4) の試験です。</summary>
    public class LogBufferTests : IDisposable
    {
        private readonly string Folder = Path.Combine(Path.GetTempPath(), "BveShadowLogBuffer-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void DefaultKeepsTheFirst400AndTheLast4000Lines()
        {
            var buffer = new LogBuffer();
            Assert.Equal(400, buffer.HeadCapacity);
            Assert.Equal(4000, buffer.TailCapacity);
            for (int i = 0; i < 10000; i++) buffer.Add("line " + i);

            string[] lines = buffer.Snapshot();
            Assert.Equal(4400, buffer.Count);
            Assert.Equal(10000 - 4400, buffer.Dropped);
            Assert.Equal(4401, lines.Length);
            Assert.Equal("line 0", lines[0]);
            Assert.Equal("line 399", lines[399]);
            Assert.Equal(LogBuffer.OmittedLine(5600), lines[400]);
            Assert.Equal("line 6000", lines[401]);
            Assert.Equal("line 9999", lines[4400]);
        }

        [Fact]
        public void KeepsTheOrderBeforeTheRingIsFull()
        {
            var buffer = new LogBuffer(3, 4);
            for (int i = 0; i < 6; i++) buffer.Add("l" + i);
            Assert.Equal(new[] { "l0", "l1", "l2", "l3", "l4", "l5" }, buffer.Snapshot());
            Assert.Equal(0, buffer.Dropped);

            buffer.Add("l6");
            Assert.Equal(new[] { "l0", "l1", "l2", "l3", "l4", "l5", "l6" }, buffer.Snapshot());
        }

        [Fact]
        public void TheRingWrapsAndTheHeadStays()
        {
            var buffer = new LogBuffer(2, 3);
            for (int i = 0; i < 11; i++) buffer.Add("l" + i);
            // 頭の 2 行と、最後の 3 行です。間の 6 行は省いた行の数だけを書きます。
            Assert.Equal(new[] { "l0", "l1", LogBuffer.OmittedLine(6), "l8", "l9", "l10" }, buffer.Snapshot());
            Assert.Equal(5, buffer.Count);
            Assert.Equal(6, buffer.Dropped);
        }

        [Fact]
        public void WithoutAHeadOnlyTheRingIsKept()
        {
            var buffer = new LogBuffer(0, 2);
            buffer.Add("a");
            buffer.Add("b");
            buffer.Add("c");
            Assert.Equal(new[] { LogBuffer.OmittedLine(1), "b", "c" }, buffer.Snapshot());
            Assert.Throws<ArgumentOutOfRangeException>(() => new LogBuffer(1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new LogBuffer(-1, 1));
        }

        [Fact]
        public void TwoWritersLoseNoLine()
        {
            // 描画のスレッドと画面のスレッド (TS HUD・試験用画面) から同時に書いても、行が欠けたり壊れたりしません。
            var buffer = new LogBuffer(100, 100000);
            const int perWriter = 20000;
            using (var start = new ManualResetEventSlim(false))
            {
                Thread[] writers = Enumerable.Range(0, 2).Select(w => new Thread(() =>
                {
                    start.Wait();
                    for (int i = 0; i < perWriter; i++) buffer.Add(w + ":" + i);
                })).ToArray();
                foreach (Thread writer in writers) writer.Start();
                start.Set();
                foreach (Thread writer in writers) writer.Join();
            }

            string[] lines = buffer.Snapshot();
            Assert.Equal(2 * perWriter, lines.Length);
            Assert.Equal(0, buffer.Dropped);
            for (int w = 0; w < 2; w++)
            {
                // それぞれの書き手の行は、書いた順のままです。
                int[] own = lines.Where(l => l.StartsWith(w + ":", StringComparison.Ordinal)).Select(l => int.Parse(l.Substring(2))).ToArray();
                Assert.Equal(Enumerable.Range(0, perWriter), own);
            }
        }

        [Fact]
        public void BeginWritesTheLinesAndMovesTheOldLog()
        {
            Directory.CreateDirectory(Folder);
            string log = Path.Combine(Folder, LogFiles.FileName);
            string previous = Path.Combine(Folder, LogFiles.PreviousFileName);

            Assert.True(LogFiles.Begin(Folder, new[] { "a", "b" }));
            Assert.False(File.Exists(previous));
            Assert.Equal(new[] { "a", "b" }, File.ReadAllLines(log, Encoding.UTF8));
            LogFiles.Append(log, "c");
            Assert.Equal(new[] { "a", "b", "c" }, File.ReadAllLines(log, Encoding.UTF8));

            // 次に始めるときは、前のログを BveShadow.previous.log に移します。
            Assert.True(LogFiles.Begin(Folder, new LogBuffer(1, 1).Snapshot()));
            Assert.Equal(new[] { "a", "b", "c" }, File.ReadAllLines(previous, Encoding.UTF8));
            Assert.Empty(File.ReadAllLines(log, Encoding.UTF8));

            // 書けない所 (無いフォルダー) では、何もせずに偽を返します。
            Assert.False(LogFiles.Begin(Path.Combine(Folder, "missing", "deeper"), new[] { "x" }));
            LogFiles.Append(Path.Combine(Folder, "missing", "deeper", LogFiles.FileName), "x");
            Assert.False(Directory.Exists(Path.Combine(Folder, "missing")));
        }
    }
}
