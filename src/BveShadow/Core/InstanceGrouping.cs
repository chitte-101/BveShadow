using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>
    /// 同じモデルの記録をまとめて描く (ハードウェアのインスタンス) ための、記録の並べ替えと、置き場所ごとの値の詰め方です。
    /// 描画の側 (ShadowRenderer.Instancing.cs、InstanceBuffer.cs) から使います。どれも確保しません (配列は呼ぶ側が用意します)。
    /// </summary>
    internal static class InstanceGrouping
    {
        /// <summary>置き場所 1 つぶんの float の数です (64 バイト。変換の 1〜3 列目と予備の 1 つ)。</summary>
        public const int FloatsPerInstance = 16;

        /// <summary>
        /// 記録 0〜count − 1 を、まとまりの番号 groups[i] (0 以上 groupCount 未満) ごとに並べ、output に書きます (数え上げの並べ替え)。
        /// まとまりは番号の順、同じまとまりの中は記録の順です。starts[g] はまとまり g の先頭、starts[groupCount] は count になります。
        /// cursor は作業用で、groupCount 個以上要ります。
        /// </summary>
        public static void SortAll(int[] groups, int count, int groupCount, int[] starts, int[] cursor, int[] output)
        {
            for (int g = 0; g < groupCount; g++) cursor[g] = 0;
            for (int i = 0; i < count; i++) cursor[groups[i]]++;
            int sum = 0;
            for (int g = 0; g < groupCount; g++)
            {
                int size = cursor[g];
                starts[g] = sum;
                cursor[g] = sum;
                sum += size;
            }
            starts[groupCount] = sum;
            for (int i = 0; i < count; i++) output[cursor[groups[i]]++] = i;
        }

        /// <summary>
        /// 記録の番号 source[0]〜source[count − 1] を、同じまとまりが続くように並べ直して output に書きます。
        /// まとまりは番号の順、同じまとまりの中は source の順のままです。
        /// </summary>
        public static void SortList(int[] source, int count, int[] groups, int groupCount, int[] cursor, int[] output)
        {
            for (int g = 0; g < groupCount; g++) cursor[g] = 0;
            for (int i = 0; i < count; i++) cursor[groups[source[i]]]++;
            Prefix(cursor, groupCount);
            for (int i = 0; i < count; i++)
            {
                int record = source[i];
                output[cursor[groups[record]]++] = record;
            }
        }

        /// <summary>記録 start〜end − 1 を、同じまとまりが続くように並べ直して output の先頭から書きます。同じまとまりの中は記録の順です。</summary>
        public static void SortRange(int start, int end, int[] groups, int groupCount, int[] cursor, int[] output)
        {
            for (int g = 0; g < groupCount; g++) cursor[g] = 0;
            for (int i = start; i < end; i++) cursor[groups[i]]++;
            Prefix(cursor, groupCount);
            for (int i = start; i < end; i++) output[cursor[groups[i]]++] = i;
        }

        private static void Prefix(int[] cursor, int groupCount)
        {
            int sum = 0;
            for (int g = 0; g < groupCount; g++)
            {
                int size = cursor[g];
                cursor[g] = sum;
                sum += size;
            }
        }

        /// <summary>
        /// モデル座標からカメラ空間への変換 m を、置き場所 1 つぶんの値として target[offset] から 16 個に詰めます。
        /// 1〜3 列目を順に並べ (シェーダーは dot(float4(位置, 1), 列) でカメラ空間の x、y、z を求めます)、最後の 4 つは 0 です。
        /// 4 列目は (0, 0, 0, 1) のはずなので送りません (<see cref="IsAffine"/>)。
        /// </summary>
        public static void Pack(in Matrix4x4 m, float[] target, int offset)
        {
            target[offset] = m.M11; target[offset + 1] = m.M21; target[offset + 2] = m.M31; target[offset + 3] = m.M41;
            target[offset + 4] = m.M12; target[offset + 5] = m.M22; target[offset + 6] = m.M32; target[offset + 7] = m.M42;
            target[offset + 8] = m.M13; target[offset + 9] = m.M23; target[offset + 10] = m.M33; target[offset + 11] = m.M43;
            target[offset + 12] = 0; target[offset + 13] = 0; target[offset + 14] = 0; target[offset + 15] = 0;
        }

        /// <summary>変換を置き場所の値として送れる形 (4 列目が 0, 0, 0, 1) かどうかです。BVE の置き場所の変換は回転・拡大と平行移動だけなので、ふつうは真です。</summary>
        public static bool IsAffine(in Matrix4x4 m) => m.M14 == 0 && m.M24 == 0 && m.M34 == 0 && m.M44 == 1;
    }
}
