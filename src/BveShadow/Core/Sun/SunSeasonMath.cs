using System;

namespace BveShadow.Core.Sun
{
    /// <summary>
    /// 季節の名前を、その場所の太陽の赤緯に直します。季節の名前 (SunSeason) は「その場所の季節」を指すので、
    /// 南半球では北半球と逆の赤緯になります (南半球の夏は −23.44 度)。
    /// </summary>
    internal static class SunSeasonMath
    {
        /// <summary>夏至と冬至の赤緯の大きさ [度] (地軸の傾き) です。</summary>
        public const double Tilt = 23.44;

        /// <summary>
        /// 北半球での赤緯 [度] (夏が正) を、緯度 latitude [度] の場所の赤緯に直します。北緯ではそのまま、南緯では符号を逆にします。
        /// 緯度がちょうど 0 度のときは北半球として扱います。季節を選んでいないときの NaN は NaN のまま返します。
        /// </summary>
        public static double Declination(double northernDeclination, double latitude)
            => latitude < 0 ? -northernDeclination : northernDeclination;

        /// <summary>
        /// legacyMode (SunNorthMode = legacy) のときは、今までどおり北半球の赤緯をそのまま返します (南の緯度でも直しません)。
        /// それ以外は Declination(northernDeclination, latitude) です。
        /// </summary>
        public static double Declination(double northernDeclination, double latitude, bool legacyMode)
            => legacyMode ? northernDeclination : Declination(northernDeclination, latitude);

        /// <summary>
        /// 季節の名前 (spring、summer、autumn、winter。大文字と小文字は区別しません) と緯度 [度] から、その場所の赤緯 [度] を返します。
        /// 季節を選んでいない (off など) ときは NaN です。
        /// </summary>
        public static double Declination(string season, double latitude)
            => Declination(NorthernDeclination(season), latitude);

        /// <summary>季節の名前の、北半球での赤緯 [度] です。春と秋は 0、夏は +23.44、冬は −23.44、それ以外は NaN です。</summary>
        public static double NorthernDeclination(string season)
        {
            switch ((season ?? "").Trim().ToLowerInvariant())
            {
                case "spring":
                case "autumn":
                    return 0;
                case "summer":
                    return Tilt;
                case "winter":
                    return -Tilt;
                default:
                    return double.NaN;
            }
        }

        /// <summary>緯度 [度] が南半球かどうかです。ちょうど 0 度は北半球として扱います。</summary>
        public static bool IsSouthern(double latitude) => latitude < 0;
    }
}
