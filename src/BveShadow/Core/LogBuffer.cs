using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BveShadow.Core
{
    /// <summary>
    /// ファイルに書かずに持っておくログです (BveShadow.ini が無いとき。dropin-and-merge A4)。
    /// 最初の行 (読み込み・デバイス・最初のフレームとシナリオ) を <see cref="HeadCapacity"/> 行まで取っておき、そのあとは最後の
    /// <see cref="TailCapacity"/> 行だけを輪にして持ちます。BveShadow の描画と、一時停止の画面や試験用画面 (画面のスレッド) の両方から書くので、鍵を掛けます。
    /// 足すときは文字列を表に入れるだけで、新しい物は作りません。
    /// </summary>
    public sealed class LogBuffer
    {
        public const int DefaultHeadCapacity = 400;
        public const int DefaultTailCapacity = 4000;

        private readonly object Gate = new object();
        private readonly string[] Head;
        private readonly string[] Tail;
        private int HeadCount;
        private int TailStart;
        private int TailCount;
        private long DroppedCount;

        public LogBuffer() : this(DefaultHeadCapacity, DefaultTailCapacity)
        {
        }

        public LogBuffer(int headCapacity, int tailCapacity)
        {
            if (headCapacity < 0) throw new ArgumentOutOfRangeException(nameof(headCapacity));
            if (tailCapacity < 1) throw new ArgumentOutOfRangeException(nameof(tailCapacity));
            Head = new string[headCapacity];
            Tail = new string[tailCapacity];
        }

        public int HeadCapacity => Head.Length;
        public int TailCapacity => Tail.Length;

        /// <summary>今持っている行の数です。</summary>
        public int Count
        {
            get { lock (Gate) return HeadCount + TailCount; }
        }

        /// <summary>輪からあふれて捨てた行の数です。</summary>
        public long Dropped
        {
            get { lock (Gate) return DroppedCount; }
        }

        public void Add(string line)
        {
            lock (Gate)
            {
                if (HeadCount < Head.Length)
                {
                    Head[HeadCount++] = line;
                    return;
                }
                if (TailCount < Tail.Length)
                {
                    Tail[(TailStart + TailCount) % Tail.Length] = line;
                    TailCount++;
                    return;
                }
                // 輪が埋まっているときは、いちばん古い行に上書きします。
                Tail[TailStart] = line;
                TailStart = (TailStart + 1) % Tail.Length;
                DroppedCount++;
            }
        }

        /// <summary>持っている行を書いた順に返します。捨てた行があるときは、その場所に省いた行の数を書いた行を挟みます。</summary>
        public string[] Snapshot()
        {
            lock (Gate)
            {
                bool gap = DroppedCount > 0;
                var lines = new string[HeadCount + TailCount + (gap ? 1 : 0)];
                int n = 0;
                for (int i = 0; i < HeadCount; i++) lines[n++] = Head[i];
                if (gap) lines[n++] = OmittedLine(DroppedCount);
                for (int i = 0; i < TailCount; i++) lines[n++] = Tail[(TailStart + i) % Tail.Length];
                return lines;
            }
        }

        /// <summary>輪からあふれて省いた行の場所に挟む行です。</summary>
        public static string OmittedLine(long count) => $"(ここで {count} 行を省きました)";
    }

    /// <summary>
    /// BveShadow.log の書き方です。始めるときは前のログを BveShadow.previous.log に移し、そのあとは 1 行ずつ書き足します。
    /// 書けないとき (読み取り専用のフォルダーなど) は BVE の描画を止めないよう、何もしません。
    /// </summary>
    public static class LogFiles
    {
        public const string FileName = "BveShadow.log";
        public const string PreviousFileName = "BveShadow.previous.log";

        /// <summary>
        /// directory に BveShadow.log を新しく書きます。前の BveShadow.log があれば、BveShadow.previous.log に写してからです。
        /// lines は最初に書く行です (null なら空のファイル)。書けたかどうかを返します。
        /// </summary>
        public static bool Begin(string directory, IEnumerable<string> lines)
        {
            string path = Path.Combine(directory, FileName);
            try
            {
                if (File.Exists(path)) File.Copy(path, Path.Combine(directory, PreviousFileName), true);
                var text = new StringBuilder();
                if (lines != null)
                    foreach (string line in lines) text.Append(line).Append(Environment.NewLine);
                File.WriteAllText(path, text.ToString(), Encoding.UTF8);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>BveShadow.log (path) に 1 行書き足します。書けなければ何もしません。</summary>
        public static void Append(string path, string line)
        {
            try
            {
                File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
