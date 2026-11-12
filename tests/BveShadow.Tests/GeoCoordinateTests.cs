using System;
using System.Collections.Generic;

using BveShadow.Core.Profile;
using BveShadow.Core.Sun;

using Xunit;

namespace BveShadow.Tests
{
    public class GeoCoordinateTests
    {
        // 路線の指定に「X = …;」と書いたときの値の並びです。字句と構文の段を通すので、囲まずに書ける形かどうかも確かめられます。
        internal static List<ProfileValue> Values(string source)
        {
            var diag = new ProfileDiagnostics();
            ProfileNode root = ProfileParser.Parse(ProfileLexer.Tokenize("X = " + source + ";", "t.txt", diag), "t.txt", diag);
            Assert.True(root != null, source + " → " + (diag.Messages.Count > 0 ? diag.Messages[0].Text : ""));
            return root.Children[0].Values;
        }

        private static ProfileValue Value(string source)
        {
            List<ProfileValue> values = Values(source);
            Assert.Single(values);
            return values[0];
        }

        private static double Latitude(string source)
        {
            Assert.True(GeoCoordinate.TryParse(Value(source), CoordinateAxis.Latitude, out double degrees, out CoordinateNote note, out string error), source + " → " + error);
            Assert.Null(note.Warning);
            Assert.Null(note.Info);
            return degrees;
        }

        private static double Longitude(string source)
        {
            Assert.True(GeoCoordinate.TryParse(Value(source), CoordinateAxis.Longitude, out double degrees, out _, out string error), source + " → " + error);
            return degrees;
        }

        private static string LatitudeError(string source)
        {
            Assert.False(GeoCoordinate.TryParse(Value(source), CoordinateAxis.Latitude, out _, out _, out string error), source);
            return error;
        }

        private static string LongitudeError(string source)
        {
            Assert.False(GeoCoordinate.TryParse(Value(source), CoordinateAxis.Longitude, out _, out _, out string error), source);
            return error;
        }

        private static string PairError(string source)
        {
            List<ProfileValue> values = Values(source);
            Assert.Equal(2, values.Count);
            Assert.False(GeoCoordinate.TryParsePair(values[0], values[1], out _, out _, out _, out string error), source);
            return error;
        }

        [Theory]
        // 小数と、北緯の印 (後ろ、前、漢字)。
        [InlineData("35.6812")]
        [InlineData("35.6812N")]
        [InlineData("35.6812n")]
        [InlineData("\"35.6812\"")]
        [InlineData("\"35.6812 N\"")]
        [InlineData("\"N35.6812\"")]
        [InlineData("\"N 35.6812\"")]
        [InlineData("\"+35.6812\"")]
        [InlineData("\"北緯35.6812\"")]
        [InlineData("\"北緯 35.6812 度\"")]
        [InlineData("\"35.6812度\"")]
        [InlineData("\"35.6812°N\"")]
        // 度分秒。単位の書き方ごと。
        [InlineData("\"35°40′52.32″N\"")]
        [InlineData("\"35°40′52.32″\"")]
        [InlineData("\"35°40'52.32''\"")]
        [InlineData("\"35º40’52.32”\"")]
        [InlineData("\"35˚ 40′ 52.32″\"")]
        [InlineData("\"35度40分52.32秒\"")]
        [InlineData("\"北緯35度40分52.32秒\"")]
        [InlineData("\"35d40m52.32s\"")]
        [InlineData("\"35D40M52.32S\"")]
        [InlineData("\"N35d40m52.32s\"")]
        // 空白で区切った形。
        [InlineData("\"35 40 52.32\"")]
        [InlineData("\"35 40 52.32 N\"")]
        [InlineData("\"N 35 40 52.32\"")]
        // 度と分だけ (52.32 秒 = 0.872 分)。
        [InlineData("\"35°40.872′\"")]
        [InlineData("\"35 40.872\"")]
        [InlineData("\"35度40.872分\"")]
        // 全角。
        [InlineData("\"３５°４０′５２．３２″\"")]
        [InlineData("\"３５．６８１２\"")]
        [InlineData("\"３５．６８１２Ｎ\"")]
        [InlineData("\"35　40　52.32\"")]
        public void EveryAcceptedFormGivesTheSameValue(string source)
        {
            Assert.Equal(35.6812, Latitude(source), 9);
        }

