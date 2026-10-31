using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    public class PathPatternTests : ProfileTestBase
    {
        private const string Ktkh = "G:\\Documents\\BveTs\\Scenarios\\nanakuro\\KTKH\\";

        [Fact]
        public void NormalizeTrimsAndCollapsesSeparators()
        {
            // シナリオの「Route = nanakuro\KTKH\\1110K_MapC.txt」のような、続いた \ と末尾の空白です。
            Assert.Equal(Ktkh + "1110K_MapC.txt", PathPattern.Normalize("G:\\Documents\\BveTs\\Scenarios\\nanakuro\\KTKH\\\\1110K_MapC.txt"));
            Assert.Equal(Ktkh + "1054K_Map.txt", PathPattern.Normalize("  G:/Documents/BveTs/Scenarios/nanakuro/KTKH/1054K_Map.txt \t"));
            // .. は GetFullPath で解決します。
            Assert.Equal(Ktkh + "810H_Map.txt", PathPattern.Normalize(Ktkh + "..\\KTKH\\810H_Map.txt"));
            Assert.Null(PathPattern.Normalize(null));
        }

        [Fact]
        public void NormalizePatternDoesNotResolveAgainstCurrentFolder()
        {
            Assert.Equal("nanakuro\\KTKH\\1110K_MapC.txt", PathPattern.NormalizePattern(" nanakuro/KTKH\\\\1110K_MapC.txt "));
            Assert.Equal("\\\\server\\share\\a.txt", PathPattern.NormalizePattern("\\\\server\\\\share\\a.txt"));
        }

        [Theory]
        [InlineData("810H_Map_2.txt")]
        [InlineData("1110K_MapC.txt")]
        [InlineData("1682D_Map②.txt")]
        [InlineData("2124H_Map①.txt")]
        [InlineData("914D_MapB.txt")]
        [InlineData("810H_Map.txt")]
        public void MapWildcardMatchesAllMapVariants(string fileName)
        {
            Assert.True(PathPattern.MatchSuffix("nanakuro\\KTKH\\*_Map*.txt", Ktkh + fileName));
        }

        [Theory]
        [InlineData("810H_Map_2.txt", false)]
        [InlineData("914D_MapB.txt", false)]
        [InlineData("2124H_Map①.txt", false)]
        [InlineData("810H_Map.txt", true)]
        public void MapWithoutWildcardMissesVariants(string fileName, bool expected)
        {
            Assert.Equal(expected, PathPattern.MatchSuffix("nanakuro\\KTKH\\*_Map.txt", Ktkh + fileName));
        }

        [Fact]
        public void StructureListWildcardMatchesCircledNumber()
        {
            Assert.True(PathPattern.MatchSuffix("*_Structures*.csv", Ktkh + "1682D_Structures③.csv"));
            Assert.True(PathPattern.MatchSuffix("*_Structures*.csv", Ktkh + "1388K_Structures.csv"));
            Assert.False(PathPattern.MatchSuffix("*_Structures.csv", Ktkh + "1682D_Structures③.csv"));
        }

        [Fact]
        public void StarDoesNotCrossSeparators()
        {
            Assert.False(PathPattern.MatchSuffix("nanakuro\\*.txt", Ktkh + "810H_Map.txt"));
            Assert.False(PathPattern.MatchSuffix("KTKH*Map.txt", Ktkh + "810H_Map.txt"));
            Assert.True(PathPattern.MatchSuffix("nanakuro\\*\\810H_Map.txt", Ktkh + "810H_Map.txt"));
            Assert.True(PathPattern.MatchSuffix("*_Map*.txt", Ktkh + "810H_Map.txt"));
        }

        [Fact]
        public void ComparesSuffixSegmentsIgnoringCase()
        {
            Assert.True(PathPattern.MatchSuffix("NANAKURO\\ktkh\\*_map*.TXT", Ktkh + "810H_Map.txt"));
            Assert.True(PathPattern.MatchSuffix("nanakuro/KTKH/*_Map*.txt", Ktkh + "810H_Map.txt"));
            Assert.True(PathPattern.MatchSuffix("nanakuro\\KTKH\\\\810H_Map.txt ", Ktkh + "810H_Map.txt"));
            Assert.True(PathPattern.MatchSuffix("KEIKYU_mike\\wall\\ton\\*.x", "G:\\Documents\\BveTs\\Scenarios\\nanakuro\\structures\\KEIKYU_mike\\wall\\ton\\ton_light5.x"));
            Assert.False(PathPattern.MatchSuffix("other\\KTKH\\*_Map*.txt", Ktkh + "810H_Map.txt"));
            Assert.False(PathPattern.MatchSuffix("a\\b\\c\\d\\e\\f\\g\\h\\i.txt", "C:\\i.txt"));
        }

        [Fact]
        public void QuestionMarkMatchesOneCharacter()
        {
            Assert.True(PathPattern.MatchSuffix("810H_Map?2.txt", Ktkh + "810H_Map_2.txt"));
            Assert.False(PathPattern.MatchSuffix("810H_Map?.txt", Ktkh + "810H_Map.txt"));
            Assert.True(PathPattern.MatchWhole("Wall?19", "WallL19"));
        }

        [Fact]
        public void DriveLetterPatternComparesWholePath()
        {
            Assert.True(PathPattern.MatchSuffix(Ktkh + "810H_Map.txt", Ktkh + "810H_Map.txt"));
            Assert.True(PathPattern.MatchSuffix("g:\\documents\\BveTs\\Scenarios\\nanakuro\\*\\*_Map*.txt", Ktkh + "810H_Map.txt"));
            Assert.False(PathPattern.MatchSuffix("G:\\nanakuro\\KTKH\\810H_Map.txt", Ktkh + "810H_Map.txt"));
            Assert.False(PathPattern.MatchSuffix("G:\\Scenarios\\nanakuro\\KTKH\\810H_Map.txt", Ktkh + "810H_Map.txt"));
        }

        [Fact]
        public void FullWidthIsNotFolded()
        {
            Assert.False(PathPattern.MatchSuffix("ＫＴＫＨ\\*_Map*.txt", Ktkh + "810H_Map.txt"));
        }

        [Fact]
        public void DetectsParentSegment()
        {
            Assert.True(PathPattern.HasParentSegment("..\\structures\\ton.x"));
            Assert.True(PathPattern.HasParentSegment("a/../b.x"));
            Assert.False(PathPattern.HasParentSegment("a..b\\c.x"));
            Assert.False(PathPattern.HasParentSegment(".\\c.x"));
            // .. の部分は、整えた実際のパスには残らないので当たりません。
            Assert.False(PathPattern.MatchSuffix("..\\KTKH\\810H_Map.txt", PathPattern.Normalize(Ktkh + "810H_Map.txt")));
        }

        [Fact]
        public void EmptyInputsDoNotMatch()
        {
            Assert.False(PathPattern.MatchSuffix("", Ktkh + "810H_Map.txt"));
            Assert.False(PathPattern.MatchSuffix("*", null));
            Assert.False(PathPattern.MatchSuffix("\\", Ktkh + "810H_Map.txt"));
            Assert.False(PathPattern.MatchAnySuffix(null, Ktkh + "810H_Map.txt"));
            Assert.True(PathPattern.MatchAnySuffix(new[] { "x.txt", "810H_*.txt" }, Ktkh + "810H_Map.txt"));
        }

        [Fact]
        public void MatchWholeHandlesStarsAndCase()
        {
            Assert.True(PathPattern.MatchWhole("*", ""));
            Assert.True(PathPattern.MatchWhole("kasen*", "Kasen35"));
            Assert.True(PathPattern.MatchWhole("*light*", "ton_LIGHT5"));
            Assert.True(PathPattern.MatchWhole("a*b*c", "aXbYbZc"));
            Assert.False(PathPattern.MatchWhole("a*b*c", "aXbYbZ"));
            Assert.False(PathPattern.MatchWhole("light.dds", "light.dds.bak"));
        }
    }
}
