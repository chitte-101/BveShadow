using System;
using System.IO;
using System.Text;

namespace BveShadow.Tests
{
    /// <summary>
    /// 路線の指定 (BveShadow.txt など) を読む試験の土台です。Profile 系の試験はこれを継承します。
    /// 路線のファイルは Shift_JIS (cp932) で書かれていることが多いのですが、.NET 8 では cp932 が既定で使えないので、
    /// 最初に一度だけ登録します。本体 (net48) は登録しなくても cp932 を使えます。
    /// </summary>
    public abstract class ProfileTestBase
    {
        static ProfileTestBase()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        /// <summary>出力フォルダーへ写した試験用のファイル (Fixtures の下) のフルパスです。</summary>
        protected static string FixturePath(params string[] parts)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            foreach (string part in parts) path = Path.Combine(path, part);
            return path;
        }

        /// <summary>出力フォルダーへ写した路線の指定の見本 (samples\BveShadow.Routes の下) のフルパスです。</summary>
        protected static string SamplePath(string fileName)
            => Path.Combine(AppContext.BaseDirectory, "BveShadow.Routes", fileName);

        /// <summary>出力フォルダーへ写した本体のソース (ShadowSettings.cs) のフルパスです。</summary>
        protected static string SettingsSourcePath => Path.Combine(AppContext.BaseDirectory, "ShadowSettings.cs");
    }
}