        [Theory]
        [InlineData("-33.8688")]
        [InlineData("33.8688S")]
        [InlineData("\"S33.8688\"")]
        [InlineData("\"南緯33.8688\"")]
        [InlineData("\"-33.8688\"")]
        [InlineData("\"−33.8688\"")]
        [InlineData("\"ー33.8688\"")]
        [InlineData("\"33°52′7.68″S\"")]
        [InlineData("\"南緯33度52分7.68秒\"")]
        [InlineData("\"33 52 7.68 S\"")]
        public void SouthernLatitudesAreNegative(string source)
        {
            Assert.Equal(-33.8688, Latitude(source), 9);
        }

        [Theory]
        [InlineData("139.7671", 139.7671)]
        [InlineData("139.7671E", 139.7671)]
        [InlineData("\"E139.7671\"", 139.7671)]
        [InlineData("\"東経139.7671\"", 139.7671)]
        [InlineData("\"139°46′1.56″E\"", 139.7671)]
        [InlineData("\"東経139度46分1.56秒\"", 139.7671)]
        [InlineData("-151.2093", -151.2093)]
        [InlineData("151.2093W", -151.2093)]
        [InlineData("\"W151.2093\"", -151.2093)]
        [InlineData("\"西経151.2093\"", -151.2093)]
        [InlineData("\"西経151度12分33.48秒\"", -151.2093)]
        [InlineData("180", 180.0)]
        [InlineData("-180", -180.0)]
        [InlineData("0", 0.0)]
        [InlineData("\".5\"", 0.5)]
        public void Longitudes(string source, double expected)
        {
            Assert.Equal(expected, Longitude(source), 9);
        }

        [Fact]
        public void PolesAreAcceptedAndJustBeyondIsNot()
        {
            Assert.Equal(90, Latitude("90"));
            Assert.Equal(-90, Latitude("-90"));
            Assert.Equal(-90, Latitude("90S"));
            Assert.Equal(90, Latitude("\"90°0′0″N\""));
            Assert.Equal("緯度は −90〜90 度で書きます (『90.0001』)。", LatitudeError("90.0001"));
            Assert.Equal("緯度は −90〜90 度で書きます (『-90.0001』)。", LatitudeError("-90.0001"));
            Assert.Equal("緯度は −90〜90 度で書きます (『95』)。", LatitudeError("95"));
            Assert.Equal("緯度は −90〜90 度で書きます (『90°0′1″』)。", LatitudeError("\"90°0′1″\""));
        }

