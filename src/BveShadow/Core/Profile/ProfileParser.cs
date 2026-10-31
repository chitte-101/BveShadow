using System;
using System.Collections.Generic;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 字句の並びから構文の木を作ります (仕様 4.1 の 1 段目)。再帰下降で読みます。
    /// 致命的なエラーにするのは、使えない文字、予約語の外の式の記号、「;」の抜け、括弧の対応、予期しない字句だけです。
    /// 文の意味 (置き場所、知らない文、値) は次の段 (ProfileCompiler) で調べます。
    /// </summary>
    public static class ProfileParser
    {
        private static readonly string[] ReservedWords = { "If", "ApplySwitch", "DefineSwitch", "SetSwitch", "Case", "Default", "Else" };

        /// <summary>
        /// 構文の木を作ります。根はファイル全体の節 (Name が空のブロック) です。
        /// 致命的なエラーがあれば、ProfileDiagnostics に書いて null を返します。
        /// </summary>
        public static ProfileNode Parse(List<ProfileToken> tokens, string file, ProfileDiagnostics diag)
        {
            if (tokens is null || tokens.Count == 0 || tokens[tokens.Count - 1].Kind != TokenKind.End)
            {
                var list = tokens is null ? new List<ProfileToken>() : new List<ProfileToken>(tokens);
                list.Add(new ProfileToken(TokenKind.End, string.Empty, list.Count > 0 ? list[list.Count - 1].Line : 1, 1, 0));
                tokens = list;
            }

            var parser = new Parser(tokens, file, diag);
            try
            {
                return parser.ParseFile();
            }
            catch (ProfileSyntaxException ex)
            {
                diag?.Fatal(file, ex.Line, ex.Column, ex.Message);
                return null;
            }
        }

        /// <summary>予約語なら、その綴り (If など) を返します。</summary>
        public static string ReservedWord(string name)
        {
            foreach (string word in ReservedWords)
                if (string.Equals(word, name, StringComparison.OrdinalIgnoreCase)) return word;
            return null;
        }

        private sealed class Parser
        {
            private readonly List<ProfileToken> Tokens;
            private readonly string File;
            private readonly ProfileDiagnostics Diag;
            private int Index;

            public Parser(List<ProfileToken> tokens, string file, ProfileDiagnostics diag)
            {
                Tokens = tokens;
                File = file;
                Diag = diag;
            }

            private ProfileToken Current => Tokens[Index];

            private ProfileToken Previous => Index > 0 ? Tokens[Index - 1] : default(ProfileToken);

            private void Next()
            {
                if (Index < Tokens.Count - 1) Index++;
            }

            public ProfileNode ParseFile()
            {
                var root = new ProfileNode(NodeKind.Block, string.Empty, 1, 1);
                ParseStatements(root, null);
                return root;
            }

            /// <summary>文を並べて読みます。open が null ならファイルの頭 (終わりまで)、そうでなければ対応する「}」までです。</summary>
            private void ParseStatements(ProfileNode parent, ProfileToken? open)
            {
                while (true)
                {
                    ProfileToken token = Current;
                    if (token.Kind == TokenKind.End)
                    {
                        if (open.HasValue) throw UnclosedBrace(open.Value, token);
                        return;
                    }
                    if (token.IsSymbol('}'))
                    {
                        if (!open.HasValue) throw new ProfileSyntaxException("「}」に対応する「{」がありません。", token.Line, token.Column);
                        Next();
                        return;
                    }

                    // 「;」のあと、同じ行に文の頭になれないものが続くときは、BveShadow.ini と同じつもりで書いたコメントとみなします。
                    ProfileToken previous = Previous;
                    if (Index > 0 && previous.IsSymbol(';') && token.Line == previous.Line && CannotStartStatement(token))
                    {
                        Diag?.Warning(File, token.Line, token.Column, "『;』のあとはコメントとして読みました。コメントは // で書きます。");
                        int line = previous.Line;
                        while (Current.Kind != TokenKind.End && Current.Line == line) Next();
                        continue;
                    }

                    if (token.IsSymbol(';'))
                    {
                        Next();
                        continue;
                    }
                    if (token.Kind == TokenKind.Identifier)
                    {
                        string reserved = ReservedWord(token.Text);
                        parent.Children.Add(reserved != null ? ParseReserved(reserved) : ParseNamed());
                        continue;
                    }
                    throw Unexpected(token);
                }
            }

            private static bool CannotStartStatement(ProfileToken token)
            {
                switch (token.Kind)
                {
                    case TokenKind.Number:
                    case TokenKind.String:
                    case TokenKind.Invalid:
                    case TokenKind.Color:
                        return true;
                    case TokenKind.Symbol:
                        return !token.IsSymbol('}');
                    default:
                        return false;
                }
            }

            /// <summary>代入の文か、名前付きのブロックを読みます。</summary>
            private ProfileNode ParseNamed()
            {
                ProfileToken name = Current;
                Next();

                ProfileToken token = Current;
                if (token.IsSymbol('='))
                {
                    var assignment = new ProfileNode(NodeKind.Assignment, name.Text, name.Line, name.Column);
                    Next();
                    ParseValues(assignment);
                    return assignment;
                }

                if (token.Kind == TokenKind.String || token.IsSymbol('{'))
                {
                    var block = new ProfileNode(NodeKind.Block, name.Text, name.Line, name.Column);
                    while (Current.Kind == TokenKind.String)
                    {
                        block.BlockArgs.Add(Current.Text);
                        Next();
                        if (!Current.IsSymbol(',')) break;
                        Next();
                        if (Current.Kind != TokenKind.String) throw Unexpected(Current);
                    }
                    if (!Current.IsSymbol('{')) throw Unexpected(Current);
                    ProfileToken open = Current;
                    Next();
                    ParseStatements(block, open);
                    return block;
                }

                throw Unexpected(token);
            }

            /// <summary>「=」のあとの値を「;」まで読みます。値の無い <c>名前 = ;</c> は、次の段で値の個数の警告にします。</summary>
            private void ParseValues(ProfileNode node)
            {
                if (Current.IsSymbol(';'))
                {
                    Next();
                    return;
                }
                while (true)
                {
                    node.Values.Add(ParseValue());
                    if (Current.IsSymbol(','))
                    {
                        Next();
                        continue;
                    }
                    if (Current.IsSymbol(';'))
                    {
                        Next();
                        return;
                    }

                    ProfileToken token = Current;
                    if (token.Kind == TokenKind.Invalid || IsExpressionSymbol(token)) throw Unexpected(token);
                    // 「;」が無いときは、最後の値のすぐ後ろを示します。
                    ProfileToken last = Previous;
                    throw new ProfileSyntaxException("「;」がありません。", last.Line, last.Column + Math.Max(1, last.Length));
                }
            }

            /// <summary>値を 1 つ読みます: [ "-" ] 数 [ "-" 数 ]、文字列、識別子、色。</summary>
            private ProfileValue ParseValue()
            {
                ProfileToken token = Current;
                var value = new ProfileValue { Line = token.Line, Column = token.Column };

                if (token.IsSymbol('-') || token.Kind == TokenKind.Number)
                {
                    bool negative = token.IsSymbol('-');
                    if (negative)
                    {
                        Next();
                        if (Current.Kind != TokenKind.Number) throw Unexpected(Current);
                    }
                    ProfileToken number = Current;
                    Next();
                    value.Kind = ValueKind.Number;
                    value.A = negative ? -number.Number : number.Number;
                    value.Text = negative ? "-" + number.Text : number.Text;
                    value.Suffix = number.Suffix;

                    if (Current.IsSymbol('-'))
                    {
                        Next();
                        ProfileToken end = Current;
                        if (end.Kind != TokenKind.Number) throw Unexpected(end);
                        Next();
                        value.Kind = ValueKind.Range;
                        value.B = end.Number;
                        value.Text = value.Text + "-" + end.Text;
                        if (value.Suffix is null) value.Suffix = end.Suffix;
                    }
                    return value;
                }

                switch (token.Kind)
                {
                    case TokenKind.String:
                        value.Kind = ValueKind.String;
                        break;
                    case TokenKind.Identifier:
                        value.Kind = ValueKind.Identifier;
                        break;
                    case TokenKind.Color:
                        value.Kind = ValueKind.Color;
                        break;
                    default:
                        throw Unexpected(token);
                }
                value.Text = token.Text;
                Next();
                return value;
            }

            /// <summary>予約語の文を、括弧の対応だけを見て読み飛ばします。</summary>
            private ProfileNode ParseReserved(string word)
            {
                ProfileToken head = Current;
                var node = new ProfileNode(NodeKind.Reserved, word, head.Line, head.Column);
                Next();

                switch (word)
                {
                    case "If":
                    case "ApplySwitch":
                        SkipToBrace(head);
                        SkipBalanced();
                        SkipElse();
                        break;
                    case "Else":
                        // 対応する If の無い Else です。中身は If と同じく読み飛ばします。
                        if (Current.IsIdentifier("If"))
                        {
                            Next();
                        }
                        SkipToBrace(head);
                        SkipBalanced();
                        SkipElse();
                        break;
                    case "DefineSwitch":
                        SkipToBrace(head);
                        SkipBalanced();
                        break;
                    case "SetSwitch":
                        while (!Current.IsSymbol(';'))
                        {
                            ProfileToken token = Current;
                            if (token.Kind == TokenKind.End || token.IsSymbol('{') || token.IsSymbol('}'))
                            {
                                ProfileToken last = Previous;
                                throw new ProfileSyntaxException("「;」がありません。", last.Line, last.Column + Math.Max(1, last.Length));
                            }
                            if (token.Kind == TokenKind.Invalid) throw Unexpected(token);
                            Next();
                        }
                        Next();
                        break;
                    default:
                        // ApplySwitch の外に書いた Case と Default です。「:」までを読み飛ばします。
                        while (!Current.IsSymbol(':'))
                        {
                            ProfileToken token = Current;
                            if (token.Kind == TokenKind.End || token.Kind == TokenKind.Invalid || token.IsSymbol('{') || token.IsSymbol('}') || token.IsSymbol(';'))
                                throw Unexpected(token);
                            Next();
                        }
                        Next();
                        break;
                }
                return node;
            }

            /// <summary>If の後ろの Else (Else If の続きも) を読み飛ばします。</summary>
            private void SkipElse()
            {
                while (Current.IsIdentifier("Else"))
                {
                    ProfileToken head = Current;
                    Next();
                    if (Current.IsIdentifier("If"))
                    {
                        Next();
                        SkipToBrace(head);
                        SkipBalanced();
                        continue;
                    }
                    SkipToBrace(head);
                    SkipBalanced();
                    return;
                }
            }

            /// <summary>予約語の条件 (どんな字句でもよい) を「{」の手前まで読み飛ばします。</summary>
            private void SkipToBrace(ProfileToken head)
            {
                while (!Current.IsSymbol('{'))
                {
                    ProfileToken token = Current;
                    if (token.Kind == TokenKind.End)
                        throw new ProfileSyntaxException($"『{head.Text}』のあとに「{{」がありません。", head.Line, head.Column);
                    if (token.Kind == TokenKind.Invalid || token.IsSymbol(';') || token.IsSymbol('}')) throw Unexpected(token);
                    Next();
                }
            }

            /// <summary>「{」から対応する「}」までを読み飛ばします。中の字句は調べません (使えない文字だけは致命的なエラーです)。</summary>
            private void SkipBalanced()
            {
                ProfileToken open = Current;
                Next();
                int depth = 1;
                while (depth > 0)
                {
                    ProfileToken token = Current;
                    if (token.Kind == TokenKind.End) throw UnclosedBrace(open, token);
                    if (token.Kind == TokenKind.Invalid) throw Unexpected(token);
                    if (token.IsSymbol('{')) depth++;
                    else if (token.IsSymbol('}')) depth--;
                    Next();
                }
            }

            private static bool IsExpressionSymbol(ProfileToken token)
                => token.Kind == TokenKind.Symbol && token.Text.Length == 1 && ProfileLexer.ExpressionSymbols.IndexOf(token.Text[0]) >= 0;

            private static ProfileSyntaxException UnclosedBrace(ProfileToken open, ProfileToken end)
                => new ProfileSyntaxException($"「{{」({open.Line} 行目) に対応する「}}」がありません。", end.Line, end.Column);

            private static ProfileSyntaxException Unexpected(ProfileToken token)
            {
                if (token.Kind == TokenKind.Invalid)
                    return new ProfileSyntaxException($"使えない文字『{token.Text}』です。名前は \"…\" で囲みます。", token.Line, token.Column);
                if (IsExpressionSymbol(token))
                    return new ProfileSyntaxException($"ここに『{token.Text}』は書けません。", token.Line, token.Column);
                if (token.Kind == TokenKind.End)
                    return new ProfileSyntaxException("予期しないファイルの終わりです。", token.Line, token.Column);
                return new ProfileSyntaxException($"予期しない「{token.Display}」です。", token.Line, token.Column);
            }
        }
    }
}
