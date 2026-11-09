using System;
using System.Collections.Generic;
using System.Numerics;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>車両の座標をカメラの座標へ直す計算 (VehicleSpace・VehicleOrigin。車両の仕様 6 章) の試験です。</summary>
    public class VehicleSpaceTests : VehicleTestBase
    {
        /// <summary>京急新1000 の [ViewPoint] の形 (X −0.80、Y 2.60、Z −1.20) と、18 m × 8 両です。</summary>
        private static VehicleDimensions Kq1000 => new VehicleDimensions
        {
            CarLength = 18,
            CarCount = 8,
            HasViewPoint = true,
            ViewPointX = -0.80,
            ViewPointY = 2.60,
            ViewPointZ = -1.20,
        };

        private static VehicleIdentity IdentityWith(VehicleDimensions dimensions)
        {
            VehicleIdentity identity = Identity();
            identity.Dimensions = dimensions;
            return identity;
        }

        /// <summary>線路の向きに対してカメラを回し、目がレールから 2.6 m 上にいる BlockFromCamera (カメラ → ブロック、行ベクトル) です。</summary>
        private static Matrix4x4 Block(float yawDegrees, float pitchDegrees, float rollDegrees, Vector3 eyeInBlock)
        {
            // ブロック → カメラの回転の逆 (カメラ → ブロック) に、目のブロックでの位置を足します。
            Matrix4x4 rotation = Matrix4x4.CreateFromYawPitchRoll(yawDegrees * (float)Math.PI / 180, pitchDegrees * (float)Math.PI / 180, rollDegrees * (float)Math.PI / 180);
            return rotation * Matrix4x4.CreateTranslation(eyeInBlock);
        }

        private static readonly Matrix4x4[] Blocks =
        {
            Matrix4x4.CreateTranslation(0, 2.6f, 0),
            Block(12, -3, 0, new Vector3(0.4f, 2.7f, 105.25f)),
            Block(-35, 8, 1.5f, new Vector3(-3.1f, 3.05f, 12.5f)),
            // 安定空間の Z がカメラの後ろを向いているとき (前を反転して進行方向へそろえます)。
            Block(180, 2, 0, new Vector3(0, 2.6f, -40)),
        };

        // ---- 今の式と同じ (VehicleOrigin = ini、指定の無い車両) ------------------------------

        /// <summary>今の LocalLights.cs (RenderLocalLights の前照灯の部分) をそのまま写した式です。比べるためだけに使います。</summary>
        private struct TodayHeadlights
        {
            public Vector3 Center, First, Second, Direction;
            public bool TwoLamps;
            public float Angle, Range, Drop, Intensity, Inner, Outer, HalfDistance;
            public Vector3 Color;

            public static TodayHeadlights Compute(ShadowSettings settings, bool highBeam, bool stable, Matrix4x4 m, float projectionForward)
            {
                Vector3 right = Vector3.UnitX, up = Vector3.UnitY, forward = new Vector3(0, 0, projectionForward);
                float rail = -2.6f;
                if (stable)
                {
                    right = Vector3.Normalize(new Vector3(m.M11, m.M21, m.M31));
                    up = Vector3.Normalize(new Vector3(m.M12, m.M22, m.M32));
                    forward = Vector3.Normalize(new Vector3(m.M13, m.M23, m.M33));
                    if (Vector3.Dot(forward, new Vector3(0, 0, projectionForward)) < 0) forward = -forward;
                    rail = -m.Translation.Y;
                }
                Vector3 headPosition = up * (rail + settings.HeadlightHeight) + forward * (settings.OwnTrainNose + 0.3f);
                Vector3 halfSpacing = right * (settings.HeadlightSpacing * 0.5f);
                bool twoLamps = settings.HeadlightSpacing > 0.05f;

                float angle = highBeam ? settings.HeadlightAngle : settings.HeadlightAngle * 1.4f;
                float headRange = highBeam ? settings.HeadlightRange : settings.HeadlightRange * 0.45f;
                float drop = highBeam ? 0.006f : Math.Max(0.02f, (settings.HeadlightHeight - 0.5f) / 35f);
                float beamIntensity = highBeam ? 1f : 0.8f;
                return new TodayHeadlights
                {
                    Center = headPosition,
                    First = twoLamps ? headPosition - halfSpacing : headPosition,
                    Second = headPosition + halfSpacing,
                    TwoLamps = twoLamps,
                    Direction = Vector3.Normalize(forward - up * drop),
                    Angle = angle,
                    Range = headRange,
                    Drop = drop,
                    Intensity = beamIntensity,
                    Inner = (float)Math.Cos(angle * Math.PI / 180),
                    Outer = (float)Math.Cos(Math.Min(85, angle * 2.4) * Math.PI / 180),
                    HalfDistance = highBeam ? 26f : 16f,
                    Color = ColorTemperature.LampColor(settings.HeadlightKelvin),
                };
            }
        }

        /// <summary>VehicleSpace と BeamPacker と VehicleLightOutputBuilder で、今と同じ前照灯を組み立てます。</summary>
        private static void AssertSameAsToday(ShadowSettings settings, VehicleLightPlan plan, VehicleOrigin origin, bool stable, Matrix4x4 m, float projectionForward, bool highBeam)
        {
            TodayHeadlights today = TodayHeadlights.Compute(settings, highBeam, stable, m, projectionForward);

            var state = new VehicleLightState(plan);
            state.Update(new VehicleStateInput { BveShadowHigh = highBeam }, null);
            var builder = new VehicleLightOutputBuilder(plan);
            builder.Update(state, settings);
            VehicleLightOutput output = builder.Output;
            VehicleSpace space = VehicleSpace.Create(stable, in m, projectionForward, in origin);

            // float のビットまで同じです (Assert.Equal は Vector3 の Equals で、成分ごとに == で比べます)。
            Assert.Equal(today.Center, space.FrontPoint(output.HeadCenter));
            Assert.Equal(today.Center, space.FrontPoint(output.ShadowCenter));
            Assert.Equal(today.First, space.FrontPoint(output.HeadFirst));
            if (today.TwoLamps) Assert.Equal(today.Second, space.FrontPoint(output.HeadSecond));
            Assert.Equal(today.TwoLamps ? 2 : 1, output.HeadCount);
            Assert.Equal(today.TwoLamps ? 0.5f : 0f, output.HeadSecondWeight);
            Assert.True(output.HeadShadow);
            Assert.Equal(today.Drop, output.BeamDrop);
            Assert.Equal(today.Direction, space.BeamAxis(output.BeamDrop));
            Assert.Equal(today.Angle, output.BeamAngle);
            Assert.Equal(today.Range, output.BeamRange);
            Assert.Equal(today.Intensity, output.BeamIntensity);
            Assert.Equal(today.Inner, output.BeamInnerCos);
            Assert.Equal(today.Outer, output.BeamOuterCos);
            Assert.Equal(today.HalfDistance, output.BeamHalfDistance);
            Assert.Equal(today.Color, output.HeadColor);
            Assert.Equal(highBeam, output.HighBeam);
            Assert.Equal(0, output.GlowCount);
        }

        [Fact]
        public void WithoutProfilesTheHeadlightsAreBitForBitTodays()
        {
            var settingsList = new List<ShadowSettings>
            {
                ShadowSettings.Default,
                Settings("HeadlightSpacing = 1.6", "HeadlightHeight = 3.05", "OwnTrainNose = 1.3", "HeadlightAngle = 12", "HeadlightRange = 210", "HeadlightColor = led"),
                Settings("HeadlightSpacing = 0", "HeadlightHeight = 0.4"),
                Settings("HeadlightSpacing = 2.9", "OwnTrainNose = -0.7", "HeadlightColor = 4100"),
            };
            foreach (ShadowSettings settings in settingsList)
            {
                // 指定もプリセットも無い車両の計画です。[ViewPoint] が読めても、VehicleOrigin = auto は今までどおり ini から置きます。
                VehicleLightPlan plan = VehicleLightPlan.Build(new VehicleProfileFile[0], IdentityWith(Kq1000), settings, new ProfileDiagnostics());
                VehicleOrigin origin = VehicleOrigin.Resolve(plan, Kq1000, settings);
                Assert.Equal(VehicleOriginSource.Ini, origin.Source);
                Assert.Equal(settings.OwnTrainNose, origin.EyeToFront);
                Assert.Equal(0f, origin.EyeOffset);

                foreach (bool high in new[] { true, false })
                {
                    foreach (Matrix4x4 m in Blocks)
                    {
                        AssertSameAsToday(settings, plan, origin, true, m, 1f, high);
                        AssertSameAsToday(settings, plan, origin, true, m, -1f, high);
                    }
                    // 地面に固定した座標系が取れないフレーム (カメラの軸、レールは 2.6 m 下) も同じです。
                    AssertSameAsToday(settings, plan, origin, false, Matrix4x4.Identity, 1f, high);
                    AssertSameAsToday(settings, plan, origin, false, Matrix4x4.Identity, -1f, high);
                    // VehicleProfile = off (計画を作らない) の原点も、今と同じです。
                    AssertSameAsToday(settings, plan, VehicleOrigin.FromSettings(settings), true, Blocks[1], 1f, high);
                }
            }
        }

        /// <summary>描く側 (LocalLights) が使う 1 フレームの値 (HeadlightFrame) を、今の式の値と比べます。影マップの画角も今の式のままです。</summary>
        private static void AssertFrameIsToday(TodayHeadlights today, HeadlightFrame frame, float angle)
        {
            Assert.Equal(today.TwoLamps ? 2 : 1, frame.Count);
            Assert.Equal(today.First, frame.First);
            if (today.TwoLamps) Assert.Equal(today.Second, frame.Second);
            Assert.Equal(today.TwoLamps ? 0.5f : 0f, frame.SecondWeight);
            Assert.Equal(today.Center, frame.Center);
            Assert.True(frame.Shadow);
            Assert.Equal(today.Center, frame.ShadowCenter);
            Assert.Equal(today.Direction, frame.Direction);
            Assert.Equal(today.Inner, frame.InnerCos);
            Assert.Equal(today.Outer, frame.OuterCos);
            Assert.Equal(today.Range, frame.Range);
            Assert.Equal(today.HalfDistance, frame.HalfDistance);
            Assert.Equal(today.Intensity, frame.Intensity);
            Assert.Equal(today.Color, frame.Color);
            // 今の RenderHeadlightShadow に渡していた画角 (angle * 2.4f) と、1 テクセルの大きさの画角 (2.0 * angle * 2.4) です。
            Assert.Equal(angle * 2.4f, frame.SpotOuterAngle);
            Assert.Equal(2.0 * angle * 2.4, frame.SpotTexelAngle);
        }

        [Fact]
        public void IniFrameIsBitForBitTodays()
        {
            // 車両の指定を使わないフレーム (Renderer.Vehicle が None) は、VehicleLightOutput.FromSettings と ini の原点で描きます。
            var settingsList = new List<ShadowSettings>
            {
                ShadowSettings.Default,
                Settings("HeadlightSpacing = 1.6", "HeadlightHeight = 3.05", "OwnTrainNose = 1.3", "HeadlightAngle = 12", "HeadlightRange = 210", "HeadlightColor = led"),
                Settings("HeadlightSpacing = 0", "HeadlightHeight = 0.4"),
                Settings("HeadlightSpacing = 2.9", "OwnTrainNose = -0.7", "HeadlightColor = 4100", "HeadlightAngle = 40"),
            };
            foreach (ShadowSettings settings in settingsList)
            {
                VehicleOrigin origin = VehicleOrigin.FromSettings(settings);
                foreach (bool high in new[] { true, false })
                {
                    VehicleLightOutput output = VehicleLightOutput.FromSettings(settings, high);
                    Assert.False(output.Active);
                    Assert.Equal(0, output.GlowCount);
                    float angle = high ? settings.HeadlightAngle : settings.HeadlightAngle * 1.4f;
                    foreach (Matrix4x4 m in Blocks)
                    {
                        foreach (float forward in new[] { 1f, -1f })
                        {
                            TodayHeadlights today = TodayHeadlights.Compute(settings, high, true, m, forward);
                            AssertFrameIsToday(today, HeadlightFrame.From(in output, VehicleSpace.Create(true, in m, forward, in origin)), angle);
                        }
                    }
                    TodayHeadlights loose = TodayHeadlights.Compute(settings, high, false, Matrix4x4.Identity, 1f);
                    AssertFrameIsToday(loose, HeadlightFrame.From(in output, VehicleSpace.Create(false, Matrix4x4.Identity, 1f, in origin)), angle);
                }
            }
        }

        [Fact]
        public void PresetFrameKeepsTodaysHeadlights()
        {
            // 前照灯の位置を書かない指定 (C-ATS のプリセットのように、状態と HidePanel だけのもの) では、ini から作った暗黙の前照灯を車両の値として描きます。
            // それでも位置・ビーム・影マップの画角は今と同じです (ここでは、ファイルの無い計画を車両の値の道筋で描いて確かめます)。
            ShadowSettings settings = Settings("HeadlightSpacing = 1.6", "HeadlightHeight = 3.05", "OwnTrainNose = 1.3");
            VehicleLightPlan plan = VehicleLightPlan.Build(new VehicleProfileFile[0], IdentityWith(Kq1000), settings, new ProfileDiagnostics());
            VehicleOrigin origin = VehicleOrigin.Resolve(plan, Kq1000, settings);
            var state = new VehicleLightState(plan);
            var builder = new VehicleLightOutputBuilder(plan);
            foreach (bool high in new[] { true, false })
            {
                state.Update(new VehicleStateInput { BveShadowHigh = high }, null);
                builder.Update(state, settings);
                VehicleLightOutput output = builder.Output;
                Assert.True(output.Active);
                float angle = high ? settings.HeadlightAngle : settings.HeadlightAngle * 1.4f;
                foreach (Matrix4x4 m in Blocks)
                {
                    TodayHeadlights today = TodayHeadlights.Compute(settings, high, true, m, 1f);
                    AssertFrameIsToday(today, HeadlightFrame.From(in output, VehicleSpace.Create(true, in m, 1f, in origin)), angle);
                }
            }
        }

        [Fact]
        public void WrittenOuterAngleWidensTheSpotMap()
        {
            // 光の縁 (OuterAngle) を Angle × 2.4 より広く書いたときだけ、影マップの画角を縁まで広げます。
            VehicleLightPlan plan = Plan("Lamp \"前照灯\"{ Type = Headlight; Position = 1, 3, -0.5; Mirror = yes; }\nHighBeam{ Angle = 8; OuterAngle = 30; }",
                out _, null, IdentityWith(Kq1000));
            var state = new VehicleLightState(plan);
            var builder = new VehicleLightOutputBuilder(plan);
            state.Update(new VehicleStateInput { BveShadowHigh = true }, null);
            builder.Update(state, ShadowSettings.Default);
            VehicleOrigin origin = VehicleOrigin.Resolve(plan, Kq1000, ShadowSettings.Default);
            HeadlightFrame frame = HeadlightFrame.From(builder.Output, VehicleSpace.Create(true, Blocks[0], 1f, in origin));
            Assert.Equal(30f, frame.SpotOuterAngle);
            Assert.Equal(60.0, frame.SpotTexelAngle);
            Assert.Equal((float)Math.Cos(30 * Math.PI / 180), frame.OuterCos);

            // 狭く書いたときは、今と同じ Angle × 2.4 です。
            VehicleLightPlan narrow = Plan("Lamp \"前照灯\"{ Type = Headlight; Position = 1, 3, -0.5; Mirror = yes; }\nHighBeam{ Angle = 8; OuterAngle = 12; }",
                out _, null, IdentityWith(Kq1000));
            var narrowState = new VehicleLightState(narrow);
            var narrowBuilder = new VehicleLightOutputBuilder(narrow);
            narrowState.Update(new VehicleStateInput { BveShadowHigh = true }, null);
            narrowBuilder.Update(narrowState, ShadowSettings.Default);
            HeadlightFrame narrowFrame = HeadlightFrame.From(narrowBuilder.Output, VehicleSpace.Create(true, Blocks[0], 1f, in origin));
            Assert.Equal(8f * 2.4f, narrowFrame.SpotOuterAngle);
            Assert.Equal(2.0 * 8f * 2.4, narrowFrame.SpotTexelAngle);
        }

        [Fact]
        public void IniOriginKeepsTodaysPlaceEvenWithAProfile()
        {
            // 指定があっても、VehicleOrigin = ini なら、暗黙の前照灯は今と同じ所です。
            ShadowSettings settings = Settings("VehicleOrigin = ini");
            VehicleLightPlan plan = Plan("Lamp \"通過標識灯\"{ Type = Marker; Position = 0.95, 1.38, -0.2; Mirror = yes; }", out _, settings, IdentityWith(Kq1000));
            Assert.True(plan.UsesProfile);
            Assert.True(plan.ImplicitHeadlight);
            VehicleOrigin origin = VehicleOrigin.Resolve(plan, Kq1000, settings);
            Assert.Equal(VehicleOriginSource.Ini, origin.Source);

            foreach (Matrix4x4 m in Blocks)
            {
                TodayHeadlights today = TodayHeadlights.Compute(settings, true, true, m, 1f);
                var builder = new VehicleLightOutputBuilder(plan);
                var state = new VehicleLightState(plan);
                state.Update(new VehicleStateInput { BveShadowHigh = true }, null);
                builder.Update(state, settings);
                VehicleSpace space = VehicleSpace.Create(true, in m, 1f, in origin);
                Assert.Equal(today.First, space.FrontPoint(builder.Output.HeadFirst));
                Assert.Equal(today.Second, space.FrontPoint(builder.Output.HeadSecond));
                Assert.Equal(today.Center, space.FrontPoint(builder.Output.HeadCenter));
            }
        }

        [Fact]
        public void OwnTrainBoxIsBitForBitTodays()
        {
            ShadowSettings settings = Settings("OwnTrainNose = 1.7", "OwnTrainWidth = 2.8", "OwnTrainHeight = 3.9", "OwnTrainLength = 21");
            VehicleOrigin origin = VehicleOrigin.FromSettings(settings);
            foreach (Matrix4x4 m in Blocks)
            {
                // 今の ShadowRenderer.UpdateOwnTrainGeometry の式です。
                Vector3 right = Vector3.Normalize(new Vector3(m.M11, m.M21, m.M31));
                Vector3 up = Vector3.Normalize(new Vector3(m.M12, m.M22, m.M32));
                Vector3 forward = Vector3.Normalize(new Vector3(m.M13, m.M23, m.M33));
                if (Vector3.Dot(forward, new Vector3(0, 0, 1)) < 0) forward = -forward;
                float rail = -m.Translation.Y;
                float x1 = settings.OwnTrainWidth * 0.5f, x0 = -x1;
                float y0 = rail + 0.45f, y1 = rail + settings.OwnTrainHeight;
                float z1 = settings.OwnTrainNose, z0 = z1 - settings.OwnTrainLength;
                Vector3 Today(float x, float y, float z) => right * x + up * y + forward * z;

                VehicleSpace space = VehicleSpace.Create(true, in m, 1f, in origin);
                float w = origin.BoxWidth * 0.5f;
                Assert.Equal(Today(x0, y0, z0), space.BoxCorner(-w, 0.45f, -origin.BoxLength));
                Assert.Equal(Today(x1, y0, z0), space.BoxCorner(w, 0.45f, -origin.BoxLength));
                Assert.Equal(Today(x1, y1, z0), space.BoxCorner(w, origin.BoxHeight, -origin.BoxLength));
                Assert.Equal(Today(x0, y1, z1), space.BoxCorner(-w, origin.BoxHeight, 0));
                Assert.Equal(Today(x1, y0, z1), space.BoxCorner(w, 0.45f, 0));
            }
        }

        // ---- [ViewPoint] から置く ----------------------------------------------------------

        [Fact]
        public void Kq1000HeadlightsAreSymmetricAboutTheCenterLine()
        {
            // e_x = −0.8 (目は中心線の 0.8 m 左)、e_z = 1.2 (前の端は目の 1.2 m 前)。
            VehicleLightPlan plan = Plan("Lamp \"前照灯\"{ Type = Headlight; Position = 1.05, 3.23, -0.62; Mirror = yes; Color = hid; }", out _, null, IdentityWith(Kq1000));
            VehicleOrigin origin = VehicleOrigin.Resolve(plan, Kq1000, ShadowSettings.Default);
            Assert.Equal(VehicleOriginSource.ViewPoint, origin.Source);
            Assert.Equal(1.2f, origin.EyeToFront, 6);
            Assert.Equal(-0.8f, origin.EyeOffset, 6);
            Assert.Equal(144f, origin.TrainLength);
            Assert.Equal("前の端は目の 1.20 m 前、中心線は目の 0.80 m 右 (VehicleOrigin = auto: viewpoint)", origin.Describe("auto"));

            var builder = new VehicleLightOutputBuilder(plan);
            var state = new VehicleLightState(plan);
            state.Update(new VehicleStateInput { BveShadowHigh = true }, null);
            builder.Update(state, ShadowSettings.Default);
            VehicleLightOutput output = builder.Output;
            Assert.Equal(2, output.HeadCount);
            Assert.Equal(0.5f, output.HeadSecondWeight);

            foreach (Matrix4x4 m in Blocks)
            {
                VehicleSpace space = VehicleSpace.Create(true, in m, 1f, in origin);
                Vector3 a = space.FrontPoint(output.HeadFirst);
                Vector3 b = space.FrontPoint(output.HeadSecond);
                Vector3 centerLine = space.FrontPoint(new Vector3(0, 3.23f, -0.62f));
                // 2 灯の真ん中は車体の中心線の上で、中心線は目の 0.8 m 右です。
                AssertNear(centerLine, (a + b) * 0.5f);
                Assert.Equal(0.8f, Vector3.Dot(centerLine, space.Right), 4);
                Assert.Equal(1.05f + 0.8f, Vector3.Dot(a, space.Right), 4);
                Assert.Equal(-1.05f + 0.8f, Vector3.Dot(b, space.Right), 4);
                // 前後は目から 1.2 − 0.62 = 0.58 m 前、高さはレールから 3.23 m です。
                Assert.Equal(0.58f, Vector3.Dot(a, space.Forward), 4);
                Assert.Equal(3.23f + space.Rail, Vector3.Dot(a, space.Up), 4);
                // 重心も中心線の上です。
                AssertNear(centerLine, space.FrontPoint(output.HeadCenter));
            }
        }

        [Fact]
        public void RotatedCameraPutsTheLampAtTheSameBlockPlace()
        {
            // カメラを回しても、灯はブロックの座標で同じ所 (線路に沿った軸) にあります。
            var origin = new VehicleOrigin { EyeToFront = 1.2f, EyeOffset = -0.8f, TrainLength = 144f };
            var lamp = new Vector3(1.05f, 3.23f, -0.62f);
            foreach (Matrix4x4 m in Blocks)
            {
                VehicleSpace space = VehicleSpace.Create(true, in m, 1f, in origin);
                Vector3 block = Vector3.Transform(space.FrontPoint(lamp), m);
                Vector3 eye = m.Translation;
                // ブロックの Z がカメラの後ろを向いていれば、前は −Z です (今の式と同じく、右はブロックの X のままです)。
                float along = Vector3.Dot(Vector3.Normalize(new Vector3(m.M13, m.M23, m.M33)), new Vector3(0, 0, 1)) < 0 ? -1 : 1;
                Assert.Equal(lamp.Y, block.Y, 3);
                Assert.Equal(lamp.X - origin.EyeOffset, block.X - eye.X, 3);
                Assert.Equal(along * (origin.EyeToFront + lamp.Z), block.Z - eye.Z, 3);
            }
        }

        [Fact]
        public void RearLampsAreMirroredAtTheLastCar()
        {
            // 後ろの端の座標は「後ろの運転台に立って外を向いたとき」です。同じ数を書けば、編成の反対の端の同じ所です。
            var origin = new VehicleOrigin { EyeToFront = 1.2f, EyeOffset = -0.8f, TrainLength = 36f };
            VehicleSpace space = VehicleSpace.Create(true, Matrix4x4.CreateTranslation(0, 2.6f, 0), 1f, in origin);
            var lamp = new Vector3(0.8f, 1.2f, -0.3f);

            Vector3 rear = space.RearPoint(lamp);
            // カメラの座標: 右 = −(x + e_x)、上 = レール + y、前 = −(L − e_z + z)。
            AssertNear(new Vector3(-(0.8f - 0.8f), -2.6f + 1.2f, -(36f - 1.2f - 0.3f)), rear);
            Assert.Equal(space.RearPoint(lamp), space.Point(LampEnd.Rear, lamp));
            Assert.Equal(space.FrontPoint(lamp), space.Point(LampEnd.Front, lamp));

            // 前の端の同じ灯と後ろの端の灯の真ん中は、編成の真ん中の中心線の上です。
            Vector3 middle = (space.FrontPoint(lamp) + rear) * 0.5f;
            Assert.Equal(-origin.EyeOffset, middle.X, 4);
            Assert.Equal(origin.EyeToFront - origin.TrainLength / 2, middle.Z, 4);

            // 外向きの向き (0, 0, 1) は、後ろの端では後ろ向き、右へ振った向きは前の端の左へ振った向きです。
            AssertNear(-space.Forward, space.Direction(LampEnd.Rear, Vector3.UnitZ));
            AssertNear(space.Forward, space.Direction(LampEnd.Front, Vector3.UnitZ));
            Vector3 rightRear = space.Direction(LampEnd.Rear, Vector3.Normalize(new Vector3(1, 0, 1)));
            AssertNear(Vector3.Normalize(new Vector3(-1, 0, -1)), rightRear);
        }

        [Fact]
        public void OriginFollowsTheIniModeAndTheWrittenCarValues()
        {
            VehicleLightPlan none = VehicleLightPlan.Build(new VehicleProfileFile[0], IdentityWith(Kq1000), ShadowSettings.Default, new ProfileDiagnostics());
            VehicleLightPlan profile = Plan("Lamp \"a\"{ Type = Marker; Position = 0.9, 1.4, 0; }", out _, null, IdentityWith(Kq1000));

            // auto: 指定 (プリセットを除く) があれば [ViewPoint]、無ければ ini です。
            Assert.Equal(VehicleOriginSource.Ini, VehicleOrigin.Resolve(none, Kq1000, ShadowSettings.Default).Source);
            Assert.Equal(VehicleOriginSource.ViewPoint, VehicleOrigin.Resolve(profile, Kq1000, ShadowSettings.Default).Source);
            // viewpoint: 指定が無くても [ViewPoint] です。
            VehicleOrigin viewPoint = VehicleOrigin.Resolve(none, Kq1000, Settings("VehicleOrigin = viewpoint"));
            Assert.Equal(VehicleOriginSource.ViewPoint, viewPoint.Source);
            Assert.Equal(1.2f, viewPoint.EyeToFront, 6);
            Assert.Equal(-0.8f, viewPoint.EyeOffset, 6);
            // 指定の無い車両では、変わるのは前の端と中心線だけで、自車の影の箱の寸法は ini のままです (描き始めにこの原点を TrainOrigin に渡します)。
            VehicleOrigin iniBox = VehicleOrigin.FromSettings(Settings("VehicleOrigin = viewpoint"));
            Assert.Equal(iniBox.BoxWidth, viewPoint.BoxWidth);
            Assert.Equal(iniBox.BoxHeight, viewPoint.BoxHeight);
            Assert.Equal(iniBox.BoxLength, viewPoint.BoxLength);
            // ini: 指定があっても ini です。
            VehicleOrigin ini = VehicleOrigin.Resolve(profile, Kq1000, Settings("VehicleOrigin = ini", "OwnTrainNose = 1.8"));
            Assert.Equal(VehicleOriginSource.Ini, ini.Source);
            Assert.Equal(1.8f, ini.EyeToFront);
            Assert.Equal(0f, ini.EyeOffset);
            Assert.Equal("前の端は目の 1.80 m 前、目は中心線の上 (VehicleOrigin = ini: ini)", ini.Describe("ini"));
            // [ViewPoint] が読めなければ、viewpoint でも ini です。
            Assert.Equal(VehicleOriginSource.Ini, VehicleOrigin.Resolve(profile, VehicleDimensions.Unknown, Settings("VehicleOrigin = viewpoint")).Source);
            // 計画が無い (VehicleProfile = off) なら、今までと同じです。
            VehicleOrigin off = VehicleOrigin.Resolve(null, Kq1000, ShadowSettings.Default);
            Assert.Equal(VehicleOrigin.FromSettings(ShadowSettings.Default), off);

            // Car に書いた値は、VehicleOrigin によらず勝ちます。書いていない欄だけを VehicleOrigin で決めます。
            VehicleLightPlan written = Plan("Car{ EyeToFront = 1.5; }\nLamp \"a\"{ Type = Marker; Position = 0.9, 1.4, 0; }", out _, null, IdentityWith(Kq1000));
            VehicleOrigin auto = VehicleOrigin.Resolve(written, Kq1000, ShadowSettings.Default);
            Assert.Equal(1.5f, auto.EyeToFront);
            Assert.Equal(-0.8f, auto.EyeOffset, 6);
            Assert.True(auto.EyeToFrontWritten);
            Assert.False(auto.EyeOffsetWritten);
            VehicleOrigin iniWritten = VehicleOrigin.Resolve(written, Kq1000, Settings("VehicleOrigin = ini"));
            Assert.Equal(1.5f, iniWritten.EyeToFront);
            Assert.Equal(0f, iniWritten.EyeOffset);
            Assert.Equal("前の端は目の 1.50 m 前、目は中心線の上 (VehicleOrigin = ini: ini、Car の EyeToFront を使う)", iniWritten.Describe("ini"));
        }

        [Fact]
        public void BoxUsesTheCarSizeButTheIniLength()
        {
            // 影の箱の幅と高さは Car の値、長さはいつも ini の OwnTrainLength です (編成の全長は尾灯にだけ使います)。
            VehicleLightPlan plan = Plan("Car{ Width = 2.78; Height = 3.6; }\nLamp \"a\"{ Type = Marker; Position = 0.9, 1.4, 0; }", out _, null, IdentityWith(Kq1000));
            VehicleOrigin origin = VehicleOrigin.Resolve(plan, Kq1000, Settings("OwnTrainLength = 24"));
            Assert.Equal(2.78f, origin.BoxWidth, 5);
            Assert.Equal(3.6f, origin.BoxHeight, 5);
            Assert.Equal(24f, origin.BoxLength);
            Assert.Equal(144f, origin.TrainLength);

            // 箱は車体の中心線に置きます (目が中心線の 0.8 m 左なら、カメラから見て 0.8 m 右へずれます)。
            VehicleSpace space = VehicleSpace.Create(true, Matrix4x4.CreateTranslation(0, 2.6f, 0), 1f, in origin);
            Vector3 left = space.BoxCorner(-origin.BoxWidth / 2, 0.45f, 0);
            Vector3 right = space.BoxCorner(origin.BoxWidth / 2, 0.45f, 0);
            Assert.Equal(0.8f, (left.X + right.X) / 2, 5);
            Assert.Equal(1.2f, left.Z, 5);
        }

        [Fact]
        public void SpaceIsAValueAndDoesNotAllocate()
        {
            var origin = new VehicleOrigin { EyeToFront = 1.2f, EyeOffset = -0.8f, TrainLength = 36f };
            Matrix4x4 m = Blocks[2];
            var glow = new VehicleGlow { End = LampEnd.Rear, Position = new Vector3(0.8f, 1.2f, -0.3f), Direction = Vector3.UnitZ, Cone = GlowCone.FromAngles(35, 75) };
            Vector4 sum = Vector4.Zero;
            for (int i = 0; i < 10; i++) sum += Use(in m, in origin, in glow);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) sum += Use(in m, in origin, in glow);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
            Assert.False(float.IsNaN(sum.X));
        }

        private static Vector4 Use(in Matrix4x4 m, in VehicleOrigin origin, in VehicleGlow glow)
        {
            VehicleSpace space = VehicleSpace.Create(true, in m, 1f, in origin);
            Vector3 p = space.FrontPoint(new Vector3(1, 3, -0.5f)) + space.GlowPosition(in glow) + space.BeamAxis(0.006f) + space.BoxCorner(1, 1, -20);
            Vector4 axis = space.GlowAxis(in glow);
            return new Vector4(p, 0) + axis;
        }

        private static void AssertNear(Vector3 expected, Vector3 actual, float tolerance = 1e-4f)
            => Assert.True(Vector3.Distance(expected, actual) < tolerance, $"期待 {expected}、実際 {actual}");
    }
}
