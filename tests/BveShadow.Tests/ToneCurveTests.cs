using System;
using System.IO;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>画面全体の絵作りのコントラストの曲線 (ColorGrade.hlsl と同じ式) の試験です。</summary>
    public class ToneCurveTests
    {
        private static readonly float[] Strengths = { 0.2f, 0.5f, 0.95f, 1.06f, 1.1f, 1.5f, 3f, 9f };

        [Fact]
        public void ContrastOneIsExactIdentity()
        {
            for (int i = 0; i <= 100; i++)
            {
                float x = i / 100f;
                Assert.Equal(x, ToneCurve.Contrast(x, 1f));
            }
            // 0〜1 の外は収めるだけです (前の工程で収めてあります)。
            Assert.Equal(0f, ToneCurve.Contrast(-0.2f, 1f));
            Assert.Equal(1f, ToneCurve.Contrast(1.3f, 1f));
        }

        [Fact]
        public void BlackWhiteAndMidGreyStay()
        {
            foreach (float c in Strengths)
            {
                Assert.Equal(0f, ToneCurve.Contrast(0f, c));
                Assert.Equal(1f, ToneCurve.Contrast(1f, c), 5);
                Assert.Equal(0.5f, ToneCurve.Contrast(0.5f, c), 5);
            }
        }

        [Fact]
        public void DarkTunnelIsNotCrushed()
        {
            // 晴れの天候 (コントラスト 1.06 倍) の暗いトンネル: 以前の (x − 0.5) × c + 0.5 では 0.048 が 0.021 まで沈みました。
            float old = (0.048f - 0.5f) * 1.06f + 0.5f;
            Assert.Equal(0.021f, old, 3);
            float y = ToneCurve.Contrast(0.048f, 1.06f);
            Assert.True(y > 0.039f && y < 0.048f, y.ToString());
            // プリセットの強めのコントラスト (1.1) でも、暗部は半分より多く残ります。
            Assert.True(ToneCurve.Contrast(0.048f, 1.1f) > 0.024f);
        }

        [Fact]
        public void CurveIsSymmetricAndMonotonic()
        {
            foreach (float c in Strengths)
            {
                float previous = -1;
                for (int i = 0; i <= 200; i++)
                {
                    float x = i / 200f;
                    float y = ToneCurve.Contrast(x, c);
                    Assert.InRange(y, 0f, 1f);
                    Assert.True(y >= previous - 1e-6f, $"c={c} x={x}");
                    Assert.True(Math.Abs(1 - y - ToneCurve.Contrast(1 - x, c)) < 1e-5f, $"c={c} x={x}");
                    previous = y;
                }
            }
        }

        [Fact]
        public void StrongerContrastSpreadsAwayFromMidGrey()
        {
            // c > 1 では中間より暗い所が暗く、明るい所が明るくなり、c < 1 では中間へ寄ります。
            Assert.True(ToneCurve.Contrast(0.3f, 1.5f) < 0.3f);
            Assert.True(ToneCurve.Contrast(0.7f, 1.5f) > 0.7f);
            Assert.True(ToneCurve.Contrast(0.3f, 0.7f) > 0.3f);
            Assert.True(ToneCurve.Contrast(0.7f, 0.7f) < 0.7f);
        }

        [Fact]
        public void ShaderUsesTheSameCurve()
        {
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ColorGrade.hlsl"));
            Assert.Contains("float Contrast(float x, float c)", source);
            Assert.Contains("toned = Contrast(toned, g_Tone.x * (1 + g_Curve.x * glare));", source);
            Assert.DoesNotContain("(toned - 0.5)", source);
        }
    }
}
