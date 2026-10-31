using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security;

namespace BveShadow.Core.Profile
{
    /// <summary>.x の 1 つの材質 (MeshMaterialList の中の Material) です。</summary>
    public sealed class XMaterial
    {
        /// <summary>材質番号です。ファイルの順に、Mesh をまたいで 0 から数えた番号です (RailSim の MaterialID、rules.txt の [0, 2] と同じ)。</summary>
        public int Index;

        /// <summary>Material に付けた名前です。名前の無い材質は null です。{名前} で参照した材質は、参照した名前です。</summary>
        public string Name;

        /// <summary>TextureFilename に書いたテクスチャの名前です (書いたまま)。無ければ null です。</summary>
        public string TextureFile;

        /// <summary>テクスチャのパスを .x のフォルダーから解決したものです。テクスチャが無ければ null です。</summary>
        public string TexturePath;

        /// <summary>拡散色 (赤・緑・青・アルファ) です。</summary>
        public float[] Diffuse;

        /// <summary>鏡面反射の鋭さです。</summary>
        public float Power;

        /// <summary>鏡面反射の色 (赤・緑・青) です。</summary>
        public float[] Specular;

        /// <summary>自己発光の色 (赤・緑・青) です。</summary>
        public float[] Emissive;

        public override string ToString() => $"{Index}: {TextureFile ?? "(テクスチャ無し)"}";
    }

    /// <summary>
    /// .x の材質の並びです (仕様 7.2)。テクスチャの名前で材質を選ぶために、テキスト形式の .x を読んで、
    /// 材質番号ごとのテクスチャの名前と色を調べます。
    ///
    /// 読み方:
    /// - 先頭のヘッダー (xof 0303txt 0032 など。前に UTF-8 の BOM があっても構いません) で形式を見ます。
    ///   バイナリ (bin) と圧縮 (tzip / bzip) は読みません (理由を返します)。
    /// - 文字は UTF-8 として厳密に読み、正しくなければ Shift_JIS (cp932) で読み直します。コメントは // と # です。
    /// - template の宣言は飛ばします。名前付きの Material は覚えておき、{名前} で参照したときに数えます。
    /// - ファイルの順に、各 Mesh の MeshMaterialList の中の Material (その場に書いたもの) と {名前} の参照を並べます。
    ///   トップレベルに書いただけの Material は数えません。
    ///
    /// BVE が読んだ材質と数やテクスチャの有無が合わない .x では、テクスチャで選べません (CheckAgainst)。
    /// 読み込み時にだけ使います。同じファイル (フルパス、更新日時、大きさ) は読み直しません。
    /// </summary>
    public sealed class XMaterialTable
    {
        private struct CacheEntry
        {
            public DateTime LastWrite;
            public long Length;
            public XMaterialTable Table;
            public string Reason;
        }

        private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly object CacheLock = new object();

        private readonly List<XMaterial> Items;

        private XMaterialTable(string path, string encodingName, List<XMaterial> items)
        {
            Path = path;
            EncodingName = encodingName;
            Items = items;
        }

        /// <summary>.x のパスです (TryRead で読んだときはフルパス)。バイト列から読んだときは渡したパスです。</summary>
        public string Path { get; }

        /// <summary>どの文字コードで読んだかです (ログに書くため)。</summary>
        public string EncodingName { get; }

        /// <summary>材質の数です。</summary>
        public int Count => Items.Count;

        /// <summary>材質を番号の順に並べたものです。</summary>
        public IReadOnlyList<XMaterial> Materials => Items;

        public XMaterial this[int index] => Items[index];

        /// <summary>
        /// .x を読みます。読めなければ偽を返し、reason に理由 (バイナリ形式、圧縮形式、ファイルが無い、書き方の誤りなど) を入れます。
        /// フルパスと更新日時と大きさが前と同じなら、前に読んだ結果 (読めなかった理由も) を返します。
        /// </summary>
        public static bool TryRead(string path, out XMaterialTable table, out string reason)
        {
            table = null;
            reason = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                reason = ".x のパスがありません。";
                return false;
            }

