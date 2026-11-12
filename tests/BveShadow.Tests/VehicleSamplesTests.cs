using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 配布する車両の灯火の指定の見本 (samples\BveShadow.Vehicles) と、同梱のプリセット (Presets) の試験です (車両の仕様 14 章)。
    /// どれも警告なしに読めて、想定した車両に当たり、想定した部品を隠すことを確かめます。
    /// パネルは PanelTestBase の短い文 (実在のパネルの形だけをまねたもの) で、車両のパスは形だけまねた架空のものです。
    /// </summary>
    public class VehicleSamplesTests : VehicleStateTestBase
    {
        private const string Root = @"C:\BveTs\Scenarios\";

        private static string VehicleSamplePath(string fileName) => Path.Combine(AppContext.BaseDirectory, "BveShadow.Vehicles", fileName);

        private static string PresetPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "BveShadow.Vehicles", "Presets", fileName);

        /// <summary>見本を読み、致命的なエラーも警告も無いことを確かめます (情報は出てもかまいません)。</summary>
        private static VehicleProfileFile LoadSample(string path, VehicleLayer layer)
        {
            var diag = new ProfileDiagnostics();
            VehicleProfileFile file = VehicleProfileCompiler.Load(File.ReadAllBytes(path), path, layer, diag);
            Assert.True(diag.Messages.All(m => m.Severity == ProfileSeverity.Info), string.Join(Environment.NewLine, diag.Messages.Select(m => m.ToString())));
            Assert.NotNull(file);
            Assert.Equal(ProfileText.Utf8Bom, file.EncodingName);
            return file;
        }

        private static VehicleProfileFile Redballoon => LoadSample(VehicleSamplePath("redballoon_KEIKYU1000s.txt"), VehicleLayer.V2Distribution);
        private static VehicleProfileFile Fwch => LoadSample(VehicleSamplePath("FWCH_hankyu1000_1300.txt"), VehicleLayer.V2Distribution);
        private static VehicleProfileFile Keihin => LoadSample(VehicleSamplePath("KEIHIN_KEIKYU600.txt"), VehicleLayer.V2Distribution);
        private static VehicleProfileFile CatsPreset => LoadSample(PresetPath("C-ATS.txt"), VehicleLayer.V0Preset);
        private static VehicleProfileFile KeiseiPreset => LoadSample(PresetPath("keisei.txt"), VehicleLayer.V0Preset);

        private static VehicleIdentity Vehicle(string vehicle, string panel, string module, string md5)
            => new VehicleIdentity(Root + vehicle, panel, Path.Combine(Path.GetDirectoryName(Root + vehicle), "ats", "entry.dll"),
                new[] { new AtsModuleInfo(Root + module, md5) }, "試験の車両", Root + "test.txt");

        /// <summary>見本と識別から計画を作り、計画の知らせに警告が無いことを確かめます。</summary>
        private static VehicleLightPlan Build(VehicleIdentity identity, params VehicleProfileFile[] files)
        {
            var diag = new ProfileDiagnostics();
            VehicleLightPlan plan = VehicleLightPlan.Build(files, identity, ShadowSettings.Default, diag);
            Assert.True(diag.Messages.All(m => m.Severity == ProfileSeverity.Info), string.Join(Environment.NewLine, diag.Messages.Select(m => m.ToString())));
            return plan;
        }

        /// <summary>計画の HidePanel をパネルに当て、隠す部品の画像の名前 (昼の絵、無ければ夜の絵) を返します。</summary>
        private static string[] Hidden(VehicleLightPlan plan, string panelText, string panelPath, bool presets = true)
        {
            PanelFile file = Panel(panelText, panelPath);
            List<PanelElementInfo> elements = ElementsOf(file);
            var diag = new ProfileDiagnostics();
            HidePanelTable table = HidePanelResolver.Resolve(plan, file, elements, Sizes(), diag);
            Assert.True(diag.Messages.All(m => m.Severity == ProfileSeverity.Info), string.Join(Environment.NewLine, diag.Messages.Select(m => m.ToString())));
            var lines = new HashSet<int>(HeaderLines(elements, table.IndicesFor(table.MaskFor(true, true, true, true, presets))));
            // 夜だけ光る絵 (昼は透明な null.png) は、夜の絵の名前にします。
            return file.Sections.Where(s => lines.Contains(s.HeaderLine))
                .Select(s => s.ImageName == "null.png" ? PanelSection.FileNameOf(s.NighttimeImage) : s.ImageName)
                .ToArray();
        }

        // ---- どれも警告なしに読めること ---------------------------------------------

        [Fact]
        public void AllSamplesReadWithoutWarnings()
        {
            string directory = Path.Combine(AppContext.BaseDirectory, "BveShadow.Vehicles");
            string[] samples = Directory.GetFiles(directory, "*.txt", SearchOption.TopDirectoryOnly).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            string[] presets = Directory.GetFiles(Path.Combine(directory, "Presets"), "*.txt").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "FWCH_hankyu1000_1300.txt", "KEIHIN_KEIKYU600.txt", "redballoon_KEIKYU1000s.txt" }, samples);
            Assert.Equal(new[] { "C-ATS.txt", "keisei.txt" }, presets);

            foreach (string name in samples)
            {
                VehicleProfileFile file = LoadSample(Path.Combine(directory, name), VehicleLayer.V2Distribution);
                Assert.Equal("Vehicle", file.Header.Type);
                Assert.NotNull(file.Target);
                Assert.False(string.IsNullOrEmpty(file.Header.Name));
            }
            foreach (string name in presets)
            {
                VehicleProfileFile file = LoadSample(Path.Combine(directory, "Presets", name), VehicleLayer.V0Preset);
                Assert.True(file.UsesHash);
                // プリセットには灯の位置を書きません (車両ごとに違うため)。
                Assert.Empty(file.Lamps);
            }
        }

        [Fact]
        public void SamplesAlsoReadAsAuthorFiles()
        {
            // 車両の作者がパックの根に BveShadow.Vehicle.txt として置いても (1 つ上のフォルダーの層)、同じく警告なしに読めます。
            LoadSample(VehicleSamplePath("redballoon_KEIKYU1000s.txt"), VehicleLayer.V1Parent);
            LoadSample(VehicleSamplePath("FWCH_hankyu1000_1300.txt"), VehicleLayer.V1Author);
        }

        // ---- 京急新1000 (redballoon) -------------------------------------------------

        [Fact]
        public void RedballoonSampleMatchesBothVehicleFolders()
        {
            VehicleProfileFile file = Redballoon;
            Assert.True(file.Target.Matches(Vehicle(@"redballoon\KEIKYU1000s_VehiclePac\Vehicle\1081_2012.txt", null, "a.dll", null), out _));
            Assert.True(file.Target.Matches(Vehicle(@"redballoon\KEIKYU1000s_VehiclePac\Vehicle_M\1325_2016.txt", null, "a.dll", null), out _));
            Assert.False(file.Target.Matches(Vehicle(@"redballoon\KEIKYU2100_N1000\vehicle\2141_2012.txt", null, "a.dll", null), out string reason));
            Assert.Contains("Vehicle", reason);
        }

        [Fact]
        public void RedballoonSampleBuildsLampsStateAndHides()
        {
            VehicleIdentity identity = Vehicle(@"redballoon\KEIKYU1000s_VehiclePac\Vehicle\1081_2012.txt", Kq1000Panel,
                @"redballoon\KEIKYU1000s_VehiclePac\C-ATS\C_ATS.dll", "e1d0a625973f0000aaaabbbbccccdddd");
            VehicleLightPlan plan = Build(identity, CatsPreset, Redballoon);

            Assert.True(plan.HasPreset);
            Assert.True(plan.HasAuthorProfile);
            Assert.False(plan.ImplicitHeadlight);
            Assert.Equal(2, plan.HeadlightCount);
            Assert.Equal(4, plan.GlowCount);
            LampPlan[] heads = plan.Lamps.Where(l => l.Type == LampType.Headlight).ToArray();
            Assert.Equal(new[] { 1.05f, -1.05f }, heads.Select(l => l.Position.X));
            Assert.All(heads, l => Assert.Equal(4300f, l.Kelvin));
            Assert.All(plan.Lamps.Where(l => l.Type == LampType.Tail), l => Assert.Equal(LampEnd.Rear, l.End));
            Assert.Equal(2.80f, plan.Car.Width);

            Assert.Equal(45, plan.HeadlightState.Subject);
            Assert.Equal(KeyL, plan.HeadlightState.BeamKey);
            Assert.Equal(new[] { "消灯", "点灯" }, Assert.Single(plan.Switches).Entries);

            // 見本の HidePanel とプリセットの HidePanel は、どちらも光の絵 hdlight2.png だけに当たります。表示灯 z.png は残ります。
            Assert.Equal(new[] { "hdlight2.png" }, Hidden(plan, Kq1000Text, Kq1000Panel));
            Assert.Equal(new[] { "hdlight2.png" }, Hidden(plan, Kq1000Text, Kq1000Panel, presets: false));

            // ats45 が 0 ならロー、1 ならハイです (C-ATS には消灯の状態が無いので、待たずに合わせます)。
            var state = new VehicleLightState(plan);
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, 0), high: true));
            Assert.Equal(HeadlightDecider.VehiclePanel, state.Decider);
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(45, 1)));

            // 通過標識灯は BveShadow のスイッチで、初めは消灯です。尾灯は 144 m 後ろなので描きません (Car に長さを書いていないので、ini の長さ)。
            int marker = LampIndex(state, "通過標識灯");
            Assert.False(state.IsLit(marker));
        }

        /// <summary>docs/vehicle-syntax.md 11 章の BveShadow.user.txt の例 (京急新1000 を絞る Vehicle ブロックのあるもの) です。</summary>
        private static VehicleProfileFile DocUserExample()
        {
            string[] lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "vehicle-syntax.md"));
            var block = new List<string>();
            bool inside = false, found = false;
            foreach (string line in lines)
            {
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    found = inside && block.Any(l => l.Contains("PluginType = User;")) && block.Any(l => l.Contains("KEIKYU1000s_VehiclePac"));
                    if (found) break;
                    inside = !inside;
                    block.Clear();
                    continue;
                }
                if (inside) block.Add(line);
            }
            Assert.True(found, "文書に BveShadow.user.txt の例が見つかりません。");
            var diag = new ProfileDiagnostics();
            VehicleProfileFile file = VehicleProfileCompiler.Load(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", block)), "BveShadow.user.txt", VehicleLayer.V4User, diag);
            Assert.True(diag.Messages.All(m => m.Severity == ProfileSeverity.Info), string.Join(Environment.NewLine, diag.Messages.Select(m => m.ToString())));
            Assert.NotNull(file);
            return file;
        }

        [Fact]
        public void RedballoonUserExampleKeepsTheCabPictureAndLightsTheMarker()
        {
            // 文書の BveShadow.user.txt の例は、見本の HidePanel と同梱のプリセットの HidePanel の両方を止めるので、光の絵 hdlight2.png が残ります。
            VehicleIdentity identity = Vehicle(@"redballoon\KEIKYU1000s_VehiclePac\Vehicle_M\1325_2016.txt", Kq1000Panel,
                @"redballoon\KEIKYU1000s_VehiclePac\C-ATS\C_ATS.dll", "e1d0a625973f0000aaaabbbbccccdddd");
            VehicleLightPlan plan = Build(identity, CatsPreset, Redballoon, DocUserExample());
            Assert.Empty(plan.HidePanels);
            Assert.Empty(Hidden(plan, Kq1000Text, Kq1000Panel));

            // 見本の HidePanel だけを止めても、プリセットの HidePanel が同じ絵を隠します (文書の例で両方を止める理由)。
            var diag = new ProfileDiagnostics();
            VehicleProfileFile onlySample = VehicleProfileCompiler.Load(System.Text.Encoding.UTF8.GetBytes(UserHeader
                + "Vehicle \"redballoon\\KEIKYU1000s_VehiclePac\\*\\*.txt\"{ HidePanel \"前照灯の光の絵\"{ Active = no; } }"), "BveShadow.user.txt", VehicleLayer.V4User, diag);
            Assert.Equal(new[] { "hdlight2.png" }, Hidden(Build(identity, CatsPreset, Redballoon, onlySample), Kq1000Text, Kq1000Panel));

            // 前照灯の明るさはビームの Intensity で変わり、灯の Intensity (重み) は 1 のままです。色は灯の Color です。
            Assert.Equal(0.8f, plan.HighBeam.Intensity);
            Assert.Equal(0.64f, plan.LowBeam.Intensity);
            Assert.All(plan.Lamps.Where(l => l.Type == LampType.Headlight), l => Assert.Equal(5000f, l.Kelvin));

            // Vehicle ブロックの中の DefineSwitch で、通過標識灯は初めから点いています。
            var state = new VehicleLightState(plan);
            Step(state, PanelValues(45, 0));
            Assert.True(state.IsLit(LampIndex(state, "通過標識灯")));
            Assert.True(state.IsLit(LampIndex(state, "通過標識灯", mirrored: true)));
        }

        // ---- 阪急1000・1300 (FWCH) ---------------------------------------------------

        [Fact]
        public void FwchSampleMatchesFwchAndHankyuTrainPack()
        {
            VehicleProfileFile file = Fwch;
            Assert.True(file.Target.Matches(Vehicle(@"FWCH\hankyu1000_1300\Vehicle\1000F.txt", null, "a.dll", null), out _));
            Assert.True(file.Target.Matches(Vehicle(@"HankyuTrainPack\J9\HK1000_1300\Vehicle_up\1000F_1120.txt", null, "a.dll", null), out _));
            Assert.True(file.Target.Matches(Vehicle(@"HankyuTrainPack\J9\HK1000_1300\Vehicle\1300F.txt", null, "a.dll", null), out _));
            Assert.False(file.Target.Matches(Vehicle(@"FWCH\hankyu2800\Vehicle\2815F_CSCoff.txt", null, "a.dll", null), out _));
        }

        [Fact]
        public void FwchSampleHidesTheBeamPicturesAndWaitsForTheFirstValue()
        {
            VehicleLightPlan plan = Build(Vehicle(@"FWCH\hankyu1000_1300\Vehicle\1000F.txt", FwchPanel, @"FWCH\hankyu1000_1300\Ats\Other.dll", null), Fwch);
            Assert.True(plan.HeadlightState.ConfirmFirst);
            Assert.Equal(HeadlightMode.Off, plan.HeadlightState.Default);

            // 光の絵 HighBeam.png・LowBeam.png だけを隠し、表示灯 HighBeamInd.png・LowBeamInd.png は残します。
            Assert.Equal(new[] { "HighBeam.png", "LowBeam.png" }, Hidden(plan, FwchText, FwchPanel));

            // 両方 0 のうちは BveShadow の切り替えです。どちらかが 1 になったら、そのあとは両方 0 で消灯です。
            var state = new VehicleLightState(plan);
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(), high: true));
            Assert.Equal(HeadlightUnknown.WaitingForValue, state.Unknown);
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(103, 1), high: true));
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(106, 1)));
            Assert.Equal(HeadlightMode.Off, Step(state, PanelValues(), high: true));
        }

        [Fact]
        public void FwchNumberedAlternativeOnlyMatchesTheFwchPanel()
        {
            // 見本の終わりのコメントにある、番号で書く HidePanel の例です。警告なしに読めて、Panel はパックの名前から比べるので、
            // HankyuTrainPack の同じ名前のパネル (Panel\1000\1000F.txt) には当たりません。
            string line = File.ReadAllLines(VehicleSamplePath("FWCH_hankyu1000_1300.txt")).Single(l => l.StartsWith("// HidePanel", StringComparison.Ordinal)).Substring(3);
            var diag = new ProfileDiagnostics();
            VehicleProfileFile file = VehicleProfileCompiler.Load(System.Text.Encoding.UTF8.GetBytes(VehicleHeader + line), "BveShadow.Vehicle.txt", VehicleLayer.V1Author, diag);
            Assert.True(diag.Messages.All(m => m.Severity == ProfileSeverity.Info), string.Join(Environment.NewLine, diag.Messages.Select(m => m.ToString())));
            HidePanelSpec hide = Assert.Single(file.HidePanels);
            Assert.True(PathPattern.MatchSuffix(hide.Panels[0], Root + @"FWCH\hankyu1000_1300\Panel\1000\1000F.txt"));
            Assert.False(PathPattern.MatchSuffix(hide.Panels[0], Root + @"HankyuTrainPack\J9\HK1000_1300\Panel\1000\1000F.txt"));
            Assert.Equal(new[] { "HighBeam.png", "LowBeam.png" }, hide.Images);
        }

        // ---- 京急600 (KEIHIN) --------------------------------------------------------

        [Fact]
        public void KeihinSampleFollowsKeiseiNumbersAndTheExpressLampSwitch()
        {
            VehicleIdentity identity = Vehicle(@"KEIHIN\KEIKYU600\6011.txt", Kq600Panel, @"KEIHIN\KEIKYU600\ATS\8F\TOYO\keisei.dll", "43739da3825066556859448a86665e36");
            Assert.True(Keihin.Target.Matches(identity, out _));
            VehicleLightPlan plan = Build(identity, KeiseiPreset, Keihin);
            Assert.True(plan.HasPreset);
            Assert.Equal(2, plan.HeadlightCount);
            Assert.Equal(4, plan.GlowCount);

            // 夜の絵の lb.png・hb.png だけを隠し、上向の表示灯 hb_.png と急行灯のスイッチ sw_b.png、Subject = true の運転台の絵は残します。
            Assert.Equal(new[] { "lb.png", "hb.png" }, Hidden(plan, Kq600Text, Kq600Panel));

            // プリセットと重ねたので、ConfirmFirst はプリセットの既定 (yes) のままです。両方 0 のうちは BveShadow の切り替えで、
            // 一度値を読んだあとは両方 0 で消灯です。
            var state = new VehicleLightState(plan);
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(), high: true));
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(213, 1)));
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(214, 1)));
            Assert.Equal(HeadlightMode.Off, Step(state, PanelValues(), high: true));

            // 見本だけなら (プリセットの無い版の keisei.dll)、ConfirmFirst は V2 の既定 (no) で、両方 0 なら初めから消灯です。
            VehicleLightState alone = new VehicleLightState(Build(identity, Keihin));
            Assert.Equal(HeadlightMode.Off, Step(alone, PanelValues(), high: true));

            // 急行灯は ats224 が 1 の間だけ点きます。
            int express = LampIndex(state, "急行灯");
            Step(state, PanelValues(214, 1, 224, 0));
            Assert.False(state.IsLit(express));
            Step(state, PanelValues(214, 1, 224, 1));
            Assert.True(state.IsLit(express));
            Assert.True(state.IsLit(LampIndex(state, "急行灯", mirrored: true)));
        }

        // ---- 同梱のプリセット ----------------------------------------------------------

        [Theory]
        [InlineData("e1d0a625973fee562cf635229aa3a1f6", true)]
        [InlineData("f0970f5dab5c00000000000000000000", true)]
        [InlineData("19f716eb361e00000000000000000000", false)]   // 別のファイル (C_ATS_.dll) の md5
        public void CatsPresetMatchesOnlyCheckedBuilds(string md5, bool expected)
        {
            VehicleIdentity identity = Vehicle(@"pack\Vehicle\a.txt", null, @"pack\C-ATS\C_ATS.dll", md5);
            Assert.Equal(expected, CatsPreset.Target.Matches(identity, out _));
            // DLL の名前が違えば、md5 が同じでも当てません。
            Assert.False(CatsPreset.Target.Matches(Vehicle(@"pack\Vehicle\a.txt", null, @"pack\C-ATS\other.dll", md5), out _));
        }

        [Theory]
        [InlineData("caaa35d9e70c52601e16e2ab97bd4567", true)]
        [InlineData("3c713d1e59d200000000000000000000", true)]
        [InlineData("3586bc398ef200000000000000000000", true)]
        [InlineData("43739da3825066556859448a86665e36", true)]
        [InlineData("11e7693c658100000000000000000000", true)]
        [InlineData("8903068f396600000000000000000000", false)]   // 確かめていないビルド
        [InlineData("47b87923ea7900000000000000000000", false)]   // x64 の確かめていないビルド
        public void KeiseiPresetMatchesOnlyCheckedBuilds(string md5, bool expected)
        {
            VehicleIdentity identity = Vehicle(@"pack\vehicles\a.txt", null, @"pack\ats\keisei.dll", md5);
            Assert.Equal(expected, KeiseiPreset.Target.Matches(identity, out _));
        }

        [Fact]
        public void PresetsHideOnlyLargeBeamPictures()
        {
            // C-ATS: ats45 の光の絵 (100%) だけを隠し、表示灯 z.png (6% ほど) は残します。プリセットなので VehiclePanelHide = profile では隠しません。
            VehicleLightPlan cats = Build(Vehicle(@"pack\Vehicle\a.txt", Kq1000Panel, @"pack\C-ATS\C_ATS.dll", "e1d0a625973fee562cf635229aa3a1f6"), CatsPreset);
            Assert.True(cats.ImplicitHeadlight);
            Assert.Equal(new[] { "hdlight2.png" }, Hidden(cats, Kq1000Text, Kq1000Panel));
            Assert.Empty(Hidden(cats, Kq1000Text, Kq1000Panel, presets: false));

            // keisei.dll: 夜だけ出す光の絵 lb.png・hb.png を隠し、表示灯 hb_.png は残します。
            VehicleLightPlan keisei = Build(Vehicle(@"pack\a.txt", Kq600Panel, @"pack\ats\keisei.dll", "43739da3825066556859448a86665e36"), KeiseiPreset);
            Assert.Equal(new[] { "lb.png", "hb.png" }, Hidden(keisei, Kq600Text, Kq600Panel));
        }

        /// <summary>BveShadow.dll に入れたプリセットだけ (ファイルは無し) で作った計画が、見本のファイルで作った計画と同じことを確かめます。</summary>
        [Fact]
        public void BuiltInPresetsBuildTheSamePlansAsTheSampleFiles()
        {
            VehicleCatalog.ClearCache();
            string extension = Path.Combine(Path.GetTempPath(), "BveShadowNoExtension-" + Guid.NewGuid().ToString("N"));
            VehicleLightPlan FromBuiltIns(VehicleIdentity identity)
            {
                var diag = new ProfileDiagnostics();
                List<VehicleFileRef> found = VehicleCatalog.FindFiles(identity, extension, "on", null, BuiltInPresets.Embedded);
                Assert.Equal(new[] { "C-ATS.txt", "keisei.txt" }, found.Select(f => Path.GetFileName(f.Path)));
                List<VehicleProfileFile> files = VehicleCatalog.LoadAll(found, diag);
                Assert.True(diag.Messages.All(m => m.Severity == ProfileSeverity.Info), string.Join(Environment.NewLine, diag.Messages.Select(m => m.ToString())));
                Assert.All(files, f => Assert.True(f.BuiltIn));
                return Build(identity, files.ToArray());
            }

            VehicleIdentity cats = Vehicle(@"pack\Vehicle\a.txt", Kq1000Panel, @"pack\C-ATS\C_ATS.dll", "e1d0a625973fee562cf635229aa3a1f6");
            VehicleLightPlan catsBuiltIn = FromBuiltIns(cats);
            VehicleLightPlan catsSample = Build(cats, CatsPreset, KeiseiPreset);
            Assert.True(catsBuiltIn.HasPreset);
            Assert.Equal(catsSample.HasPreset, catsBuiltIn.HasPreset);
            Assert.Equal(catsSample.ImplicitHeadlight, catsBuiltIn.ImplicitHeadlight);
            Assert.Equal(catsSample.HeadlightState.Subject, catsBuiltIn.HeadlightState.Subject);
            Assert.Equal(catsSample.HeadlightState.BeamKey, catsBuiltIn.HeadlightState.BeamKey);
            Assert.Equal(Hidden(catsSample, Kq1000Text, Kq1000Panel), Hidden(catsBuiltIn, Kq1000Text, Kq1000Panel));
            Assert.Equal(new[] { "hdlight2.png" }, Hidden(catsBuiltIn, Kq1000Text, Kq1000Panel));

            VehicleIdentity keisei = Vehicle(@"pack\a.txt", Kq600Panel, @"pack\ats\keisei.dll", "43739da3825066556859448a86665e36");
            VehicleLightPlan keiseiBuiltIn = FromBuiltIns(keisei);
            VehicleLightPlan keiseiSample = Build(keisei, CatsPreset, KeiseiPreset);
            Assert.True(keiseiBuiltIn.HasPreset);
            Assert.Equal(keiseiSample.HeadlightState.Subject, keiseiBuiltIn.HeadlightState.Subject);
            Assert.Equal(keiseiSample.HeadlightState.BeamKey, keiseiBuiltIn.HeadlightState.BeamKey);
            Assert.Equal(new[] { "lb.png", "hb.png" }, Hidden(keiseiBuiltIn, Kq600Text, Kq600Panel));
            Assert.Equal(Hidden(keiseiSample, Kq600Text, Kq600Panel), Hidden(keiseiBuiltIn, Kq600Text, Kq600Panel));

            Assert.False(Directory.Exists(extension));
            VehicleCatalog.ClearCache();
        }

        [Fact]
        public void KeiseiPresetWaitsUntilTheFirstBeamValue()
        {
            VehicleLightPlan plan = Build(Vehicle(@"pack\a.txt", Kq600Panel, @"pack\ats\keisei.dll", "caaa35d9e70c52601e16e2ab97bd4567"), KeiseiPreset);
            var state = new VehicleLightState(plan);
            // プリセットの ConfirmFirst (既定 yes) で、両方 0 のうちは BveShadow の切り替えのままです (プラグインが番号を出していない車両で消えたままにしないため)。
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(), high: true));
            Assert.Equal(HeadlightDecider.BveShadow, state.Decider);
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(213, 1), high: true));
            Assert.Equal(HeadlightMode.Off, Step(state, PanelValues(), high: true));
        }
    }
}
