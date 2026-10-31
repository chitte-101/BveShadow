using System;
using System.Numerics;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// 急行灯・標識灯・尾灯のにじみの向きの項です (車両の仕様 10.2)。にじみは Angle (半角) の内側は同じ明るさで、OuterAngle で 0 になります。
    /// <code>
    /// k = 1 / (cos内 − cos外)、axis.xyz = 光軸 × k、axis.w = −cos外 × k
    /// シェーダー (LocalLight.hlsl): cone = saturate(dot(−L, axis.xyz) + axis.w)   (L は面から光源への単位ベクトル)
    ///                               = saturate((cos θ − cos外) / (cos内 − cos外))  (θ は光軸と、光源から面への向きの角)
    /// </code>
    /// k と −cos外 × k は読み込み時に 1 回だけ求め、毎フレームは光軸 (カメラの座標) に k を掛けるだけです (<see cref="Axis"/>)。
    /// 路線の光源のように向きの無い光は <see cref="None"/> で、axis = (0, 0, 0, 1)、どの向きにも 1 です。
    /// OuterAngle を 180 にすると、真後ろだけが 0 の、全方向に届くにじみになります。
    /// </summary>
    public struct GlowCone
    {
        /// <summary>cos内 − cos外 の下限です。Angle と OuterAngle が同じときは、縁のはっきりした円すいになります。</summary>
        public const float MinCosineGap = 1e-4f;

        /// <summary>k = 1 / (cos内 − cos外) です。</summary>
        public float K;

        /// <summary>−cos外 × k です。</summary>
        public float Offset;

        /// <summary>向きの無い光 (axis = 0, 0, 0, 1) です。</summary>
        public static GlowCone None => new GlowCone { K = 0f, Offset = 1f };

        /// <summary>半角 innerDegrees (ここまで同じ明るさ) と outerDegrees (ここで 0) の円すいです。角度は 0〜180 に収め、outer は inner より小さくしません。</summary>
        public static GlowCone FromAngles(double innerDegrees, double outerDegrees)
        {
            double inner = Math.Max(0, Math.Min(180, innerDegrees));
            double outer = Math.Max(inner, Math.Min(180, outerDegrees));
            double cosInner = Math.Cos(inner * Math.PI / 180);
            double cosOuter = Math.Cos(outer * Math.PI / 180);
            double gap = Math.Max(MinCosineGap, cosInner - cosOuter);
            double k = 1 / gap;
            return new GlowCone { K = (float)k, Offset = (float)(-cosOuter * k) };
        }

        /// <summary>カメラの座標の光軸 axis (単位ベクトル) から、シェーダーに送る値 (xyz: 光軸 × k、w: −cos外 × k) を作ります。確保しません。</summary>
        public Vector4 Axis(Vector3 axis) => new Vector4(axis.X * K, axis.Y * K, axis.Z * K, Offset);

        /// <summary>
        /// シェーダーの式を C# に写したものです。axis は <see cref="Axis"/> の値、toLight は面から光源への単位ベクトル (シェーダーの direction) です。
        /// </summary>
        public static float Shade(Vector4 axis, Vector3 toLight)
            => Saturate(-toLight.X * axis.X - toLight.Y * axis.Y - toLight.Z * axis.Z + axis.W);

        /// <summary>
        /// 比べるための素直な式です: saturate((cos θ − cos外) / (cos内 − cos外))。lampAxis は光軸、toLight は面から光源への単位ベクトルです。
        /// outer が 180 で inner も 180 (どちらも真後ろ) のような、幅の無い円すいは考えません。
        /// </summary>
        public static float Reference(Vector3 lampAxis, double innerDegrees, double outerDegrees, Vector3 toLight)
        {
            double cosine = -Vector3.Dot(Vector3.Normalize(lampAxis), toLight);
            double cosInner = Math.Cos(innerDegrees * Math.PI / 180);
            double cosOuter = Math.Cos(outerDegrees * Math.PI / 180);
            return Saturate((float)((cosine - cosOuter) / (cosInner - cosOuter)));
        }

        private static float Saturate(float x) => x < 0 ? 0 : x > 1 ? 1 : x;
    }
}
