using System;
using System.Numerics;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// そのフレームに描く前照灯の値 (カメラの座標) です (車両の仕様 10.1・10.3)。VehicleLightOutput (車両の座標) を VehicleSpace で直したもので、
    /// 描く側 (LocalLights) はこの値をそのままシェーダーの定数と、物が照らされるかの判定に使います。値の型で、確保しません。
    /// 車両の指定を使わないフレームは VehicleLightOutput.FromSettings と VehicleOrigin.FromSettings から作るので、今と float のビットまで同じ値になります。
    /// </summary>
    public struct HeadlightFrame
    {
        /// <summary>描く灯の数 (0〜2) です。0 なら前照灯は消えています。</summary>
        public int Count;

        /// <summary>1 灯目と 2 灯目の位置と、2 灯目の重み (シェーダーの g_HeadPos2.w。左右対称の 2 灯は 0.5、1 灯なら 0) です。</summary>
        public Vector3 First;
        public Vector3 Second;
        public float SecondWeight;

        /// <summary>点いている灯の重心です。円すいの頂点として、物が照らされるかの判定に使います。</summary>
        public Vector3 Center;

        /// <summary>影マップを描くか (Shadow = yes の灯が点いている) と、描く位置です。利用者の HeadlightShadow は描く側で見ます。</summary>
        public bool Shadow;
        public Vector3 ShadowCenter;

        /// <summary>光軸 (単位ベクトル) です。</summary>
        public Vector3 Direction;

        /// <summary>明るい内側の半角 [度] です。</summary>
        public float Angle;

        /// <summary>前照灯の影マップの画角の半分 [度] です。Angle × 2.4 (float) で、車両の指定で光の縁 (OuterAngle) をそれより広く書いたときだけ、その縁です。</summary>
        public float SpotOuterAngle;

        /// <summary>
        /// 影マップの 1 テクセルの大きさ (深度の許容差) を求める画角 [度] です (描く側で 120 度に収めます)。
        /// ふつうは今の式のまま 2.0 × Angle × 2.4 (double)、光の縁まで広げたときは 2 × <see cref="SpotOuterAngle"/> です。
        /// </summary>
        public double SpotTexelAngle;

        /// <summary>cos(内側)・cos(外側)、光が 0 になる距離、明るさが半分になる距離 [m]、群の明るさです。</summary>
        public float InnerCos;
        public float OuterCos;
        public float Range;
        public float HalfDistance;
        public float Intensity;

        /// <summary>ハイビームかどうかです。</summary>
        public bool HighBeam;

        /// <summary>前照灯の色 (sRGB の値) です。</summary>
        public Vector3 Color;

        /// <summary>output (車両の座標) を space でカメラの座標に直します。確保しません。</summary>
        public static HeadlightFrame From(in VehicleLightOutput output, in VehicleSpace space)
        {
            float angle = output.BeamAngle;
            // 影マップの画角は今までどおり Angle × 2.4 です。車両の指定で光の縁 (OuterAngle) をそれより広く書いたときだけ、縁まで広げます
            // (既定の OuterAngle は min(85, Angle × 2.4) なので、書かなければ今と同じ値です。double で求めた既定の値が float の Angle × 2.4 と
            // 末の桁だけ違うことがあるので、0.001 度より広いときだけ広げます)。
            float wide = angle * 2.4f;
            float outer = (float)output.BeamOuterAngle;
            bool wider = output.Active && outer > wide + 1e-3f;
            float spotOuter = wider ? outer : wide;
            return new HeadlightFrame
            {
                Count = output.HeadCount,
                First = space.FrontPoint(output.HeadFirst),
                Second = space.FrontPoint(output.HeadSecond),
                SecondWeight = output.HeadCount > 1 ? output.HeadSecondWeight : 0f,
                Center = space.FrontPoint(output.HeadCenter),
                Shadow = output.HeadShadow,
                ShadowCenter = space.FrontPoint(output.ShadowCenter),
                Direction = space.BeamAxis(output.BeamDrop),
                Angle = angle,
                SpotOuterAngle = spotOuter,
                // 広げないときは、今の式 (2.0 * angle * 2.4) のままにします。
                SpotTexelAngle = wider ? 2.0 * spotOuter : 2.0 * angle * 2.4,
                InnerCos = output.BeamInnerCos,
                OuterCos = output.BeamOuterCos,
                Range = output.BeamRange,
                HalfDistance = output.BeamHalfDistance,
                Intensity = output.BeamIntensity,
                HighBeam = output.HighBeam,
                Color = output.HeadColor,
            };
        }
    }

    /// <summary>描く側へ渡す、カメラの座標に直したにじみの 1 灯です (シェーダーの点光源 1 つ分)。</summary>
    public struct PickedGlow
    {
        /// <summary>計画の Lamps の番号です。</summary>
        public int Lamp;

        /// <summary>位置 (カメラの座標) です。</summary>
        public Vector3 Position;

        /// <summary>向きの項 (シェーダーの g_LightAxis。xyz: 光軸 × k、w: −cos外 × k) です。</summary>
        public Vector4 Axis;

        /// <summary>色 × 明るさ (VehicleGlow.Color) です。利用者の LocalLightIntensity と adapt、夜とトンネルの度合いは描く側で掛けます。</summary>
        public Vector3 Color;

        /// <summary>光が 0 になる距離と、明るさが半分になる距離 [m] です。</summary>
        public float Range;
        public float HalfDistance;

        /// <summary>選ぶ順の点数です (路線の光源と同じく、明るさ × 届く距離 ÷ (1 + 目からの距離))。</summary>
        public float Score;
    }

    /// <summary>
    /// 点いているにじみ (急行灯・標識灯・尾灯) をカメラの座標に直し、そのフレームに描くものを選びます (車両の仕様 10.2)。
    /// <list type="bullet">
    /// <item>届く距離の球が視野にかからない灯は捨てます (運転台の視点の尾灯は、ほぼいつもここで捨てられます)。</item>
    /// <item>残りが <see cref="MaxPerFrame"/> 灯を超えたら、路線の光源と同じ点数の順に選びます。</item>
    /// </list>
    /// 描く側は、選んだ灯を路線の光源より先に並べます (1.5 m 以内の光源をまとめる処理は、車両のにじみには行いません)。
    /// シナリオを開いたときか描く側を作ったときに 1 回作り、Pick は確保しません。
    /// </summary>
    public sealed class VehicleGlowPicker
    {
        /// <summary>1 フレームに描くにじみの数の上限です。</summary>
        public const int MaxPerFrame = 4;

        private readonly PickedGlow[] picked = new PickedGlow[VehicleLightPlan.MaxGlows];

        /// <summary>最後の Pick で選んだ数です。</summary>
        public int Count { get; private set; }

        /// <summary>最後の Pick で選んだ i 番目 (点数の大きい順) です。</summary>
        public PickedGlow this[int index] => picked[index];

        /// <summary>
        /// output のにじみを space でカメラの座標に直し、視野 (projection、目からの奥行き maxDistance まで) にかかるものを、点数の大きい順に limit 灯 (多くて
        /// <see cref="MaxPerFrame"/> 灯) まで選びます。選んだ数を返します。確保しません。
        /// </summary>
        public int Pick(in VehicleLightOutput output, in VehicleSpace space, CameraProjection projection, float maxDistance, int limit)
        {
            Count = 0;
            VehicleGlow[] glows = output.Glows;
            if (glows is null || output.GlowCount <= 0 || limit <= 0) return 0;

            int n = 0;
            int count = Math.Min(output.GlowCount, glows.Length);
            for (int i = 0; i < count && n < picked.Length; i++)
            {
                VehicleGlow glow = glows[i];
                float peak = Math.Max(glow.Color.X, Math.Max(glow.Color.Y, glow.Color.Z));
                if (!(glow.Range > 0) || !(peak > 0)) continue;
                Vector3 position = space.GlowPosition(in glow);
                if (!ShadowMath.IntersectsView(new BoundingSphere(position, glow.Range), projection, maxDistance)) continue;

                var candidate = new PickedGlow
                {
                    Lamp = glow.Lamp,
                    Position = position,
                    Axis = space.GlowAxis(in glow),
                    Color = glow.Color,
                    Range = glow.Range,
                    HalfDistance = glow.HalfDistance,
                    Score = peak * glow.Range / (1 + position.Length()),
                };
                // 点数の大きい順に差し込みます (多くて 8 灯です)。同じ点数なら、計画の順のままです。
                int k = n++;
                while (k > 0 && picked[k - 1].Score < candidate.Score)
                {
                    picked[k] = picked[k - 1];
                    k--;
                }
                picked[k] = candidate;
            }
            Count = Math.Min(n, Math.Min(limit, MaxPerFrame));
            return Count;
        }
    }
}
