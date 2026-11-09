using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 車両の灯火の診断の文 (VehicleReport。車両の仕様 12 章) の試験です。ログの行、正面から見た並び、パネルの部品の表 (CSV)、下書き、scene.txt の節を確かめます。
    /// パネルは PanelTestBase の短い文で、実在の車両のパネルの形だけをまねています。
    /// </summary>
    public class VehicleReportTests : VehicleStateTestBase
    {
        /// <summary>BVE の既定のキーの割り当て (ATS L = 0 キー、E = 3 キー、D = 2 キー) を、仮想キーコードで並べたものです。</summary>
        private static readonly int[] DefaultKeys = { 0x20, 0x2D, 0x2E, 0x24, 0x23, 0x21, 0x22, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x30 };

        private const string Kq1000Body =
            "Car{ Width = 2.80; Height = 3.70; }\n" +
            "HeadlightState{ Subject = ats45; Low = 0; High = 1; BeamKey = L; }\n" +
            "Lamp \"前照灯\"{ Type = Headlight; Position = 1.05, 3.23, -0.62; Mirror = yes; Color = hid; }\n" +
            "DefineSwitch \"通過標識灯\"{ Entry = \"消灯\"; Entry = \"点灯\"; }\n" +
            "Lamp \"通過標識灯\"{ Type = Marker; Position = 0.95, 1.38, -0.35; Mirror = yes; Color = 6000; Lit = \"通過標識灯\", \"点灯\"; }\n" +
            "Lamp \"尾灯\"{ Type = Tail; Position = 0.80, 1.38, -0.33; Mirror = yes; Color = #FF2A10; }\n" +
            "HidePanel \"前照灯の光の絵\"{ Subject = ats45; Image = \"hdlight*.png\"; }\n";

        private static HidePanelTable Resolve(VehicleLightPlan plan, PanelFile file, List<PanelElementInfo> elements, out PanelMatch match)
        {
            match = PanelElementMatcher.Match(file, elements);
            return HidePanelResolver.Resolve(plan.HidePanels, plan.Lamps, file.Path, file, elements, match, Sizes(), new ProfileDiagnostics());
        }

        // ---- パネルと前照灯の状態 -----------------------------------------------------------------

        [Fact]
        public void DescribesThePanelFile()
        {
            PanelFile file = Panel(Kq1000Text, Kq1000Panel);
            List<PanelElementInfo> elements = ElementsOf(file);
            PanelMatch match = PanelElementMatcher.Match(file, elements);

            Assert.Equal(Kq1000Panel + " (Version 1.0、UTF-8、節 9 個 = [This] 1 個 + 計器の節 8 個、BVE の部品と結び付いた節 9 個 / 部品 9 個)",
                VehicleReport.DescribePanel(file, match));
            // BVE の外 (部品の一覧が無いとき) は、結び付きを書きません。
            Assert.Equal(Kq1000Panel + " (Version 1.0、UTF-8、節 9 個 = [This] 1 個 + 計器の節 8 個)", VehicleReport.DescribePanel(file, null));
            Assert.Empty(VehicleReport.DescribeUnmatched(match));

            // 画像が無くて BVE が部品を作らなかった節は、「BVE の部品が見つかりません」として並べます。
            PanelMatch missing = PanelElementMatcher.Match(file, ElementsOf(file, "z.png"));
            List<string> lines = VehicleReport.DescribeUnmatched(missing);
            Assert.Equal("パネルの節のうち、BVE の部品が見つからないもの 1 個 (画像が無いなど。この節は隠せません):", lines[0]);
            Assert.Contains("[DigitalNumber] ats45 z.png", lines[1]);
        }

        [Fact]
        public void DescribesTheHeadlightStateSources()
        {
            Assert.Equal("ats45 (0 = ロー、1 = ハイ、ほか = ロー)。車両のキー ハイとロー ATS L (0 キー) (知らせにだけ使い、状態はパネルの値で決めます)",
                VehicleReport.DescribeHeadlightState(Plan("HeadlightState{ Subject = ats45; Low = 0; High = 1; BeamKey = L; }", out _).HeadlightState, DefaultKeys));

            Assert.Equal("ロー ats213 が 0 でないとき、ハイ ats214 が 0 でないとき (ローと両方なら、ハイ)、どれでもなければ消灯。消灯以外の値を一度読むまでは BveShadow の切り替えで描きます (ConfirmFirst)",
                VehicleReport.DescribeHeadlightState(Plan("HeadlightState{ Low = ats213; High = ats214; Default = Off; ConfirmFirst = yes; }", out _).HeadlightState, null));

            Assert.Equal("点灯は ats83 が 0 でないとき、そうでなければ消灯、ハイ ats18 が 0 でないとき、どれでもなければロー",
                VehicleReport.DescribeHeadlightState(Plan("HeadlightState{ On = ats83; High = ats18; }", out _).HeadlightState, null));

            Assert.Equal("ATS キーを数えます: 点灯と消灯 ATS D (2 キー)、ハイとロー ATS E (3 キー)。初めは消灯。キーは レバーサーが F のときだけ受け付けます",
                VehicleReport.DescribeHeadlightState(Plan("HeadlightState{ PowerKey = D; BeamKey = E; Initial = Off; KeyWhen = Reverser, F; }", out _).HeadlightState, DefaultKeys));

            Assert.Equal("指定がありません (ハイとローは BveShadow の切り替えで決めます)", VehicleReport.DescribeHeadlightState(null, null));
            Assert.Equal(new[] { 213, 214 }, VehicleReport.StatePanelIndices(Plan("HeadlightState{ Low = ats213; High = ats214; Off = ats213, 2; }", out _).HeadlightState));
        }

        // ---- 灯と正面から見た並び -----------------------------------------------------------------

        [Fact]
        public void DescribesLampsInWords()
        {
            VehicleLightPlan plan = Plan(Kq1000Body, out _);
            var state = new VehicleLightState(plan);
            Step(state, PanelValues(45, 1));
            List<string> lines = VehicleReport.DescribeLamps(plan, state);

            Assert.Equal("Lamp「前照灯」 Headlight 2 灯: 運転士から見て右 1.05 m と左 1.05 m、高さ 3.23 m、前の端の面の 0.62 m 奥、HID (4300 K)", lines[0]);
            Assert.Equal("Lamp「通過標識灯」 Marker 2 灯: 運転士から見て右 0.95 m と左 0.95 m、高さ 1.38 m、前の端の面の 0.35 m 奥、6000 K、"
                + "届く距離 6 m、光の縁 75°、点くのは DefineSwitch「通過標識灯」が「点灯」のとき (いまは消えています)", lines[1]);
            // 尾灯は最後尾です。編成の長さを車両から読んでいないので (ini の 20 m)、描きません。
            Assert.StartsWith("Lamp「尾灯」 Tail 2 灯: 運転士から見て右 0.80 m と左 0.80 m、高さ 1.38 m、後ろの端の面の 0.33 m 奥、#FF2A10、", lines[2]);
            Assert.Contains("最後尾 (20.00 m 後ろ)。運転台の視点ではほとんど見えないので、描きません", lines[2]);
            Assert.StartsWith("前照灯の光り方: ロー 12.6°/72 m (光軸 ", lines[3]);
            Assert.Contains("ハイ 9°/160 m (光軸 -0.34°)", lines[3]);

            // 指定の無い車両の暗黙の前照灯は、ini から作ったことと、色が ini の HeadlightColor であることを書きます。
            List<string> implicitLines = VehicleReport.DescribeLamps(Plan("", out _), null);
            Assert.Equal("Lamp「Headlight」 Headlight 2 灯 (BveShadow.ini の HeadlightHeight・HeadlightSpacing から作った前照灯): "
                + "運転士から見て右 1.00 m と左 1.00 m、高さ 3.30 m、前の端の面より 0.30 m 外、BveShadow.ini の HeadlightColor (3400 K)", implicitLines[0]);
        }

        [Fact]
        public void FrontViewListsLampsFromTheViewersLeft()
        {
            VehicleLightPlan plan = Plan(Kq1000Body, out _);
            List<string> lines = VehicleReport.FrontView(plan);

            Assert.Equal("正面から見た灯の並び (見る人の左から右へ。見る人の左が、運転士から見て右 (x が +) です):", lines[0]);
            Assert.Equal("  高さ 3.23 m: ◎ 前照灯 x+1.05   ◎ 前照灯 x-1.05", lines[1]);
            Assert.Equal("  高さ 1.38 m: ○ 通過標識灯 x+0.95   ○ 通過標識灯 x-0.95", lines[2]);
            Assert.Equal("  (◎ 前照灯、○ 急行灯・標識灯、● 尾灯)", lines[3]);
            Assert.Equal("後ろから見た灯の並び (最後尾。見る人の左が、後ろの端から外を向いて右 (x が +) です):", lines[4]);
            Assert.Equal("  高さ 1.38 m: ● 尾灯 x+0.80   ● 尾灯 x-0.80", lines[5]);
        }

        // ---- 運転台の光の絵 -----------------------------------------------------------------------

        [Fact]
        public void DescribesHiddenPartsAndTheKeptIndicator()
        {
            VehicleLightPlan plan = Plan(Kq1000Body + "HidePanel \"同じ絵\"{ Element = 4; }\n", out _);
            PanelFile file = Panel(Kq1000Text, Kq1000Panel);
            List<PanelElementInfo> elements = ElementsOf(file);
            HidePanelTable table = Resolve(plan, file, elements, out PanelMatch match);
            List<string> lines = VehicleReport.DescribeHidePanels(table, file, match, Sizes());
            int line = SectionOf(file, "hdlight2.png").HeaderLine;
            int indicator = SectionOf(file, "z.png").HeaderLine;

            Assert.Equal("HidePanel「前照灯の光の絵」(V1、前照灯を描いている間) → 部品 1 個:", lines[0]);
            Assert.Equal($"  panelA.txt:{line} Element 4 DigitalNumber ats45 hdlight2.png (100%)", lines[1]);
            Assert.StartsWith($"  残した同じ Subject の部品: panelA.txt:{indicator} Element 5 DigitalNumber ats45 z.png (", lines[2]);
            Assert.Equal("HidePanel「同じ絵」(V1、前照灯を描いている間) → 部品 1 個:", lines[3]);
            Assert.Equal($"  panelA.txt:{line} Element 4 DigitalNumber ats45 hdlight2.png (100%) (前の HidePanel と同じ部品です。重なりは 1 つに数えます)", lines[4]);
            Assert.Equal("隠す部品 1 個 (前照灯を描いている間)", lines[5]);
        }

        [Fact]
        public void PanelCsvMarksHiddenPartsAndCandidates()
        {
            VehicleLightPlan plan = Plan(Kq1000Body, out _);
            PanelFile file = Panel(Kq1000Text, Kq1000Panel);
            List<PanelElementInfo> elements = ElementsOf(file);
            HidePanelTable table = Resolve(plan, file, elements, out PanelMatch match);
            string[] rows = VehicleReport.PanelCsv(file, match, table, Sizes()).Replace("\r\n", "\n").TrimEnd('\n').Split('\n');

            Assert.Equal(VehicleReport.PanelCsvHeader, rows[0]);
            Assert.Equal(1 + file.Sections.Count, rows.Length);
            Assert.StartsWith("3-10,This,This,,cab.png,cab_n.png,2048x2048,,0,,yes,", rows[1]);

            string light = rows.Single(r => r.Contains(",hdlight2.png,"));
            string[] cells = light.Split(',');
            Assert.Equal("4", cells[1]);
            Assert.Equal("DigitalNumber", cells[2]);
            Assert.Equal("ats45", cells[3]);
            Assert.Equal("2048x2048", cells[6]);
            Assert.Equal("100", cells[7]);
            Assert.Equal("0 0", cells[9]);
            Assert.Equal("yes", cells[10]);
            Assert.Equal("Headlight", cells[11]);
            Assert.Equal("前照灯の光の絵 (BveShadow.Vehicle.txt:8)", cells[12]);
            Assert.Equal("候補 (画像の名前に light)", cells[14]);

            // 同じ ats45 の表示灯 z.png は、隠さず、候補でもありません。
            string[] z = rows.Single(r => r.Contains(",z.png,")).Split(',');
            Assert.Equal("512x512", z[6]);
            Assert.Equal(string.Empty, z[11]);
            Assert.Equal(string.Empty, z[14]);

            // BVE の外 (部品の一覧が無いとき) は、結べたかの列が空です。
            string[] outside = VehicleReport.PanelCsv(file, null, null, Sizes()).Replace("\r\n", "\n").Split('\n');
            Assert.Equal(string.Empty, outside.Single(r => r.Contains(",hdlight2.png,")).Split(',')[10]);
        }

        // ---- 下書き ---------------------------------------------------------------------------------

        [Fact]
        public void DraftListsCandidatesWithTheirComments()
        {
            PanelFile file = Panel(FwchText, FwchPanel);
            var identity = new VehicleIdentity(@"C:\BveTs\Scenarios\pack\HK1000\Vehicle\1000F.txt", FwchPanel, null, null, "阪急1000系", null);
            string draft = VehicleReport.Draft(identity, file, null, Sizes(), null, new DateTime(2026, 11, 1, 12, 0, 0));

            Assert.Contains("    Vehicle = \"HK1000\\Vehicle\\1000F.txt\";", draft);
            Assert.Contains("[PilotLamp] ats106 HighBeam.png (画面の 79.6%)   コメント: ハイビーム", draft);
            Assert.Contains("[PilotLamp] ats103 LowBeam.png (画面の 79.6%)   コメント: ロービーム", draft);
            // 表示灯 (HighBeamInd.png) は候補にしません。
            Assert.DoesNotContain("HighBeamInd.png", draft);
            Assert.Contains("//     Low = ats106;", draft);
            Assert.Contains("//     Low = ats103;", draft);
            Assert.Contains("//     Subject = ats106, ats103;", draft);
            Assert.Contains("//     Image = \"HighBeam.png\", \"LowBeam.png\";", draft);

            // コメントアウトしていない部分 (PluginHeader と Target) は、そのまま警告なしに読めます。
            var diag = new ProfileDiagnostics();
            VehicleProfileFile read = VehicleProfileCompiler.Load(Encoding.UTF8.GetBytes(draft), "draft.txt", VehicleLayer.V2Distribution, diag);
            Assert.NotNull(read);
            NoWarnings(diag);
            Assert.True(read.Target.Matches(identity, out _));
        }

        [Fact]
        public void DraftHidePanelAndStateCompileWhenUncommented()
        {
            // 京急新1000 の形 (1 つの番号の DigitalNumber) では、Subject = ats45; Low = 0; High = 1; の形を書きます。// を外せば、そのまま読めます。
            PanelFile file = Panel(Kq1000Text, Kq1000Panel);
            var identity = new VehicleIdentity(VehiclePath, Kq1000Panel, null, null, null, null);
            string draft = VehicleReport.Draft(identity, file, null, Sizes(), null, DateTime.Now);
            Assert.Contains("//     Subject = ats45;", draft);
            Assert.Contains("//     Image = \"hdlight2.png\";", draft);

            string uncommented = string.Join("\n", draft.Replace("\r\n", "\n").Split('\n')
                .Select(l => l.StartsWith("// HeadlightState{", StringComparison.Ordinal) || l.StartsWith("// HidePanel", StringComparison.Ordinal)
                    || l.StartsWith("//     ", StringComparison.Ordinal) || l == "// }" || l.StartsWith("// Lamp", StringComparison.Ordinal) ? l.Substring(3) : l));
            var diag = new ProfileDiagnostics();
            VehicleProfileFile read = VehicleProfileCompiler.Load(Encoding.UTF8.GetBytes(uncommented), "draft.txt", VehicleLayer.V2Distribution, diag);
            Assert.NotNull(read);
            NoWarnings(diag);
            Assert.Single(read.States);
            Assert.Single(read.HidePanels);
            Assert.Single(read.Lamps);

            VehicleLightPlan plan = VehicleLightPlan.Build(new[] { read }, identity, ShadowSettings.Default, diag);
            HidePanelTable table = HidePanelResolver.Resolve(plan, file, ElementsOf(file), Sizes(), new ProfileDiagnostics());
            Assert.Equal("hdlight2.png", Assert.Single(table.Results).Hits.Single().Section.ImageName);
        }

        [Fact]
        public void DraftListsTiledLightPicturesSeparately()
        {
            // 1 枚に収まらない光の絵を 2 枚に分けたパネルの形です (1 枚は画面の 12.5%)。候補には入れず、名前で光の絵らしいものとして並べます。
            const string text = "BveTs Instrument Panel 2.00\n[This]\nLeft = 0\nTop = 0\nRight = 2048\nBottom = 2048\nDaytimeImage = cab.png\n"
                + ";前照灯\n[PilotLamp]\nSubject = ats126\nLocation = 0, 1024\nDaytimeImage = light\\lowbeam1_day.png\n"
                + "[PilotLamp]\nSubject = ats126\nLocation = 1024, 1024\nDaytimeImage = light\\lowbeam2_day.png\n"
                + "[PilotLamp]\nSubject = ats10\nLocation = 0, 0\nDaytimeImage = lamp.png\n";
            PanelFile file = Panel(text, @"C:\p\panel\panel12.txt");
            Func<string, ImageSize> sizes = path => path.EndsWith("cab.png", StringComparison.OrdinalIgnoreCase) ? new ImageSize(2048, 2048, ImageFormat.Png)
                : path.EndsWith("lamp.png", StringComparison.OrdinalIgnoreCase) ? new ImageSize(64, 64, ImageFormat.Png)
                : new ImageSize(1024, 512, ImageFormat.Png);
            string draft = VehicleReport.Draft(new VehicleIdentity(@"C:\p\Vehicle12.txt", file.Path, null, null, null, null), file, null, sizes, null, DateTime.Now);

            Assert.Contains("見せかけの光の候補は見つかりませんでした", draft);
            Assert.Contains("名前が光の絵らしいものの、画面の 25% に届かないので候補に入れなかった絵です。", draft);
            Assert.Contains("[PilotLamp] ats126 lowbeam1_day.png (画面の 12.5%)   コメント: 前照灯", draft);
            Assert.Contains("[PilotLamp] ats126 lowbeam2_day.png (画面の 12.5%)", draft);
            // 小さな絵 (lamp.png) は名前に lamp を含んでも並べません。
            Assert.DoesNotContain("lamp.png (画面", draft);

            string csv = VehicleReport.PanelCsv(file, null, null, sizes);
            Assert.Contains("名前だけ (画面の 25% 未満)", csv);
        }

        [Fact]
        public void DraftSaysWhenThereAreNoCandidates()
        {
            PanelFile file = Panel("BveTs Instrument Panel 2.00\n[This]\nDaytimeImage = cab.png\n[PilotLamp]\nSubject = ats10\nDaytimeImage = pl.png\n", @"C:\p\panel.txt");
            string draft = VehicleReport.Draft(new VehicleIdentity(null, null, null, null, null, null), file, null, Sizes(), null, DateTime.Now);
            Assert.Contains("見せかけの光の候補は見つかりませんでした", draft);
            Assert.Contains("// Vehicle = ", draft);
        }

        // ---- プリセット・色・Line と Element ---------------------------------------------------------------

        [Fact]
        public void ReportsPresetsThatMatchTheModuleButNotTheBuild()
        {
            VehicleProfileFile preset = Load(VehicleHeader
                + "Target{ AtsModule = \"keisei.dll\"; AtsModuleHash = \"caaa35d9e70c\"; }\n"
                + "HeadlightState{ Low = ats213; High = ats214; Default = Off; BeamKey = E; }\n"
                + "HidePanel \"光\"{ Subject = ats213, ats214; Kind = PilotLamp, DigitalNumber; Coverage = 25; }\n",
                out _, VehicleLayer.V0Preset, @"C:\ext\BveShadow.Vehicles\Presets\keisei.txt");
            var identity = new VehicleIdentity(VehiclePath, PanelPath, @"C:\v\ats\keisei.dll", new[] { new AtsModuleInfo(@"C:\v\ats\keisei.dll", "8903068f39660000aaaabbbbccccdddd") }, null, null);
            VehicleLightPlan plan = VehicleLightPlan.Build(new[] { preset }, identity, ShadowSettings.Default, new ProfileDiagnostics());
            Assert.False(plan.HasPreset);

            PresetNearMiss miss = Assert.Single(VehicleReport.PresetNearMisses(plan, identity));
            Assert.Equal("プリセット keisei.txt は当てません。keisei.dll (md5 8903068f3966) は、プリセットで番号の意味を確かめたビルドではありません。"
                + "番号を確かめたら、車両の指定 (BveShadow.Vehicles の *.txt) に同じ形で書けます。", VehicleReport.DescribeNearMiss(miss));

            string draft = VehicleReport.Draft(identity, null, null, Sizes(), new[] { miss }, DateTime.Now);
            Assert.Contains("//     Low = ats213;", draft);
            Assert.Contains("//     High = ats214;", draft);
            Assert.Contains("//     Default = Off;", draft);
            Assert.Contains("//     BeamKey = E;", draft);
            Assert.Contains("//     Kind = PilotLamp, DigitalNumber;", draft);

            // 当たったプリセットと、AtsModule が当たらないプリセットは並べません。
            var other = new VehicleIdentity(VehiclePath, PanelPath, @"C:\v\ats\ats.dll", new[] { new AtsModuleInfo(@"C:\v\ats\ats.dll", "8903068f39660000aaaabbbbccccdddd") }, null, null);
            Assert.Empty(VehicleReport.PresetNearMisses(VehicleLightPlan.Build(new[] { preset }, other, ShadowSettings.Default, new ProfileDiagnostics()), other));
        }

        [Fact]
        public void HintsHowToUseTheVehicleColorOnce()
        {
            VehicleLightPlan plan = Plan("Lamp \"前照灯\"{ Type = Headlight; Position = 0.6, 1.3, -0.1; Mirror = yes; Color = hid; }", out _);
            Assert.Null(VehicleReport.HeadlightColorHint(plan, ShadowSettings.Default));
            Assert.Equal("車両の指定の前照灯の色 (HID (4300 K)) を使うには、BveShadow.ini を HeadlightColor = auto にします (いまは HeadlightColor = halogen なので、そちらの色で描きます)。",
                VehicleReport.HeadlightColorHint(plan, Settings("HeadlightColor = halogen")));
            // 色を書いていない車両には知らせません。
            Assert.Null(VehicleReport.HeadlightColorHint(Plan("", out _), Settings("HeadlightColor = halogen")));
        }

        [Fact]
        public void LineAndElementInFilesForManyPanelsGetANote()
        {
            // Target の無い作者のファイル (同じフォルダーの車両すべてに当たる) で Line を使うと、知らせます。
            VehicleLightPlan plan = Plan("HidePanel \"光\"{ Line = 116; }", out _);
            KeyValuePair<HidePanelPlan, string> note = Assert.Single(VehicleReport.LineElementNotes(plan));
            Assert.StartsWith("HidePanel「光」は Line で選んでいます。この指定は何枚ものパネルの車両に当たるかもしれません。", note.Value);
            Assert.Equal(2, note.Key.Line);

            // Panel 欄で 1 枚に絞っていれば、知らせません。Subject と Image で選ぶ指定にも知らせません。
            Assert.Empty(VehicleReport.LineElementNotes(Plan("HidePanel \"光\"{ Panel = \"Panel_v\\panelA.txt\"; Line = 116; }", out _)));
            Assert.Empty(VehicleReport.LineElementNotes(Plan("HidePanel \"光\"{ Subject = ats45; Image = \"hdlight*.png\"; }", out _)));
        }

        [Fact]
        public void NamesForDiagnosticFiles()
        {
            Assert.Equal("1081_2012", VehicleReport.FileStem(@"C:\pack\Vehicle\1081_2012.txt"));
            Assert.Equal("Vehicle_-_コピー", VehicleReport.FileStem(@"C:\HS9000\Vehicle - コピー.txt"));
            Assert.Equal("vehicle", VehicleReport.FileStem(null));
            Assert.Equal(@"KEIKYU1000s_VehiclePac\Vehicle\1081_2012.txt", VehicleReport.PathTail(@"G:\BveTs\Scenarios\redballoon\KEIKYU1000s_VehiclePac\Vehicle\1081_2012.txt", 3));
            Assert.Equal(@"pack\a.txt", VehicleReport.PathTail(@"C:\pack\a.txt", 3));
            Assert.Null(VehicleReport.PathTail(null, 3));
        }

        // ---- scene.txt --------------------------------------------------------------------------

        [Fact]
        public void CaptureSectionDescribesTheFrame()
        {
            VehicleLightPlan plan = Plan(Kq1000Body, out _);
            var state = new VehicleLightState(plan);
            Step(state, PanelValues(45, 1));
            var builder = new VehicleLightOutputBuilder(plan);
            builder.Update(state, ShadowSettings.Default);
            VehicleOrigin origin = VehicleOrigin.FromSettings(ShadowSettings.Default);

            string text = VehicleReport.DescribeCapture(plan, state, builder.Output, origin, "auto", 0, 1, "部品の描画を飛ばします", "ats45", null);
            Assert.Contains("  使うファイル: [V1] BveShadow.Vehicle.txt", text);
            Assert.Contains("  前照灯の状態: ハイ (車両の ats45)", text);
            Assert.Contains("  点いている灯: 前照灯 2 灯 (描くのは 2 灯にまとめたもの)、急行灯・標識灯・尾灯 2 灯 (このフレームで描いたにじみ 0 灯)", text);
            Assert.Contains("  運転台の光の絵: 隠している部品 1 個 (部品の描画を飛ばします)", text);
            Assert.Contains("  灯の原点: 前の端は目の 1.50 m 前、目は中心線の上 (VehicleOrigin = auto: ini)", text);

            Assert.Contains("ini の VehicleProfile = off",
                VehicleReport.DescribeCapture(null, null, VehicleLightOutput.None, default(VehicleOrigin), null, 0, 0, null, null, "ini の VehicleProfile = off なので読んでいません。"));
        }
    }
}
