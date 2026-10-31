using System;

namespace BveShadow.Core
{
    /// <summary>
    /// 画面全体の絵作り (ColorGrade) に渡す、フレームごとの色と明るさの値です。
    /// 路線の指定の区間 (Zone の WhiteBalance・Exposure・SaturationScale) と、地下で天候の分を外す倍率は自列車の距離程で変わるので、
    /// 設定 (ShadowSettings) とは別に、フレームの描き始めにこの値を作って渡します (TrainFrame.Compute)。D3D には依存しません。
    /// </summary>
    public struct ColorGradeInputs
    {
        /// <summary>最終の色温度 [K] です (利用者・路線・天候・区間を合わせたもの)。6500 で変えません。</summary>
        public float Kelvin;

        /// <summary>最終の緑〜マゼンタの補正です (−1〜1)。0 で変えません。</summary>
        public float Tint;

        /// <summary>画面の明るさの倍率です。線形の光に掛ける値で、Exposure [EV] なら 2 の EV 乗です。1 で変えません。</summary>
        public float ExposureGain;

        /// <summary>
        /// 設定の彩度 (Saturation) に掛ける倍率です。1 で変えません。区間の SaturationScale (0〜1) と、地下で天候の倍率を戻す分を掛けたものなので、
        /// 曇天の地下では 1 を超えます (曇天で 0.9 倍にした彩度を元に戻すため)。
        /// </summary>
        public float SaturationScale;

        /// <summary>設定のコントラスト (Contrast) に掛ける倍率です。地下で天候の倍率を戻す分です。1 で変えません。</summary>
        public float ContrastScale;

        /// <summary>設定の光のにじみ (Bloom) に掛ける倍率です。地下で天候の倍率を戻す分です。1 で変えません。</summary>
        public float BloomScale;

        public ColorGradeInputs(float kelvin, float tint, float exposureGain, float saturationScale)
            : this(kelvin, tint, exposureGain, saturationScale, 1f, 1f)
        {
        }

        public ColorGradeInputs(float kelvin, float tint, float exposureGain, float saturationScale, float contrastScale, float bloomScale)
        {
            Kelvin = kelvin;
            Tint = tint;
            ExposureGain = exposureGain;
            SaturationScale = saturationScale;
            ContrastScale = contrastScale;
            BloomScale = bloomScale;
        }

        /// <summary>
        /// 路線の指定が無いときの値です。今までどおり、利用者と路線の作者の ini の指定 (Temperature と RouteTemperature、Tint と RouteTint) を合わせます。
        /// </summary>
        public static ColorGradeInputs FromSettings(ShadowSettings settings)
            => new ColorGradeInputs(
                ColorTemperature.Combine(settings.Temperature, settings.RouteTemperature),
                settings.Tint + settings.RouteTint,
                1f,
                1f);

        /// <summary>色温度・Tint・明るさが、絵を変えない値かどうかです (彩度・コントラスト・にじみは設定の値と合わせて見ます)。</summary>
        public bool IsNeutralColor =>
            Math.Abs(Kelvin - ColorTemperature.Neutral) < 1f
            && Math.Abs(Tint) < 0.002f
            && Math.Abs(ExposureGain - 1) < 0.002f;
    }
}
