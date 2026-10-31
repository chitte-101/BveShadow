using System;
using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>
    /// ホワイトバランス (色温度) の補正を求めます。D3D には依存しません。
    ///
    /// 数え方はカメラや写真の現像ソフト (Lightroom など) のホワイトバランスと同じです。
    /// 「この色温度の光で照らされた絵だとみなして、白を白に戻す」補正なので、
    /// 低い値ほど青く (2000 K ではかなり青く)、高い値ほど黄色く (暖かく) なります。6500 K で絵は変わりません。
    ///
    /// 黒体の色度を Kim ほか (2002) の 3 次式で xy に直し、写真のソフトと同じ Bradford の色順応で、
    /// その白を 6500 K の白へ移す行列を線形 sRGB で作ります。チャンネルごとに倍率を掛けるだけの方式より、
    /// 強く補正したときの色の崩れが小さくなります。灰色の明るさ (輝度) は変えません。
    /// 2500 K より低いと灰色でも色域の外 (赤が負) に出るので、画面に掛けるとき (ColorGrade.hlsl) に、
    /// 輝度を保ったまま彩度を落として色域へ戻します。
    /// </summary>
    public static class ColorTemperature
    {
        /// <summary>補正をしない色温度です。</summary>
        public const float Neutral = 6500f;

        /// <summary>緑〜マゼンタ (Tint) を 1 動かしたときに、緑を弱める割合です。</summary>
        private const float TintStrength = 0.08f;

        private static readonly double[,] RgbToXyz =
        {
            { 0.4124, 0.3576, 0.1805 },
            { 0.2126, 0.7152, 0.0722 },
            { 0.0193, 0.1192, 0.9505 },
        };

        private static readonly double[,] XyzToRgb =
        {
            { 3.2406, -1.5372, -0.4986 },
            { -0.9689, 1.8758, 0.0415 },
            { 0.0557, -0.2040, 1.0570 },
        };

        private static readonly double[,] Bradford =
        {
            { 0.8951, 0.2664, -0.1614 },
            { -0.7502, 1.7135, 0.0367 },
            { 0.0389, -0.0685, 1.0296 },
        };

        private static readonly double[,] BradfordInverse =
        {
            { 0.9869929, -0.1470543, 0.1599627 },
            { 0.4323053, 0.5183603, 0.0492912 },
            { -0.0085287, 0.0400428, 0.9684867 },
        };

        /// <summary>黒体の白を XYZ (Y = 1) で返します。1667〜25000 K の範囲で計算します。</summary>
        public static Vector3 WhiteXyz(float kelvin)
        {
            double t = Math.Max(1667, Math.Min(25000, kelvin));
            double t2 = t * t, t3 = t2 * t;
            double x = t <= 4000
                ? -0.2661239e9 / t3 - 0.2343589e6 / t2 + 0.8776956e3 / t + 0.179910
                : -3.0258469e9 / t3 + 2.1070379e6 / t2 + 0.2226347e3 / t + 0.240390;
            double x2 = x * x, x3 = x2 * x;
            double y = t <= 2222
                ? -1.1063814 * x3 - 1.34811020 * x2 + 2.18555832 * x - 0.20219683
                : t <= 4000
                    ? -0.9549476 * x3 - 1.37418593 * x2 + 2.09137015 * x - 0.16748867
                    : 3.0817580 * x3 - 5.87338670 * x2 + 3.75112997 * x - 0.37001483;
            return new Vector3((float)(x / y), 1f, (float)((1 - x - y) / y));
        }

        /// <summary>
        /// 光源の色を、画面に掛ける色 (sRGB の値、いちばん強い成分を 1) で返します。6500 K で白です。
        /// 前照灯のように、BVE が描いた絵へ足す光の色に使います。
        /// </summary>
        public static Vector3 LampColor(float kelvin)
        {
            Vector3 light = LightRgb(kelvin);
            Vector3 white = LightRgb(Neutral);
            var relative = new Vector3(light.X / white.X, light.Y / white.Y, light.Z / white.Z);
            float peak = Math.Max(relative.X, Math.Max(relative.Y, relative.Z));
            return new Vector3(Encode(relative.X / peak), Encode(relative.Y / peak), Encode(relative.Z / peak));
        }

        private static float Encode(float linear)
        {
            linear = Math.Max(0f, Math.Min(1f, linear));
            return linear <= 0.0031308f ? 12.92f * linear : (float)(1.055 * Math.Pow(linear, 1 / 2.4) - 0.055);
        }

        /// <summary>黒体の光の色を線形 sRGB で返します (Y = 1、負の値は 0.0001 にします)。</summary>
        public static Vector3 LightRgb(float kelvin)
        {
            Vector3 xyz = WhiteXyz(kelvin);
            double r = 3.2406 * xyz.X - 1.5372 * xyz.Y - 0.4986 * xyz.Z;
            double g = -0.9689 * xyz.X + 1.8758 * xyz.Y + 0.0415 * xyz.Z;
            double b = 0.0557 * xyz.X - 0.2040 * xyz.Y + 1.0570 * xyz.Z;
            return new Vector3((float)Math.Max(r, 1e-4), (float)Math.Max(g, 1e-4), (float)Math.Max(b, 1e-4));
        }

        /// <summary>
        /// ホワイトバランスの補正行列 (線形 sRGB、行ごとに 1 つの出力の色) を返します。
        /// kelvin はカメラと同じ数え方の色温度、tint は緑 (−) 〜 マゼンタ (＋) で −1〜1 です。
        /// 6500 K・tint 0 で単位行列になります。灰色の明るさは変えません。
        /// </summary>
        public static Matrix4x4 Matrix(float kelvin, float tint)
        {
            Vector3 source = WhiteXyz(kelvin);
            Vector3 target = WhiteXyz(Neutral);
            double[] s = Multiply(Bradford, source);
            double[] d = Multiply(Bradford, target);

            // XYZ の色順応 (Bradford) を、線形 sRGB の行列にします: XyzToRgb · B⁻¹ · diag(d / s) · B · RgbToXyz
            var scale = new double[3, 3];
            for (int i = 0; i < 3; i++) scale[i, i] = d[i] / s[i];
            double[,] m = Product(XyzToRgb, Product(BradfordInverse, Product(scale, Product(Bradford, RgbToXyz))));

            // マゼンタへ寄せるときは緑を弱め、緑へ寄せるときは強めます。
            double green = 1 - TintStrength * Math.Max(-1, Math.Min(1, tint));
            for (int j = 0; j < 3; j++) m[1, j] *= green;

            // 灰色 (1, 1, 1) の明るさを保ちます。
            double luminance = 0;
            for (int j = 0; j < 3; j++) luminance += 0.2126 * m[0, j] + 0.7152 * m[1, j] + 0.0722 * m[2, j];
            luminance = Math.Max(luminance, 1e-4);

            return new Matrix4x4(
                (float)(m[0, 0] / luminance), (float)(m[0, 1] / luminance), (float)(m[0, 2] / luminance), 0,
                (float)(m[1, 0] / luminance), (float)(m[1, 1] / luminance), (float)(m[1, 2] / luminance), 0,
                (float)(m[2, 0] / luminance), (float)(m[2, 1] / luminance), (float)(m[2, 2] / luminance), 0,
                0, 0, 0, 1);
        }

        /// <summary>
        /// 2 つのホワイトバランス (路線の作者の指定と、利用者の指定) を合わせた色温度です。
        /// ミレッド (100 万 ÷ ケルビン) で 6500 K からのずれを足し合わせます。色の違いの感じ方は、ミレッドの差でほぼそろいます。
        /// </summary>
        public static float Combine(float kelvin, float routeKelvin)
            => Math.Max(MinKelvin, Math.Min(MaxKelvin, FromMired(ToMired(kelvin) + ToMired(routeKelvin) - ToMired(Neutral))));

        /// <summary>指定できる色温度の範囲です。合わせた結果もこの範囲に収めます。</summary>
        public const float MinKelvin = 2000f;
        public const float MaxKelvin = 20000f;

        /// <summary>ケルビンをミレッド (100 万 ÷ ケルビン) に直します。</summary>
        public static float ToMired(float kelvin) => 1e6f / Math.Max(kelvin, 1f);

        public static float FromMired(float mired) => 1e6f / Math.Max(mired, 1f);

        private static double[] Multiply(double[,] m, Vector3 v)
            => new[]
            {
                m[0, 0] * v.X + m[0, 1] * v.Y + m[0, 2] * v.Z,
                m[1, 0] * v.X + m[1, 1] * v.Y + m[1, 2] * v.Z,
                m[2, 0] * v.X + m[2, 1] * v.Y + m[2, 2] * v.Z,
            };

        private static double[,] Product(double[,] a, double[,] b)
        {
            var c = new double[3, 3];
            for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                double sum = 0;
                for (int k = 0; k < 3; k++) sum += a[i, k] * b[k, j];
                c[i, j] = sum;
            }
            return c;
        }
    }

    /// <summary>
    /// ホワイトバランスの補正行列を取っておき、色温度と Tint が見て分かる差より細かく変わったときだけ求め直します。
    /// 区間の色温度は距離程で毎フレーム少しずつ変わりますが、<see cref="ColorTemperature.Matrix"/> は配列を確保するので、
    /// 毎フレームは呼ばないようにします。
    /// 鍵は、ミレッドを 0.25 単位、Tint を 0.002 単位に丸めた整数 2 つです。鍵が同じあいだは、同じ行列を返します。
    /// 行列は鍵が変わったときの値そのもので求めるので、6500 K・Tint 0 では単位行列のままです。
    /// </summary>
    public sealed class BalanceCache
    {
        /// <summary>ミレッドの丸めの単位です。</summary>
        public const float MiredStep = 0.25f;

        /// <summary>Tint の丸めの単位です。</summary>
        public const float TintStep = 0.002f;

        private bool HasValue;
        private int MiredKey;
        private int TintKey;
        private Matrix4x4 Value;

        /// <summary>行列を求め直した回数です (調査と試験のため)。</summary>
        public int Computations { get; private set; }

        /// <summary>補正行列を返します。鍵が前と同じなら、取っておいた行列を返します (確保しません)。</summary>
        public Matrix4x4 Get(float kelvin, float tint)
        {
            int miredKey = Key(ColorTemperature.ToMired(kelvin), MiredStep);
            int tintKey = Key(tint, TintStep);
            if (!HasValue || miredKey != MiredKey || tintKey != TintKey)
            {
                Value = ColorTemperature.Matrix(kelvin, tint);
                MiredKey = miredKey;
                TintKey = tintKey;
                HasValue = true;
                Computations++;
            }
            return Value;
        }

        /// <summary>取っておいた行列を捨てます。次の Get で求め直します。</summary>
        public void Clear() => HasValue = false;

        private static int Key(float value, float step)
        {
            double scaled = Math.Round(value / step);
            // NaN や極端な値でも鍵は決まるようにします (行列のほうで範囲に収めます)。
            if (double.IsNaN(scaled)) return int.MinValue;
            return scaled > int.MaxValue ? int.MaxValue : scaled < int.MinValue + 1 ? int.MinValue + 1 : (int)scaled;
        }
    }
}
