using System.Collections.Generic;
using System.Linq;

using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>パネルファイルの節と実行時の部品の突き合わせ (車両の仕様 8.4) の試験です。部品の一覧は PanelTestBase.ElementsOf でまねます。</summary>
    public class PanelElementMatcherTests : PanelTestBase
    {
        private static void AllBoundToTheirOwnSection(PanelFile file, List<PanelElementInfo> elements, PanelMatch match)
        {
            for (int i = 0; i < elements.Count; i++)
            {
                PanelSection section = match.SectionOf(i);
                Assert.NotNull(section);
                Assert.Equal((int)elements[i].Source, section.HeaderLine);
                Assert.Equal(i, match.ElementOf(section));
            }
        }

        [Fact]
        public void LayerSortedElementsAreBoundBySubjectAndImage()
        {
            PanelFile file = Panel(Kq1000Text, Kq1000Panel);
            List<PanelElementInfo> elements = ElementsOf(file);

            // BVE は Layer で並べ替えるので、部品の並びはファイルの順ではありません。
            Assert.NotEqual(file.Elements.Select(s => s.HeaderLine), elements.Where(e => e.Layer > double.MinValue).Select(e => (int)e.Source));

            PanelMatch match = PanelElementMatcher.Match(file, elements);
            AllBoundToTheirOwnSection(file, elements, match);
            Assert.Equal(9, match.MatchedCount);                    // 部品 8 個と [This] の背景
            Assert.Empty(match.UnmatchedSections);
            Assert.Empty(match.UnmatchedElements);
            Assert.Equal(PanelSectionKind.This, match.SectionOf(elements.FindIndex(e => e.Layer == double.MinValue)).Kind);
        }

        [Fact]
        public void SameKeyTwiceIsBoundByLocationThenInOrder()
        {
            // 同じ画像を 2 か所に置いた形 (下向と上向で同じ light.png を使うパネル)。Subject も同じにして、位置だけが違うようにします。
            const string text = "BveTs Instrument Panel 2.00\r\n"
                + "[PilotLamp]\r\nSubject = ats213\r\nLocation = 0, 512\r\nDaytimeImage = light.png\r\nLayer = 4\r\n"
                + "[PilotLamp]\r\nSubject = ats213\r\nLocation = 0, 450\r\nDaytimeImage = light.png\r\nLayer = 4\r\n";
            PanelFile file = Panel(text, @"C:\p\panel.txt");
            List<PanelElementInfo> elements = ElementsOf(file);

            PanelMatch match = PanelElementMatcher.Match(file, elements);
            AllBoundToTheirOwnSection(file, elements, match);

            // 位置が分からない (ImageRectangle の位置が Location と違う) ときも、出てきた順に 1 つずつ結びます。
            foreach (PanelElementInfo element in elements) element.HasLocation = false;
            match = PanelElementMatcher.Match(file, elements);
            Assert.Equal(2, match.MatchedCount);
            Assert.NotEqual(match.ElementOf(file.FindElement(1)), match.ElementOf(file.FindElement(2)));
            Assert.Empty(match.UnmatchedElements);
        }

        [Fact]
        public void SectionWithoutElementIsReported()
        {
            // 画像が無くて BVE が部品を作らなかった節 (他の作者のフォルダーの絵が無いなど) は、結べない節として残ります。
            PanelFile file = Panel(Kq1000Text, Kq1000Panel);
            List<PanelElementInfo> elements = ElementsOf(file, "z.png");

            PanelMatch match = PanelElementMatcher.Match(file, elements);
            PanelSection missing = Assert.Single(match.UnmatchedSections);
            Assert.Equal("z.png", missing.ImageName);
            Assert.Equal(-1, match.ElementOf(missing));
            AllBoundToTheirOwnSection(file, elements, match);
        }

        [Fact]
        public void AtsAndOtherSubjectsAreNotMixed()
        {
            const string text = "BveTs Instrument Panel 2.00\r\n"
                + "[PilotLamp]\r\nSubject = door\r\nDaytimeImage = lamp.png\r\n"
                + "[PilotLamp]\r\nSubject = ats19\r\nDaytimeImage = lamp.png\r\n"
                + "[Needle]\r\nSubject = mr\r\nDaytimeImage = needle.png\r\n"
                + "[DigitalGauge]\r\nSubject = bc\r\nLocation = 100, 100\r\nRadius = 40\r\n";
            PanelFile file = Panel(text, @"C:\p\panel.txt");
            var elements = new List<PanelElementInfo>
            {
                // ats19 と door は同じ画像ですが、atsN かどうかで分けます。
                new PanelElementInfo { Kind = PanelElementKind.PilotLamp, SubjectArray = PanelSubjectArray.Ats, SubjectIndex = 19, DaytimeImagePath = @"C:\p\lamp.png", Source = 5 },
                new PanelElementInfo { Kind = PanelElementKind.PilotLamp, SubjectArray = PanelSubjectArray.Other, DaytimeImagePath = @"C:\p\LAMP.png", Source = 2 },
                // BveEx の側で配列が分かった部品は、同じ配列の節とだけ結びます (BcPressure の針は mr の節とは結びません)。
                new PanelElementInfo { Kind = PanelElementKind.Needle, SubjectArray = PanelSubjectArray.BcPressure, DaytimeImagePath = @"C:\p\needle.png", Source = -1 },
                // 画像の無い DigitalGauge は、種類と Subject と位置で結びます。
                new PanelElementInfo { Kind = PanelElementKind.DigitalGauge, SubjectArray = PanelSubjectArray.BcPressure, HasLocation = true, X = 100, Y = 100, Source = 11 },
            };

            PanelMatch match = PanelElementMatcher.Match(file, elements);
            Assert.Equal(0, match.ElementOf(file.FindElement(2)));
            Assert.Equal(1, match.ElementOf(file.FindElement(1)));
            Assert.Equal(-1, match.ElementOf(file.FindElement(3)));
            Assert.Equal(3, match.ElementOf(file.FindElement(4)));
            Assert.Equal(new[] { 2 }, match.UnmatchedElements);
            Assert.Equal(new[] { file.FindElement(3) }, match.UnmatchedSections);
        }

        [Fact]
        public void UnknownKindStillBinds()
        {
            // BveEx の側で部品の種類が分からなくても (null)、Subject と画像で結びます。
            PanelFile file = Panel(Kq600Text, Kq600Panel);
            List<PanelElementInfo> elements = ElementsOf(file);
            foreach (PanelElementInfo element in elements) element.Kind = null;

            PanelMatch match = PanelElementMatcher.Match(file, elements);
            AllBoundToTheirOwnSection(file, elements, match);
            Assert.Equal(8, match.MatchedCount);   // [This] に絵が無いので、背景の部品はありません。
        }

        [Fact]
        public void WithoutFileOrElementsNothingIsBound()
        {
            PanelFile file = Panel(Kq1000Text, Kq1000Panel);
            PanelMatch noElements = PanelElementMatcher.Match(file, null);
            Assert.Equal(0, noElements.MatchedCount);
            Assert.Equal(-1, noElements.ElementOf(file.FindElement(1)));
            Assert.Equal(8, noElements.UnmatchedSections.Count);

            List<PanelElementInfo> elements = ElementsOf(file);
            PanelMatch noFile = PanelElementMatcher.Match(null, elements);
            Assert.Null(noFile.SectionOf(0));
            Assert.Equal(elements.Count, noFile.UnmatchedElements.Count);
        }
    }
}
