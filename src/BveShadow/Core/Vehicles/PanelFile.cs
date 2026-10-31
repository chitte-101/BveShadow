using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>パネルファイルの節の種類です。</summary>
    public enum PanelSectionKind
    {
        /// <summary>[This] (運転台の範囲と背景の絵) です。番号を振りません。</summary>
        This,

        PilotLamp,
        Needle,
        DigitalNumber,
        DigitalGauge,

        /// <summary>[Timetable] です。番号は振りますが、BVE6 では部品ができません。</summary>
        Timetable,

        /// <summary>BVE6 が知らない節 ([LinearGauge] など、openBVE だけの節) です。番号は振りますが、部品はできません。</summary>
        Unknown,
    }

    /// <summary>
    /// パネルファイルの節の 1 つです (車両の仕様 8.3)。書いた値は文字列のまま残し、画像はパネルのフォルダーと合わせて整えたフルパスも持ちます。
    /// 読み込み時に作り、そのあとは書き換えません。
    /// </summary>
    public sealed class PanelSection
    {
        /// <summary>PanelFile.Sections の中の番号 (0 から、[This] も数える) です。</summary>
        public int Index;

        public PanelSectionKind Kind;

        /// <summary>書いたとおりの節の名前 (Pilotlamp、LinearGauge など) です。</summary>
        public string Name;

        /// <summary>HidePanel の Element で指す番号です。1 から数え、[This] は数えません ([This] は 0)。[Timetable] と知らない節は数えます。</summary>
        public int Element;

        /// <summary>見出しの行 (1 から、エディターの行番号と同じ) です。</summary>
        public int HeaderLine;

        /// <summary>節の中身の最後の行です (中身が無ければ見出しの行)。HidePanel の Line は HeaderLine〜EndLine の行で当たります。</summary>
        public int EndLine;

        /// <summary>書いたとおりの Subject です (前後の空白を除く)。書いていなければ null です。</summary>
        public string Subject;

        /// <summary>Subject の名前 (小文字。ats、kmph、true など) です。書いていなければ空です。</summary>
        public string SubjectName = string.Empty;

        /// <summary>Subject の末尾の数 (ats45 の 45) です。無ければ 0 です (BVE と同じく、末尾の数字を添字として切り出します)。</summary>
        public int SubjectIndex;

        /// <summary>書いたとおりの昼と夜の画像です (パネルのフォルダーからの相対)。書いていなければ null です。</summary>
        public string DaytimeImage;
        public string NighttimeImage;

        /// <summary>昼と夜の画像の整えたフルパスです。書いていなければ null です。</summary>
        public string DaytimeImagePath;
        public string NighttimeImagePath;

        /// <summary>Location (パネルの座標 [px]、負の値もある) です。書いていなければ 0, 0 です。</summary>
        public bool HasLocation;
        public int X;
        public int Y;

        public double Layer;

        /// <summary>DigitalNumber の 1 コマの高さ [px] です。書いていなければ 0 です。</summary>
        public int Interval;

        /// <summary>Needle の画像の中の回転の中心です。</summary>
        public bool HasOrigin;
        public int OriginX;
        public int OriginY;

        /// <summary>Needle と DigitalGauge の Radius です。</summary>
        public double Radius;

        /// <summary>節の直前のコメントの行と、見出しの後ろのコメントです (「ハイビーム」など。ログと下書きの手がかり)。無ければ空です。</summary>
        public string Comment = string.Empty;

        /// <summary>BVE6 で部品になる節 (PilotLamp・Needle・DigitalNumber・DigitalGauge) かどうかです。</summary>
        public bool CreatesElement => ElementKind.HasValue;

        /// <summary>部品の種類です。部品にならない節では null です。</summary>
        public PanelElementKind? ElementKind
        {
            get
            {
                switch (Kind)
                {
                    case PanelSectionKind.PilotLamp: return PanelElementKind.PilotLamp;
                    case PanelSectionKind.Needle: return PanelElementKind.Needle;
                    case PanelSectionKind.DigitalNumber: return PanelElementKind.DigitalNumber;
                    case PanelSectionKind.DigitalGauge: return PanelElementKind.DigitalGauge;
                    default: return null;
                }
            }
        }

        /// <summary>Subject が atsN (ATS プラグインのパネルの値) かどうかです。</summary>
        public bool IsAts => SubjectName == PanelSubject.AtsName;

        /// <summary>Subject = true (運転台の絵など、いつも出す部品) かどうかです。どの選び方でも隠しません。</summary>
        public bool IsAlwaysOn => SubjectName == PanelSubject.TrueName;

        /// <summary>Line で指した行が、この節の中かどうかです。</summary>
        public bool ContainsLine(int line) => line >= HeaderLine && line <= EndLine;

        /// <summary>ログに出す短い形 (「116 行目 [DigitalNumber] ats45 hdlight2.png」) です。</summary>
        public string Describe()
        {
            string image = FileNameOf(DaytimeImage) ?? FileNameOf(NighttimeImage);
            string text = $"{HeaderLine} 行目 [{Name}]";
            if (Subject != null) text += " " + Subject;
            if (image != null) text += " " + image;
            return text;
        }

        /// <summary>昼の画像 (無ければ夜の画像) のファイル名です。無ければ null です。</summary>
        public string ImageName => FileNameOf(DaytimeImage) ?? FileNameOf(NighttimeImage);

        internal static string FileNameOf(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string text = path.Trim().Replace('/', '\\');
            int slash = text.LastIndexOf('\\');
            return slash < 0 ? text : text.Substring(slash + 1);
        }

        public override string ToString() => Describe();
    }

    /// <summary>
    /// 運転台のパネルファイル (BveTs Instrument Panel 2.00・2.01、BVE4 の Version 1.0。拡張子 .txt と .cfg) を BveShadow が自分で読んだ結果です
    /// (車両の仕様 8.3)。BVE は読み終えた部品を Layer で並べ替える (不安定な並べ替え) ので、作者に見せる番号と行はこのファイルの順で決めます。
    /// <list type="bullet">
    /// <item>文字コードは PanelText.Decode (BOM → 見出しの指定 → 厳密な UTF-8 → cp932) で決めます。</item>
    /// <item>節の見出しは行の頭の [名前] だけを読み、] の後ろは捨てます ([PilotLamp];ハイビーム と [PilotLamp]#ハイビーム も読めます)。節の名前とキーは大文字と小文字を区別しません。</item>
    /// <item>コメントは ; から行の終わりと、行頭の # と // です (値の #FF0000 は残します)。コメントアウトした節は数えません。</item>
    /// <item>[This] は途中にあっても読みます。</item>
    /// </list>
    /// 読み込み時にだけ使います。
    /// </summary>
    public sealed class PanelFile
    {
        /// <summary>文字列に残った BOM (U+FEFF) です。目に見えない字をソースに書かないため、数で書きます。</summary>
        private const char ByteOrderMark = (char)0xFEFF;

        private static readonly Regex HeaderPattern = new Regex(
            @"^(?:bvets\s+instrument\s+panel\s+(?<version>[0-9.]+)|version\s*=?\s*(?<version>[0-9.]+))\s*(?::\s*(?<encoding>.*))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>パネルファイルの整えたフルパスです。分からなければ null です。</summary>
        public string Path;

        /// <summary>画像のパスの基準にするフォルダーです。</summary>
        public string Directory;

        /// <summary>どの文字コードで読んだかです (ログに出すため)。</summary>
        public string EncodingName;

        /// <summary>見出しの行 (書いたとおり) です。</summary>
        public string Header = string.Empty;

        /// <summary>見出しの版 (1.0、2.00、2.01 など) です。見出しが分からなければ空です。</summary>
        public string HeaderVersion = string.Empty;

        /// <summary>見出しがパネルファイルの形 (bvets instrument panel … か version …) だったかどうかです。</summary>
        public bool HeaderRecognized;

        /// <summary>最初の [This] です。無ければ null です。</summary>
        public PanelSection This;

        /// <summary>[This] の Left・Top・Right・Bottom です (Coverage の分母)。書いていなければ null です。</summary>
        public int? Left;
        public int? Top;
        public int? Right;
        public int? Bottom;

        /// <summary>すべての節です (ファイルの順、[This] も含む)。</summary>
        public readonly List<PanelSection> Sections = new List<PanelSection>();

        /// <summary>[This] を除いた節です (Element の順。Elements[n - 1] が Element n)。</summary>
        public readonly List<PanelSection> Elements = new List<PanelSection>();

        /// <summary>ファイルの行の数です。</summary>
        public int LineCount;

        /// <summary>[This] の範囲 (Left・Top・Right・Bottom) が書いてあるかどうかです。</summary>
        public bool HasThisRect => Left.HasValue && Top.HasValue && Right.HasValue && Bottom.HasValue && Right.Value > Left.Value && Bottom.Value > Top.Value;

        /// <summary>BVE6 で部品になる節の数です。</summary>
        public int ElementSectionCount
        {
            get
            {
                int count = 0;
                foreach (PanelSection section in Elements) if (section.CreatesElement) count++;
                return count;
            }
        }

        /// <summary>Element n の節です (1 から)。無ければ null です。</summary>
        public PanelSection FindElement(int element) => element >= 1 && element <= Elements.Count ? Elements[element - 1] : null;

        /// <summary>その行を含む節です ([This] も含む)。無ければ null です。</summary>
        public PanelSection FindLine(int line)
        {
            foreach (PanelSection section in Sections)
                if (section.ContainsLine(line)) return section;
            return null;
        }

        /// <summary>ファイルを読みます。読めなければ null を返し、reason に理由を書きます。</summary>
        public static PanelFile Read(string path, out string reason)
        {
            reason = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                reason = "パネルファイルのパスが分かりません。";
                return null;
            }
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException
                || ex is System.Security.SecurityException)
            {
                reason = ex.Message;
                return null;
            }
            return Parse(bytes, path);
        }

        /// <summary>バイト列を読みます。path は画像のパスの基準 (パネルファイルのパス) です。</summary>
        public static PanelFile Parse(byte[] bytes, string path)
        {
            string text = PanelText.Decode(bytes, out string encodingName);
            PanelFile file = ParseText(text, path);
            file.EncodingName = encodingName;
            return file;
        }

        /// <summary>文字列を読みます (文字コードを決めたあと)。</summary>
        public static PanelFile ParseText(string text, string path)
        {
            var file = new PanelFile
            {
                Path = string.IsNullOrWhiteSpace(path) ? null : PathPattern.Normalize(path),
                EncodingName = ProfileText.Utf8,
            };
            file.Directory = VehicleIdentity.DirectoryOf(file.Path);
            new Reader(file).Run(text ?? string.Empty);
            return file;
        }

        /// <summary>行からコメントを除きます: 行頭の # と // は行全体、ほかは ; から後ろです。comment にはコメントの中身を入れます。</summary>
        public static string StripComment(string line, out string comment)
        {
            comment = string.Empty;
            if (line is null) return string.Empty;
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("#", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                comment = trimmed.TrimStart('#', '/').Trim();
                return string.Empty;
            }
            int semicolon = line.IndexOf(';');
            if (semicolon < 0) return line;
            comment = line.Substring(semicolon + 1).Trim(';', ' ', '\t');
            return line.Substring(0, semicolon);
        }

        private sealed class Reader
        {
            private readonly PanelFile File;
            private PanelSection Current;
            private string PendingComment = string.Empty;

            public Reader(PanelFile file)
            {
                File = file;
            }

            public void Run(string text)
            {
                string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                File.LineCount = lines.Length;
                int index = 0;
                while (index < lines.Length && lines[index].Trim().TrimStart(ByteOrderMark).Trim().Length == 0) index++;
                if (index < lines.Length)
                {
                    string header = lines[index].Trim().TrimStart(ByteOrderMark).Trim();
                    Match match = HeaderPattern.Match(header);
                    if (match.Success)
                    {
                        File.Header = header;
                        File.HeaderVersion = match.Groups["version"].Value;
                        File.HeaderRecognized = true;
                        index++;
                    }
                }

                for (; index < lines.Length; index++)
                {
                    int lineNumber = index + 1;
                    string line = StripComment(lines[index], out string comment).Trim();
                    if (line.Length == 0)
                    {
                        // 節の直前のコメントの行が、その節の説明です (「;ハイビーム」)。空の行では消しません。
                        // コメントアウトしたキーの行 (「;NighttimeImage = …」) と節の見出しは、説明にしません。
                        if (comment.Length > 0 && !IsCommentedOutLine(comment)) PendingComment = comment;
                        continue;
                    }
                    if (line.StartsWith("[", StringComparison.Ordinal))
                    {
                        StartSection(line, comment, lineNumber);
                        continue;
                    }
                    if (Current is null) continue;
                    Current.EndLine = lineNumber;
                    int equal = line.IndexOf('=');
                    if (equal <= 0) continue;
                    string key = line.Substring(0, equal).Trim().ToLowerInvariant();
                    string value = Unquote(line.Substring(equal + 1).Trim());
                    if (Current.Kind == PanelSectionKind.This) ReadThis(key, value);
                    else ReadElement(key, value);
                }
            }

            private void StartSection(string line, string comment, int lineNumber)
            {
                int close = line.IndexOf(']');
                string name = (close > 0 ? line.Substring(1, close - 1) : line.Substring(1)).Trim();
                // 見出しの後ろ (] より後ろの「#ハイビーム」と、; から後ろのコメント) は、説明として残します。
                string trailing = close > 0 ? line.Substring(close + 1).Trim().TrimStart('#', '/', ';').Trim() : string.Empty;
                if (comment.Length > 0) trailing = (trailing + " " + comment).Trim();
                var section = new PanelSection
                {
                    Index = File.Sections.Count,
                    Kind = KindOf(name),
                    Name = name,
                    HeaderLine = lineNumber,
                    EndLine = lineNumber,
                    Comment = (PendingComment + " " + trailing).Trim(),
                };
                PendingComment = string.Empty;
                File.Sections.Add(section);
                if (section.Kind == PanelSectionKind.This)
                {
                    if (File.This is null) File.This = section;
                }
                else
                {
                    File.Elements.Add(section);
                    section.Element = File.Elements.Count;
                }
                Current = section;
            }

            private void ReadThis(string key, string value)
            {
                // 2 つ目の [This] の値は、最初の [This] の範囲には使いません (BVE の扱いは確かめていません)。
                bool first = ReferenceEquals(Current, File.This);
                switch (key)
                {
                    case "left": if (first && TryInt(value, out int left)) File.Left = left; break;
                    case "top": if (first && TryInt(value, out int top)) File.Top = top; break;
                    case "right": if (first && TryInt(value, out int right)) File.Right = right; break;
                    case "bottom": if (first && TryInt(value, out int bottom)) File.Bottom = bottom; break;
                    case "daytimeimage": SetImage(value, true); break;
                    case "nighttimeimage": SetImage(value, false); break;
                }
            }

            private void ReadElement(string key, string value)
            {
                switch (key)
                {
                    case "subject":
                        Current.Subject = value.Length == 0 ? null : value;
                        PanelSubject.TryParse(value, out string name, out int subjectIndex);
                        Current.SubjectName = name;
                        Current.SubjectIndex = subjectIndex;
                        break;
                    case "location":
                        if (TryPoint(value, out int x, out int y))
                        {
                            Current.HasLocation = true;
                            Current.X = x;
                            Current.Y = y;
                        }
                        break;
                    case "daytimeimage": SetImage(value, true); break;
                    case "nighttimeimage": SetImage(value, false); break;
                    case "layer":
                        if (TryNumber(value, out double layer)) Current.Layer = layer;
                        break;
                    case "interval":
                        if (TryInt(value, out int interval) && interval > 0) Current.Interval = interval;
                        break;
                    case "origin":
                        if (TryPoint(value, out int ox, out int oy))
                        {
                            Current.HasOrigin = true;
                            Current.OriginX = ox;
                            Current.OriginY = oy;
                        }
                        break;
                    case "radius":
                        if (TryNumber(value, out double radius) && radius > 0) Current.Radius = radius;
                        break;
                }
            }

            private void SetImage(string value, bool day)
            {
                string written = value.Length == 0 ? null : value;
                string full = written is null ? null : Resolve(File.Directory, written);
                if (day)
                {
                    Current.DaytimeImage = written;
                    Current.DaytimeImagePath = full;
                }
                else
                {
                    Current.NighttimeImage = written;
                    Current.NighttimeImagePath = full;
                }
            }
        }

        private static readonly HashSet<string> PanelKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "subject", "location", "daytimeimage", "nighttimeimage", "transparentcolor", "layer", "color", "radius", "initialangle", "lastangle",
            "minimum", "maximum", "stoppin", "tilt", "naturalfreq", "dampingratio", "origin", "step", "interval", "width", "height",
            "resolution", "left", "top", "right", "bottom", "center", "perspective",
        };

        /// <summary>コメントの中身が、コメントアウトした節の見出しかキーの行かどうかです。</summary>
        private static bool IsCommentedOutLine(string comment)
        {
            string text = comment.Trim();
            if (text.StartsWith("[", StringComparison.Ordinal)) return true;
            int equal = text.IndexOf('=');
            return equal > 0 && PanelKeys.Contains(text.Substring(0, equal).Trim());
        }

        private static PanelSectionKind KindOf(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "this": return PanelSectionKind.This;
                case "pilotlamp": return PanelSectionKind.PilotLamp;
                case "needle": return PanelSectionKind.Needle;
                case "digitalnumber": return PanelSectionKind.DigitalNumber;
                case "digitalgauge": return PanelSectionKind.DigitalGauge;
                case "timetable": return PanelSectionKind.Timetable;
                default: return PanelSectionKind.Unknown;
            }
        }

        private static string Unquote(string value)
        {
            if (value.Length >= 2 && ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                return value.Substring(1, value.Length - 2).Trim();
            return value;
        }

        private static bool TryNumber(string value, out double result)
            => double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                && !double.IsNaN(result) && !double.IsInfinity(result) && Math.Abs(result) < 1e7;

        private static bool TryInt(string value, out int result)
        {
            result = 0;
            if (!TryNumber(value, out double number)) return false;
            result = (int)Math.Round(number);
            return true;
        }

        private static bool TryPoint(string value, out int x, out int y)
        {
            x = 0;
            y = 0;
            string[] parts = value.Split(',');
            if (parts.Length < 2 || !TryInt(parts[0], out x) || !TryInt(parts[1], out y))
            {
                x = 0;
                y = 0;
                return false;
            }
            return true;
        }

        /// <summary>「パネルのフォルダー + 値」を整えます (BVE と同じく Path.Combine。他の作者のフォルダーへの ..\ も解きます)。</summary>
        private static string Resolve(string directory, string file)
        {
            try
            {
                string combined = directory is null || System.IO.Path.IsPathRooted(file) ? file : System.IO.Path.Combine(directory, file);
                return PathPattern.Normalize(combined);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return PathPattern.NormalizePattern(file);
            }
        }

        public override string ToString() => $"{Path} ({HeaderVersion}、節 {Sections.Count} 個)";
    }
}
