using System;
using System.Collections.Generic;

namespace BveShadow.Core.Profile
{
    /// <summary>構文の木の節の種類です。</summary>
    public enum NodeKind
    {
        /// <summary><c>名前 = 値, 値;</c></summary>
        Assignment,

        /// <summary><c>名前 "引数", "引数"{ 文 }</c>。ファイル全体も Name が空のブロックです。</summary>
        Block,

        /// <summary>
        /// 予約語 (If、ApplySwitch、DefineSwitch、SetSwitch、Case、Default、Else) の文です。括弧の対応だけを見て読み飛ばしたもので、中身は持ちません。
        /// 車両の読み方 (ProfileSyntax.Vehicle) では、DefineSwitch と「Default =」はふつうの文として読むので、この種類になりません。
        /// </summary>
        Reserved,
    }

    /// <summary>値の種類です。</summary>
    public enum ValueKind
    {
        /// <summary>数です。負の数 (<c>-205</c>) は A に符号を入れます。</summary>
        Number,

        /// <summary>範囲 <c>9-11</c> です。A が始め、B が終わりです。</summary>
        Range,

        /// <summary>"…" の文字列です。</summary>
        String,

        /// <summary>識別子 (yes、MapEnd、inside、All など) です。</summary>
        Identifier,

        /// <summary>色 (#RRGGBB) です。v1 では使える欄がありません。</summary>
        Color,
    }

    /// <summary>代入の文の 1 つの値です。</summary>
    public struct ProfileValue
    {
        public ValueKind Kind;

        /// <summary>数の値、または範囲の始めです。</summary>
        public double A;

        /// <summary>範囲の終わりです。</summary>
        public double B;

        /// <summary>
        /// 書いたとおりの形です。数は符号も含めた数字 (<c>-205</c>)、範囲は <c>9-11</c>、文字列は囲みを除いた中身、識別子は名前、色は # を含めた全体です。
        /// </summary>
        public string Text;

        /// <summary>数のすぐ後ろに書いた英字と % (3200K の K) です。無ければ null です。</summary>
        public string Suffix;

        /// <summary>
        /// 組 <c>( 数, 数, … )</c> の中に書いた値なら、その文の中で何番目の組か (1 から) です。組の外は 0 です。
        /// 組の中の数も、ふつうの数の値として並べます (<c>Position = (0.95, 1.38, -0.35);</c> と <c>Position = 0.95, 1.38, -0.35;</c> は同じ並び)。
        /// </summary>
        public int Group;

        public int Line;
        public int Column;

        /// <summary>その名前の識別子かどうかです。大文字と小文字は区別しません。文字列で書いたもの ("yes") も同じに扱います。</summary>
        public bool IsWord(string word)
            => (Kind == ValueKind.Identifier || Kind == ValueKind.String) && string.Equals(Text?.Trim(), word, StringComparison.OrdinalIgnoreCase);

        /// <summary>小数点を書かずに書いた数かどうかです (整数を書く欄で使います)。</summary>
        public bool IsIntegerText => Text != null && Text.IndexOf('.') < 0;

        /// <summary>知らせの文言に入れる形です。</summary>
        public string Display
        {
            get
            {
                string text = Kind == ValueKind.String ? "\"" + Text + "\"" : Text;
                return Suffix is null ? text : text + Suffix;
            }
        }

        public override string ToString() => $"{Kind} {Display}";
    }

    /// <summary>構文の木の節です (仕様 4.1 の statement)。</summary>
    public sealed class ProfileNode
    {
        public ProfileNode(NodeKind kind, string name, int line, int column)
        {
            Kind = kind;
            Name = name;
            Line = line;
            Column = column;
        }

        public NodeKind Kind { get; }

        /// <summary>文の頭の識別子です (書いたとおりの綴り)。ファイル全体の節では空です。</summary>
        public string Name { get; }

        /// <summary>ブロックの名前のあとに書いた文字列 (<c>Zone "名前"</c> の名前) です。</summary>
        public List<string> BlockArgs { get; } = new List<string>();

        /// <summary>代入の値です。</summary>
        public List<ProfileValue> Values { get; } = new List<ProfileValue>();

        /// <summary>ブロックの中の文です。</summary>
        public List<ProfileNode> Children { get; } = new List<ProfileNode>();

        public int Line { get; }
        public int Column { get; }

        /// <summary>その名前の文かどうかです。大文字と小文字は区別しません。</summary>
        public bool Is(string name) => string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

        public override string ToString() => $"{Kind} {Name} ({Line}:{Column})";
    }
}
