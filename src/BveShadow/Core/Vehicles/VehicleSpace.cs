using System;
using System.Globalization;
using System.Numerics;

namespace BveShadow.Core.Vehicles
{
    /// <summary>車両の原点 (前の端の面と車体の中心線) を、何から決めたかです (ログと scene.txt に出します)。</summary>
    public enum VehicleOriginSource
    {
        /// <summary>ini の OwnTrainNose とカメラの中心です (今までと同じ置き方)。</summary>
        Ini,

        /// <summary>車両の [ViewPoint] です (EyeToFront = −Z、EyeOffset = X)。</summary>
        ViewPoint,
    }

    /// <summary>
    /// 運転士の目から見た車両の原点 (先頭車の前の端の面・車体の中心線) と、編成の長さ・自車の影の箱の寸法です (車両の仕様 5.3・6.2)。
    /// シナリオを開いたときに <see cref="Resolve"/> で 1 回決めます。
    /// <list type="bullet">
    /// <item>VehicleOrigin = auto (既定): 車両の指定 (V1・V2・V4。プリセットだけは含めない) を使い、[ViewPoint] が読めれば [ViewPoint] から、それ以外は ini から。</item>
    /// <item>VehicleOrigin = viewpoint: [ViewPoint] が読めればいつもそこから。ini: いつも今までどおり (OwnTrainNose とカメラの中心)。</item>
    /// <item>Car に EyeToFront・EyeOffset を書いていれば、その値がいつも勝ちます (auto の欄だけを VehicleOrigin で決めます)。</item>
    /// </list>
    /// </summary>
    public struct VehicleOrigin
    {
        /// <summary>[ViewPoint] から求めた値と書いた値を収める範囲 [m] です (ini の OwnTrainNose と同じ)。</summary>
        public const float Limit = 20f;

        /// <summary>運転士の目から前の端の面まで [m] (e_z) です。+ は目より前です。</summary>
        public float EyeToFront;

        /// <summary>運転士の目の左右の位置 [m] (e_x) です。+ は車体の中心線より右 (運転士から見て) です。</summary>
        public float EyeOffset;

        /// <summary>編成の長さ [m] (L) です。後ろの端の灯の位置に使います。</summary>
        public float TrainLength;

        /// <summary>
        /// 自車の影の箱の幅・高さ・長さ [m] です。幅と高さは Car (書いていなければ ini の OwnTrainWidth・OwnTrainHeight)、
        /// 長さはいつも ini の OwnTrainLength です (影の箱はまっすぐなので、編成の全長にすると曲線で外れるためです)。
        /// </summary>
        public float BoxWidth;
        public float BoxHeight;
        public float BoxLength;

        /// <summary>auto の欄を何から決めたかです。</summary>
        public VehicleOriginSource Source;

        /// <summary>Car に EyeToFront・EyeOffset を書いて、その値を使ったかどうかです。</summary>
        public bool EyeToFrontWritten;
        public bool EyeOffsetWritten;

        /// <summary>今までと同じ原点です (ini の OwnTrainNose、カメラの中心、ini の寸法)。車両の指定を使わないとき (VehicleProfile = off など) に使います。</summary>
        public static VehicleOrigin FromSettings(ShadowSettings settings)
        {
            settings = settings ?? ShadowSettings.Default;
            return new VehicleOrigin
            {
                EyeToFront = settings.OwnTrainNose,
                EyeOffset = 0f,
                TrainLength = settings.OwnTrainLength,
                BoxWidth = settings.OwnTrainWidth,
                BoxHeight = settings.OwnTrainHeight,
                BoxLength = settings.OwnTrainLength,
                Source = VehicleOriginSource.Ini,
            };
        }

        /// <summary>
        /// 計画と自列車の寸法と ini の VehicleOrigin から原点を決めます。plan が null なら <see cref="FromSettings"/> と同じです。
        /// 【未確認 U1】[ViewPoint] の Z は前の端から前向きに測った値 (京急新1000 の −1.20 は「目が前の端の 1.2 m 後ろ」)、X は中心線から目までの左右とみなしています。
        /// 符号が逆と分かれば、ここの 2 か所を直します。
        /// </summary>
        public static VehicleOrigin Resolve(VehicleLightPlan plan, VehicleDimensions dimensions, ShadowSettings settings)
        {
            settings = settings ?? ShadowSettings.Default;
            VehicleOrigin origin = FromSettings(settings);
            if (plan is null) return origin;

            CarPlan car = plan.Car;
            origin.TrainLength = car.Length;
            origin.BoxWidth = car.Width;
            origin.BoxHeight = car.Height;

            string mode = settings.VehicleOrigin;
            bool viewPoint = dimensions.HasViewPoint && IsFinite(dimensions.ViewPointX) && IsFinite(dimensions.ViewPointZ);
            bool useViewPoint = viewPoint && (mode == "viewpoint" || (mode == "auto" && plan.UsesProfile));
            if (useViewPoint)
            {
                origin.Source = VehicleOriginSource.ViewPoint;
                origin.EyeToFront = Clamp(-dimensions.ViewPointZ);
                origin.EyeOffset = Clamp(dimensions.ViewPointX);
            }
            if (IsFinite(car.EyeToFront))
            {
                origin.EyeToFront = Clamp(car.EyeToFront);
                origin.EyeToFrontWritten = true;
            }
            if (IsFinite(car.EyeOffset))
            {
                origin.EyeOffset = Clamp(car.EyeOffset);
                origin.EyeOffsetWritten = true;
            }
            return origin;
        }

