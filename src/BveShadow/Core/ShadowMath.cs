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
            : this(xScale, yScale, near, far, forward, 0, 0)
        {
        }

        /// <param name="shiftX">投影の中心のずれ (行列の M31 × forward) です。0 なら左右対称です。</param>
        /// <param name="shiftY">同じく上下のずれ (M32 × forward) です。</param>
        public CameraProjection(float xScale, float yScale, float near, float far, float forward, float shiftX, float shiftY)
        {
            XScale = xScale;
            YScale = yScale;
            Near = near;
            Far = far;
            Forward = forward;
            ShiftX = shiftX;
            ShiftY = shiftY;
        }

        public float XScale { get; }
        public float YScale { get; }
        public float Near { get; }
        public float Far { get; }

        /// <summary>
        /// 投影の中心のずれです (画面の中心が視線からずれた投影)。前方距離 d の点は、x_clip = x × XScale + d × ShiftX、w = d で画面に移ります。
        /// BVE の運転台の視点は上下 (と少し左右) にずれた投影を使うので、視野の判定はこのずれを入れて行います。
        /// </summary>
        public float ShiftX { get; }
        public float ShiftY { get; }

        /// <summary>カメラ空間で前方を指す Z の符号です。左手系なら +1、右手系なら -1 です。</summary>
        public float Forward { get; }

        public static bool TryFrom(Matrix4x4 p, out CameraProjection result)
        {
            result = default;

            float forward = p.M34;
            if (!IsFinite(p.M11) || !IsFinite(p.M22) || !IsFinite(p.M33)
                || !IsFinite(p.M34) || !IsFinite(p.M43) || !IsFinite(p.M44)) return false;
            if (Math.Abs(Math.Abs(forward) - 1) > 1e-3f || Math.Abs(p.M44) > 1e-3f) return false;
            if (p.M11 <= 0 || p.M22 <= 0) return false;

            // z_clip = z * M33 + M43、w = z * M34。z_ndc = 0 が手前、1 が奥です。
            float near = -p.M43 / p.M33 * forward;
            float far = p.M43 / (p.M34 - p.M33) * forward;
            if (!(near > 0) || !(far > near) || !IsFinite(near) || !IsFinite(far)) return false;

            // 中心のずれは、前方距離 d = z × forward で表すと M31 × forward になります (z × M31 = d × forward × M31)。
            float shiftX = IsFinite(p.M31) ? p.M31 * forward : 0;
            float shiftY = IsFinite(p.M32) ? p.M32 * forward : 0;
            result = new CameraProjection(p.M11, p.M22, near, far, forward, shiftX, shiftY);
            return true;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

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

        public BoundingSphere Transform(in Matrix4x4 m)
        {
            Vector3 center = Vector3.Transform(Center, m);
            var x = new Vector3(m.M11, m.M12, m.M13);
            var y = new Vector3(m.M21, m.M22, m.M23);
            var z = new Vector3(m.M31, m.M32, m.M33);
            float xy = Math.Abs(Vector3.Dot(x, y));
            float xz = Math.Abs(Vector3.Dot(x, z));
            float yz = Math.Abs(Vector3.Dot(y, z));

            // A A^T の最大固有値を行の絶対値の和で上から押さえます。
            // 軸が直交する拡大・回転では最大倍率と一致し、せん断があっても球が縮みません。
            float scaleSquared = Math.Max(Vector3.Dot(x, x) + xy + xz,
                Math.Max(Vector3.Dot(y, y) + xy + yz, Vector3.Dot(z, z) + xz + yz));
            return new BoundingSphere(center, Radius * (float)Math.Sqrt(scaleSquared));
        }
    }

    /// <summary>1 つのカスケード (距離帯) の影マップを作るための行列です。</summary>
    /// <summary>
    /// 地面に固定した座標系の原点を、数 km ごとに今の場所へ移した分の合計です (倍精度)。移す前の座標 = 移したあとの座標 + この値です。
    /// 影マップのテクセルの格子を、原点を移す前と同じ所でそろえるのに使います (<see cref="ShadowMath.FitCascade(BoundingSphere, Vector3, Matrix4x4, Matrix4x4, int, float, int, StableOrigin)"/>)。
    /// </summary>
    public readonly struct StableOrigin
    {
        public StableOrigin(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }
        public double Y { get; }
        public double Z { get; }

        public bool IsZero => X == 0 && Y == 0 && Z == 0;

        /// <summary>shift だけ原点を移したあとの合計です。</summary>
        public StableOrigin Add(Vector3 shift) => new StableOrigin(X + shift.X, Y + shift.Y, Z + shift.Z);

        /// <summary>光源空間 (lightRotation で回した座標) の x と y です。</summary>
        public void ToLight(Matrix4x4 lightRotation, out double x, out double y)
        {
            x = X * lightRotation.M11 + Y * lightRotation.M21 + Z * lightRotation.M31;
            y = X * lightRotation.M12 + Y * lightRotation.M22 + Z * lightRotation.M32;
        }
    }

    public readonly struct CascadeFit
    {
        public CascadeFit(Matrix4x4 cameraToClip, float halfExtent, float depthRange)
            : this(cameraToClip, Matrix4x4.Identity, halfExtent, depthRange)
        {
        }

        public CascadeFit(Matrix4x4 cameraToClip, Matrix4x4 stableToClip, float halfExtent, float depthRange)
        {
            CameraToClip = cameraToClip;
            StableToClip = stableToClip;
            HalfExtent = halfExtent;
            DepthRange = depthRange;
        }

        /// <summary>
        /// 地面に固定した座標系から光源のクリップ空間への変換です。カメラが動いても変わらないので、
        /// 描いた影マップを次のフレームでも使い回せます (Rebase)。
        /// </summary>
        public Matrix4x4 StableToClip { get; }

        /// <summary>同じ影マップを、いまのカメラから見た変換に直します。</summary>
        public CascadeFit Rebase(Matrix4x4 stableFromCamera)
            => new CascadeFit(stableFromCamera * StableToClip, StableToClip, HalfExtent, DepthRange);

        /// <summary>
        /// 地面に固定した座標系の原点を shift だけ移した (移す前の座標 = 移したあとの座標 + shift) あとでも、同じ影マップを同じ地点に使えるよう、
        /// 地面に固定した座標系からの変換を移したあとの座標系の物に直します (StableToClip' = 平行移動 (shift) × StableToClip)。
        /// カメラからの変換は、次に Rebase するまで今のままです。
        /// </summary>
        public CascadeFit Reorigin(Vector3 shift)
            => new CascadeFit(CameraToClip, Matrix4x4.CreateTranslation(shift) * StableToClip, HalfExtent, DepthRange);

        /// <summary>カメラ空間から光源のクリップ空間 (x, y は -1..1、z は 0..1) への変換です。</summary>
        public Matrix4x4 CameraToClip { get; }

        /// <summary>影マップ 1 枚が覆う範囲の半幅 [m] です。</summary>
        public float HalfExtent { get; }

        /// <summary>影マップの深度 0..1 が表す長さ [m] です。</summary>
        public float DepthRange { get; }

        public float TexelSize(int resolution) => HalfExtent * 2 / resolution;
    }

    /// <summary>
    /// <see cref="ShadowMath.IntersectsCascade"/> と同じ判定を、1 枚のカスケードについて何千件も続けて調べるために、
    /// カスケードの値 (変換の 3 列と半幅・深さ) を先に取り出しておく物です。計算の式と順は IntersectsCascade と同じなので、結果も同じです。
    /// IntersectsCascade は呼ぶたびに 64 バイトの行列を写すので、影マップの描き直しで記録を全部見るときはこちらを使います。
    /// </summary>
    public readonly struct CascadeCull
    {
        private readonly float M11, M12, M13, M21, M22, M23, M31, M32, M33, M41, M42, M43;
        private readonly float HalfExtent, DepthRange;

        public CascadeCull(in CascadeFit fit)
        {
            Matrix4x4 m = fit.CameraToClip;
            M11 = m.M11; M12 = m.M12; M13 = m.M13;
            M21 = m.M21; M22 = m.M22; M23 = m.M23;
            M31 = m.M31; M32 = m.M32; M33 = m.M33;
            M41 = m.M41; M42 = m.M42; M43 = m.M43;
            HalfExtent = fit.HalfExtent;
            DepthRange = fit.DepthRange;
        }

        /// <summary>光源のクリップ空間で、球がカスケードの範囲にかかるかを返します (IntersectsCascade と同じです)。</summary>
        public bool Intersects(in BoundingSphere cameraSphere)
        {
            // Vector3.Transform と同じ式と順です。
            Vector3 p = cameraSphere.Center;
            float x = p.X * M11 + p.Y * M21 + p.Z * M31 + M41;
            float y = p.X * M12 + p.Y * M22 + p.Z * M32 + M42;
            float z = p.X * M13 + p.Y * M23 + p.Z * M33 + M43;
            float rxy = cameraSphere.Radius / HalfExtent;
            float rz = cameraSphere.Radius / DepthRange;

            return Math.Abs(x) <= 1 + rxy
                && Math.Abs(y) <= 1 + rxy
                && z >= -rz
                && z <= 1 + rz;
        }
    }

    /// <summary>
    /// <see cref="ShadowMath.IntersectsView(BoundingSphere, CameraProjection, float)"/> と同じ判定を、同じカメラで何千件も続けて調べるために、
    /// 画角から決まる値 (平方根) を先に求めておく物です。フレームの初めに 1 度作ります。式と順は IntersectsView と同じなので、結果も同じです。
    /// </summary>
    public readonly struct ViewCull
    {
        private readonly float XScale, YScale, Near, Forward, ShiftX, ShiftY;

        /// <summary>視野の左右と上下の面までの距離を求めるときに割る値 (√(XScale² + 1)、√(YScale² + 1)) です。</summary>
        private readonly float XNorm, YNorm;

        /// <summary>中心がずれた投影で、右 (上) と左 (下) の面までの距離を求めるときに割る値 (√(XScale² + (1 ∓ ShiftX)²) など) です。</summary>
        private readonly float RightNorm, LeftNorm, TopNorm, BottomNorm;

        public ViewCull(CameraProjection projection)
        {
            XScale = projection.XScale;
            YScale = projection.YScale;
            Near = projection.Near;
            Forward = projection.Forward;
            ShiftX = projection.ShiftX;
            ShiftY = projection.ShiftY;
            XNorm = (float)Math.Sqrt(XScale * XScale + 1);
            YNorm = (float)Math.Sqrt(YScale * YScale + 1);
            RightNorm = ShadowMath.PlaneNorm(XScale, ShiftX - 1);
            LeftNorm = ShadowMath.PlaneNorm(XScale, ShiftX + 1);
            TopNorm = ShadowMath.PlaneNorm(YScale, ShiftY - 1);
            BottomNorm = ShadowMath.PlaneNorm(YScale, ShiftY + 1);
        }

        /// <summary>球がカメラの視野内かつ指定距離以内にあるかを返します (IntersectsView と同じです)。</summary>
        public bool Intersects(in BoundingSphere cameraSphere, float maxDistance)
        {
            Vector3 c = cameraSphere.Center;
            float r = cameraSphere.Radius;
            float depth = c.Z * Forward;

            if (depth + r < Near) return false;
            if (depth - r > maxDistance) return false;
            if (ShiftX == 0)
            {
                if ((Math.Abs(c.X) * XScale - depth) / XNorm > r) return false;
            }
            else
            {
                if ((c.X * XScale + depth * (ShiftX - 1)) / RightNorm > r) return false;
                if ((-c.X * XScale - depth * (ShiftX + 1)) / LeftNorm > r) return false;
            }
            if (ShiftY == 0)
            {
                if ((Math.Abs(c.Y) * YScale - depth) / YNorm > r) return false;
            }
            else
            {
                if ((c.Y * YScale + depth * (ShiftY - 1)) / TopNorm > r) return false;
                if ((-c.Y * YScale - depth * (ShiftY + 1)) / BottomNorm > r) return false;
            }
            return true;
        }
    }

    public static class ShadowMath
    {
        /// <summary>
        /// 取り置きの影マップを描き直すときに、範囲の中心をカメラの進む向きへずらす上限です。進む向きに測った範囲の余りに対する割合です。
        /// 余りを使い切らずに残すので、テクセルにそろえて中心が動いても、いま要る球は余白を残して収まります。
        /// </summary>
        public const float MaxFitLead = 0.8f;

        /// <summary>
        /// 取り置きの影マップを描き直すときに、範囲の中心をずらす量 (地面に固定した座標系) を返します。
        /// いま要る球 (半径 sliceRadius) を、描く範囲 (半径 fitRadius) の中で進む向きの後ろ寄りに置き、カメラが進んでも長く覆えるようにします。
        /// 影マップの範囲は光源から見た箱なので、いま要る球が動ける余りは、光源の空間の各軸に fitRadius − sliceRadius です。
        /// 進む向きに測ると、斜めに進むほど長くなります (余り ÷ 進む向きの軸の成分のいちばん大きいもの)。
        /// ずらす長さは、1 フレームに進む量 × lookAheadFrames と、その余りの <see cref="MaxFitLead"/> 倍の小さいほうです。
        /// 止まっている (速さ 0) ときは 0 を返し、いままでと同じ範囲になります。
        /// </summary>
        /// <param name="velocityStable">いま要る球の中心が 1 フレームに動く量 (地面に固定した座標系) [m] です。</param>
        /// <param name="lightRotation">地面に固定した座標系から光源の空間への回転です (FitCascade と同じ物)。</param>
        public static Vector3 FitLead(Vector3 velocityStable, Matrix4x4 lightRotation, float sliceRadius, float fitRadius, float lookAheadFrames)
        {
            float slack = fitRadius - sliceRadius;
            if (!(slack > 0) || !IsFinite(slack) || !(lookAheadFrames > 0)) return Vector3.Zero;
            float speed = velocityStable.Length();
            if (!(speed > 0) || !IsFinite(speed)) return Vector3.Zero;

            // 進む向きの、光源の空間でいちばん大きい軸の成分 (1/√3〜1) です。
            Vector3 u = Vector3.TransformNormal(velocityStable, lightRotation) / speed;
            float axis = Math.Max(Math.Abs(u.X), Math.Max(Math.Abs(u.Y), Math.Abs(u.Z)));
            if (!(axis > 0.5f)) axis = 1;
            float room = slack / axis;
            float length = Math.Min(speed * lookAheadFrames, room * MaxFitLead);
            return velocityStable * (length / speed);
        }

        /// <summary>
        /// 影マップが球を覆っている余り [m] を返します。<see cref="CoversSphere"/> の 4 つの条件 (左右、上下、光源の側、奥) のうち、
        /// いちばん余っていない物の長さです。負なら覆っていません (0 以上なら、丸めの差を除いて CoversSphere が真です)。
        /// 球の中心が d [m] 動くと、余りは d より多くは減りません。カメラが進んで何フレームで覆わなくなるかを見積もるのに使います。
        /// </summary>
        /// <param name="centerStable">球の中心 (地面に固定した座標系) です。</param>
        public static float CoverSlack(in CascadeFit cascade, Vector3 centerStable, float radius, int resolution, int marginTexels, float casterBackDistance = 0)
        {
            Vector3 c = Vector3.Transform(centerStable, cascade.StableToClip);
            float margin = 2f * marginTexels / resolution;
            float rxy = radius / cascade.HalfExtent;
            float rz = radius / cascade.DepthRange;
            float x = (1 - margin - rxy - Math.Abs(c.X)) * cascade.HalfExtent;
            float y = (1 - margin - rxy - Math.Abs(c.Y)) * cascade.HalfExtent;
            float near = (c.Z - rz - casterBackDistance / cascade.DepthRange * 0.999f) * cascade.DepthRange;
            float far = (1 - c.Z - rz) * cascade.DepthRange;
            return Math.Min(Math.Min(x, y), Math.Min(near, far));
        }

        /// <summary>
        /// 球の中心が 1 フレームに velocityStable ずつ動くとき、frames フレーム後も影マップが球を覆っているかを返します (<see cref="CoverSlack"/> が 0 以上)。
        /// </summary>
        public static bool CoversAhead(in CascadeFit cascade, Vector3 centerStable, Vector3 velocityStable, int frames, float radius, int resolution, int marginTexels, float casterBackDistance = 0)
            => CoverSlack(in cascade, centerStable + velocityStable * frames, radius, resolution, marginTexels, casterBackDistance) >= 0;

        /// <summary>
        /// カメラ空間で [near, far] の距離帯を囲む球を返します。
        /// 半径は画角と距離だけで決まるので、カメラが回転しても影マップの解像度が変わりません。
        /// </summary>
        public static BoundingSphere SliceBoundingSphere(CameraProjection projection, float near, float far)
        {
            if (!(near >= 0) || !IsFinite(near)) throw new ArgumentOutOfRangeException(nameof(near));
            if (!(far > near) || !IsFinite(far)) throw new ArgumentOutOfRangeException(nameof(far));
            if (!(projection.XScale > 0) || !IsFinite(projection.XScale)
                || !(projection.YScale > 0) || !IsFinite(projection.YScale))
                throw new ArgumentOutOfRangeException(nameof(projection));

            double xs = projection.XScale;
            double ys = projection.YScale;
            double kSquared = 1 / (xs * xs) + 1 / (ys * ys);

            // 視線上の中心 c で、手前の角と奥の角までの距離が等しくなる位置を求めます。
            // (far^2 - near^2) を展開し、薄い距離帯での桁落ちと中間値のオーバーフローを避けます。
            double c = (far + (double)near) * (1 + kSquared) * 0.5;
            c = Math.Max(near, Math.Min(far, c));
            float centerDepth = (float)c;

            // 実際に保持する単精度の中心から測り、中心の丸めによるはみ出しも防ぎます。
            double toNear = Math.Sqrt((centerDepth - (double)near) * (centerDepth - (double)near) + near * (double)near * kSquared);
            double toFar = Math.Sqrt((far - (double)centerDepth) * (far - (double)centerDepth) + far * (double)far * kSquared);

            return new BoundingSphere(new Vector3(0, 0, centerDepth * projection.Forward), (float)Math.Max(toNear, toFar));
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
        /// <param name="filterTexels">
        /// 影を引くときにタップを広げる半径 [テクセル] です。そのぶん余白を取ります。
        /// 余白が足りないと、球の縁がタイルの外へはみ出して偽の影が出ます。
        /// 0 は、ぼかさずに 1 点だけ引く場合です。
        /// </param>
        public static CascadeFit FitCascade(BoundingSphere cameraSphere, Matrix4x4 stableFromCamera, Matrix4x4 lightRotation, int resolution, float casterBackDistance, int filterTexels = 1)
            => FitCascade(cameraSphere, Vector3.Zero, stableFromCamera, lightRotation, resolution, casterBackDistance, filterTexels);

        /// <summary>
        /// <see cref="FitCascade(BoundingSphere, Matrix4x4, Matrix4x4, int, float, int)"/> と同じですが、球の中心を地面に固定した座標系で leadStable だけずらして収めます
        /// (<see cref="FitLead"/>)。半幅とテクセルの格子はずらしても変わりません。leadStable が 0 なら、ずらさない物と同じ結果です。
        /// </summary>
        public static CascadeFit FitCascade(BoundingSphere cameraSphere, Vector3 leadStable, Matrix4x4 stableFromCamera, Matrix4x4 lightRotation, int resolution, float casterBackDistance, int filterTexels = 1)
            => FitCascade(cameraSphere, leadStable, stableFromCamera, lightRotation, resolution, casterBackDistance, filterTexels, default);

        /// <summary>
        /// <see cref="FitCascade(BoundingSphere, Vector3, Matrix4x4, Matrix4x4, int, float, int)"/> と同じですが、テクセルの格子を、地面に固定した座標系の
        /// 原点を移した分 (origin) を足した位置でそろえます。原点を移しても (<see cref="StableOrigin"/>)、同じ地点は同じテクセルの格子に乗るので、
        /// 移す前に描いた影マップと、移したあとで描き直した影マップの格子が変わりません。origin が 0 なら、足さない物と同じ結果です。
        /// </summary>
        public static CascadeFit FitCascade(BoundingSphere cameraSphere, Vector3 leadStable, Matrix4x4 stableFromCamera, Matrix4x4 lightRotation, int resolution, float casterBackDistance, int filterTexels, StableOrigin origin)
        {
            if (resolution <= 2) throw new ArgumentOutOfRangeException(nameof(resolution));
            if (filterTexels < 0) throw new ArgumentOutOfRangeException(nameof(filterTexels));
            if (!(cameraSphere.Radius > 0) || !IsFinite(cameraSphere.Radius)) throw new ArgumentOutOfRangeException(nameof(cameraSphere));
            if (!(casterBackDistance >= 0) || !IsFinite(casterBackDistance)) throw new ArgumentOutOfRangeException(nameof(casterBackDistance));

            // 中心を切り捨てでそろえると、元の位置から最大 1 テクセルずれます。
            // 丸めた後も球全体が収まるよう、そのずれを先に含めます。
            float halfExtent = (float)(Math.Ceiling(cameraSphere.Radius * (double)resolution / (resolution - 2 * (filterTexels + 1)) * 16) / 16);
            float texel = halfExtent * 2 / resolution;

            Vector3 centerStable = Vector3.Transform(cameraSphere.Center, stableFromCamera) + leadStable;
            Vector3 centerLight = Vector3.Transform(centerStable, lightRotation);

            // 1 テクセル単位でそろえます。影を引くタップも 1 テクセル間隔なので、
            // カスケードが動いても同じ地点は同じタップを引きます。
            float cx, cy;
            if (origin.IsZero)
            {
                cx = (float)Math.Floor(centerLight.X / texel) * texel;
                cy = (float)Math.Floor(centerLight.Y / texel) * texel;
            }
            else
            {
                // 原点を移した分を光源空間へ回し、倍精度のまま足してからそろえ、また引きます。
                origin.ToLight(lightRotation, out double ox, out double oy);
                cx = (float)(Math.Floor((centerLight.X + ox) / texel) * texel - ox);
                cy = (float)(Math.Floor((centerLight.Y + oy) / texel) * texel - oy);
            }
            float zNear = centerLight.Z - halfExtent - casterBackDistance;
            float depthRange = halfExtent * 2 + casterBackDistance;

            var ortho = new Matrix4x4(
                1 / halfExtent, 0, 0, 0,
                0, 1 / halfExtent, 0, 0,
                0, 0, 1 / depthRange, 0,
                -cx / halfExtent, -cy / halfExtent, -zNear / depthRange, 1);

            Matrix4x4 stableToClip = lightRotation * ortho;
            return new CascadeFit(stableFromCamera * stableToClip, stableToClip, halfExtent, depthRange);
        }

        /// <summary>
        /// 真上から見下ろす正射影 (地面に固定した座標系の −Y へ進む光) の範囲を作ります。上から見た覆いの地図 (SkyCover) に使います。
        /// 光源空間の x は安定空間の X、y は Z、深度は −Y の向きに測ります。深度 0 が高さ top、1 が top − depthRange です。
        /// 中心は 1 テクセル単位にそろえ、作り直したときに同じ物が同じテクセルに落ちるようにします。
        /// </summary>
        /// <param name="centerStable">地図の中心 (地面に固定した座標系) です。</param>
        /// <param name="halfExtent">地図が覆う範囲の半幅 [m] です。</param>
        /// <param name="top">深度 0 の高さ (安定空間の Y) です。これより上の物は、影の元のシェーダーが深度 0 で止めます。</param>
        /// <param name="depthRange">深度 0..1 が表す長さ [m] です。</param>
        /// <param name="resolution">地図の解像度 [px] です。</param>
        /// <param name="stableFromCamera">カメラ空間から、地面に固定した座標系への変換です。</param>
        public static CascadeFit FitTopDown(Vector3 centerStable, float halfExtent, float top, float depthRange, int resolution, Matrix4x4 stableFromCamera)
        {
            if (resolution <= 2) throw new ArgumentOutOfRangeException(nameof(resolution));
            if (!(halfExtent > 0) || !IsFinite(halfExtent)) throw new ArgumentOutOfRangeException(nameof(halfExtent));
            if (!(depthRange > 0) || !IsFinite(depthRange)) throw new ArgumentOutOfRangeException(nameof(depthRange));

            Matrix4x4 rotation = LightRotation(-Vector3.UnitY);
            Vector3 centerLight = Vector3.Transform(centerStable, rotation);
            float texel = halfExtent * 2 / resolution;
            float cx = (float)Math.Floor(centerLight.X / texel) * texel;
            float cy = (float)Math.Floor(centerLight.Y / texel) * texel;
            // 光源空間の深度は −Y なので、高さ top の面は z = −top です。
            float zNear = -top;

            var ortho = new Matrix4x4(
                1 / halfExtent, 0, 0, 0,
                0, 1 / halfExtent, 0, 0,
                0, 0, 1 / depthRange, 0,
                -cx / halfExtent, -cy / halfExtent, -zNear / depthRange, 1);

            Matrix4x4 stableToClip = rotation * ortho;
            return new CascadeFit(stableFromCamera * stableToClip, stableToClip, halfExtent, depthRange);
        }

        /// <summary>
        /// 影マップがカメラ空間の球を、ぼかしの余白 (marginTexels) を残して覆っているかを返します。
        /// 使い回している影マップを、カメラが動いた先でもまだ使えるかを確かめるのに使います。
        /// </summary>
        /// <param name="casterBackDistance">
        /// 距離帯より光源の側に残しておく長さ [m] です (FitCascade と同じ値)。カメラが光源の側へ進むと減るので、
        /// 足りなくなったら覆っていないとみなします。高い物の影の元が影マップから外れないようにするためです。
        /// </param>
        public static bool CoversSphere(CascadeFit cascade, BoundingSphere cameraSphere, int resolution, int marginTexels, float casterBackDistance = 0)
        {
            Vector3 c = Vector3.Transform(cameraSphere.Center, cascade.CameraToClip);
            float margin = 2f * marginTexels / resolution;
            float rxy = cameraSphere.Radius / cascade.HalfExtent;
            float rz = cameraSphere.Radius / cascade.DepthRange;
            return Math.Abs(c.X) + rxy <= 1 - margin
                && Math.Abs(c.Y) + rxy <= 1 - margin
                && c.Z - rz >= casterBackDistance / cascade.DepthRange * 0.999f
                && c.Z + rz <= 1;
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
        public static bool IntersectsCascade(in BoundingSphere cameraSphere, in CascadeFit cascade)
        {
            Vector3 c = Vector3.Transform(cameraSphere.Center, cascade.CameraToClip);
            float rxy = cameraSphere.Radius / cascade.HalfExtent;
            float rz = cameraSphere.Radius / cascade.DepthRange;

            return Math.Abs(c.X) <= 1 + rxy
                && Math.Abs(c.Y) <= 1 + rxy
                && c.Z >= -rz
                && c.Z <= 1 + rz;
        }

        /// <summary>球がカメラの視野内かつ指定距離以内にあるかを返します。フレームの初めに作った <see cref="ViewCull"/> で調べます (結果は同じです)。</summary>
        public static bool IntersectsView(in BoundingSphere cameraSphere, in ViewCull view, float maxDistance) => view.Intersects(in cameraSphere, maxDistance);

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
            // 中心がずれた投影 (BVE の運転台の視点) では、左右と上下の面を別々に見ます。ずれが 0 なら今までと同じ式です。
            float sx = projection.ShiftX;
            float sy = projection.ShiftY;
            if (sx == 0)
            {
                if ((Math.Abs(c.X) * xs - depth) / (float)Math.Sqrt(xs * xs + 1) > r) return false;
            }
            else
            {
                if ((c.X * xs + depth * (sx - 1)) / PlaneNorm(xs, sx - 1) > r) return false;
                if ((-c.X * xs - depth * (sx + 1)) / PlaneNorm(xs, sx + 1) > r) return false;
            }
            if (sy == 0)
            {
                if ((Math.Abs(c.Y) * ys - depth) / (float)Math.Sqrt(ys * ys + 1) > r) return false;
            }
            else
            {
                if ((c.Y * ys + depth * (sy - 1)) / PlaneNorm(ys, sy - 1) > r) return false;
                if ((-c.Y * ys - depth * (sy + 1)) / PlaneNorm(ys, sy + 1) > r) return false;
            }

            return true;
        }

        /// <summary>視野の横 (縦) の面 x × scale + d × tilt = 0 の法線の長さ √(scale² + tilt²) です。</summary>
        internal static float PlaneNorm(float scale, float tilt) => (float)Math.Sqrt(scale * scale + tilt * tilt);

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

        /// <summary>
        /// 光源へ向かう向きを、真上 (+Y) へ amount (0〜1) の割合で寄せます。
        /// 曇りの日は空全体が光るので、上を向いた面が明るく、物の真下に影ができます。それを、真上寄りの 1 つの光で表します。
        /// </summary>
        public static Vector3 TiltTowardZenith(Vector3 towardLight, float amount) => TiltTowardZenith(towardLight, amount, Vector3.UnitY, float.NegativeInfinity);

        /// <summary>
        /// 光源へ向かう向きを、up の向きへ寄せます。up はカメラ空間などで表した「真上」です。
        /// 光源の高さ (up から見た仰角) が minElevation [度] より低いとき (夜や夕暮れの、地平線の下の太陽) は寄せません。
        /// 地平線の下の光を持ち上げると、夜に影が出てしまうからです。そこから 3 度かけて、寄せる割合を戻します。
        /// </summary>
        public static Vector3 TiltTowardZenith(Vector3 towardLight, float amount, Vector3 up, float minElevation)
        {
            if (!(amount > 0) || towardLight.LengthSquared() < 1e-12f) return towardLight;
            Vector3 toward = Vector3.Normalize(towardLight);
            Vector3 zenith = up.LengthSquared() > 1e-12f ? Vector3.Normalize(up) : Vector3.UnitY;
            if (!float.IsNegativeInfinity(minElevation))
            {
                double elevation = Math.Asin(Math.Max(-1f, Math.Min(1f, Vector3.Dot(toward, zenith)))) * 180 / Math.PI;
                amount *= (float)Math.Max(0, Math.Min(1, (elevation - minElevation) / 3));
                if (!(amount > 0)) return towardLight;
            }
            Vector3 tilted = Vector3.Lerp(toward, zenith, Math.Min(amount, 1f));
            return tilted.LengthSquared() > 1e-8f ? Vector3.Normalize(tilted) : zenith;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

    /// <summary>季節と時刻から太陽の見かけの位置を求めます。</summary>
    internal static class SunPath
    {
        /// <summary>
        /// 指定した時刻の太陽の高さと方位を返します。緯度は −90〜90 度のどこでも使えます (真上の太陽や極でも NaN になりません)。
        /// </summary>
        /// <param name="hours">太陽の時刻 [時] です。0 時からの経過時間で、24 を超えても 0 より小さくても、同じ時刻として扱います。</param>
        /// <param name="declinationDegrees">季節による太陽の赤緯 [度] です。</param>
        /// <param name="latitudeDegrees">緯度 [度] です。南緯は負の数です。</param>
        /// <param name="elevationDegrees">地平線からの高さ [度] です。</param>
        /// <param name="azimuthDegrees">北から東回りに測った方位 [度] (0 以上 360 未満) です。</param>
        public static void Compute(double hours, double declinationDegrees, double latitudeDegrees,
            out double elevationDegrees, out double azimuthDegrees)
        {
            const double ToRadians = Math.PI / 180;

            double declination = declinationDegrees * ToRadians;
            double latitude = latitudeDegrees * ToRadians;

            // 正午を 0 とした時角です。地球は 1 時間に 15 度回ります。−180〜180 度に直すので、24.3 時は 0.3 時と同じ向きになります。
            double hourAngle = Wrap180((hours - 12) * 15) * ToRadians;

            double sinLatitude = Math.Sin(latitude);
            double cosLatitude = Math.Cos(latitude);
            double sinDeclination = Math.Sin(declination);
            double cosDeclination = Math.Cos(declination);
            double cosHour = Math.Cos(hourAngle);

            double sinElevation = sinLatitude * sinDeclination + cosLatitude * cosDeclination * cosHour;
            sinElevation = Math.Max(-1, Math.Min(1, sinElevation));
            elevationDegrees = Math.Asin(sinElevation) / ToRadians;

            // 太陽の向きを東の成分と北の成分に分けて、atan2 で方位にします。午前は東 (0〜180 度)、午後は西 (180〜360 度) です。
            // acos を使う式と違って、太陽が真上に来る所 (熱帯) や極でも割り算が無く、値が跳びません。
            double east = -cosDeclination * Math.Sin(hourAngle);
            double north = sinDeclination * cosLatitude - cosDeclination * sinLatitude * cosHour;
            double azimuth = Math.Atan2(east, north) / ToRadians;
            if (azimuth < 0) azimuth += 360;
            if (azimuth >= 360) azimuth -= 360;
            azimuthDegrees = azimuth;
        }

        /// <summary>
        /// 時計の時刻 (標準時) を太陽の時刻 [時] に直します。経度 1 度で 4 分ずれます。経度の差は −180〜180 度に直すので、
        /// 日付変更線をまたぐ所 (経度 −179.9 度で基準の経度 180 度など) でも 1 日ぶんずれません。
        /// </summary>
        /// <param name="clockHours">時計の時刻 [時] です。</param>
        /// <param name="longitudeDegrees">その場所の経度 [度] です。西経は負の数です。</param>
        /// <param name="meridianDegrees">標準時の基準の経度 [度] です (UTC との差 × 15)。</param>
        public static double SolarHours(double clockHours, double longitudeDegrees, double meridianDegrees)
            => clockHours + Wrap180(longitudeDegrees - meridianDegrees) / 15.0;

        /// <summary>角度 [度] を −180 以上 180 未満に直します。</summary>
        public static double Wrap180(double degrees)
        {
            if (degrees >= -180 && degrees < 180) return degrees;
            return degrees - 360 * Math.Floor((degrees + 180) / 360);
        }
    }
}
