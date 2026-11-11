using System;

namespace BveShadow.Core.Sun
{
    /// <summary>
    /// 太陽の方位を、描画に使う向き (地面に固定した座標系での、+Z から +X へ測った向き) に直します。毎フレーム呼びます (メモリを確保しません)。
    /// </summary>
    internal static class SunYaw
    {
        /// <summary>
        /// 太陽の向き [度] を返します。
        /// source が Legacy のときは、今までの式 (legacyNorth + azimuth) そのままです。地面に固定した座標系が「北」の基準になります。
        /// それ以外は、真北の BVE の向き north (路線の初めの直線から時計回り) に補正 trim と方位 azimuth を足し、
        /// 地面に固定した座標系の向き anchorHeading を引きます。north が anchorHeading + legacyNorth に等しければ、今までの式と同じ値になります。
        /// </summary>
        /// <param name="source">真北の向きの出どころです。</param>
        /// <param name="north">真北の BVE の向き [度] です (SunSite.NorthAt)。</param>
        /// <param name="trim">利用者の補正 (SunNorthTrim) [度] です。</param>
        /// <param name="azimuth">太陽の方位 [度] (真北から時計回り) です。</param>
        /// <param name="anchorHeading">地面に固定した座標系の +Z の BVE の向き [度] です。</param>
        /// <param name="legacyNorth">BveShadow.ini の SunNorth [度] です。Legacy のときだけ使います。</param>
        public static double Compute(SunSource source, double north, double trim, double azimuth, double anchorHeading, double legacyNorth)
        {
            if (source == SunSource.Legacy) return legacyNorth + azimuth;
            return (north - anchorHeading) + trim + azimuth;
        }

        /// <summary>
        /// 地面に固定した座標系が取れないフレームで、列車のいるブロックの座標での太陽の向き [度] を返します。
        /// baseHeading は列車のいるブロックの BVE の向き [度] です。Legacy のときは今までの式のままです。
        /// </summary>
        public static double ComputeInBlock(SunSource source, double north, double trim, double azimuth, double baseHeading, double legacyNorth)
            => Compute(source, north, trim, azimuth, baseHeading, legacyNorth);

        /// <summary>
        /// 線路の向き heading [度] (BVE の向き) の方位 [度] (真北から時計回り、0 以上 360 未満) です。scene.txt の「真北から ○ 度」に使います。
        /// </summary>
        public static double BearingOf(double heading, double north, double trim) => SunSite.Wrap360(heading - north - trim);

        /// <summary>方位 [度] を 16 方位の名前 (北、北北東、…) にします。</summary>
        public static string CompassName(double bearing)
        {
            int index = (int)Math.Floor(SunSite.Wrap360(bearing) / 22.5 + 0.5) % 16;
            return Names[index];
        }

        private static readonly string[] Names =
        {
            "北", "北北東", "北東", "東北東", "東", "東南東", "南東", "南南東",
            "南", "南南西", "南西", "西南西", "西", "西北西", "北西", "北北西",
        };
    }
}
