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
    /// HidePanel の選び方と守り (車両の仕様 5.9・8.5)、Replaces ごとの組と和集合 (8.6) の試験です。
    /// パネルは PanelTestBase の短い文で、実在の車両のパネルの形だけをまねています。
    /// </summary>
    public class HidePanelResolverTests : PanelTestBase
    {
        private static HidePanelTable Resolve(string body, string panelText, string panelPath, out ProfileDiagnostics diag, out PanelFile file,
            out List<PanelElementInfo> elements, List<string> reads = null, params string[] missing)
        {
            VehicleLightPlan plan = Plan(body, out _);
            file = Panel(panelText, panelPath);
            elements = ElementsOf(file, missing);
            diag = new ProfileDiagnostics();
            return HidePanelResolver.Resolve(plan, file, elements, Sizes(reads), diag);
        }

        private static int[] HiddenLines(HidePanelTable table, List<PanelElementInfo> elements, bool headlight = true, bool marker = true, bool tail = true, bool always = true, bool presets = true)
            => HeaderLines(elements, table.IndicesFor(table.MaskFor(headlight, marker, tail, always, presets)));

        private static int Line(PanelFile file, string imageName) => SectionOf(file, imageName).HeaderLine;

        // ---- 京急新1000 の形: 同じ ats45 の全画面の光の絵と小さな表示灯 -----------------------------

        [Fact]
        public void SubjectOnlyIsNarrowedToLargePicturesAndKeepsTheIndicator()
        {
            var reads = new List<string>();
            HidePanelTable table = Resolve("HidePanel \"前照灯の光の絵\"{ Subject = ats45; }", Kq1000Text, Kq1000Panel,
                out ProfileDiagnostics diag, out PanelFile file, out List<PanelElementInfo> elements, reads);

            HidePanelResult result = Assert.Single(table.Results);
            Assert.True(result.Used);
            Assert.True(result.AutoCoverage);
            Assert.Equal(25, result.Coverage);
            Assert.Equal("hdlight2.png", Assert.Single(result.Hits).Section.ImageName);
            Assert.Equal("z.png", Assert.Single(result.Narrowed).Section.ImageName);
            Assert.Contains("HidePanel「前照灯の光の絵」は Subject だけで選んでいるので、画面の 25% 以上を覆う絵だけに絞りました (1 個)。z.png は残しました。",
                Texts(diag, ProfileSeverity.Info));
            NoWarnings(diag);

            HideGroup group = Assert.Single(table.Groups);
            Assert.Equal(ReplacesKind.Headlight, group.Replaces);
            Assert.False(group.FromPreset);
            Assert.Equal(new[] { Line(file, "hdlight2.png") }, HiddenLines(table, elements));
            Assert.Empty(table.IndicesFor(table.MaskFor(false, true, true, true, true)));

            // 画像の大きさは、ats45 の 2 つの候補の分と [This] の範囲を出すのに要る分だけ読みます。
            Assert.Equal(new[] { "hdlight2.png", "z.png" }, reads.Distinct().OrderBy(n => n));
        }

        [Fact]
        public void SubjectAndImageNeedNoImageSizes()
        {
            var reads = new List<string>();
            HidePanelTable table = Resolve("HidePanel \"光\"{ Subject = ats45; Image = \"hdlight*.png\"; }", Kq1000Text, Kq1000Panel,
                out ProfileDiagnostics diag, out PanelFile file, out List<PanelElementInfo> elements, reads);

            Assert.False(table.Results[0].AutoCoverage);
            Assert.Equal(new[] { Line(file, "hdlight2.png") }, HiddenLines(table, elements));
            Assert.Empty(reads);
            NoWarnings(diag);
        }

        [Fact]
        public void CoverageZeroTurnsOffTheNarrowing()
        {
            HidePanelTable table = Resolve("HidePanel \"光\"{ Subject = ats45; Coverage = 0; }", Kq1000Text, Kq1000Panel,
                out ProfileDiagnostics diag, out PanelFile file, out List<PanelElementInfo> elements);

            Assert.False(table.Results[0].AutoCoverage);
            Assert.Equal(new[] { Line(file, "hdlight2.png"), Line(file, "z.png") }, HiddenLines(table, elements));
            NoWarnings(diag);
        }

        // ---- 阪急1000 の形: HighBeam.png と表示灯 HighBeamInd.png ------------------------------------

        [Fact]
        public void ImagePatternDoesNotHitTheIndicatorWithALongerName()
        {
            HidePanelTable table = Resolve("HidePanel \"光の絵\"{ Image = \"HighBeam.png\", \"LowBeam.png\"; }", FwchText, FwchPanel,
                out ProfileDiagnostics diag, out PanelFile file, out List<PanelElementInfo> elements);

            Assert.Equal(new[] { Line(file, "HighBeam.png"), Line(file, "LowBeam.png") }, HiddenLines(table, elements));
            Assert.DoesNotContain(Line(file, "HighBeamInd.png"), HiddenLines(table, elements));
            NoWarnings(diag);
        }

        [Fact]
        public void TwoSubjectsAreNarrowedToTheBehindPanelPictures()
        {
            HidePanelTable table = Resolve("HidePanel \"光の絵\"{ Subject = ats103, ats106; }", FwchText, FwchPanel,
                out ProfileDiagnostics diag, out PanelFile file, out List<PanelElementInfo> elements);

            HidePanelResult result = table.Results[0];
            Assert.True(result.AutoCoverage);
            Assert.Equal(new[] { Line(file, "HighBeam.png"), Line(file, "LowBeam.png") }, HiddenLines(table, elements));
            Assert.Equal(new[] { "HighBeamInd.png", "LowBeamInd.png" }, result.Narrowed.Select(h => h.Section.ImageName));
            Assert.Equal(8, table.TotalElements);   // [This] の背景を除いた部品の数
            NoWarnings(diag);
        }

        [Fact]
        public void CoverageIsMeasuredAgainstTheThisRange()
        {
            PanelFile file = Panel(FwchText, FwchPanel);
            Func<string, ImageSize> sizes = Sizes();

            // HighBeam.png (2048x1024 を 0,0 に) は [This] の範囲 (53〜2048, 50〜1274) の 1995x974 / 1995x1224 を覆います。
            double share = HidePanelResolver.CoverageOf(SectionOf(file, "HighBeam.png"), null, file, sizes);
            Assert.Equal(100.0 * 974 / 1224, share, 6);
            Assert.True(HidePanelResolver.CoverageOf(SectionOf(file, "HighBeamInd.png"), null, file, sizes) < 1);

            // 京急新1000 の DigitalNumber は 1 コマ (幅 × Interval) で測ります。
            PanelFile kq = Panel(Kq1000Text, Kq1000Panel);
            Assert.Equal(100, HidePanelResolver.CoverageOf(SectionOf(kq, "hdlight2.png"), null, kq, sizes), 6);
            Assert.Equal(100.0 * 512 * 512 / (2029.0 * 2029), HidePanelResolver.CoverageOf(SectionOf(kq, "z.png"), null, kq, sizes), 6);

            // 大きさが分からなければ NaN、結んだ部品の ImageRectangle の大きさがあればそれを使います。
            PanelSection unknown = Panel("Version 1.0\r\n[This]\r\nLeft = 0\r\nTop = 0\r\nRight = 100\r\nBottom = 100\r\n[PilotLamp]\r\nSubject = ats1\r\nDaytimeImage = nothing.png\r\n", @"C:\p\x.txt").FindElement(1);
            PanelFile unknownFile = Panel("Version 1.0\r\n[This]\r\nLeft = 0\r\nTop = 0\r\nRight = 100\r\nBottom = 100\r\n", @"C:\p\x.txt");
            Assert.True(double.IsNaN(HidePanelResolver.CoverageOf(unknown, null, unknownFile, sizes)));
            Assert.Equal(25, HidePanelResolver.CoverageOf(unknown, new PanelElementInfo { Width = 50, Height = 50 }, unknownFile, sizes), 6);
        }

        // ---- 京急600 の形: 夜だけの光の絵と Subject = true の運転台 -----------------------------------

        [Fact]
        public void NightOnlyPicturesAreHiddenByTheirNightImage()
        {
            HidePanelTable table = Resolve("HidePanel \"前照灯の光\"{ Subject = ats213, ats214; }", Kq600Text, Kq600Panel,
                out ProfileDiagnostics diag, out PanelFile file, out List<PanelElementInfo> elements);

            HidePanelResult result = table.Results[0];
            Assert.True(result.Used);
            Assert.Equal(new[] { Line(file, "lb.png"), Line(file, "hb.png") }, HiddenLines(table, elements));
            Assert.Equal("hb_.png", Assert.Single(result.Narrowed).Section.ImageName);

            // Image は昼か夜のどちらかに当たればよいので、夜の絵の名前でも選べます。
            table = Resolve("HidePanel \"前照灯の光\"{ Image = \"lb.png\"; }", Kq600Text, Kq600Panel, out diag, out file, out elements);
            Assert.Equal(new[] { Line(file, "lb.png") }, HiddenLines(table, elements));
            NoWarnings(diag);
        }

        [Fact]
        public void AlwaysOnCabPictureIsNeverHidden()
        {
            PanelFile panel = Panel(Kq600Text, Kq600Panel);
            int cab = Line(panel, "cab.png");

            // 行で指しても隠しません (警告)。
            HidePanelTable table = Resolve($"HidePanel \"運転台\"{{ Line = {cab}; }}", Kq600Text, Kq600Panel,
                out ProfileDiagnostics diag, out PanelFile file, out List<PanelElementInfo> elements);
            Assert.False(table.Results[0].Used);
            Assert.True(table.IsEmpty);
            Assert.Contains(Texts(diag, ProfileSeverity.Warning), t => t.Contains("Subject = true (運転台の絵など、いつも出す部品) なので、隠しません。"));

            // Coverage だけの指定では、全画面の運転台の絵も当たりますが、守りで外します (情報)。光の絵は隠します。
            table = Resolve("HidePanel \"大きな絵\"{ Coverage = 50; Replaces = Always; }", Kq600Text, Kq600Panel, out diag, out file, out elements);
            Assert.True(table.Results[0].Used);
            Assert.Equal(new[] { Line(file, "lb.png"), Line(file, "hb.png") }, HiddenLines(table, elements));
            Assert.Contains(Texts(diag, ProfileSeverity.Info), t => t.Contains("Element 1 (") && t.Contains("Subject = true"));
            // 針 (速度計とブレーキ圧力計) も守りで外します。知らせは 1 行にまとめます。
            string needles = Assert.Single(Texts(diag, ProfileSeverity.Info), t => t.Contains("Needle か DigitalGauge"));
            Assert.Contains("Element 7 (", needles);
            Assert.Contains("Element 8 (", needles);
            NoWarnings(diag);
        }

        // ---- 守り ------------------------------------------------------------------

        private static string LampPanel(int glows, int others)
        {
            var text = new StringBuilder("BveTs Instrument Panel 2.00\r\n[This]\r\nLeft = 0\r\nTop = 0\r\nRight = 2048\r\nBottom = 2048\r\n");
            for (int i = 0; i < glows; i++) text.Append($"[PilotLamp]\r\nSubject = ats{100 + i}\r\nLocation = 0, 0\r\nDaytimeImage = glow.png\r\n");
            for (int i = 0; i < others; i++) text.Append($"[PilotLamp]\r\nSubject = ats{200 + i}\r\nLocation = {10 * i}, 0\r\nDaytimeImage = pl.png\r\n");
            return text.ToString();
        }

        [Fact]
        public void MoreThanEightElementsAreRefused()
        {
            HidePanelTable table = Resolve("HidePanel \"にじみ\"{ Image = \"glow.png\"; }", LampPanel(9, 40), @"C:\p\panel.txt",
                out ProfileDiagnostics diag, out _, out _);

            Assert.False(table.Results[0].Used);
            Assert.True(table.IsEmpty);
            string warning = Assert.Single(Texts(diag, ProfileSeverity.Warning));
            Assert.Contains("9 個の部品に当たりました。1 つの HidePanel で隠せるのは 8 個まで、かつ部品の数 (49 個) の 25% までなので、この HidePanel を使いません。", warning);
            Assert.Contains("Element 1 (", warning);

            table = Resolve("HidePanel \"にじみ\"{ Image = \"glow.png\"; }", LampPanel(8, 40), @"C:\p\panel.txt", out diag, out _, out _);
            Assert.True(table.Results[0].Used);
            Assert.Equal(8, table.Results[0].Hits.Count);
        }

        [Fact]
        public void MoreThanAQuarterOfTheElementsIsRefused()
        {
            HidePanelTable table = Resolve("HidePanel \"にじみ\"{ Image = \"glow.png\"; }", LampPanel(3, 5), @"C:\p\panel.txt",
                out ProfileDiagnostics diag, out _, out _);
            Assert.False(table.Results[0].Used);
            Assert.Contains("部品の数 (8 個) の 25% まで", Assert.Single(Texts(diag, ProfileSeverity.Warning)));

            table = Resolve("HidePanel \"にじみ\"{ Image = \"glow.png\"; }", LampPanel(2, 6), @"C:\p\panel.txt", out diag, out _, out _);
            Assert.True(table.Results[0].Used);

            // 部品の少ないパネルでも、1 個は隠せます。
            table = Resolve("HidePanel \"にじみ\"{ Image = \"glow.png\"; }", LampPanel(1, 1), @"C:\p\panel.txt", out diag, out _, out _);
            Assert.True(table.Results[0].Used);
            NoWarnings(diag);
        }

        [Fact]
        public void NeedlesAreHiddenOnlyWhenPickedExplicitly()
        {
            HidePanelTable table = Resolve("HidePanel \"針\"{ Subject = ats50; Coverage = 0; }", Kq1000Text, Kq1000Panel,
                out ProfileDiagnostics diag, out PanelFile file, out List<PanelElementInfo> elements);
            Assert.False(table.Results[0].Used);
            Assert.Contains(Texts(diag, ProfileSeverity.Info), t => t.Contains("Needle と DigitalGauge は Element か Line で選んだときだけ隠します。"));
            Assert.Contains("HidePanel「針」はこのパネルのどの部品にも当たりません。", Texts(diag, ProfileSeverity.Warning));

            table = Resolve("HidePanel \"針\"{ Element = 1; Subject = ats50; }", Kq1000Text, Kq1000Panel, out diag, out file, out elements);
            Assert.True(table.Results[0].Used);
            Assert.Equal(new[] { file.FindElement(1).HeaderLine }, HiddenLines(table, elements));
            NoWarnings(diag);

            // Kind = Needle と書いても、Element か Line が無ければ隠しません。
            table = Resolve("HidePanel \"針\"{ Subject = bc; Kind = Needle; }", Kq1000Text, Kq1000Panel, out diag, out file, out elements);
            Assert.False(table.Results[0].Used);
        }

        [Fact]
        public void LineThatDisagreesWithSubjectIsNotHidden()
        {
            PanelFile panel = Panel(Kq1000Text, Kq1000Panel);
            int z = Line(panel, "z.png");

            // パネルが直されて、z.png の行に別の部品が来た、という形です。Subject と食い違うので隠しません。
            HidePanelTable table = Resolve($"HidePanel \"ずれ\"{{ Line = {z}; Subject = ats46; }}", Kq1000Text, Kq1000Panel,
                out ProfileDiagnostics diag, out _, out _);
            Assert.False(table.Results[0].Used);
            Assert.Contains(Texts(diag, ProfileSeverity.Warning),
                t => t.Contains($"Element 5 ({z} 行目 [DigitalNumber] ats45 z.png) は Subject が ats45 で、Subject = ats46 と食い違います。") && t.Contains("隠しません"));

            // 中の行 (Interval の行) で指しても、その節です。
            table = Resolve($"HidePanel \"表示灯\"{{ Line = {z + 4}; Subject = ats45; }}", Kq1000Text, Kq1000Panel, out diag, out PanelFile file, out List<PanelElementInfo> elements);
            Assert.Equal(new[] { z }, HiddenLines(table, elements));
            NoWarnings(diag);

            // Image と食い違うときも隠しません。
            table = Resolve($"HidePanel \"ずれ\"{{ Line = {z}; Image = \"hdlight*.png\"; }}", Kq1000Text, Kq1000Panel, out diag, out _, out _);
            Assert.False(table.Results[0].Used);
            Assert.Contains(Texts(diag, ProfileSeverity.Warning), t => t.Contains("画像が Image = hdlight*.png に当たりません。"));
        }

        [Fact]
        public void MissingNumbersAndSectionsWithoutElementsAreReported()
        {
            PanelFile panel = Panel(Kq1000Text, Kq1000Panel);

            HidePanelTable table = Resolve("HidePanel \"番号\"{ Element = 7-20; }", Kq1000Text, Kq1000Panel, out ProfileDiagnostics diag, out _, out _);
            Assert.Contains("HidePanel「番号」の Element 9-20 の節がありません (このパネルの節は [This] を除いて 8 個です)。", Texts(diag, ProfileSeverity.Warning));

            table = Resolve("HidePanel \"行\"{ Line = 2; }", Kq1000Text, Kq1000Panel, out diag, out _, out _);
            Assert.False(table.Results[0].Used);
            Assert.Contains("HidePanel「行」の Line 2 を含む節がありません (行は 1 から、エディターの行番号と同じに数えます)。", Texts(diag, ProfileSeverity.Warning));

            table = Resolve($"HidePanel \"背景\"{{ Line = {panel.This.HeaderLine + 1}; }}", Kq1000Text, Kq1000Panel, out diag, out _, out _);
            Assert.False(table.Results[0].Used);
            Assert.Contains(Texts(diag, ProfileSeverity.Warning), t => t.Contains("[This] は隠しません。"));

            const string timetable = "BveTs Instrument Panel 2.00\r\n[Timetable]\r\nLocation = 0, 0\r\n[PilotLamp]\r\nSubject = ats1\r\nDaytimeImage = pl.png\r\n";
            table = Resolve("HidePanel \"時刻表\"{ Element = 1; }", timetable, @"C:\p\panel.txt", out diag, out _, out _);
            Assert.False(table.Results[0].Used);
            Assert.Contains(Texts(diag, ProfileSeverity.Warning), t => t.Contains("Element 1 (2 行目 [Timetable]) は、BVE6 では部品になりません。"));

            // 画像が無くて BVE が部品を作らなかった節は、隠しようがないので警告します。
            table = Resolve("HidePanel \"光\"{ Subject = ats45; Image = \"hdlight*.png\"; }", Kq1000Text, Kq1000Panel, out diag, out _, out _, null, "hdlight2.png");
            Assert.False(table.Results[0].Used);
            Assert.Contains(Texts(diag, ProfileSeverity.Warning), t => t.Contains("結び付く BVE の部品が見つかりません"));
        }

        [Fact]
        public void PanelFieldLimitsTheRuleToMatchingPanels()
        {
            HidePanelTable table = Resolve("HidePanel \"別のパネル\"{ Panel = \"panel6_*.txt\"; Subject = ats45; Image = \"hdlight*.png\"; }",
                Kq1000Text, Kq1000Panel, out ProfileDiagnostics diag, out _, out _);
            Assert.False(table.Results[0].Used);
            Assert.Contains("HidePanel「別のパネル」の Panel がこのパネル (panelA.txt) に当たらないので、使いません。", Texts(diag, ProfileSeverity.Info));
            NoWarnings(diag);

            table = Resolve("HidePanel \"このパネル\"{ Panel = \"Panel_v\\panel*.txt\"; Subject = ats45; Image = \"hdlight*.png\"; }",
                Kq1000Text, Kq1000Panel, out diag, out _, out _);
            Assert.True(table.Results[0].Used);
        }

        // ---- パネルファイルか部品の一覧が無いとき ------------------------------------------------------

        [Fact]
        public void WithoutThePanelFileOnlyAtsElementsCanBeHiddenBySubjectAndImage()
        {
            VehicleLightPlan plan = Plan("HidePanel \"光\"{ Subject = ats45; Image = \"hdlight*.png\"; }\n"
                + "HidePanel \"行\"{ Line = 116; }\n"
                + "HidePanel \"Subject だけ\"{ Subject = ats45; }\n"
                + "HidePanel \"戸閉灯\"{ Image = \"door.png\"; }", out _);
            List<PanelElementInfo> elements = ElementsOf(Panel(Kq1000Text, Kq1000Panel));
            var diag = new ProfileDiagnostics();
            HidePanelTable table = HidePanelResolver.Resolve(plan.HidePanels, plan.Lamps, Kq1000Panel, null, elements, null, Sizes(), diag);

            HidePanelHit hit = Assert.Single(table.Results[0].Hits);
            Assert.Null(hit.Section);
            Assert.Equal("hdlight2.png", PanelSection.FileNameOf(elements[hit.Element].DaytimeImagePath));
            Assert.False(table.Results[1].Used);
            Assert.Contains("HidePanel「行」は Element・Line で選んでいますが、パネルファイルを読めなかったので使いません。", Texts(diag, ProfileSeverity.Warning));
            Assert.False(table.Results[2].Used);    // [This] の範囲が分からないので、Coverage を測れません。
            Assert.False(table.Results[3].Used);    // atsN でない部品は、Subject = true かどうか分からないので隠しません。
            Assert.Contains(Texts(diag, ProfileSeverity.Info), t => t.Contains("パネルファイルの節と結び付かず、Subject = true かどうか分からないので隠しません。"));
        }

        [Fact]
        public void WithoutElementsTheSectionsAreStillReported()
        {
            // BVE の外の道具 (部品の一覧が無い) でも、どの節に当たるかは分かります。隠す組は作りません。
            VehicleLightPlan plan = Plan("HidePanel \"光\"{ Subject = ats45; }", out _);
            var diag = new ProfileDiagnostics();
            HidePanelTable table = HidePanelResolver.Resolve(plan, Panel(Kq1000Text, Kq1000Panel), null, Sizes(), diag);

            HidePanelHit hit = Assert.Single(table.Results[0].Hits);
            Assert.Equal("hdlight2.png", hit.Section.ImageName);
            Assert.Equal(-1, hit.Element);
            Assert.True(table.IsEmpty);
            Assert.Equal(8, table.TotalElements);
            Assert.Empty(table.IndicesFor(table.AllMask));
        }

        [Fact]
        public void NoHidePanelsGiveTheEmptyTable()
        {
            VehicleLightPlan plan = Plan(string.Empty, out _);
            PanelFile file = Panel(Kq1000Text, Kq1000Panel);
            HidePanelTable table = HidePanelResolver.Resolve(plan, file, ElementsOf(file), Sizes(), new ProfileDiagnostics());

            Assert.Same(HidePanelTable.Empty, table);
            Assert.Equal(0, table.MaskFor(true, true, true, true, true));
            Assert.Empty(table.IndicesFor(0));
        }

        // ---- Replaces ごとの組と和集合 ---------------------------------------------------------------

        [Fact]
        public void GroupsFollowReplacesAndPresetsAndUnionsArePrebuilt()
        {
            var diag = new ProfileDiagnostics();
            VehicleProfileFile preset = VehicleProfileCompiler.Load(Encoding.UTF8.GetBytes(VehicleHeader
                + "Target{ AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"e1d0a625973f\"; }\n"
                + "HidePanel \"C-ATS の光の絵\"{ Subject = ats45; Kind = DigitalNumber; Coverage = 25; }"), "C-ATS.txt", VehicleLayer.V0Preset, diag);
            VehicleProfileFile author = VehicleProfileCompiler.Load(Encoding.UTF8.GetBytes(VehicleHeader
                + "Lamp \"急行灯\"{ Type = Marker; Position = 0.6, 3.1, 0; Mirror = yes; }\n"
                + "HidePanel \"前照灯の光\"{ Subject = ats45; Image = \"hdlight*.png\"; }\n"
                + "HidePanel \"急行灯のにじみ\"{ Element = 2; Replaces = Marker; }\n"
                + "HidePanel \"名前で\"{ Element = 8; Replaces = \"急行灯\"; }\n"
                + "HidePanel \"いつも\"{ Element = 3; Replaces = Always; }\n"
                + "HidePanel \"尾灯\"{ Element = 7; Replaces = Tail; }"), "BveShadow.Vehicle.txt", VehicleLayer.V1Author, diag);
            VehicleLightPlan plan = VehicleLightPlan.Build(new[] { preset, author }, Identity(), ShadowSettings.Default, diag);
            Assert.DoesNotContain(diag.Messages, m => m.Severity != ProfileSeverity.Info);

            PanelFile file = Panel(Kq1000Text, Kq1000Panel);
            List<PanelElementInfo> elements = ElementsOf(file);
            var resolveDiag = new ProfileDiagnostics();
            HidePanelTable table = HidePanelResolver.Resolve(plan, file, elements, Sizes(), resolveDiag);

            int light = file.FindElement(4).HeaderLine, marker = file.FindElement(2).HeaderLine, named = file.FindElement(8).HeaderLine, always = file.FindElement(3).HeaderLine;

            // 組: プリセットの前照灯、作者の前照灯、作者の急行灯 (Replaces = Marker と、急行灯の名前で選んだもの)、作者の Always。
            Assert.Equal(4, table.Groups.Length);
            Assert.Equal(new[] { 1, 2, 4, 8 }, table.Groups.Select(g => g.Bit));
            Assert.Equal(new[] { true, false, false, false }, table.Groups.Select(g => g.FromPreset));
            Assert.Equal(new[] { ReplacesKind.Headlight, ReplacesKind.Headlight, ReplacesKind.Marker, ReplacesKind.Always }, table.Groups.Select(g => g.Replaces));
            Assert.Equal(new[] { "急行灯のにじみ", "名前で" }, table.Groups[2].Names);

            // 尾灯の Lamp が無いので、Replaces = Tail の HidePanel は使いません (BveShadow が代わりの光を描かないため)。
            HidePanelResult tail = table.Results.Single(r => r.Plan.Name == "尾灯");
            Assert.False(tail.Used);
            Assert.Contains("Type = Tail の Lamp がありません", tail.Reason);
            Assert.Single(Texts(resolveDiag, ProfileSeverity.Warning));

            Assert.Equal(new[] { light }, HiddenLines(table, elements, headlight: true, marker: false, tail: false, always: false, presets: true));
            Assert.Equal(new[] { light }, HiddenLines(table, elements, headlight: true, marker: false, tail: false, always: false, presets: false));
            Assert.Equal(new[] { marker, named }, HiddenLines(table, elements, headlight: false, marker: true, tail: false, always: false));
            Assert.Equal(new[] { marker, always, light, named }.OrderBy(n => n), HiddenLines(table, elements));
            Assert.Equal(0, table.MaskFor(false, false, true, false, true));
            Assert.Equal(1, table.MaskFor(true, false, false, false, true) & ~2);
            Assert.Equal(2, table.MaskFor(true, false, false, false, false));

            // 和集合は作ったときに求めてあり、引くたびに同じ配列を返します。毎フレームの MaskFor と IndicesFor は確保しません。
            int mask = table.MaskFor(true, true, false, true, true);
            Assert.Same(table.IndicesFor(mask), table.IndicesFor(mask));
            table.MaskFor(true, true, true, true, true);
            long before = GC.GetAllocatedBytesForCurrentThread();
            int total = 0;
            for (int i = 0; i < 1000; i++) total += table.IndicesFor(table.MaskFor((i & 1) == 0, (i & 2) == 0, false, (i & 4) == 0, (i & 8) == 0)).Length;
            Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
            Assert.True(total > 0);
        }

        [Fact]
        public void PresetRulesReportAsInfo()
        {
            // プリセットの HidePanel が当たらない車両 (同じ C-ATS でも光の絵の無いパネル) は、利用者が直すものではないので情報にします。
            var diag = new ProfileDiagnostics();
            VehicleProfileFile preset = VehicleProfileCompiler.Load(Encoding.UTF8.GetBytes(VehicleHeader
                + "Target{ AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"e1d0a625973f\"; }\n"
                + "HidePanel \"C-ATS の光の絵\"{ Subject = ats45; Kind = DigitalNumber; Coverage = 25; }"), "C-ATS.txt", VehicleLayer.V0Preset, diag);
            VehicleLightPlan plan = VehicleLightPlan.Build(new[] { preset }, Identity(), ShadowSettings.Default, diag);
            PanelFile file = Panel(FwchText, FwchPanel);
            var resolveDiag = new ProfileDiagnostics();
            HidePanelTable table = HidePanelResolver.Resolve(plan, file, ElementsOf(file), Sizes(), resolveDiag);

            Assert.True(table.IsEmpty);
            Assert.Contains("HidePanel「C-ATS の光の絵」はこのパネルのどの部品にも当たりません。", Texts(resolveDiag, ProfileSeverity.Info));
            NoWarnings(resolveDiag);
        }
    }
}
