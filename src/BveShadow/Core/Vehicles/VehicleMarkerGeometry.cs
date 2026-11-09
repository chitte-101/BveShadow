using System;
using System.Numerics;

namespace BveShadow.Core.Vehicles
{
    /// <summary>灯の目印の線分の 1 つです (カメラの座標)。色は D3D の ARGB です。</summary>
    public struct MarkerSegment
    {
        public Vector3 From;
        public Vector3 To;
        public uint Color;
    }

    /// <summary>
    /// VehicleDebug の灯の目印です (車両の仕様 12.2)。灯の位置の小さな十字と光軸の線、前の端の面の枠と車体の中心線を、
    /// カメラの座標の線分にします。運転士の目から前の端と中心線までの置き方 ([ViewPoint] の符号。未確認 U1) を、画面で確かめるのに使います。
    /// 線分の配列は呼ぶ側が 1 回だけ確保し、毎フレームの Build と Project は確保しません。
    /// </summary>
    public static class VehicleMarkerGeometry
    {
        /// <summary>線分の数の上限です (枠 5 本 + 灯 16 灯 × 4 本 = 69 本に余裕を持たせた数)。</summary>
        public const int MaxSegments = 96;

        /// <summary>十字の腕の長さ [m] と、光軸の線の長さ [m] (前照灯と、急行灯・標識灯・尾灯) です。</summary>
        public const float CrossSize = 0.15f;
        public const float BeamLength = 5f;
        public const float GlowLength = 1f;

        /// <summary>色 (ARGB) です。点いていない灯は暗い色です。</summary>
        public const uint FaceColor = 0xFF40FF40;
        public const uint HeadlightColor = 0xFFFFE060;
        public const uint HeadlightDim = 0xFF806A30;
        public const uint MarkerColor = 0xFFFFFFFF;
        public const uint MarkerDim = 0xFF808080;
        public const uint TailColor = 0xFFFF3020;
        public const uint TailDim = 0xFF801810;

        /// <summary>
        /// 目印の線分を segments に詰め、数を返します。lamps は計画の灯、litMask は灯ごとの点灯のビット列で、litKnown が偽ならどの灯も点いているものとして描きます。
        /// beamDrop は今のビームの光軸の下がり、boxWidth と boxHeight は前の端の面の枠の幅と高さ [m] です。確保しません。
        /// </summary>
        public static int Build(LampPlan[] lamps, int litMask, bool litKnown, in VehicleSpace space, float beamDrop, float boxWidth, float boxHeight, MarkerSegment[] segments)
        {
            if (segments is null) return 0;
            int n = 0;
            // 前の端の面の枠 (下の辺がレール面) と、車体の中心線です。
            float half = Math.Max(0.1f, boxWidth) * 0.5f;
            float top = Math.Max(0.1f, boxHeight);
            Vector3 leftBottom = space.FrontPoint(new Vector3(-half, 0, 0));
            Vector3 rightBottom = space.FrontPoint(new Vector3(half, 0, 0));
            Vector3 rightTop = space.FrontPoint(new Vector3(half, top, 0));
            Vector3 leftTop = space.FrontPoint(new Vector3(-half, top, 0));
            Add(segments, ref n, leftBottom, rightBottom, FaceColor);
            Add(segments, ref n, rightBottom, rightTop, FaceColor);
            Add(segments, ref n, rightTop, leftTop, FaceColor);
            Add(segments, ref n, leftTop, leftBottom, FaceColor);
            Add(segments, ref n, space.FrontPoint(Vector3.Zero), space.FrontPoint(new Vector3(0, top, 0)), FaceColor);
            if (lamps is null) return n;

            for (int i = 0; i < lamps.Length; i++)
            {
                LampPlan lamp = lamps[i];
                if (lamp is null) continue;
                if (n + 4 > segments.Length) break;
                bool lit = !litKnown || i < 31 && (litMask & (1 << i)) != 0;
                uint color = ColorOf(lamp.Type, lit);
                Vector3 p = space.Point(lamp.End, lamp.Position);
                Add(segments, ref n, p - space.Right * CrossSize, p + space.Right * CrossSize, color);
                Add(segments, ref n, p - space.Up * CrossSize, p + space.Up * CrossSize, color);
                Add(segments, ref n, p - space.Forward * CrossSize, p + space.Forward * CrossSize, color);
                Vector3 axis = lamp.Type == LampType.Headlight
                    ? space.BeamAxis(beamDrop) * BeamLength
                    : space.Direction(lamp.End, lamp.Direction) * GlowLength;
                Add(segments, ref n, p, p + axis, color);
            }
            return n;
        }

