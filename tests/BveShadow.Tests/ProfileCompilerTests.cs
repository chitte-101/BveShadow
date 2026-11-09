using System.Collections.Generic;
using System.Linq;
using System.Text;

using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    public class ProfileCompilerTests : ProfileTestBase
    {
        private const string File = "test.txt";

        private const string UserHeader = "PluginHeader{ BveShadowVersion = 1.00; PluginType = User; }\n";

        private static RouteProfileFile Load(string text, out ProfileDiagnostics diag, ProfileLayer layer = ProfileLayer.L4User)
        {
            diag = new ProfileDiagnostics();
            return ProfileCompiler.Load(Encoding.UTF8.GetBytes(text), File, layer, diag);
        }

        /// <summary>ファイルの頭を付けて読み、致命的なエラーが無いことを確かめます。</summary>
        private static RouteProfileFile LoadBody(string body, out ProfileDiagnostics diag)
        {
            RouteProfileFile file = Load(UserHeader + body, out diag);
            Assert.DoesNotContain(diag.Messages, m => m.Severity == ProfileSeverity.Fatal);
            Assert.NotNull(file);
            return file;
        }

        private static ProfileMessage SingleWarning(ProfileDiagnostics diag)
            => Assert.Single(diag.Messages, m => m.Severity == ProfileSeverity.Warning);

        private static string Fatal(string text, ProfileLayer layer = ProfileLayer.L4User)
        {
            RouteProfileFile file = Load(text, out ProfileDiagnostics diag, layer);
            Assert.Null(file);
            return Assert.Single(diag.Messages, m => m.Severity == ProfileSeverity.Fatal).Text;
        }

        // ---- ファイルの頭 ----------------------------------------------------

        [Fact]
        public void PluginHeaderMustComeFirst()
        {
            Assert.Equal("PluginHeader がありません。", Fatal("// 空のファイル\n"));
            Assert.Equal("PluginHeader がありません。", Fatal("Zone \"a\"{ Range = All; }\n" + UserHeader));
        }

        [Fact]
        public void VersionIsRequiredAndChecked()
        {
            Assert.Equal("不正なバージョンです。", Fatal("PluginHeader{ BveShadowVersion = 0.90; PluginType = User; }"));
            Assert.Equal("不正なバージョンです。", Fatal("PluginHeader{ BveShadowVersion = \"1.00\"; PluginType = User; }"));
            Assert.Equal("BveShadowVersion がありません。", Fatal("PluginHeader{ PluginType = User; }"));
            Assert.Equal("RailSimVersion ではなく BveShadowVersion と書きます。", Fatal("PluginHeader{ RailSimVersion = 2.00; PluginType = User; }"));
        }

        [Fact]
        public void NewerVersionWarnsAndUnknownStatementsBecomeInfo()
        {
            RouteProfileFile file = Load("PluginHeader{ BveShadowVersion = 1.10; PluginType = User; }\nZone \"a\"{ Range = All; FogScale = 0.5; }", out ProfileDiagnostics diag);

            Assert.NotNull(file);
            Assert.Equal("未対応バージョンです。知らない指定は飛ばします。", SingleWarning(diag).Text);
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Info && m.Text == "不明な指定「FogScale」を飛ばしました。");
        }

        [Fact]
        public void PluginTypeMustMatchLayer()
        {
            const string route = "PluginHeader{ BveShadowVersion = 1.00; PluginType = Route; }\nTarget{ Map = \"x\\*.txt\"; }";

            Assert.Equal("不正なプラグインタイプです (この場所には Route を置きます)。",
                Fatal("PluginHeader{ BveShadowVersion = 1.00; PluginType = User; }\nTarget{ Map = \"x\\*.txt\"; }", ProfileLayer.L2Distribution));
            Assert.Equal("不正なプラグインタイプです (この場所には User を置きます)。", Fatal(route, ProfileLayer.L4User));
            Assert.Equal("不正なプラグインタイプです (この場所には Route を置きます)。",
                Fatal("PluginHeader{ BveShadowVersion = 1.00; PluginType = Train; }", ProfileLayer.L1Author));
            Assert.Equal("PluginType がありません (この場所には Route を置きます)。", Fatal("PluginHeader{ BveShadowVersion = 1.00; }", ProfileLayer.L1Author));

            Assert.NotNull(Load(route, out _, ProfileLayer.L2Distribution));
            // L1 (路線の作者) は Target を省けます。PluginType は文字列で書いても、大文字小文字が違っても読みます。
            Assert.NotNull(Load("PluginHeader{ BveShadowVersion = 1.00; PluginType = \"route\"; }", out _, ProfileLayer.L1Author));
        }

        [Fact]
        public void DistributionLayerRequiresTarget()
        {
            const string header = "PluginHeader{ BveShadowVersion = 1.00; PluginType = Route; }\n";

            Assert.Equal("Target がありません (BveShadow.Routes のファイルには必須です)。", Fatal(header + "Zone \"a\"{ Range = All; }", ProfileLayer.L2Distribution));
            Assert.Equal("Target に使える欄がありません (BveShadow.Routes のファイルには必須です)。", Fatal(header + "Target{ }", ProfileLayer.L2Distribution));
        }

        [Fact]
        public void ReadsHeaderFields()
        {
            RouteProfileFile file = LoadBody("", out ProfileDiagnostics diag);
            Assert.Empty(diag.Messages);

            file = Load("PluginHeader{ PluginType = User; PluginName = \"名前\"; Description = \"1 行目\", \"2 行目\"; Description = \"3 行目\"; BveShadowVersion = 1.00; }", out diag);
            Assert.Empty(diag.Messages);
            Assert.Equal("名前", file.Header.Name);
            Assert.Equal(new[] { "1 行目", "2 行目", "3 行目" }, file.Header.Description);
        }

        // ---- ini のキー、知らない指定、RailSim の語 -----------------------------

        [Fact]
        public void IniKeysAreRejectedWithReason()
        {
            RouteProfileFile file = LoadBody(
                "Zone \"a\"{ Range = All; Strength = 0.5; Quality = high; Weather = cloudy; RouteTemperature = 3200; StrengthScale = 0.5; }\n" +
                "TunnelLighting = dark;\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(5, warnings.Length);
            Assert.Equal("『Strength』は利用者が BveShadow.ini で決める好みの項目です。作者は Zone の StrengthScale (0〜1) で弱められます。", warnings[0]);
            Assert.StartsWith("『Quality』は重さと装置の項目です。", warnings[1]);
            Assert.StartsWith("『Weather』は利用者が BveShadow.ini で選ぶ天候と太陽の項目です。", warnings[2]);
            Assert.Equal("『RouteTemperature』は BveShadow.ini の形の路線の色です。作者は Zone の WhiteBalance で書きます。", warnings[3]);
            Assert.StartsWith("『TunnelLighting』は Zone の中に書きます。", warnings[4]);
            // 好みを弱める倍率と、Zone の中の TunnelLighting は書けます。
            Assert.Equal(0.5f, file.Zones[0].Values.StrengthScale.Value);
        }

        [Fact]
        public void UnknownStatementSuggestsNearWordInSameBlock()
        {
            LoadBody(
                "Zone \"a\"{ Range = All; WhiteBalanse = 3200; Undergruond = yes; Zzz = 1; }\n" +
                "Structure \"x\"{ LightSorce = 1; }\n" +
                "Zonee \"b\"{ }\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "不明な指定「WhiteBalanse」を飛ばしました (もしかして WhiteBalance)。",
                "不明な指定「Undergruond」を飛ばしました (もしかして Underground)。",
                "不明な指定「Zzz」を飛ばしました。",
                "不明な指定「LightSorce」を飛ばしました (もしかして LightSource)。",
                "不明な指定「Zonee」を飛ばしました (もしかして Zone)。",
            }, warnings);
        }

        [Fact]
        public void MisplacedAndMisformedStatementsAreSkipped()
        {
            RouteProfileFile file = LoadBody(
                "Structure \"x\"{ Underground = yes; }\n" +
                "Zone = \"a\";\n" +
                "Zone \"b\"{ From{ } Range = All; }\n" +
                "Target{ Map \"x\"{ } Map = \"y.txt\"; }\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "『Underground』は Structure の中には書けません (Zone に書きます)。この文を飛ばします。",
                "『Zone』は Zone \"名前\"{ … } の形で書きます。この文を飛ばします。",
                "『From』は From = …; の形で書きます。このブロックを飛ばします。",
                "『Map』は Map = …; の形で書きます。このブロックを飛ばします。",
            }, warnings);
            Assert.Single(file.Zones);
            Assert.False(file.Structures[0].Invalid);
        }

        [Fact]
        public void RailSimWordsAreAcceptedWithWarning()
        {
            RouteProfileFile file = LoadBody(
                "Structure \"x\"{ EnvMap = \"sky.bmp\"; ChangeTexture{ TexFileName = \"a.png\"; } ChangeAlpha{ } NoShadow = 1; }\n" +
                "Object3D \"y\"{ ModelFileName = \"y.x\"; }\n" +
                "Sun{ Size = 1; }\n" +
                "Headlight{ }\n" +
                "Zone \"a\"{ Range = All; Headlight = auto; NightThreshold = 0.1; }\n" +
                "EnvInfo{ Latitude = 35; }\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal("『EnvMap』は BveShadow では効きません。", warnings[0]);
            Assert.Equal("『ChangeTexture』は BveShadow では効きません。", warnings[1]);
            // ChangeAlpha は使える語になったので、ブロックの形で書いたときは形の誤りとして知らせます。
            Assert.Equal("『ChangeAlpha』は ChangeAlpha = …; の形で書きます。このブロックを飛ばします。", warnings[2]);
            Assert.StartsWith("『Object3D』は RailSim で新しい物を作る語です。", warnings[3]);
            Assert.Equal("『Sun』は環境プラグインの語です。BveShadow.ini で利用者が決めます。", warnings[4]);
            // RailSim の Headlight は車両などに付ける語です。自列車の灯は車両の指定に書くことを知らせます (車両の仕様 3.5)。
            Assert.Equal("『Headlight』は路線の指定には書けません。自列車の灯は車両の指定 (BveShadow.Vehicle.txt) に Lamp で書きます。", warnings[5]);
            // 代入の Headlight は ini のキーとして知らせます。
            Assert.StartsWith("『Headlight』は利用者が BveShadow.ini で決める好みの項目です。", warnings[6]);
            // NightThreshold はファイルの頭にだけ書けます (ChangeAlpha の DayAlpha・NightAlpha の境)。
            Assert.StartsWith("『NightThreshold』はファイルの頭に書きます (ChangeAlpha の DayAlpha と NightAlpha の境です。", warnings[7]);
            Assert.StartsWith("『EnvInfo』は v1 では使えません", warnings[8]);
            Assert.Equal(9, warnings.Length);

            // 効かない語があっても、Structure のほかの指定は使います。
            StructureSpec structure = Assert.Single(file.Structures);
            Assert.False(structure.Invalid);
            Assert.Single(structure.Ops);
        }

        [Fact]
        public void HeadlightAndLensFlareBlocksHaveTheirOwnMessages()
        {
            // RailSim の Headlight を貼っても (中に組と LensFlare があっても) ファイルは使えます。
            LoadBody(
                "Headlight{ AttachObject = \"MainBody\"; SourceCoord = (-0.6, 1.6, 10.0); Direction = (0.0, 0.0, 1.0); LensFlare{ } }\n" +
                "LensFlare{ }\n" +
                "Headlight = auto;\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(3, warnings.Length);
            Assert.Equal("『Headlight』は路線の指定には書けません。自列車の灯は車両の指定 (BveShadow.Vehicle.txt) に Lamp で書きます。", warnings[0]);
            Assert.Equal("『LensFlare』は RailSim では太陽 (Sun) と前照灯 (Headlight) の中に書くレンズフレアの語です。太陽のまぶしさは BveShadow.ini で利用者が決めます。", warnings[1]);
            Assert.StartsWith("『Headlight』は利用者が BveShadow.ini で決める好みの項目です。", warnings[2]);
        }

        [Fact]
        public void ModelFileNameMakesStructureUnused()
        {
            RouteProfileFile file = LoadBody("Structure \"x\"{ ModelFileName = \"ton.x\"; NoShadow = All; }", out ProfileDiagnostics diag);

            Assert.Equal("『ModelFileName』は RailSim では読み込むモデルの指定です。既にあるストラクチャーを .x で選ぶには XFile と書きます (この Structure は使いません)。",
                SingleWarning(diag).Text);
            Assert.True(Assert.Single(file.Structures).Invalid);
        }

        // ---- ChangeAlpha (仕様 7.5.1) -------------------------------------------

        [Fact]
        public void ChangeAlphaReadsMaterialsAndValue()
        {
            RouteProfileFile file = LoadBody(
                "Structure \"car*\"{\n" +
                "  ChangeAlpha = 3, NightAlpha;\n" +
                "  ChangeAlpha = 9-11, \"light.dds\", DayAlpha;\n" +
                "  changealpha = All, 0.25;\n" +
                "  ChangeAlpha = 2, darkalpha;\n" +
                "  ChangeAlpha = 4, TunnelAlpha;\n" +
                "  NoShadow = 3;\n" +
                "}", out ProfileDiagnostics diag);

            Assert.DoesNotContain(diag.Messages, m => m.Severity == ProfileSeverity.Warning);
            StructureSpec structure = Assert.Single(file.Structures);
            Assert.Equal(5, structure.Alphas.Count);

            ChangeAlphaSpec night = structure.Alphas[0];
            Assert.Equal(AlphaKind.NightAlpha, night.Kind);
            Assert.Equal(new[] { 3 }, night.Target.Indices);
            Assert.Equal(3, night.Line);
            // NightThreshold を書かなければ、RailSim と同じく 0 (地平線) です。
            Assert.Equal(0f, night.NightThreshold);

            ChangeAlphaSpec day = structure.Alphas[1];
            Assert.Equal(AlphaKind.DayAlpha, day.Kind);
            Assert.Equal("9-11", Assert.Single(day.Target.Ranges).ToString());
            Assert.Equal(new[] { "light.dds" }, day.Target.TexturePatterns);

            Assert.Equal(AlphaKind.Constant, structure.Alphas[2].Kind);
            Assert.Equal(0.25f, structure.Alphas[2].Value);
            Assert.True(structure.Alphas[2].Target.All);
            Assert.Equal(AlphaKind.DarkAlpha, structure.Alphas[3].Kind);
            Assert.Equal(AlphaKind.TunnelAlpha, structure.Alphas[4].Kind);
            Assert.Single(structure.Ops);
        }

        [Fact]
        public void NightThresholdAtFileHeadAppliesToEveryChangeAlpha()
        {
            RouteProfileFile file = LoadBody(
                "Structure \"a\"{ ChangeAlpha = 0, NightAlpha; }\n" +
                "NightThreshold = 0.3;\n" +
                "Map \"*.txt\"{ Structure \"b\"{ ChangeAlpha = 1, DayAlpha; } }\n" +
                "NightThreshold = -0.1;\n", out ProfileDiagnostics diag);

            // 2 回書けば後の値を使います。書いた位置によらず、ファイルの全部の ChangeAlpha に効きます。
            Assert.Equal("『NightThreshold』を 2 回書きました。後の値を使います。", SingleWarning(diag).Text);
            Assert.Equal(-0.1, file.NightThreshold.Value, 6);
            Assert.All(file.Structures, s => Assert.Equal(-0.1f, Assert.Single(s.Alphas).NightThreshold));

            // RailSim と同じく sin(太陽の高さ) なので −1〜1 に丸めます。
            file = LoadBody("NightThreshold = 1.5;\nStructure \"a\"{ ChangeAlpha = 0, NightAlpha; }", out diag);
            Assert.Equal("1.5 は範囲 (-1〜1) の外なので 1 にしました。", SingleWarning(diag).Text);
            Assert.Equal(1f, file.Structures[0].Alphas[0].NightThreshold);
        }

        [Fact]
        public void ChangeAlphaErrorsSkipOnlyTheStatement()
        {
            RouteProfileFile file = LoadBody(
                "Structure \"a\"{\n" +
                "  ChangeAlpha = 3;\n" +
                "  ChangeAlpha = 3, Dusk;\n" +
                "  ChangeAlpha = 3, 1.5;\n" +
                "  ChangeAlpha = 3, 0.2-0.5;\n" +
                "  ChangeAlpha = 1.5, NightAlpha;\n" +
                "  ChangeAlpha{ MaterialID = 1; }\n" +
                "  ChangeAlpha = 5, NightAlpha;\n" +
                "}\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "ChangeAlpha は 材質, 値 の形で書きます (ChangeAlpha = 3, NightAlpha;)。この文を飛ばします。",
                "ChangeAlpha の値は 0〜1 の数か DayAlpha、NightAlpha、DarkAlpha、TunnelAlpha で書きます (「Dusk」は使えません)。この文を飛ばします。",
                "1.5 は範囲 (0〜1) の外なので 1 にしました。",
                "式は書けません。ChangeAlpha の値は 0〜1 の数か DayAlpha、NightAlpha、DarkAlpha、TunnelAlpha で書きます。この文を飛ばします。",
                "整数を書く欄です。この文を飛ばします。",
                "『ChangeAlpha』は ChangeAlpha = …; の形で書きます。このブロックを飛ばします。",
            }, warnings);

            // 丸めた 1 と、正しく書いた 5 番だけが残ります。誤りがあっても Structure は使います。
            StructureSpec structure = Assert.Single(file.Structures);
            Assert.False(structure.Invalid);
            Assert.Equal(2, structure.Alphas.Count);
            Assert.Equal(1f, structure.Alphas[0].Value);
            Assert.Equal(new[] { 5 }, structure.Alphas[1].Target.Indices);
        }

        [Fact]
        public void ChangeAlphaAndNightThresholdOutsideTheirPlacesAreRejected()
        {
            LoadBody(
                "ChangeAlpha = 3, NightAlpha;\n" +
                "Zone \"a\"{ Range = All; ChangeAlpha = 3, NightAlpha; }\n" +
                "Structure \"b\"{ NightThreshold = 0.1; ChangeMaterial{ MaterialID = 1; ChangeAlpha = 1, NightAlpha; Power = 1; } }\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(4, warnings.Length);
            Assert.Equal("『ChangeAlpha』はファイルの頭には書けません (Structure に書きます)。この文を飛ばします。", warnings[0]);
            Assert.Equal("『ChangeAlpha』は Zone の中には書けません (Structure に書きます)。この文を飛ばします。", warnings[1]);
            Assert.StartsWith("『NightThreshold』はファイルの頭に書きます", warnings[2]);
            Assert.Equal("『ChangeAlpha』は ChangeMaterial の中には書けません (Structure に書きます)。この文を飛ばします。", warnings[3]);
        }

        // ---- Zone の範囲 -----------------------------------------------------

        [Fact]
        public void StationsCannotBeCombinedWithFrom()
        {
            RouteProfileFile file = LoadBody("Zone \"駅\"{ From = \"押上\"; Range{ From = 1; To = 2; } Stations = \"押上\"; To = \"浅草\"; }", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "Stations と From は一緒に書けません。この文を飛ばします。",
                "Stations と Range は一緒に書けません。このブロックを飛ばします。",
                "Stations と To は一緒に書けません。この文を飛ばします。",
            }, warnings);
            ZoneSpec zone = Assert.Single(file.Zones);
            Assert.Empty(zone.Ranges);
            Assert.Equal(new[] { "押上" }, zone.Stations.Patterns);
            Assert.Null(zone.Stations.Before);
            Assert.True(zone.HasRangeStatements);
        }

        [Fact]
        public void TwoValueEdgeAsksForTowardStation()
        {
            RouteProfileFile file = LoadBody("Zone \"a\"{ From = \"押上\", 382; From = 87432-382; From = MapEnd; From = \"押上\", \"曳舟\", 382; To = \"泉岳寺\"; }", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal("方の駅を書いてください: \"押上\", \"方の駅\", 382。この候補を使いません。", warnings[0]);
            Assert.Equal("式は書けません。距離程は 1 つの数で書きます。この候補を使いません。", warnings[1]);
            Assert.Equal("MapEnd のあとに駅を書きます: MapEnd, \"駅\"。この候補を使いません。", warnings[2]);
            Assert.Equal(3, warnings.Length);

            // 誤った候補を除いた残りで範囲を作ります。
            RangeSpec range = Assert.Single(Assert.Single(file.Zones).Ranges);
            EdgeSpec from = Assert.Single(range.From);
            Assert.Equal(EdgeKind.Offset, from.Kind);
            Assert.Equal(EdgeKind.Station, Assert.Single(range.To).Kind);
        }

        [Fact]
        public void FromOnlyIsNotRange()
        {
            RouteProfileFile file = LoadBody(
                "Zone \"a\"{ From = \"押上\"; Underground = yes; }\n" +
                "Zone \"b\"{ Range{ To = 3; } }\n" +
                "Zone \"c\"{ To = MapEnd, \"西馬込\"; From = MapEnd, \"押上\"; }\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "From だけでは範囲になりません。To も書いてください。この範囲を使いません。",
                "To だけでは範囲になりません。From も書いてください。この範囲を使いません。",
                "両方の端を MapEnd にはできません。マップ全体なら Range = All; と書きます。この範囲を使いません。",
            }, warnings);
            Assert.All(file.Zones, z => Assert.Empty(z.Ranges));
            // 使える範囲が無い Zone は、範囲を書いていないものとして扱います (下の層の Zone の書き換えになります)。
            Assert.All(file.Zones, z => Assert.False(z.HasRangeStatements));
        }

        [Fact]
        public void ReadsRangeBlocksAndRangeAll()
        {
            RouteProfileFile file = LoadBody(
                "Map \"x\\*.txt\"{\n" +
                "  Zone \"a\"{ From = 100; To = 200; Range{ From = 300; To = \"押上\"; } Range = All; }\n" +
                "}\n", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            ZoneSpec zone = Assert.Single(file.Zones);
            Assert.Equal(3, zone.Ranges.Count);
            Assert.Equal(100, zone.Ranges[0].From[0].Number);
            Assert.Equal(300, zone.Ranges[1].From[0].Number);
            Assert.True(zone.Ranges[2].All);
        }

        [Fact]
        public void NumberEdgeOutsideMapBlockIsInfo()
        {
            LoadBody("Zone \"蔵前の調整\"{ From = 89600; To = 89830; AmbientOcclusionScale = 0.8; }", out ProfileDiagnostics diag);

            ProfileMessage info = Assert.Single(diag.Messages);
            Assert.Equal(ProfileSeverity.Info, info.Severity);
            Assert.StartsWith("Zone『蔵前の調整』は距離程を数で書いています。", info.Text);
        }

        [Fact]
        public void ReservedAndTrackZonesAreDropped()
        {
            RouteProfileFile file = LoadBody(
                "Zone \"_切替\"{ Range = All; }\n" +
                "Zone \"他軌道\"{ Range = All; Track = 1; }\n" +
                "Zone \"自軌道\"{ Range = All; Track = 0; }\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(2, warnings.Length);
            Assert.StartsWith("『_』で始まる Zone の名前 (「_切替」)", warnings[0]);
            Assert.Equal("Track は予約です。v1 は自軌道 (Track = 0) だけです。この Zone を使いません。", warnings[1]);
            Assert.Equal("自軌道", Assert.Single(file.Zones).Name);
        }

        [Fact]
        public void ReadsQualifiedZoneName()
        {
            RouteProfileFile file = LoadBody(
                "Zone \"KTKH_浅草線.txt:空港線 地下\"{ Active = no; }\nZone \"駅:1\"{ Active = yes; }", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Equal("KTKH_浅草線.txt", file.Zones[0].QualifierFile);
            Assert.Equal("空港線 地下", file.Zones[0].Name);
            Assert.False(file.Zones[0].Active.Value);
            Assert.False(file.Zones[0].HasRangeStatements);
            // : の左が .txt で終わらなければ、名前の一部です。
            Assert.Null(file.Zones[1].QualifierFile);
            Assert.Equal("駅:1", file.Zones[1].Name);
        }

        [Fact]
        public void WithinNeedsStations()
        {
            RouteProfileFile file = LoadBody("Zone \"a\"{ Within = \"浅草線 地下\"; Before = 100; }", out ProfileDiagnostics diag);

            Assert.StartsWith("Within は Stations と一緒に書きます", SingleWarning(diag).Text);
            ZoneSpec zone = Assert.Single(file.Zones);
            // Before だけは、下の層の Stations に当てる書き換えとして残します。
            Assert.Null(zone.Stations.Within);
            Assert.Equal(100.0, zone.Stations.Before);
            Assert.False(zone.HasRangeStatements);
        }

        // ---- 値 --------------------------------------------------------------

        [Fact]
        public void OutOfRangeValuesAreClampedWithWarning()
        {
            RouteProfileFile file = LoadBody(
                "Zone \"a\"{ Range = All; TunnelAmbient = 1.5; StrengthScale = 2; Exposure = -3; WhiteBalance = 1000, 2; Fade = 600, outside; }\n" +
                "Zone \"b\"{ Stations = \"押上\"; Before = 2000; }\n" +
                "Structure \"x\"{ ChangeMaterial{ MaterialID = 0; Diffuse = 1.2, 1, 1, 1; Power = 5000; } }\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "1.5 は範囲 (0〜1) の外なので 1 にしました。",
                "2 は範囲 (0〜1) の外なので 1 にしました。",
                "-3 は範囲 (-1〜1.5) の外なので -1 にしました。",
                "1000 は範囲 (2000〜20000) の外なので 2000 にしました。",
                "2 は範囲 (-1〜1) の外なので 1 にしました。",
                "600 は範囲 (0〜500) の外なので 500 にしました。",
                "2000 は範囲 (0〜1000) の外なので 1000 にしました。",
                "1.2 は範囲 (0〜1) の外なので 1 にしました。",
                "5000 は範囲 (0〜1000) の外なので 1000 にしました。",
            }, warnings);

            ZoneValues values = file.Zones[0].Values;
            Assert.Equal(1f, values.TunnelAmbient.Value);
            Assert.Equal(1f, values.StrengthScale.Value);
            Assert.Equal(-1f, values.Exposure.Value);
            Assert.Equal(2000f, values.WhiteBalance.Value.Kelvin);
            Assert.Equal(1f, values.WhiteBalance.Value.Tint);
            Assert.Equal(new FadeSpec(500, FadePosition.Outside), file.Zones[0].Fade.Value);
            Assert.Equal(1000.0, file.Zones[1].Stations.Before);
            Assert.Equal(1f, file.Structures[0].Changes[0].Diffuse[0]);
            Assert.Equal(1000f, file.Structures[0].Changes[0].Power);
        }

        [Fact]
        public void UnitsAndColorsSkipStatement()
        {
            RouteProfileFile file = LoadBody("Zone \"a\"{ Range = All; WhiteBalance = 3200K; Fade = 60m; FlatLight = #FFFFFF; Exposure = 0.4; }", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "単位は書きません (3200K → 3200)。この文を飛ばします。",
                "単位は書きません (60m → 60)。この文を飛ばします。",
                "v1 には色を書く欄がありません。この文を飛ばします。",
            }, warnings);
            ZoneSpec zone = file.Zones[0];
            Assert.False(zone.Values.WhiteBalance.Set);
            Assert.Null(zone.Fade);
            Assert.False(zone.Values.FlatLight.Set);
            Assert.Equal(0.4f, zone.Values.Exposure.Value);
        }

        [Fact]
        public void GroupsInRouteFilesSkipOnlyTheStatement()
        {
            // 組 ( … ) を書ける欄は車両の指定にだけあります。路線のファイルでは、その文だけを警告して飛ばします (前は致命的なエラーでした)。
            const string zone = "Zone \"a\"{ Range = All; Exposure = (0.4, 0); FlatLight = 0.5; }\n";
            RouteProfileFile file = LoadBody(zone +
                "Structure \"x\"{ ChangeMaterial{ MaterialID = 0; Diffuse = (1, 1, 1, 1); Emissive = 1, 1, 1; } NoShadow = (1, 2); }\n", out ProfileDiagnostics diag);

            ProfileMessage[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).ToArray();
            Assert.Equal(3, warnings.Length);
            Assert.All(warnings, w => Assert.Equal("この欄に組 ( … ) は書けません (括弧を外して 1, 2, 3 のように書きます)。この文を飛ばします。", w.Text));
            Assert.Equal(2, warnings[0].Line);
            Assert.Equal(zone.IndexOf("0.4") + 1, warnings[0].Column);
            Assert.Equal(0, diag.Count(ProfileSeverity.Fatal));

            ZoneSpec spec = Assert.Single(file.Zones);
            Assert.False(spec.Values.Exposure.Set);
            Assert.Equal(0.5f, spec.Values.FlatLight.Value);
            StructureSpec structure = Assert.Single(file.Structures);
            Assert.False(structure.Invalid);
            Assert.Empty(structure.Ops);
            ChangeMaterialSpec change = Assert.Single(structure.Changes);
            Assert.Null(change.Diffuse);
            Assert.Equal(new[] { 1f, 1f, 1f }, change.Emissive);
        }

        [Fact]
        public void YesNoAndAutoFields()
        {
            RouteProfileFile file = LoadBody(
                "Zone \"a\"{ Range = All; Underground = auto; Platform = YES; Active = maybe; TunnelLighting = auto; }", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "『Active』は yes か no で書きます。この文を飛ばします。",
                "Zone の TunnelLighting は dark か route で書きます (区間の外は route です)。この文を飛ばします。",
            }, warnings);
            ZoneValues values = file.Zones[0].Values;
            Assert.Equal(ZoneSwitch.Auto, values.Underground.Value);
            Assert.Equal(ZoneSwitch.Yes, values.Platform.Value);
            Assert.Null(file.Zones[0].Active);
        }

        [Fact]
        public void ReadsWhiteBalanceForms()
        {
            RouteProfileFile file = LoadBody(
                "Zone \"a\"{ Range = All; WhiteBalance = 3200, 0.1, Light; }\n" +
                "Zone \"b\"{ Range = All; WhiteBalance = 4000, light; }\n" +
                "Zone \"c\"{ Range = All; WhiteBalance = 3200, Light, 0; }\n" +
                "Zone \"d\"{ Range = All; WhiteBalance = 3200, 0, Screen, 1; }\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(2, warnings.Length);
            Assert.StartsWith("WhiteBalance は 色温度 [, Tint] [, Screen か Light] の形で書きます", warnings[0]);
            Assert.Equal("値の個数が違います (WhiteBalance は 1〜3 個)。この文を飛ばします。", warnings[1]);

            WhiteBalanceValue a = file.Zones[0].Values.WhiteBalance.Value;
            Assert.Equal(3200f, a.Kelvin);
            Assert.Equal(0.1f, a.Tint);
            Assert.True(a.HasTint);
            Assert.Equal(WhiteBalanceMode.Light, a.Mode);
            WhiteBalanceValue b = file.Zones[1].Values.WhiteBalance.Value;
            Assert.False(b.HasTint);
            Assert.Equal(WhiteBalanceMode.Light, b.Mode);
            Assert.False(file.Zones[2].Values.WhiteBalance.Set);
        }

        [Fact]
        public void DuplicateFieldUsesLaterValue()
        {
            RouteProfileFile file = LoadBody("Zone \"a\"{ Range = All; Exposure = 0.2; Exposure = 0.4; }", out ProfileDiagnostics diag);

            Assert.Equal("『Exposure』を 2 回書きました (2 行目)。後の値を使います。", SingleWarning(diag).Text);
            Assert.Equal(0.4f, file.Zones[0].Values.Exposure.Value);
        }

        // ---- Structure ------------------------------------------------------

        [Fact]
        public void CastShadowYesIsWarned()
        {
            RouteProfileFile file = LoadBody("Structure \"a\"{ CastShadow = yes; }\nStructure \"b\"{ CastShadow = no; HardCutout = yes; }", out ProfileDiagnostics diag);

            Assert.Equal("CastShadow = yes は自動のままです。必ず落とすなら AlwaysCastShadow = All; と書きます。この文を飛ばします。", SingleWarning(diag).Text);
            Assert.False(file.Structures[0].CastShadowNo);
            Assert.True(file.Structures[1].CastShadowNo);
            Assert.Equal(HardCutoutMode.Yes, file.Structures[1].HardCutout);
        }

        [Fact]
        public void ReadsMaterialSelectors()
        {
            RouteProfileFile file = LoadBody(
                "Structure \"WallL19\", \"WallR19\"{\n" +
                "  StructureList = \"*_Structures*.csv\";\n" +
                "  XFile = \"KEIKYU_mike/wall/ton/*.x\";\n" +
                "  LightSource = 9-11, 14, \"light.dds\";\n" +
                "  NoShadow = All;\n" +
                "  RestoreMaterial = 1;\n" +
                "  RestoreMaterial = \"a.png\";\n" +
                "}\n", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            StructureSpec spec = Assert.Single(file.Structures);
            Assert.Equal(new[] { "WallL19", "WallR19" }, spec.KeyPatterns);
            Assert.Equal(new[] { "*_Structures*.csv" }, spec.StructureList);
            Assert.Equal(new[] { "KEIKYU_mike\\wall\\ton\\*.x" }, spec.XFile);
            MaterialSelector light = spec.Ops[0].Selector;
            Assert.Equal(new[] { 14 }, light.Indices.ToArray());
            Assert.Equal(new IntRange(9, 11), Assert.Single(light.Ranges));
            Assert.True(light.ContainsIndex(10));
            Assert.False(light.ContainsIndex(12));
            Assert.Equal(MaterialKeyword.NoShadow, spec.Ops[1].Keyword);
            Assert.True(spec.Ops[1].Selector.All);
            Assert.Equal(new[] { 1 }, spec.Restore.Indices.ToArray());
            Assert.Equal(new[] { "a.png" }, spec.Restore.TexturePatterns.ToArray());
        }

        [Fact]
        public void MaterialSelectorErrorsSkipStatement()
        {
            RouteProfileFile file = LoadBody(
                "Structure \"x\"{ NoShadow = 1.5; NoCastShadow = -1; LightSource = 11-9; NotLightSource = Some; AlwaysCastShadow = 2; }", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "整数を書く欄です。この文を飛ばします。",
                "材質番号は 0 以上の整数で書きます (-1)。この文を飛ばします。",
                "材質番号の範囲は小さい番号から書きます (11-9)。この文を飛ばします。",
                "材質は 番号、9-11、All、\"テクスチャ名\" で選びます (「Some」は使えません)。この文を飛ばします。",
            }, warnings);
            StructureSpec spec = Assert.Single(file.Structures);
            Assert.False(spec.Invalid);
            Assert.Equal(MaterialKeyword.AlwaysCastShadow, Assert.Single(spec.Ops).Keyword);
        }

        [Fact]
        public void SelectionErrorMakesStructureUnused()
        {
            RouteProfileFile file = LoadBody("Structure \"x\"{ XFile = 1; NoShadow = All; }\nStructure \"\"{ }", out ProfileDiagnostics diag);

            Assert.Equal(2, diag.Messages.Count(m => m.Text == "選ぶ条件に誤りがあるので、この Structure を使いません。"));
            Assert.All(file.Structures, s => Assert.True(s.Invalid));
        }

        [Fact]
        public void StructureWithoutConditionsSelectsAllWithInfo()
        {
            RouteProfileFile file = LoadBody("Structure{ ExcludeMap = \"x.txt\"; NoShadow = 0; }", out ProfileDiagnostics diag);

            ProfileMessage info = Assert.Single(diag.Messages);
            Assert.Equal(ProfileSeverity.Info, info.Severity);
            Assert.True(file.Structures[0].SelectsAll);
            Assert.Equal(new[] { "x.txt" }, file.Structures[0].ExcludeMap);
        }

        [Fact]
        public void ChangeMaterialNeedsMaterialIdAndFields()
        {
            RouteProfileFile file = LoadBody(
                "Structure \"x\"{\n" +
                "  ChangeMaterial{ Diffuse = 1, 1, 1, 1; }\n" +
                "  ChangeMaterial{ MaterialID = 0; }\n" +
                "  ChangeMaterial{ MaterialID = 0; Diffuse = 1, 1, 1; }\n" +
                "  ChangeMaterial{ MaterialID = 0; Diffuse = 1, 1, 1, 0.5; }\n" +
                "}\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "ChangeMaterial には MaterialID が要ります。この ChangeMaterial を飛ばします。",
                "ChangeMaterial に書き換える欄 (Diffuse、Ambient、Specular、Emissive、Power) がありません。この ChangeMaterial を飛ばします。",
                "値の個数が違います (Diffuse は 4 個)。この文を飛ばします。",
                "ChangeMaterial に書き換える欄 (Diffuse、Ambient、Specular、Emissive、Power) がありません。この ChangeMaterial を飛ばします。",
                "Diffuse のアルファを 1 より小さくしても、描く回 (1 回目か 2 回目か) は変わりません。",
            }, warnings);
            Assert.Equal(0.5f, Assert.Single(file.Structures[0].Changes).Diffuse[3]);
        }

        [Fact]
        public void ParentSegmentInPatternIsWarned()
        {
            RouteProfileFile file = LoadBody("Structure{ XFile = \"..\\structures\\ton.x\"; }", out ProfileDiagnostics diag);

            Assert.StartsWith("パターン「..\\structures\\ton.x」に『..』があります。", SingleWarning(diag).Text);
            Assert.False(file.Structures[0].Invalid);
        }

        // ---- Map ブロックと Target ------------------------------------------

        [Fact]
        public void MapBlocksNestAndExcludeMapAppliesToWholeBlock()
        {
            RouteProfileFile file = LoadBody(
                "Map \"nanakuro\\KTKH\\*_Map*.txt\"{\n" +
                "  Zone \"a\"{ Range = All; }\n" +
                "  Map \"*810H*\"{ Structure \"x\"{ NoShadow = 0; } }\n" +
                "  ExcludeMap = \"nanakuro\\KTKH\\650H_MapB.txt\";\n" +
                "  Underground = yes;\n" +
                "}\n" +
                "Map{ Zone \"b\"{ Range = All; } }\n", out ProfileDiagnostics diag);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(2, warnings.Length);
            Assert.Equal("『Underground』は Map ブロックの中には書けません (Zone に書きます)。この文を飛ばします。", warnings[0]);
            Assert.StartsWith("Map ブロックにパターンがありません", warnings[1]);

            MapCondition zoneCondition = Assert.Single(file.Zones).MapCondition;
            const string root = "G:\\Documents\\BveTs\\Scenarios\\nanakuro\\KTKH\\";
            Assert.True(zoneCondition.Matches(root + "810H_Map_2.txt"));
            Assert.False(zoneCondition.Matches(root + "650H_MapB.txt"));
            Assert.False(zoneCondition.Matches("G:\\Documents\\BveTs\\Scenarios\\都営浅草線・京急本線\\1388K_Map.txt"));

            MapCondition structureCondition = file.Structures[0].MapCondition;
            Assert.Same(zoneCondition, structureCondition.Parent);
            Assert.True(structureCondition.Matches(root + "810H_Map.txt"));
            Assert.False(structureCondition.Matches(root + "1110K_Map.txt"));
        }

        [Fact]
        public void TargetMatchesAllFields()
        {
            RouteProfileFile file = Load(
                "PluginHeader{ BveShadowVersion = 1.00; PluginType = Route; }\n" +
                "Target{\n" +
                "  RouteTitle = \"京急*\", \"都営浅草線\";\n" +
                "  Map = \"nanakuro\\KTKH\\*_Map*.txt\";\n" +
                "  ExcludeMap = \"nanakuro\\KTKH\\650H_MapB.txt\";\n" +
                "  StructureList = \"*_Structures*.csv\";\n" +
                "}\n", out ProfileDiagnostics diag, ProfileLayer.L2Distribution);

            Assert.Empty(diag.Messages);
            TargetSpec target = file.Target;
            const string root = "G:\\Documents\\BveTs\\Scenarios\\nanakuro\\KTKH\\";
            string[] lists = { root + "1682D_Structures③.csv" };

            Assert.True(target.Matches("京急本線", null, root + "1682D_Map②.txt", lists, out string hit));
            Assert.Contains("Map「nanakuro\\KTKH\\*_Map*.txt」", hit);

            Assert.False(target.Matches("JR", null, root + "810H_Map.txt", lists, out string title));
            Assert.Equal("RouteTitle が「JR」に当たりません。", title);
            Assert.False(target.Matches("都営浅草線", null, root + "650H_MapB.txt", lists, out string excluded));
            Assert.StartsWith("ExcludeMap「nanakuro\\KTKH\\650H_MapB.txt」", excluded);
            Assert.False(target.Matches("都営浅草線", null, root + "810H_Map.txt", new[] { root + "810H.csv" }, out string list));
            Assert.StartsWith("StructureList", list);
            Assert.False(target.Matches("都営浅草線", null, "G:\\other\\810H_Map.txt", lists, out _));
        }

        // ---- 車両の指定との住み分け (車両の仕様 3.5) ----------------------------

        [Fact]
        public void VehicleProfileInRoutePlaceIsInfoAndUnused()
        {
            // 版の数え方は路線と別なので、路線より新しい版でも「未対応バージョン」とは言いません。
            const string vehicle =
                "PluginHeader{ BveShadowVersion = 1.50; PluginType = Vehicle; PluginName = \"京急新1000\"; }\n" +
                "Lamp \"前照灯\"{ Type = Headlight; Position = (1.05, 3.23, -0.62); Mirror = yes; }\n" +
                "HeadlightState{ Subject = ats45; Low = 0; High = 1; Default = Off; }\n";

            foreach (ProfileLayer layer in new[] { ProfileLayer.L1Author, ProfileLayer.L2Distribution })
            {
                Assert.Null(Load(vehicle, out ProfileDiagnostics diag, layer));
                ProfileMessage info = Assert.Single(diag.Messages);
                Assert.Equal(ProfileSeverity.Info, info.Severity);
                Assert.Equal("車両の指定 (PluginType = Vehicle) なので、路線の指定としては読みません。", info.Text);
                Assert.Equal(1, info.Line);
            }

            // 文字列で書いても、大文字小文字が違っても同じです。
            Assert.Null(Load("PluginHeader{ PluginType = \"vehicle\"; }", out ProfileDiagnostics quoted, ProfileLayer.L2Distribution));
            Assert.Equal(ProfileSeverity.Info, Assert.Single(quoted.Messages).Severity);

            // BveShadow.user.txt には User を置くので、今までどおり致命的なエラーです。
            Assert.Equal("不正なプラグインタイプです (この場所には User を置きます)。", Fatal(vehicle, ProfileLayer.L4User));
        }

        [Fact]
        public void UserVehicleBlocksAreSkippedSilently()
        {
            // BveShadow.user.txt の Vehicle "パターン"{ … } は車両の段が使います。路線の段では、中に車両の読み方の文
            // (組、Default = Off;、DefineSwitch のブロック) があっても、何も知らせずに飛ばします。
            RouteProfileFile file = LoadBody(
                "Zone \"地下駅\"{ Exposure = 0; }\n" +
                "Vehicle \"redballoon\\KEIKYU1000s_VehiclePac\\Vehicle\\*.txt\"{\n" +
                "    Lamp \"前照灯\"{ Type = Headlight; Position = (1.05, 3.23, -0.62); Mirror = yes; Color = hid; }\n" +
                "    HeadlightState{ Subject = ats45; Low = 0; High = 1; Default = Off; BeamKey = L; }\n" +
                "    DefineSwitch \"急行灯\"{ Entry = \"消灯\"; Entry = \"点灯\", ats224; }\n" +
                "    HidePanel \"前照灯の光の絵\"{ Subject = ats45; Image = \"hdlight*.png\"; Active = no; }\n" +
                "    Vehicle \"*\\1081_2012.txt\"{ Lamp \"前照灯\"{ Active = no; } }\n" +
                "}\n" +
                "Structure \"x\"{ NoShadow = 1; }\n", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Equal("地下駅", Assert.Single(file.Zones).Name);
            Assert.Single(file.Structures);
        }

        [Fact]
        public void VehicleBlocksOutsideTheirPlacesAreWarned()
        {
            const string route = "PluginHeader{ BveShadowVersion = 1.00; PluginType = Route; }\n";
            RouteProfileFile file = Load(route +
                "Vehicle \"*\"{ Lamp \"a\"{ Type = Marker; } }\n" +
                "Lamp \"前照灯\"{ Type = Headlight; Position = (1.05, 3.23, -0.62); }\n" +
                "HeadlightState{ Low = ats213; High = ats214; Default = Off; }\n" +
                "Zone \"a\"{ Range = All; Underground = yes; }\n", out ProfileDiagnostics diag, ProfileLayer.L1Author);

            string[] warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "『Vehicle』は車両の指定 (BveShadow.Vehicle.txt) の語です。路線の指定には書けません。このブロックを飛ばします。",
                "『Lamp』は車両の指定 (BveShadow.Vehicle.txt) の語です。路線の指定には書けません。このブロックを飛ばします。",
                "『HeadlightState』は車両の指定 (BveShadow.Vehicle.txt) の語です。路線の指定には書けません。このブロックを飛ばします。",
            }, warnings);
            Assert.Equal(0, diag.Count(ProfileSeverity.Fatal));
            Assert.Single(file.Zones);

            // BveShadow.user.txt では、車両の語を Vehicle ブロックの中に書くことを知らせます。
            LoadBody("Lamp \"a\"{ Type = Tail; }\nMap \"*.txt\"{ Vehicle \"*\"{ } }\nDefineSwitch \"通過標識灯\"{ Initial = \"点灯\"; }\n", out ProfileDiagnostics user);
            warnings = user.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();
            Assert.Equal(new[]
            {
                "『Lamp』は車両の指定の語です。BveShadow.user.txt では Vehicle \"パターン\"{ … } の中に書きます。このブロックを飛ばします。",
                "『Vehicle』は Map ブロックの中には書けません (BveShadow.user.txt のファイルの頭に書きます)。このブロックを飛ばします。",
                // 車両のスイッチを書き換えるつもりの DefineSwitch には、書く所を添えます。
                "v1 ではスイッチは使えません。この DefineSwitch は当てません。車両のスイッチ (通過標識灯など) なら、Vehicle \"パターン\"{ … } の中に書きます。",
            }, warnings);
        }

        // ---- 仕様の例 ---------------------------------------------------------

        [Fact]
        public void SpecMinimalAndUserExamplesHaveNoWarnings()
        {
            // 仕様 14.1
            RouteProfileFile minimal = Load(
                "PluginHeader{\n    BveShadowVersion = 1.00;\n    PluginType = User;\n}\nStructure \"kasen35\"{\n    NoCastShadow = 1, 2;\n}\n", out ProfileDiagnostics a);
            Assert.Empty(a.Messages);
            Assert.Equal(new[] { 1, 2 }, minimal.Structures[0].Ops[0].Selector.Indices.ToArray());

            // 仕様 9.3
            RouteProfileFile user = Load(
                "PluginHeader{\n    BveShadowVersion = 1.00;\n    PluginType = User;\n}\n\n" +
                "Zone \"地下駅\"{\n    WhiteBalance = 3600;          // 作者の 3200 K を少し戻す (範囲は作者のまま)\n    Exposure = 0;                 // 明るさの補正は要らない\n}\n" +
                "Zone \"KTKH_浅草線.txt:空港線 地下\"{\n    Active = no;                  // この区間は使わない\n}\n" +
                "Structure{\n    XFile = \"KEIKYU_mike\\wall\\ton\\*.x\";\n    AutoShadow = \"light.dds\";     // 照明器具の指定を取り消す\n}\n", out ProfileDiagnostics b);
            Assert.Empty(b.Messages);
            Assert.Equal(2, user.Zones.Count);
            Assert.False(user.Zones[0].HasRangeStatements);
            Assert.Equal(MaterialKeyword.AutoShadow, user.Structures[0].Ops[0].Keyword);
        }

        [Fact]
        public void EditDistanceIgnoresCase()
        {
            Assert.Equal(0, EditDistance.Compute("whitebalance", "WhiteBalance"));
            Assert.Equal(1, EditDistance.Compute("WhiteBalanse", "WhiteBalance"));
            Assert.Equal(2, EditDistance.Compute("Undergruond", "Underground"));
            Assert.Equal(3, EditDistance.Compute("", "abc"));
        }
    }
}
