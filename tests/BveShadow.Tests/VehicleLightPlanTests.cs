using System;
using System.Linq;
using System.Numerics;
using System.Text;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>車両の灯火の計画 (層の重ね方・既定・暗黙の前照灯。車両の仕様 3.4・5 章) の試験です。</summary>
    public class VehicleLightPlanTests : VehicleTestBase
    {
        private static VehicleProfileFile File(string body, VehicleLayer layer, string name, ProfileDiagnostics diag)
        {
            string header = layer == VehicleLayer.V4User ? UserHeader : VehicleHeader;
            VehicleProfileFile file = VehicleProfileCompiler.Load(Encoding.UTF8.GetBytes(header + body), name, layer, diag);
            Assert.NotNull(file);
            return file;
        }

        private static VehicleLightPlan Build(ProfileDiagnostics diag, params VehicleProfileFile[] files)
            => VehicleLightPlan.Build(files, Identity(), ShadowSettings.Default, diag);

        // ---- 指定の無い車両は今と同じ -----------------------------------------------------

        [Fact]
        public void WithoutProfilesTheImplicitHeadlightMatchesTodaysLamps()
        {
            ShadowSettings settings = ShadowSettings.Default;
            var diag = new ProfileDiagnostics();
            VehicleLightPlan plan = VehicleLightPlan.Build(new VehicleProfileFile[0], Identity(), settings, diag);

            Assert.Empty(diag.Messages);
            Assert.False(plan.HasAnyProfile);
            Assert.True(plan.ImplicitHeadlight);
            Assert.Equal(2, plan.HeadlightCount);
            Assert.Equal(0, plan.GlowCount);
            Assert.Null(plan.HeadlightState);
            Assert.Empty(plan.HidePanels);
            Assert.Empty(plan.Switches);

            // 今の LocalLights.cs の 2 灯: 1 灯目は −HeadlightSpacing/2、2 灯目は +HeadlightSpacing/2、高さ HeadlightHeight、前の端から +0.3 (float の値まで同じ)。
            LampPlan first = plan.Lamps[0], second = plan.Lamps[1];
            Assert.Equal(new Vector3(-(settings.HeadlightSpacing * 0.5f), settings.HeadlightHeight, 0.3f), first.Position);
            Assert.Equal(new Vector3(settings.HeadlightSpacing * 0.5f, settings.HeadlightHeight, 0.3f), second.Position);
            Assert.True(second.Mirrored);
            Assert.All(plan.Lamps, lamp =>
            {
                Assert.True(lamp.Implicit);
                Assert.Equal(LampType.Headlight, lamp.Type);
                Assert.Equal(1f, lamp.Intensity);
                Assert.Equal(BeamSet.Both, lamp.Beams);
                Assert.True(lamp.Shadow);
                Assert.False(lamp.ColorWritten);
                Assert.Equal(settings.HeadlightKelvin, lamp.Kelvin);
                Assert.Equal(ColorTemperature.LampColor(settings.HeadlightKelvin), lamp.Color);
                Assert.Equal(ConditionKind.Headlight, Assert.Single(lamp.Lit).Kind);
            });

            // ハイとローの光り方も、今の式と同じ値です。
            float angle = settings.HeadlightAngle;
            BeamPlan high = plan.HighBeam, low = plan.LowBeam;
            Assert.Equal(angle, high.Angle);
            Assert.Equal(Math.Min(85, angle * 2.4), high.OuterAngle);
            Assert.Equal(settings.HeadlightRange, high.Range);
            Assert.Equal(26f, high.HalfDistance);
            Assert.Equal(0.006f, high.DropFor(settings.HeadlightHeight));
            Assert.Equal(1f, high.Intensity);
            Assert.Equal(angle * 1.4f, low.Angle);
            Assert.Equal(Math.Min(85, (angle * 1.4f) * 2.4), low.OuterAngle);
            Assert.Equal(settings.HeadlightRange * 0.45f, low.Range);
            Assert.Equal(16f, low.HalfDistance);
            Assert.Equal(Math.Max(0.02f, (settings.HeadlightHeight - 0.5f) / 35f), low.DropFor(settings.HeadlightHeight));
            Assert.Equal(0.8f, low.Intensity);

            Assert.Equal(settings.OwnTrainLength, plan.Car.Length);
            Assert.True(double.IsNaN(plan.Car.EyeToFront));
            Assert.True(double.IsNaN(plan.Car.EyeOffset));
        }

        [Fact]
        public void ImplicitHeadlightFollowsTheIniValues()
        {
            ShadowSettings settings = Settings("HeadlightSpacing = 1.6", "HeadlightHeight = 3.0", "HeadlightAngle = 12", "HeadlightRange = 200", "HeadlightColor = led");
            VehicleLightPlan plan = VehicleLightPlan.Build(null, null, settings, null);

            Assert.Equal(new[] { -0.8f, 0.8f }, plan.Lamps.Select(l => l.Position.X));
            Assert.All(plan.Lamps, l => Assert.Equal(3.0f, l.Position.Y));
            Assert.All(plan.Lamps, l => Assert.Equal(5700f, l.Kelvin));
            Assert.Equal(12f, plan.HighBeam.Angle);
            Assert.Equal(200f * 0.45f, plan.LowBeam.Range);

            // 間隔が 0.05 以下なら、中央に 1 灯です。
            VehicleLightPlan single = VehicleLightPlan.Build(null, null, Settings("HeadlightSpacing = 0"), null);
            LampPlan lamp = Assert.Single(single.Lamps);
            Assert.Equal(0f, lamp.Position.X);
            Assert.False(lamp.Mirrored);
            Assert.Equal(1, single.HeadlightCount);
        }

        [Fact]
        public void AuthorHeadlightReplacesTheImplicitOne()
        {
            VehicleLightPlan plan = Plan("Lamp \"前照灯\"{ Type = Headlight; Position = 1.05, 3.23, -0.62; Mirror = yes; Color = hid; }", out ProfileDiagnostics diag);

            NoWarnings(diag);
            Assert.False(plan.ImplicitHeadlight);
            Assert.True(plan.UsesProfile);
            Assert.Equal(new[] { new Vector3(1.05f, 3.23f, -0.62f), new Vector3(-1.05f, 3.23f, -0.62f) }, plan.Lamps.Select(l => l.Position));
            Assert.Equal(new[] { false, true }, plan.Lamps.Select(l => l.Mirrored));
            Assert.All(plan.Lamps, l =>
            {
                Assert.Equal("前照灯", l.Name);
                Assert.True(l.ColorWritten);
                Assert.Equal(4300f, l.Kelvin);
            });
        }

        [Fact]
        public void AnAuthorLampNamedHeadlightDoesNotInheritTheImplicitMirror()
        {
            VehicleLightPlan plan = Plan("Lamp \"Headlight\"{ Type = Headlight; Position = 0, 3.4, -0.2; }", out _);

            LampPlan lamp = Assert.Single(plan.Lamps);
            Assert.False(lamp.Implicit);
            Assert.Equal(new Vector3(0, 3.4f, -0.2f), lamp.Position);
        }

        [Fact]
        public void UserFileCanRewriteTheImplicitHeadlight()
        {
            var diag = new ProfileDiagnostics();
            VehicleLightPlan plan = Build(diag, File("Vehicle{ Lamp \"Headlight\"{ Color = led; Intensity = 0.8; } }", VehicleLayer.V4User, "BveShadow.user.txt", diag));

            Assert.True(plan.ImplicitHeadlight);
            Assert.True(plan.HasUserProfile);
            Assert.Equal(2, plan.Lamps.Length);
            Assert.All(plan.Lamps, l =>
            {
                Assert.Equal(5700f, l.Kelvin);
                Assert.Equal(0.8f, l.Intensity);
                Assert.Equal(ShadowSettings.Default.HeadlightHeight, l.Position.Y);
            });
            Assert.Contains("Lamp「Headlight」 (ini から作った暗黙の前照灯) を書き換えました。", Texts(diag, ProfileSeverity.Info));
        }

        // ---- 層の重ね方 ------------------------------------------------------------

        [Fact]
        public void UpperLayersRewriteOnlyTheWrittenFields()
        {
            var diag = new ProfileDiagnostics();
            VehicleProfileFile author = File("Lamp \"前照灯\"{ Type = Headlight; Position = 1.05, 3.23, -0.62; Mirror = yes; Color = hid; }\n"
                + "Lamp \"通過標識灯\"{ Type = Marker; Position = 0.95, 1.38, -0.35; Mirror = yes; Lit = \"通過標識灯\", \"点灯\"; }\n"
                + "DefineSwitch \"通過標識灯\"{ Entry = \"消灯\"; Entry = \"点灯\"; }", VehicleLayer.V1Author, "BveShadow.Vehicle.txt", diag);
            VehicleProfileFile user = File("Vehicle \"pack\\KQ1000\\*\\*.txt\"{\n"
                + "    Lamp \"前照灯\"{ Intensity = 0.8; Color = 5000; }\n"
                + "    DefineSwitch \"通過標識灯\"{ Initial = \"点灯\"; }\n"
                + "}", VehicleLayer.V4User, "BveShadow.user.txt", diag);

            VehicleLightPlan plan = Build(diag, user, author);    // 渡す順によらず、層の順に重ねます。

            NoWarnings(diag);
            LampPlan head = plan.Lamps.First(l => l.Type == LampType.Headlight);
            Assert.Equal(0.8f, head.Intensity);
            Assert.Equal(5000f, head.Kelvin);
            Assert.Equal(new Vector3(1.05f, 3.23f, -0.62f), head.Position);    // 書かなかった欄は下の層のまま。
            Assert.Equal(2, plan.HeadlightCount);
            SwitchPlan sw = Assert.Single(plan.Switches);
            Assert.Equal(1, sw.Initial);
            Assert.Equal(SwitchSource.None, sw.Source);
            LampPlan marker = plan.Lamps.First(l => l.Type == LampType.Marker);
            ConditionSpec lit = Assert.Single(marker.Lit);
            Assert.Equal(0, lit.SwitchIndex);
            Assert.Equal(new[] { 1 }, lit.EntryIndices);
            Assert.Contains(diag.Messages, m => m.Text == "Lamp「前照灯」 (BveShadow.Vehicle.txt:2) を書き換えました。" && m.File == "BveShadow.user.txt");
        }

        [Fact]
        public void ActiveStopsAndRestoresAnItem()
        {
            var diag = new ProfileDiagnostics();
            VehicleProfileFile author = File("Lamp \"尾灯\"{ Type = Tail; Position = 0.8, 1.38, -0.33; Mirror = yes; }\n"
                + "HidePanel \"光の絵\"{ Subject = ats45; Image = \"hdlight*.png\"; }", VehicleLayer.V1Author, "BveShadow.Vehicle.txt", diag);
            VehicleProfileFile distribution = File("Target{ Vehicle = \"KQ1000\\Vehicle\\*.txt\"; }\nLamp \"尾灯\"{ Active = no; }\nHidePanel \"光の絵\"{ Active = no; }",
                VehicleLayer.V2Distribution, "kq.txt", diag);

            VehicleLightPlan stopped = Build(diag, author, distribution);
            Assert.DoesNotContain(stopped.Lamps, l => l.Name == "尾灯");
            Assert.Empty(stopped.HidePanels);
            Assert.True(stopped.ImplicitHeadlight);

            VehicleProfileFile user = File("Vehicle{ Lamp \"尾灯\"{ Active = yes; } HidePanel \"光の絵\"{ Active = yes; } }", VehicleLayer.V4User, "BveShadow.user.txt", diag);
            VehicleLightPlan restored = Build(diag, author, distribution, user);
            Assert.Equal(2, restored.Lamps.Count(l => l.Name == "尾灯"));
            Assert.Equal(2, restored.GlowCount);
            HidePanelPlan hide = Assert.Single(restored.HidePanels);
            Assert.Equal(new[] { "ats45" }, hide.Subjects);
            Assert.Equal(VehicleLayer.V1Author, hide.Layer);
        }

        [Fact]
        public void SameNameInTheSameLayerUsesTheLaterFileWithAWarning()
        {
            var diag = new ProfileDiagnostics();
            VehicleProfileFile a = File("Target{ Vehicle = \"*.txt\"; }\nLamp \"前照灯\"{ Type = Headlight; Position = 1, 3, 0; Intensity = 1.5; }\n"
                + "HeadlightState{ Subject = ats45; Low = 0; High = 1; }\nHidePanel \"光\"{ Subject = ats45; }", VehicleLayer.V2Distribution, "a.txt", diag);
            VehicleProfileFile b = File("Target{ Vehicle = \"*.txt\"; }\nLamp \"前照灯\"{ Position = 0.9, 3, 0; }\n"
                + "HeadlightState{ High = 2; }\nHidePanel \"光\"{ Image = \"hd*.png\"; }", VehicleLayer.V2Distribution, "b.txt", diag);

            VehicleLightPlan plan = Build(diag, a, b);

            Assert.Equal(new[]
            {
                "HeadlightState は同じ層のほかのファイル (a.txt) にもあります。後のファイル (b.txt) の値を使います。",
                "Lamp「前照灯」は同じ層のほかのファイル (a.txt) にもあります。後のファイル (b.txt) の値を使います。",
            }, Texts(diag, ProfileSeverity.Warning));
            LampPlan lamp = Assert.Single(plan.Lamps);
            Assert.Equal(0.9f, lamp.Position.X);
            Assert.Equal(1.5f, lamp.Intensity);
            Assert.Equal(new IntRange(2, 2), Assert.Single(Assert.Single(plan.HeadlightState.High).Values));
            // HidePanel は同じ層の別のファイルなら両方を使います (隠す部品を合わせるだけ)。
            Assert.Equal(2, plan.HidePanels.Length);
            Assert.Contains("HidePanel「光」は同じ層のほかのファイルにもあります。どちらも使います (隠す部品を合わせます)。", Texts(diag, ProfileSeverity.Info));
        }

        [Fact]
        public void SameLayerHidePanelsOverALowerLayerAreBothUsed()
        {
            // 下の層 (プリセット) に同じ名前があっても、同じ層の 2 つのファイルの書き換えは両方を使います。
            // 後のファイルが前のファイルの選び方を上書きすると、前のファイルが隠したかった部品 (b.png) が残ってしまいます。
            var diag = new ProfileDiagnostics();
            VehicleProfileFile preset = File("Target{ AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"e1d0a625973f\"; }\n"
                + "HidePanel \"X\"{ Subject = ats45; Image = \"a.png\"; }", VehicleLayer.V0Preset, "p.txt", diag);
            VehicleProfileFile a = File("Target{ Vehicle = \"*.txt\"; }\nHidePanel \"X\"{ Image = \"b.png\"; }", VehicleLayer.V2Distribution, "a.txt", diag);
            VehicleProfileFile b = File("Target{ Vehicle = \"*.txt\"; }\nHidePanel \"X\"{ Image = \"c.png\"; }", VehicleLayer.V2Distribution, "b.txt", diag);

            VehicleLightPlan plan = Build(diag, preset, a, b);

            Assert.Equal(new[] { "b.png", "c.png" }, plan.HidePanels.Select(h => Assert.Single(h.Images)));
            // どちらもプリセットの Subject を受け継ぎ、選び方を書いた V2 の HidePanel です (VehiclePanelHide = profile でも使います)。
            Assert.All(plan.HidePanels, h => Assert.Equal(new[] { "ats45" }, h.Subjects));
            Assert.All(plan.HidePanels, h => Assert.Equal(VehicleLayer.V2Distribution, h.Layer));
            Assert.Equal(new[] { "a.txt", "b.txt" }, plan.HidePanels.Select(h => h.File));
            Assert.Contains("HidePanel「X」は同じ層のほかのファイルでも書き換えています。どちらも使います (隠す部品を合わせます)。", Texts(diag, ProfileSeverity.Info));
            Assert.Empty(Texts(diag, ProfileSeverity.Warning));

            // 同じ層の 3 つ目のファイルも、写しの方ではなく下の層の HidePanel から作ります。
            VehicleProfileFile c = File("Target{ Vehicle = \"*.txt\"; }\nHidePanel \"X\"{ Coverage = 30; }", VehicleLayer.V2Distribution, "c.txt", diag);
            VehicleLightPlan three = Build(diag, preset, a, b, c);
            Assert.Equal(new[] { "b.png", "c.png", "a.png" }, three.HidePanels.Select(h => Assert.Single(h.Images)));
            Assert.Equal(new double?[] { null, null, 30 }, three.HidePanels.Select(h => h.Coverage));

            // 上の層 (V4) の書き換えは、全部に当たります。
            VehicleProfileFile user = File("Vehicle{ HidePanel \"X\"{ Active = no; } }", VehicleLayer.V4User, "BveShadow.user.txt", diag);
            Assert.Empty(Build(diag, preset, a, b, user).HidePanels);
        }

        [Fact]
        public void HidePanelLayerFollowsTheLayerThatWroteTheSelectors()
        {
            var diag = new ProfileDiagnostics();
            VehicleProfileFile preset = File("Target{ AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"e1d0a625973f\"; }\n"
                + "HidePanel \"X\"{ Subject = ats45; Coverage = 25; Replaces = Headlight; }", VehicleLayer.V0Preset, "p.txt", diag);

            // Active や Replaces だけの書き換えは、プリセットのままです。
            VehicleProfileFile replaces = File("Vehicle{ HidePanel \"X\"{ Replaces = Always; Active = yes; } }", VehicleLayer.V4User, "BveShadow.user.txt", diag);
            HidePanelPlan kept = Assert.Single(Build(diag, preset, replaces).HidePanels);
            Assert.Equal(VehicleLayer.V0Preset, kept.Layer);
            Assert.Equal(ReplacesKind.Always, kept.Replaces);

            // 選び方を書いたら、書いた層の HidePanel です。
            VehicleProfileFile image = File("Vehicle{ HidePanel \"X\"{ Image = \"hd*.png\"; } }", VehicleLayer.V4User, "BveShadow.user.txt", diag);
            HidePanelPlan moved = Assert.Single(Build(diag, preset, image).HidePanels);
            Assert.Equal(VehicleLayer.V4User, moved.Layer);
            Assert.Equal(new[] { "ats45" }, moved.Subjects);
            Assert.Equal(new[] { "hd*.png" }, moved.Images);
        }

        [Fact]
        public void LampsWithoutTypeOrPlaceAreNotAdded()
        {
            VehicleLightPlan plan = Plan("Lamp \"急行灯\"{ Position = 0.95, 1.55, -0.3; }\nLamp \"x\"{ Type = Marker; }", out ProfileDiagnostics diag);

            Assert.Equal(new[]
            {
                "Lamp「急行灯」には Type が無く、書き換える下の層の Lamp もありません。この Lamp を使いません。",
                "Lamp「x」には 位置 (Position か SourceCoord) が無く、書き換える下の層の Lamp もありません。この Lamp を使いません。",
            }, Texts(diag, ProfileSeverity.Info));
            Assert.True(plan.ImplicitHeadlight);
        }

        [Fact]
        public void VehicleBlocksOnlyApplyToMatchingVehicles()
        {
            const string body = "Vehicle \"Vehicle\\1325_*.txt\"{ Car{ Width = 2.5; } }\nVehicle \"Vehicle\\1081_*.txt\"{ Car{ Width = 2.8; } }";
            VehicleLightPlan plan = Plan(body, out _);
            Assert.Equal(2.8f, plan.Car.Width);

            VehicleLightPlan other = Plan(body, out _, identity: Identity(@"C:\BveTs\Scenarios\pack\KQ1000\Vehicle\1001.txt"));
            Assert.Equal(ShadowSettings.Default.OwnTrainWidth, other.Car.Width);
            Assert.False(other.HasAnyProfile);
        }

        // ---- 語ごとの既定 ----------------------------------------------------------

        [Fact]
        public void MarkerAndTailDefaults()
        {
            VehicleLightPlan plan = Plan("Lamp \"m\"{ Type = Marker; Position = 0.95, 1.38, -0.35; }\nLamp \"t\"{ Type = Tail; Position = 0.8, 1.38, -0.33; }", out _);

            LampPlan marker = plan.Lamps.Single(l => l.Name == "m");
            Assert.Equal(LampEnd.Front, marker.End);
            Assert.Equal(Vector3.UnitZ, marker.Direction);
            Assert.Equal(0.3f, marker.Intensity);
            Assert.Equal(6f, marker.Range);
            Assert.Equal(1f, marker.HalfDistance);
            Assert.Equal(35f, marker.Angle);
            Assert.Equal(75f, marker.OuterAngle);
            Assert.Equal(6000f, marker.Kelvin);
            Assert.Equal(ConditionKind.Always, Assert.Single(marker.Lit).Kind);    // D9: Marker の Lit の既定は Always です。

            LampPlan tail = plan.Lamps.Single(l => l.Name == "t");
            Assert.Equal(LampEnd.Rear, tail.End);
            Assert.Equal(0.25f, tail.Intensity);
            Assert.Equal(4f, tail.Range);
            Assert.Equal(0.8f, tail.HalfDistance);
            Assert.True(float.IsNaN(tail.Kelvin));
            Assert.Equal(new Vector3(1f, 0x2A / 255f, 0x10 / 255f), tail.Color);
            Assert.True(plan.ImplicitHeadlight);    // 前照灯を書いていないので、ini の前照灯も使います。
        }

        [Fact]
        public void TypeSpecificFieldsAreCheckedAfterMerging()
        {
            VehicleLightPlan plan = Plan(
                "Lamp \"前照灯\"{ Type = Headlight; Position = 1, 3, 0; Range = 5; Direction = 0, 0, 1; End = Rear; }\n"
                + "Lamp \"標識灯\"{ Type = Marker; Position = 1, 1.4, 0; Beams = High; Shadow = no; Angle = 50; OuterAngle = 40; }",
                out ProfileDiagnostics diag);

            string[] warnings = Texts(diag, ProfileSeverity.Warning);
            Assert.Contains("Lamp「前照灯」の Range は Type = Headlight では使いません (前照灯の広がりと届く距離は HighBeam{} と LowBeam{} で書きます)。", warnings);
            Assert.Contains("Lamp「前照灯」の Direction は Type = Headlight では使いません (前照灯の向きは HighBeam{} と LowBeam{} の Pitch か AimAt で決めます)。", warnings);
            Assert.Contains("Lamp「前照灯」: 前照灯は前の端 (End = Front) にだけ付けられます。End = Rear を使いません。", warnings);
            Assert.Contains("Lamp「標識灯」の Beams は Type = Headlight だけで使います。", warnings);
            Assert.Contains("Lamp「標識灯」の Shadow は Type = Headlight だけで使います。", warnings);
            Assert.Contains("Lamp「標識灯」の OuterAngle (40) が Angle (50) より小さいので、50 にしました。", warnings);
            Assert.Equal(LampEnd.Front, plan.Lamps.Single(l => l.Name == "前照灯").End);
            Assert.Equal(50f, plan.Lamps.Single(l => l.Name == "標識灯").OuterAngle);
        }

        [Fact]
        public void SourceCoordUsesFrontLimit()
        {
            // RailSim の座標 (車体の中心が原点) は z − FrontLimit に直します。Car の FrontLimit が TrainInfo より勝ちます。
            VehicleLightPlan plan = Plan("TrainInfo{ FrontLimit = 10.3; }\nLamp \"前照灯\"{ Type = Headlight; SourceCoord = (-0.8, 1.65, 9.97); Mirror = yes; }", out _);
            Assert.Equal(9.97f - 10.3f, plan.Lamps[0].Position.Z, 4);
            Assert.Equal(-0.8f, plan.Lamps[0].Position.X);

            VehicleLightPlan car = Plan("Car{ FrontLimit = 10; }\nTrainInfo{ FrontLimit = 10.3; }\nLamp \"a\"{ Type = Marker; SourceCoord = (0, 1, 9.5); }", out _);
            Assert.Equal(-0.5f, car.Lamps.Single(l => l.Name == "a").Position.Z, 4);

            // どちらも無ければ、BVE の CarLength の半分です。それも分からなければ使いません。
            VehicleIdentity identity = Identity();
            identity.Dimensions = new VehicleDimensions { CarLength = 18, CarCount = 8 };
            VehicleLightPlan bve = Plan("Lamp \"a\"{ Type = Marker; SourceCoord = (0, 1, 8.7); }", out _, identity: identity);
            Assert.Equal(-0.3f, bve.Lamps.Single(l => l.Name == "a").Position.Z, 4);
            Assert.Equal(144f, bve.Car.Length);
            Assert.True(bve.Car.LengthFromVehicle);

            VehicleLightPlan unknown = Plan("Lamp \"a\"{ Type = Marker; SourceCoord = (0, 1, 8.7); }", out ProfileDiagnostics diag);
            Assert.DoesNotContain(unknown.Lamps, l => l.Name == "a");
            Assert.StartsWith("Lamp「a」の SourceCoord を前の端の座標に直すための FrontLimit が分かりません", Assert.Single(Texts(diag, ProfileSeverity.Warning)));
        }

        [Fact]
        public void BeamsUsePitchOrAimAt()
        {
            VehicleLightPlan plan = Plan("HighBeam{ Angle = 10; Pitch = -0.5; }\nLowBeam{ AimAt = 40, 0.3; OuterAngle = 30; }", out _);

            Assert.False(plan.HighBeam.UsesAimAt);
            Assert.Equal((float)Math.Tan(0.5 * Math.PI / 180), plan.HighBeam.Drop);
            Assert.Equal(-0.5, plan.HighBeam.PitchDegrees(3f), 4);
            Assert.Equal(10f * 1.4f, plan.LowBeam.Angle);       // ローの Angle の既定は、ハイの Angle × 1.4 です。
            Assert.Equal(30, plan.LowBeam.OuterAngle);
            Assert.True(plan.LowBeam.UsesAimAt);
            Assert.Equal(Math.Max(0.02f, (3.3f - 0.3f) / 40f), plan.LowBeam.DropFor(3.3f));
        }

        [Fact]
        public void PositionsFarFromTheCarAreReported()
        {
            Plan("Lamp \"a\"{ Type = Marker; Position = 0.5, 4.2, -3.5; }", out ProfileDiagnostics diag);

            Assert.Contains("Lamp「a」の高さ 4.2 m が、レール面から車体の高さ (3.7 m) までの外です。", Texts(diag, ProfileSeverity.Warning));
            Assert.Contains("Lamp「a」は前の端の面から離れています (z = -3.5 m)。", Texts(diag, ProfileSeverity.Info));
        }

        [Fact]
        public void LampCountsAreLimited()
        {
            var body = new StringBuilder();
            for (int i = 0; i < 5; i++) body.Append($"Lamp \"h{i}\"{{ Type = Headlight; Position = {i + 1}, 3, 0; Mirror = yes; }}\n");
            for (int i = 0; i < 5; i++) body.Append($"Lamp \"m{i}\"{{ Type = Marker; Position = {i + 1}, 1, 0; Mirror = yes; }}\n");
            VehicleLightPlan plan = Plan(body.ToString(), out ProfileDiagnostics diag);

            Assert.Equal(8, plan.HeadlightCount);
            Assert.Equal(8, plan.GlowCount);
            Assert.Equal(16, plan.Lamps.Length);
            Assert.Contains("前照灯は合わせて 8 灯までです (Mirror の 2 灯は 2 灯と数えます)。Lamp「h4」を使いません。", Texts(diag, ProfileSeverity.Warning));
            Assert.Contains("急行灯・標識灯・尾灯は合わせて 8 灯までです (Mirror の 2 灯は 2 灯と数えます)。Lamp「m4」を使いません。", Texts(diag, ProfileSeverity.Warning));
        }

        [Fact]
        public void MirrorOnTheCenterLineIsOneLamp()
        {
            VehicleLightPlan plan = Plan("Lamp \"屋根\"{ Type = Headlight; Position = 0, 3.4, -0.2; Mirror = yes; }", out ProfileDiagnostics diag);

            Assert.Single(plan.Lamps);
            Assert.Contains("Lamp「屋根」は x = 0 (中心線の上) なので、Mirror は要りません。1 灯にします。", Texts(diag, ProfileSeverity.Info));
        }

        // ---- HeadlightState と DefineSwitch ---------------------------------------------

        [Fact]
        public void HeadlightStateTurnsSubjectValuesIntoPanelConditions()
        {
            VehicleLightPlan plan = Plan("HeadlightState{ Subject = ats45; Low = 0; High = 1; BeamKey = L; }", out ProfileDiagnostics diag);

            NoWarnings(diag);
            HeadlightStatePlan state = plan.HeadlightState;
            ConditionSpec high = Assert.Single(state.High);
            Assert.Equal(ConditionKind.Panel, high.Kind);
            Assert.Equal(45, high.PanelIndex);
            Assert.Equal(new[] { new IntRange(1, 1) }, high.Values);
            Assert.Equal(HeadlightMode.Low, state.Default);
            Assert.Equal(15, state.BeamKey);
            Assert.True(state.HasConditions);
            Assert.True(state.HasKeys);
            Assert.False(state.ConfirmFirst);    // プリセットでなければ no です。

            // コンパイルしたファイルの条件は書き換えません (キャッシュで使い回すため)。
            VehicleProfileFile file = LoadBody("HeadlightState{ Subject = ats45; High = 1; }", out _);
            VehicleLightPlan.Build(new[] { file }, Identity(), null, null);
            Assert.Equal(ConditionKind.SubjectValue, file.States[0].High[0].Kind);
        }

        [Fact]
        public void HeadlightStateNeedsASourceAndSubjectForValues()
        {
            VehicleLightPlan noSubject = Plan("HeadlightState{ Low = 0; High = 1; }", out ProfileDiagnostics diag);
            Assert.Null(noSubject.HeadlightState);
            Assert.Contains("数だけの条件 (0) は HeadlightState の Subject を書いたときだけ使えます。この条件を使いません。", Texts(diag, ProfileSeverity.Warning));
            Assert.Contains(Texts(diag, ProfileSeverity.Info), t => t.StartsWith("HeadlightState に状態の出どころ"));

            VehicleLightPlan keys = Plan("HeadlightState{ PowerKey = D; BeamKey = E; Initial = Off; }", out _);
            Assert.False(keys.HeadlightState.HasConditions);
            Assert.Equal(7, keys.HeadlightState.PowerKey);
            Assert.Equal(HeadlightMode.Off, keys.HeadlightState.Initial);
        }

        [Fact]
        public void PresetStatesConfirmFirstAndCanBeStoppedFromAbove()
        {
            var diag = new ProfileDiagnostics();
            VehicleProfileFile preset = File("Target{ AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"e1d0a625973f\"; }\n"
                + "HeadlightState{ Subject = ats45; Low = 0; High = 1; BeamKey = L; }\n"
                + "HidePanel \"C-ATS の前照灯の光の絵\"{ Subject = ats45; Kind = DigitalNumber, PilotLamp; Coverage = 25; }",
                VehicleLayer.V0Preset, "C-ATS.txt", diag);

            VehicleLightPlan plan = Build(diag, preset);
            Assert.True(plan.HasPreset);
            Assert.False(plan.UsesProfile);
            Assert.True(plan.HeadlightState.ConfirmFirst);
            Assert.Equal(VehicleLayer.V0Preset, plan.HidePanels[0].Layer);
            Assert.Equal(25, plan.HidePanels[0].Coverage);

            VehicleProfileFile user = File("Vehicle{ HeadlightState{ Active = no; } }", VehicleLayer.V4User, "BveShadow.user.txt", diag);
            VehicleLightPlan stopped = Build(diag, preset, user);
            Assert.Null(stopped.HeadlightState);
        }

        [Fact]
        public void SwitchSourcesInitialAndConditions()
        {
            VehicleLightPlan plan = Plan(
                "DefineSwitch \"急行灯\"{ Entry = \"消灯\"; Entry = \"点灯\", ats224; }\n"
                + "DefineSwitch \"入換\"{ Entry = \"切\"; Entry = \"入\"; AtsKey = H; Initial = \"入\"; }\n"
                + "DefineSwitch \"選択\"{ Entry = \"a\"; Entry = \"b\", ats1; Subject = ats29; AtsKey = I; }\n"
                + "DefineSwitch \"誤り\"{ Entry = \"a\"; Initial = \"z\"; }\n"
                + "Lamp \"急行灯\"{ Type = Marker; Position = 0.95, 1.55, -0.3; Lit = \"急行灯\", \"点灯\"; Lit = \"無いスイッチ\", \"x\"; Lit = \"入換\", \"切\", \"無い\"; }",
                out ProfileDiagnostics diag);

            SwitchPlan express = plan.Switches[plan.FindSwitch("急行灯")];
            Assert.Equal(SwitchSource.Conditions, express.Source);
            Assert.Null(express.EntryConditions[0]);
            Assert.Equal(224, express.EntryConditions[1].PanelIndex);
            Assert.Equal(0, express.Fallback);

            SwitchPlan shunt = plan.Switches[plan.FindSwitch("入換")];
            Assert.Equal(SwitchSource.Key, shunt.Source);
            Assert.Equal(11, shunt.AtsKey);
            Assert.Equal(1, shunt.Initial);

            SwitchPlan select = plan.Switches[plan.FindSwitch("選択")];
            Assert.Equal(SwitchSource.Subject, select.Source);
            Assert.Equal(29, select.Subject);
            Assert.Equal(-1, select.AtsKey);

            string[] warnings = Texts(diag, ProfileSeverity.Warning);
            Assert.Contains("DefineSwitch「選択」に値の出どころを 2 つ以上書きました (Subject・条件つきの Entry・AtsKey)。Subject を使います。", warnings);
            Assert.Contains("DefineSwitch「誤り」の Initial「z」という Entry がありません。最初の Entry「a」にします。", warnings);
            Assert.Contains("条件 (\"無いスイッチ\", \"x\") の DefineSwitch「無いスイッチ」がありません。この条件を使いません。", warnings);
            Assert.Contains("DefineSwitch「入換」に Entry「無い」がありません。この Entry を条件から外します。", warnings);

            LampPlan lamp = plan.Lamps.Single(l => l.Name == "急行灯");
            Assert.Equal(2, lamp.Lit.Length);
            Assert.Equal(new[] { 1 }, lamp.Lit[0].EntryIndices);
            Assert.Equal(plan.FindSwitch("入換"), lamp.Lit[1].SwitchIndex);
            Assert.Equal(new[] { 0 }, lamp.Lit[1].EntryIndices);
        }

        [Fact]
        public void LitWithOnlyBrokenConditionsNeverLights()
        {
            VehicleLightPlan plan = Plan("Lamp \"a\"{ Type = Marker; Position = 1, 1, 0; Lit = \"無い\", \"x\"; }", out ProfileDiagnostics diag);

            Assert.Equal(ConditionKind.Never, Assert.Single(plan.Lamps.Single(l => l.Name == "a").Lit).Kind);
            Assert.Contains("Lamp「a」の Lit に使える条件が無いので、この灯は点きません。", Texts(diag, ProfileSeverity.Warning));
        }

        // ---- HidePanel ----------------------------------------------------------

        [Fact]
        public void HidePanelsNeedASelectorAndAKnownLamp()
        {
            VehicleLightPlan plan = Plan(
                "Lamp \"急行灯\"{ Type = Marker; Position = 1, 1.5, 0; }\n"
                + "HidePanel \"a\"{ Kind = PilotLamp; }\n"
                + "HidePanel \"b\"{ Line = 116; Replaces = \"急行灯\"; }\n"
                + "HidePanel \"c\"{ Line = 120; Replaces = \"無い灯\"; }\n"
                + "HidePanel \"d\"{ Image = \"lb.png\"; Replaces = Always; }",
                out ProfileDiagnostics diag);

            Assert.Equal(new[] { "b", "d" }, plan.HidePanels.Select(h => h.Name));
            Assert.Equal(ReplacesKind.Lamp, plan.HidePanels[0].Replaces);
            Assert.Equal("急行灯", plan.HidePanels[0].ReplacesLamp);
            Assert.Equal(ReplacesKind.Always, plan.HidePanels[1].Replaces);
            Assert.Contains("HidePanel「a」には部品の選び方 (Element・Line・Subject・Image・Coverage) が無く、書き換える下の層の HidePanel もありません。この HidePanel を使いません。",
                Texts(diag, ProfileSeverity.Info));
            Assert.Contains("HidePanel「c」の Replaces「無い灯」という Lamp がありません (Active = no で止めた灯も、無いものとして扱います)。この HidePanel を使いません。",
                Texts(diag, ProfileSeverity.Warning));
        }

        [Fact]
        public void RailSimFlaresAreKeptForReports()
        {
            VehicleLightPlan plan = Plan("Headlight{ AttachObject = \"Body\"; SourceCoord = (0.8, 1.6, 10); Direction = (0, 0, 1); MaxDistance = 5; }", out _);

            Assert.Single(plan.RailSimHeadlights);
            Assert.True(plan.ImplicitHeadlight);    // フレアは照らす前照灯ではありません。
        }
    }
}
