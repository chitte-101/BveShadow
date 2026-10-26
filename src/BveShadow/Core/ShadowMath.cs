using System;
using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>
    /// D3D の透視投影行列 (行ベクトル規約) から読み取ったカメラの画角と描画範囲です。
    /// </summary>
    public readonly struct CameraProjection
    {
        public CameraProjection(float xScale, float yScale, float near, float far, float forward)
        {
            XScale = xScale;
            YScale = yScale;
            Near = near;
            Far = far;
            Forward = forward;
        }

        public float XScale { get; }
        public float YScale { get; }
        public float Near { get; }
        public float Far { get; }

        /// <summary>カメラ空間で前方を指す Z の符号です。左手系なら +1、右手系なら -1 です。</summary>
        public float Forward { get; }

        public static bool TryFrom(Matrix4x4 p, out CameraProjection result)
        {
            result = default;

            float forward = p.M34;
            if (Math.Abs(Math.Abs(forward) - 1) > 1e-3f || Math.Abs(p.M44) > 1e-3f) return false;
            if (p.M11 <= 0 || p.M22 <= 0) return false;

            // z_clip = z * M33 + M43、w = z * M34。z_ndc = 0 が手前、1 が奥です。
            float near = -p.M43 / p.M33 * forward;
            float far = p.M43 / (p.M34 - p.M33) * forward;
            if (!(near > 0) || !(far > near)) return false;

            result = new CameraProjection(p.M11, p.M22, near, far, forward);
            return true;
        }

        /// <summary>カメラ空間の点の前方距離を返します。</summary>
        public float Depth(Vector3 cameraPosition) => cameraPosition.Z * Forward;
    }

    public readonly struct BoundingSphere
    {
        public BoundingSphere(Vector3 center, float radius)
        {
            Center = center;
            Radius = radius;
        }

        public Vector3 Center { get; }
        public float Radius { get; }

        public BoundingSphere Transform(Matrix4x4 m)
        {
            Vector3 center = Vector3.Transform(Center, m);
            float sx = new Vector3(m.M11, m.M12, m.M13).Length();
            float sy = new Vector3(m.M21, m.M22, m.M23).Length();
            float sz = new Vector3(m.M31, m.M32, m.M33).Length();
            return new BoundingSphere(center, Radius * Math.Max(sx, Math.Max(sy, sz)));
        }
    }

    /// <summary>1 つのカスケード (距離帯) の影マップを作るための行列です。</summary>
    public readonly struct CascadeFit
    {
        public CascadeFit(Matrix4x4 cameraToClip, float halfExtent, float depthRange)
        {
            CameraToClip = cameraToClip;
            HalfExtent = halfExtent;
            DepthRange = depthRange;
        }

        /// <summary>カメラ空間から光源のクリップ空間 (x, y は -1..1、z は 0..1) への変換です。</summary>
        public Matrix4x4 CameraToClip { get; }

        /// <summary>影マップ 1 枚が覆う範囲の半幅 [m] です。</summary>
        public float HalfExtent { get; }

        /// <summary>影マップの深度 0..1 が表す長さ [m] です。</summary>
        public float DepthRange { get; }

        public float TexelSize(int resolution) => HalfExtent * 2 / resolution;
    }

    public static class ShadowMath
    {
        /// <summary>
        /// カメラ空間で [near, far] の距離帯を囲む球を返します。
        /// 半径は画角と距離だけで決まるので、カメラが回転しても影マップの解像度が変わりません。
        /// </summary>
        public static BoundingSphere SliceBoundingSphere(CameraProjection projection, float near, float far)
        {
            if (!(far > near)) throw new ArgumentOutOfRangeException(nameof(far));

            float k = (float)Math.Sqrt(1 / (projection.XScale * projection.XScale) + 1 / (projection.YScale * projection.YScale));
            float nearHalfDiagonal = near * k;
            float farHalfDiagonal = far * k;

            // 視線上の中心 c で、手前の角と奥の角までの距離が等しくなる位置を求めます。
            float c = (far * far + farHalfDiagonal * farHalfDiagonal - near * near - nearHalfDiagonal * nearHalfDiagonal) / (2 * (far - near));
            c = Math.Max(near, Math.Min(far, c));

            float toNear = (float)Math.Sqrt((c - near) * (c - near) + nearHalfDiagonal * nearHalfDiagonal);
            float toFar = (float)Math.Sqrt((far - c) * (far - c) + farHalfDiagonal * farHalfDiagonal);

            return new BoundingSphere(new Vector3(0, 0, c * projection.Forward), Math.Max(toNear, toFar));
        }

        /// <summary>
        /// 光の進む向きを +Z とする回転行列 (安定空間 → 光源空間) を返します。
        /// </summary>
        public static Matrix4x4 LightRotation(Vector3 lightTravelDirection)
        {
            Vector3 z = Vector3.Normalize(lightTravelDirection);
            Vector3 up = Math.Abs(z.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
            Vector3 x = Vector3.Normalize(Vector3.Cross(up, z));
            Vector3 y = Vector3.Cross(z, x);

            return new Matrix4x4(
                x.X, y.X, z.X, 0,
                x.Y, y.Y, z.Y, 0,
                x.Z, y.Z, z.Z, 0,
                0, 0, 0, 1);
        }

        /// <summary>
        /// カスケードの球を光源から見た正射影に収めます。
        /// 中心は影マップの 1 テクセル単位にそろえ、カメラが動いたときの影のちらつきを抑えます。
        /// </summary>
        /// <param name="cameraSphere">カメラ空間の球です。</param>
        /// <param name="stableFromCamera">カメラ空間から、地面に固定された安定空間への変換です。</param>
        /// <param name="lightRotation">安定空間から光源空間への回転です。</param>
        /// <param name="resolution">カスケード 1 枚の解像度 [px] です。</param>
        /// <param name="casterBackDistance">球より光源側へ広げる距離 [m] です。画面外の影を落とす物体を含めます。</param>
        public static CascadeFit FitCascade(BoundingSphere cameraSphere, Matrix4x4 stableFromCamera, Matrix4x4 lightRotation, int resolution, float casterBackDistance)
        {
            float halfExtent = (float)Math.Ceiling(cameraSphere.Radius * 16) / 16;
            float texel = halfExtent * 2 / resolution;

            Vector3 centerStable = Vector3.Transform(cameraSphere.Center, stableFromCamera);
            Vector3 centerLight = Vector3.Transform(centerStable, lightRotation);

            float cx = (float)Math.Floor(centerLight.X / texel) * texel;
            float cy = (float)Math.Floor(centerLight.Y / texel) * texel;
            float zNear = centerLight.Z - halfExtent - casterBackDistance;
            float depthRange = halfExtent * 2 + casterBackDistance;

            var ortho = new Matrix4x4(
                1 / halfExtent, 0, 0, 0,
                0, 1 / halfExtent, 0, 0,
                0, 0, 1 / depthRange, 0,
                -cx / halfExtent, -cy / halfExtent, -zNear / depthRange, 1);

            return new CascadeFit(stableFromCamera * lightRotation * ortho, halfExtent, depthRange);
        }

        /// <summary>
        /// 光源のクリップ空間から、横に並べた影マップアトラスのテクスチャ座標への変換を返します。
        /// </summary>
        public static Matrix4x4 ClipToAtlas(int cascadeIndex, int cascadeCount)
        {
            return new Matrix4x4(
                0.5f / cascadeCount, 0, 0, 0,
                0, -0.5f, 0, 0,
                0, 0, 1, 0,
                (0.5f + cascadeIndex) / cascadeCount, 0.5f, 0, 1);
        }

        /// <summary>光源のクリップ空間で、球がカスケードの範囲にかかるかを返します。</summary>
        public static bool IntersectsCascade(BoundingSphere cameraSphere, CascadeFit cascade)
        {
            Vector3 c = Vector3.Transform(cameraSphere.Center, cascade.CameraToClip);
            float rxy = cameraSphere.Radius / cascade.HalfExtent;
            float rz = cameraSphere.Radius / cascade.DepthRange;

            return Math.Abs(c.X) <= 1 + rxy
                && Math.Abs(c.Y) <= 1 + rxy
                && c.Z >= -rz
                && c.Z <= 1 + rz;
        }

        /// <summary>球がカメラの視野内かつ指定距離以内にあるかを返します。</summary>
        public static bool IntersectsView(BoundingSphere cameraSphere, CameraProjection projection, float maxDistance)
        {
            Vector3 c = cameraSphere.Center;
            float r = cameraSphere.Radius;
            float depth = projection.Depth(c);

            if (depth + r < projection.Near) return false;
            if (depth - r > maxDistance) return false;

            float xs = projection.XScale;
            float ys = projection.YScale;
            if ((Math.Abs(c.X) * xs - depth) / (float)Math.Sqrt(xs * xs + 1) > r) return false;
            if ((Math.Abs(c.Y) * ys - depth) / (float)Math.Sqrt(ys * ys + 1) > r) return false;

            return true;
        }

        /// <summary>
        /// 距離帯の球を、カメラの後ろ方向へ広げます。足元から後ろにかけて影が落ちるようにします。
        /// </summary>
        public static BoundingSphere ExtendBackward(BoundingSphere cameraSphere, CameraProjection projection, float distance)
        {
            if (!(distance > 0)) return cameraSphere;

            float half = distance * 0.5f;
            Vector3 center = cameraSphere.Center - new Vector3(0, 0, half * projection.Forward);
            return new BoundingSphere(center, cameraSphere.Radius + half);
        }

        public static Vector3 TransformDirection(Vector3 direction, Matrix4x4 m) => Vector3.TransformNormal(direction, m);
    }
}
