using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 路線の指定のファイルを字句に分けます (仕様 3 章)。RailSim II と同じ考え方で読み、打ち間違いとほかの書式の癖は
    /// ファイルを捨てずに読み替えて警告します。
    /// 致命的なエラーにするのは、閉じないコメントと、閉じないまま改行した文字列だけです。そのときは、そこまでの字句と End を返します。
    /// 使えない文字は Invalid の字句にして、構文の段で知らせます (「;」のあとのコメントのつもりの文字を、警告だけで済ませるため)。
    /// </summary>
    public static class ProfileLexer
    {
        /// <summary>記号です。</summary>
        public const string Symbols = "{}=;,:()-";

        /// <summary>予約語 (If など) の中でだけ読む式の記号です。ほかの所では構文の段で致命的なエラーにします。</summary>
        public const string ExpressionSymbols = "!~*/%+<>&|^?";

        public static List<ProfileToken> Tokenize(string text, string file, ProfileDiagnostics diag)
        {
            if (text is null) text = string.Empty;
            diag?.SetSource(file, text);
            var tokens = new List<ProfileToken>();
            new Scanner(text, file, diag, tokens).Run();
            return tokens;
        }

        /// <summary>
        /// 全角の英数字と記号 (U+FF01〜U+FF5E) を半角に、マイナスに似た文字 (U+2212、U+2010、U+2013) を '-' にします。
        /// 文字列とコメントの中身には使いません。
        /// </summary>
        public static char Fold(char c)
        {
            if (c >= '！' && c <= '～') return (char)(c - 0xFEE0);
            if (c == '−' || c == '‐' || c == '–') return '-';
            return c;
        }

        private static bool IsSpace(char raw) => raw == ' ' || raw == '\t' || raw == '\r' || raw == '\n' || raw == '　' || raw == '﻿';
        private static bool IsDigit(char c) => c >= '0' && c <= '9';
        private static bool IsLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';
        private static bool IsWordChar(char c) => IsLetter(c) || IsDigit(c);
        private static bool IsHex(char c) => IsDigit(c) || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');

        private sealed class Scanner
        {
            private readonly string Text;
            private readonly string File;
            private readonly ProfileDiagnostics Diag;
            private readonly List<ProfileToken> Tokens;

            private int Pos;
            private int Line = 1;
            private int LineStart;

            /// <summary>全角の読み替えを知らせた最後の行です (行ごとに 1 回)。</summary>
            private int FoldWarnedLine;

            public Scanner(string text, string file, ProfileDiagnostics diag, List<ProfileToken> tokens)
            {
                Text = text;
                File = file;
                Diag = diag;
                Tokens = tokens;
            }

            private int Column => Pos - LineStart + 1;

            /// <summary>読み替えた後の文字です。ファイルの終わりより先は '\0' です。</summary>
            private char Peek(int offset)
            {
                int i = Pos + offset;
                return i < Text.Length ? Fold(Text[i]) : '\0';
            }

            /// <summary>文字列とコメントの外で 1 文字読み進めます。全角を読み替えたなら、行ごとに 1 回警告します。</summary>
            private void Consume()
            {
                char raw = Text[Pos];
                if (Fold(raw) != raw && FoldWarnedLine != Line)
                {
                    FoldWarnedLine = Line;
                    Diag?.Warning(File, Line, Column, $"全角の『{raw}』を半角として読みました。");
                }
                Advance();
            }

            /// <summary>読み替えをせずに 1 文字読み進めます。改行なら行を数えます。</summary>
            private void Advance()
            {
                if (Text[Pos] == '\n')
                {
                    Line++;
                    LineStart = Pos + 1;
                }
                Pos++;
            }

            public void Run()
            {
                while (Pos < Text.Length)
                {
                    char raw = Text[Pos];
                    if (IsSpace(raw))
                    {
                        Advance();
                        continue;
                    }

                    char c = Fold(raw);
                    char next = Peek(1);
                    if (c == '/' && next == '/')
                    {
                        SkipLineComment();
                        continue;
                    }
                    if (c == '/' && next == '*')
                    {
                        if (!SkipBlockComment()) return;
                        continue;
                    }
                    if (c == '"')
                    {
                        if (!ReadString()) return;
                        continue;
                    }
                    if (c == '#')
                    {
                        ReadHash();
                        continue;
                    }
                    if (IsDigit(c) || (c == '.' && IsDigit(next)))
                    {
                        ReadNumber();
                        continue;
                    }
                    if (IsLetter(c))
                    {
                        ReadIdentifier();
                        continue;
                    }
                    if (Symbols.IndexOf(c) >= 0 || ExpressionSymbols.IndexOf(c) >= 0)
                    {
                        int line = Line, column = Column;
                        Consume();
                        Tokens.Add(new ProfileToken(TokenKind.Symbol, c.ToString(), line, column, 1));
                        continue;
                    }

                    // 使えない文字です。サロゲートペアは 1 文字として扱います。
                    {
                        int line = Line, column = Column;
                        int length = char.IsHighSurrogate(raw) && Pos + 1 < Text.Length && char.IsLowSurrogate(Text[Pos + 1]) ? 2 : 1;
                        string invalid = Text.Substring(Pos, length);
                        for (int i = 0; i < length; i++) Advance();
                        Tokens.Add(new ProfileToken(TokenKind.Invalid, invalid, line, column, length));
                    }
                }
                AddEnd();
            }

            private void AddEnd() => Tokens.Add(new ProfileToken(TokenKind.End, string.Empty, Line, Column, 0));

            private void SkipLineComment()
            {
                Consume();
                Consume();
                while (Pos < Text.Length && Text[Pos] != '\n') Pos++;
            }

            /// <summary>/* から */ までを飛ばします。閉じが無ければ致命的なエラーにして偽を返します。</summary>
            private bool SkipBlockComment()
            {
                int line = Line, column = Column;
                // 全角の「／＊」で始めたときだけ、全角の「＊／」でも閉じます。半角で始めたコメントの中の全角の「＊／」は、ただの文字です。
                bool folded = Text[Pos] != '/' || Text[Pos + 1] != '*';
                Consume();
                Consume();
                while (Pos < Text.Length)
                {
                    if (Pos + 1 < Text.Length)
                    {
                        char a = Text[Pos], b = Text[Pos + 1];
                        if (folded)
                        {
                            a = Fold(a);
                            b = Fold(b);
                        }
                        if (a == '*' && b == '/')
                        {
                            Advance();
                            Advance();
                            return true;
                        }
                    }
                    Advance();
                }
                Diag?.Fatal(File, line, column, "コメントの終端がありません。");
                AddEnd();
                return false;
            }

            /// <summary>"…" を読みます。エスケープはありません。途中で改行したら致命的なエラーにして偽を返します。</summary>
            private bool ReadString()
            {
                int line = Line, column = Column, start;
                // 全角の「＂」で始めたときは、全角でも半角でも閉じます。
                bool folded = Text[Pos] != '"';
                Consume();
                start = Pos;
                while (Pos < Text.Length)
                {
                    char raw = Text[Pos];
                    if (raw == '\n') break;
                    if (raw == '"' || (folded && raw == '＂'))
                    {
                        string value = Text.Substring(start, Pos - start);
                        Advance();
                        Tokens.Add(new ProfileToken(TokenKind.String, value, line, column, value.Length + 2));
                        return true;
                    }
                    Pos++;
                }
                Diag?.Fatal(File, line, column, Pos < Text.Length ? "リテラル文字列が複数行に渡っています。" : "リテラル文字列の終端がありません。");
                AddEnd();
                return false;
            }

            /// <summary># に 16 進の 6 桁か 8 桁が続けば色、それ以外は行の終わりまでのコメント (警告) です。</summary>
            private void ReadHash()
            {
                int line = Line, column = Column;
                int digits = 0;
                while (IsHex(Peek(1 + digits))) digits++;
                if ((digits == 6 || digits == 8) && !IsWordChar(Peek(1 + digits)))
                {
                    var text = new StringBuilder(digits + 1);
                    for (int i = 0; i <= digits; i++)
                    {
                        text.Append(Peek(0));
                        Consume();
                    }
                    Tokens.Add(new ProfileToken(TokenKind.Color, text.ToString(), line, column, digits + 1));
                    return;
                }

                Diag?.Warning(File, line, column, "コメントは // で書きます。『#』から行の終わりまでをコメントとして読みました。");
                while (Pos < Text.Length && Text[Pos] != '\n') Pos++;
            }

            /// <summary>数を読みます。符号は含めません。すぐ後ろの英字と % は Suffix に入れます (単位として構文の段で警告します)。</summary>
            private void ReadNumber()
            {
                int line = Line, column = Column, start = Pos;
                var text = new StringBuilder();
                while (IsDigit(Peek(0)))
                {
                    text.Append(Peek(0));
                    Consume();
                }
                if (Peek(0) == '.')
                {
                    text.Append('.');
                    Consume();
                    while (IsDigit(Peek(0)))
                    {
                        text.Append(Peek(0));
                        Consume();
                    }
                }

                string digits = text.ToString();
                double number;
                if (!double.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number)) number = 0;

                string suffix = null;
                char c = Peek(0);
                if (IsLetter(c) || c == '%')
                {
                    var unit = new StringBuilder();
                    while (IsWordChar(Peek(0)) || Peek(0) == '%')
                    {
                        unit.Append(Peek(0));
                        Consume();
                    }
                    suffix = unit.ToString();
                }

                var token = new ProfileToken(TokenKind.Number, digits, line, column, Pos - start);
                token.Number = number;
                token.Suffix = suffix;
                Tokens.Add(token);
            }

            private void ReadIdentifier()
            {
                int line = Line, column = Column, start = Pos;
                var text = new StringBuilder();
                while (IsWordChar(Peek(0)))
                {
                    text.Append(Peek(0));
                    Consume();
                }
                Tokens.Add(new ProfileToken(TokenKind.Identifier, text.ToString(), line, column, Pos - start));
            }
        }
    }
}
