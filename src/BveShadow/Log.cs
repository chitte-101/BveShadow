using System;
using System.IO;
using System.Text;

namespace BveShadow
{
    /// <summary>BveShadow.log に動作記録を書き出します。BVE の描画を止めないよう、書けないときは無視します。</summary>
    internal static class Log
    {
        private static string FilePath;

        public static void Initialize(string directory)
        {
            FilePath = Path.Combine(directory, "BveShadow.log");
            try
            {
                if (File.Exists(FilePath)) File.Copy(FilePath, Path.Combine(directory, "BveShadow.previous.log"), true);
                File.WriteAllText(FilePath, string.Empty, Encoding.UTF8);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            Write("ログの記録を開始しました。");
        }

        public static void Write(string message)
        {
            if (FilePath is null) return;
            try
            {
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}", Encoding.UTF8);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        public static void Write(string message, Exception ex) => Write($"{message}{Environment.NewLine}{ex}");
    }
}
