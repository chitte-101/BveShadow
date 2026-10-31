using System.Collections.Generic;
using System.Linq;
using System.Text;

using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    public class ProfileLexerTests : ProfileTestBase
    {
        private const string File = "test.txt";

        private static List<ProfileToken> Lex(string text, out ProfileDiagnostics diag)
        {
            diag = new ProfileDiagnostics();
            return ProfileLexer.Tokenize(text, File, diag);
        }

        private static List<ProfileToken> Lex(string text) => Lex(text, out _);

        private static string Kinds(IEnumerable<ProfileToken> tokens) => string.Join(" ", tokens.Select(t => t.Kind == TokenKind.End ? "End" : t.Text));

        // ---- 文字コード -----------------------------------------------------

        [Fact]
        public void DecodeFollowsUtf8Bom()
        {
            byte[] bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("Zone \"押上\"")).ToArray();
            string text = ProfileText.Decode(bytes, File, out string encoding, new ProfileDiagnostics());

            Assert.Equal(ProfileText.Utf8Bom, encoding);
            Assert.Equal("Zone \"押上\"", text);
        }

        [Fact]
        public void DecodeFollowsUtf16Bom()
        {
            byte[] little = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("押上")).ToArray();
            byte[] big = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("押上")).ToArray();

            Assert.Equal("押上", ProfileText.Decode(little, File, out string le, null));
            Assert.Equal(ProfileText.Utf16LE, le);
            Assert.Equal("押上", ProfileText.Decode(big, File, out string be, null));
            Assert.Equal(ProfileText.Utf16BE, be);
        }

        [Fact]
        public void DecodeReadsStrictUtf8WithoutBom()
        {
            string text = ProfileText.Decode(Encoding.UTF8.GetBytes("// 浅草線\nZone"), File, out string encoding, null);

            Assert.Equal(ProfileText.Utf8, encoding);
            Assert.Equal("// 浅草線\nZone", text);
        }

        [Fact]
        public void DecodeFallsBackToCp932()
        {
            // Shift_JIS の「浅草線」は UTF-8 として正しくないので、cp932 で読み直します。
            byte[] bytes = Encoding.GetEncoding(932).GetBytes("// 浅草線 地下\r\nStations = \"押上\";");
            var diag = new ProfileDiagnostics();
            string text = ProfileText.Decode(bytes, File, out string encoding, diag);

            Assert.Equal(ProfileText.ShiftJis, encoding);
            Assert.Equal("// 浅草線 地下\r\nStations = \"押上\";", text);
            Assert.Empty(diag.Messages);
        }

        [Fact]
        public void DecodeEmptyFile()
        {
            Assert.Equal(string.Empty, ProfileText.Decode(new byte[0], File, out string encoding, null));
            Assert.Equal(ProfileText.Utf8, encoding);
        }

        // ---- コメント --------------------------------------------------------

        [Fact]
        public void SkipsLineAndBlockComments()
        {
            List<ProfileToken> tokens = Lex("a = 1; // 坑口\n/* 複数行の\n コメント */ b = 2;");

            Assert.Equal("a = 1 ; b = 2 ; End", Kinds(tokens));
            ProfileToken b = tokens[4];
            Assert.Equal(3, b.Line);
            Assert.Equal(10, b.Column);
        }

        [Fact]
        public void CommentsDoNotStartInsideStrings()
        {
            List<ProfileToken> tokens = Lex("XFile = \"a//b/*c#d\";");

            Assert.Equal(TokenKind.String, tokens[2].Kind);
            Assert.Equal("a//b/*c#d", tokens[2].Text);
            Assert.Equal(11, tokens[2].Length);
        }

        [Fact]
        public void UnclosedBlockCommentIsFatal()
        {
            List<ProfileToken> tokens = Lex("a = 1;\n  /* 閉じない", out ProfileDiagnostics diag);

            ProfileMessage fatal = Assert.Single(diag.Messages);
            Assert.Equal(ProfileSeverity.Fatal, fatal.Severity);
            Assert.Equal("コメントの終端がありません。", fatal.Text);
            Assert.Equal(2, fatal.Line);
            Assert.Equal(3, fatal.Column);
            Assert.Equal(TokenKind.End, tokens[tokens.Count - 1].Kind);
        }

        [Fact]
        public void StringWithNewlineIsFatal()
        {
            Lex("Stations = \"押上;\nTo = 1;", out ProfileDiagnostics diag);

            ProfileMessage fatal = Assert.Single(diag.Messages);
            Assert.Equal(ProfileSeverity.Fatal, fatal.Severity);
            Assert.Equal("リテラル文字列が複数行に渡っています。", fatal.Text);
            Assert.Equal(1, fatal.Line);
            Assert.Equal(12, fatal.Column);
        }

        [Fact]
        public void StringWithoutEndIsFatal()
        {
            Lex("Stations = \"押上", out ProfileDiagnostics diag);

            Assert.Equal(ProfileSeverity.Fatal, Assert.Single(diag.Messages).Severity);
        }

        [Fact]
        public void BackslashIsPlainCharacterInStrings()
        {
            // エスケープはありません。Windows のパスをそのまま書けます。
            List<ProfileToken> tokens = Lex("XFile = \"KEIKYU_mike\\wall\\ton\\*.x\";");

            Assert.Equal("KEIKYU_mike\\wall\\ton\\*.x", tokens[2].Text);
        }

        // ---- 全角と、マイナスに似た文字 ---------------------------------------

        [Fact]
        public void FullWidthIsReadAsHalfWidthWithOneWarningPerLine()
        {
            List<ProfileToken> tokens = Lex("Ｆａｄｅ　＝　６０；\nＡｃｔｉｖｅ＝ｎｏ；", out ProfileDiagnostics diag);

            Assert.Equal("Fade = 60 ; Active = no ; End", Kinds(tokens));
            Assert.Equal(TokenKind.Identifier, tokens[0].Kind);
            Assert.Equal(60, tokens[2].Number);
            Assert.Equal(2, diag.Messages.Count);
            Assert.All(diag.Messages, m => Assert.Equal(ProfileSeverity.Warning, m.Severity));
            Assert.Equal("全角の『Ｆ』を半角として読みました。", diag.Messages[0].Text);
            Assert.Equal(1, diag.Messages[0].Line);
            Assert.Equal(2, diag.Messages[1].Line);
        }

        [Fact]
        public void MinusLikeCharactersAreReadAsMinus()
        {
            foreach (string minus in new[] { "−", "‐", "–" })
            {
                List<ProfileToken> tokens = Lex("Exposure = " + minus + "0.5;", out ProfileDiagnostics diag);

                Assert.True(tokens[2].IsSymbol('-'));
                Assert.Equal(0.5, tokens[3].Number);
                Assert.Equal($"全角の『{minus}』を半角として読みました。", Assert.Single(diag.Messages).Text);
            }
        }

        [Fact]
        public void FullWidthInsideStringsAndCommentsIsKept()
        {
            List<ProfileToken> tokens = Lex("Stations = \"大門（A09）\", \"−\"; // 全角の；と−", out ProfileDiagnostics diag);

            Assert.Equal("大門（A09）", tokens[2].Text);
            Assert.Equal("−", tokens[4].Text);
            Assert.Empty(diag.Messages);
        }

        [Fact]
        public void FullWidthQuoteOpensString()
        {
            List<ProfileToken> tokens = Lex("Stations = ＂押上＂;", out ProfileDiagnostics diag);

            Assert.Equal(TokenKind.String, tokens[2].Kind);
            Assert.Equal("押上", tokens[2].Text);
            Assert.Single(diag.Messages);
        }

        // ---- # と色 ----------------------------------------------------------

        [Fact]
        public void HashWithoutColorIsCommentWithWarning()
        {
            List<ProfileToken> tokens = Lex("Fade = 60; # 坑口\nActive = no;", out ProfileDiagnostics diag);

            Assert.Equal("Fade = 60 ; Active = no ; End", Kinds(tokens));
            ProfileMessage warning = Assert.Single(diag.Messages);
            Assert.Equal(ProfileSeverity.Warning, warning.Severity);
            Assert.StartsWith("コメントは // で書きます。", warning.Text);
            Assert.Equal(12, warning.Column);
        }

        [Theory]
        [InlineData("#FFAA00", true)]
        [InlineData("#ffaa0080", true)]
        [InlineData("#FFAA0", false)]
        [InlineData("#FFAA000", false)]
        [InlineData("#FFAA00x", false)]
        [InlineData("#ここから地上", false)]
        public void HashColorNeedsSixOrEightHexDigits(string text, bool color)
        {
            List<ProfileToken> tokens = Lex(text, out ProfileDiagnostics diag);

            if (color)
            {
                Assert.Equal(TokenKind.Color, tokens[0].Kind);
                Assert.Equal(text, tokens[0].Text);
                Assert.Empty(diag.Messages);
            }
            else
            {
                Assert.Equal(TokenKind.End, Assert.Single(tokens).Kind);
                Assert.Single(diag.Messages);
            }
        }

        // ---- 数 --------------------------------------------------------------

        [Fact]
        public void NumberKeepsUnitAsSuffix()
        {
            List<ProfileToken> tokens = Lex("WhiteBalance = 3200K; Fade = 60m; X = 50%; Y = 1.00; Z = .5;");

            Assert.Equal(TokenKind.Number, tokens[2].Kind);
            Assert.Equal(3200, tokens[2].Number);
            Assert.Equal("3200", tokens[2].Text);
            Assert.Equal("K", tokens[2].Suffix);
            Assert.Equal("3200K", tokens[2].Display);
            Assert.Equal(5, tokens[2].Length);
            Assert.Equal("m", tokens[6].Suffix);
            Assert.Equal("%", tokens[10].Suffix);
            Assert.Equal("1.00", tokens[14].Text);
            Assert.Equal(1.0, tokens[14].Number);
            Assert.Null(tokens[14].Suffix);
            Assert.Equal(0.5, tokens[18].Number);
        }

        [Fact]
        public void MinusIsAlwaysSymbol()
        {
            Assert.Equal("9 - 11 End", Kinds(Lex("9-11")));
            Assert.Equal("- 205 End", Kinds(Lex("-205")));
        }

        // ---- 識別子・記号・使えない文字 ---------------------------------------

        [Fact]
        public void IdentifiersKeepSpellingAndCompareIgnoringCase()
        {
            ProfileToken token = Lex("whiteBALANCE")[0];

            Assert.Equal("whiteBALANCE", token.Text);
            Assert.True(token.IsIdentifier("WhiteBalance"));
        }

        [Fact]
        public void ExpressionSymbolsAreSymbols()
        {
            List<ProfileToken> tokens = Lex("If (a < 1 && !b) { }");

            Assert.All(tokens.Where(t => t.Text == "<" || t.Text == "&" || t.Text == "!"), t => Assert.Equal(TokenKind.Symbol, t.Kind));
        }

        [Fact]
        public void JapaneseOutsideStringsIsInvalidButNotFatalYet()
        {
            List<ProfileToken> tokens = Lex("坑口 [", out ProfileDiagnostics diag);

            Assert.Equal(TokenKind.Invalid, tokens[0].Kind);
            Assert.Equal("坑", tokens[0].Text);
            Assert.Equal(TokenKind.Invalid, tokens[1].Kind);
            Assert.Equal("[", tokens[2].Text);
            Assert.Equal(TokenKind.Invalid, tokens[2].Kind);
            Assert.Empty(diag.Messages);
        }

        [Fact]
        public void CountsLinesByLfAndColumnsByCharacters()
        {
            List<ProfileToken> tokens = Lex("Zone \"浅草線\"{\r\n\tFade = 60;\r\n}");

            ProfileToken fade = tokens.First(t => t.Text == "Fade");
            Assert.Equal(2, fade.Line);
            Assert.Equal(2, fade.Column);
            ProfileToken brace = tokens[tokens.Count - 2];
            Assert.Equal(3, brace.Line);
            Assert.Equal(1, brace.Column);
            Assert.Equal(11, tokens[2].Column);
        }
    }
}
