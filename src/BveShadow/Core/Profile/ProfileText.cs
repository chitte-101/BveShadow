using System;
using System.Globalization;
using System.Text;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 路線の指定のファイルのバイト列を文字列にします (仕様 1.2)。
    /// BOM があればそれに従い、無ければ UTF-8 として厳密に読み、UTF-8 として正しくなければ Shift_JIS (cp932) で読み直します。
    /// </summary>
    public static class ProfileText
    {
        public const string Utf8 = "UTF-8";
        public const string Utf8Bom = "UTF-8 (BOM)";
        public const string Utf16LE = "UTF-16LE";
        public const string Utf16BE = "UTF-16BE";
        public const string ShiftJis = "Shift_JIS (cp932)";
        public const string Utf8Replaced = "UTF-8 (読めない文字を置き換え)";

        /// <summary>
        /// バイト列を文字列にします。encodingName にはどれで読んだかを入れます (ログに書くため)。
        /// cp932 を使えない環境では、UTF-8 として読めない文字を置き換えて読み、警告を書きます。
        /// </summary>
        public static string Decode(byte[] bytes, string file, out string encodingName, ProfileDiagnostics diag)
        {
            if (bytes is null || bytes.Length == 0)
            {
                encodingName = Utf8;
                return string.Empty;
            }

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encodingName = Utf8Bom;
                return new UTF8Encoding(false, false).GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encodingName = Utf16LE;
                return new UnicodeEncoding(false, false, false).GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encodingName = Utf16BE;
                return new UnicodeEncoding(true, false, false).GetString(bytes, 2, bytes.Length - 2);
            }

            try
            {
                string text = new UTF8Encoding(false, true).GetString(bytes);
                encodingName = Utf8;
                return text;
            }
            catch (DecoderFallbackException)
            {
                // UTF-8 として正しくないバイト列があるので、Shift_JIS で読み直します。
            }

            try
            {
                string text = Encoding.GetEncoding(932).GetString(bytes);
                encodingName = ShiftJis;
                return text;
            }
            catch (NotSupportedException)
            {
            }
            catch (ArgumentException)
            {
            }

            diag?.Warning(file, 0, 0, "UTF-8 として正しくない文字がありますが、Shift_JIS (cp932) を使えないので、UTF-8 として読みました (読めない文字は置き換えました)。");
            encodingName = Utf8Replaced;
            return new UTF8Encoding(false, false).GetString(bytes);
        }

        /// <summary>知らせの文言に入れる数の形です (0.### の形、文化に依らない)。</summary>
        public static string FormatNumber(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