        /// <summary>灯の種類と点いているかどうかの色です。</summary>
        public static uint ColorOf(LampType type, bool lit)
        {
            switch (type)
            {
                case LampType.Headlight: return lit ? HeadlightColor : HeadlightDim;
                case LampType.Marker: return lit ? MarkerColor : MarkerDim;
                default: return lit ? TailColor : TailDim;
            }
        }

        private static void Add(MarkerSegment[] segments, ref int n, Vector3 from, Vector3 to, uint color)
        {
            if (n >= segments.Length) return;
            segments[n++] = new MarkerSegment { From = from, To = to, Color = color };
        }

        /// <summary>
        /// 線分をビューポートの画素の座標にします。カメラの前 (前方の距離が near より先) に無い部分と、ビューポートの外の部分は切ります。
        /// 描く部分が残らなければ偽です。projection はカメラの座標からクリップの座標への行列 (行ベクトル規約)、forward はカメラの前方の Z の符号です。確保しません。
        /// </summary>
        public static bool Project(in MarkerSegment segment, in Matrix4x4 projection, float forward, float near,
            float x, float y, float width, float height, out Vector2 a, out Vector2 b)
        {
            a = default(Vector2);
            b = default(Vector2);
            if (width <= 0 || height <= 0) return false;
            Vector3 p = segment.From, q = segment.To;
            float limit = Math.Max(near, 1e-3f) * 1.001f;
            float dp = p.Z * forward, dq = q.Z * forward;
            if (dp < limit && dq < limit) return false;
            if (dp < limit) p += (q - p) * ((limit - dp) / (dq - dp));
            else if (dq < limit) q += (p - q) * ((limit - dq) / (dp - dq));

            Vector2 s = ToScreen(p, projection, x, y, width, height);
            Vector2 t = ToScreen(q, projection, x, y, width, height);
            return Clip(ref s, ref t, x, y, x + width, y + height, out a, out b);
        }

        private static Vector2 ToScreen(Vector3 point, in Matrix4x4 m, float x, float y, float width, float height)
        {
            Vector4 c = Vector4.Transform(new Vector4(point, 1), m);
            float w = Math.Abs(c.W) < 1e-6f ? 1e-6f : c.W;
            return new Vector2(x + (c.X / w + 1) * 0.5f * width, y + (1 - c.Y / w) * 0.5f * height);
        }

        /// <summary>線分を長方形で切ります (Liang–Barsky)。</summary>
        private static bool Clip(ref Vector2 s, ref Vector2 t, float left, float top, float right, float bottom, out Vector2 a, out Vector2 b)
        {
            a = s;
            b = t;
            float t0 = 0, t1 = 1;
            float dx = t.X - s.X, dy = t.Y - s.Y;
            if (!Edge(-dx, s.X - left, ref t0, ref t1) || !Edge(dx, right - s.X, ref t0, ref t1)
                || !Edge(-dy, s.Y - top, ref t0, ref t1) || !Edge(dy, bottom - s.Y, ref t0, ref t1)) return false;
            a = new Vector2(s.X + dx * t0, s.Y + dy * t0);
            b = new Vector2(s.X + dx * t1, s.Y + dy * t1);
            return true;
        }

        private static bool Edge(float p, float q, ref float t0, ref float t1)
        {
            if (Math.Abs(p) < 1e-9f) return q >= 0;
            float r = q / p;
            if (p < 0)
            {
                if (r > t1) return false;
                if (r > t0) t0 = r;
            }
            else
            {
                if (r < t0) return false;
                if (r < t1) t1 = r;
            }
            return true;
        }
    }
}
