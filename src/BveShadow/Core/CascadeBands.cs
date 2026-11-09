using System;
using System.Collections.Generic;

namespace BveShadow.Core
{
    /// <summary>
    /// カスケードの境界で 2 枚を混ぜる帯と、深度の許容差を距離とともに寄せていく計算です。
    /// 受け手のシェーダー (ShadowReceiver.hlsl) と同じ式で、試験から確かめるために C# でも持ちます。どれも確保しません。
    /// 距離はどれも、カメラからのまっすぐな距離 (視線の向きの距離ではありません) です。
    /// </summary>
    public static class CascadeBands
    {
        /// <summary>0〜1 の t を、両端で傾きが 0 になるようになめらかにします (HLSL の smoothstep(0, 1, t) と同じです)。</summary>
        public static float Smooth01(float t)
        {
            t = t < 0 ? 0 : t > 1 ? 1 : t;
            return t * t * (3 - 2 * t);
        }

        /// <summary>
        /// カスケード index の中で、次のカスケードへ混ぜる割合 (0〜1) です。奥側の (far − near) × blend の帯で 0 から 1 へなめらかに増えます。
        /// 最後のカスケードは 0 です (遠景の影マップへ混ぜる割合は <see cref="FarWeight"/> です)。
        /// </summary>
        public static float BandWeight(float radial, IReadOnlyList<float> cascades, int index, float blend)
        {
            if (index >= cascades.Count - 1) return 0;
            float far = cascades[index];
            float near = index == 0 ? 0 : cascades[index - 1];
            float band = (far - near) * blend;
            if (!(band > 1e-3f)) return 0;
            return Smooth01((radial - (far - band)) / band);
        }

        /// <summary>遠景の影マップへ混ぜる割合です。bandStart から最後のカスケードの奥 lastNear まででなめらかに 0 から 1 へ増えます。</summary>
        public static float FarWeight(float radial, float bandStart, float lastNear)
            => Smooth01((radial - bandStart) / Math.Max(lastNear - bandStart, 1e-3f));

        /// <summary>
        /// 影を出す範囲の奥で薄める割合 (1 で薄めない、0 で消える) です。fadeStart から fadeEnd まででなめらかに 1 から 0 へ減ります。
        /// </summary>
        public static float Fade(float radial, float fadeStart, float fadeEnd)
            => Smooth01((fadeEnd - radial) / Math.Max(fadeEnd - fadeStart, 1e-3f));

        /// <summary>
        /// 画面の 4 隅のうち、視線の向きの距離 ÷ まっすぐな距離がいちばん小さい値です (中心のずれた投影も入れます)。
        /// まっすぐな距離 r の画素は、視線の向きに r × この値より手前にはありません。
        /// </summary>
        public static float MinForwardRatio(CameraProjection projection)
        {
            float tx = (1 + Math.Abs(projection.ShiftX)) / projection.XScale;
            float ty = (1 + Math.Abs(projection.ShiftY)) / projection.YScale;
            return (float)(1 / Math.Sqrt(1 + tx * tx + ty * ty));
        }

        /// <summary>
        /// カスケード index の影マップが覆う、視線の向きの距離の手前の端 [m] です。2 枚目からは、前のカスケードの奥を
        /// (幅 × blend) だけ手前へ伸ばします。カスケードはまっすぐな距離で選ぶので、前のカスケードの混ぜる帯の始まり
        /// (まっすぐな距離) にある画面の隅の画素も入るよう、その距離 × forwardRatio (<see cref="MinForwardRatio"/>) まで伸ばします。
        /// </summary>
        public static float SliceNear(IReadOnlyList<float> cascades, int index, float blend, float projectionNear, float forwardRatio)
        {
            float far = cascades[index];
            if (index == 0) return Math.Min(projectionNear, far * 0.5f);
            float previous = cascades[index - 1];
            float overlap = (far - previous) * blend;
            float previousNear = index >= 2 ? cascades[index - 2] : 0;
            float bandStart = previous - (previous - previousNear) * blend;
            float near = Math.Min(previous - overlap, bandStart * forwardRatio);
            return Math.Max(projectionNear, near);
        }

        /// <summary>
        /// カスケードごとに、深度の許容差 (長さ [m]) を寄せていく先の値を求めます。次のカスケードの値で、
        /// 最後のカスケードは遠景の影マップの値 (far が真のとき) か自分の値です。自分の値より小さくはしません
        /// (遠景の影マップはぼかしが小さいので、最後のカスケードより小さな値になることがあります。その物は自分の値で引き続けます)。
        /// 法線方向のずらし量は寄せません (寄せると、カスケードの奥側で細い物の影が痩せるためです)。
        /// </summary>
        public static void NextBias(float[] ownBias, int count, bool far, float farBias, float[] nextBias)
        {
            for (int i = 0; i < count; i++)
            {
                bool hasNext = i + 1 < count;
                nextBias[i] = Math.Max(ownBias[i], hasNext ? ownBias[i + 1] : far ? farBias : ownBias[i]);
            }
        }

        /// <summary>
        /// カスケード index を引くときに、自分の値から次の値 (<see cref="NextBias"/>) へ寄せる割合です。カスケードの始まり (前のカスケードの奥) で 0、
        /// 混ぜる帯の始まり (最後のカスケードは遠景の影マップへ混ぜ始める距離 farBandStart、遠景の影マップを使わなければ奥) で 1 です。
        /// 帯の中は 1 なので、帯で引く 2 枚はどちらも次の物の値を使います。
        /// </summary>
        public static float Grow(float radial, IReadOnlyList<float> cascades, int index, float blend, bool far, float farBandStart)
        {
            float farHere = cascades[index];
            float nearHere = index == 0 ? 0 : cascades[index - 1];
            float band = (farHere - nearHere) * blend;
            bool hasNext = index < cascades.Count - 1;
            float end = hasNext ? farHere - band : far ? farBandStart : farHere;
            float t = (radial - nearHere) / Math.Max(end - nearHere, 1e-3f);
            return t < 0 ? 0 : t > 1 ? 1 : t;
        }

        /// <summary>まっすぐな距離 radial の画素が、どのカスケードで引かれるかです (シェーダーの CascadeIndex と同じです)。</summary>
        public static int CascadeIndex(float radial, IReadOnlyList<float> cascades)
        {
            for (int i = 0; i < cascades.Count - 1; i++)
            {
                if (radial < cascades[i]) return i;
            }
            return cascades.Count - 1;
        }
    }
}
