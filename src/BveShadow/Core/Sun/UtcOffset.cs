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
        /// TimeZone を書いていないときの見当です。国の標準時が経度を 15 度ごとに区切った値と違う所 (日本・朝鮮半島・中国と台湾・
        /// インドとその周りの国・中央アジア・マレーシアとシンガポール・西ヨーロッパ) は国の標準時、それ以外は経度を 15 度ごとに区切った値です。
        /// 国の形をおおまかな四角と線で見ているだけなので、国境の近くでは外れることがあります。合わない所では TimeZone を書きます。
        /// 四角は上から順に見ます。前の四角に入った所は、後の四角では見ません。
        /// </summary>
        public static double Estimate(double latitude, double longitude)
        {
            double lat = latitude;
            double lon = GeoCoordinate.NormalizeLongitude(longitude);

            // 日本。石垣・与那国は経度だけで見ると +8 になるので、南西諸島を別に見ます (台湾は東経 122 度より西です)。
            // 本州から北海道は、大陸 (ウラジオストクと中国の東北) に掛からないように、北緯 38.5 度より北の西側を外します。
            if (In(lat, lon, 20, 31.5, 122.5, 132)) return 9;
            if (In(lat, lon, 30, 46, 129, 154) && !(lat > 38.5 && lon < 137.5) && !(lat > 42.5 && lon < 139.3)) return 9;
            // 韓国と北朝鮮 (鴨緑江と豆満江の中国側は外します)。
            if (In(lat, lon, 33, 39, 124, 131)) return 9;
            if (In(lat, lon, 39, 41, 124.6, 129.9) || In(lat, lon, 41, 42.3, 127.5, 130.7)) return 9;
            // パキスタン (+5)。インドとの境は、北緯ごとの東の端で見ます。西の端はアフガニスタンとの境のおおよそです。
            if (IsPakistan(lat, lon)) return 5;
            // アフガニスタン (+4:30)。
            if (In(lat, lon, 29.4, 37, 61.5, 71.5)) return 4.5;
            // ネパール (+5:45)。インドとチベットとの境を、経度ごとの南と北の端で見ます。
            if (IsNepal(lat, lon)) return 5.75;
            // ブータン (+6)。
            if (In(lat, lon, 26.7, 28.35, 88.75, 91.6)) return 6;
            // バングラデシュ (+6)。コルカタ・トリプラ・ミゾラムはインドに残します。
            if (In(lat, lon, 21.5, 23.4, 88.95, 91) || In(lat, lon, 23.4, 25.25, 88.5, 91.2) || In(lat, lon, 25.25, 26.4, 88.5, 89.85)
                || In(lat, lon, 24, 25.2, 91.2, 92.5) || In(lat, lon, 20.6, 23, 91, 92.35)) return 6;
            // ミャンマー (+6:30)。アンダマン諸島とインドの北東部、タイの西側は外します。
            if (In(lat, lon, 9.5, 17.5, 94, 98.4) || In(lat, lon, 17.5, 21.5, 92.4, 97.7) || In(lat, lon, 21.5, 26.5, 94.7, 98)) return 6.5;
            // インド (+5:30)。チベット (北緯 28 度より北で東経 80 度より東) は中国に回します。
            if (In(lat, lon, 6, 36, 68, 98) && (lat < 28 || lon < 80)) return 5.5;
            // キルギス (+6)。中国の新疆の側は外します (カザフスタンとウズベキスタンは下の中央アジアで +5 です)。
            if (In(lat, lon, 40.4, 43, 72.6, 80.3) && !IsWesternChina(lat, lon)) return 6;
            // 中国・台湾・香港・マカオ (+8)。新疆はカザフスタンとキルギスとの境を見ます。
            // 東経 108 度より西の北緯 22 度より南はインドシナ (ベトナム・ラオス・タイ・カンボジア、+7) なので外します。東北は東経 131.5 度までです。
            if (IsWesternChina(lat, lon)) return 8;
            if (In(lat, lon, 18, 54, 97.5, 123) && !(lat < 22 && lon < 108)) return 8;
            if (In(lat, lon, 38, 54, 123, 131.5)) return 8;
            // カザフスタン・ウズベキスタン・トルクメニスタン・タジキスタン (+5)。カスピ海の西とイランは外します。
            if (In(lat, lon, 35.1, 51, 49, 87.4) && (lat >= 37.3 || lon >= 61.3) && !(lat < 41.8 && lon < 52.5)) return 5;
            if (In(lat, lon, 51, 54.5, 61, 77.5)) return 5;
            // マレーシアとシンガポール (+8)。タイの南の端と、インドネシア (+7) のスマトラ島の東岸とバタム島は外します。
            if (In(lat, lon, 0.8, 7.5, 99.6, 119.3) && lon >= 100.6 + (2.9 - lat) * 1.3 && !(lat < 1.2 && lon < 104.6)
                && !(lon < 101.5 ? lat > 6.5 : lon < 103 && lat > 6.2)) return 8;
            // イギリス・アイルランドとポルトガルは 0、そのほかの西ヨーロッパと中央ヨーロッパは +1 です。
            if (In(lat, lon, 49.9, 61, -11, 1.8)) return 0;
            if (In(lat, lon, 36, 42.2, -10, -6.2)) return 0;
            if (In(lat, lon, 36, 60, -10, 19)) return 1;

            double byLongitude = Math.Floor(lon / 15 + 0.5);
            return Math.Max(Min, Math.Min(Max, byLongitude));
        }

        private static bool In(double lat, double lon, double latMin, double latMax, double lonMin, double lonMax)
            => lat >= latMin && lat <= latMax && lon >= lonMin && lon <= lonMax;

        /// <summary>パキスタンかどうかです。東の端はインドとの境 (ラホール・シアールコートはパキスタン、アムリトサル・ジャンムーはインド) のおおよそです。</summary>
        private static bool IsPakistan(double lat, double lon)
        {
            if (lat < 23.5 || lat > 37.1) return false;
            double west = lat > 31 ? 70.5 : lat > 29.5 ? 66.5 : 61.5;
            double east = lat < 28 ? 70.3
                : lat < 30 ? 71 + (lat - 28) * 1.25
                : lat < 31.5 ? 73.5 + (lat - 30) * 0.9
                : lat < 33 ? 74.65
                : lat < 35 ? 74
                : 77.5;
            return lon >= west && lon < east;
        }

        /// <summary>ネパールかどうかです。南の端はインドとの境、北の端はチベットとの境のおおよそです。</summary>
        private static bool IsNepal(double lat, double lon)
        {
            if (lon < 80.05 || lon > 88.2) return false;
            double south = lon < 82 ? 28.7 - (lon - 80.2) * 0.47
                : lon < 85 ? 27.85 - (lon - 82) * 0.3
                : 26.85 - (lon - 85) * 0.2;
            double north = 30.45 - (lon - 80.2) * 0.37;
            return lat > south && lat < north;
        }

        /// <summary>
        /// 中国の西 (新疆とチベット、東経 73.5〜97.5 度) かどうかです。タジキスタン・キルギス・カザフスタンとの境を、北緯ごとの西の端で見ます。
        /// インド・ネパール・ブータン・パキスタンは、この前に見ておきます。
        /// </summary>
        private static bool IsWesternChina(double lat, double lon)
        {
            if (lon < 73.5 || lon >= 97.5 || lat < 26 || lat > 50) return false;
            return lat <= 40.3 && lon >= 74.9
                || lat <= 40.9 && lon >= 76.5
                || lat <= 41.7 && lon >= 78.5
                || lat <= 45.2 && lon >= 80.3
                || lat <= 47.2 && lon >= 82.3
                || lat <= 49.2 && lon >= 85
                || lon >= 87.5;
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
