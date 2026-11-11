using System;
using System.Globalization;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Sun
{
    /// <summary>
    /// 路線の指定の Sun{} に書く TimeZone (UTC との差 [時間]) を読みます。数 (9、-3、5.5) か、文字列 ("UTC+9"、"+5:30"、"UTC-03:00"、"GMT+8") です。
    /// 書いていないときは、緯度と経度から見当を付けます。夏時間は扱いません (時刻表の時計が使っている差を書きます)。
    /// </summary>
    internal static class UtcOffset
    {
        /// <summary>書ける範囲 [時間] です。</summary>
        public const double Min = -12;
        public const double Max = 14;

        private const string HowToWrite = "TimeZone は UTC との差を時間で書きます (例: TimeZone = 9; TimeZone = \"UTC+5:30\";)。";

        /// <summary>
        /// 値を UTC との差 [時間] として読みます。読めなければ error に理由を入れて偽を返します。
        /// 15 分刻みでない値は、info に知らせを入れてそのまま使います。
        /// </summary>
        public static bool TryParse(ProfileValue value, out double hours, out string info, out string error)
        {
            hours = 0;
            info = null;
            if (value.Kind == ValueKind.String) return TryParse(value.Text, out hours, out info, out error);
            if (value.Kind != ValueKind.Number || value.Suffix != null)
            {
                error = HowToWrite;
                return false;
            }
            return Finish(value.A, value.Display, out hours, out info, out error);
        }

        /// <summary>文字列を UTC との差 [時間] として読みます。形は [UTC|GMT] (+|-) 時[:分] か、小数の時間です。</summary>
        public static bool TryParse(string text, out double hours, out string info, out string error)
        {
            hours = 0;
            info = null;
            string written = (text ?? "").Trim(' ', '\t', '　');
            string folded = Fold(written);

            int pos = 0;
            bool prefixed = false;
            if (folded.StartsWith("UTC", StringComparison.OrdinalIgnoreCase) || folded.StartsWith("GMT", StringComparison.OrdinalIgnoreCase))
            {
                prefixed = true;
                pos = 3;
            }
            SkipSpaces(folded, ref pos);

            // "UTC" や "GMT" だけなら、差は 0 です。
            if (prefixed && pos == folded.Length) return Finish(0, written, out hours, out info, out error);

            int sign = 1;
            bool signed = false;
            if (pos < folded.Length && (folded[pos] == '+' || folded[pos] == '-'))
            {
                sign = folded[pos] == '-' ? -1 : 1;
                signed = true;
                pos++;
                SkipSpaces(folded, ref pos);
            }
            // UTC や GMT の後ろには、符号が要ります ("UTC9" は読みません)。
            if (prefixed && !signed)
            {
                error = HowToWrite;
                return false;
            }

            int start = pos;
            while (pos < folded.Length && folded[pos] >= '0' && folded[pos] <= '9') pos++;
            int wholeDigits = pos - start;
            double value;
            if (pos < folded.Length && folded[pos] == ':')
            {
                // 時:分 の形です。
                if (wholeDigits == 0 || wholeDigits > 2)
                {
                    error = HowToWrite;
                    return false;
                }
                int minuteStart = ++pos;
                while (pos < folded.Length && folded[pos] >= '0' && folded[pos] <= '9') pos++;
                if (pos - minuteStart != 2 || pos != folded.Length)
                {
                    error = HowToWrite;
                    return false;
                }
                int hourPart = int.Parse(folded.Substring(start, wholeDigits), CultureInfo.InvariantCulture);
                int minutePart = int.Parse(folded.Substring(minuteStart, 2), CultureInfo.InvariantCulture);
                if (minutePart >= 60)
                {
                    error = HowToWrite;
                    return false;
                }
                value = hourPart + minutePart / 60.0;
            }
            else
            {
                if (pos < folded.Length && folded[pos] == '.')
                {
                    pos++;
                    int fractionStart = pos;
                    while (pos < folded.Length && folded[pos] >= '0' && folded[pos] <= '9') pos++;
                    if (pos == fractionStart)
                    {
                        error = HowToWrite;
                        return false;
                    }
                }
                if (pos == start || pos != folded.Length
                    || !double.TryParse(folded.Substring(start, pos - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
                {
                    error = HowToWrite;
                    return false;
                }
            }

            return Finish(sign * value, written, out hours, out info, out error);
        }

        /// <summary>
        /// TimeZone を書いていないときの見当です。日本・韓国・中国・インド・西ヨーロッパは国の標準時、それ以外は経度を 15 度ごとに区切った値です。
        /// 国の形をおおまかな四角で見ているだけなので、合わない所では TimeZone を書きます。
        /// </summary>
        public static double Estimate(double latitude, double longitude)
        {
            double lat = latitude;
            double lon = GeoCoordinate.NormalizeLongitude(longitude);

            // 日本 (石垣・与那国は経度だけで見ると +8 になるので、先に見ます) と韓国。
            if (lat >= 20 && lat <= 46 && lon >= 122 && lon <= 154) return 9;
            if (lat >= 33 && lat <= 39 && lon >= 124 && lon <= 131) return 9;
            // インド。チベットと重なる所 (北緯 28 度より北で東経 80 度より東) は中国に回します。
            if (lat >= 6 && lat <= 36 && lon >= 68 && lon <= 98 && (lat < 28 || lon < 80)) return 5.5;
            // 中国・台湾・香港。
            if (lat >= 18 && lat <= 54 && lon >= 73 && lon <= 123) return 8;
            // イギリス・アイルランドとポルトガルは 0、そのほかの西ヨーロッパと中央ヨーロッパは +1 です。
            if (lat >= 49.9 && lat <= 61 && lon >= -11 && lon <= 1.8) return 0;
            if (lat >= 36 && lat <= 42.2 && lon >= -10 && lon <= -6.2) return 0;
            if (lat >= 36 && lat <= 60 && lon >= -10 && lon <= 19) return 1;

            double byLongitude = Math.Floor(lon / 15 + 0.5);
            return Math.Max(Min, Math.Min(Max, byLongitude));
        }

        /// <summary>知らせの文に入れる形 (UTC+9、UTC+5:30、UTC-3、UTC+0) です。</summary>
        public static string Format(double hours)
        {
            int totalMinutes = (int)Math.Round(Math.Abs(hours) * 60);
            int h = totalMinutes / 60;
            int m = totalMinutes % 60;
            string sign = hours < 0 && totalMinutes != 0 ? "-" : "+";
            return m == 0
                ? "UTC" + sign + h.ToString(CultureInfo.InvariantCulture)
                : "UTC" + sign + h.ToString(CultureInfo.InvariantCulture) + ":" + m.ToString("00", CultureInfo.InvariantCulture);
        }

        private static bool Finish(double value, string written, out double hours, out string info, out string error)
        {
            hours = 0;
            info = null;
            error = null;
            if (double.IsNaN(value) || value < Min || value > Max)
            {
                error = $"TimeZone は −12〜+14 時間です (『{written}』)。";
                return false;
            }

            double quarters = value * 4;
            if (Math.Abs(quarters - Math.Round(quarters)) > 1e-9)
                info = $"TimeZone の『{written}』は 15 分刻みではありません。そのまま使います。";
            hours = value;
            return true;
        }

        private static string Fold(string raw)
        {
            var text = new StringBuilder(raw.Length);
            foreach (char c in raw)
            {
                char folded = ProfileLexer.Fold(c);
                if (folded == 'ー') folded = '-';
                else if (folded == '　' || folded == '\t') folded = ' ';
                text.Append(folded);
            }
            return text.ToString();
        }

        private static void SkipSpaces(string text, ref int pos)
        {
            while (pos < text.Length && text[pos] == ' ') pos++;
        }
    }
}
