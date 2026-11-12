using System;
using System.IO;

using BveShadow.Core;

namespace BveShadow
{
    /// <summary>
    /// BveShadow の動作記録です。BVE の描画を止めないよう、書けないときは無視します。
    /// 書き方は 2 つあります (dropin-and-merge A4)。
    /// - ファイル: BveShadow.log に書きます (BveShadow.ini があるとき、ベンチと RenderCheck)。
    /// - 手元: ファイルに書かず、<see cref="LogBuffer"/> に持ちます (BveShadow.dll だけを入れたとき)。「ログを保存」か調査データの保存を頼まれたら、
    ///   それまでの行を BveShadow.log に書き、そのあとはファイルに書き足します。
    /// </summary>
    internal static class Log
    {
        private static readonly object Gate = new object();
        private static string Directory;
        private static volatile string FilePath;
        private static volatile LogBuffer Buffer;

        /// <summary>ファイルに書かずに持っているかどうかです (「ログを保存」の行を出す条件)。</summary>
        public static bool InMemory => Buffer != null;

        /// <summary>BveShadow.log に書き始めます。ベンチと RenderCheck もこれを使います。</summary>
        public static void Initialize(string directory) => Initialize(directory, true);

        /// <summary>toFile が偽なら、ファイルに書かずに持ちます。</summary>
        public static void Initialize(string directory, bool toFile)
        {
            lock (Gate)
            {
                Directory = directory;
                if (toFile)
                {
                    Buffer = null;
                    FilePath = Path.Combine(directory, LogFiles.FileName);
                    LogFiles.Begin(directory, null);
                }
                else
                {
                    FilePath = null;
                    Buffer = new LogBuffer();
                }
            }
            Write("ログの記録を開始しました。");
        }

        /// <summary>
        /// 持っているログを BveShadow.log に書き、このあとはファイルに書き足します。前の BveShadow.log は BveShadow.previous.log に移します。
        /// すでにファイルに書いているときは何もしません。書けたかどうかを返します。
        /// </summary>
        public static bool SaveToFile()
        {
            lock (Gate)
            {
                if (Buffer == null) return FilePath != null;
                if (!LogFiles.Begin(Directory, Buffer.Snapshot())) return false;
                FilePath = Path.Combine(Directory, LogFiles.FileName);
                Buffer = null;
            }
            Write("ログを " + LogFiles.FileName + " に保存しました。このあとの記録も書き足します。");
            return true;
        }

        public static void Write(string message)
        {
            if (FilePath is null && Buffer is null) return;
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
            lock (Gate)
            {
                if (Buffer != null) Buffer.Add(line);
                else if (FilePath != null) LogFiles.Append(FilePath, line);
            }
        }

        public static void Write(string message, Exception ex) => Write($"{message}{Environment.NewLine}{ex}");
    }
}