        /// <summary>
        /// ログに出す 1 行です。例:「前の端は目の 1.20 m 前、中心線は目の 0.80 m 右 (VehicleOrigin = auto: viewpoint)」。
        /// mode は ini の VehicleOrigin です。
        /// </summary>
        public string Describe(string mode)
        {
            string front = EyeToFront >= 0 ? $"前の端は目の {Fmt(EyeToFront)} m 前" : $"前の端は目の {Fmt(-EyeToFront)} m 後ろ";
            // 中心線は、目から見て −EyeOffset の所にあります。
            float center = -EyeOffset;
            string side = Math.Abs(center) < 0.005f ? "目は中心線の上"
                : center > 0 ? $"中心線は目の {Fmt(center)} m 右" : $"中心線は目の {Fmt(-center)} m 左";
            string source = Source == VehicleOriginSource.ViewPoint ? "viewpoint" : "ini";
            string written = EyeToFrontWritten || EyeOffsetWritten
                ? $"、Car の {(EyeToFrontWritten && EyeOffsetWritten ? "EyeToFront と EyeOffset" : EyeToFrontWritten ? "EyeToFront" : "EyeOffset")} を使う"
                : string.Empty;
            return $"{front}、{side} (VehicleOrigin = {mode ?? "auto"}: {source}{written})";
        }

        private static string Fmt(float value) => value.ToString("0.00", CultureInfo.InvariantCulture);

        private static float Clamp(double value) => (float)Math.Max(-Limit, Math.Min(Limit, value));

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }

    /// <summary>
    /// 車両の座標 (車両の仕様 6.1: 先頭車の前の端の面・車体の中心線・レール面が原点、+x は運転士から見て右、+y は上、+z は前) を、
    /// カメラの座標へ直す計算です (6.2)。前照灯・車両の灯・自車の影の箱で同じものを使います。
    /// <code>
    /// 前の端の灯:   P = U·(railY + y) + F·(e_z + z) + R·(x − e_x)
    /// 前の端の向き: D = normalize(R·dx + U·dy + F·dz)
    /// 後ろの端の灯: P = U·(railY + y) − F·(L − e_z + z) − R·(x + e_x)   (直線の近似。6.4)
    /// 前照灯の光軸: D = normalize(F − U·drop)                           (drop = −tan(Pitch))
    /// </code>
    /// R・U・F は BlockFromCamera の列を正規化した右・上・前で、F はカメラの前方にそろえます。railY は −BlockFromCamera.Translation.Y です。
    /// 今の LocalLights.cs (前照灯) と ShadowRenderer.UpdateOwnTrainGeometry (自車の箱) と同じ組み立てで、足す順も同じにしてあるので、
    /// 原点が ini (e_z = OwnTrainNose、e_x = 0) なら、今と float のビットまで同じ値になります。
    /// System.Numerics だけの値の型で、毎フレーム作っても確保しません。
    /// 視点の移動 (CameraLocation の TransformFromCameraHomePosition) は v1 では差し引きません (今と同じ。【未確認 U11】)。
    /// </summary>
    public struct VehicleSpace
    {
        /// <summary>地面に固定した座標系が取れないフレームの、レールの高さ (目から下へ 2.6 m) です。今の LocalLights.cs と同じ値です。</summary>
        public const float FallbackRail = -2.6f;

        /// <summary>右・上・前の軸 (カメラの座標) です。</summary>
        public Vector3 Right;
        public Vector3 Up;
        public Vector3 Forward;

        /// <summary>レール面の高さ (カメラの座標の U 方向、目から測った値) です。</summary>
        public float Rail;

        /// <summary>地面に固定した座標系から作ったかどうかです。偽なら軸はカメラの軸、レールは <see cref="FallbackRail"/> です。</summary>
        public bool Stable;

