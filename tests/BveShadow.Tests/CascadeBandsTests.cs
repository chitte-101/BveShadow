using System;
using System.Collections.Generic;
using System.Numerics;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>走行中に影が動かない・急に出ないための計算 (カスケードの帯、許容差とずらし量、原点の移し替え、光の向き) の試験です。</summary>
    public class CascadeBandsTests
    {
        /// <summary>利用者の運転台の投影 (調査データ: XScale 2、YScale 2.7119、M31 0.139、M32 0.4545) です。</summary>
        private static readonly CameraProjection UserProjection = new CameraProjection(2f, 2.7119f, 1f, 1000f, 1f, 0.139f, 0.4545f);

        private static readonly string[] Qualities = { "low", "medium", "high", "ultra" };

        private static ShadowSettings Preset(string quality)
            => ShadowSettings.Parse(new[] { "[Shadow]", "Quality = " + quality }, new List<string>());

        [Fact]
        public void ReoriginKeepsTexelBoundaries()
        {
            Matrix4x4 rotation = ShadowMath.LightRotation(Vector3.Normalize(new Vector3(-0.42f, -0.57f, 0.71f)));
            var sphere = new BoundingSphere(new Vector3(0.4f, -0.3f, 12f), 21.6f);
            const int resolution = 2048;
            // 原点から 450 m ほど進んだカメラです (移す前の座標でも float の丸めがテクセルより十分小さい所で比べます)。
            var cameraStable = new Vector3(412.37f, 18.25f, -190.61f);
            Matrix4x4 yaw = Matrix4x4.CreateRotationY(0.37f);
            Matrix4x4 before = yaw * Matrix4x4.CreateTranslation(cameraStable);

            // 原点をカメラの近くへ移します (移す前の座標 = 移したあとの座標 + shift)。
            var shift = new Vector3(400.5f, 17.75f, -180.25f);
            Matrix4x4 after = yaw * Matrix4x4.CreateTranslation(cameraStable - shift);
            var origin = new StableOrigin(0, 0, 0).Add(shift);

            CascadeFit a = ShadowMath.FitCascade(sphere, Vector3.Zero, before, rotation, resolution, 150f, 1);
            CascadeFit b = ShadowMath.FitCascade(sphere, Vector3.Zero, after, rotation, resolution, 150f, 1, origin);
            CascadeFit carried = a.Reorigin(shift);
            Assert.Equal(a.HalfExtent, b.HalfExtent);

            // 同じ地点 (移す前の座標 p、移したあとの座標 p − shift) が、どちらの影マップでも同じテクセルの位置に落ちます。
            float texel = a.TexelSize(resolution);
            for (int k = 0; k < 20; k++)
            {
                var p = cameraStable + new Vector3(k * 1.37f - 13, k * 0.11f, 7 - k * 0.93f);
                Vector3 clipA = Vector3.Transform(p, a.StableToClip);
                Vector3 clipB = Vector3.Transform(p - shift, b.StableToClip);
                Vector3 clipCarried = Vector3.Transform(p - shift, carried.StableToClip);
                // クリップ空間の 1 は、半幅 / テクセル = resolution / 2 テクセルです。
                float scale = resolution / 2f;
                Assert.True(Math.Abs(clipA.X - clipB.X) * scale < 0.01f, $"x {clipA.X} {clipB.X}");
                Assert.True(Math.Abs(clipA.Y - clipB.Y) * scale < 0.01f, $"y {clipA.Y} {clipB.Y}");
                Assert.True(Math.Abs(clipA.X - clipCarried.X) * scale < 0.01f);
                Assert.True(Math.Abs(clipA.Y - clipCarried.Y) * scale < 0.01f);
                Assert.True(Math.Abs(clipA.Z - clipCarried.Z) * a.DepthRange < 0.005f);
            }
            Assert.True(texel > 0);

            // 原点が 0 なら、今までの物と同じ結果です。
            CascadeFit zero = ShadowMath.FitCascade(sphere, Vector3.Zero, before, rotation, resolution, 150f, 1, default);
            Assert.Equal(a.StableToClip, zero.StableToClip);
        }

        [Fact]
        public void BandAndFadeWeightsAreMonotonicWithFlatEnds()
        {
            IReadOnlyList<float> cascades = new[] { 20f, 60f, 200f };
            const float blend = 0.3f;
            CheckSmooth(r => CascadeBands.BandWeight(r, cascades, 1, blend), 48f, 60f, increasing: true);
            CheckSmooth(r => CascadeBands.FarWeight(r, 158f, 200f), 158f, 200f, increasing: true);
            CheckSmooth(r => CascadeBands.Fade(r, 950f, 1000f), 950f, 1000f, increasing: false);
            // AO は AoDistance の 0.35 倍から 1 倍で薄めます。
            CheckSmooth(r => 1 - CascadeBands.Fade(r, 60f * 0.35f, 60f), 21f, 60f, increasing: true);
        }

        private static void CheckSmooth(Func<float, float> weight, float start, float end, bool increasing)
        {
            float span = end - start;
            float previous = weight(start - span * 0.1f);
            for (int k = 0; k <= 1000; k++)
            {
                float r = start - span * 0.1f + span * 1.2f * k / 1000;
                float w = weight(r);
                Assert.InRange(w, 0f, 1f);
                if (increasing) Assert.True(w >= previous - 1e-6f, $"{r}: {w} < {previous}");
                else Assert.True(w <= previous + 1e-6f, $"{r}: {w} > {previous}");
                previous = w;
            }
            // 両端の傾きは 0 です (端から帯の 0.1 % 入った所の変化が、帯の中ほどの傾きの 1 % より小さい)。
            float h = span * 0.001f;
            float middle = Math.Abs(weight(start + span * 0.5f + h) - weight(start + span * 0.5f - h)) / (2 * h);
            float atStart = Math.Abs(weight(start + h) - weight(start)) / h;
            float atEnd = Math.Abs(weight(end) - weight(end - h)) / h;
            Assert.True(middle > 0);
            Assert.True(atStart < middle * 0.01f, $"start slope {atStart} vs {middle}");
            Assert.True(atEnd < middle * 0.01f, $"end slope {atEnd} vs {middle}");
        }

        [Fact]
        public void BiasAndOffsetAreContinuousForEveryPreset()
        {
            foreach (string quality in Qualities)
            {
                ShadowSettings settings = Preset(quality);
                IReadOnlyList<float> cascades = settings.CascadeDistances;
                int count = cascades.Count;
                float blend = settings.CascadeBlend;
                float ratio = CascadeBands.MinForwardRatio(UserProjection);

                // 各カスケードの 1 テクセルは、距離帯の球の半径 × 取り置きの余白から求めます (描き手と同じ形です)。
                var ownBias = new float[4];
                var ownOffset = new float[4];
                for (int i = 0; i < count; i++)
                {
                    float near = CascadeBands.SliceNear(cascades, i, blend, UserProjection.Near, ratio);
                    BoundingSphere slice = ShadowMath.SliceBoundingSphere(UserProjection, near, cascades[i]);
                    float margin = settings.StaticCacheMargin[Math.Min(i, settings.StaticCacheMargin.Count - 1)];
                    float texel = slice.Radius * margin * 2 / settings.Resolution;
                    ownBias[i] = settings.DepthBiasTexels * texel;
                    ownOffset[i] = settings.NormalOffset * texel * 2;
                }
                float farStart = FarShadowMath.FarStart(cascades, blend);
                float farTexel = 0.55f;
                var nextBias = new float[4];
                // ずらし量は寄せず、カスケードごとの値のままです (帯の中で 2 枚を混ぜる割合でつながります)。
                var nextOffset = (float[])ownOffset.Clone();
                CascadeBands.NextBias(ownBias, count, true, settings.DepthBiasTexels * farTexel, nextBias);

                // 距離を細かく進め、引く物の値 (帯では 2 枚を混ぜる割合で重ねた値) が跳ばず、減らないことを確かめます。
                float last = cascades[count - 1];
                float step = 0.01f;
                float previousBias = float.NaN, previousOffset = float.NaN, previousPrimaryBias = 0, previousPrimaryOffset = 0;
                float maxBiasStep = 0, maxOffsetStep = 0;
                for (float r = 0.5f; r < last + 50; r += step)
                {
                    Values(r, cascades, blend, farStart, ownBias, ownOffset, nextBias, nextOffset, settings.DepthBiasTexels * farTexel, settings.NormalOffset * farTexel,
                        out float bias, out float offset, out float primaryBias, out float primaryOffset);
                    if (!float.IsNaN(previousBias))
                    {
                        // カスケードを引く値は、遠くへ行くほど減りません (どのカスケードも、自分の値より小さくは引きません)。
                        Assert.True(primaryBias >= previousPrimaryBias - 1e-5f, $"{quality} bias decreases at {r}");
                        Assert.True(primaryOffset >= previousPrimaryOffset - 1e-5f, $"{quality} offset decreases at {r}");
                        maxBiasStep = Math.Max(maxBiasStep, Math.Abs(bias - previousBias));
                        maxOffsetStep = Math.Max(maxOffsetStep, Math.Abs(offset - previousOffset));
                    }
                    previousBias = bias;
                    previousOffset = offset;
                    previousPrimaryBias = primaryBias;
                    previousPrimaryOffset = primaryOffset;
                }
                // 1 cm 進むごとの変化は、どこでも 1 mm より小さい (カスケードの境界で跳ばない) です。
                Assert.True(maxBiasStep < 1e-3f, $"{quality} bias jumps {maxBiasStep}");
                Assert.True(maxOffsetStep < 1e-3f, $"{quality} offset jumps {maxOffsetStep}");
            }
        }

        /// <summary>シェーダーと同じ選び方で、距離 r の画素が引く許容差とずらし量を、帯の混ぜる割合で重ねた値です。</summary>
        private static void Values(float r, IReadOnlyList<float> cascades, float blend, float farStart, float[] ownBias, float[] ownOffset,
            float[] nextBias, float[] nextOffset, float farBias, float farOffset, out float bias, out float offset, out float primaryBias, out float primaryOffset)
        {
            int index = CascadeBands.CascadeIndex(r, cascades);
            float grow = CascadeBands.Grow(r, cascades, index, blend, true, farStart);
            bias = ownBias[index] + (nextBias[index] - ownBias[index]) * grow;
            offset = ownOffset[index] + (nextOffset[index] - ownOffset[index]) * grow;
            primaryBias = bias;
            primaryOffset = offset;
            float w = CascadeBands.BandWeight(r, cascades, index, blend);
            if (w > 0)
            {
                // 次のカスケードは、その始まりより手前なので grow = 0 (自分の値) です。
                bias += (ownBias[index + 1] - bias) * w;
                offset += (ownOffset[index + 1] - offset) * w;
            }
            if (index == cascades.Count - 1)
            {
                float f = CascadeBands.FarWeight(r, farStart, cascades[index]);
                if (r >= cascades[index]) f = 1;
                bias += (farBias - bias) * f;
                offset += (farOffset - offset) * f;
            }
        }

        [Fact]
        public void SlicesCoverRadialSelectionForEveryPreset()
        {
            float ratio = CascadeBands.MinForwardRatio(UserProjection);
            // 利用者の投影では、画面の隅の画素は、まっすぐな距離の 0.79 倍ほど前にあります。
            Assert.InRange(ratio, 0.78f, 0.79f);
            foreach (string quality in Qualities)
            {
                ShadowSettings settings = Preset(quality);
                IReadOnlyList<float> cascades = settings.CascadeDistances;
                float blend = settings.CascadeBlend;
                for (int i = 1; i < cascades.Count; i++)
                {
                    // カスケード i を引き始めるのは、前のカスケードの混ぜる帯の始まり (まっすぐな距離) からです。
                    float previous = cascades[i - 1];
                    float previousNear = i >= 2 ? cascades[i - 2] : 0;
                    float bandStart = previous - (previous - previousNear) * blend;
                    float near = CascadeBands.SliceNear(cascades, i, blend, UserProjection.Near, ratio);
                    Assert.True(near <= bandStart * 0.79f, $"{quality} cascade {i}: near {near} > 0.79 × {bandStart}");
                    Assert.True(near <= bandStart * ratio + 1e-4f);
                }
                // 奥側は、まっすぐな距離が奥の値より小さい画素は、視線の向きにもそれより手前です。
                Assert.True(ratio < 1);
            }
        }

        [Fact]
        public void TimeBasedRateMatchesAcrossFrameRates()
        {
            foreach (float perFrame in new[] { 0.03f, 0.04f, 0.08f, 0.25f })
            {
                float at60 = Follow(perFrame, 60);
                float at90 = Follow(perFrame, 90);
                float at30 = Follow(perFrame, 30);
                Assert.True(Math.Abs(at60 - at90) <= 0.01f * at60, $"{perFrame}: {at60} vs {at90}");
                Assert.True(Math.Abs(at60 - at30) <= 0.01f * at60, $"{perFrame}: {at60} vs {at30}");
            }
            // 60 fps では、1 フレームの割合はそのままです。
            Assert.Equal(0.03f, LightFollow.Rate(0.03f, 1f / 60), 5);
        }

        /// <summary>0 から 1 へ、fps フレーム (1 秒) のあいだ寄せた値です。</summary>
        private static float Follow(float perFrame, int fps)
        {
            float value = 0;
            float rate = LightFollow.Rate(perFrame, 1f / fps);
            for (int k = 0; k < fps; k++) value += (1 - value) * rate;
            return value;
        }

        [Fact]
        public void ComputedSunIsNotLatched()
        {
            Vector3 previous = Vector3.Normalize(new Vector3(0.3f, -0.8f, 0.5f));
            // 1° 動いた太陽です (固定する 3° より小さい)。
            Vector3 moved = Vector3.Normalize(Vector3.Transform(previous, Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(previous, Vector3.UnitY)), (float)(Math.PI / 180))));
            float hold = (float)Math.Cos(3 * Math.PI / 180);
            float settle = (float)Math.Cos(0.3 * Math.PI / 180);
            float rate = LightFollow.Rate(0.04f, 1f / 60);

            bool realigning = false;
            Vector3 computed = LightFollow.Step(previous, moved, true, hold, settle, rate, ref realigning);
            Assert.Equal(moved, computed);
            Assert.False(realigning);

            // BVE の路線の光は、3° までは前の向きのまま固定します。
            realigning = false;
            Vector3 route = LightFollow.Step(previous, moved, false, hold, settle, rate, ref realigning);
            Assert.Equal(previous, route);

            // 急に 5° 変わったときは、どちらも時間で合わせ直します。
            Vector3 axis = Vector3.Normalize(Vector3.Cross(previous, Vector3.UnitY));
            Vector3 jumped = Vector3.Normalize(Vector3.Transform(previous, Matrix4x4.CreateFromAxisAngle(axis, (float)(5 * Math.PI / 180))));
            realigning = false;
            Vector3 step = LightFollow.Step(previous, jumped, true, hold, settle, rate, ref realigning);
            Assert.True(realigning);
            Assert.True(Vector3.Dot(step, previous) > Vector3.Dot(jumped, previous));
        }
    }
}
