using System;
using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>影マップのアトラスの中の、画素で数えた長方形です。右と下の端は含みません。</summary>
    public readonly struct PixelRect : IEquatable<PixelRect>
    {
        public PixelRect(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public int Left { get; }
        public int Top { get; }
        public int Right { get; }
        public int Bottom { get; }

        public int Width => Right - Left;
        public int Height => Bottom - Top;

        /// <summary>画素を 1 つも含まないかどうかです。</summary>
        public bool IsEmpty => Right <= Left || Bottom <= Top;

        /// <summary>画素の数です。</summary>
        public long Area => IsEmpty ? 0 : (long)Width * Height;

        /// <summary>2 つを囲む、いちばん小さい長方形です。空の側は無視します。</summary>
        public static PixelRect Union(PixelRect a, PixelRect b)
        {
            if (a.IsEmpty) return b;
            if (b.IsEmpty) return a;
            return new PixelRect(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));
        }

        /// <summary>この長方形が other をすべて含むかどうかです。other が空なら真です。</summary>
        public bool Contains(PixelRect other)
            => other.IsEmpty || !IsEmpty && Left <= other.Left && Top <= other.Top && Right >= other.Right && Bottom >= other.Bottom;

        public bool Equals(PixelRect other) => Left == other.Left && Top == other.Top && Right == other.Right && Bottom == other.Bottom;

        public override bool Equals(object obj) => obj is PixelRect other && Equals(other);

        public override int GetHashCode() => ((Left * 397 ^ Top) * 397 ^ Right) * 397 ^ Bottom;

        public override string ToString() => $"[{Left}, {Top}) - [{Right}, {Bottom})";
    }

    /// <summary>
    /// 取っておいた影 (動かない物だけの影マップ) を、毎フレーム写し直す範囲の計算です。
    /// 影マップに描き足した動く物 (他の列車・信号・自分の列車) の範囲だけを、次のフレームで写し戻せば、1 枚まるごと写すのと同じ結果になります。
    /// </summary>
    public static class DirtyRects
    {
        /// <summary>
        /// 光源のクリップ空間 (x, y は −1..1) の範囲を、1 枚のカスケードの画素の長方形にします。
        /// 端の画素まで含むよう外側へ丸め、pad 画素ずつ広げてから、その 1 枚の中に収めます。1 枚にかからなければ空です。
        /// </summary>
        /// <param name="tileLeft">その 1 枚の、アトラスの中での左端 [px] です。</param>
        /// <param name="tileTop">その 1 枚の、アトラスの中での上端 [px] です。</param>
        /// <param name="tileSize">1 枚の解像度 [px] です。</param>
        /// <param name="pad">外側へ広げる画素の数です。</param>
        public static PixelRect FromClip(float minX, float minY, float maxX, float maxY, int tileLeft, int tileTop, int tileSize, int pad)
        {
            if (tileSize <= 0 || float.IsNaN(minX) || float.IsNaN(minY) || float.IsNaN(maxX) || float.IsNaN(maxY)) return default;
            if (maxX < minX || maxY < minY) return default;

            // クリップ空間の x は右へ、y は上へ増えます。画素は左上から数えます (ShadowMath.ClipToAtlas と同じ向き)。
            double half = tileSize * 0.5;
            double left = Math.Floor((minX + 1.0) * half) - pad;
            double right = Math.Ceiling((maxX + 1.0) * half) + pad;
            double top = Math.Floor((1.0 - maxY) * half) - pad;
            double bottom = Math.Ceiling((1.0 - minY) * half) + pad;

            int l = (int)Math.Max(0, Math.Min(tileSize, left));
            int r = (int)Math.Max(0, Math.Min(tileSize, right));
            int t = (int)Math.Max(0, Math.Min(tileSize, top));
            int b = (int)Math.Max(0, Math.Min(tileSize, bottom));
            if (r <= l || b <= t) return default;
            return new PixelRect(tileLeft + l, tileTop + t, tileLeft + r, tileTop + b);
        }

        /// <summary>1 枚のカスケードの全体です。</summary>
        public static PixelRect Tile(int tileLeft, int tileTop, int tileSize) => new PixelRect(tileLeft, tileTop, tileLeft + tileSize, tileTop + tileSize);

        /// <summary>
        /// カメラ空間の球を、光源のクリップ空間 (行ベクトル規約の cameraToClip) へ移したときの x と y の範囲です。
        /// 正射影なので、各軸の広がりは半径 × その軸の係数の長さです。
        /// </summary>
        public static void SphereToClip(BoundingSphere sphere, Matrix4x4 cameraToClip, out float minX, out float minY, out float maxX, out float maxY)
        {
            Vector3 c = Vector3.Transform(sphere.Center, cameraToClip);
            float rx = sphere.Radius * (float)Math.Sqrt(cameraToClip.M11 * cameraToClip.M11 + cameraToClip.M21 * cameraToClip.M21 + cameraToClip.M31 * cameraToClip.M31);
            float ry = sphere.Radius * (float)Math.Sqrt(cameraToClip.M12 * cameraToClip.M12 + cameraToClip.M22 * cameraToClip.M22 + cameraToClip.M32 * cameraToClip.M32);
            minX = c.X - rx;
            maxX = c.X + rx;
            minY = c.Y - ry;
            maxY = c.Y + ry;
        }

        /// <summary>カメラ空間の点 (最初の count 個) を光源のクリップ空間へ移したときの、x と y の範囲です。点が無ければ偽です。</summary>
        public static bool PointsToClip(Vector3[] points, int count, Matrix4x4 cameraToClip, out float minX, out float minY, out float maxX, out float maxY)
        {
            minX = minY = float.PositiveInfinity;
            maxX = maxY = float.NegativeInfinity;
            if (points is null) return false;
            count = Math.Min(count, points.Length);
            for (int i = 0; i < count; i++)
            {
                Vector3 p = Vector3.Transform(points[i], cameraToClip);
                minX = Math.Min(minX, p.X);
                maxX = Math.Max(maxX, p.X);
                minY = Math.Min(minY, p.Y);
                maxY = Math.Max(maxY, p.Y);
            }
            return count > 0;
        }
    }

    /// <summary>
    /// 1 枚のカスケードに、1 フレームで動く物を描いた範囲 (長方形) の一覧です。最大 <see cref="Capacity"/> 個までで、
    /// それを超えたら「あふれた」とし、次の写し戻しは 1 枚まるごとにします。配列は作ったときに 1 回だけ確保します。
    /// </summary>
    public sealed class DirtyRectList
    {
        /// <summary>覚えておく長方形の数の上限です。</summary>
        public const int Capacity = 32;

        private readonly PixelRect[] Items = new PixelRect[Capacity];

        public int Count { get; private set; }

        /// <summary>上限を超えて覚えきれなかったかどうかです。真なら、写し戻しは 1 枚まるごとにします。</summary>
        public bool Overflowed { get; private set; }

        public PixelRect this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                return Items[index];
            }
        }

        public void Clear()
        {
            Count = 0;
            Overflowed = false;
        }

        /// <summary>長方形を足します。空なら足しません。すでにある長方形に含まれるなら足さず、新しい長方形が含むものはまとめます。</summary>
        public void Add(PixelRect rect)
        {
            if (rect.IsEmpty || Overflowed) return;
            for (int i = 0; i < Count; i++)
            {
                if (Items[i].Contains(rect)) return;
                if (rect.Contains(Items[i]))
                {
                    // 含まれていた物を、最後の物で埋めて詰めます。
                    Items[i] = Items[Count - 1];
                    Count--;
                    i--;
                }
            }
            if (Count >= Capacity)
            {
                Overflowed = true;
                return;
            }
            Items[Count++] = rect;
        }

        /// <summary>別のフレームの一覧を足して、2 つの和にします。どちらかがあふれていれば、あふれたことになります。</summary>
        public void AddRange(DirtyRectList other)
        {
            if (other is null) return;
            if (other.Overflowed) Overflowed = true;
            for (int i = 0; i < other.Count && !Overflowed; i++) Add(other.Items[i]);
        }

        /// <summary>
        /// 重なる長方形を、囲む 1 つにまとめます。まとめても写す画素がほとんど増えない (2 つの面積の和を超えない) ときだけまとめます。
        /// 写し戻しの呼び出しの数を減らすためです。どの画素も、まとめる前と同じかそれより広い範囲に入ったままです。
        /// </summary>
        public void Coalesce()
        {
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int i = 0; i < Count && !merged; i++)
                {
                    for (int j = i + 1; j < Count; j++)
                    {
                        PixelRect union = PixelRect.Union(Items[i], Items[j]);
                        if (union.Area > Items[i].Area + Items[j].Area) continue;
                        Items[i] = union;
                        Items[j] = Items[Count - 1];
                        Count--;
                        merged = true;
                        break;
                    }
                }
            }
        }

        /// <summary>画素 (x, y) がどれかの長方形に入っているかどうかです。あふれていれば、どの画素も入っているとみなします。</summary>
        public bool Covers(int x, int y)
        {
            if (Overflowed) return true;
            for (int i = 0; i < Count; i++)
            {
                PixelRect r = Items[i];
                if (x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom) return true;
            }
            return false;
        }

    }

    /// <summary>
    /// 1 フレームに描いた物を、値の並びとして覚えます。次のフレームの並びと 1 つ残らず同じなら、描いた結果も同じです。
    /// 数は 64 ビットに入れ、参照 (テクスチャなど) は同じ物かどうかで比べます。配列は足りなくなったときだけ広げます。
    /// </summary>
    public sealed class FrameSignature
    {
        private long[] Values;
        private object[] References;

        /// <summary>初めに用意する数を指定して作ります。足りなくなったら倍に広げます。</summary>
        public FrameSignature(int values = 64, int references = 16)
        {
            Values = new long[Math.Max(1, values)];
            References = new object[Math.Max(1, references)];
        }

        public int ValueCount { get; private set; }
        public int ReferenceCount { get; private set; }

        public void Clear()
        {
            ValueCount = 0;
            for (int i = 0; i < ReferenceCount; i++) References[i] = null;
            ReferenceCount = 0;
        }

        public void Add(long value)
        {
            if (ValueCount >= Values.Length) Array.Resize(ref Values, Values.Length * 2);
            Values[ValueCount++] = value;
        }

        /// <summary>浮動小数点数は、ビットの並びのまま覚えます (−0 と 0、NaN どうしも区別します)。</summary>
        public void Add(float value) => Add(FloatBits(value));

        public void Add(Matrix4x4 m)
        {
            Add(m.M11); Add(m.M12); Add(m.M13); Add(m.M14);
            Add(m.M21); Add(m.M22); Add(m.M23); Add(m.M24);
            Add(m.M31); Add(m.M32); Add(m.M33); Add(m.M34);
            Add(m.M41); Add(m.M42); Add(m.M43); Add(m.M44);
        }

        public void Add(Vector3 v)
        {
            Add(v.X);
            Add(v.Y);
            Add(v.Z);
        }

        public void AddReference(object value)
        {
            if (ReferenceCount >= References.Length) Array.Resize(ref References, References.Length * 2);
            References[ReferenceCount++] = value;
        }

        /// <summary>other と、値も参照も並びまで同じかどうかです。</summary>
        public bool SameAs(FrameSignature other)
        {
            if (other is null || other.ValueCount != ValueCount || other.ReferenceCount != ReferenceCount) return false;
            for (int i = 0; i < ValueCount; i++) if (Values[i] != other.Values[i]) return false;
            for (int i = 0; i < ReferenceCount; i++) if (!ReferenceEquals(References[i], other.References[i])) return false;
            return true;
        }

        /// <summary>浮動小数点数のビットの並びです。BitConverter.GetBytes のように配列を作りません。</summary>
        private static long FloatBits(float value) => new Bits { Float = value }.Int;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        private struct Bits
        {
            [System.Runtime.InteropServices.FieldOffset(0)] public int Int;
            [System.Runtime.InteropServices.FieldOffset(0)] public float Float;
        }
    }
}