        /// <summary>原点 (e_z、e_x、L) です。</summary>
        public float EyeToFront;
        public float EyeOffset;
        public float TrainLength;

        /// <summary>
        /// カメラの座標の軸を作ります。stable は SceneState.HasStableSpace、blockFromCamera は SceneState.BlockFromCamera、
        /// cameraForward はカメラの座標で前方を指す Z の符号 (CameraProjection.Forward) です。
        /// </summary>
        public static VehicleSpace Create(bool stable, in Matrix4x4 blockFromCamera, float cameraForward, in VehicleOrigin origin)
        {
            var space = new VehicleSpace
            {
                Right = Vector3.UnitX,
                Up = Vector3.UnitY,
                Forward = new Vector3(0, 0, cameraForward),
                Rail = FallbackRail,
                Stable = stable,
                EyeToFront = origin.EyeToFront,
                EyeOffset = origin.EyeOffset,
                TrainLength = origin.TrainLength,
            };
            if (stable)
            {
                // 行ベクトル規約なので、安定空間の軸はカメラ空間で見ると行列の列になります。
                Matrix4x4 m = blockFromCamera;
                space.Right = Vector3.Normalize(new Vector3(m.M11, m.M21, m.M31));
                space.Up = Vector3.Normalize(new Vector3(m.M12, m.M22, m.M32));
                Vector3 forward = Vector3.Normalize(new Vector3(m.M13, m.M23, m.M33));
                // 安定空間の Z がどちらを向いていても、進行方向へ伸ばします。
                if (Vector3.Dot(forward, new Vector3(0, 0, cameraForward)) < 0) forward = -forward;
                space.Forward = forward;
                space.Rail = -m.Translation.Y;
            }
            return space;
        }

        /// <summary>前の端の灯の位置 (車両の座標) を、カメラの座標の点にします。</summary>
        public Vector3 FrontPoint(Vector3 position)
        {
            Vector3 point = Up * (Rail + position.Y) + Forward * (EyeToFront + position.Z);
            // 横にずれていない灯は足しません。今の式で真ん中に置く灯 (間隔 0 の前照灯と、影マップの中心) と、ビットまで同じ値にするためです。
            float lateral = position.X - EyeOffset;
            return lateral != 0 ? point + Right * lateral : point;
        }

        /// <summary>後ろの端の灯の位置 (後ろの運転台から外を向いて見た座標) を、カメラの座標の点にします。編成は直線とみなします (車両の仕様 6.4)。</summary>
        public Vector3 RearPoint(Vector3 position)
            => Up * (Rail + position.Y) - Forward * (TrainLength - EyeToFront + position.Z) - Right * (position.X + EyeOffset);

        /// <summary>end の端の灯の位置を、カメラの座標の点にします。</summary>
        public Vector3 Point(LampEnd end, Vector3 position) => end == LampEnd.Rear ? RearPoint(position) : FrontPoint(position);

        /// <summary>end の端の灯の向き (車両の座標。その端から外向きが +z) を、カメラの座標の単位ベクトルにします。</summary>
        public Vector3 Direction(LampEnd end, Vector3 direction)
        {
            Vector3 d = end == LampEnd.Rear
                ? Right * -direction.X + Up * direction.Y + Forward * -direction.Z
                : Right * direction.X + Up * direction.Y + Forward * direction.Z;
            float length = d.Length();
            return length > 1e-6f ? d / length : (end == LampEnd.Rear ? -Forward : Forward);
        }

        /// <summary>前照灯の光軸です。drop は前方 1 m あたりに下がる高さ (BeamPlan.DropFor) で、今の LocalLights.cs と同じ式です。</summary>
        public Vector3 BeamAxis(float drop) => Vector3.Normalize(Forward - Up * drop);

        /// <summary>
        /// 自車の影の箱の角を、カメラの座標の点にします。x は中心線から (−幅/2〜幅/2)、y はレール面から、z は前の端の面から (−長さ〜0) です。
        /// 今の ShadowRenderer.UpdateOwnTrainGeometry と同じ順 (右 + 上 + 前) で足します。
        /// </summary>
        public Vector3 BoxCorner(float x, float y, float z) => Right * (x - EyeOffset) + Up * (Rail + y) + Forward * (EyeToFront + z);

        /// <summary>にじみの位置を、カメラの座標の点にします。</summary>
        public Vector3 GlowPosition(in VehicleGlow glow) => Point(glow.End, glow.Position);

        /// <summary>にじみの向きの項 (シェーダーの g_LightAxis。xyz: 光軸 × k、w: −cos外 × k) です。</summary>
        public Vector4 GlowAxis(in VehicleGlow glow) => glow.Cone.Axis(Direction(glow.End, glow.Direction));
    }
}
