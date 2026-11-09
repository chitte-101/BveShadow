using System;
using System.Collections.Generic;
using System.IO;
using System.Security;

namespace BveShadow.Core.Vehicles
{
    /// <summary>画像の形式です (ImageHeader が見分けたもの)。</summary>
    public enum ImageFormat
    {
        Unknown,
        Png,
        Bmp,
        Gif,
        Jpeg,
        Dds,
    }

    /// <summary>画像の大きさ [px] です。分からなければ Width と Height が 0 です。</summary>
    public struct ImageSize
    {
        public ImageSize(int width, int height, ImageFormat format)
        {
            Width = width;
            Height = height;
            Format = format;
        }

        public int Width;
        public int Height;
        public ImageFormat Format;

        /// <summary>大きさが分かったかどうかです。</summary>
        public bool IsKnown => Width > 0 && Height > 0;

        public static ImageSize Unknown => new ImageSize(0, 0, ImageFormat.Unknown);

        public override string ToString() => IsKnown ? $"{Width}x{Height}" : "不明";
    }

    /// <summary>
    /// 画像ファイルの頭だけを読んで大きさを求めます (車両の仕様 8.3)。PNG の IHDR、BMP の情報ヘッダー、GIF の画面の大きさ、
    /// JPEG の SOF、DDS のヘッダーを読みます。画素は読みません。HidePanel の Coverage と Subject だけの指定に使い、シナリオを開いたときに 1 回だけです。
    /// </summary>
    public static class ImageHeader
    {
        /// <summary>JPEG の SOF を探して読み飛ばす量の上限です (EXIF の縮小画像などの後ろに SOF があるため、頭の数バイトでは足りません)。</summary>
        private const long MaxJpegScan = 16L * 1024 * 1024;

        /// <summary>大きさの上限です。これより大きい値は壊れたファイルとみなします。</summary>
        private const int MaxSide = 65536;

