using System;
using System.Collections.Generic;
using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>
    /// 描画距離まで影を出す遠景の影マップ (ShadowRenderer.Far.cs) と、その影マップを引く受け手の計算です。
    /// どれも確保しません。試験からも呼びます。
    /// </summary>
    public static class FarShadowMath
    {
        /// <summary>遠景の影マップを縦横に分ける数です (4 × 4 の小さな四角を、何フレームかに分けて描きます)。</summary>
        public const int SubTiles = 4;

        /// <summary>遠景の影マップの半径をそろえる刻み (5 %) です。描画距離やズームがわずかに動いても、テクセルの格子が変わらないようにします。</summary>
        public const float RadiusStep = 1.05f;

        /// <summary>描画距離がこの割合より大きく変わったときだけ、遠景の影マップの奥の距離を変えます。</summary>
        public const float DistanceHysteresis = 0.05f;

        /// <summary>
        /// 遠景の影マップが受け持ち始める距離 [m] です。いちばん奥のカスケードの、手前のカスケードと混ぜる帯の始まりと同じ規則
        /// (最後の値 − (最後の値 − その手前の値) × blend) で決め、そこから最後のカスケードの奥まで 2 枚を混ぜます。
        /// カスケードの手前を伸ばす規則 (前のカスケードの奥 − 重なり) をそのまま使うと、遠景の影マップが 1 m ほどから始まってしまいます。
        /// </summary>
        public static float FarStart(IReadOnlyList<float> cascades, float blend)
        {
            if (cascades is null || cascades.Count == 0) return 0;
            float last = cascades[cascades.Count - 1];
            float previous = cascades.Count >= 2 ? cascades[cascades.Count - 2] : 0;
            return last - (last - previous) * Math.Max(0, Math.Min(1, blend));
        }

        /// <summary>
        /// カメラ空間で [near, far] の距離帯を囲む球を返します。SliceBoundingSphere の球を、中心のずれた投影の 8 つの角
        /// (ShiftX、ShiftY) も入るまで広げます。中心は視線の上のままです。
        /// </summary>
        public static BoundingSphere FarSphere(CameraProjection projection, float near, float far)
        {
            BoundingSphere slice = ShadowMath.SliceBoundingSphere(projection, near, far);
            float radius = slice.Radius;
            Vector3 center = slice.Center;
            for (int corner = 0; corner < 8; corner++)
            {
                float d = (corner & 4) != 0 ? far : near;
                float sx = (corner & 1) != 0 ? 1 : -1;
                float sy = (corner & 2) != 0 ? 1 : -1;
                var point = new Vector3((sx - projection.ShiftX) * d / projection.XScale, (sy - projection.ShiftY) * d / projection.YScale, d * projection.Forward);
                radius = Math.Max(radius, Vector3.Distance(point, center));
            }
            return new BoundingSphere(center, radius);
        }

        /// <summary>
        /// 遠景の影マップの奥が、BVE の描画距離かフォグの終わりで決まるときに、影を薄めていく長さの上限 [m] です (BVE のブロック 2 つぶん)。
        /// その奥には BVE が物を描かない (かフォグに隠れる) ので、長く薄める必要がありません。描画距離の端に現れたブロックの影は、
        /// 近づく 50 m のあいだに濃くなります。
        /// </summary>
        public const float SceneEdgeFade = 50f;

        /// <summary>
        /// 遠景の影マップの奥で影を薄めていく長さ [m] です。最後のカスケードから奥 (farDistance) までの fadeRange の割合で、
        /// 奥が描画距離かフォグの終わりで決まるとき (sceneEdge) は <see cref="SceneEdgeFade"/> までにします。
        /// FarShadowMax や FarShadow の距離で切るときは、その奥にも BVE が物を描くので、割合のままなめらかに消します。
        /// </summary>
        public static float FadeLength(float farDistance, float lastNear, float fadeRange, bool sceneEdge)
        {
            float length = fadeRange * Math.Max(0, farDistance - lastNear);
            return sceneEdge ? Math.Min(length, SceneEdgeFade) : length;
        }

        /// <summary>半径を <see cref="RadiusStep"/> の刻みに切り上げます (1 m の 1.05 の累乗)。</summary>
        public static float QuantizeRadius(float radius)
        {
            if (!(radius > 1)) return 1;
            double steps = Math.Ceiling(Math.Log(radius) / Math.Log(RadiusStep) - 1e-6);
            return (float)Math.Pow(RadiusStep, steps);
        }

        /// <summary>
        /// 遠景の影マップの半径を決めます。いまの半径 current で足りて、しかも 2 刻みより大きすぎないうちは current のままにし、
        /// そうでなければ要る半径 required を刻みに切り上げた値にします。current が 0 以下なら切り上げた値です。
        /// </summary>
        public static float KeepRadius(float current, float required)
        {
            if (current > 0 && required <= current && required * RadiusStep * RadiusStep >= current) return current;
            return QuantizeRadius(required);
        }

        /// <summary>
        /// 遠景の影マップの奥の距離を決めます。いまの距離 current から <see cref="DistanceHysteresis"/> の割合を超えて変わったときだけ wanted にします。
        /// current が 0 以下なら wanted です。
        /// </summary>
        public static float KeepDistance(float current, float wanted)
        {
            if (!(current > 0)) return wanted;
            return Math.Abs(wanted - current) > current * DistanceHysteresis ? wanted : current;
        }

        /// <summary>
        /// 影マップ fit の、横 i 番目・縦 j 番目 (上から) の小さな四角だけを描くための位置合わせを返します。
        /// 光源のクリップ空間をその四角が -1〜1 になるよう広げた物で、テクセルの格子は元の fit と同じです。
        /// 描くときは、その四角の画素の範囲をビューポートにし、解像度は元の 1/tiles とします。
        /// </summary>
        public static CascadeFit SubTileFit(in CascadeFit fit, int i, int j, int tiles)
        {
            float size = 2f / tiles;
            float cx = -1 + (i + 0.5f) * size;
            float cy = 1 - (j + 0.5f) * size;
            var scale = new Matrix4x4(
                tiles, 0, 0, 0,
                0, tiles, 0, 0,
                0, 0, 1, 0,
                -cx * tiles, -cy * tiles, 0, 1);
            return new CascadeFit(fit.CameraToClip * scale, fit.StableToClip * scale, fit.HalfExtent / tiles, fit.DepthRange);
        }

        /// <summary>
        /// カメラ空間の球が、影マップ fit のどの小さな四角にかかるかを返します (横 x0〜x1、縦 y0〜y1。どちらも端を含みます)。
        /// 球が影マップの範囲 (光源の側と奥の深さも含めて) にかからなければ偽です。
        /// </summary>
        public static bool SubTileRange(in BoundingSphere cameraSphere, in CascadeFit fit, int tiles, out int x0, out int y0, out int x1, out int y1)
            => new SubTileCull(in fit, tiles).Range(in cameraSphere, out x0, out y0, out x1, out y1);

        /// <summary>
        /// 受け手 (影を重ねる物) の重み 0〜1 です。画面の上の大きさ (半径 [px]) が ReceiverMinPixels の N から 1.5 N のあいだで 0 から 1 へなめらかに増えます。
        /// 近くは省かないので、from [m] (2 枚目のカスケードの奥) から 1.5 × from までのあいだで、この重みを効かせ始めます。
        /// 0 なら描きません。重ねる影はこの重みで薄くなるので、遠ざかる小物の影が急に消えたり、近づく小物に急に付いたりしません。
        /// </summary>
        /// <param name="radius">包み球の半径 [m] です。</param>
        /// <param name="distance">包み球の手前の端までの前方距離 [m] です。</param>
        /// <param name="pixelScale">画面の幅の半分 × 投影の横の倍率です (半径 r の物が距離 d で r × pixelScale / d 画素)。</param>
        public static float ReceiverSizeWeight(float radius, float distance, float pixelScale, float minPixels, float from)
        {
            if (!(minPixels > 0) || !(distance > from)) return 1;
            float pixels = radius * pixelScale / distance;
            float size = SmoothStep(minPixels, minPixels * 1.5f, pixels);
            float gate = from > 0 ? SmoothStep(from, from * 1.5f, distance) : 1;
            return 1 - gate * (1 - size);
        }

        /// <summary>
        /// 受け手を描くときに、深度 (0〜1) を手前へ寄せる量です。奥にある別の面の影を拾わないよう、距離 z [m] の所で
        /// max(2 cm, z の 0.1 %) だけ手前の面までしか通しません (深度の差は、距離の差 × near ÷ z² です)。
        /// 近くでは今までの ReceiverDepthBias (maxBias) で頭打ちにするので、今までと同じです (near 1 m なら 50 m まで)。
        /// </summary>
        public static float ReceiverDepthBias(float z, float near, float maxBias)
        {
            if (!(z > 0)) return maxBias;
            float tolerance = Math.Max(0.02f, 0.001f * z);
            return Math.Min(maxBias, tolerance * near / (z * z));
        }

        /// <summary>自列車の信号を影から外す割合です。SignalRange の 0.9 倍から 1 倍のあいだで 1 から 0 へなめらかに減ります。</summary>
        public static float SignalKeepShare(float distance, float range)
        {
            if (!(range > 0)) return 0;
            return 1 - SmoothStep(range * 0.9f, range, distance);
        }

        /// <summary>HLSL の smoothstep と同じです。</summary>
        public static float SmoothStep(float edge0, float edge1, float x)
        {
            if (!(edge1 > edge0)) return x >= edge1 ? 1 : 0;
            float t = Math.Max(0, Math.Min(1, (x - edge0) / (edge1 - edge0)));
            return t * t * (3 - 2 * t);
        }

        internal static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
    }

    /// <summary>
    /// <see cref="FarShadowMath.SubTileRange"/> を、同じ影マップについて何千件も続けて調べるために、変換の値を先に取り出しておく物です (結果は同じです)。
    /// </summary>
    public readonly struct SubTileCull
    {
        private readonly float M11, M12, M13, M21, M22, M23, M31, M32, M33, M41, M42, M43;
        private readonly float InverseHalfExtent, InverseDepthRange;
        private readonly int Tiles;

        public SubTileCull(in CascadeFit fit, int tiles)
        {
            Matrix4x4 m = fit.CameraToClip;
            M11 = m.M11; M12 = m.M12; M13 = m.M13;
            M21 = m.M21; M22 = m.M22; M23 = m.M23;
            M31 = m.M31; M32 = m.M32; M33 = m.M33;
            M41 = m.M41; M42 = m.M42; M43 = m.M43;
            InverseHalfExtent = 1 / fit.HalfExtent;
            InverseDepthRange = 1 / fit.DepthRange;
            Tiles = tiles;
        }

        /// <summary>球がかかる小さな四角の範囲 (横 x0〜x1、縦 y0〜y1、上から) を返します。影マップの範囲にかからなければ偽です。</summary>
        public bool Range(in BoundingSphere cameraSphere, out int x0, out int y0, out int x1, out int y1)
        {
            x0 = y0 = x1 = y1 = 0;
            Vector3 p = cameraSphere.Center;
            float x = p.X * M11 + p.Y * M21 + p.Z * M31 + M41;
            float y = p.X * M12 + p.Y * M22 + p.Z * M32 + M42;
            float z = p.X * M13 + p.Y * M23 + p.Z * M33 + M43;
            float rxy = cameraSphere.Radius * InverseHalfExtent;
            float rz = cameraSphere.Radius * InverseDepthRange;
            if (x + rxy < -1 || x - rxy > 1 || y + rxy < -1 || y - rxy > 1 || z < -rz || z > 1 + rz) return false;
            int last = Tiles - 1;
            float half = Tiles * 0.5f;
            x0 = FarShadowMath.Clamp((int)Math.Floor((x - rxy + 1) * half), 0, last);
            x1 = FarShadowMath.Clamp((int)Math.Floor((x + rxy + 1) * half), 0, last);
            // 縦は上 (クリップ空間の +1) から数えます。
            y0 = FarShadowMath.Clamp((int)Math.Floor((1 - (y + rxy)) * half), 0, last);
            y1 = FarShadowMath.Clamp((int)Math.Floor((1 - (y - rxy)) * half), 0, last);
            return true;
        }
    }
}
