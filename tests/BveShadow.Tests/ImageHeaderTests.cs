using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>画像の頭だけを読んで大きさを求める処理 (車両の仕様 8.3) の試験です。画像はこの試験の中で頭のバイトだけを組み立てます。</summary>
    public class ImageHeaderTests : IDisposable
    {
        private readonly string Root;

        public ImageHeaderTests()
        {
            Root = Path.Combine(Path.GetTempPath(), "BveShadowImageHeader-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static byte[] Big32(int value) => new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };
        private static byte[] Little32(int value) => new[] { (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24) };
        private static byte[] Little16(int value) => new[] { (byte)value, (byte)(value >> 8) };
        private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

        private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

        /// <summary>PNG の署名と IHDR の塊 (CRC は読まないので 0) です。</summary>
        internal static byte[] Png(int width, int height)
            => Join(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, Big32(13), Ascii("IHDR"), Big32(width), Big32(height),
                new byte[] { 8, 6, 0, 0, 0 }, Big32(0));

        /// <summary>BMP のファイルヘッダーと BITMAPINFOHEADER (40 バイト) の頭です。</summary>
        private static byte[] Bmp(int width, int height)
            => Join(Ascii("BM"), Little32(54), Little32(0), Little32(54), Little32(40), Little32(width), Little32(height), Little16(1), Little16(32), new byte[24]);

        [Fact]
        public void PngIhdr()
        {
            ImageSize size = ImageHeader.Read(Png(2048, 4096));

            Assert.Equal(ImageFormat.Png, size.Format);
            Assert.Equal(2048, size.Width);
            Assert.Equal(4096, size.Height);
            Assert.True(size.IsKnown);
            Assert.Equal("2048x4096", size.ToString());
        }

        [Fact]
        public void BmpInfoHeaderAndTopDown()
        {
            ImageSize size = ImageHeader.Read(Bmp(640, 480));
            Assert.Equal(ImageFormat.Bmp, size.Format);
            Assert.Equal(new[] { 640, 480 }, new[] { size.Width, size.Height });

            // 高さが負 (上から下へ並べた画像) でも大きさは正です。
            ImageSize topDown = ImageHeader.Read(Bmp(1024, -512));
            Assert.Equal(new[] { 1024, 512 }, new[] { topDown.Width, topDown.Height });

            // OS/2 の古い形 (情報ヘッダーが 12 バイト、幅と高さが 2 バイト) も読みます。
            byte[] core = Join(Ascii("BM"), Little32(26), Little32(0), Little32(26), Little32(12), Little16(300), Little16(200), Little16(1), Little16(24));
            ImageSize old = ImageHeader.Read(core);
            Assert.Equal(new[] { 300, 200 }, new[] { old.Width, old.Height });
        }

        [Fact]
        public void GifAndDds()
        {
            ImageSize gif = ImageHeader.Read(Join(Ascii("GIF89a"), Little16(320), Little16(240), new byte[16]));
            Assert.Equal(ImageFormat.Gif, gif.Format);
            Assert.Equal(new[] { 320, 240 }, new[] { gif.Width, gif.Height });

            // DDS_HEADER は大きさ 124、印、高さ、幅の順です。
            ImageSize dds = ImageHeader.Read(Join(Ascii("DDS "), Little32(124), Little32(0x1007), Little32(1024), Little32(2048), new byte[16]));
            Assert.Equal(ImageFormat.Dds, dds.Format);
            Assert.Equal(new[] { 2048, 1024 }, new[] { dds.Width, dds.Height });
        }

        [Fact]
        public void JpegSofAfterLargeSegments()
        {
            // SOI、APP0 (JFIF)、大きな APP1 (EXIF の縮小画像などの代わり)、DQT、SOF2 (プログレッシブ)、SOS の順です。
            var app1 = new byte[5000];
            app1[100] = 0xFF;                   // 区切りの中の FF は読み飛ばします。
            app1[101] = 0xC0;
            byte[] jpeg = Join(
                new byte[] { 0xFF, 0xD8 },
                new byte[] { 0xFF, 0xE0, 0x00, 0x10 }, Ascii("JFIF\0"), new byte[9],
                new byte[] { 0xFF, 0xE1, (byte)((app1.Length + 2) >> 8), (byte)((app1.Length + 2) & 0xFF) }, app1,
                new byte[] { 0xFF, 0xDB, 0x00, 0x04, 0x00, 0x00 },
                new byte[] { 0xFF, 0xFF, 0xC2, 0x00, 0x11, 0x08, 0x02, 0x00, 0x03, 0x20, 0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01 },
                new byte[] { 0xFF, 0xDA, 0x00, 0x02 });
            ImageSize size = ImageHeader.Read(jpeg);

            Assert.Equal(ImageFormat.Jpeg, size.Format);
            Assert.Equal(800, size.Width);
            Assert.Equal(512, size.Height);
        }

        [Fact]
        public void BrokenOrUnknownBytesAreUnknown()
        {
            Assert.False(ImageHeader.Read(new byte[0]).IsKnown);
            Assert.False(ImageHeader.Read((byte[])null).IsKnown);
            Assert.False(ImageHeader.Read(Ascii("not an image at all, just text")).IsKnown);
            Assert.False(ImageHeader.Read(Png(16, 16).Take(12).ToArray()).IsKnown);              // 途中で切れた PNG
            Assert.False(ImageHeader.Read(Png(0, 16)).IsKnown);                                   // 大きさ 0
            Assert.False(ImageHeader.Read(new byte[] { 0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x02 }).IsKnown); // SOF の前に SOS
            Assert.False(ImageHeader.Read(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x10, 0x00 }).IsKnown); // 区切りの長さがファイルより長い
        }

        [Fact]
        public void FilesAreReadOnceThroughTheCache()
        {
            string png = Path.Combine(Root, "hdlight2.png");
            File.WriteAllBytes(png, Png(2048, 4096));
            string bmp = Path.Combine(Root, "z.bmp");
            File.WriteAllBytes(bmp, Bmp(512, 1024));

            Assert.Equal(new[] { 2048, 4096 }, new[] { ImageHeader.ReadFile(png).Width, ImageHeader.ReadFile(png).Height });
            Assert.False(ImageHeader.ReadFile(Path.Combine(Root, "missing.png")).IsKnown);
            Assert.False(ImageHeader.ReadFile(null).IsKnown);

            var cache = new ImageHeader.Cache();
            Assert.Equal(512, cache.SizeOf(bmp).Width);
            Assert.Equal(512, cache.SizeOf(bmp.ToUpperInvariant()).Width);
            Assert.Equal(1, cache.Count);
            Assert.False(cache.SizeOf(Path.Combine(Root, "missing.png")).IsKnown);
            Assert.Equal(2, cache.Count);
        }
    }
}
