using System;
using System.Numerics;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 描く側がそのフレームに使う値 (HeadlightFrame と VehicleGlowPicker。車両の仕様 10.1・10.2) の試験です。
    /// 急行灯・標識灯・尾灯は灯の近くだけを照らすにじみで、前照灯は遠くまで広がるビームであることも確かめます。
    /// </summary>
    public class VehicleLightFrameTests : VehicleStateTestBase
    {
        /// <summary>京急新1000 の形の指定です (前照灯 2 灯、通過標識灯 2 灯はスイッチ、尾灯 2 灯)。数は形だけのものです。</summary>
        private const string Kq1000 =
            "Lamp \"前照灯\"{ Type = Headlight; Position = 1.05, 3.23, -0.62; Mirror = yes; Color = hid; }\n"
            + "Lamp \"通過標識灯\"{ Type = Marker; Position = 0.95, 1.38, -0.35; Mirror = yes; Lit = \"通過標識灯\", \"点灯\"; }\n"
            + "Lamp \"尾灯\"{ Type = Tail; Position = 0.8, 1.2, -0.3; Mirror = yes; }\n"
            + "DefineSwitch \"通過標識灯\"{ Entry = \"消灯\"; Entry = \"点灯\"; }\n";

        /// <summary>前を向いたカメラ (左手系、画角 90°) です。</summary>
        private static readonly CameraProjection Forward = new CameraProjection(1f, 1f, 0.1f, 2000f, 1f);

        /// <summary>既定の設定です (ShadowSettings.Default は呼ぶたびに作るので、確保の試験のために 1 つを使い回します)。</summary>
        private static readonly ShadowSettings Defaults = ShadowSettings.Default;

        /// <summary>目がレールから 2.6 m 上にいる、線路に沿ったカメラです。</summary>
        private static readonly Matrix4x4 Block = Matrix4x4.CreateTranslation(0, 2.6f, 0);

        private static VehicleIdentity WithCars(int cars)
        {
            VehicleIdentity identity = Identity();
            identity.Dimensions = new VehicleDimensions { CarLength = 18, CarCount = cars, HasViewPoint = true, ViewPointX = -0.8, ViewPointY = 2.6, ViewPointZ = -1.2 };
            return identity;
        }

        private sealed class Train
        {
            public VehicleLightState State;
            public VehicleLightOutputBuilder Builder;
            public VehicleOrigin Origin;

            public VehicleLightOutput Frame(VehicleLampChoice lamps = VehicleLampChoice.On, bool high = true, ShadowSettings settings = null)
            {
                State.Update(Input(null, high, lamps: lamps), null);
                Builder.Update(State, settings ?? Defaults);
                return Builder.Output;
            }

            public VehicleSpace Space(float cameraForward = 1f) => VehicleSpace.Create(true, Block, cameraForward, in Origin);
        }

        private static Train Make(string body, int cars = 2)
        {
            VehicleIdentity identity = WithCars(cars);
            VehicleLightPlan plan = Plan(body, out ProfileDiagnostics diag, null, identity);
            NoWarnings(diag);
            return new Train
            {
                State = new VehicleLightState(plan),
                Builder = new VehicleLightOutputBuilder(plan),
                Origin = VehicleOrigin.Resolve(plan, identity.Dimensions, Defaults),
            };
        }

        // ---- にじみの選び方 ------------------------------------------------------------

        [Fact]
        public void FrontGlowsAreChosenAndRearOnesBehindTheCameraAreDropped()
        {
            Train train = Make(Kq1000, cars: 2);
            VehicleLightOutput output = train.Frame();
            // 2 両 (36 m) なので、尾灯も点いています。
            Assert.Equal(4, output.GlowCount);
            Assert.Equal(4, train.Builder.DrawableGlowCount);

            VehicleSpace space = train.Space();
            var picker = new VehicleGlowPicker();
            int count = picker.Pick(in output, in space, Forward, 60f, 16);

            // 運転台の視点からは、前の端の通過標識灯 2 灯だけが視野にかかります (尾灯は 35 m 後ろで、届く範囲もカメラの後ろです)。
            Assert.Equal(2, count);
            Assert.Equal(2, picker.Count);
            int marker = LampIndex(train.State, "通過標識灯");
            int mirrored = LampIndex(train.State, "通過標識灯", mirrored: true);
            for (int i = 0; i < count; i++)
            {
                PickedGlow glow = picker[i];
                Assert.True(glow.Lamp == marker || glow.Lamp == mirrored);
                VehicleGlow source = output.Glows[glow.Lamp == marker ? 0 : 1];
                Assert.Equal(space.GlowPosition(in source), glow.Position);
                Assert.Equal(space.GlowAxis(in source), glow.Axis);
                Assert.Equal(source.Color, glow.Color);
                Assert.Equal(6f, glow.Range);
                Assert.Equal(1f, glow.HalfDistance);
            }
            // 運転士から見て右の灯 (x = +0.95) は、目 (中心線の 0.8 m 左) から 1.75 m 右です。
            PickedGlow right = picker[0].Lamp == marker ? picker[0] : picker[1];
            Assert.Equal(0.95f + 0.8f, right.Position.X, 4);
            Assert.Equal(1.2f - 0.35f, right.Position.Z, 4);
            Assert.Equal(1.38f - 2.6f, right.Position.Y, 4);

            // 後ろを向いたカメラからは、尾灯も見えます。
            var back = new CameraProjection(1f, 1f, 0.1f, 2000f, -1f);
            Assert.Equal(4, picker.Pick(in output, in space, back, 60f, 16));
        }

        [Fact]
        public void LongTrainsDoNotDrawTailLamps()
        {
            // 8 両 (144 m) では、後ろの端の灯を描きません (直線の近似が外れるため。決めたこと D7)。
            Train train = Make(Kq1000, cars: 8);
            Assert.Equal(2, train.Builder.DrawableGlowCount);
            VehicleLightOutput output = train.Frame();
            Assert.Equal(2, output.GlowCount);
            Assert.All(new[] { output.Glows[0], output.Glows[1] }, g => Assert.Equal(LampType.Marker, g.Type));

            // 描かない尾灯の光の絵は隠しません (代わりの光が無いのに絵だけ消さないため)。短い編成なら隠してよい組に入ります。
            Assert.Equal(ReplaceSet.Headlight | ReplaceSet.Marker | ReplaceSet.Always, train.State.Replaces);
            Train shortTrain = Make(Kq1000, cars: 2);
            shortTrain.Frame();
            Assert.Equal(ReplaceSet.Headlight | ReplaceSet.Marker | ReplaceSet.Tail | ReplaceSet.Always, shortTrain.State.Replaces);
            // 急行灯・尾灯を描かない設定 (LampsEnabled が偽) では、どちらも入りません。
            shortTrain.State.Update(Input(null, true, lamps: VehicleLampChoice.On, glows: false), null);
            Assert.Equal(ReplaceSet.Headlight | ReplaceSet.Always, shortTrain.State.Replaces);
        }

        [Fact]
        public void AtMostFourGlowsByScoreWithinTheLightCount()
        {
            Train train = Make(
                "Lamp \"a\"{ Type = Marker; Position = 0.9, 1.4, -0.3; Mirror = yes; Intensity = 0.2; }\n"
                + "Lamp \"b\"{ Type = Marker; Position = 0.6, 3.2, -0.3; Mirror = yes; Intensity = 0.6; }\n"
                + "Lamp \"c\"{ Type = Marker; Position = 1.2, 0.9, -0.3; Mirror = yes; Intensity = 0.4; }\n");
            VehicleLightOutput output = train.Frame();
            Assert.Equal(6, output.GlowCount);
            VehicleSpace space = train.Space();
            var picker = new VehicleGlowPicker();

            // 1 フレームに 4 灯までです。点数の大きい順 (明るい b、c の順) に並びます。
            Assert.Equal(VehicleGlowPicker.MaxPerFrame, picker.Pick(in output, in space, Forward, 60f, 16));
            for (int i = 1; i < picker.Count; i++) Assert.True(picker[i - 1].Score >= picker[i].Score);
            int b = LampIndex(train.State, "b"), bm = LampIndex(train.State, "b", true);
            int c = LampIndex(train.State, "c"), cm = LampIndex(train.State, "c", true);
            for (int i = 0; i < 4; i++)
            {
                int lamp = picker[i].Lamp;
                Assert.True(lamp == b || lamp == bm || lamp == c || lamp == cm);
            }

            // 利用者の LocalLightCount (重さのために減らした数) は超えません。
            Assert.Equal(2, picker.Pick(in output, in space, Forward, 60f, 2));
            Assert.Equal(0, picker.Pick(in output, in space, Forward, 60f, 0));
            // 消した灯は選びません。
            VehicleLightOutput off = train.Frame(VehicleLampChoice.Off);
            Assert.Equal(0, picker.Pick(in off, in space, Forward, 60f, 16));
            // 車両の灯火を使わない値 (None) には、にじみがありません。
            VehicleLightOutput none = VehicleLightOutput.None;
            Assert.Equal(0, picker.Pick(in none, in space, Forward, 60f, 16));
        }

        // ---- 光り方: にじみは灯の近くだけ、前照灯は遠くまでのビーム ------------------------------

        /// <summary>LocalLight.hlsl の点光源の式 (届く距離の窓 × 半分の距離 × 向きの項) を写したものです (面の向きの項は除きます)。</summary>
        private static float GlowAt(PickedGlow glow, Vector3 surface)
        {
            Vector3 toLight = glow.Position - surface;
            float distanceSquared = toLight.LengthSquared();
            float rangeSquared = glow.Range * glow.Range;
            if (distanceSquared >= rangeSquared) return 0;
            float window = 1 - distanceSquared / rangeSquared;
            window *= window;
            float halfSquared = glow.HalfDistance * glow.HalfDistance;
            float falloff = halfSquared / (halfSquared + distanceSquared) * window;
            Vector3 direction = toLight / (float)Math.Sqrt(Math.Max(distanceSquared, 1e-6f));
            return falloff * GlowCone.Shade(glow.Axis, direction);
        }

        [Fact]
        public void MarkerLampsGlowLocallyWhileHeadlightsReachFar()
        {
            Train train = Make(Kq1000, cars: 8);
            VehicleLightOutput output = train.Frame(high: true);
            VehicleSpace space = train.Space();
            var picker = new VehicleGlowPicker();
            Assert.Equal(2, picker.Pick(in output, in space, Forward, 60f, 16));
            PickedGlow glow = picker[0];

            // にじみは灯のすぐ前のレール面を照らし、数 m 先ではほとんど 0、届く距離 (6 m) の外では 0 です。
            Vector3 lamp = glow.Position;
            Vector3 railBelow = new Vector3(lamp.X, space.Rail, lamp.Z);
            float near = GlowAt(glow, railBelow + space.Forward * 1.5f);
            float middle = GlowAt(glow, railBelow + space.Forward * 4f);
            float far = GlowAt(glow, railBelow + space.Forward * 8f);
            Assert.True(near > 0.1f, $"灯の前 1.5 m: {near}");
            Assert.True(middle < near * 0.25f, $"灯の前 4 m: {middle}");
            Assert.Equal(0f, far);
            // 横と後ろへはほとんど広がりません (外側の角度 75° の外は 0)。
            Assert.Equal(0f, GlowAt(glow, lamp - space.Forward * 1f));
            Assert.Equal(0f, GlowAt(glow, lamp + space.Right * 2f - space.Forward * 0.2f));

            // 前照灯は円すいのビームで、届く距離は ini の HeadlightRange (ハイ) です。にじみの何十倍も先まで照らします。
            HeadlightFrame head = HeadlightFrame.From(in output, in space);
            Assert.Equal(2, head.Count);
            Assert.Equal(Defaults.HeadlightRange, head.Range);
            Assert.True(head.Range > glow.Range * 10);
            // 光軸はほぼ前で、外側の角度は内側より広い円すいです。
            Assert.True(Vector3.Dot(head.Direction, space.Forward) > 0.99f);
            Assert.True(head.OuterCos < head.InnerCos);
            // ロービームは下へ向けて手前を広めに照らし、届く距離はハイより短いです。
            HeadlightFrame low = HeadlightFrame.From(train.Frame(high: false), in space);
            Assert.True(low.Range < head.Range);
            Assert.True(low.InnerCos < head.InnerCos);
            Assert.True(Vector3.Dot(low.Direction, space.Up) < Vector3.Dot(head.Direction, space.Up));
        }

        [Fact]
        public void PickAndFrameDoNotAllocate()
        {
            Train train = Make(Kq1000, cars: 2);
            VehicleSpace space = train.Space();
            var picker = new VehicleGlowPicker();
            float sum = 0;
            for (int i = 0; i < 10; i++) sum += Use(train, picker, in space, i);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++) sum += Use(train, picker, in space, i);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.True(sum > 0);
        }

        private static float Use(Train train, VehicleGlowPicker picker, in VehicleSpace space, int i)
        {
            VehicleLightOutput output = train.Frame((i & 1) == 0 ? VehicleLampChoice.On : VehicleLampChoice.Vehicle, (i & 2) == 0);
            int count = picker.Pick(in output, in space, Forward, 60f, 16);
            HeadlightFrame head = HeadlightFrame.From(in output, in space);
            VehicleLightOutput ini = VehicleLightOutput.FromSettings(Defaults, (i & 2) == 0);
            HeadlightFrame plain = HeadlightFrame.From(in ini, in space);
            return count + head.SecondWeight + plain.Range;
        }
    }
}
