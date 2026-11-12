using System;

namespace BveShadow.Core.Sun
{
    /// <summary>地面に固定した座標系の向きを求めた結果です。</summary>
    internal struct AnchorHeadingResult
    {
        /// <summary>地面に固定した座標系の +Z の、BVE の向き (路線の初めの直線から時計回り) [度] です。</summary>
        public double Heading;

        /// <summary>遠くのブロックからも同じ向きが求まったかどうかです。偽なら Heading は確かめられていません。</summary>
        public bool Verified;

        /// <summary>
        /// 線路の形 (カーブの曲率の符号) が、描いているブロックの向きと逆だったかどうかです。真なら FlippedMessage をログに書きます。
        /// Check が真を返したら、呼ぶ側は線路の形を左右反転 (TrackGeometry.Mirrored) して、北の向きと地面に固定した座標系の向きを求め直します。
        /// 求め直したあとの結果では、反転したことを表します (scene.txt に書きます)。
        /// </summary>
        public bool Flipped;

        /// <summary>列車のいるブロックから求めた向きと、遠くのブロックから求めた向きの差 [度] (0〜180) です。使ったほうの符号での差です。</summary>
        public double Difference;
    }

    /// <summary>
    /// 地面に固定した座標系 (描画側の stable 空間) が、路線の初めの直線から見てどちらを向いているかを求めます。
    /// 列車のいるブロックの向き (TrackGeometry) と、そのブロックの座標から地面に固定した座標系への行列 (BaseToAnchor) から決まります。
    /// 向きが変わる (ジャンプなどで座標系を作り直した) ときにだけ呼びます。
    /// </summary>
    internal static class AnchorHeading
    {
        /// <summary>2 通りに求めた向きがこれ [度] より離れていたら、合っていないとみなします。</summary>
        public const double Tolerance = 0.5;

        /// <summary>行列の回る向きが想定と逆だったときに、ログに書く文です。</summary>
        public const string FlippedMessage = "線路の向きの符号が想定と逆でした。カーブの向きを逆にして、線路の形と北の向きを求め直します。";

        private const double ToDegrees = 180 / Math.PI;

        /// <summary>
        /// 地面に固定した座標系の +Z の BVE の向き [度] です。baseHeading は列車のいるブロックの向き [度]、m31 と m33 は BaseToAnchor
        /// (行ベクトルの並び) の 3 行目の X と Z の成分 (ブロックの +Z を地面に固定した座標系で見た向き) です。
        /// 向きは +Z から +X へ時計回りに測るので、ブロックの +Z は座標系の中で atan2(m31, m33) を向いています。
        /// </summary>
        public static double FromBaseToAnchor(double baseHeading, double m31, double m33)
            => baseHeading - Math.Atan2(m31, m33) * ToDegrees;

        /// <summary>行列の回る向きが想定と逆だとしたときの向き [度] です。確かめ (Check) で使います。</summary>
        public static double FromBaseToAnchorFlipped(double baseHeading, double m31, double m33)
            => baseHeading + Math.Atan2(m31, m33) * ToDegrees;

        /// <summary>
        /// 向きを求め、遠くのブロックからも同じ向きが求まるかを確かめます。
        /// farHeading は描いているうちでいちばん遠いブロックの向き [度]、far31 と far33 は (そのブロックの WorldMatrix × BaseToAnchor) の 3 行目の X と Z です。
        /// 2 つが 0.5 度より離れていたら、線路の向きの符号を逆にして求め直します。逆にすると合うなら Flipped を真にします。
        /// そのときの Heading は、線路の向きの符号を逆にした値 (左右を反転した世界での向き) なので、そのまま描画には使えません。
        /// 呼ぶ側は線路の形を TrackGeometry.Mirrored に替え、北の向き (SunSite) も作り直してから、もう一度 Check を呼びます
        /// (反転した線路の形では、想定どおりの式で合います)。どちらでも合わなければ、想定どおりの向きを返して Verified を偽にします。
        /// </summary>
        public static AnchorHeadingResult Check(double baseHeading, double m31, double m33, double farHeading, double far31, double far33)
        {
            double near = FromBaseToAnchor(baseHeading, m31, m33);
            double far = FromBaseToAnchor(farHeading, far31, far33);
            double difference = Math.Abs(SunPath.Wrap180(near - far));
            if (difference <= Tolerance)
                return new AnchorHeadingResult { Heading = near, Verified = true, Flipped = false, Difference = difference };

            double nearFlipped = FromBaseToAnchorFlipped(baseHeading, m31, m33);
            double farFlipped = FromBaseToAnchorFlipped(farHeading, far31, far33);
            double flippedDifference = Math.Abs(SunPath.Wrap180(nearFlipped - farFlipped));
            if (flippedDifference <= Tolerance)
                return new AnchorHeadingResult { Heading = nearFlipped, Verified = true, Flipped = true, Difference = flippedDifference };

            return new AnchorHeadingResult { Heading = near, Verified = false, Flipped = false, Difference = difference };
        }
    }
}