        /// <summary>ファイルの頭を読みます。読めないか知らない形式なら ImageSize.Unknown です。</summary>
        public static ImageSize ReadFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return ImageSize.Unknown;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096))
                    return Read(stream);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException
                || ex is NotSupportedException || ex is SecurityException)
            {
                return ImageSize.Unknown;
            }
        }

        /// <summary>バイト列 (ファイルの頭だけでもよい) を読みます。</summary>
        public static ImageSize Read(byte[] bytes)
        {
            if (bytes is null) return ImageSize.Unknown;
            using (var stream = new MemoryStream(bytes, false))
                return Read(stream);
        }

        /// <summary>流れの今の位置から読みます。知らない形式なら ImageSize.Unknown です。</summary>
        public static ImageSize Read(Stream stream)
        {
            if (stream is null) return ImageSize.Unknown;
            try
            {
                byte[] head = new byte[26];
                int count = ReadFully(stream, head, 0, head.Length);
                ImageSize size = ReadFixed(head, count);
                if (size.Format != ImageFormat.Unknown || count < 2) return Checked(size);
                if (head[0] == 0xFF && head[1] == 0xD8) return Checked(ReadJpeg(stream, head, count));
            }
            catch (IOException)
            {
            }
            catch (NotSupportedException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            return ImageSize.Unknown;
        }

        /// <summary>頭の決まった位置に大きさが書いてある形式 (PNG・BMP・GIF・DDS) を読みます。</summary>
        private static ImageSize ReadFixed(byte[] head, int count)
        {
            // PNG: 署名 8 バイトのあとの最初の塊が IHDR で、幅と高さは 4 バイトの大きい方から (ビッグエンディアン)。
            if (count >= 24 && head[0] == 0x89 && head[1] == (byte)'P' && head[2] == (byte)'N' && head[3] == (byte)'G'
                && head[4] == 0x0D && head[5] == 0x0A && head[6] == 0x1A && head[7] == 0x0A)
            {
                if (head[12] != (byte)'I' || head[13] != (byte)'H' || head[14] != (byte)'D' || head[15] != (byte)'R') return ImageSize.Unknown;
                return new ImageSize(BigInt32(head, 16), BigInt32(head, 20), ImageFormat.Png);
            }

            // BMP: 14 バイトのファイルヘッダーのあとに情報ヘッダー。大きさ 12 (OS/2 の古い形) なら 2 バイト、ほかは 4 バイトで、高さは負 (上から下) もあります。
            if (count >= 26 && head[0] == (byte)'B' && head[1] == (byte)'M')
            {
                int infoSize = LittleInt32(head, 14);
                if (infoSize == 12) return new ImageSize(LittleUInt16(head, 18), LittleUInt16(head, 20), ImageFormat.Bmp);
                if (infoSize < 40) return ImageSize.Unknown;
                int height = LittleInt32(head, 22);
                return new ImageSize(LittleInt32(head, 18), height == int.MinValue ? 0 : Math.Abs(height), ImageFormat.Bmp);
            }

            // GIF: GIF87a か GIF89a のあとに画面の幅と高さ (2 バイト、リトルエンディアン)。
            if (count >= 10 && head[0] == (byte)'G' && head[1] == (byte)'I' && head[2] == (byte)'F' && head[3] == (byte)'8'
                && (head[4] == (byte)'7' || head[4] == (byte)'9') && head[5] == (byte)'a')
                return new ImageSize(LittleUInt16(head, 6), LittleUInt16(head, 8), ImageFormat.Gif);

            // DDS: "DDS " のあとに DDS_HEADER (大きさ 124、印、高さ、幅の順。4 バイト、リトルエンディアン)。
            if (count >= 20 && head[0] == (byte)'D' && head[1] == (byte)'D' && head[2] == (byte)'S' && head[3] == (byte)' ')
            {
                if (LittleInt32(head, 4) != 124) return ImageSize.Unknown;
                return new ImageSize(LittleInt32(head, 16), LittleInt32(head, 12), ImageFormat.Dds);
            }

            return ImageSize.Unknown;
        }

        /// <summary>
        /// JPEG の区切り (FF xx) を順にたどり、SOF (C0〜CF のうち C4・C8・CC を除くもの) の高さと幅を読みます。
        /// SOS (画素のはじまり) か EOI まで SOF が無ければ分かりません。
        /// </summary>
        private static ImageSize ReadJpeg(Stream stream, byte[] head, int count)
        {
            var reader = new ByteReader(stream, head, 2, count);
            while (reader.Position < MaxJpegScan)
            {
                int b = reader.ReadByte();
                if (b < 0) return ImageSize.Unknown;
                if (b != 0xFF) continue;
                int marker = reader.ReadByte();
                while (marker == 0xFF) marker = reader.ReadByte();
                if (marker < 0) return ImageSize.Unknown;
                if (marker == 0x00 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                if (marker == 0xD9 || marker == 0xDA) return ImageSize.Unknown;

                int high = reader.ReadByte(), low = reader.ReadByte();
                if (high < 0 || low < 0) return ImageSize.Unknown;
                int length = (high << 8) | low;
                if (length < 2) return ImageSize.Unknown;
                bool sof = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
                if (sof)
                {
                    if (length < 7) return ImageSize.Unknown;
                    int precision = reader.ReadByte();
                    int h1 = reader.ReadByte(), h2 = reader.ReadByte(), w1 = reader.ReadByte(), w2 = reader.ReadByte();
                    if (precision < 0 || h1 < 0 || h2 < 0 || w1 < 0 || w2 < 0) return ImageSize.Unknown;
                    return new ImageSize((w1 << 8) | w2, (h1 << 8) | h2, ImageFormat.Jpeg);
                }
                if (!reader.Skip(length - 2)) return ImageSize.Unknown;
            }
            return ImageSize.Unknown;
        }

        private static ImageSize Checked(ImageSize size)
        {
            if (size.Format == ImageFormat.Unknown) return ImageSize.Unknown;
            if (size.Width <= 0 || size.Height <= 0 || size.Width > MaxSide || size.Height > MaxSide) return new ImageSize(0, 0, size.Format);
            return size;
        }

        private static int ReadFully(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, offset + total, count - total);
                if (read <= 0) break;
                total += read;
            }
            return total;
        }

        private static int BigInt32(byte[] b, int i) => (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];
        private static int LittleInt32(byte[] b, int i) => b[i] | (b[i + 1] << 8) | (b[i + 2] << 16) | (b[i + 3] << 24);
        private static int LittleUInt16(byte[] b, int i) => b[i] | (b[i + 1] << 8);

        /// <summary>先に読んだ頭のバイトに続けて、流れを 1 バイトずつ読みます (JPEG の区切りをたどるため)。</summary>
        private sealed class ByteReader
        {
            private readonly Stream Stream;
            private readonly byte[] Head;
            private readonly int HeadCount;
            private int HeadIndex;
            private readonly byte[] One = new byte[1];

            public ByteReader(Stream stream, byte[] head, int start, int count)
            {
                Stream = stream;
                Head = head;
                HeadIndex = start;
                HeadCount = count;
                Position = start;
            }

            public long Position { get; private set; }

            public int ReadByte()
            {
                if (HeadIndex < HeadCount)
                {
                    Position++;
                    return Head[HeadIndex++];
                }
                if (Stream.Read(One, 0, 1) <= 0) return -1;
                Position++;
                return One[0];
            }

            public bool Skip(int count)
            {
                while (count > 0 && HeadIndex < HeadCount)
                {
                    HeadIndex++;
                    Position++;
                    count--;
                }
                if (count <= 0) return true;
                if (Stream.CanSeek)
                {
                    if (Stream.Position + count > Stream.Length) return false;
                    Stream.Seek(count, SeekOrigin.Current);
                    Position += count;
                    return true;
                }
                var buffer = new byte[Math.Min(count, 4096)];
                while (count > 0)
                {
                    int read = Stream.Read(buffer, 0, Math.Min(count, buffer.Length));
                    if (read <= 0) return false;
                    count -= read;
                    Position += read;
                }
                return true;
            }
        }

        /// <summary>
        /// パスごとに大きさを覚えて、同じ画像を 2 回読まないようにします。シナリオを開くたびに作り直します (画像が直されたときに古い値を使わないため)。
        /// </summary>
        public sealed class Cache
        {
            private readonly Dictionary<string, ImageSize> Sizes = new Dictionary<string, ImageSize>(StringComparer.OrdinalIgnoreCase);

            /// <summary>画像の大きさです。読めなければ ImageSize.Unknown です。</summary>
            public ImageSize SizeOf(string path)
            {
                if (string.IsNullOrWhiteSpace(path)) return ImageSize.Unknown;
                if (Sizes.TryGetValue(path, out ImageSize size)) return size;
                size = ReadFile(path);
                Sizes[path] = size;
                return size;
            }

            /// <summary>読んだ画像の数です。</summary>
            public int Count => Sizes.Count;
        }
    }
}
