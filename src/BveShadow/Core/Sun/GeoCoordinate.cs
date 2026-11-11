using System;
using System.Globalization;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Sun
{
    /// <summary>緯度と経度のどちらを読むかです。</summary>
    internal enum CoordinateAxis
    {
        Latitude,
        Longitude,
    }

    /// <summary>座標を読めたときに添える知らせです。どちらも無ければ null です。</summary>
    internal struct CoordinateNote
    {
        /// <summary>情報として知らせる文です (経度を −180〜180 度に直したことなど)。</summary>
        public string Info;

        /// <summary>警告として知らせる文です (緯度と経度を入れ替えたこと)。</summary>
        public string Warning;
    }

    /// <summary>
    /// 路線の指定の Sun{} に書く緯度と経度を読みます。小数 (35.6812、-33.8688)、北緯・南緯・東経・西経の印 (35.6812N、"N35.6812"、"北緯35.6812")、
    /// 度分秒 ("35°40′52.32″N"、"35度40分52.32秒"、"35d40m52.32s"、"35 40 52.32") を、全角でも読みます。
    /// 読めないときは、書いた人に見せる日本語の文を返します。
    /// </summary>
    internal static class GeoCoordinate
    {
        // 1 つの座標を、向きの印と符号を付けたまま読んだものです。
        private struct Scanned
        {
            public double Magnitude;   // 度 (符号なし)
            public bool Negative;      // '-' を書いた
            public char Hemisphere;    // 'N' 'S' 'E' 'W'、無ければ '\0'
            public bool HemisphereTwice;
            public char SecondHemisphere;
        }

        private enum ScanError
        {
            None,
            Unreadable,
            DecimalNotLast,
            SixtyOrMore,
        }

        /// <summary>
        /// 値を 1 つ、緯度か経度として読みます。読めたら度 (南緯と西経は負の数) を返します。読めなければ error に理由を入れて偽を返します。
        /// </summary>
        public static bool TryParse(ProfileValue value, CoordinateAxis axis, out double degrees, out CoordinateNote note, out string error)
        {
            degrees = 0;
            note = default(CoordinateNote);
            string written = Written(value);
            if (!TryScanValue(value, axis, out Scanned scanned, out error)) return false;
            return TryFinish(scanned, written, axis, out degrees, ref note, out error);
        }

        /// <summary>文字列を 1 つ、緯度か経度として読みます。</summary>
        public static bool TryParse(string text, CoordinateAxis axis, out double degrees, out CoordinateNote note, out string error)
        {
            degrees = 0;
            note = default(CoordinateNote);
            if (!TryScanText(text, axis, out Scanned scanned, out error)) return false;
            return TryFinish(scanned, text ?? "", axis, out degrees, ref note, out error);
        }

        /// <summary>
        /// 緯度、経度の順に書いた 2 つの値を読みます。1 つ目に東経・西経、2 つ目に北緯・南緯の印があれば、入れ替えて警告を添えます。
        /// </summary>
        public static bool TryParsePair(ProfileValue first, ProfileValue second, out double latitude, out double longitude,
            out CoordinateNote note, out string error)
        {
            latitude = 0;
            longitude = 0;
            note = default(CoordinateNote);
            if (!TryScanValue(first, CoordinateAxis.Latitude, out Scanned a, out error)) return false;
            if (!TryScanValue(second, CoordinateAxis.Longitude, out Scanned b, out error)) return false;
            return TryFinishPair(a, Written(first), b, Written(second), out latitude, out longitude, ref note, out error);
        }

        /// <summary>緯度、経度の順に書いた 2 つの文字列を読みます。</summary>
        public static bool TryParsePair(string first, string second, out double latitude, out double longitude,
            out CoordinateNote note, out string error)
        {
            latitude = 0;
            longitude = 0;
            note = default(CoordinateNote);
            if (!TryScanText(first, CoordinateAxis.Latitude, out Scanned a, out error)) return false;
            if (!TryScanText(second, CoordinateAxis.Longitude, out Scanned b, out error)) return false;
            return TryFinishPair(a, (first ?? "").Trim(), b, (second ?? "").Trim(), out latitude, out longitude, ref note, out error);
        }

        /// <summary>
        /// 地図から写した「緯度, 経度」の形の文字列を、2 つに分けます。区切りは「,」「，」「、」が 1 つだけか、2 つの座標の間の空白です
        /// ("35 40 52 N 139 46 2 E" のように、分け方が 1 通りに決まるとき)。分けられなければ偽を返します。
        /// </summary>
        public static bool TrySplitPair(string text, out string first, out string second)
        {
            first = null;
            second = null;
            if (text is null) return false;

            int separator = -1;
            int separators = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == ',' || c == '，' || c == '、')
                {
                    separator = i;
                    separators++;
                }
            }
            if (separators > 1) return false;
            if (separators == 1)
            {
                first = text.Substring(0, separator).Trim(TrimChars);
                second = text.Substring(separator + 1).Trim(TrimChars);
                return first.Length > 0 && second.Length > 0;
            }

            // 区切りの記号が無いときは、空白のどこかで分けます。両側とも座標として読める分け方が 1 つだけのときに限ります。
            int found = 0;
            for (int i = 1; i < text.Length - 1; i++)
            {
                if (!IsSpace(text[i]) || IsSpace(text[i - 1])) continue;
                string left = text.Substring(0, i);
                string right = text.Substring(i + 1);
                if (Scan(left, out Scanned a) != ScanError.None || Scan(right, out Scanned b) != ScanError.None) continue;
                if (a.HemisphereTwice || b.HemisphereTwice) continue;
                found++;
                first = left.Trim(TrimChars);
                second = right.Trim(TrimChars);
            }
            if (found == 1) return true;
            first = null;
            second = null;
            return false;
        }

        /// <summary>緯度と経度を、知らせの文に入れる形 (北緯 35.6602、東経 139.7512) にします。</summary>
        public static string Describe(double latitude, double longitude)
            => DescribeLatitude(latitude) + "、" + DescribeLongitude(longitude);

        /// <summary>緯度を「北緯 35.6602」「南緯 33.8688」の形にします。</summary>
        public static string DescribeLatitude(double latitude)
            => (latitude < 0 ? "南緯 " : "北緯 ") + Math.Abs(latitude).ToString("0.0000", CultureInfo.InvariantCulture);

        /// <summary>経度を「東経 139.7512」「西経 179.9000」の形にします。</summary>
        public static string DescribeLongitude(double longitude)
            => (longitude < 0 ? "西経 " : "東経 ") + Math.Abs(longitude).ToString("0.0000", CultureInfo.InvariantCulture);

        /// <summary>経度 [度] を −180 より大きく 180 以下に直します。</summary>
        public static double NormalizeLongitude(double longitude)
        {
            if (longitude > -180 && longitude <= 180) return longitude;
            double wrapped = longitude - 360 * Math.Floor((longitude + 180) / 360);
            return wrapped == -180 ? 180 : wrapped;
        }

        // ---- 範囲と向きの確かめ --------------------------------------------------------------

        private static bool TryFinish(Scanned scanned, string written, CoordinateAxis axis, out double degrees,
            ref CoordinateNote note, out string error)
        {
            degrees = 0;
            if (!CheckOne(scanned, written, out error)) return false;

            bool latitudeMark = scanned.Hemisphere == 'N' || scanned.Hemisphere == 'S';
            bool longitudeMark = scanned.Hemisphere == 'E' || scanned.Hemisphere == 'W';
            if (axis == CoordinateAxis.Latitude && longitudeMark)
            {
                error = $"『{written}』は経度のようです。緯度は N / S か 北緯・南緯 で書きます。";
                return false;
            }
            if (axis == CoordinateAxis.Longitude && latitudeMark)
            {
                error = $"『{written}』は緯度のようです。経度は E / W か 東経・西経 で書きます。";
                return false;
            }

            double value = Signed(scanned);
            if (axis == CoordinateAxis.Latitude)
            {
                if (Math.Abs(value) > 90)
                {
                    error = $"緯度は −90〜90 度で書きます (『{written}』)。";
                    return false;
                }
                degrees = value;
                return true;
            }
            return TryFinishLongitude(value, written, out degrees, ref note, out error);
        }

        private static bool TryFinishPair(Scanned a, string writtenA, Scanned b, string writtenB,
            out double latitude, out double longitude, ref CoordinateNote note, out string error)
        {
            latitude = 0;
            longitude = 0;
            if (!CheckOne(a, writtenA, out error)) return false;
            if (!CheckOne(b, writtenB, out error)) return false;

            bool aIsLongitude = a.Hemisphere == 'E' || a.Hemisphere == 'W';
            bool bIsLatitude = b.Hemisphere == 'N' || b.Hemisphere == 'S';
            if (aIsLongitude && bIsLatitude)
            {
                // 「139.77E, 35.68N」のように、印から逆の順だと分かるときは入れ替えます。
                Scanned swap = a;
                a = b;
                b = swap;
                string swapWritten = writtenA;
                writtenA = writtenB;
                writtenB = swapWritten;
                note.Warning = "緯度と経度が逆の順に書かれていたので入れ替えました (1 つ目は緯度、2 つ目は経度です)。";
            }
            else if (aIsLongitude)
            {
                error = $"1 つ目は緯度です。『{writtenA}』は経度のようです。";
                return false;
            }
            else if (bIsLatitude)
            {
                error = $"2 つ目は経度です。『{writtenB}』は緯度のようです。";
                return false;
            }

            double lat = Signed(a);
            double lon = Signed(b);
            if (Math.Abs(lat) > 90)
            {
                bool noMarks = a.Hemisphere == '\0' && b.Hemisphere == '\0';
                error = noMarks && Math.Abs(lon) <= 90
                    ? $"緯度は −90〜90 度です。『{writtenA}, {writtenB}』は緯度と経度が逆の順のようです (1 つ目が緯度)。"
                    : $"緯度は −90〜90 度で書きます (『{writtenA}』)。";
                return false;
            }

            if (!TryFinishLongitude(lon, writtenB, out longitude, ref note, out error)) return false;
            latitude = lat;
            return true;
        }

        private static bool TryFinishLongitude(double value, string written, out double degrees, ref CoordinateNote note, out string error)
        {
            degrees = 0;
            error = null;
            if (Math.Abs(value) > 360)
            {
                error = $"経度は −180〜180 度で書きます (『{written}』)。";
                return false;
            }
            if (value > 180 || value < -180)
            {
                double normalized = NormalizeLongitude(value);
                string side = normalized < 0 ? "西経" : "東経";
                note.Info = $"経度 {Number(value)} 度を {Number(normalized)} 度 ({side} {Number(Math.Abs(normalized))} 度) として読みました。";
                value = normalized;
            }
            degrees = value;
            return true;
        }

        // 符号と印の両方、印が 2 回、の 2 つを確かめます。
        private static bool CheckOne(Scanned scanned, string written, out string error)
        {
            error = null;
            if (scanned.HemisphereTwice)
            {
                bool firstIsLatitude = scanned.Hemisphere == 'N' || scanned.Hemisphere == 'S';
                bool secondIsLatitude = scanned.SecondHemisphere == 'N' || scanned.SecondHemisphere == 'S';
                if (firstIsLatitude != secondIsLatitude) error = $"『{written}』は北緯・南緯と東経・西経の両方を書いています。";
                else error = firstIsLatitude ? $"『{written}』は北緯・南緯を 2 回書いています。" : $"『{written}』は東経・西経を 2 回書いています。";
                return false;
            }
            if (scanned.Negative && scanned.Hemisphere != '\0')
            {
                string both;
                switch (scanned.Hemisphere)
                {
                    case 'N': both = "北緯 (南緯)"; break;
                    case 'S': both = "南緯 (北緯)"; break;
                    case 'E': both = "東経 (西経)"; break;
                    default: both = "西経 (東経)"; break;
                }
                error = $"『{written}』は符号と{both} の両方があり、向きが決まりません。どちらか一方で書きます。";
                return false;
            }
            return true;
        }

        private static double Signed(Scanned scanned)
        {
            bool negative = scanned.Negative || scanned.Hemisphere == 'S' || scanned.Hemisphere == 'W';
            return negative ? -scanned.Magnitude : scanned.Magnitude;
        }

        // ---- 読み取り -----------------------------------------------------------------------

        private static bool TryScanValue(ProfileValue value, CoordinateAxis axis, out Scanned scanned, out string error)
        {
            scanned = default(Scanned);
            if (value.Kind == ValueKind.String) return TryScanText(value.Text, axis, out scanned, out error);

            string written = Written(value);
            if (value.Kind != ValueKind.Number)
            {
                error = Unreadable(written, axis);
                return false;
            }

            ScanError result = Scan(written, out scanned);
            if (result == ScanError.None)
            {
                error = null;
                return true;
            }
            if (result == ScanError.Unreadable && !string.IsNullOrEmpty(value.Suffix))
            {
                // 囲まずに書いた数のすぐ後ろの英字 (35.68X) です。
                error = $"『{written}』の {value.Suffix} は読めません。北緯・南緯は N / S、東経・西経は E / W で書きます。";
                return false;
            }
            error = ErrorText(result, written, axis);
            return false;
        }

        private static bool TryScanText(string text, CoordinateAxis axis, out Scanned scanned, out string error)
        {
            string written = (text ?? "").Trim(TrimChars);
            ScanError result = Scan(written, out scanned);
            error = result == ScanError.None ? null : ErrorText(result, written, axis);
            return result == ScanError.None;
        }

        private static string ErrorText(ScanError result, string written, CoordinateAxis axis)
        {
            switch (result)
            {
                case ScanError.DecimalNotLast: return $"『{written}』は読めません。小数は最後の数 (秒か分) にだけ付けます。";
                case ScanError.SixtyOrMore: return $"分と秒は 60 より小さい数で書きます (『{written}』)。";
                default: return Unreadable(written, axis);
            }
        }

        private static string Unreadable(string written, CoordinateAxis axis)
            => axis == CoordinateAxis.Latitude
                ? $"『{written}』を緯度として読めません。書き方の例: 35.6812 / 35.6812N / \"北緯35度40分52秒\" / \"35 40 52.3\"。"
                : $"『{written}』を経度として読めません。書き方の例: 139.7671 / 139.7671E / \"東経139度46分2秒\" / \"139 46 1.6\"。";

        private static string Written(ProfileValue value)
            => value.Kind == ValueKind.String ? (value.Text ?? "").Trim(TrimChars) : (value.Display ?? "");

        // coord := [印] [符号] 度分秒 [印]。度分秒は「数 [度の単位] [数 分の単位 [数 秒の単位]]」か、空白で区切った 1〜3 個の数です。
        private static ScanError Scan(string raw, out Scanned scanned)
        {
            scanned = default(Scanned);
            string text = FoldText(raw);
            int pos = 0;
            SkipSpaces(text, ref pos);

            char prefix = ReadHemisphere(text, ref pos);
            SkipSpaces(text, ref pos);

            if (pos < text.Length && (text[pos] == '-' || text[pos] == '+'))
            {
                scanned.Negative = text[pos] == '-';
                pos++;
                SkipSpaces(text, ref pos);
            }

            if (!ReadNumber(text, ref pos, out double degrees, out bool degreesDecimal)) return ScanError.Unreadable;
            double minutes = 0, seconds = 0;
            bool minutesDecimal = false;
            int parts = 1;

            if (ReadUnit(text, ref pos, DegreeUnits))
            {
                // 単位を付けた形です。続く数には、分・秒の単位が要ります。
                int mark = pos;
                SkipSpaces(text, ref pos);
                if (ReadNumber(text, ref pos, out minutes, out minutesDecimal))
                {
                    if (!ReadUnit(text, ref pos, MinuteUnits)) return ScanError.Unreadable;
                    parts = 2;
                    mark = pos;
                    SkipSpaces(text, ref pos);
                    if (ReadNumber(text, ref pos, out seconds, out _))
                    {
                        if (!ReadSecondUnit(text, ref pos)) return ScanError.Unreadable;
                        parts = 3;
                    }
                    else
                    {
                        pos = mark;
                    }
                }
                else
                {
                    pos = mark;
                }
            }
            else
            {
                // 空白で区切った形 ("35 40 52.3") です。
                int mark = pos;
                if (SkipSpaces(text, ref pos) && ReadNumber(text, ref pos, out minutes, out minutesDecimal))
                {
                    parts = 2;
                    mark = pos;
                    if (SkipSpaces(text, ref pos) && ReadNumber(text, ref pos, out seconds, out _)) parts = 3;
                    else pos = mark;
                }
                else
                {
                    pos = mark;
                }
            }

            SkipSpaces(text, ref pos);
            char suffix = ReadHemisphere(text, ref pos);
            SkipSpaces(text, ref pos);
            if (pos != text.Length) return ScanError.Unreadable;

            if ((parts >= 2 && degreesDecimal) || (parts >= 3 && minutesDecimal)) return ScanError.DecimalNotLast;
            if (minutes >= 60 || seconds >= 60) return ScanError.SixtyOrMore;

            if (prefix != '\0' && suffix != '\0')
            {
                scanned.HemisphereTwice = true;
                scanned.Hemisphere = prefix;
                scanned.SecondHemisphere = suffix;
            }
            else
            {
                scanned.Hemisphere = prefix != '\0' ? prefix : suffix;
            }
            scanned.Magnitude = degrees + minutes / 60 + seconds / 3600;
            return ScanError.None;
        }

        private const string DegreeUnits = "°º˚度dD";
        private const string MinuteUnits = "'′’‘分mM";
        private static readonly char[] TrimChars = { ' ', '\t', '　' };

        // 全角の英数字と記号を半角に、マイナスに似た文字と長音の「ー」を '-' に、全角の空白を半角にします。
        private static string FoldText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var text = new StringBuilder(raw.Length);
            foreach (char c in raw)
            {
                char folded = ProfileLexer.Fold(c);
                if (folded == 'ー' || folded == '―' || folded == '—') folded = '-';
                else if (folded == '　' || folded == '\t') folded = ' ';
                text.Append(folded);
            }
            return text.ToString();
        }

        private static bool IsSpace(char c) => c == ' ' || c == '\t' || c == '　';

        private static bool SkipSpaces(string text, ref int pos)
        {
            int start = pos;
            while (pos < text.Length && text[pos] == ' ') pos++;
            return pos > start;
        }

        private static char ReadHemisphere(string text, ref int pos)
        {
            if (pos >= text.Length) return '\0';
            if (pos + 1 < text.Length)
            {
                string two = text.Substring(pos, 2);
                char found = '\0';
                if (two == "北緯") found = 'N';
                else if (two == "南緯") found = 'S';
                else if (two == "東経") found = 'E';
                else if (two == "西経") found = 'W';
                if (found != '\0')
                {
                    pos += 2;
                    return found;
                }
            }
            char c = char.ToUpperInvariant(text[pos]);
            if (c == 'N' || c == 'S' || c == 'E' || c == 'W')
            {
                pos++;
                return c;
            }
            return '\0';
        }

        // num := digits [ "." digits ] | "." digits
        private static bool ReadNumber(string text, ref int pos, out double value, out bool hasDecimal)
        {
            value = 0;
            hasDecimal = false;
            int start = pos;
            int i = pos;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
            int whole = i - start;
            int fraction = 0;
            if (i < text.Length && text[i] == '.')
            {
                int j = i + 1;
                while (j < text.Length && text[j] >= '0' && text[j] <= '9') j++;
                fraction = j - i - 1;
                if (fraction > 0)
                {
                    hasDecimal = true;
                    i = j;
                }
            }
            if (whole == 0 && fraction == 0) return false;
            if (!double.TryParse(text.Substring(start, i - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) return false;
            pos = i;
            return true;
        }

        private static bool ReadUnit(string text, ref int pos, string units)
        {
            if (pos < text.Length && units.IndexOf(text[pos]) >= 0)
            {
                pos++;
                return true;
            }

            // 「35.68 度」のように、数と単位の間に空白を入れた形です。英字の単位 (d、m) は、向きの印や次の数と紛れるので空白を挟めません。
            int next = pos;
            while (next < text.Length && text[next] == ' ') next++;
            if (next > pos && next < text.Length && units.IndexOf(text[next]) >= 0 && !IsAsciiLetter(text[next]))
            {
                pos = next + 1;
                return true;
            }
            return false;
        }

        private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        // 秒の単位は ″ ” “ 秒 s と、' を 2 つ並べた '' です。
        private static bool ReadSecondUnit(string text, ref int pos)
        {
            int next = pos;
            while (next < text.Length && text[next] == ' ') next++;
            if (next > pos && next < text.Length && (text[next] == '″' || text[next] == '”' || text[next] == '“' || text[next] == '秒'))
            {
                pos = next + 1;
                return true;
            }
            if (pos >= text.Length) return false;
            char c = text[pos];
            if (c == '″' || c == '”' || c == '“' || c == '"' || c == '秒' || c == 's' || c == 'S')
            {
                pos++;
                return true;
            }
            if (pos + 1 < text.Length && IsApostrophe(c) && IsApostrophe(text[pos + 1]))
            {
                pos += 2;
                return true;
            }
            return false;
        }

        private static bool IsApostrophe(char c) => c == '\'' || c == '′' || c == '’' || c == '‘';

        // 知らせの文に入れる数です。負の数は「−」で書きます。
        private static string Number(double value)
        {
            string text = Math.Abs(value).ToString("0.######", CultureInfo.InvariantCulture);
            return value < 0 ? "−" + text : text;
        }
    }
}
