using System;
using System.Linq;
using System.Numerics;
using System.Text;

using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>車両の指定の読み方 (車両の仕様 4 章・5 章) の試験です。</summary>
    public class VehicleProfileCompilerTests : VehicleTestBase
    {
        private static string Fatal(string text, VehicleLayer layer = VehicleLayer.V1Author)
        {
            VehicleProfileFile file = Load(text, out ProfileDiagnostics diag, layer);
            Assert.Null(file);
            return Assert.Single(diag.Messages, m => m.Severity == ProfileSeverity.Fatal).Text;
        }

        // ---- ファイルの頭と置き場所 ------------------------------------------------

        [Fact]
        public void PluginTypeMustMatchPlace()
        {
            Assert.Equal("不正なプラグインタイプです (この場所には Vehicle を置きます)。", Fatal(UserHeader));
            Assert.Equal("不正なプラグインタイプです (この場所には User を置きます)。", Fatal(VehicleHeader, VehicleLayer.V4User));
            Assert.Equal("PluginType がありません (この場所には Vehicle を置きます)。", Fatal("PluginHeader{ BveShadowVersion = 1.00; }"));
            Assert.Equal("PluginHeader がありません。", Fatal("Lamp \"a\"{ Type = Marker; Position = 0, 1, 0; }"));
            Assert.Equal("不正なバージョンです。", Fatal("PluginHeader{ BveShadowVersion = 0.90; PluginType = Vehicle; }"));
        }

        [Fact]
        public void RouteProfileInVehiclePlaceIsInfoOnly()
        {
            VehicleProfileFile file = Load("PluginHeader{ BveShadowVersion = 1.00; PluginType = Route; }\nZone \"a\"{ Range = All; }", out ProfileDiagnostics diag);

            Assert.Null(file);
            Assert.Equal("路線の指定 (PluginType = Route) なので、車両の指定としては読みません。", Assert.Single(diag.Messages).Text);
            Assert.Equal(ProfileSeverity.Info, diag.Messages[0].Severity);
        }

        [Fact]
        public void TargetIsRequiredForPresetsDistributionAndParentFolder()
        {
            Assert.Equal("Target がありません (BveShadow.Vehicles\\Presets のファイルには必須です)。", Fatal(VehicleHeader, VehicleLayer.V0Preset));
            Assert.Equal("Target がありません (BveShadow.Vehicles のファイルには必須です)。", Fatal(VehicleHeader, VehicleLayer.V2Distribution));
            Assert.Equal("Target に使える欄がありません (BveShadow.Vehicles のファイルには必須です)。", Fatal(VehicleHeader + "Target{ }", VehicleLayer.V2Distribution));

            // 1 つ上のフォルダーは、警告して使いません。
            VehicleProfileFile parent = Load(VehicleHeader, out ProfileDiagnostics diag, VehicleLayer.V1Parent);
            Assert.Null(parent);
            Assert.Contains("Target が必須です。このファイルを使いません。", Assert.Single(Texts(diag, ProfileSeverity.Warning)));
            Assert.Empty(Texts(diag, ProfileSeverity.Fatal));

            // 車両ファイルと同じフォルダーは省けます。
            VehicleProfileFile author = LoadBody(string.Empty, out ProfileDiagnostics authorDiag);
            Assert.Null(author.Target);
            NoWarnings(authorDiag);
        }

        [Fact]
        public void UserFileReadsOnlyVehicleBlocksAndLeavesOtherNoticesToRouteStage()
        {
            const string text = UserHeader
                + "Zone \"a\"{ Range = All; StrengthScale = 0.5; }\n"
                + "Ｚone \"b\"{ Range = All; }\n"                       // 全角の読み替えの警告は路線の段が書きます。
                + "Lamp \"x\"{ Type = Marker; Position = 0, 1, 0; }\n"   // ファイルの頭の車両の語は路線の段が知らせます。
                + "Vehicle \"pack\\KQ1000\\*\\*.txt\"{\n"
                + "    Lamp \"前照灯\"{ Intensity = 0.8; Colour = led; }\n"
                + "}\n";
            VehicleProfileFile file = Load(text, out ProfileDiagnostics diag, VehicleLayer.V4User, "BveShadow.user.txt");

            Assert.NotNull(file);
            LampSpec lamp = Assert.Single(file.Lamps);
            Assert.Equal("前照灯", lamp.Name);
            Assert.Equal(0.8, lamp.Intensity);
            Assert.NotNull(lamp.Condition);
            Assert.Equal(@"pack\KQ1000\*\*.txt", Assert.Single(lamp.Condition.Include));
            // Vehicle ブロックの中の知らせだけが残ります。
            ProfileMessage message = Assert.Single(diag.Messages);
            Assert.Equal(6, message.Line);
            Assert.Equal("不明な指定「Colour」を飛ばしました (もしかして Color)。", message.Text);
        }

        // ---- Lamp ------------------------------------------------------------

        [Fact]
        public void LampReadsTuplesAndPlainVectors()
        {
            VehicleProfileFile file = LoadBody(
                "Lamp \"前照灯\"{ Type = Headlight; Position = (1.05, 3.23, -0.62); Mirror = yes; }\n"
                + "Lamp \"標識灯\"{ Type = Marker; Position = 0.95, 1.38, -0.35; Direction = (0, 0, 2); End = Rear; Beams = High; }",
                out ProfileDiagnostics diag);

            Assert.Equal(2, file.Lamps.Count);
            LampSpec head = file.Lamps[0];
            Assert.Equal(LampType.Headlight, head.Type);
            Assert.Equal(LampPlaceKind.Position, head.Place.Value.Kind);
            Assert.Equal(new Vector3(1.05f, 3.23f, -0.62f), head.Place.Value.Value);
            Assert.True(head.Mirror);
            Assert.Null(head.Intensity);
            LampSpec marker = file.Lamps[1];
            Assert.Equal(new Vector3(0.95f, 1.38f, -0.35f), marker.Place.Value.Value);
            Assert.Equal(Vector3.UnitZ, marker.Direction);
            Assert.Equal(LampEnd.Rear, marker.End);
            NoWarnings(diag);
        }

        [Fact]
        public void MissingCommaAndWrongCountsAreWarnings()
        {
            VehicleProfileFile file = LoadBody(
                "Lamp \"a\"{ Type = Marker; Position = 0.95, 1.38 -0.35; }\n"
                + "Lamp \"b\"{ Type = Marker; Position = 0.95, 1.38; }\n"
                + "Lamp \"c\"{ Type = Marker; Position = (0.95, 1.38), (0); }\n"
                + "Lamp \"d\"{ Type = Marker; Position = 1m, 1, 0; }\n"
                + "Lamp \"e\"{ Type = Lantern; }",
                out ProfileDiagnostics diag);

            string[] warnings = Texts(diag, ProfileSeverity.Warning);
            Assert.Contains("範囲 (1.38-0.35) は書けません。『,』が抜けていませんか。この文を飛ばします。", warnings);
            Assert.Contains("値の個数が違います (Position は x, y, z の 3 個)。この文を飛ばします。", warnings);
            Assert.Contains("『Position』の組は 1 つだけ書きます ((x, y, z) か x, y, z)。この文を飛ばします。", warnings);
            Assert.Contains("単位は書きません (1m → 1)。この文を飛ばします。", warnings);
            Assert.Contains("『Type』は Headlight、Marker、Tail のどれかで書きます。この文を飛ばします。", warnings);
            Assert.All(file.Lamps, lamp => Assert.Null(lamp.Place));
        }

        [Fact]
        public void ValuesOutsideTheRangeAreClamped()
        {
            VehicleProfileFile file = LoadBody(
                "Lamp \"a\"{ Type = Marker; Position = 0, 1, 0; Intensity = 3; Range = 0.1; OuterAngle = 200; }\n"
                + "HighBeam{ Angle = 70; Range = 5; Pitch = -20; }",
                out ProfileDiagnostics diag);

            LampSpec lamp = Assert.Single(file.Lamps);
            Assert.Equal(2, lamp.Intensity);
            Assert.Equal(0.5, lamp.Range);
            Assert.Equal(180, lamp.OuterAngle);
            BeamSpec beam = Assert.Single(file.Beams);
            Assert.Equal(60, beam.Angle);
            Assert.Equal(10, beam.Range);
            Assert.Equal(-10, beam.Aim.Value.Pitch);
            Assert.Contains("3 は範囲 (0〜2) の外なので 2 にしました。", Texts(diag, ProfileSeverity.Warning));
            Assert.Equal(6, Texts(diag, ProfileSeverity.Warning).Length);
        }

        [Fact]
        public void ColorsAcceptNamesKelvinAndHex()
        {
            VehicleProfileFile file = LoadBody(
                "Lamp \"a\"{ Color = hid; }\n"
                + "Lamp \"b\"{ Color = 6000; }\n"
                + "Lamp \"c\"{ Color = 6000K; }\n"
                + "Lamp \"d\"{ Color = #FF2A10; }\n"
                + "Lamp \"e\"{ Color = #80FF0000; }\n"
                + "Lamp \"f\"{ Color = 12000; }\n"
                + "Lamp \"g\"{ Color = auto; }\n"
                + "Lamp \"h\"{ Color = 6000cd; }\n"
                + "Lamp \"i\"{ Color = sodium; }",
                out ProfileDiagnostics diag);

            LampColorSpec Color(string name) => file.Lamps.Single(l => l.Name == name).Color.Value;

            Assert.Equal(LampColorKind.Kelvin, Color("a").Kind);
            Assert.Equal(4300f, Color("a").Kelvin);
            Assert.Equal(6000f, Color("b").Kelvin);
            Assert.Equal(6000f, Color("c").Kelvin);
            Assert.Equal(LampColorKind.Rgb, Color("d").Kind);
            Assert.Equal(new Vector3(1f, 0x2A / 255f, 0x10 / 255f), Color("d").Rgb);
            Assert.Equal(1f, Color("d").Gain);
            // #AARRGGBB は RailSim と同じくアルファが先頭です。明るさに掛けます。
            Assert.Equal(new Vector3(1f, 0f, 0f), Color("e").Rgb);
            Assert.Equal(0x80 / 255f, Color("e").Gain);
            Assert.Equal(9000f, Color("f").Kelvin);
            Assert.Equal(LampColorKind.Auto, Color("g").Kind);
            Assert.Null(file.Lamps.Single(l => l.Name == "h").Color);
            Assert.Null(file.Lamps.Single(l => l.Name == "i").Color);

            Assert.Contains("色温度の K は書かなくてもかまいません (6000K → 6000)。", Texts(diag, ProfileSeverity.Info));
            string[] warnings = Texts(diag, ProfileSeverity.Warning);
            Assert.Contains("12000 は範囲 (2500〜9000) の外なので 9000 にしました。", warnings);
            Assert.Contains("単位は書きません (6000cd → 6000)。この文を飛ばします。", warnings);
            Assert.Contains(warnings, w => w.StartsWith("『Color』は halogen、hid、led、auto"));
        }

        [Fact]
        public void PositionAndSourceCoordTogetherUsePosition()
        {
            VehicleProfileFile file = LoadBody("Lamp \"a\"{ Type = Headlight; SourceCoord = (0.8, 1.65, 9.97); Position = 0.8, 1.65, -0.3; }", out ProfileDiagnostics diag);

            Assert.Equal(LampPlaceKind.Position, file.Lamps[0].Place.Value.Kind);
            Assert.Equal("Lamp「a」に Position と SourceCoord を両方書きました。Position を使います。", Assert.Single(Texts(diag, ProfileSeverity.Warning)));
        }

        // ---- 条件 ------------------------------------------------------------

        [Fact]
        public void ConditionsReadPanelSwitchReverserAndKeywords()
        {
            VehicleProfileFile file = LoadBody(
                "Lamp \"a\"{ Lit = ats224; Lit = ats29, 1-3, -1; Lit = \"通過標識灯\", \"点灯\"; Lit = Reverser, F, N; Lit = High; }\n"
                + "HeadlightState{ Subject = ats45; Low = 0; High = 1; On = ats83; KeyWhen = Reverser, F; BeamKey = L; PowerKey = A1; Default = Off; Initial = High; }",
                out ProfileDiagnostics diag);

            NoWarnings(diag);
            ConditionSpec[] lit = file.Lamps[0].Lit.ToArray();
            Assert.Equal(5, lit.Length);
            Assert.Equal(ConditionKind.Panel, lit[0].Kind);
            Assert.Equal(224, lit[0].PanelIndex);
            Assert.Empty(lit[0].Values);
            Assert.Equal(29, lit[1].PanelIndex);
            Assert.Equal(new[] { new IntRange(1, 3), new IntRange(-1, -1) }, lit[1].Values);
            Assert.Equal(ConditionKind.Switch, lit[2].Kind);
            Assert.Equal("通過標識灯", lit[2].SwitchName);
            Assert.Equal(new[] { "点灯" }, lit[2].SwitchEntries);
            Assert.Equal(ConditionKind.Reverser, lit[3].Kind);
            Assert.Equal(ReverserSet.Forward | ReverserSet.Neutral, lit[3].Reverser);
            Assert.Equal(ConditionKind.High, lit[4].Kind);

            HeadlightStateSpec state = Assert.Single(file.States);
            Assert.Equal(45, state.Subject);
            Assert.Equal(ConditionKind.SubjectValue, Assert.Single(state.Low).Kind);
            Assert.Equal(new IntRange(1, 1), Assert.Single(Assert.Single(state.High).Values));
            Assert.Equal(83, Assert.Single(state.On).PanelIndex);
            Assert.Equal(15, state.BeamKey);     // L は 16 個の ATS キー (S, A1, A2, B1, B2, C1, C2, D〜L) の最後です。
            Assert.Equal(1, state.PowerKey);
            Assert.Equal(HeadlightMode.Off, state.Default);
            Assert.Equal(HeadlightMode.High, state.Initial);
        }

        [Fact]
        public void ConditionsInTheWrongPlaceAreWarnings()
        {
            LoadBody(
                "Lamp \"a\"{ Lit = 1; Lit = ats2000; Lit = atsX; Lit = \"スイッチ\"; Lit = Always, 1; }\n"
                + "HeadlightState{ KeyWhen = Headlight; Low = (0); }",
                out ProfileDiagnostics diag);

            string[] warnings = Texts(diag, ProfileSeverity.Warning);
            Assert.Contains("数だけの条件は HeadlightState の中にだけ書けます (ほかの所では ats45, 1 のようにパネルの番号を書きます)。この文を飛ばします。", warnings);
            Assert.Contains("パネルの番号は ats0〜ats1023 で書きます (ats2000)。この文を飛ばします。", warnings);
            Assert.Contains(warnings, w => w.StartsWith("条件『atsX』は分かりません"));
            Assert.Contains("スイッチの条件は \"スイッチ名\", \"Entry 名\" の形で書きます。この文を飛ばします。", warnings);
            Assert.Contains("『Always』の後ろには何も書きません。この文を飛ばします。", warnings);
            Assert.Contains("『Headlight』(前照灯の状態) の条件は Lamp の Lit にだけ書けます。この文を飛ばします。", warnings);
            Assert.Contains("条件には組 ( … ) を書けません。この文を飛ばします。", warnings);
        }

        // ---- HighBeam・LowBeam -------------------------------------------------

        [Fact]
        public void PitchAndAimAtTogetherUseTheLaterOne()
        {
            VehicleProfileFile file = LoadBody("LowBeam{ AimAt = 40, 0.3; Pitch = -1; }\nHighBeam{ Pitch = -0.5; AimAt = 120; }", out ProfileDiagnostics diag);

            BeamSpec low = file.Beams.Single(b => !b.High);
            BeamSpec high = file.Beams.Single(b => b.High);
            Assert.False(low.Aim.Value.IsAimAt);
            Assert.Equal(-1, low.Aim.Value.Pitch);
            Assert.True(high.Aim.Value.IsAimAt);
            Assert.Equal(120, high.Aim.Value.Distance);
            Assert.Equal(0, high.Aim.Value.Height);      // 高さを省けばレール面です。
            Assert.Equal(new[]
            {
                "LowBeam に Pitch と AimAt を両方書きました。後に書いた Pitch を使います。",
                "HighBeam に Pitch と AimAt を両方書きました。後に書いた AimAt を使います。",
            }, Texts(diag, ProfileSeverity.Warning));
        }

        // ---- RailSim の語 -----------------------------------------------------

        [Fact]
        public void RailSimWordsAreAcceptedWithInfo()
        {
            VehicleProfileFile file = LoadBody(
                "TrainInfo{ FrontLimit = 10.3; TailLimit = -10.3; MaxVelocity = 120; }\n"
                + "DefineSwitch \"ライト\"{ GroupCommon = \"編成のライト\"; Entry = \"入\"; Entry = \"切\"; }\n"
                + "Headlight{\n"
                + "    AttachObject = \"MainBody\";\n"
                + "    SourceCoord = (-0.8, 1.65, 9.97);\n"
                + "    Direction = (0.0, 0.0, 1.0);\n"
                + "    MaxDistance = 5.0;\n"
                + "    LensFlare{ StartAngle = 25.0; Circle{ Distance = 0.0; Radius = 0.15; InnerColor = #ffff0000; OuterColor = #00000000; } }\n"
                + "}",
                out ProfileDiagnostics diag);

            NoWarnings(diag);
            CarSpec info = Assert.Single(file.Cars);
            Assert.True(info.FromTrainInfo);
            Assert.Equal(10.3, info.TrainInfoFrontLimit);
            SwitchSpec sw = Assert.Single(file.Switches);
            Assert.Equal(new[] { "入", "切" }, sw.Entries.Select(e => e.Name));
            Assert.Equal("編成のライト", sw.GroupCommon);
            RailSimHeadlightSpec flare = Assert.Single(file.RailSimHeadlights);
            Assert.Equal("MainBody", flare.AttachObject);
            Assert.True(flare.HasLensFlare);
            Assert.Equal(new Vector3(-0.8f, 1.65f, 9.97f), flare.SourceCoord);

            string[] infos = Texts(diag, ProfileSeverity.Info);
            Assert.Contains("『TailLimit』は BveShadow では使いません (TrainInfo では FrontLimit だけを使います)。", infos);
            Assert.Contains("『MaxVelocity』は BveShadow では使いません (TrainInfo では FrontLimit だけを使います)。", infos);
            Assert.Contains("『GroupCommon』は受け付けるだけです (自列車は 1 編成なので使いません)。", infos);
            Assert.Contains("『Headlight』は RailSim のレンズフレアの語です (v1 では描きません)。周りを照らすには Lamp を書きます: "
                + "Lamp \"前照灯\"{ Type = Headlight; SourceCoord = (-0.8, 1.65, 9.97); }", infos);
        }

        [Fact]
        public void RailSimHeadlightHintsGetTheirOwnNamesAndSkipRearFacingFlares()
        {
            // RailSim は灯ごとに Headlight を書き、Mirror が無いので、写す行の名前を変えます (同じ名前で写すと 1 灯に重なるため)。
            LoadBody(
                "TrainInfo{ FrontLimit = 10.3; }\n"
                + "Headlight{ SourceCoord = (0.8, 1.65, 9.97); Direction = (0, 0, 1); }\n"
                + "Headlight{ SourceCoord = (-0.8, 1.65, 9.97); Direction = (0, 0, 1); }\n"
                + "Headlight{ SourceCoord = (0.75, 1.2, -10); Direction = (0, 0, -1); }\n"
                + "Headlight{ SourceCoord = (1.04, 3.1, 9.9); }\n",
                out ProfileDiagnostics diag);

            NoWarnings(diag);
            string[] hints = Texts(diag, ProfileSeverity.Info).Where(t => t.StartsWith("『Headlight』", StringComparison.Ordinal)).ToArray();
            Assert.Equal(new[]
            {
                "『Headlight』は RailSim のレンズフレアの語です (v1 では描きません)。周りを照らすには Lamp を書きます: "
                    + "Lamp \"前照灯\"{ Type = Headlight; SourceCoord = (0.8, 1.65, 9.97); }",
                "『Headlight』は RailSim のレンズフレアの語です (v1 では描きません)。周りを照らすには Lamp を書きます: "
                    + "Lamp \"前照灯 2\"{ Type = Headlight; SourceCoord = (-0.8, 1.65, 9.97); } (Lamp「前照灯」と左右対称なので、Lamp「前照灯」に Mirror = yes; を足すなら、この行は要りません)",
                "『Headlight』は RailSim のレンズフレアの語です (v1 では描きません)。この Headlight は後ろを向いている (Direction の z が負) ので、前照灯の Lamp にはしません。"
                    + "尾灯なら、Type = Tail の Lamp を、後ろの端から外を向いて見た Position で書きます。",
                "『Headlight』は RailSim のレンズフレアの語です (v1 では描きません)。周りを照らすには Lamp を書きます: "
                    + "Lamp \"前照灯 3\"{ Type = Headlight; SourceCoord = (1.04, 3.1, 9.9); }",
            }, hints);
        }

        [Fact]
        public void IfAndApplySwitchAreSkippedWithAWarning()
        {
            VehicleProfileFile file = LoadBody(
                "If \"_FRONT\"{ Lamp \"尾灯\"{ Type = Tail; Position = 0.6, 1.6, 0; } }Else{ }\n"
                + "ApplySwitch \"ライト\"{ Case 0: Lamp \"x\"{ } Default: }\n"
                + "SetSwitch \"ライト\" = 1;",
                out ProfileDiagnostics diag);

            Assert.Empty(file.Lamps);
            string[] warnings = Texts(diag, ProfileSeverity.Warning);
            Assert.Equal(3, warnings.Length);
            Assert.StartsWith("v1 では If は使えません。この If の中身は当てません。BVE の自列車では、前の端の灯は End = Front (既定)、後ろの端の灯は Type = Tail と書きます。", warnings[0]);
            Assert.StartsWith("v1 では ApplySwitch は使えません。", warnings[1]);
            Assert.Equal("v1 では SetSwitch は使えません。この文を飛ばします。", warnings[2]);
        }

        // ---- ほかの語の知らせ -------------------------------------------------------

        [Fact]
        public void IniKeysPointToTheVehicleWords()
        {
            LoadBody("HeadlightHeight = 3.2;\nHeadlightRange = 200;\nHeadlightColor = hid;\nOwnTrainNose = 1.2;\nStrength = 0.5;\nHeadlight = on;\nQuality = high;", out ProfileDiagnostics diag);

            Assert.Equal(new[]
            {
                "『HeadlightHeight』は BveShadow.ini のキーです。車両の指定では Lamp の Position (と Mirror) で書きます。この文を飛ばします。",
                "『HeadlightRange』は BveShadow.ini のキーです。車両の指定では HighBeam{} と LowBeam{} の Angle・Range で書きます。この文を飛ばします。",
                "『HeadlightColor』は BveShadow.ini のキーです。車両の指定では Lamp の Color で書きます。この文を飛ばします。",
                "『OwnTrainNose』は BveShadow.ini のキーです。車両の指定では Car の EyeToFront・Width・Height・Length で書きます。この文を飛ばします。",
                // 好みの項目は今の文言のままですが、路線の作者向けの添え書き (Zone の倍率) は外します。
                "『Strength』は利用者が BveShadow.ini で決める好みの項目です。車両の指定には書けません。",
                // Headlight はブロックの語 (RailSim のフレア) でもありますが、代入の形なら ini のキーとして知らせます。
                "『Headlight』は利用者が BveShadow.ini で決める好みの項目です。車両の指定には書けません。",
                IniKeyCatalog.All.Single(k => k.Name == "Quality").AuthorMessage,
            }, Texts(diag, ProfileSeverity.Warning));
        }

        [Fact]
        public void RouteWordsAndMisplacedWordsAreWarnings()
        {
            LoadBody(
                "Zone \"a\"{ Range = All; }\n"
                + "Body \"MainBody\"{ }\n"
                + "Mirror = yes;\n"
                + "Lamp \"a\"{ Type = Marker; Position = 0, 1, 0; Lamp \"b\"{ } Pitch = 1; Mirorr = yes; }\n"
                + "Vehicle \"x\"{ Target{ Vehicle = \"x\"; } }",
                out ProfileDiagnostics diag);

            Assert.Equal(new[]
            {
                "『Zone』は路線の指定 (BveShadow.txt) の語です。車両の指定には書けません。このブロックを飛ばします。",
                "『Body』は RailSim のモデルの語です。BveShadow の車両の指定では使いません (自列車の形は BVE が描きます)。このブロックを飛ばします。",
                "『Mirror』はファイルの頭には書けません (Lamp に書きます)。この文を飛ばします。",
                "『Lamp』は Lamp の中には書けません (ファイルの頭、Vehicle ブロック に書きます)。このブロックを飛ばします。",
                "『Pitch』は Lamp の中には書けません (HighBeam・LowBeam に書きます)。この文を飛ばします。",
                "不明な指定「Mirorr」を飛ばしました (もしかして Mirror)。",
                "『Target』は Vehicle ブロックの中には書けません (ファイルの頭に書きます)。このブロックを飛ばします。",
            }, Texts(diag, ProfileSeverity.Warning));
        }

        // ---- Target・Vehicle ブロック・HidePanel ----------------------------------------

        [Fact]
        public void TargetReadsEveryFieldAndChecksHashes()
        {
            VehicleProfileFile file = LoadBody(
                "Target{\n"
                + "    Vehicle = \"pack\\KQ1000\\Vehicle\\*.txt\", \"pack/KQ1000/Vehicle_M/*.txt\";\n"
                + "    ExcludeVehicle = \"pack\\KQ1000\\Vehicle\\1081_sr.txt\";\n"
                + "    Panel = \"Panel_v\\panel*.txt\";\n"
                + "    AtsPlugin = \"DetailManager.dll\";\n"
                + "    AtsModule = \"C_ATS.dll\";\n"
                + "    AtsModuleHash = \"E1D0A625973F\", \"f0970f\", \"xyz123456789abc\";\n"
                + "    VehicleTitle = \"京急*\";\n"
                + "    Scenario = \"KQ_*.txt\";\n"
                + "}",
                out ProfileDiagnostics diag);

            VehicleTargetSpec target = file.Target;
            Assert.Equal(new[] { @"pack\KQ1000\Vehicle\*.txt", @"pack\KQ1000\Vehicle_M\*.txt" }, target.Vehicle);
            Assert.Single(target.ExcludeVehicle);
            Assert.Equal(new[] { "e1d0a625973f" }, target.AtsModuleHash);
            Assert.False(target.AtsModuleHashUnusable);
            Assert.Equal(new[] { "京急*" }, target.VehicleTitle);
            string[] warnings = Texts(diag, ProfileSeverity.Warning);
            Assert.Contains("AtsModuleHash「f0970f」が短すぎます (md5 の頭を 12 桁以上書きます)。この値を使いません。", warnings);
            Assert.Contains("AtsModuleHash「xyz123456789abc」は 16 進の数字 (0〜9 と a〜f) で書きます。この値を使いません。", warnings);
        }

        [Fact]
        public void HashesThatAreAllTooShortMatchNothing()
        {
            VehicleProfileFile file = LoadBody("Target{ AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"e1d0a6\"; }", out ProfileDiagnostics diag, VehicleLayer.V2Distribution);

            Assert.True(file.Target.AtsModuleHashUnusable);
            Assert.False(file.Target.IsEmpty);
            Assert.Contains("AtsModuleHash に使える値がありません。このファイルはどの車両にも当てません。", Texts(diag, ProfileSeverity.Warning));
            Assert.False(file.Target.Matches(Identity(), out string reason));
            Assert.Equal("AtsModuleHash に使える値 (12 桁以上の 16 進) がありません。", reason);
        }

        [Fact]
        public void VehicleBlocksNestAndNarrow()
        {
            VehicleProfileFile file = LoadBody(
                "Vehicle \"pack\\KQ1000\\*\\*.txt\"{\n"
                + "    Vehicle \"1081_*.txt\"{ Car{ Width = 2.8; } }\n"
                + "    HidePanel \"光\"{ Subject = ats45; Image = \"hdlight*.png\"; }\n"
                + "}\n"
                + "Vehicle{ Lamp \"Headlight\"{ Color = led; } }",
                out ProfileDiagnostics diag);

            NoWarnings(diag);
            CarSpec car = Assert.Single(file.Cars);
            Assert.True(car.Condition.Matches(PathPattern.Normalize(VehiclePath)));
            Assert.False(car.Condition.Matches(PathPattern.Normalize(@"C:\BveTs\Scenarios\pack\KQ1000\Vehicle\1325_2016.txt")));
            Assert.False(file.HidePanels[0].Condition.Matches(PathPattern.Normalize(@"C:\other\Vehicle\1081_2012.txt")));
            // パターンの無い Vehicle{ … } は、すべての車両に当たります。
            Assert.True(file.Lamps[0].Condition.Matches(@"C:\other\x.txt"));
        }

        [Fact]
        public void HidePanelReadsSelectorsAndRefusesSubjectTrue()
        {
            VehicleProfileFile file = LoadBody(
                "HidePanel \"光の絵\"{ Element = 31, 32; Line = 300-320; Subject = true, ats103, ats106; Image = \"HighBeam.png\", \"LowBeam.png\"; "
                + "Panel = \"Panel\\1000\\*.txt\"; Kind = PilotLamp, DigitalNumber; Coverage = 25; Replaces = \"前照灯\"; }\n"
                + "HidePanel \"b\"{ Element = 0; Kind = Lamp; Replaces = Tail; }",
                out ProfileDiagnostics diag);

            HidePanelSpec hide = file.HidePanels[0];
            Assert.Equal(new[] { new IntRange(31, 31), new IntRange(32, 32) }, hide.Elements);
            Assert.Equal(new[] { new IntRange(300, 320) }, hide.Lines);
            Assert.Equal(new[] { "ats103", "ats106" }, hide.Subjects);
            Assert.Equal(new[] { PanelElementKind.PilotLamp, PanelElementKind.DigitalNumber }, hide.Kinds);
            Assert.Equal(25, hide.Coverage);
            Assert.Equal(ReplacesKind.Lamp, hide.Replaces);
            Assert.Equal("前照灯", hide.ReplacesLamp);
            Assert.True(hide.HasSelector);

            HidePanelSpec other = file.HidePanels[1];
            Assert.Null(other.Elements);
            Assert.Null(other.Kinds);
            Assert.Equal(ReplacesKind.Tail, other.Replaces);
            string[] warnings = Texts(diag, ProfileSeverity.Warning);
            Assert.Contains("Subject = true の部品 (運転台の絵など) は隠せません。この値を使いません。", warnings);
            Assert.Contains("0 は範囲 (1〜100000) の外です。この文を飛ばします。", warnings);
            Assert.Contains("『Kind』は PilotLamp、Needle、DigitalNumber、DigitalGauge のどれかを並べて書きます。この文を飛ばします。", warnings);
        }

        [Fact]
        public void RepeatedBlocksInTheSameScopeAreNoted()
        {
            LoadBody(
                "Car{ Width = 2.8; }\nCar{ Height = 3.7; }\n"
                + "Lamp \"a\"{ Type = Marker; Position = 0, 1, 0; }\nVehicle \"x\"{ Lamp \"a\"{ Intensity = 1; } }\nLamp \"a\"{ Intensity = 0.5; }",
                out ProfileDiagnostics diag);

            Assert.Equal(new[]
            {
                "Car を 2 回書きました (2 行目)。後のブロックの値で書き換えます。",
                "Lamp「a」を 2 回書きました (4 行目)。後のブロックの値で書き換えます。",
            }, Texts(diag, ProfileSeverity.Info));
        }

        [Fact]
        public void DefaultIsAnAssignmentInVehicleFiles()
        {
            // 予約語の Default も、「=」が続けば HeadlightState の欄として読みます (ProfileParser の車両の読み方)。
            VehicleProfileFile file = LoadBody("HeadlightState{ Low = ats213; High = ats214; Default = Off; }", out ProfileDiagnostics diag);

            NoWarnings(diag);
            Assert.Equal(HeadlightMode.Off, file.States[0].Default);
        }

        [Fact]
        public void ShiftJisFilesAreRead()
        {
            byte[] bytes = Encoding.GetEncoding(932).GetBytes(VehicleHeader + "Lamp \"通過標識灯\"{ Type = Marker; Position = 0.95, 1.38, -0.35; Mirror = yes; }");
            var diag = new ProfileDiagnostics();
            VehicleProfileFile file = VehicleProfileCompiler.Load(bytes, "sjis.txt", VehicleLayer.V1Author, diag);

            Assert.Equal(ProfileText.ShiftJis, file.EncodingName);
            Assert.Equal("通過標識灯", file.Lamps[0].Name);
        }
    }
}
