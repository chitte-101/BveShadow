using System;
using System.Collections.Generic;
using System.Text;

namespace BveShadow.Core.Profile
{
    /// <summary>路線の指定のファイルを読んだときの知らせの重さです (仕様 12.1)。</summary>
    public enum ProfileSeverity
    {
        /// <summary>そのファイルを使いません。ログと、BVE の読み込みエラーの一覧に出します。</summary>
        Fatal,

        /// <summary>その文 (かブロック) だけを飛ばします。ログに出し、RouteDebug のときだけ BVE の一覧にも出します。</summary>
        Warning,

        /// <summary>そのまま使います。ログにだけ出します。</summary>
        Info,
    }

    /// <summary>路線の指定のファイルについての 1 つの知らせです。</summary>
    public sealed class ProfileMessage
    {
        public ProfileMessage(ProfileSeverity severity, string file, int line, int column, string text, string lineText)
        {
            Severity = severity;
            File = file;
            Line = line;
            Column = column;
            Text = text;
            LineText = lineText;
        }

        public ProfileSeverity Severity { get; }

        /// <summary>ファイルのパスです。</summary>
        public string File { get; }

        /// <summary>行です (1 から)。ファイル全体についての知らせは 0 です。</summary>
        public int Line { get; }

        /// <summary>桁です (1 から、文字単位)。行の無い知らせは 0 です。</summary>
        public int Column { get; }

        /// <summary>知らせの文言です (「;」がありません。など)。</summary>
        public string Text { get; }

        /// <summary>その行の中身です。分からなければ null です。</summary>
        public string LineText { get; }

        /// <summary>重さの名前です (ログで頭に付けます)。</summary>
        public string SeverityLabel
        {
            get
            {
                switch (Severity)
                {
                    case ProfileSeverity.Fatal: return "致命的なエラー";
                    case ProfileSeverity.Warning: return "警告";
                    default: return "情報";
                }
            }
        }

        /// <summary>
        /// 仕様 12.2 の書式で返します。行が分かれば、その行と、位置を示す「^」の行を続けます。
        /// <code>
        /// BveShadow: 「…\KTKH_浅草線.txt」 23 行 18 文字目: 「;」がありません。
        ///     To = "泉岳寺", "品川", 629
        ///                              ^
        /// </code>
        /// </summary>
        public string Format()
        {
            var text = new StringBuilder();
            text.Append("BveShadow: 「").Append(File).Append('」');
            if (Line > 0)
            {
                text.Append(' ').Append(Line).Append(" 行");
                if (Column > 0) text.Append(' ').Append(Column).Append(" 文字目");
            }
            text.Append(": ").Append(Text);

            if (Line > 0 && LineText != null)
            {
                string source = LineText.TrimEnd();
                text.Append(Environment.NewLine).Append("    ").Append(source);
                if (Column > 0)
                {
                    text.Append(Environment.NewLine).Append("    ");
                    // 全角の文字は等幅の画面で 2 文字分を占めるので、全角の空白で埋めて「^」の位置を合わせます。
                    int end = Math.Min(Column - 1, LineText.Length);
                    for (int i = 0; i < end; i++)
                    {
                        char c = LineText[i];
                        if (c == '\t') text.Append('\t');
                        else if (char.IsLowSurrogate(c)) continue;
                        else if (IsWide(c)) text.Append('　');
                        else text.Append(' ');
                    }
                    text.Append('^');
                }
            }
            return text.ToString();
        }

        public override string ToString() => SeverityLabel + ": " + Format();

        private static bool IsWide(char c)
        {
            if (c < 0x1100) return false;
            // 半角カナは 1 文字分です。
            if (c >= 0xFF61 && c <= 0xFF9F) return false;
            return true;
        }
    }

    /// <summary>
    /// 路線の指定のファイルを読んだときの知らせを集めます。字句・構文・意味の各段がここへ書きます。
    /// 読み込み時にだけ使います (描画中には使いません)。
    /// </summary>
    public sealed class ProfileDiagnostics
    {
        private readonly List<ProfileMessage> Items = new List<ProfileMessage>();
        private readonly Dictionary<string, string[]> Sources = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>知らせを、書いた順に並べたものです。</summary>
        public IReadOnlyList<ProfileMessage> Messages => Items;

        /// <summary>
        /// ファイルの中身を覚えます。知らせに、その行の中身 (LineText) を添えるためです。字句の段 (ProfileLexer) が最初に呼びます。
        /// </summary>
        public void SetSource(string file, string text)
        {
            if (file is null) return;
            if (text is null)
            {
                Sources.Remove(file);
                return;
            }
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++) lines[i] = lines[i].TrimEnd('\r');
            Sources[file] = lines;
        }

        public ProfileMessage Add(ProfileSeverity severity, string file, int line, int column, string text)
        {
            string lineText = null;
            if (file != null && line > 0 && Sources.TryGetValue(file, out string[] lines) && line <= lines.Length) lineText = lines[line - 1];
            var message = new ProfileMessage(severity, file, line, column, text, lineText);
            Items.Add(message);
            return message;
        }

        /// <summary>
        /// ほかで集めた知らせを、そのまま (行の中身ごと) 足します。読み直さずに使い回したファイル (ProfileCatalog のキャッシュ) の知らせを、
        /// シナリオを開くたびにログへ出すためです。
        /// </summary>
        public void AddRange(IEnumerable<ProfileMessage> messages)
        {
            if (messages is null) return;
            foreach (ProfileMessage message in messages) if (message != null) Items.Add(message);
        }

        public ProfileMessage Fatal(string file, int line, int column, string text) => Add(ProfileSeverity.Fatal, file, line, column, text);
        public ProfileMessage Warning(string file, int line, int column, string text) => Add(ProfileSeverity.Warning, file, line, column, text);
        public ProfileMessage Info(string file, int line, int column, string text) => Add(ProfileSeverity.Info, file, line, column, text);

        /// <summary>その重さの知らせの数です。</summary>
        public int Count(ProfileSeverity severity)
        {
            int count = 0;
            foreach (ProfileMessage message in Items) if (message.Severity == severity) count++;
            return count;
        }

        /// <summary>そのファイルについての、その重さの知らせの数です。</summary>
        public int Count(ProfileSeverity severity, string file)
        {
            int count = 0;
            foreach (ProfileMessage message in Items)
                if (message.Severity == severity && string.Equals(message.File, file, StringComparison.OrdinalIgnoreCase)) count++;
            return count;
        }

        /// <summary>そのファイルに致命的なエラーがあるかどうかです。</summary>
        public bool HasFatal(string file) => Count(ProfileSeverity.Fatal, file) > 0;
    }

    /// <summary>
    /// 構文の段 (ProfileParser) で、ファイルを使えなくする誤り (「;」の抜け、括弧の対応、予期しない字句) を見つけたときの例外です。
    /// ProfileParser.Parse の中で捕まえて、致命的なエラーとして ProfileDiagnostics に書きます。
    /// </summary>
    public sealed class ProfileSyntaxException : Exception
    {
        public ProfileSyntaxException(string message, int line, int column)
            : base(message)
        {
            Line = line;
            Column = column;
        }

        public int Line { get; }
        public int Column { get; }
    }
}