        [Fact]
        public void ErrorMessages()
        {
            // 小数は最後の数にだけ。
            Assert.Equal("『35.5度20分』は読めません。小数は最後の数 (秒か分) にだけ付けます。", LatitudeError("\"35.5度20分\""));
            Assert.Equal("『35 40.5 20』は読めません。小数は最後の数 (秒か分) にだけ付けます。", LatitudeError("\"35 40.5 20\""));

            // 分と秒は 60 未満。
            Assert.Equal("分と秒は 60 より小さい数で書きます (『35度75分』)。", LatitudeError("\"35度75分\""));
            Assert.Equal("分と秒は 60 より小さい数で書きます (『35°40′60″』)。", LatitudeError("\"35°40′60″\""));

            // 符号と向きの印の両方。
            Assert.Equal("『-35S』は符号と南緯 (北緯) の両方があり、向きが決まりません。どちらか一方で書きます。", LatitudeError("-35S"));
            Assert.Equal("『-35 北緯』は符号と北緯 (南緯) の両方があり、向きが決まりません。どちらか一方で書きます。", LatitudeError("\"-35 北緯\""));
            Assert.Equal("『-139.7E』は符号と東経 (西経) の両方があり、向きが決まりません。どちらか一方で書きます。", LongitudeError("-139.7E"));
            Assert.Equal("『W-139.7』は符号と西経 (東経) の両方があり、向きが決まりません。どちらか一方で書きます。", LongitudeError("\"W-139.7\""));

            // 向きの印を 2 回。
            Assert.Equal("『N35.6N』は北緯・南緯を 2 回書いています。", LatitudeError("\"N35.6N\""));
            Assert.Equal("『北緯35.6S』は北緯・南緯を 2 回書いています。", LatitudeError("\"北緯35.6S\""));
            Assert.Equal("『E139.7W』は東経・西経を 2 回書いています。", LongitudeError("\"E139.7W\""));
            Assert.Equal("『N35.6E』は北緯・南緯と東経・西経の両方を書いています。", LatitudeError("\"N35.6E\""));

            // 読めない形。
            const string latitudeExamples = "書き方の例: 35.6812 / 35.6812N / \"北緯35度40分52秒\" / \"35 40 52.3\"。";
            const string longitudeExamples = "書き方の例: 139.7671 / 139.7671E / \"東経139度46分2秒\" / \"139 46 1.6\"。";
            Assert.Equal("『35°40』を緯度として読めません。" + latitudeExamples, LatitudeError("\"35°40\""));
            Assert.Equal("『東京』を緯度として読めません。" + latitudeExamples, LatitudeError("\"東京\""));
            Assert.Equal("『』を緯度として読めません。" + latitudeExamples, LatitudeError("\"\""));
            Assert.Equal("『35 40 52 10』を緯度として読めません。" + latitudeExamples, LatitudeError("\"35 40 52 10\""));
            Assert.Equal("『35.68.1』を緯度として読めません。" + latitudeExamples, LatitudeError("\"35.68.1\""));
            Assert.Equal("『north』を緯度として読めません。" + latitudeExamples, LatitudeError("north"));
            Assert.Equal("『9-11』を緯度として読めません。" + latitudeExamples, LatitudeError("9-11"));
            Assert.Equal("『139度46』を経度として読めません。" + longitudeExamples, LongitudeError("\"139度46\""));
            Assert.Equal("『abc』を経度として読めません。" + longitudeExamples, LongitudeError("\"abc\""));

            // 囲まずに書いた数の後ろの、知らない英字。
            Assert.Equal("『35.68X』の X は読めません。北緯・南緯は N / S、東経・西経は E / W で書きます。", LatitudeError("35.68X"));
            Assert.Equal("『139.7km』の km は読めません。北緯・南緯は N / S、東経・西経は E / W で書きます。", LongitudeError("139.7km"));

            // 軸の取り違え (1 つだけ書く欄)。
            Assert.Equal("『139.7E』は経度のようです。緯度は N / S か 北緯・南緯 で書きます。", LatitudeError("139.7E"));
            Assert.Equal("『35.6N』は緯度のようです。経度は E / W か 東経・西経 で書きます。", LongitudeError("35.6N"));

            // 経度の範囲。
            Assert.Equal("経度は −180〜180 度で書きます (『400』)。", LongitudeError("400"));
            Assert.Equal("経度は −180〜180 度で書きます (『-360.5』)。", LongitudeError("-360.5"));
        }

        [Fact]
        public void LongitudeBeyond180IsNormalizedWithANote()
        {
            Assert.True(GeoCoordinate.TryParse(Value("200"), CoordinateAxis.Longitude, out double degrees, out CoordinateNote note, out _));
            Assert.Equal(-160, degrees, 9);
            Assert.Equal("経度 200 度を −160 度 (西経 160 度) として読みました。", note.Info);
            Assert.Null(note.Warning);

            Assert.True(GeoCoordinate.TryParse(Value("-200.5"), CoordinateAxis.Longitude, out degrees, out note, out _));
            Assert.Equal(159.5, degrees, 9);
            Assert.Equal("経度 −200.5 度を 159.5 度 (東経 159.5 度) として読みました。", note.Info);

            Assert.True(GeoCoordinate.TryParse(Value("360"), CoordinateAxis.Longitude, out degrees, out note, out _));
            Assert.Equal(0, degrees, 9);
            Assert.NotNull(note.Info);

            Assert.True(GeoCoordinate.TryParse(Value("200E"), CoordinateAxis.Longitude, out degrees, out note, out _));
            Assert.Equal(-160, degrees, 9);

            Assert.Equal(180, GeoCoordinate.NormalizeLongitude(180));
            Assert.Equal(180, GeoCoordinate.NormalizeLongitude(-180));
            Assert.Equal(180, GeoCoordinate.NormalizeLongitude(540));
            Assert.Equal(-179.9, GeoCoordinate.NormalizeLongitude(180.1), 9);
        }

