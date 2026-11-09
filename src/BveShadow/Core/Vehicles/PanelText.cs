using System;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// 運転台のパネルファイル (BveTs Instrument Panel 2.0x と BVE4 の Version 1.0) のバイト列を文字列にします (車両の仕様 8.3)。
    /// BOM → 見出しの「:文字コード」→ 厳密な UTF-8 → cp932 の順で決めます。ProfileText は別の作業が触る所なので、ここに分けて持ちます。
    /// 読み込み時にだけ使います。
    /// </summary>
    public static class PanelText
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        /// <summary>
        /// バイト列を文字列にします。encodingName にはどれで読んだかを入れます (ログに書くため。名前は ProfileText の定数と同じです)。
        /// <para>
        /// UTF-8 かどうかは、コメントを除いた部分 (キーと値) で決めます。コメントには化けた文字が入っていることがあるためです
        /// (BOM の無いファイルで、値は正しい UTF-8 なのにコメントだけが壊れていると、全体を cp932 と取り違えてしまいます)。
        /// キーと値がすべて ASCII なら、どちらで読んでもキーと値は同じなので、ファイル全体が UTF-8 として正しいかで決めます (コメントを正しく出すため)。
        /// </para>
        /// <para>見出しに UTF-8 と書いてあっても cp932 で保存されたファイルがあるので、UTF-8 の指定は中身で確かめます (TS HUD と同じ)。</para>
        /// </summary>
        public static string Decode(byte[] bytes, out string encodingName)
        {
            encodingName = ProfileText.Utf8;
            if (bytes is null || bytes.Length == 0) return string.Empty;

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encodingName = ProfileText.Utf8Bom;
                return new UTF8Encoding(false, false).GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encodingName = ProfileText.Utf16LE;
                return new UnicodeEncoding(false, false, false).GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encodingName = ProfileText.Utf16BE;
                return new UnicodeEncoding(true, false, false).GetString(bytes, 2, bytes.Length - 2);
            }

            string declared = DeclaredEncoding(bytes);
            if (declared.Length > 0)
            {
                Encoding named = null;
                try
                {
                    named = Encoding.GetEncoding(declared);
                }
                catch (ArgumentException)
                {
                    // 知らない名前なら、中身から決めます。
                }
                catch (NotSupportedException)
                {
                }
                if (named != null && named.CodePage != Encoding.UTF8.CodePage)
                {
                    encodingName = named.WebName;
                    return named.GetString(bytes);
                }
            }

            CheckUtf8(bytes, out bool contentAscii, out bool contentValid, out bool wholeValid);
            bool utf8 = contentAscii ? wholeValid : contentValid;
            if (!utf8)
            {
                try
                {
                    string text = Encoding.GetEncoding(932).GetString(bytes);
                    encodingName = ProfileText.ShiftJis;
                    return text;
                }
                catch (NotSupportedException)
                {
                }
                catch (ArgumentException)
                {
                }
            }

            // UTF-8 で読みます。正しくないのがコメントだけなら、そこは置き換えます (キーと値は変わりません)。
            encodingName = wholeValid ? ProfileText.Utf8 : ProfileText.Utf8Replaced;
            return new UTF8Encoding(false, false).GetString(bytes);
        }

        /// <summary>
        /// 1 行目がパネルの見出し (bvets … か version …) なら、「:」の後ろの文字コードの名前を返します。無ければ空です。
        /// 1 行目は ASCII で書いてあるので、そのまま取り出せます (VehicleFileInfo と同じ読み方)。
        /// </summary>
        public static string DeclaredEncoding(byte[] bytes)
        {
            if (bytes is null) return string.Empty;
            int start = 0;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) start = 3;
            int end = start;
            while (end < bytes.Length && end - start < 256 && bytes[end] != (byte)'\n' && bytes[end] != (byte)'\r') end++;
            string first = Encoding.ASCII.GetString(bytes, start, end - start).Trim();
            if (!first.StartsWith("bvets", StringComparison.OrdinalIgnoreCase) && !first.StartsWith("version", StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            int colon = first.IndexOf(':');
            if (colon < 0) return string.Empty;
            return first.Substring(colon + 1).Trim().TrimEnd(',', ';').Trim();
        }

        /// <summary>
        /// 行ごとに、コメント (; から行の終わり、行頭の # と //) を除いた部分が UTF-8 として正しいかを調べます。
        /// ; # / は ASCII の字で、UTF-8 の多バイトの字にも cp932 の 2 バイト目 (0x40 以上) にも現れないので、バイトのまま探せます。
        /// </summary>
        private static void CheckUtf8(byte[] bytes, out bool contentAscii, out bool contentValid, out bool wholeValid)
        {
            contentAscii = true;
            contentValid = true;
            wholeValid = IsValidUtf8(bytes, 0, bytes.Length);
            int lineStart = 0;
            while (lineStart < bytes.Length)
            {
                int lineEnd = lineStart;
                while (lineEnd < bytes.Length && bytes[lineEnd] != (byte)'\n') lineEnd++;

                int first = lineStart;
                while (first < lineEnd && (bytes[first] == (byte)' ' || bytes[first] == (byte)'\t')) first++;
                bool commentLine = first < lineEnd && (bytes[first] == (byte)'#'
                    || (bytes[first] == (byte)'/' && first + 1 < lineEnd && bytes[first + 1] == (byte)'/'));
                int contentEnd = lineEnd;
                if (commentLine)
                {
                    contentEnd = lineStart;
                }
                else
                {
                    for (int i = lineStart; i < lineEnd; i++)
                        if (bytes[i] == (byte)';')
                        {
                            contentEnd = i;
                            break;
                        }
                }

                for (int i = lineStart; i < contentEnd; i++)
                    if (bytes[i] >= 0x80)
                    {
                        contentAscii = false;
                        break;
                    }
                if (contentEnd > lineStart && !IsValidUtf8(bytes, lineStart, contentEnd - lineStart)) contentValid = false;
                lineStart = lineEnd + 1;
            }
        }

        private static bool IsValidUtf8(byte[] bytes, int index, int count)
        {
            try
            {
                StrictUtf8.GetCharCount(bytes, index, count);
                return true;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }
    }
}
