using System;
using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>
    /// 毎フレーム少しずつ寄せる値を、フレームの速さによらず同じ速さで寄せるための計算と、影マップの光の向きの決め方です。どれも確保しません。
    /// </summary>
    public static class LightFollow
    {
        /// <summary>寄せる割合の基準にするフレームの長さ [秒] です (60 fps)。設定の「1 フレームに寄せる割合」は、この長さあたりの割合です。</summary>
        public const float ReferenceFrameSeconds = 1f / 60;

        /// <summary>1 フレームの長さとして使う上限 [秒] です。止まっていた (読み込みや一時停止の) あとの 1 フレームで一気に寄せないためです。</summary>
        public const float MaxFrameSeconds = 0.25f;

        /// <summary>
        /// 60 fps の 1 フレームで perFrame の割合だけ寄せる速さを、seconds 秒のフレームで寄せる割合に直します (1 − (1 − perFrame)^(seconds × 60))。
        /// 60 fps なら perFrame のまま、90 fps なら 1 フレームあたり少なくなり、1 秒たったときの寄り方はどちらも同じです。
        /// </summary>
        public static float Rate(float perFrame, float seconds)
        {
            if (!(perFrame > 0)) return 0;
            if (perFrame >= 1) return 1;
            if (!(seconds > 0)) return 0;
            seconds = Math.Min(seconds, MaxFrameSeconds);
            return 1 - (float)Math.Pow(1 - perFrame, seconds / ReferenceFrameSeconds);
        }

        /// <summary>
        /// 影マップに使う光の向き (地面に固定した座標系で光が進む向き) を決めます。latched は前のフレームで使った向き、target はいま求めた向きです。
        /// BVE の路線の光 (computed が偽) は、線路の向きに合わせてブロックごとに回り、車体の動揺でもわずかに揺れるので、ずれが hold より小さいあいだは
        /// 前の向きのまま固定し、大きくなったら settle まで時間で合わせ直します (rate は 1 フレームに寄せる割合)。
        /// 季節と時刻から求めた太陽や、設定で上書きした太陽 (computed が真) は、ゆっくりなめらかに動くので固定せず、そのまま使います。
        /// どちらも、hold を超えて急に変わったとき (設定を変えたときなど) は合わせ直します。ずれが大きすぎる (cos 0.9 未満) ときはすぐに合わせます。
        /// </summary>
        public static Vector3 Step(Vector3? latched, Vector3 target, bool computed, float hold, float settle, float rate, ref bool realigning)
        {
            if (!latched.HasValue) return target;
            Vector3 previous = latched.Value;
            float alignment = Vector3.Dot(previous, target);
            if (alignment < 0.9f)
            {
                realigning = false;
                return target;
            }
            if (alignment < hold) realigning = true;
            if (realigning && alignment > settle) realigning = false;
            if (realigning) return Vector3.Normalize(Vector3.Lerp(previous, target, rate));
            return computed ? target : previous;
        }
    }
}