        [Fact]
        public void PairIsLatitudeThenLongitude()
        {
            List<ProfileValue> values = Values("35.7106, 139.8128");
            Assert.True(GeoCoordinate.TryParsePair(values[0], values[1], out double latitude, out double longitude, out CoordinateNote note, out string error), error);
            Assert.Equal(35.7106, latitude, 9);
            Assert.Equal(139.8128, longitude, 9);
            Assert.Null(note.Warning);
            Assert.Null(note.Info);

            // 南半球と西半球。
            values = Values("-33.8688, 151.2093");
            Assert.True(GeoCoordinate.TryParsePair(values[0], values[1], out latitude, out longitude, out note, out error), error);
            Assert.Equal(-33.8688, latitude, 9);
            Assert.Equal(151.2093, longitude, 9);

            values = Values("\"南緯18度8分\", \"西経178度26分\"");
            Assert.True(GeoCoordinate.TryParsePair(values[0], values[1], out latitude, out longitude, out note, out error), error);
            Assert.Equal(-(18 + 8 / 60.0), latitude, 9);
            Assert.Equal(-(178 + 26 / 60.0), longitude, 9);

            // 経度の直しの知らせは、組でも添えます。
            values = Values("-17.7, 182.5");
            Assert.True(GeoCoordinate.TryParsePair(values[0], values[1], out latitude, out longitude, out note, out error), error);
            Assert.Equal(-177.5, longitude, 9);
            Assert.Equal("経度 182.5 度を −177.5 度 (西経 177.5 度) として読みました。", note.Info);
        }

        [Fact]
        public void PairIsSwappedWhenTheHemisphereLettersSaySo()
        {
            const string swapped = "緯度と経度が逆の順に書かれていたので入れ替えました (1 つ目は緯度、2 つ目は経度です)。";

            List<ProfileValue> values = Values("139.7671E, 35.6812N");
            Assert.True(GeoCoordinate.TryParsePair(values[0], values[1], out double latitude, out double longitude, out CoordinateNote note, out string error), error);
            Assert.Equal(35.6812, latitude, 9);
            Assert.Equal(139.7671, longitude, 9);
            Assert.Equal(swapped, note.Warning);

            values = Values("\"西経151度12分\", \"南緯33度52分\"");
            Assert.True(GeoCoordinate.TryParsePair(values[0], values[1], out latitude, out longitude, out note, out error), error);
            Assert.Equal(-(33 + 52 / 60.0), latitude, 9);
            Assert.Equal(-(151 + 12 / 60.0), longitude, 9);
            Assert.Equal(swapped, note.Warning);

            // 片方にしか印が無いときは入れ替えず、どちらが違うかを知らせます。
            Assert.Equal("1 つ目は緯度です。『139.7E』は経度のようです。", PairError("139.7E, 35.6"));
            Assert.Equal("2 つ目は経度です。『35.6N』は緯度のようです。", PairError("139.7, 35.6N"));
            Assert.Equal("2 つ目は経度です。『35.6N』は緯度のようです。", PairError("35.6N, 35.6N"));
        }

