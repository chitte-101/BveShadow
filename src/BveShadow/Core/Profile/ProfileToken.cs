using System;

namespace BveShadow.Core.Profile
{
    /// <summary>路線の指定のファイルの字句の種類です (仕様 3 章)。</summary>
    public enum TokenKind
    {
        /// <summary>識別子 <c>[A-Za-z_][A-Za-z0-9_]*</c> です。大文字と小文字は区別しません。</summary>
        Identifier,

        /// <summary>数 (123、1.5、.5) です。符号は含めません。直後の英字と % は Suffix に入ります (3200K など)。</summary>
        Number,

        /// <summary>"…" で囲んだ文字列です。Text は囲みの " を除いた中身です。</summary>
        String,

        /// <summary># に 16 進の 6 桁か 8 桁を続けた色です。v1 には色を書く欄がありません。</summary>
        Color,

        /// <summary>記号 <c>{ } = ; , : ( ) -</c> と、予約語の中でだけ読む式の記号 <c>! ~ * / % + &lt; &gt; &amp; | ^ ?</c> です。</summary>
        Symbol,

        /// <summary>使えない文字 (文字列の外の日本語など) です。構文の段で致命的なエラーにします。</summary>
        Invalid,

        /// <summary>ファイルの終わりです。</summary>
        End,
    }

    /// <summary>路線の指定のファイルの 1 つの字句です。</summary>
    public struct ProfileToken
    {
        public TokenKind Kind;

        /// <summary>
        /// 字句の中身です。識別子は名前 (全角は半角にしたもの)、数は書いたとおりの数字、文字列は囲みを除いた中身、
        /// 色は # を含めた全体、記号と使えない文字はその文字です。
        /// </summary>
        public string Text;

        /// <summary>数の値です (Kind が Number のとき)。</summary>
        public double Number;

        /// <summary>数のすぐ後ろに書いた英字と % です (3200K の K)。無ければ null です。</summary>
        public string Suffix;

        /// <summary>行です (1 から)。</summary>
        public int Line;

        /// <summary>桁です (1 から、文字単位)。</summary>
        public int Column;

        /// <summary>ファイルの中で占める文字数です (文字列は囲みの " を含めます)。「;」が無いときの位置を示すのに使います。</summary>
        public int Length;

        public ProfileToken(TokenKind kind, string text, int line, int column, int length)
        {
            Kind = kind;
            Text = text;
            Number = 0;
            Suffix = null;
            Line = line;
            Column = column;
            Length = length;
        }

        /// <summary>その記号かどうかです。</summary>
        public bool IsSymbol(char symbol) => Kind == TokenKind.Symbol && Text != null && Text.Length == 1 && Text[0] == symbol;

        /// <summary>その名前の識別子かどうかです。大文字と小文字は区別しません。</summary>
        public bool IsIdentifier(string name) => Kind == TokenKind.Identifier && string.Equals(Text, name, StringComparison.OrdinalIgnoreCase);

        /// <summary>知らせの文言に入れる形です (文字列は "…" で囲み、数は単位も付けます)。</summary>
        public string Display
        {
            get
            {
                switch (Kind)
                {
                    case TokenKind.String: return "\"" + Text + "\"";
                    case TokenKind.Number: return Suffix is null ? Text : Text + Suffix;
                    case TokenKind.End: return "ファイルの終わり";
                    default: return Text;
                }
            }
        }

        public override string ToString() => $"{Kind} {Display} ({Line}:{Column})";
    }
}