            string fullPath = PathPattern.Normalize(path);
            FileInfo info;
            try
            {
                info = new FileInfo(fullPath);
                if (!info.Exists)
                {
                    reason = $".x が見つかりません ({fullPath})。";
                    return false;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException || ex is SecurityException || ex is UnauthorizedAccessException)
            {
                reason = $".x のパスを使えません ({fullPath}): {ex.Message}";
                return false;
            }

            DateTime lastWrite;
            long length;
            try
            {
                lastWrite = info.LastWriteTimeUtc;
                length = info.Length;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                reason = $".x を読めません ({fullPath}): {ex.Message}";
                return false;
            }
            lock (CacheLock)
            {
                if (Cache.TryGetValue(fullPath, out CacheEntry cached) && cached.LastWrite == lastWrite && cached.Length == length)
                {
                    table = cached.Table;
                    reason = cached.Reason;
                    return table != null;
                }
            }

            byte[] bytes = null;
            try
            {
                bytes = File.ReadAllBytes(fullPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                reason = $".x を読めません ({fullPath}): {ex.Message}";
            }

            if (bytes != null) TryParse(bytes, fullPath, out table, out reason);
            lock (CacheLock)
            {
                Cache[fullPath] = new CacheEntry { LastWrite = lastWrite, Length = length, Table = table, Reason = reason };
            }
            return table != null;
        }

        /// <summary>覚えている .x の結果を捨てます。</summary>
        public static void ClearCache()
        {
            lock (CacheLock) Cache.Clear();
        }

        /// <summary>
        /// .x のバイト列を読みます (TryRead の中身。試験からも使います)。path はテクスチャのパスを解決するフォルダーと知らせに使い、null でも構いません。
        /// </summary>
        public static bool TryParse(byte[] bytes, string path, out XMaterialTable table, out string reason)
        {
            table = null;
            reason = null;

            // UTF-8 の BOM の後ろにヘッダーを書いた .x もあります (BVE は読めます)。
            int offset = bytes != null && bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            if (bytes is null || bytes.Length < offset + 16
                || bytes[offset] != 'x' || bytes[offset + 1] != 'o' || bytes[offset + 2] != 'f' || bytes[offset + 3] != ' ')
            {
                reason = "先頭が xof のヘッダーではないので、.x として読めません。";
                return false;
            }

            // ヘッダーは「xof 0303txt 0032」の 16 バイトです。9〜12 バイト目が形式 (txt / bin / tzip / bzip) です。
            string format = new string(new[] { (char)bytes[offset + 8], (char)bytes[offset + 9], (char)bytes[offset + 10], (char)bytes[offset + 11] }).ToLowerInvariant();
            switch (format)
            {
                case "txt ":
                    break;
                case "bin ":
                    reason = "バイナリ形式の .x なので、テクスチャの名前を読めません (番号の指定は使えます)。";
                    return false;
                case "tzip":
                case "bzip":
                    reason = "圧縮形式の .x なので、テクスチャの名前を読めません (番号の指定は使えます)。";
                    return false;
                default:
                    reason = $"知らない形式の .x です (「{format.Trim()}」)。テクスチャの名前を読めません。";
                    return false;
            }

            // 文字列にすると BOM は除かれるので、ヘッダーはいつも先頭の 16 文字です。
            string text = ProfileText.Decode(bytes, path, out string encodingName, null);
            var parser = new Parser(text, 16);
            if (!parser.Run(out reason)) return false;

            string directory = null;
            if (!string.IsNullOrEmpty(path))
            {
                string normalized = PathPattern.NormalizePattern(path);
                int separator = normalized.LastIndexOf('\\');
                if (separator > 0) directory = normalized.Substring(0, separator);
            }

            var items = new List<XMaterial>(parser.Entries.Count);
            foreach (Parser.Entry entry in parser.Entries)
            {
                XMaterial source = entry.Material;
                if (source is null)
                {
                    if (entry.Reference is null || !parser.Named.TryGetValue(entry.Reference, out source))
                    {
                        reason = entry.Reference is null
                            ? "名前の無い材質の参照 ({<GUID>}) があるので、材質の並びを決められません。"
                            : $"材質の参照「{{{entry.Reference}}}」の Material が見つからないので、材質の並びを決められません。";
                        return false;
                    }
                }

                items.Add(new XMaterial
                {
                    Index = items.Count,
                    Name = entry.Reference ?? source.Name,
                    TextureFile = source.TextureFile,
                    TexturePath = ResolveTexture(directory, source.TextureFile),
                    Diffuse = source.Diffuse,
                    Power = source.Power,
                    Specular = source.Specular,
                    Emissive = source.Emissive,
                });
            }

            table = new XMaterialTable(path, encodingName, items);
            return true;
        }

        /// <summary>
        /// その材質のテクスチャがパターンに当たるかどうかです。パターンはテクスチャのファイル名と比べ、
        /// パターンに \ (か /) があれば、.x のフォルダーから解決したテクスチャのパスの末尾と比べます。* と ? を使えます。大文字と小文字は区別しません。
        /// </summary>
        public bool MatchesTexture(int index, string pattern)
        {
            if (index < 0 || index >= Items.Count || string.IsNullOrEmpty(pattern)) return false;
            XMaterial material = Items[index];
            if (material.TextureFile is null) return false;

            string normalized = PathPattern.NormalizePattern(pattern);
            if (normalized.IndexOf('\\') >= 0) return PathPattern.MatchSuffix(normalized, material.TexturePath);
            return PathPattern.MatchWhole(normalized, FileNameOf(material.TexturePath));
        }

        /// <summary>
        /// BVE が読み込んだ材質と並びが合うかどうかです。数が違うか、BVE がテクスチャを貼った材質に .x のテクスチャが無ければ偽です。
        /// bveHasTexture は BVE の材質ごとのテクスチャの有無で、null なら数だけを比べます。
        /// </summary>
        public bool CheckAgainst(int bveCount, bool[] bveHasTexture) => CheckAgainst(bveCount, bveHasTexture, out _);

        /// <summary>BVE が読み込んだ材質と並びが合うかどうかです。合わなければ reason に理由を入れます。</summary>
        public bool CheckAgainst(int bveCount, bool[] bveHasTexture, out string reason)
        {
            reason = null;
            if (bveCount != Items.Count)
            {
                reason = $"材質の数が BVE の読んだものと合いません (.x は {Items.Count} 個、BVE は {bveCount} 個)。";
                return false;
            }
            if (bveHasTexture is null) return true;

            int count = Math.Min(bveHasTexture.Length, Items.Count);
            for (int i = 0; i < count; i++)
            {
                // .x にテクスチャがあっても、そのファイルが無ければ BVE は貼らないので、その向きの食い違いは並びの誤りとみなしません。
                if (bveHasTexture[i] && Items[i].TextureFile is null)
                {
                    reason = $"材質 {i} のテクスチャの有無が BVE の読んだものと合いません (BVE は貼っていますが、.x にはありません)。";
                    return false;
                }
            }
            return true;
        }

        /// <summary>テクスチャの名前を .x のフォルダーから解決します。パスとして使えなければ、整えた名前のままにします。</summary>
        private static string ResolveTexture(string directory, string texture)
        {
            if (string.IsNullOrEmpty(texture)) return null;
            string name = PathPattern.NormalizePattern(texture);
            bool rooted = name.StartsWith("\\", StringComparison.Ordinal) || name.Length >= 2 && name[1] == ':';
            if (rooted || directory is null) return PathPattern.Normalize(name);
            return PathPattern.Normalize(directory + "\\" + name);
        }

        private static string FileNameOf(string path)
        {
            if (path is null) return null;
            int separator = path.LastIndexOf('\\');
            return separator < 0 ? path : path.Substring(separator + 1);
        }

        /// <summary>テキスト形式の .x の中身を読みます。材質の並びを決めるのに要る所だけを見て、ほかのデータ (頂点など) は文字列を作らずに飛ばします。</summary>
        private sealed class Parser
        {
            /// <summary>材質の並びの 1 つです。その場に書いた Material か、{名前} の参照のどちらかです。</summary>
            public struct Entry
            {
                public XMaterial Material;
                public string Reference;
            }

            private enum Kind
            {
                End,
                Word,
                String,
                Guid,
                Open,
                Close,
                Other,
            }

            private struct Mark
            {
                public int Position;
                public int Line;
            }

            private readonly string Text;
            private int Position;
            private int Line = 1;
            private Kind Current;
            private int Start;
            private int Length;
            private string Error;

            /// <summary>入れ子の深さです。トップレベルが 0 です。</summary>
            private int Depth;

            /// <summary>今読んでいる MeshMaterialList の中身の深さです。そのすぐ中の Material と参照だけを数えます。外なら −1 です。</summary>
            private int ListDepth = -1;

            public Parser(string text, int start)
            {
                Text = text ?? string.Empty;
                Position = Math.Min(start, Text.Length);
            }

            public List<Entry> Entries { get; } = new List<Entry>();

            /// <summary>名前付きの Material です。参照 {名前} を解決するのに使います。最初に書いたものを使います。</summary>
            public Dictionary<string, XMaterial> Named { get; } = new Dictionary<string, XMaterial>(StringComparer.Ordinal);

            public bool Run(out string reason)
            {
                ParseBody(true);
                reason = Error;
                return Error is null;
            }

            /// <summary>ブロックの中身 (top ならファイル全体) を、閉じの } まで読みます。</summary>
            private void ParseBody(bool top)
            {
                while (Error is null)
                {
                    Next();
                    switch (Current)
                    {
                        case Kind.End:
                            if (!top) Fail("ブロックの「}」がありません。");
                            return;
                        case Kind.Close:
                            if (top) Fail($"{Line} 行目の「}}」に対応する「{{」がありません。");
                            return;
                        case Kind.Open:
                            ParseReference();
                            break;
                        case Kind.Word:
                            if (IsNumberToken()) break;
                            if (IsWord("template"))
                            {
                                SkipTemplate();
                                break;
                            }
                            ParseObject();
                            break;
                    }
                }
            }

            /// <summary>
            /// 「型 [名前] [&lt;GUID&gt;] {」で始まるデータの物を読みます。今の字句が型の名前です。
            /// 後ろが { に続かなければ、ただのデータとして飛ばします。
            /// </summary>
            private void ParseObject()
            {
                int typeStart = Start, typeLength = Length;
                Mark mark = Save();
                string name = null;

                Next();
                if (Current == Kind.Word)
                {
                    name = TokenText();
                    Next();
                }
                if (Current == Kind.Guid) Next();
                if (Current != Kind.Open)
                {
                    Restore(mark);
                    return;
                }

                if (Same(typeStart, typeLength, "Material"))
                {
                    XMaterial material = ParseMaterial(name);
                    if (material is null) return;
                    if (name != null && !Named.ContainsKey(name)) Named.Add(name, material);
                    if (ListDepth == Depth) Entries.Add(new Entry { Material = material });
                    return;
                }

                int savedList = ListDepth;
                Depth++;
                if (Same(typeStart, typeLength, "MeshMaterialList")) ListDepth = Depth;
                ParseBody(false);
                Depth--;
                ListDepth = savedList;
            }

            /// <summary>「{ 名前 }」「{ 名前 &lt;GUID&gt; }」「{ &lt;GUID&gt; }」の参照を読みます。今の字句が { です。</summary>
            private void ParseReference()
            {
                string name = null;
                bool any = false;
                while (Error is null)
                {
                    Next();
                    if (Current == Kind.Close) break;
                    if (Current == Kind.End)
                    {
                        Fail("参照の「}」がありません。");
                        return;
                    }
                    if (Current == Kind.Open)
                    {
                        // 参照の中にブロックは書けませんが、括弧の対応だけを見て飛ばします。
                        SkipBalanced();
                        continue;
                    }
                    if (Current == Kind.Word && name is null) name = TokenText();
                    if (Current == Kind.Word || Current == Kind.Guid) any = true;
                }
                if (ListDepth == Depth && any) Entries.Add(new Entry { Reference = name });
            }

            /// <summary>Material の中身を読みます。今の字句が { です。値は「赤;緑;青;アルファ;; 鋭さ; 鏡面の赤;緑;青;; 自己発光の赤;緑;青;;」の 11 個です。</summary>
            private XMaterial ParseMaterial(string name)
            {
                var values = new float[11];
                int count = 0;
                string texture = null;
                int startLine = Line;

                while (Error is null)
                {
                    Next();
                    switch (Current)
                    {
                        case Kind.End:
                            Fail($"{startLine} 行目の Material の「}}」がありません。");
                            return null;
                        case Kind.Close:
                            if (count < values.Length)
                            {
                                Fail($"{startLine} 行目の Material の値が足りません ({count} 個。11 個要ります)。");
                                return null;
                            }
                            return new XMaterial
                            {
                                Name = name,
                                TextureFile = texture,
                                Diffuse = new[] { values[0], values[1], values[2], values[3] },
                                Power = values[4],
                                Specular = new[] { values[5], values[6], values[7] },
                                Emissive = new[] { values[8], values[9], values[10] },
                            };
                        case Kind.Open:
                            SkipBalanced();
                            break;
                        case Kind.Word:
                            if (IsNumberToken())
                            {
                                if (count < values.Length)
                                {
                                    if (!float.TryParse(TokenText(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                                    {
                                        Fail($"{Line} 行目の Material に数でない値「{TokenText()}」があります。");
                                        return null;
                                    }
                                    values[count] = value;
                                }
                                count++;
                                break;
                            }
                            {
                                bool isTexture = IsWord("TextureFilename");
                                Mark mark = Save();
                                Next();
                                if (Current == Kind.Word) Next();
                                if (Current == Kind.Guid) Next();
                                if (Current != Kind.Open)
                                {
                                    Restore(mark);
                                    break;
                                }
                                if (isTexture)
                                {
                                    string file = ReadFirstString();
                                    if (texture is null && file != null) texture = file.Trim();
                                }
                                else
                                {
                                    SkipBalanced();
                                }
                            }
                            break;
                    }
                }
                return null;
            }

            /// <summary>ブロックの中の最初の文字列を返し、閉じの } まで進みます。今の字句が { です。</summary>
            private string ReadFirstString()
            {
                string result = null;
                while (Error is null)
                {
                    Next();
                    if (Current == Kind.Close) return result;
                    if (Current == Kind.End)
                    {
                        Fail("TextureFilename の「}」がありません。");
                        return null;
                    }
                    if (Current == Kind.Open) SkipBalanced();
                    else if (Current == Kind.String && result is null) result = Text.Substring(Start, Length);
                }
                return null;
            }

            /// <summary>template の宣言 (template 名前 { … }) を飛ばします。今の字句が template です。</summary>
            private void SkipTemplate()
            {
                while (Error is null)
                {
                    Next();
                    if (Current == Kind.Open)
                    {
                        SkipBalanced();
                        return;
                    }
                    if (Current == Kind.End || Current == Kind.Close)
                    {
                        Fail("template の宣言の「{」がありません。");
                        return;
                    }
                }
            }

            /// <summary>括弧の対応だけを見て、対応する } まで飛ばします。今の字句が { です。</summary>
            private void SkipBalanced()
            {
                int depth = 1;
                int startLine = Line;
                while (depth > 0)
                {
                    Next();
                    if (Current == Kind.Open) depth++;
                    else if (Current == Kind.Close) depth--;
                    else if (Current == Kind.End)
                    {
                        Fail($"{startLine} 行目の「{{」に対応する「}}」がありません。");
                        return;
                    }
                }
            }

            /// <summary>次の字句へ進みます。文字列を作りません。</summary>
            private void Next()
            {
                string text = Text;
                int length = text.Length;
                while (Position < length)
                {
                    char c = text[Position];
                    if (c == '\n')
                    {
                        Line++;
                        Position++;
                    }
                    else if (c == ' ' || c == '\t' || c == '\r' || c == '　' || c == '\f' || c == '\v')
                    {
                        Position++;
                    }
                    else if (c == '#' || c == '/' && Position + 1 < length && text[Position + 1] == '/')
                    {
                        while (Position < length && text[Position] != '\n') Position++;
                    }
                    else
                    {
                        break;
                    }
                }

                if (Position >= length)
                {
                    Current = Kind.End;
                    Start = length;
                    Length = 0;
                    return;
                }

                char first = text[Position];
                switch (first)
                {
                    case '{':
                        Single(Kind.Open);
                        return;
                    case '}':
                        Single(Kind.Close);
                        return;
                    case ';':
                    case ',':
                    case '[':
                    case ']':
                        Single(Kind.Other);
                        return;
                    case '"':
                        {
                            int close = text.IndexOf('"', Position + 1);
                            if (close < 0)
                            {
                                Fail($"{Line} 行目の文字列の「\"」が閉じていません。");
                                Current = Kind.End;
                                Start = length;
                                Length = 0;
                                Position = length;
                                return;
                            }
                            Current = Kind.String;
                            Start = Position + 1;
                            Length = close - Position - 1;
                            for (int i = Start; i < close; i++) if (text[i] == '\n') Line++;
                            Position = close + 1;
                            return;
                        }
                    case '<':
                        {
                            int close = text.IndexOf('>', Position + 1);
                            if (close < 0) close = length - 1;
                            Current = Kind.Guid;
                            Start = Position;
                            Length = close - Position + 1;
                            Position = close + 1;
                            return;
                        }
                }

                int end = Position;
                while (end < length && !IsDelimiter(text, end)) end++;
                Current = Kind.Word;
                Start = Position;
                Length = end - Position;
                Position = end;
            }

            private void Single(Kind kind)
            {
                Current = kind;
                Start = Position;
                Length = 1;
                Position++;
            }

            private static bool IsDelimiter(string text, int index)
            {
                char c = text[index];
                switch (c)
                {
                    case ' ':
                    case '\t':
                    case '\r':
                    case '\n':
                    case '　':
                    case '\f':
                    case '\v':
                    case '{':
                    case '}':
                    case ';':
                    case ',':
                    case '[':
                    case ']':
                    case '"':
                    case '<':
                    case '#':
                        return true;
                    case '/':
                        return index + 1 < text.Length && text[index + 1] == '/';
                    default:
                        return false;
                }
            }

            /// <summary>今の字句が数 (データの値) かどうかです。型と名前は数字で始まりません。</summary>
            private bool IsNumberToken()
            {
                char c = Text[Start];
                return c >= '0' && c <= '9' || c == '-' || c == '+' || c == '.';
            }

            private bool IsWord(string word) => Same(Start, Length, word);

            private bool Same(int start, int length, string word)
                => length == word.Length && string.Compare(Text, start, word, 0, length, StringComparison.OrdinalIgnoreCase) == 0;

            private string TokenText() => Text.Substring(Start, Length);

            private Mark Save() => new Mark { Position = Position, Line = Line };

            private void Restore(Mark mark)
            {
                Position = mark.Position;
                Line = mark.Line;
            }

            private void Fail(string message)
            {
                if (Error is null) Error = message;
            }
        }
    }
}