        [Fact]
        public void PairLatitudeOutOfRange()
        {
            // 印が無く、2 つ目が緯度に収まるなら、逆の順だと知らせます (入れ替えはしません)。
            Assert.Equal("緯度は −90〜90 度です。『139.76, 35.68』は緯度と経度が逆の順のようです (1 つ目が緯度)。", PairError("139.76, 35.68"));
            Assert.Equal("緯度は −90〜90 度です。『-151.2, -33.9』は緯度と経度が逆の順のようです (1 つ目が緯度)。", PairError("-151.2, -33.9"));
            // そうでなければ、範囲だけを知らせます。
            Assert.Equal("緯度は −90〜90 度で書きます (『95』)。", PairError("95, 139.7"));
            Assert.Equal("緯度は −90〜90 度で書きます (『95N』)。", PairError("95N, 20E"));

            // 1 つずつの間違いは、組でも同じ文です。
            Assert.Equal("分と秒は 60 より小さい数で書きます (『35度75分』)。", PairError("\"35度75分\", 139.7"));
            Assert.Equal("経度は −180〜180 度で書きます (『400』)。", PairError("35.6, 400"));
            Assert.Equal("『-139.7E』は符号と東経 (西経) の両方があり、向きが決まりません。どちらか一方で書きます。", PairError("35.6, -139.7E"));
            Assert.StartsWith("『東』を経度として読めません。", PairError("35.6, \"東\""));
        }

        [Theory]
        [InlineData("35.68, 139.76", "35.68", "139.76")]
        [InlineData("35.68,139.76", "35.68", "139.76")]
        [InlineData("35.68，139.76", "35.68", "139.76")]
        [InlineData("35.68、 139.76", "35.68", "139.76")]
        [InlineData("35.68 139.76", "35.68", "139.76")]
        [InlineData("-33.8688 151.2093", "-33.8688", "151.2093")]
        [InlineData("35°40′52″N 139°46′2″E", "35°40′52″N", "139°46′2″E")]
        [InlineData("35 40 52 N 139 46 2 E", "35 40 52 N", "139 46 2 E")]
        [InlineData("35 40 52 139 46 2", "35 40 52", "139 46 2")]
        [InlineData("N35.68 E139.76", "N35.68", "E139.76")]
        [InlineData("北緯35度40分52秒 東経139度46分2秒", "北緯35度40分52秒", "東経139度46分2秒")]
        [InlineData(" 35.68 ,  139.76 ", "35.68", "139.76")]
        public void SplitsAPairCopiedFromAMap(string text, string first, string second)
        {
            Assert.True(GeoCoordinate.TrySplitPair(text, out string gotFirst, out string gotSecond), text);
            Assert.Equal(first, gotFirst);
            Assert.Equal(second, gotSecond);
            Assert.True(GeoCoordinate.TryParsePair(gotFirst, gotSecond, out double latitude, out double longitude, out _, out string error), error);
            Assert.InRange(latitude, -90, 90);
            Assert.InRange(longitude, -180, 180);
        }

        [Theory]
        [InlineData("35.68")]
        [InlineData("35.68, 139.76, 12")]
        [InlineData("35.68,")]
        [InlineData(", 139.76")]
        [InlineData("")]
        [InlineData("東京 大阪")]
        // 分け方が 1 通りに決まらないもの。
        [InlineData("35 40 30 20")]
        public void RejectsWhatIsNotOnePair(string text)
        {
            Assert.False(GeoCoordinate.TrySplitPair(text, out _, out _), text);
        }

        [Fact]
        public void TwoValuePointFormReadsTheQuotedPair()
        {
            Assert.True(GeoCoordinate.TrySplitPair("35.68, 139.76", out string first, out string second));
            Assert.True(GeoCoordinate.TryParsePair(first, second, out double latitude, out double longitude, out _, out _));
            Assert.Equal(35.68, latitude, 9);
            Assert.Equal(139.76, longitude, 9);

            // 逆の順は、文字列の組でも同じ知らせです。
            Assert.True(GeoCoordinate.TrySplitPair("139.76, 35.68", out first, out second));
            Assert.False(GeoCoordinate.TryParsePair(first, second, out _, out _, out _, out string error));
            Assert.Equal("緯度は −90〜90 度です。『139.76, 35.68』は緯度と経度が逆の順のようです (1 つ目が緯度)。", error);
        }

