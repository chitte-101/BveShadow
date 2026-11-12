using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.RouteProfileCheck
{
    /// <summary>範囲の端を確かめる手がかりの種類です (仕様 13.3)。</summary>
    internal enum ClueKind
    {
        /// <summary>霧 (Legacy.Fog、Fog.*) が変わる所です。</summary>
        Fog,

        /// <summary>CabIlluminance.Set / Interpolate です。トンネルの中ではトンネル灯に合わせて明滅します。</summary>
        CabIlluminance,

        /// <summary>トンネルの壁の Repeater の始まりと終わりです。</summary>
        Wall,

        /// <summary>マップのコメント (# や //) です。</summary>
        Comment,
    }

    /// <summary>マップの中の 1 つの手がかりです。</summary>
    internal struct MapClue
    {
        public ClueKind Kind;
        public double Location;
        public string Text;

        /// <summary>CabIlluminance の値です (ほかは NaN)。</summary>
        public double Value;

        public string File;
        public int Line;
    }

    /// <summary>マップが読み込んだストラクチャーの 1 つのキーです。同じキーを複数のリストが定義したときは、後に読んだリストの値です (BVE と同じ)。</summary>
    internal sealed class MapStructureKey
    {
        public string Key;
        public string ListPath;
        public string XPath;
    }

    /// <summary>マップを読んで分かったことです。</summary>
    internal sealed class MapData
    {
        public string Path;
        public bool Exists;
        public string EncodingName;

        /// <summary>Station[…].Put を書いた順の駅です (停車場リストの 2 列目の駅名と、書いた所の距離程)。</summary>
        public readonly List<StationPoint> Stations = new List<StationPoint>();

        public readonly List<string> StationLists = new List<string>();
        public readonly List<string> StructureLists = new List<string>();
        public readonly List<MapStructureKey> StructureKeys = new List<MapStructureKey>();
        public readonly List<MapClue> Clues = new List<MapClue>();

        /// <summary>読めなかったファイルや、知らない駅のキーなどの知らせです。</summary>
        public readonly List<string> Notes = new List<string>();

        /// <summary>読んだファイル (Include したものを含む) です。</summary>
        public readonly List<string> Files = new List<string>();

        public double FirstDistance = double.NaN;
        public double LastDistance = double.NaN;

        /// <summary>自線のカーブの節です (距離程 [m] と曲率 [1/m]、右カーブが正)。緩和曲線は 1 m ごとの節にしてあります。TrackGeometry.Build に渡す形です。</summary>
        public readonly List<double> CurveLocations = new List<double>();
        public readonly List<double> Curvatures = new List<double>();

        /// <summary>読んだカーブの文 (Curve.* と Legacy.Curve / Legacy.Turn) の数です。</summary>
        public int CurveStatements;
    }

    /// <summary>
    /// BVE のマップ (BveTs Map 2.xx) を、範囲の確かめに要る文だけ読みます。路線のファイルは読むだけで、何も書きません。
    /// 読む文: 距離程、変数 ($x = …)、include、Structure.Load、Station.Load、Station[…].Put、Legacy.Fog と Fog.*、
    /// CabIlluminance.Set / Interpolate、壁の Repeater[…].Begin / Begin0 / End、# と // のコメント。
    /// 自線のカーブ (Curve.* と Legacy.Curve / Legacy.Turn) も読み、Sun{} の点の確かめに使う線路の形にします。
    /// ほかの文 (Track、Structure[…].Put など) は飛ばします。
    /// </summary>
    internal sealed class MapScan
    {
        private const int MaxIncludeDepth = 16;

        private readonly MapData Data;
        private readonly string WallPattern;
        private readonly Dictionary<string, object> Variables = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, KeyValuePair<string, bool>> StationNames = new Dictionary<string, KeyValuePair<string, bool>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MapStructureKey> StructureIndex = new Dictionary<string, MapStructureKey>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> Reading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> MissingStationKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private double Distance;

        private MapScan(string mapPath, string wallPattern)
        {
            Data = new MapData { Path = PathPattern.Normalize(mapPath) };
            WallPattern = string.IsNullOrEmpty(wallPattern) ? "Wall*" : wallPattern;
        }

        /// <summary>マップを読みます。wallPattern はトンネルの壁とみなす Repeater のキーのパターンです (既定 Wall*)。</summary>
        public static MapData Scan(string mapPath, string wallPattern)
        {
            var scan = new MapScan(mapPath, wallPattern);
            scan.Data.Exists = File.Exists(scan.Data.Path);
            if (scan.Data.Exists)
            {
                scan.ReadFile(scan.Data.Path, 0);
                scan.BuildCurves();
            }
            else scan.Data.Notes.Add("マップのファイルがありません。");
            return scan.Data;
        }

        // ---- ファイル -----------------------------------------------------------------------

        private void ReadFile(string path, int depth)
        {
            if (depth > MaxIncludeDepth)
            {
                Data.Notes.Add($"include が深すぎるので {path} を読みません。");
                return;
            }
            if (!Reading.Add(path))
            {
                Data.Notes.Add($"{path} を自分の中で include しているので、2 回目は読みません。");
                return;
            }
            try
            {
                string text = TextFiles.Read(path, out string encodingName, out string reason);
                if (text is null)
                {
                    Data.Notes.Add($"{path} を読めません: {reason}");
                    return;
                }
                if (depth == 0) Data.EncodingName = encodingName;
                Data.Files.Add(path);

                // 1 行目がマップの頭 (BveTs Map 2.00 など) なら飛ばします。
                int start = 0, line = 1;
                int firstEnd = text.IndexOf('\n');
                string first = (firstEnd < 0 ? text : text.Substring(0, firstEnd)).TrimStart('﻿', ' ', '\t');
                if (first.StartsWith("BveTs Map", StringComparison.OrdinalIgnoreCase))
                {
                    start = firstEnd < 0 ? text.Length : firstEnd + 1;
                    line = 2;
                }
                else if (depth == 0)
                {
                    Data.Notes.Add($"{Path.GetFileName(path)} の 1 行目がマップの頭 (BveTs Map) ではありません。");
                }
                ReadStatements(text, start, line, path, depth);
            }
            finally
            {
                Reading.Remove(path);
            }
        }

        /// <summary>文を「;」で区切って順に実行します。文字列 ('…') の中の「;」と「#」は区切りにしません。コメントは手がかりとして残します。</summary>
        private void ReadStatements(string text, int start, int line, string path, int depth)
        {
            string fileName = Path.GetFileName(path);
            string directory = Path.GetDirectoryName(path);
            var statement = new StringBuilder();
            int statementLine = line;
            bool inQuote = false;
            for (int i = start; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\n')
                {
                    line++;
                    inQuote = false;
                    if (statement.Length > 0) statement.Append(' ');
                    continue;
                }
                if (c == '\r') continue;
                // 表計算ソフトから書き出したマップは、文を "…" で囲んでいます ("Station['sta4'].Put(-1, -5, 5);")。BVE と同じく " は読み飛ばします。
                if (c == '"' && !inQuote) continue;
                if (inQuote)
                {
                    statement.Append(c);
                    if (c == '\'') inQuote = false;
                    continue;
                }
                if (c == '#' || c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    int end = text.IndexOf('\n', i);
                    if (end < 0) end = text.Length;
                    string comment = text.Substring(i, end - i).TrimEnd('\r').Trim();
                    AddClue(ClueKind.Comment, comment, double.NaN, fileName, line);
                    i = end - 1;
                    continue;
                }
                if (c == ';')
                {
                    Execute(statement.ToString().Trim(), directory, fileName, statementLine, depth);
                    statement.Clear();
                    continue;
                }
                if (statement.Length == 0)
                {
                    if (char.IsWhiteSpace(c) || c == '　') continue;
                    statementLine = line;
                }
                if (c == '\'') inQuote = true;
                statement.Append(c);
            }
        }

        // ---- 文 -------------------------------------------------------------------------------

        private void Execute(string statement, string directory, string fileName, int line, int depth)
        {
            if (statement.Length == 0) return;

            if (statement.StartsWith("include", StringComparison.OrdinalIgnoreCase) && (statement.Length == 7 || !IsIdentifierChar(statement[7])))
            {
                string file = ToText(Evaluate(statement.Substring(7)));
                if (string.IsNullOrWhiteSpace(file))
                {
                    Data.Notes.Add($"{fileName} {line} 行目の include のファイル名を読めません。");
                    return;
                }
                ReadFile(TextFiles.Resolve(directory, file), depth + 1);
                return;
            }

            if (statement[0] == '$')
            {
                int eq = statement.IndexOf('=');
                if (eq > 1)
                {
                    Variables[statement.Substring(1, eq - 1).Trim()] = Evaluate(statement.Substring(eq + 1));
                    return;
                }
                // 「=」が無ければ、変数で始まる距離程の式です ($pt_a + 20;)。下で距離程として読みます。
            }

            if (TryParseCall(statement, out string name, out string key, out List<string> members, out List<string> args))
            {
                ExecuteCall(name, key, members, args, directory, fileName, line);
                return;
            }

            object value = Evaluate(statement);
            if (value is double distance && !double.IsNaN(distance) && !double.IsInfinity(distance))
            {
                Distance = distance;
                if (double.IsNaN(Data.FirstDistance) || distance < Data.FirstDistance) Data.FirstDistance = distance;
                if (double.IsNaN(Data.LastDistance) || distance > Data.LastDistance) Data.LastDistance = distance;
            }
        }

        private void ExecuteCall(string name, string key, List<string> members, List<string> args, string directory, string fileName, int line)
        {
            string member = members[members.Count - 1];
            string argText = string.Join(", ", args);
            switch (name)
            {
                case "structure":
                    if (key is null && members.Count == 1 && member == "load" && args.Count > 0) LoadStructureList(TextFiles.Resolve(directory, ToText(Evaluate(args[0]))));
                    break;

                case "station":
                    if (key is null && members.Count == 1 && member == "load" && args.Count > 0) LoadStationList(TextFiles.Resolve(directory, ToText(Evaluate(args[0]))));
                    else if (key != null && members.Count == 1 && member == "put") PutStation(key, fileName, line);
                    break;

                case "legacy":
                    if (members.Count == 1 && member == "fog") AddClue(ClueKind.Fog, $"Legacy.Fog({argText})", double.NaN, fileName, line);
                    else if (members.Count == 1 && member == "curve") AddCurve(CurveKind.Change, args, fileName, line);
                    else if (members.Count == 1 && member == "turn") AddCurve(CurveKind.Turn, args, fileName, line);
                    break;

                case "curve":
                    if (key != null || members.Count != 1) break;
                    switch (member)
                    {
                        case "begintransition": AddCurve(CurveKind.BeginTransition, args, fileName, line); break;
                        case "begin":
                        case "begincircular": AddCurve(CurveKind.Begin, args, fileName, line); break;
                        case "change": AddCurve(CurveKind.Change, args, fileName, line); break;
                        case "end": AddCurve(CurveKind.End, args, fileName, line); break;
                        case "interpolate": AddCurve(CurveKind.Interpolate, args, fileName, line); break;
                    }
                    break;

                case "fog":
                    AddClue(ClueKind.Fog, $"Fog.{Capitalize(member)}({argText})", double.NaN, fileName, line);
                    break;

                case "cabilluminance":
                    if (members.Count == 1 && (member == "set" || member == "interpolate"))
                    {
                        double value = args.Count > 0 ? ToNumber(Evaluate(args[0])) : double.NaN;
                        AddClue(ClueKind.CabIlluminance, $"CabIlluminance.{Capitalize(member)}({argText})", value, fileName, line);
                    }
                    break;

                case "repeater":
                    if (key != null && members.Count == 1 && (member == "begin" || member == "begin0" || member == "end") && PathPattern.MatchWhole(WallPattern, key))
                    {
                        string text = $"Repeater['{key}'].{Capitalize(member)}";
                        if (member != "end")
                        {
                            // 後ろの文字列の引数が、並べるストラクチャーのキーです。
                            var structures = new List<string>();
                            int first = member == "begin" ? 10 : 4;
                            for (int i = first; i < args.Count; i++)
                            {
                                string structure = ToText(Evaluate(args[i]));
                                if (string.IsNullOrWhiteSpace(structure)) continue;
                                // .x の名前も添えます (トンネルの壁か、ほかの壁かを見分けるため)。
                                if (StructureIndex.TryGetValue(structure, out MapStructureKey record) && record.XPath != null)
                                    structure += " = " + Path.GetFileName(record.XPath);
                                structures.Add(structure);
                            }
                            if (structures.Count > 0) text += " (" + string.Join(", ", structures) + ")";
                        }
                        AddClue(ClueKind.Wall, text, double.NaN, fileName, line);
                    }
                    break;
            }
        }

        // ---- カーブ -----------------------------------------------------------------------------

        private enum CurveKind
        {
            /// <summary>Curve.BeginTransition: ここから次の節まで、曲率をなめらかに変えます。</summary>
            BeginTransition,

            /// <summary>Curve.Begin / BeginCircular: ここから先の半径です (0 は直線)。</summary>
            Begin,

            /// <summary>Curve.Change、Legacy.Curve: ここで半径を切り替えます (0 は直線)。</summary>
            Change,

            /// <summary>Curve.End: ここから先は直線です。</summary>
            End,

            /// <summary>Curve.Interpolate: ここでの半径です。前の節との間は曲率をなめらかに変えます。</summary>
            Interpolate,

            /// <summary>Legacy.Turn: ここで向きを変えます (値は横ずれ ÷ 進み)。</summary>
            Turn,
        }

        private struct CurveStatement
        {
            public CurveKind Kind;
            public double Location;
            public double Value;
            public bool HasValue;
            public int Order;
        }

        private readonly List<CurveStatement> CurveList = new List<CurveStatement>();

        private void AddCurve(CurveKind kind, List<string> args, string fileName, int line)
        {
            double value = double.NaN;
            bool hasValue = args.Count > 0 && args[0].Length > 0;
            if (hasValue)
            {
                value = ToNumber(Evaluate(args[0]));
                if (double.IsNaN(value) || double.IsInfinity(value))
                {
                    Data.Notes.Add($"{fileName} {line} 行目のカーブの値を読めないので、この文を飛ばします。");
                    return;
                }
            }
            else if (kind == CurveKind.Begin || kind == CurveKind.Change || kind == CurveKind.Turn)
            {
                return;
            }
            CurveList.Add(new CurveStatement { Kind = kind, Location = Distance, Value = value, HasValue = hasValue, Order = CurveList.Count });
        }

        /// <summary>
        /// カーブの文を距離程の順に並べ、節 (距離程と曲率) にします。BVE と同じく、書いた順ではなく距離程の順に効きます。
        /// 緩和曲線 (BeginTransition から次の節まで、Interpolate どうしの間) は、曲率が距離にまっすぐ比例して変わるとして 1 m ごとの節にします
        /// (BVE の緩和曲線の関数がサイン半波長でも、区間の向きの変わり方は同じです)。Legacy.Turn は長さ 1 m のカーブにします。
        /// </summary>
        private void BuildCurves()
        {
            Data.CurveStatements = CurveList.Count;
            if (CurveList.Count == 0) return;
            CurveList.Sort((a, b) =>
            {
                int byLocation = a.Location.CompareTo(b.Location);
                return byLocation != 0 ? byLocation : a.Order.CompareTo(b.Order);
            });

            double current = 0;          // 最後の節の曲率
            double nodeLocation = double.NaN;
            bool ramp = false;           // 最後の節から次の節まで、なめらかに変える
            foreach (CurveStatement statement in CurveList)
            {
                double s = statement.Location;
                switch (statement.Kind)
                {
                    case CurveKind.BeginTransition:
                        // 前の Interpolate からの区間は、値が変わらないので節を置くだけです。
                        Step(s, current);
                        nodeLocation = s;
                        ramp = true;
                        break;

                    case CurveKind.Turn:
                        // 1 m の間に atan(値) だけ曲げます。
                        Step(s, current + Math.Atan(statement.Value));
                        Step(s + 1, current);
                        break;

                    default:
                        double target = statement.Kind == CurveKind.End ? 0
                            : !statement.HasValue ? current
                            : statement.Value == 0 ? 0 : 1 / statement.Value;
                        bool smooth = ramp || statement.Kind == CurveKind.Interpolate && !double.IsNaN(nodeLocation);
                        if (smooth && s > nodeLocation && target != current) Ramp(nodeLocation, current, s, target);
                        Step(s, target);
                        current = target;
                        nodeLocation = s;
                        ramp = false;
                        break;
                }
            }
        }

        private void Step(double location, double curvature)
        {
            Data.CurveLocations.Add(location);
            Data.Curvatures.Add(curvature);
        }

        /// <summary>from から to まで、曲率を a から b へまっすぐ変えます。1 m ほどの区間に分け、区間の真ん中の値を置きます。</summary>
        private void Ramp(double from, double a, double to, double b)
        {
            double length = to - from;
            int steps = Math.Max(1, (int)Math.Ceiling(length));
            for (int i = 0; i < steps; i++)
                Step(from + length * i / steps, a + (b - a) * (i + 0.5) / steps);
        }

        private void AddClue(ClueKind kind, string text, double value, string fileName, int line)
        {
            Data.Clues.Add(new MapClue { Kind = kind, Location = Distance, Text = text, Value = value, File = fileName, Line = line });
        }

        private static string Capitalize(string member) => member.Length == 0 ? member : char.ToUpperInvariant(member[0]) + member.Substring(1);

        // ---- リスト -----------------------------------------------------------------------------

        private void LoadStructureList(string path)
        {
            if (path is null) return;
            Data.StructureLists.Remove(path);
            Data.StructureLists.Add(path);
            if (!StructureListFile.TryRead(path, out List<StructureListEntry> entries, out string reason))
            {
                Data.Notes.Add($"ストラクチャーリスト {path} を読めません: {reason}");
                return;
            }
            foreach (StructureListEntry entry in entries)
            {
                if (!StructureIndex.TryGetValue(entry.Key, out MapStructureKey record))
                {
                    record = new MapStructureKey { Key = entry.Key };
                    StructureIndex.Add(entry.Key, record);
                    Data.StructureKeys.Add(record);
                }
                record.ListPath = path;
                record.XPath = entry.XPath;
            }
        }

        /// <summary>停車場リストを読みます。1 列目がキー、2 列目が駅名、3 列目 (到着時刻) が p なら通過です。</summary>
        private void LoadStationList(string path)
        {
            if (path is null) return;
            Data.StationLists.Add(path);
            string text = TextFiles.Read(path, out _, out string reason);
            if (text is null)
            {
                Data.Notes.Add($"停車場リスト {path} を読めません: {reason}");
                return;
            }
            string[] lines = text.Split('\n');
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash);
                string[] fields = line.Split(',');
                if (fields.Length < 2) continue;
                string key = TextFiles.StripQuotes(fields[0]);
                if (key.Length == 0) continue;
                string arrival = fields.Length > 2 ? TextFiles.StripQuotes(fields[2]) : string.Empty;
                StationNames[key] = new KeyValuePair<string, bool>(TextFiles.StripQuotes(fields[1]), arrival.Equals("p", StringComparison.OrdinalIgnoreCase));
            }
        }

        private void PutStation(string key, string fileName, int line)
        {
            if (!StationNames.TryGetValue(key, out KeyValuePair<string, bool> station))
            {
                if (MissingStationKeys.Add(key)) Data.Notes.Add($"{fileName} {line} 行目の Station['{key}'] は停車場リストにありません。");
                return;
            }
            Data.Stations.Add(new StationPoint(station.Key, Distance, station.Value));
        }

        // ---- 文の形 -----------------------------------------------------------------------------

        /// <summary>
        /// 「名前[キー].メンバー(引数)」「名前.メンバー.メンバー(引数)」の形の文を分けます。名前とメンバーは小文字にします。
        /// </summary>
        private bool TryParseCall(string statement, out string name, out string key, out List<string> members, out List<string> args)
        {
            name = null;
            key = null;
            members = new List<string>();
            args = new List<string>();
            int p = 0;
            name = ReadIdentifier(statement, ref p);
            if (name is null) return false;
            name = name.ToLowerInvariant();
            SkipSpace(statement, ref p);
            if (p < statement.Length && statement[p] == '[')
            {
                int close = FindClose(statement, p, '[', ']');
                if (close < 0) return false;
                key = ToText(Evaluate(statement.Substring(p + 1, close - p - 1)));
                p = close + 1;
            }
            while (true)
            {
                SkipSpace(statement, ref p);
                if (p >= statement.Length || statement[p] != '.') break;
                p++;
                SkipSpace(statement, ref p);
                string member = ReadIdentifier(statement, ref p);
                if (member is null) return false;
                members.Add(member.ToLowerInvariant());
            }
            SkipSpace(statement, ref p);
            if (members.Count == 0 || p >= statement.Length || statement[p] != '(') return false;
            int last = FindClose(statement, p, '(', ')');
            if (last < 0) return false;
            args = SplitArguments(statement.Substring(p + 1, last - p - 1));
            return true;
        }

        private static string ReadIdentifier(string text, ref int p)
        {
            SkipSpace(text, ref p);
            int start = p;
            while (p < text.Length && IsIdentifierChar(text[p])) p++;
            if (p == start || char.IsDigit(text[start])) return null;
            return text.Substring(start, p - start);
        }

        private static bool IsIdentifierChar(char c) => c == '_' || c < 128 && char.IsLetterOrDigit(c);

        private static void SkipSpace(string text, ref int p)
        {
            while (p < text.Length && (char.IsWhiteSpace(text[p]) || text[p] == '　')) p++;
        }

        /// <summary>対応する閉じ括弧の位置です (文字列の中は数えません)。</summary>
        private static int FindClose(string text, int open, char openChar, char closeChar)
        {
            int depth = 0;
            bool quote = false;
            for (int i = open; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\'') quote = !quote;
                if (quote) continue;
                if (c == openChar) depth++;
                else if (c == closeChar && --depth == 0) return i;
            }
            return -1;
        }

        /// <summary>引数を「,」で分けます (文字列と括弧の中の「,」では分けません)。空の引数も残します。</summary>
        private static List<string> SplitArguments(string text)
        {
            var args = new List<string>();
            if (text.Trim().Length == 0) return args;
            int depth = 0, start = 0;
            bool quote = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\'') quote = !quote;
                if (quote) continue;
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (c == ',' && depth == 0)
                {
                    args.Add(text.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }
            args.Add(text.Substring(start).Trim());
            return args;
        }

        // ---- 式 -------------------------------------------------------------------------------

        private object Evaluate(string text) => new Expression(text, Variables, Distance).Run();

        private static string ToText(object value)
        {
            if (value is string text) return text;
            if (value is double number) return TextFiles.Number(number);
            return null;
        }

        private static double ToNumber(object value)
        {
            if (value is double number) return number;
            if (value is string text && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)) return parsed;
            return double.NaN;
        }

        /// <summary>
        /// マップの式 (数、'文字列'、$変数、distance、+ − × ÷ %、括弧、abs などの関数) を求めます。読めなければ null を返します。
        /// rand は値が決まらないので NaN にします。
        /// </summary>
        private sealed class Expression
        {
            private readonly string Text;
            private readonly Dictionary<string, object> Variables;
            private readonly double Distance;
            private int P;
            private bool Failed;

            public Expression(string text, Dictionary<string, object> variables, double distance)
            {
                Text = text ?? string.Empty;
                Variables = variables;
                Distance = distance;
            }

            public object Run()
            {
                object value = Sum();
                SkipSpace(Text, ref P);
                return Failed || P < Text.Length ? null : value;
            }

            private object Sum()
            {
                object left = Product();
                while (!Failed)
                {
                    SkipSpace(Text, ref P);
                    if (P >= Text.Length || Text[P] != '+' && Text[P] != '-') break;
                    char op = Text[P++];
                    object right = Product();
                    if (op == '+' && (left is string || right is string)) left = ToText(left) + ToText(right);
                    else left = Arithmetic(op, left, right);
                }
                return left;
            }

            private object Product()
            {
                object left = Unary();
                while (!Failed)
                {
                    SkipSpace(Text, ref P);
                    if (P >= Text.Length || Text[P] != '*' && Text[P] != '/' && Text[P] != '%') break;
                    char op = Text[P++];
                    left = Arithmetic(op, left, Unary());
                }
                return left;
            }

            private object Unary()
            {
                SkipSpace(Text, ref P);
                if (P < Text.Length && Text[P] == '-')
                {
                    P++;
                    object value = Unary();
                    return value is double number ? (object)(-number) : Fail();
                }
                if (P < Text.Length && Text[P] == '+')
                {
                    P++;
                    return Unary();
                }
                return Primary();
            }

            private object Primary()
            {
                SkipSpace(Text, ref P);
                if (P >= Text.Length) return Fail();
                char c = Text[P];
                if (c == '(')
                {
                    P++;
                    object value = Sum();
                    SkipSpace(Text, ref P);
                    if (P >= Text.Length || Text[P] != ')') return Fail();
                    P++;
                    return value;
                }
                if (c == '\'')
                {
                    int end = Text.IndexOf('\'', P + 1);
                    if (end < 0) return Fail();
                    string value = Text.Substring(P + 1, end - P - 1);
                    P = end + 1;
                    return value;
                }
                if (char.IsDigit(c) || c == '.')
                {
                    int start = P;
                    while (P < Text.Length && (char.IsDigit(Text[P]) || Text[P] == '.')) P++;
                    if (P < Text.Length && (Text[P] == 'e' || Text[P] == 'E'))
                    {
                        int mark = P++;
                        if (P < Text.Length && (Text[P] == '+' || Text[P] == '-')) P++;
                        if (P < Text.Length && char.IsDigit(Text[P])) while (P < Text.Length && char.IsDigit(Text[P])) P++;
                        else P = mark;
                    }
                    return double.TryParse(Text.Substring(start, P - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? (object)number : Fail();
                }
                if (c == '$')
                {
                    P++;
                    string variable = ReadIdentifier(Text, ref P);
                    if (variable is null) return Fail();
                    return Variables.TryGetValue(variable, out object value) && value != null ? value : Fail();
                }
                string name = ReadIdentifier(Text, ref P);
                if (name is null) return Fail();
                if (name.Equals("distance", StringComparison.OrdinalIgnoreCase)) return Distance;
                SkipSpace(Text, ref P);
                if (P >= Text.Length || Text[P] != '(') return Fail();
                P++;
                var args = new List<double>();
                SkipSpace(Text, ref P);
                if (P < Text.Length && Text[P] == ')')
                {
                    P++;
                }
                else
                {
                    while (true)
                    {
                        args.Add(ToNumber(Sum()));
                        SkipSpace(Text, ref P);
                        if (P < Text.Length && Text[P] == ',')
                        {
                            P++;
                            continue;
                        }
                        if (P < Text.Length && Text[P] == ')')
                        {
                            P++;
                            break;
                        }
                        return Fail();
                    }
                }
                return Function(name.ToLowerInvariant(), args);
            }

            private object Function(string name, List<double> args)
            {
                double a = args.Count > 0 ? args[0] : double.NaN;
                double b = args.Count > 1 ? args[1] : double.NaN;
                switch (name)
                {
                    case "abs": return Math.Abs(a);
                    case "atan2": return Math.Atan2(a, b);
                    case "ceil": return Math.Ceiling(a);
                    case "cos": return Math.Cos(a);
                    case "exp": return Math.Exp(a);
                    case "floor": return Math.Floor(a);
                    case "log": return Math.Log(a);
                    case "pow": return Math.Pow(a, b);
                    case "sin": return Math.Sin(a);
                    case "sqrt": return Math.Sqrt(a);
                    case "rand": return double.NaN;
                    default: return Fail();
                }
            }

            private object Arithmetic(char op, object left, object right)
            {
                if (!(left is double a) || !(right is double b)) return Fail();
                switch (op)
                {
                    case '+': return a + b;
                    case '-': return a - b;
                    case '*': return a * b;
                    case '/': return a / b;
                    default: return a % b;
                }
            }

            private object Fail()
            {
                Failed = true;
                return null;
            }
        }
    }
}
