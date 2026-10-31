using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    public class StationNameTests : ProfileTestBase
    {
        [Theory]
        // 末尾の括弧書きを除いた名前でも比べます (KTKH は「押上(A20)」、都営浅草線・京急本線 は「押上」)。
        [InlineData("押上", "押上", true)]
        [InlineData("押上", "押上(A20)", true)]
        [InlineData("押上", "押上 (A20)", true)]
        [InlineData("大門", "大門（A09）", true)]
        [InlineData("品川", "品川(KK01)", true)]
        [InlineData("品川(KK01)", "品川(KK01)", true)]
        // 名前の一部では当たりません。
        [InlineData("泉岳寺", "泉岳寺引上げ線", false)]
        [InlineData("泉岳寺", "泉岳寺(A07)", true)]
        [InlineData("浅草", "浅草橋", false)]
        [InlineData("浅草", "浅草橋(A16)", false)]
        [InlineData("馬込", "西馬込", false)]
        [InlineData("馬込", "馬込(A02)", true)]
        [InlineData("品川", "北品川(KK02)", false)]
        // 空港線の駅はマップによって名前が違うので、* で書きます。
        [InlineData("羽空*", "羽空国際", true)]
        [InlineData("羽田*", "羽田空港", true)]
        [InlineData("羽田*", "羽田国際(KK17)", true)]
        [InlineData("羽田*", "羽空国際", false)]
        [InlineData("馬込車両検修場*", "馬込車両検修場", true)]
        [InlineData("天空橋", "天空橋(KK16)", true)]
        // 停車場リストの 1 列目のキーとは比べません。
        [InlineData("A20", "押上(A20)", false)]
        [InlineData("tokyo", "Tokyo", true)]
        public void MatchesWholeNameOrNameWithoutBracket(string pattern, string station, bool expected)
        {
            Assert.Equal(expected, StationMatcher.Matches(pattern, station));
        }

        [Theory]
        // ほかの路線の停車場リストにある書き方です。空白と全角・半角の違いは比べません。
        [InlineData("目黒", "目　黒", true)]        // 東急目黒線
        [InlineData("不動前", "不 動 前", true)]
        [InlineData("西新", "西　新", true)]        // 福岡市営地下鉄
        [InlineData("新", "西　新", false)]
        [InlineData("目黒", "中目黒", false)]           // 日比谷線
        [InlineData("品川", "品  川(1)", true)]
        [InlineData("新前橋", "新 前 橋", true)]
        [InlineData("留置線", "留置線( ６ )", true)]
        [InlineData("丸亀2", "丸　亀２", true)]
        [InlineData("JR俊徳道", "ＪＲ俊徳道", true)]
        [InlineData("明治神宮前", "明治神宮前<原宿>", true)]  // 副都心線
        [InlineData("原宿", "明治神宮前<原宿>", false)]
        [InlineData("成増", "成　増 [3]", true)]
        [InlineData("目 黒", "目黒", true)]
        public void IgnoresSpacesAndWidthInStationNames(string pattern, string station, bool expected)
        {
            Assert.Equal(expected, StationMatcher.Matches(pattern, station));
        }

        [Fact]
        public void BaseNameDropsTrailingBracketOnly()
        {
            Assert.Equal("押上", StationMatcher.BaseName("押上(A20)"));
            Assert.Equal("大門", StationMatcher.BaseName(" 大門（A09） "));
            Assert.Equal("大門", StationMatcher.BaseName("大門(A09）"));
            Assert.Equal("明治神宮前", StationMatcher.BaseName("明治神宮前<原宿>"));
            Assert.Equal("成　増", StationMatcher.BaseName("成　増 [3]"));
            Assert.Equal("泉岳寺引上げ線", StationMatcher.BaseName("泉岳寺引上げ線"));
            Assert.Equal("(仮)", StationMatcher.BaseName("(仮)"));
            Assert.Equal("【小　　林】", StationMatcher.BaseName("【小　　林】"));
            Assert.Equal("A(B)C", StationMatcher.BaseName("A(B)C"));
        }

        [Fact]
        public void KeyRemovesSpacesAndFoldsWidth()
        {
            Assert.Equal("丸亀2", StationMatcher.Key("丸　亀２"));
            Assert.Equal("品川(1)", StationMatcher.Key("品  川（1）"));
            Assert.Equal("押上", StationMatcher.Key("押上"));
            Assert.Equal(string.Empty, StationMatcher.Key(null));
        }

        [Fact]
        public void SuggestsNearestStation()
        {
            string[] names = { "泉岳寺(A07)", "品川(KK01)", "北品川(KK02)", "新馬場(KK03)", "西馬込(A01)" };

            Assert.Equal("品川(KK01)", StationMatcher.Suggest("品川駅", names));
            Assert.Equal("西馬込(A01)", StationMatcher.Suggest("西馬込駅", names));
            Assert.Equal("泉岳寺(A07)", StationMatcher.Suggest("泉岳時", names));
            Assert.Equal("新馬場(KK03)", StationMatcher.Suggest("新馬場*", names));
            Assert.Null(StationMatcher.Suggest("羽田空港", names));
            Assert.Null(StationMatcher.Suggest("", names));
            Assert.Equal("武蔵小山", StationMatcher.Suggest("武蔵小山駅", new[] { "目　黒", "武蔵小山", "西 小 山" }));
            Assert.Equal("西 小 山", StationMatcher.Suggest("西小山駅", new[] { "目　黒", "武蔵小山", "西 小 山" }));
        }

        [Fact]
        public void NullInputsDoNotMatch()
        {
            Assert.False(StationMatcher.Matches(null, "押上"));
            Assert.False(StationMatcher.Matches("押上", null));
            Assert.Null(StationMatcher.Suggest("押上", null));
        }
    }
}
