using System;

using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>ChangeAlpha の値 (仕様 7.5.1) と、毎フレームの書き換えの決め方の試験です。</summary>
    public class MaterialAlphaTests : ProfileTestBase
    {
        private static AlphaInputs Inputs(float sunSin, float night = 0, float underground = 0)
            => new AlphaInputs { SunSin = sunSin, NightFactor = night, Underground = underground };

        [Fact]
        public void DayAlphaFollowsRailSimFormula()
        {
            // RailSim の CEnvPlugin と同じく clamp((sin(太陽の高さ) − NightThreshold) × 10, 0, 1) です。
            Assert.Equal(0.5f, MaterialAlpha.RailSimDay(0.05f, 0), 5);
            Assert.Equal(1f, MaterialAlpha.RailSimDay(0.2f, 0));
            Assert.Equal(0f, MaterialAlpha.RailSimDay(-0.1f, 0));
            Assert.Equal(0.5f, MaterialAlpha.RailSimDay(0.15f, 0.1f), 5);
            // 太陽の高さが分からなければ昼です。
            Assert.Equal(1f, MaterialAlpha.RailSimDay(float.NaN, 0));

            AlphaInputs dusk = Inputs(0.03f);
            Assert.Equal(0.3f, MaterialAlpha.Day(dusk, 0), 5);
            Assert.Equal(0.7f, MaterialAlpha.Night(dusk, 0), 5);
            Assert.Equal(1f, MaterialAlpha.Day(dusk, 0) + MaterialAlpha.Night(dusk, 0), 5);
        }

        [Fact]
        public void DarkRouteLightCountsAsNight()
        {
            // 昼の太陽でも、路線の光が暗ければ (夜の路線) 夜とみなします。DayAlpha は 1 − NightAlpha のままです。
            AlphaInputs inputs = Inputs(0.8f, night: 0.6f);
            Assert.Equal(0.6f, MaterialAlpha.Night(inputs, 0), 5);
            Assert.Equal(0.4f, MaterialAlpha.Day(inputs, 0), 5);

            // 夜の太陽では、路線の光が明るくても夜です。
            Assert.Equal(1f, MaterialAlpha.Night(Inputs(-0.5f, night: 0), 0));
        }

        [Fact]
        public void DarkAndTunnelAlphaUseUnderground()
        {
            AlphaInputs dayTunnel = Inputs(0.8f, underground: 1);
            Assert.Equal(0f, MaterialAlpha.Night(dayTunnel, 0));
            Assert.Equal(1f, MaterialAlpha.Dark(dayTunnel, 0));
            Assert.Equal(1f, MaterialAlpha.Tunnel(dayTunnel));

            AlphaInputs nightOutside = Inputs(-0.5f, underground: 0);
            Assert.Equal(1f, MaterialAlpha.Dark(nightOutside, 0));
            Assert.Equal(0f, MaterialAlpha.Tunnel(nightOutside));

            AlphaInputs portal = Inputs(0.8f, underground: 0.4f);
            Assert.Equal(0.4f, MaterialAlpha.Dark(portal, 0), 5);
            Assert.Equal(0.4f, MaterialAlpha.Evaluate(AlphaKind.TunnelAlpha, 0, 0, portal), 5);
            Assert.Equal(0.25f, MaterialAlpha.Evaluate(AlphaKind.Constant, 0.25f, 0, portal));
        }

        [Fact]
        public void UndergroundCombinesProbeWithZone()
        {
            // 区間の外 (K = 1、C = 0) は SunProbe の判定のままです。
            Assert.Equal(0f, MaterialAlpha.Underground(1, 1, 0));
            Assert.Equal(1f, MaterialAlpha.Underground(0, 1, 0));
            Assert.Equal(0.3f, MaterialAlpha.Underground(0.7f, 1, 0), 5);
            // Underground = yes (K = 0、C = 0) なら地上と判定しても地下、no (K = 0、C = 1) なら地上です。
            Assert.Equal(1f, MaterialAlpha.Underground(1, 0, 0));
            Assert.Equal(0f, MaterialAlpha.Underground(0, 0, 1));
            // ぼかしの途中 (yes を重み 0.5 で混ぜた: K = 0.5、C = 0) です。
            Assert.Equal(0.5f, MaterialAlpha.Underground(1, 0.5f, 0), 5);
        }

        [Fact]
        public void SunSinUsesEquinoxSun()
        {
            // 春分・秋分の南中の高さは 90° − 緯度です。
            float noon = MaterialAlpha.SunSin(12, 0, 35.7);
            Assert.Equal((float)Math.Sin((90 - 35.7) * Math.PI / 180), noon, 4);
            // 6 時と 18 時は地平線、真夜中は地平線の下です。
            Assert.Equal(0f, MaterialAlpha.SunSin(6, 0, 35.7), 4);
            Assert.Equal(0f, MaterialAlpha.SunSin(18, 0, 35.7), 4);
            Assert.True(MaterialAlpha.SunSin(0, 0, 35.7) < -0.5f);
            Assert.True(float.IsNaN(MaterialAlpha.SunSin(double.NaN, 0, 35.7)));
            // 夏至の太陽は、同じ 18 時でもまだ地平線の上です。
            Assert.True(MaterialAlpha.SunSin(18, 23.44, 35.7) > 0.05f);
        }

        [Fact]
        public void WritesOnlyVisibleChangesAndSnapsToEnds()
        {
            Assert.True(MaterialAlpha.ShouldWrite(float.NaN, 0.5f));
            Assert.False(MaterialAlpha.ShouldWrite(0.5f, 0.5f + 0.5f / 255f));
            Assert.True(MaterialAlpha.ShouldWrite(0.5f, 0.5f + 1f / 255f));
            // 0 と 1 には、差が小さくても必ず合わせます。
            Assert.True(MaterialAlpha.ShouldWrite(0.002f, 0f));
            Assert.True(MaterialAlpha.ShouldWrite(0.998f, 1f));
            Assert.False(MaterialAlpha.ShouldWrite(1f, 1f));
            Assert.False(MaterialAlpha.ShouldWrite(0f, 0f));
        }

        [Fact]
        public void StepReportsCrossingTheCastThreshold()
        {
            var rule = new AlphaRule(AlphaKind.NightAlpha, 0, 0);
            float written = float.NaN;

            Assert.True(MaterialAlpha.Step(rule, Inputs(0.5f), 0.5f, ref written, out bool crossed));
            Assert.True(crossed);
            Assert.Equal(0f, written);

            // 変わらなければ書きません。
            Assert.False(MaterialAlpha.Step(rule, Inputs(0.6f), 0.5f, ref written, out crossed));
            Assert.False(crossed);

            // 夕方に 0.3 まで: 書くが境はまたがない。0.7 まで: 境をまたぐ。
            Assert.True(MaterialAlpha.Step(rule, Inputs(0.07f), 0.5f, ref written, out crossed));
            Assert.Equal(0.3f, written, 5);
            Assert.False(crossed);
            Assert.True(MaterialAlpha.Step(rule, Inputs(0.03f), 0.5f, ref written, out crossed));
            Assert.True(crossed);
        }

        [Fact]
        public void SunsetWritesAboutOncePerVisibleStep()
        {
            // 16 時から 20 時まで 1 秒ずつ進めます (60 fps の 1 フレームより粗いが、書く回数は同じです)。
            var rule = new AlphaRule(AlphaKind.NightAlpha, 0, 0);
            float written = float.NaN;
            int writes = 0;
            for (int second = 0; second <= 4 * 3600; second++)
            {
                double hours = 16 + second / 3600.0;
                AlphaInputs inputs = Inputs(MaterialAlpha.SunSin(hours, 0, 35.7));
                if (MaterialAlpha.Step(rule, inputs, 0.5f, ref written, out _)) writes++;
            }
            // 0 から 1 まで 1/255 刻みなので、最初の 1 回を入れても 257 回以内です。最後は夜 (1) にそろいます。
            Assert.InRange(writes, 2, 257);
            Assert.Equal(1f, written);
        }

        [Fact]
        public void EvaluationDoesNotAllocate()
        {
            AlphaRule[] rules =
            {
                new AlphaRule(AlphaKind.DayAlpha, 0, 0.1f),
                new AlphaRule(AlphaKind.NightAlpha, 0, 0),
                new AlphaRule(AlphaKind.DarkAlpha, 0, 0),
                new AlphaRule(AlphaKind.TunnelAlpha, 0, 0),
                new AlphaRule(AlphaKind.Constant, 0.5f, 0),
            };
            var written = new float[rules.Length];
            for (int i = 0; i < written.Length; i++) written[i] = float.NaN;
            int count = 0;
            for (int i = 0; i < 100; i++) MaterialAlpha.Step(rules[i % rules.Length], Inputs(0), 0.5f, ref written[i % rules.Length], out _);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
            {
                AlphaInputs inputs = Inputs((float)Math.Sin(i * 0.001), (i % 100) / 100f, (i % 37) / 37f);
                int k = i % rules.Length;
                if (MaterialAlpha.Step(rules[k], inputs, 0.5f, ref written[k], out bool crossed) && crossed) count++;
            }
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.Equal(0, after - before);
            Assert.True(count > 0);
        }

        [Fact]
        public void RulesDescribeThemselves()
        {
            Assert.Equal("NightAlpha", new AlphaRule(AlphaKind.NightAlpha, 0, 0).ToString());
            Assert.Equal("DayAlpha (NightThreshold -0.2)", new AlphaRule(AlphaKind.DayAlpha, 0, -0.2f).ToString());
            Assert.Equal("0.75", new AlphaRule(AlphaKind.Constant, 0.75f, 0).ToString());
            Assert.Equal("DarkAlpha", new AlphaRule(AlphaKind.DarkAlpha, 0, 0.3f).ToString());
        }
    }
}