        [Fact]
        public void DescribesForMessages()
        {
            Assert.Equal("北緯 35.6602、東経 139.7512", GeoCoordinate.Describe(35.6602, 139.7512));
            Assert.Equal("南緯 33.8688、西経 151.2093", GeoCoordinate.Describe(-33.8688, -151.2093));
        }
    }

    public class UtcOffsetTests
    {
        private static double Hours(string source)
        {
            ProfileValue value = GeoCoordinateTests.Values(source)[0];
            Assert.True(UtcOffset.TryParse(value, out double hours, out string info, out string error), source + " → " + error);
            Assert.Null(info);
            return hours;
        }

        private static string Error(string source)
        {
            ProfileValue value = GeoCoordinateTests.Values(source)[0];
            Assert.False(UtcOffset.TryParse(value, out _, out _, out string error), source);
            return error;
        }

        [Theory]
        [InlineData("9", 9.0)]
        [InlineData("-3", -3.0)]
        [InlineData("5.5", 5.5)]
        [InlineData("0", 0.0)]
        [InlineData("-12", -12.0)]
        [InlineData("14", 14.0)]
        [InlineData("12.75", 12.75)]
        [InlineData("\"9\"", 9.0)]
        [InlineData("\"+9\"", 9.0)]
        [InlineData("\"-3\"", -3.0)]
        [InlineData("\"UTC+9\"", 9.0)]
        [InlineData("\"utc + 9\"", 9.0)]
        [InlineData("\"UTC-3\"", -3.0)]
        [InlineData("\"UTC-03:00\"", -3.0)]
        [InlineData("\"+5:30\"", 5.5)]
        [InlineData("\"UTC+5:30\"", 5.5)]
        [InlineData("\"UTC+05:45\"", 5.75)]
        [InlineData("\"GMT+8\"", 8.0)]
        [InlineData("\"GMT-9:30\"", -9.5)]
        [InlineData("\"UTC+5.5\"", 5.5)]
        [InlineData("\"UTC\"", 0.0)]
        [InlineData("\"GMT\"", 0.0)]
        [InlineData("\"ＵＴＣ＋９\"", 9.0)]
        [InlineData("\"UTC−3\"", -3.0)]
        [InlineData("\"13:00\"", 13.0)]
        public void ParseForms(string source, double expected)
        {
            Assert.Equal(expected, Hours(source), 9);
        }

        [Fact]
        public void Errors()
        {
            const string how = "TimeZone は UTC との差を時間で書きます (例: TimeZone = 9; TimeZone = \"UTC+5:30\";)。";
            Assert.Equal(how, Error("\"JST\""));
            Assert.Equal(how, Error("\"UTC9\""));
            Assert.Equal(how, Error("\"UTC+\""));
            Assert.Equal(how, Error("\"+5:3\""));
            Assert.Equal(how, Error("\"+5:75\""));
            Assert.Equal(how, Error("\"9時間\""));
            Assert.Equal(how, Error("\"\""));
            Assert.Equal(how, Error("\"9.\""));
            Assert.Equal(how, Error("9h"));
            Assert.Equal(how, Error("JST"));
            Assert.Equal(how, Error("9-11"));

            Assert.Equal("TimeZone は −12〜+14 時間です (『15』)。", Error("15"));
            Assert.Equal("TimeZone は −12〜+14 時間です (『-12.5』)。", Error("-12.5"));
            Assert.Equal("TimeZone は −12〜+14 時間です (『UTC+15』)。", Error("\"UTC+15\""));
            Assert.Equal("TimeZone は −12〜+14 時間です (『135』)。", Error("135"));
        }

