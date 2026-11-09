using System.Linq;
using System.Text;

using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>運転台のパネルファイルを BveShadow が自分で読む処理 (車両の仕様 8.3) の試験です。</summary>
    public class PanelFileTests : PanelTestBase
    {
        // ---- 見出しと番号 -------------------------------------------------------

        [Fact]
        public void Bve4PanelIsNumberedFromOneWithoutThis()
        {
            PanelFile file = Panel(Kq1000Text, Kq1000Panel);

            Assert.True(file.HeaderRecognized);
            Assert.Equal("1.0", file.HeaderVersion);
            Assert.NotNull(file.This);
            Assert.Equal(0, file.This.Element);
            Assert.Equal(new int?[] { 11, 11, 2040, 2040 }, new[] { file.Left, file.Top, file.Right, file.Bottom });
            Assert.True(file.HasThisRect);
            Assert.Equal(8, file.Elements.Count);
            Assert.Equal(8, file.ElementSectionCount);
            Assert.Equal(Enumerable.Range(1, 8), file.Elements.Select(s => s.Element));

            // 光の絵は Element 4 (ファイルの 4 つ目の計器の節)、同じ ats45 の表示灯は Element 5 です。
            PanelSection light = file.FindElement(4);
            Assert.Equal(PanelSectionKind.DigitalNumber, light.Kind);
            Assert.Equal("ats45", light.Subject);
            Assert.Equal("ats", light.SubjectName);
            Assert.Equal(45, light.SubjectIndex);
            Assert.True(light.IsAts);
            Assert.Equal(2048, light.Interval);
            Assert.Equal(5, light.Layer);
            Assert.Equal(@"C:\BveTs\Scenarios\pack\KQ1000\Panel_v\hdlight2.png", light.DaytimeImagePath);
            Assert.Null(light.NighttimeImagePath);
            Assert.Equal("z.png", file.FindElement(5).ImageName);
            Assert.Null(file.FindElement(9));
            Assert.Null(file.FindElement(0));

            // 「DaytimeImage   =radio.png」のように = の前後の空白がそろっていなくても読めます。
            Assert.Equal("radio.png", file.FindElement(3).DaytimeImage);
            Assert.True(file.FindElement(1).HasOrigin);
            Assert.Equal(new[] { 32, 280 }, new[] { file.FindElement(1).OriginX, file.FindElement(1).OriginY });
        }

        [Theory]
        [InlineData("BveTs Instrument Panel 2.00", "2.00", true)]
        [InlineData("bvets instrument panel 2.01", "2.01", true)]
        [InlineData("BVETS INSTRUMENT PANEL 2.01:utf-8", "2.01", true)]
        [InlineData("Version 1.0", "1.0", true)]
        [InlineData("version = 1.0", "1.0", true)]
        [InlineData("[This]", "", false)]
        public void HeaderForms(string header, string version, bool recognized)
        {
            PanelFile file = Panel(header + "\r\n[PilotLamp]\r\nSubject = ats1\r\nDaytimeImage = a.png\r\n", @"C:\p\panel.txt");

            Assert.Equal(recognized, file.HeaderRecognized);
            Assert.Equal(version, file.HeaderVersion);
            // 見出しが分からなくても節は読みます (1 行目が [This] のときも)。
            Assert.Equal("ats1", file.Elements.Single().Subject);
        }

        // ---- 文字コード -----------------------------------------------------------

        [Fact]
        public void HeaderShiftJisIsUsed()
        {
            byte[] bytes = Encoding.GetEncoding(932).GetBytes("BveTs Instrument Panel 2.00:shift_jis\r\n[PilotLamp]\r\nSubject = ats209\r\nNighttimeImage = ハイビーム\\光.png\r\n");
            PanelFile file = PanelFile.Parse(bytes, @"C:\p\panel.txt");

            Assert.Equal("shift_jis", file.EncodingName);
            Assert.Equal(@"C:\p\ハイビーム\光.png", file.Elements.Single().NighttimeImagePath);
        }

        [Fact]
        public void WithoutHeaderEncodingCp932ContentIsDetected()
        {
            byte[] bytes = Encoding.GetEncoding(932).GetBytes("BveTs Instrument Panel 2.00\r\n[PilotLamp]\r\nSubject = ats1\r\nDaytimeImage = 前照灯.png\r\n");
            PanelFile file = PanelFile.Parse(bytes, @"C:\p\panel.txt");

            Assert.Equal(ProfileText.ShiftJis, file.EncodingName);
            Assert.Equal("前照灯.png", file.Elements.Single().DaytimeImage);
        }

        [Fact]
        public void BomIsUsedEvenWithGarbledComments()
        {
            // BOM のある UTF-8 は、コメントに化けた文字 (UTF-8 として正しくないバイト) があっても UTF-8 で読みます。
            byte[] head = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("BveTs Instrument Panel 2.00\r\n;")).ToArray();
            byte[] garbled = { 0x83, 0x6E, 0x83, 0x43 };
            byte[] tail = Encoding.UTF8.GetBytes("\r\n[PilotLamp]\r\nSubject = ats213\r\nDaytimeImage = 光\\light.png\r\n");
            PanelFile file = PanelFile.Parse(head.Concat(garbled).Concat(tail).ToArray(), @"C:\p\panel.txt");

            Assert.Equal(ProfileText.Utf8Bom, file.EncodingName);
            Assert.Equal(@"C:\p\光\light.png", file.Elements.Single().DaytimeImagePath);
        }

        [Fact]
        public void Utf8ContentWinsOverAGarbledComment()
        {
            // BOM の無い UTF-8 のファイルで、値は正しい UTF-8、コメントだけが壊れている形です。コメントでは決めないので、値は化けません。
            byte[] head = Encoding.UTF8.GetBytes("BveTs Instrument Panel 2.00\r\n[PilotLamp] ; ");
            byte[] garbled = { 0x83, 0x6E, 0x83 };
            byte[] tail = Encoding.UTF8.GetBytes("\r\nSubject = ats214\r\nDaytimeImage = 前照灯\\上向.png\r\n");
            PanelFile file = PanelFile.Parse(head.Concat(garbled).Concat(tail).ToArray(), @"C:\p\panel.txt");

            Assert.Equal(ProfileText.Utf8Replaced, file.EncodingName);
            Assert.Equal(@"C:\p\前照灯\上向.png", file.Elements.Single().DaytimeImagePath);
        }

        [Fact]
        public void AsciiContentWithCp932CommentsKeepsTheComments()
        {
            // 阪急1000 の形: 値はすべて ASCII で、コメントだけが cp932 です。コメント (節の説明) を正しく残すため cp932 で読みます。
            PanelFile file = PanelFile.Parse(Encoding.GetEncoding(932).GetBytes(FwchText), FwchPanel);

            Assert.Equal(ProfileText.ShiftJis, file.EncodingName);
            Assert.Equal("ハイビーム", SectionOf(file, "HighBeamInd.png").Comment);
            Assert.Equal("ロービーム", SectionOf(file, "LowBeam.png").Comment);
            Assert.Equal(-1, SectionOf(file, "HighBeam.png").Layer);
        }

        // ---- 書き方のゆれ ---------------------------------------------------------

        [Fact]
        public void SectionHeadersWithTrailingCommentsAndMixedCase()
        {
            const string text = "BveTs Instrument Panel 2.00\r\n"
                + "[Pilotlamp];前照灯上向\r\n"
                + "SUBJECT = ATS214\r\n"
                + "DayTimeImage = hb_.png\r\n"
                + "Layer= -2\r\n"
                + "TransparentColor = #00FF00\r\n"
                + "[PilotLamp]#ハイビーム\r\n"
                + "Subject = ats106\r\n"
                + "DaytimeImage = \"HighBeam.png\"\r\n"
                + "[ digitalnumber ]\r\n"
                + "Subject = ats45 ; コメント\r\n";
            PanelFile file = Panel(text, @"C:\p\panel.txt");

            Assert.Equal(3, file.Elements.Count);
            PanelSection first = file.FindElement(1);
            Assert.Equal(PanelSectionKind.PilotLamp, first.Kind);
            Assert.Equal("Pilotlamp", first.Name);
            Assert.Equal("前照灯上向", first.Comment);
            Assert.Equal("ats", first.SubjectName);
            Assert.Equal(214, first.SubjectIndex);
            Assert.Equal("hb_.png", first.DaytimeImage);
            Assert.Equal(-2, first.Layer);
            // TransparentColor の # はコメントではないので、次の行の節までが 1 つ目の節です。
            Assert.Equal(6, first.EndLine);

            PanelSection second = file.FindElement(2);
            Assert.Equal("ハイビーム", second.Comment);
            Assert.Equal("HighBeam.png", second.DaytimeImage);
            Assert.Equal(PanelSectionKind.DigitalNumber, file.FindElement(3).Kind);
            Assert.Equal("ats45", file.FindElement(3).Subject);
        }

        [Fact]
        public void ThisInTheMiddleIsReadAndNotNumbered()
        {
            // shallowf 221 の形: 光の絵のタイルが先にあり、[This] は途中にあります。
            const string text = "BveTs Instrument Panel 2.00\r\n"
                + "[PilotLamp]\r\nSubject = ats125\r\nDaytimeImage = beam1.png\r\n"
                + "[PilotLamp]\r\nSubject = ats125\r\nDaytimeImage = beam2.png\r\nLocation = 2048, 0\r\n"
                + "[This]\r\nLeft = 0\r\nTop = 0\r\nRight = 4096\r\nBottom = 2048\r\nDaytimeImage = cab.png\r\n"
                + "[PilotLamp]\r\nSubject = true\r\nDaytimeImage = mic.png\r\n";
            PanelFile file = Panel(text, @"C:\p\panel.txt");

            Assert.Equal(4, file.Sections.Count);
            Assert.Equal(3, file.Elements.Count);
            Assert.Equal(PanelSectionKind.This, file.Sections[2].Kind);
            Assert.Same(file.This, file.Sections[2]);
            Assert.Equal(4096, file.Right);
            Assert.Equal(new[] { "beam1.png", "beam2.png", "mic.png" }, file.Elements.Select(s => s.ImageName));
            Assert.Equal(3, file.FindElement(3).Element);
            Assert.True(file.FindElement(3).IsAlwaysOn);
            Assert.Same(file.This, file.FindLine(file.This.HeaderLine + 2));
        }

        [Fact]
        public void CommentedOutSectionsAreNotCounted()
        {
            const string text = "BveTs Instrument Panel 2.00\r\n"
                + "[PilotLamp]\r\nSubject = ats1\r\nDaytimeImage = a.png\r\n"
                + ";[PilotLamp]\r\n;Subject = ats2\r\n;DaytimeImage = b.png\r\n"
                + "#[Needle]\r\n//[DigitalNumber]\r\n"
                + "[PilotLamp]\r\nSubject = ats3\r\nDaytimeImage = c.png\r\n";
            PanelFile file = Panel(text, @"C:\p\panel.txt");

            Assert.Equal(new[] { "ats1", "ats3" }, file.Elements.Select(s => s.Subject));
            Assert.Equal(2, file.FindElement(2).Element);
            Assert.Equal(10, file.FindElement(2).HeaderLine);
        }

        [Fact]
        public void NegativeLocationAndParentFolderImages()
        {
            const string text = "Version 1.0\r\n"
                + "[PilotLamp]\r\nSubject = ats222\r\nLocation = 0, -512\r\nDaytimeImage = ..\\..\\outside\\other\\low.png\r\n"
                + "[PilotLamp]\r\nSubject = ats223\r\nLocation = -10.4, 20.6\r\nDaytimeImage = d3d/back.png\r\n";
            PanelFile file = Panel(text, @"C:\BveTs\Scenarios\pack\T16000\Panel\Panel2.cfg");

            PanelSection first = file.FindElement(1);
            Assert.True(first.HasLocation);
            Assert.Equal(0, first.X);
            Assert.Equal(-512, first.Y);
            Assert.Equal(@"C:\BveTs\Scenarios\pack\outside\other\low.png", first.DaytimeImagePath);
            Assert.Equal(new[] { -10, 21 }, new[] { file.FindElement(2).X, file.FindElement(2).Y });
            Assert.Equal(@"C:\BveTs\Scenarios\pack\T16000\Panel\d3d\back.png", file.FindElement(2).DaytimeImagePath);
        }

        [Fact]
        public void TimetableAndUnknownSectionsAreCountedButMakeNoElement()
        {
            const string text = "BveTs Instrument Panel 2.00\r\n"
                + "[Timetable]\r\nLocation = 10, 10\r\nWidth = 200\r\n"
                + "[LinearGauge]\r\nSubject = kmph\r\n"
                + "[PilotLamp]\r\nSubject = ats1\r\nDaytimeImage = a.png\r\n";
            PanelFile file = Panel(text, @"C:\p\panel.txt");

            Assert.Equal(3, file.Elements.Count);
            Assert.Equal(PanelSectionKind.Timetable, file.FindElement(1).Kind);
            Assert.Equal(PanelSectionKind.Unknown, file.FindElement(2).Kind);
            Assert.Equal("LinearGauge", file.FindElement(2).Name);
            Assert.False(file.FindElement(1).CreatesElement);
            Assert.False(file.FindElement(2).CreatesElement);
            Assert.True(file.FindElement(3).CreatesElement);
            Assert.Equal(3, file.FindElement(3).Element);
            Assert.Equal(1, file.ElementSectionCount);
        }

        [Fact]
        public void LinesBelongToTheirSection()
        {
            PanelFile file = Panel(Kq1000Text, Kq1000Panel);
            PanelSection light = SectionOf(file, "hdlight2.png");

            // 見出しの行でも中の行でも、その節です。節のあいだの空の行は、どの節にも入りません。
            Assert.Same(light, file.FindLine(light.HeaderLine));
            Assert.Same(light, file.FindLine(light.HeaderLine + 3));
            Assert.Equal(light.HeaderLine + 5, light.EndLine);
            Assert.Null(file.FindLine(light.EndLine + 1));
            Assert.Same(SectionOf(file, "z.png"), file.FindLine(light.EndLine + 2));
            Assert.Null(file.FindLine(2));
        }

        [Fact]
        public void CommentBeforeTheHeaderDescribesTheSection()
        {
            PanelFile file = Panel(Kq600Text, Kq600Panel);

            Assert.Equal("視点", file.This.Comment);
            Assert.Equal("運転台の絵", file.FindElement(1).Comment);
            Assert.Equal("前照灯下向", file.FindElement(2).Comment);
            Assert.Equal(string.Empty, file.FindElement(4).Comment);
            Assert.Equal("急行灯スイッチ", file.FindElement(5).Comment);
            Assert.Equal("前照灯上向の表示灯", file.FindElement(6).Comment);
            Assert.Null(file.This.DaytimeImagePath);
            Assert.Equal(@"C:\BveTs\Scenarios\pack\KQ600\panel\misc\lb.png", file.FindElement(2).NighttimeImagePath);
        }

        [Fact]
        public void CommentedOutKeysAreNotTakenAsTheDescription()
        {
            const string text = "BveTs Instrument Panel 2.00\r\n"
                + "[PilotLamp]\r\nSubject = ats1\r\nDaytimeImage = a.png\r\n;NighttimeImage = a_n.png\r\n"
                + "[PilotLamp]\r\nSubject = ats2\r\nDaytimeImage = b.png\r\n"
                + ";ハイビーム\r\n;DaytimeImage = old.png\r\n;[PilotLamp]\r\n"
                + "[PilotLamp]\r\nSubject = ats3\r\nDaytimeImage = c.png\r\n";
            PanelFile file = Panel(text, @"C:\p\panel.txt");

            Assert.Equal(string.Empty, file.FindElement(2).Comment);
            Assert.Equal("ハイビーム", file.FindElement(3).Comment);
        }

        [Fact]
        public void UnreadableFileGivesAReason()
        {
            Assert.Null(PanelFile.Read(@"C:\does-not-exist\BveShadow\panel.txt", out string reason));
            Assert.False(string.IsNullOrEmpty(reason));
            Assert.Null(PanelFile.Read(null, out reason));
            Assert.False(string.IsNullOrEmpty(reason));
        }
    }
}
