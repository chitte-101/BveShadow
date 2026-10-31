using System;
using System.Numerics;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>描く側へ渡す値 (VehicleLightOutput・VehicleLightOutputBuilder。車両の仕様 7.3・7.4・10 章) の試験です。</summary>
    public class VehicleLightOutputTests : VehicleStateTestBase
    {
        /// <summary>京急新1000 の形の指定です (前照灯 2 灯 HID、通過標識灯 2 灯はスイッチ、尾灯 2 灯)。数は形だけのものです。</summary>
        private const string Kq1000 =
            "Lamp \"前照灯\"{ Type = Headlight; Position = 1.05, 3.23, -0.62; Mirror = yes; Color = hid; }\n"
            + "Lamp \"通過標識灯\"{ Type = Marker; Position = 0.95, 1.38, -0.35; Mirror = yes; Lit = \"通過標識灯\", \"点灯\"; }\n"
            + "Lamp \"尾灯\"{ Type = Tail; Position = 0.8, 1.2, -0.3; Mirror = yes; }\n"
            + "DefineSwitch \"通過標識灯\"{ Entry = \"消灯\"; Entry = \"点灯\"; }\n";

        private static VehicleIdentity WithCars(int cars)
        {
            VehicleIdentity identity = Identity();
            identity.Dimensions = new VehicleDimensions { CarLength = 18, CarCount = cars, HasViewPoint = true, ViewPointX = -0.8, ViewPointY = 2.6, ViewPointZ = -1.2 };
            return identity;
        }

        private static (VehicleLightState, VehicleLightOutputBuilder) Make(string body, int cars = 8, ShadowSettings settings = null)
        {
            VehicleLightPlan plan = Plan(body, out ProfileDiagnostics diag, settings, WithCars(cars));
            NoWarnings(diag);
            return (new VehicleLightState(plan), new VehicleLightOutputBuilder(plan));
        }

        private static VehicleLightOutput Frame(VehicleLightState state, VehicleLightOutputBuilder builder, ShadowSettings settings, bool high = true,
            VehicleLampChoice lamps = VehicleLampChoice.Vehicle)
        {
            state.Update(Input(null, high, lamps: lamps), null);
            builder.Update(state, settings);
            return builder.Output;
        }

        [Fact]
        public void NoneKeepsTodaysDrawing()
        {
            VehicleLightOutput none = VehicleLightOutput.None;
            Assert.False(none.Active);
            Assert.NotNull(none.Glows);
            Assert.Equal(0, none.GlowCount);
            Assert.Equal(0, none.HeadCount);
        }

        [Fact]
        public void HeadlightColorFollowsTheIniThenTheVehicle()
        {
            var (state, builder) = Make(Kq1000);
            // auto (既定): 車両の Color (hid)。
            Assert.Equal(ColorTemperature.LampColor(4300), Frame(state, builder, ShadowSettings.Default).HeadColor);
            Assert.True(builder.HasWrittenHeadlightColor);
            // ini か TS HUD で色を選べば、そちらが勝ちます。
            Assert.Equal(ColorTemperature.LampColor(5700), Frame(state, builder, Settings("HeadlightColor = led")).HeadColor);
            Assert.Equal(ColorTemperature.LampColor(3400), Frame(state, builder, Settings("HeadlightColor = halogen")).HeadColor);
            Assert.Equal(ColorTemperature.LampColor(4300), Frame(state, builder, Settings("HeadlightColor = auto")).HeadColor);

            // 色を書いていない車両は、auto ならハロゲンです。
            var (plainState, plain) = Make("Lamp \"前照灯\"{ Type = Headlight; Position = 1, 3, -0.5; Mirror = yes; }");
            Assert.False(plain.HasWrittenHeadlightColor);
            Assert.Equal(ColorTemperature.LampColor(3400), Frame(plainState, plain, ShadowSettings.Default).HeadColor);
        }

        [Fact]
        public void MarkersFollowTheirSwitchAndTheSettings()
        {
            var (state, builder) = Make(Kq1000, cars: 2);
            int marker = LampIndex(state, "通過標識灯");

            // スイッチが「消灯」(Initial) の間は、尾灯だけです。
            VehicleLightOutput output = Frame(state, builder, ShadowSettings.Default);
            Assert.Equal(2, output.GlowCount);
            Assert.All(new[] { output.Glows[0], output.Glows[1] }, g => Assert.Equal(LampType.Tail, g.Type));

            // TS HUD の「点ける」は Lit を見ずに点けます。
            output = Frame(state, builder, ShadowSettings.Default, lamps: VehicleLampChoice.On);
            Assert.Equal(4, output.GlowCount);
            VehicleGlow first = output.Glows[0];
            Assert.Equal(marker, first.Lamp);
            Assert.Equal(new Vector3(0.95f, 1.38f, -0.35f), first.Position);
            Assert.Equal(new Vector3(-0.95f, 1.38f, -0.35f), output.Glows[1].Position);
            // 色は 6000 K × Intensity 0.3、円すいは 35° / 75°、届く距離 6 m と半分の距離 1.0 m です (仮の既定)。
            Assert.Equal(ColorTemperature.LampColor(6000) * 0.3f, first.Color);
            Assert.Equal(GlowCone.FromAngles(35, 75), first.Cone);
            Assert.Equal(6f, first.Range);
            Assert.Equal(1f, first.HalfDistance);
            Assert.Equal(LampEnd.Front, first.End);

            // TS HUD の「消す」と、ini の VehicleLamps = false では描きません。
            Assert.Equal(0, Frame(state, builder, ShadowSettings.Default, lamps: VehicleLampChoice.Off).GlowCount);
            Assert.Equal(0, Frame(state, builder, Settings("VehicleLamps = false"), lamps: VehicleLampChoice.On).GlowCount);
            // 前照灯はにじみの設定によりません。
            Assert.Equal(2, Frame(state, builder, Settings("VehicleLamps = false")).HeadCount);
        }

        [Fact]
        public void TailLampsAreDrawnOnlyOnShortTrains()
        {
            // 2 両 (36 m) なら後ろの端の灯を描き、8 両 (144 m) なら描きません (直線の近似が外れるため。決めたこと D7)。
            var (shortState, shortBuilder) = Make(Kq1000, cars: 2);
            Assert.True(shortBuilder.DrawsRearLamps);
            VehicleLightOutput output = Frame(shortState, shortBuilder, ShadowSettings.Default);
            Assert.Equal(2, output.GlowCount);
            Assert.Equal(LampEnd.Rear, output.Glows[0].End);
            // 尾灯の色は #FF2A10 × 0.25 です。
            Assert.Equal(new Vector3(1f, 0x2A / 255f, 0x10 / 255f) * 0.25f, output.Glows[0].Color);

            var (longState, longBuilder) = Make(Kq1000, cars: 8);
            Assert.False(longBuilder.DrawsRearLamps);
            Assert.Equal(0, Frame(longState, longBuilder, ShadowSettings.Default).GlowCount);

            // 編成の長さが分からない (ini の OwnTrainLength のまま) ときも描きません。
            VehicleLightPlan unknown = Plan(Kq1000, out _, null, Identity());
            Assert.False(new VehicleLightOutputBuilder(unknown).DrawsRearLamps);
        }

        [Fact]
        public void HeadlightsFollowTheStateAndTheirBeams()
        {
            // ハイのときだけ点く補助灯 (中央の上) を足した 3 灯です。
            var (state, builder) = Make(
                "Lamp \"前照灯\"{ Type = Headlight; Position = 1.05, 1.2, -0.3; Mirror = yes; }\n"
                + "Lamp \"補助灯\"{ Type = Headlight; Position = 0, 3.3, -0.1; Beams = High; Shadow = no; }\n"
                + "HeadlightState{ Subject = ats45; Off = 0; Low = 1; High = 2; }");

            state.Update(Input(PanelValues(45, 2)), null);
            builder.Update(state, ShadowSettings.Default);
            VehicleLightOutput high = builder.Output;
            Assert.Equal(HeadlightMode.High, high.Headlight);
            Assert.Equal(3, high.HeadlightLamps);
            Assert.Equal(2, high.HeadCount);
            // 上下に分けて、下の左右 2 灯の重心と上の 1 灯です。影マップは Shadow = yes の 2 灯の真ん中から描きます。
            Assert.Equal(new Vector3(0, 1.2f, -0.3f), high.HeadFirst);
            Assert.Equal(new Vector3(0, 3.3f, -0.1f), high.HeadSecond);
            Assert.True(high.HeadShadow);
            Assert.Equal(new Vector3(0, 1.2f, -0.3f), high.ShadowCenter);
            Assert.Equal(0.006f, high.BeamDrop);

            state.Update(Input(PanelValues(45, 1)), null);
            builder.Update(state, ShadowSettings.Default);
            VehicleLightOutput low = builder.Output;
            Assert.Equal(HeadlightMode.Low, low.Headlight);
            Assert.Equal(2, low.HeadlightLamps);
            Assert.Equal(new Vector3(1.05f, 1.2f, -0.3f), low.HeadFirst);
            Assert.Equal(new Vector3(-1.05f, 1.2f, -0.3f), low.HeadSecond);
            // ローの光軸は、点いている灯の高さ (1.2 m) から 35 m 先の高さ 0.5 m へ下ります (下限 0.02)。
            Assert.Equal(Math.Max(0.02f, (1.2f - 0.5f) / 35f), low.BeamDrop);
            Assert.Equal(ShadowSettings.Default.HeadlightAngle * 1.4f, low.BeamAngle);
            Assert.Equal(16f, low.BeamHalfDistance);
            Assert.Equal(0.8f, low.BeamIntensity);

            state.Update(Input(PanelValues(45, 0)), null);
            builder.Update(state, ShadowSettings.Default);
            VehicleLightOutput off = builder.Output;
            Assert.Equal(HeadlightMode.Off, off.Headlight);
            Assert.Equal(0, off.HeadCount);
            Assert.False(off.HeadlightLit);
            Assert.False(off.HeadShadow);
        }

        [Fact]
        public void WrittenBeamsReachTheOutput()
        {
            var (state, builder) = Make(
                "Lamp \"前照灯\"{ Type = Headlight; Position = 1, 3, -0.5; Mirror = yes; }\n"
                + "HighBeam{ Angle = 8; OuterAngle = 20; Range = 220; HalfDistance = 30; Intensity = 1.1; Pitch = -0.5; }");
            VehicleLightOutput output = Frame(state, builder, ShadowSettings.Default, high: true);
            Assert.Equal(8f, output.BeamAngle);
            Assert.Equal(20.0, output.BeamOuterAngle);
            Assert.Equal((float)Math.Cos(8f * Math.PI / 180), output.BeamInnerCos);
            Assert.Equal((float)Math.Cos(20.0 * Math.PI / 180), output.BeamOuterCos);
            Assert.Equal(220f, output.BeamRange);
            Assert.Equal(30f, output.BeamHalfDistance);
            Assert.Equal(1.1f, output.BeamIntensity, 6);
            Assert.Equal((float)Math.Tan(0.5 * Math.PI / 180), output.BeamDrop, 6);
        }

        [Fact]
        public void UpdateDoesNotAllocate()
        {
            var (state, builder) = Make(Kq1000 + "HeadlightState{ Subject = ats45; Low = 0; High = 1; }", cars: 2);
            int[] panel = PanelValues(45, 1);
            ShadowSettings settings = ShadowSettings.Default;
            ShadowSettings led = Settings("HeadlightColor = led", "VehicleLamps = false");
            for (int i = 0; i < 20; i++)
            {
                panel[45] = i & 1;
                state.Update(Input(panel, lamps: (VehicleLampChoice)(i % 3)), null);
                builder.Update(state, (i & 2) != 0 ? led : settings);
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            float sum = 0;
            for (int i = 0; i < 2000; i++)
            {
                panel[45] = i & 1;
                state.Update(Input(panel, lamps: (VehicleLampChoice)(i % 3)), null);
                builder.Update(state, (i & 2) != 0 ? led : settings);
                VehicleLightOutput output = builder.Output;
                sum += output.HeadSecondWeight + output.GlowCount;
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.True(sum > 0);
        }
    }
}