        [Fact]
        public void OffsetsOffTheQuarterHourAreUsedWithANote()
        {
            ProfileValue value = GeoCoordinateTests.Values("5.4")[0];
            Assert.True(UtcOffset.TryParse(value, out double hours, out string info, out string error));
            Assert.Equal(5.4, hours, 9);
            Assert.Equal("TimeZone の『5.4』は 15 分刻みではありません。そのまま使います。", info);
            Assert.Null(error);

            Assert.True(UtcOffset.TryParse("+5:20", out hours, out info, out error));
            Assert.Equal(5 + 20 / 60.0, hours, 9);
            Assert.Equal("TimeZone の『+5:20』は 15 分刻みではありません。そのまま使います。", info);

            // 15 分刻みなら知らせません。
            Assert.True(UtcOffset.TryParse("+5:45", out hours, out info, out error));
            Assert.Null(info);
        }

        [Theory]
        // 東京、石垣 (経度 ÷ 15 を丸めると 8 になる所)、与那国、札幌、ソウル。
        [InlineData(35.68, 139.77, 9.0)]
        [InlineData(24.34, 124.16, 9.0)]
        [InlineData(24.47, 123.00, 9.0)]
        [InlineData(43.06, 141.35, 9.0)]
        [InlineData(37.57, 126.98, 9.0)]
        // 上海、台北、香港、ウルムチ (国の標準時は +8)、ラサ。
        [InlineData(31.23, 121.47, 8.0)]
        [InlineData(25.03, 121.57, 8.0)]
        [InlineData(22.32, 114.17, 8.0)]
        [InlineData(43.83, 87.62, 8.0)]
        [InlineData(29.65, 91.10, 8.0)]
        // ムンバイ、デリー、コルカタ。
        [InlineData(19.08, 72.88, 5.5)]
        [InlineData(28.61, 77.21, 5.5)]
        [InlineData(22.57, 88.36, 5.5)]
        // パリ、ベルリン、マドリード、ローマ。
        [InlineData(48.86, 2.35, 1.0)]
        [InlineData(52.52, 13.40, 1.0)]
        [InlineData(40.42, -3.70, 1.0)]
        [InlineData(41.90, 12.50, 1.0)]
        // ロンドン、ダブリン、リスボン。
        [InlineData(51.51, -0.13, 0.0)]
        [InlineData(53.35, -6.26, 0.0)]
        [InlineData(38.72, -9.14, 0.0)]
        // 表に無い所は経度から: ジャカルタ、シドニー、ニューヨーク、サンフランシスコ、フィジー、ホノルル。
        [InlineData(-6.21, 106.85, 7.0)]
        [InlineData(-33.87, 151.21, 10.0)]
        [InlineData(40.71, -74.01, -5.0)]
        [InlineData(37.77, -122.42, -8.0)]
        [InlineData(-18.14, 178.44, 12.0)]
        [InlineData(21.31, -157.86, -11.0)]
        // 中国の東北 (日本の四角に入っていた所): ハルビン、長春、瀋陽、大連。北朝鮮の平壌。
        [InlineData(45.75, 126.65, 8.0)]
        [InlineData(43.88, 125.32, 8.0)]
        [InlineData(41.80, 123.43, 8.0)]
        [InlineData(38.91, 121.60, 8.0)]
        [InlineData(39.03, 125.75, 9.0)]
        // インドシナ (中国の四角に入っていた所): ハノイ、ハイフォン、バンコク、チェンマイ、ビエンチャン。中国側の南寧、昆明、海南島。
        [InlineData(21.03, 105.85, 7.0)]
        [InlineData(20.84, 106.69, 7.0)]
        [InlineData(13.76, 100.50, 7.0)]
        [InlineData(18.79, 98.98, 7.0)]
        [InlineData(17.97, 102.63, 7.0)]
        [InlineData(22.82, 108.32, 8.0)]
        [InlineData(25.04, 102.71, 8.0)]
        [InlineData(18.25, 109.51, 8.0)]
        // 中央アジア: アルマトイ、アスタナ、タシケント、ドゥシャンベ、ビシュケク・オシ (キルギス +6)。新疆のカシュガルとイーニン。
        [InlineData(43.24, 76.95, 5.0)]
        [InlineData(51.17, 71.45, 5.0)]
        [InlineData(41.30, 69.24, 5.0)]
        [InlineData(38.56, 68.78, 5.0)]
        [InlineData(42.87, 74.60, 6.0)]
        [InlineData(40.53, 72.80, 6.0)]
        [InlineData(39.47, 75.99, 8.0)]
        [InlineData(43.92, 81.32, 8.0)]
        // インドの周り: ダッカ、チッタゴン、シレット (+6)、アガルタラ (インド)、ヤンゴン・マンダレー (+6:30)、ポートブレア (インド)、
        // カトマンズ (+5:45)、ティンプー (+6)、ラホール・カラチ・イスラマバード (+5)、アムリトサル・レー (インド)、カブール (+4:30)。
        [InlineData(23.81, 90.41, 6.0)]
        [InlineData(22.36, 91.78, 6.0)]
        [InlineData(24.90, 91.87, 6.0)]
        [InlineData(23.83, 91.28, 5.5)]
        [InlineData(16.87, 96.20, 6.5)]
        [InlineData(21.97, 96.08, 6.5)]
        [InlineData(11.67, 92.72, 5.5)]
        [InlineData(27.72, 85.32, 5.75)]
        [InlineData(27.47, 89.64, 6.0)]
        [InlineData(31.55, 74.34, 5.0)]
        [InlineData(24.86, 67.00, 5.0)]
        [InlineData(33.69, 73.05, 5.0)]
        [InlineData(31.63, 74.87, 5.5)]
        [InlineData(34.17, 77.58, 5.5)]
        [InlineData(34.53, 69.17, 4.5)]
        // マレーシアとシンガポール (+8)。スマトラ島のメダンとドゥマイ、バタム島 (+7)。
        [InlineData(3.14, 101.69, 8.0)]
        [InlineData(1.29, 103.85, 8.0)]
        [InlineData(2.19, 102.25, 8.0)]
        [InlineData(1.55, 110.35, 8.0)]
        [InlineData(3.59, 98.67, 7.0)]
        [InlineData(1.67, 101.45, 7.0)]
        [InlineData(1.13, 104.05, 7.0)]
        // 日本の端: 稚内、函館、五島、小笠原、対馬。韓国の釜山と済州。
        [InlineData(45.42, 141.67, 9.0)]
        [InlineData(41.77, 140.73, 9.0)]
        [InlineData(32.70, 128.84, 9.0)]
        [InlineData(27.09, 142.19, 9.0)]
        [InlineData(34.20, 129.29, 9.0)]
        [InlineData(35.18, 129.08, 9.0)]
        [InlineData(33.50, 126.53, 9.0)]
        public void EstimatesFromTheSite(double latitude, double longitude, double expected)
        {
            Assert.Equal(expected, UtcOffset.Estimate(latitude, longitude));
        }

        [Fact]
        public void EstimateStaysInRangeEverywhere()
        {
            for (int latitude = -90; latitude <= 90; latitude += 3)
            {
                for (double longitude = -180; longitude <= 180; longitude += 2.5)
                {
                    double hours = UtcOffset.Estimate(latitude, longitude);
                    Assert.InRange(hours, UtcOffset.Min, UtcOffset.Max);
                }
            }
            // −180〜180 度の外の経度も、直してから見ます。
            Assert.Equal(9, UtcOffset.Estimate(35.68, 139.77 - 360));
            Assert.Equal(12, UtcOffset.Estimate(-18, 180));
            Assert.Equal(-12, UtcOffset.Estimate(-18, -179.9));
        }

        [Theory]
        [InlineData(9.0, "UTC+9")]
        [InlineData(5.5, "UTC+5:30")]
        [InlineData(-3.0, "UTC-3")]
        [InlineData(-9.5, "UTC-9:30")]
        [InlineData(0.0, "UTC+0")]
        [InlineData(5.75, "UTC+5:45")]
        public void Formats(double hours, string expected)
        {
            Assert.Equal(expected, UtcOffset.Format(hours));
        }
    }
}
