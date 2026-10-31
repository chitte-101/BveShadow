using System;
using System.Linq;
using System.Numerics;

using BveShadow.Core;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>前照灯の群を 2 灯にまとめる BeamPacker (車両の仕様 10.1) の試験です。</summary>
    public class BeamPackerTests : VehicleTestBase
    {
        private static LampPlan Lamp(float x, float y, float z, float intensity = 1, bool shadow = true, Vector3? color = null, float gain = 1)
            => new LampPlan
            {
                Name = "前照灯",
                Type = LampType.Headlight,
                Position = new Vector3(x, y, z),
                Intensity = intensity,
                Shadow = shadow,
                ColorWritten = color.HasValue,
                Color = color ?? ColorTemperature.LampColor(3400),
                ColorGain = gain,
            };

        private static LampPlan Glow(float x, float y)
            => new LampPlan { Name = "標識灯", Type = LampType.Marker, Position = new Vector3(x, y, 0), Intensity = 0.3f, Color = Vector3.One };

        private static int All(int count) => (1 << count) - 1;

        private static void AssertNear(Vector3 expected, Vector3 actual)
            => Assert.True(Vector3.Distance(expected, actual) < 1e-5f, $"期待 {expected}、実際 {actual}");

        [Fact]
        public void NoLampIsOff()
        {
            var packer = new BeamPacker(new[] { Lamp(-1, 3, 0), Lamp(1, 3, 0) });
            BeamPack pack = packer.Pack(0);
            Assert.Equal(0, pack.Count);
            Assert.Equal(0, pack.LampCount);
            Assert.False(pack.HasShadow);
        }

        [Fact]
        public void OneLampIsThatLamp()
        {
            var packer = new BeamPacker(new[] { Lamp(0, 3.4f, -0.2f), Lamp(1, 3, 0) });
            BeamPack pack = packer.Pack(1);
            Assert.Equal(1, pack.Count);
            Assert.Equal(new Vector3(0, 3.4f, -0.2f), pack.First);
            Assert.Equal(0f, pack.SecondWeight);
            Assert.Equal(pack.First, pack.Center);
            Assert.Equal(pack.First, pack.ShadowCenter);
        }

        [Fact]
        public void TwoLampsStayAsTheyAreWithTheSecondWeight()
        {
            var packer = new BeamPacker(new[] { Lamp(1.05f, 3.23f, -0.62f), Lamp(-1.05f, 3.23f, -0.62f) });
            BeamPack pack = packer.Pack(All(2));
            Assert.Equal(2, pack.Count);
            Assert.Equal(new Vector3(1.05f, 3.23f, -0.62f), pack.First);
            Assert.Equal(new Vector3(-1.05f, 3.23f, -0.62f), pack.Second);
            // 左右対称の 2 灯は重み 0.5 で、lerp(b1, b2, 0.5) = (b1 + b2) / 2 なので今と同じ明るさです。
            Assert.Equal(0.5f, pack.SecondWeight);
            // 同じ高さ・同じ前後の灯の重心は、その値のままです (ビットまで)。
            Assert.Equal(3.23f, pack.Center.Y);
            Assert.Equal(-0.62f, pack.Center.Z);
            Assert.Equal(0f, pack.Center.X);

            // 重みが違えば、2 灯目の重みは w₂ / (w₁ + w₂) です。
            var weighted = new BeamPacker(new[] { Lamp(-1, 3, 0, 1.5f), Lamp(1, 3, 0, 0.5f) });
            BeamPack w = weighted.Pack(All(2));
            Assert.Equal(0.25f, w.SecondWeight);
            Assert.Equal(-0.5f, w.Center.X, 6);
        }

        [Fact]
        public void FourLampsSplitLeftAndRight()
        {
            // 4 灯式 (左右に 2 灯ずつ)。左右の重心にまとめ、重みを足します。
            var packer = new BeamPacker(new[]
            {
                Lamp(-1.1f, 3.2f, -0.6f), Lamp(-0.7f, 3.2f, -0.6f), Lamp(0.7f, 3.2f, -0.6f), Lamp(1.1f, 3.2f, -0.6f, 3f),
            });
            BeamPack pack = packer.Pack(All(4));
            Assert.Equal(4, pack.LampCount);
            Assert.Equal(2, pack.Count);
            AssertNear(new Vector3(-0.9f, 3.2f, -0.6f), pack.First);
            AssertNear(new Vector3((0.7f + 1.1f * 3) / 4, 3.2f, -0.6f), pack.Second);
            Assert.Equal(4f / 6f, pack.SecondWeight, 6);
            AssertNear(new Vector3((-1.1f - 0.7f + 0.7f + 3.3f) / 6, 3.2f, -0.6f), pack.Center);
        }

        [Fact]
        public void ThreeLampsAtDifferentHeightsSplitUpAndDown()
        {
            // 下の左右 2 灯と、上の中央 1 灯。上下の散らばりの方が大きいので、上下に分けます。
            var packer = new BeamPacker(new[] { Lamp(-0.9f, 1.2f, -0.3f), Lamp(0.9f, 1.2f, -0.3f), Lamp(0, 3.4f, -0.1f) });
            BeamPack pack = packer.Pack(All(3));
            Assert.Equal(2, pack.Count);
            AssertNear(new Vector3(0, 1.2f, -0.3f), pack.First);
            AssertNear(new Vector3(0, 3.4f, -0.1f), pack.Second);
            Assert.Equal(1f / 3f, pack.SecondWeight, 6);
            // AimAt の高さは、点いている灯の重み付きの高さです。
            Assert.Equal((1.2f * 2 + 3.4f) / 3, pack.Center.Y, 5);

            // 上の灯だけ消えれば、下の 2 灯そのままです。
            BeamPack low = packer.Pack(0b011);
            Assert.Equal(new Vector3(-0.9f, 1.2f, -0.3f), low.First);
            Assert.Equal(new Vector3(0.9f, 1.2f, -0.3f), low.Second);
        }

        [Fact]
        public void LampsOnlyApartFrontToBackBecomeOne()
        {
            var packer = new BeamPacker(new[] { Lamp(0, 3, -0.2f), Lamp(0, 3, -0.4f), Lamp(0, 3, -0.6f) });
            BeamPack pack = packer.Pack(All(3));
            Assert.Equal(1, pack.Count);
            AssertNear(new Vector3(0, 3, -0.4f), pack.First);
            Assert.Equal(0f, pack.SecondWeight);
        }

        [Fact]
        public void ColorIsTheWeightedAverageAndUnwrittenLampsUseTheIniColor()
        {
            Vector3 hid = ColorTemperature.LampColor(4300);
            Vector3 halogen = ColorTemperature.LampColor(3400);
            var packer = new BeamPacker(new[] { Lamp(-1, 3, 0, 1, true, hid), Lamp(1, 3, 0, 3) });
            BeamPack pack = packer.Pack(All(2));
            Assert.True(pack.ColorWritten);
            AssertNear((hid * 1 + halogen * 3) / 4, pack.ColorFor(halogen));

            // #AARRGGBB の AA は、その灯の明るさに掛かります。
            var dim = new BeamPacker(new[] { Lamp(-1, 3, 0, 1, true, Vector3.One, 0.5f), Lamp(1, 3, 0, 1, true, Vector3.One, 0.5f) });
            AssertNear(new Vector3(0.5f), dim.Pack(All(2)).ColorFor(halogen));

            // 色を書いた灯が無ければ、ini の色そのものです。
            var plain = new BeamPacker(new[] { Lamp(-1, 3, 0), Lamp(1, 3, 0) });
            Assert.False(plain.Pack(All(2)).ColorWritten);
            Assert.Equal(halogen, plain.Pack(All(2)).ColorFor(halogen));
        }

        [Fact]
        public void ShadowCenterUsesOnlyShadowLampsAndZeroIntensityLampsAreIgnored()
        {
            var packer = new BeamPacker(new[] { Lamp(-1, 3, 0), Lamp(1, 3, 0, 1, false), Lamp(0, 1, 0, 0) });
            BeamPack pack = packer.Pack(All(3));
            // 明るさ 0 の灯は点いていないものとして数えます。
            Assert.Equal(2, pack.LampCount);
            Assert.Equal(2, pack.Count);
            Assert.True(pack.HasShadow);
            Assert.Equal(new Vector3(-1, 3, 0), pack.ShadowCenter);
            Assert.Equal(new Vector3(0, 3, 0), pack.Center);

            var noShadow = new BeamPacker(new[] { Lamp(-1, 3, 0, 1, false) });
            Assert.False(noShadow.Pack(1).HasShadow);
        }

        [Fact]
        public void MaskUsesThePlanLampNumbersAndSkipsGlows()
        {
            // 計画の Lamps の番号のビット列を受け取ります。にじみの灯のビットは見ません。
            var packer = new BeamPacker(new[] { Glow(0.9f, 1.4f), Lamp(-1, 3, 0), Glow(-0.9f, 1.4f), Lamp(1, 3, 0) });
            Assert.Equal(2, packer.HeadlightCount);
            Assert.Equal(1, packer.LampIndex(0));
            Assert.Equal(3, packer.LampIndex(1));
            Assert.Equal(0, packer.Pack(0b0101).Count);
            Assert.Equal(new Vector3(1, 3, 0), packer.Pack(0b1000).First);
            Assert.Equal(2, packer.Pack(0b1111).Count);
        }

        [Fact]
        public void OnlyTheFirstEightHeadlightsAreUsed()
        {
            LampPlan[] lamps = Enumerable.Range(0, 10).Select(i => Lamp(i - 4.5f, 3, 0)).ToArray();
            var packer = new BeamPacker(lamps);
            Assert.Equal(8, packer.HeadlightCount);
            Assert.Equal(8, packer.Pack(All(10)).LampCount);
        }

        [Fact]
        public void PackRemembersCombinationsAndDoesNotAllocate()
        {
            var packer = new BeamPacker(new[] { Lamp(-1.1f, 3.2f, -0.6f), Lamp(-0.7f, 3.2f, -0.6f), Lamp(0.7f, 3.2f, -0.6f), Lamp(1.1f, 3.2f, -0.6f), Lamp(0, 1.2f, 0) });
            float sum = 0;
            for (int mask = 0; mask < 32; mask++) sum += packer.Pack(mask).SecondWeight;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++) sum += packer.Pack(i & 31).Center.Y;
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.False(float.IsNaN(sum));
            // 同じ組み合わせは同じ結果です。
            Assert.Equal(packer.Pack(0b10110), packer.Pack(0b10110));
        }
    }
}
