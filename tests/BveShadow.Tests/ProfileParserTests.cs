using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    public class ProfileParserTests : ProfileTestBase
    {
        private const string File = "test.txt";

        private const string Header = "PluginHeader{ BveShadowVersion = 1.00; PluginType = User; }\n";

        private static ProfileNode Parse(string text, out ProfileDiagnostics diag)
        {
            diag = new ProfileDiagnostics();
            List<ProfileToken> tokens = ProfileLexer.Tokenize(text, File, diag);
            return ProfileParser.Parse(tokens, File, diag);
        }

        private static ProfileNode Parse(string text, ProfileSyntax syntax, out ProfileDiagnostics diag)
        {
            diag = new ProfileDiagnostics();
            List<ProfileToken> tokens = ProfileLexer.Tokenize(text, File, diag);
            return ProfileParser.Parse(tokens, File, diag, syntax);
        }

        /// <summary>致命的なエラーになることを確かめ、その文言を返します。</summary>
        private static string FatalText(string text)
        {
            Assert.Null(Parse(text, out ProfileDiagnostics diag));
            ProfileMessage fatal = Assert.Single(diag.Messages);
            Assert.Equal(ProfileSeverity.Fatal, fatal.Severity);
            return fatal.Text;
        }

        private static RouteProfileFile Load(string text, out ProfileDiagnostics diag, ProfileLayer layer = ProfileLayer.L4User)
        {
            diag = new ProfileDiagnostics();
            return ProfileCompiler.Load(Encoding.UTF8.GetBytes(text), File, layer, diag);
        }

        private static IEnumerable<ProfileMessage> Warnings(ProfileDiagnostics diag) => diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning);

        // ---- 見本のファイル (仕様 14.2.1) --------------------------------------

        [Fact]
        public void SampleFileReadsWithoutFatalOrWarnings()
        {
            string path = SamplePath("KTKH_浅草線.txt");
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = ProfileCompiler.Load(System.IO.File.ReadAllBytes(path), path, ProfileLayer.L2Distribution, diag);

            // 致命的なエラーも警告も出ません (情報は出てもかまいません)。
            Assert.DoesNotContain(diag.Messages, m => m.Severity != ProfileSeverity.Info);
            Assert.NotNull(file);
            Assert.Equal(ProfileText.Utf8Bom, file.EncodingName);
            Assert.Equal("KTKH_浅草線.txt", file.FileName);

            Assert.Equal(1.0, file.Header.Version);
            Assert.Equal("Route", file.Header.Type);
            Assert.Equal("都営浅草線 地下区間 (KTKH)", file.Header.Name);
            Assert.Equal("ちって", file.Header.Author);
            Assert.Single(file.Header.Description);

            Assert.Equal(new[] { "nanakuro\\KTKH\\*_Map*.txt", "都営浅草線・京急本線\\*_Map*.txt" }, file.Target.Map);
            Assert.Equal(new[] { "浅草線 地下", "大鳥居 地下", "空港線 地下", "地下駅" }, file.Zones.Select(z => z.Name));

            ZoneSpec asakusa = file.Zones[0];
            RangeSpec range = Assert.Single(asakusa.Ranges);
            Assert.Equal(3, range.From.Count);
            Assert.Equal(EdgeKind.Offset, range.From[0].Kind);
            Assert.Equal("押上", range.From[0].Station);
            Assert.Equal("曳舟", range.From[0].Toward);
            Assert.Equal(382, range.From[0].Offset);
            Assert.Equal(EdgeKind.MapEnd, range.From[1].Kind);
            Assert.Equal("押上", range.From[1].Station);
            Assert.Equal("泉岳寺", range.From[2].Station);
            Assert.Equal(3, range.To.Count);
            Assert.Equal("馬込車両検修場*", range.To[1].Toward);
            Assert.Equal(281, range.To[1].Offset);
            Assert.Equal(EdgeKind.MapEnd, range.To[2].Kind);
            Assert.Equal(new FadeSpec(60, FadePosition.Inside), asakusa.Fade.Value);
            Assert.Equal(ZoneSwitch.Yes, asakusa.Values.Underground.Value);
            Assert.Equal(ZoneSwitch.No, asakusa.Values.Platform.Value);
            Assert.Equal(ZoneTunnelLighting.Dark, asakusa.Values.TunnelLighting.Value);
            Assert.Equal(0.12f, asakusa.Values.TunnelAmbient.Value);
            Assert.True(asakusa.HasRangeStatements);
            Assert.Null(asakusa.MapCondition);

            ZoneSpec platforms = file.Zones[3];
            Assert.Empty(platforms.Ranges);
            Assert.Equal(24, platforms.Stations.Patterns.Length);
            Assert.Equal("羽田*", platforms.Stations.Patterns[23]);
            Assert.Equal(new[] { "浅草線 地下", "大鳥居 地下", "空港線 地下" }, platforms.Stations.Within);
            Assert.Equal(160.0, platforms.Stations.Before);
            Assert.Equal(15.0, platforms.Stations.After);
            Assert.Equal(new FadeSpec(50, FadePosition.Outside), platforms.Fade.Value);
            Assert.Equal(ZoneSwitch.Yes, platforms.Values.Platform.Value);
            Assert.Equal(0.7f, platforms.Values.FlatLight.Value);
            Assert.Equal(0.4f, platforms.Values.Exposure.Value);
            Assert.Equal(3200f, platforms.Values.WhiteBalance.Value.Kelvin);
            Assert.False(platforms.Values.WhiteBalance.Value.HasTint);
            Assert.Equal(WhiteBalanceMode.Screen, platforms.Values.WhiteBalance.Value.Mode);
            Assert.Equal(0.85f, platforms.Values.SaturationScale.Value);
            Assert.Equal(0.3f, platforms.Values.LocalLightScale.Value);
            Assert.False(platforms.Values.Underground.Set);
            Assert.True(platforms.HasRangeStatements);

            StructureSpec lamps = Assert.Single(file.Structures);
            Assert.Equal(249, lamps.Line);
            Assert.False(lamps.Invalid);
            Assert.Empty(lamps.KeyPatterns);
            Assert.Equal(new[] { "KEIKYU_mike\\wall\\ton\\*.x" }, lamps.XFile);
            MaterialOp op = Assert.Single(lamps.Ops);
            Assert.Equal(MaterialKeyword.LightSource, op.Keyword);
            Assert.Equal(new[] { "light.dds" }, op.Selector.TexturePatterns.ToArray());
            Assert.False(op.Selector.ContainsIndex(0));
        }

        [Fact]
        public void SampleFileReadsTheSameInShiftJis()
        {
            // 路線の作者が Shift_JIS で保存しても、同じ指定として読みます。
            string path = SamplePath("KTKH_浅草線.txt");
            string text = ProfileText.Decode(System.IO.File.ReadAllBytes(path), path, out _, null);
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = ProfileCompiler.Load(Encoding.GetEncoding(932).GetBytes(text), "sjis.txt", ProfileLayer.L1Author, diag);

            Assert.DoesNotContain(diag.Messages, m => m.Severity != ProfileSeverity.Info);
            Assert.Equal(ProfileText.ShiftJis, file.EncodingName);
            Assert.Equal(new[] { "浅草線 地下", "大鳥居 地下", "空港線 地下", "地下駅" }, file.Zones.Select(z => z.Name));
            Assert.Equal("羽空*", file.Zones[3].Stations.Patterns[22]);
        }

        // ---- RailSim の書き方 ------------------------------------------------

        [Fact]
        public void ReadsRailSimFixedOrderChangeMaterial()
        {
            // RailSim の決まった順 (MaterialID、Diffuse、Ambient、Specular、Emissive、Power) で書いた customizer をそのまま貼れます。
            RouteProfileFile file = Load(Header +
                "Structure \"ton_light5\"{\n" +
                "    ChangeMaterial{\n" +
                "        MaterialID = 9, 10, 11;\n" +
                "        Diffuse = 1.0, 1.0, 1.0, 1.0;\n" +
                "        Ambient = 1.0, 1.0, 1.0;\n" +
                "        Specular = 0.0, 0.0, 0.0;\n" +
                "        Emissive = 1.0, 1.0, 1.0;\n" +
                "        Power = 0.0;\n" +
                "    }\n" +
                "}\n", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            ChangeMaterialSpec change = Assert.Single(Assert.Single(file.Structures).Changes);
            Assert.Equal(new[] { 9, 10, 11 }, change.Target.Indices.ToArray());
            Assert.Equal(new[] { 1f, 1f, 1f, 1f }, change.Diffuse);
            Assert.Equal(new[] { 1f, 1f, 1f }, change.Ambient);
            Assert.Equal(new[] { 0f, 0f, 0f }, change.Specular);
            Assert.Equal(new[] { 1f, 1f, 1f }, change.Emissive);
            Assert.Equal(0f, change.Power);
        }

        [Fact]
        public void ChangeMaterialFieldsAreInAnyOrder()
        {
            RouteProfileFile file = Load(Header +
                "Structure \"x\"{ ChangeMaterial{ Power = 5; Emissive = 1, 1, 1; MaterialID = All; } }", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            ChangeMaterialSpec change = file.Structures[0].Changes[0];
            Assert.True(change.Target.All);
            Assert.Null(change.Diffuse);
            Assert.Equal(5f, change.Power);
        }

        [Fact]
        public void SkipsIfElseAndApplySwitchByBraces()
        {
            string text = Header +
                "Structure \"kasen*\"{\n" +
                "    If (Switch1 == 1 && Light < -2 || !Night) {\n" +
                "        NoShadow = 1;\n" +
                "        Zone \"中\"{ From = 1; To = 2; }\n" +
                "    } Else If (Switch1 >= 2) {\n" +
                "        NoShadow = 2;\n" +
                "    } Else {\n" +
                "        NoShadow = 3;\n" +
                "    }\n" +
                "    ApplySwitch \"Season\" {\n" +
                "    Case -1:\n" +
                "        LightSource = 0;\n" +
                "    Case 0, 2:\n" +
                "        LightSource = 1;\n" +
                "    Default:\n" +
                "        LightSource = 2;\n" +
                "    }\n" +
                "    NoCastShadow = 4;\n" +
                "}\n" +
                "DefineSwitch \"Season\" { Entry = \"夏\"; Entry = \"冬\"; }\n" +
                "SetSwitch = \"Season\", 1;\n";

            ProfileNode root = Parse(text, out ProfileDiagnostics parseDiag);
            Assert.NotNull(root);
            Assert.Empty(parseDiag.Messages);
            ProfileNode structure = root.Children[1];
            Assert.Equal(new[] { NodeKind.Reserved, NodeKind.Reserved, NodeKind.Assignment }, structure.Children.Select(c => c.Kind));
            Assert.Equal("If", structure.Children[0].Name);
            Assert.Equal("ApplySwitch", structure.Children[1].Name);
            Assert.Equal(NodeKind.Reserved, root.Children[2].Kind);
            Assert.Equal("SetSwitch", root.Children[3].Name);

            RouteProfileFile file = Load(text, out ProfileDiagnostics diag);
            Assert.Equal(0, diag.Count(ProfileSeverity.Fatal));
            Assert.Equal(4, Warnings(diag).Count());
            Assert.Contains(diag.Messages, m => m.Text == "v1 では条件は使えません。この If の中身は当てません。");
            Assert.Contains(diag.Messages, m => m.Text == "v1 では条件は使えません。この ApplySwitch の中身は当てません。");
            // BveShadow.user.txt では、車両のスイッチを書く所も添えます。
            Assert.Contains(diag.Messages, m => m.Text == "v1 ではスイッチは使えません。この DefineSwitch は当てません。車両のスイッチ (通過標識灯など) なら、Vehicle \"パターン\"{ … } の中に書きます。");
            Assert.Empty(file.Zones);
            MaterialOp op = Assert.Single(file.Structures[0].Ops);
            Assert.Equal(MaterialKeyword.NoCastShadow, op.Keyword);
        }

        [Fact]
        public void ExpressionOutsideReservedIsFatal()
        {
            Assert.Null(Parse("From = 87432+382;", out ProfileDiagnostics diag));
            ProfileMessage fatal = Assert.Single(diag.Messages);
            Assert.Equal("ここに『+』は書けません。", fatal.Text);
            Assert.Equal(13, fatal.Column);
        }

        // ---- 値 --------------------------------------------------------------

        [Fact]
        public void ReadsRangesAndNegativeNumbers()
        {
            ProfileNode root = Parse("LightSource = 9-11, 14; From = -205; Exposure = -0.5; X = 9 - 11;", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            ProfileValue range = root.Children[0].Values[0];
            Assert.Equal(ValueKind.Range, range.Kind);
            Assert.Equal(9, range.A);
            Assert.Equal(11, range.B);
            Assert.Equal("9-11", range.Text);
            Assert.Equal(ValueKind.Number, root.Children[0].Values[1].Kind);

            ProfileValue negative = root.Children[1].Values[0];
            Assert.Equal(ValueKind.Number, negative.Kind);
            Assert.Equal(-205, negative.A);
            Assert.Equal("-205", negative.Text);
            Assert.Equal(-0.5, root.Children[2].Values[0].A);
            Assert.Equal(ValueKind.Range, root.Children[3].Values[0].Kind);
        }

        // ---- 組 ( … ) (車両の仕様 4.1) ---------------------------------------

        [Fact]
        public void ReadsGroupsAsPlainNumbers()
        {
            ProfileNode root = Parse(
                "Position = (0.95, 1.38, -0.35);\n" +
                "Plain = 0.95, 1.38, -0.35;\n" +
                "Pair = (1, -2), (3, 4, 5, .5), 6;\n", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            ProfileNode grouped = root.Children[0], plain = root.Children[1];
            // 組で書いても並べて書いても、同じ値の並びです。組の中の値にだけ Group の印が付きます。
            Assert.Equal(plain.Values.Select(v => v.A), grouped.Values.Select(v => v.A));
            Assert.Equal(new[] { "0.95", "1.38", "-0.35" }, grouped.Values.Select(v => v.Text));
            Assert.All(grouped.Values, v =>
            {
                Assert.Equal(ValueKind.Number, v.Kind);
                Assert.Equal(1, v.Group);
            });
            Assert.All(plain.Values, v => Assert.Equal(0, v.Group));
            Assert.Equal(1, grouped.Values[0].Line);
            Assert.Equal(13, grouped.Values[0].Column);

            // 2〜4 個の組を、組でない値とも並べられます。組の番号は文の中で 1 から数えます。
            ProfileNode pair = root.Children[2];
            Assert.Equal(new[] { 1, -2, 3, 4, 5, 0.5, 6 }, pair.Values.Select(v => v.A));
            Assert.Equal(new[] { 1, 1, 2, 2, 2, 2, 0 }, pair.Values.Select(v => v.Group));
        }

        [Fact]
        public void MissingCommaInGroupIsLeftAsRangeForCompiler()
        {
            // 「1.38 -0.35」は範囲として読みます。範囲を書けない欄なので、次の段で「,」の抜けを知らせます。
            ProfileNode root = Parse("Position = (0.95, 1.38 -0.35);", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            List<ProfileValue> values = root.Children[0].Values;
            Assert.Equal(new[] { ValueKind.Number, ValueKind.Range }, values.Select(v => v.Kind));
            Assert.Equal("1.38-0.35", values[1].Text);
            Assert.Equal(1, values[1].Group);
        }

        [Fact]
        public void BrokenGroupsAreFatal()
        {
            Assert.Equal("予期しない「)」です。", FatalText("Position = ( 1, );"));
            Assert.Equal("予期しない「)」です。", FatalText("Position = ();"));
            Assert.Equal("「(」(1 行目) に対応する「)」がありません。", FatalText("Position = (1, 2, 3;"));
            Assert.Equal("「(」(1 行目) に対応する「)」がありません。", FatalText("Lamp \"a\"{ Position = (1, 2, 3\n}"));
            Assert.Equal("組の中の数は「,」で区切ります。", FatalText("Position = (1 2 3);"));
            Assert.Equal("組 ( … ) の中には数だけを書きます。", FatalText("Position = (\"a\", 1);"));
            Assert.Equal("予期しない「(」です。", FatalText("Position = ((1, 2), 3);"));
            Assert.Equal("ここに『+』は書けません。", FatalText("Position = (1 + 2, 3);"));
            Assert.Equal("「;」がありません。", FatalText("Position = (1, 2, 3)\nMirror = yes;"));
        }

        // ---- 車両の読み方 (車両の仕様 4.1) -----------------------------------

        [Fact]
        public void VehicleSyntaxReadsDefineSwitchAndDefaultAsStatements()
        {
            const string text =
                "DefineSwitch \"急行灯\"{ Entry = \"消灯\"; Entry = \"点灯\", ats224; AtsKey = H; }\n" +
                "HeadlightState{ Subject = ats45; Low = 0; High = 1; Default = Off; }\n" +
                "If \"_FRONT\"{ Lamp \"a\"{ Default = 1; } }\n" +
                "SetSwitch = \"急行灯\", 1;\n" +
                "Default:\n";

            ProfileNode root = Parse(text, ProfileSyntax.Vehicle, out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Equal(new[] { NodeKind.Block, NodeKind.Block, NodeKind.Reserved, NodeKind.Reserved, NodeKind.Reserved }, root.Children.Select(c => c.Kind));
            ProfileNode sw = root.Children[0];
            Assert.Equal(new[] { "急行灯" }, sw.BlockArgs.ToArray());
            Assert.Equal(new[] { "Entry", "Entry", "AtsKey" }, sw.Children.Select(c => c.Name));
            Assert.Equal(new[] { "点灯", "ats224" }, sw.Children[1].Values.Select(v => v.Text));

            // HeadlightState の Default = Off; は代入の文です。If と SetSwitch と ApplySwitch の外の Default: は今までどおり読み飛ばします。
            ProfileNode def = root.Children[1].Children[3];
            Assert.Equal(NodeKind.Assignment, def.Kind);
            Assert.Equal("Default", def.Name);
            Assert.True(def.Values[0].IsWord("Off"));
            Assert.Equal(new[] { "If", "SetSwitch", "Default" }, root.Children.Skip(2).Select(c => c.Name));
        }

        [Fact]
        public void RouteSyntaxIsUnchangedOutsideVehicleBlocks()
        {
            const string text = "DefineSwitch \"Season\"{ Entry = \"夏\"; }\nZone \"a\"{ Range = All; }\n";

            // 読み方を書かなければ路線の読み方です。DefineSwitch は今までどおり予約語として読み飛ばします。
            var diag = new ProfileDiagnostics();
            ProfileNode byDefault = ProfileParser.Parse(ProfileLexer.Tokenize(text, File, diag), File, diag);
            ProfileNode route = Parse(text, ProfileSyntax.Route, out ProfileDiagnostics routeDiag);
            Assert.Empty(diag.Messages);
            Assert.Empty(routeDiag.Messages);
            Assert.Equal(new[] { NodeKind.Reserved, NodeKind.Block }, byDefault.Children.Select(c => c.Kind));
            Assert.Equal(new[] { NodeKind.Reserved, NodeKind.Block }, route.Children.Select(c => c.Kind));

            // 路線の読み方では、予約語の Default に「=」を続けると、今までどおり致命的なエラーです。
            Assert.Equal("予期しない「;」です。", FatalText("Zone \"a\"{ Default = 1; }"));

            // 車両の指定のブロック (BveShadow.user.txt の Vehicle "…"{ } など) の中だけは、車両の読み方で読みます。
            ProfileNode user = Parse(
                "Vehicle \"*\"{ DefineSwitch \"急行灯\"{ Entry = \"消灯\"; } HeadlightState{ Default = Off; } }\n" +
                "HeadlightState{ Default = Low; }\n" +
                "DefineSwitch \"s\"{ }\n", out ProfileDiagnostics userDiag);
            Assert.Empty(userDiag.Messages);
            ProfileNode vehicle = user.Children[0];
            Assert.Equal(new[] { NodeKind.Block, NodeKind.Block }, vehicle.Children.Select(c => c.Kind));
            Assert.Equal(NodeKind.Assignment, vehicle.Children[1].Children[0].Kind);
            Assert.Equal(NodeKind.Assignment, user.Children[1].Children[0].Kind);
            Assert.Equal(NodeKind.Reserved, user.Children[2].Kind);
        }

        [Fact]
        public void ReadsStringsIdentifiersAndBlockArguments()
        {
            ProfileNode root = Parse("Structure \"WallL19\", \"WallR19\"{ Fade = 60, inside; }", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            ProfileNode block = Assert.Single(root.Children);
            Assert.Equal(NodeKind.Block, block.Kind);
            Assert.Equal(new[] { "WallL19", "WallR19" }, block.BlockArgs.ToArray());
            ProfileNode fade = Assert.Single(block.Children);
            Assert.Equal(ValueKind.Identifier, fade.Values[1].Kind);
            Assert.Equal("inside", fade.Values[1].Text);
        }

        [Fact]
        public void EmptyValueIsLeftForCompiler()
        {
            ProfileNode root = Parse("X = ;", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Empty(root.Children[0].Values);
        }

        // ---- 「;」のあとのコメント -------------------------------------------

        [Fact]
        public void TextAfterSemicolonOnSameLineIsCommentWithWarning()
        {
            ProfileNode root = Parse("Fade = 60; ; 坑口\nActive = no;  60 m\nFlatLight = 0.5; \"メモ\"\n", out ProfileDiagnostics diag);

            Assert.NotNull(root);
            Assert.Equal(new[] { "Fade", "Active", "FlatLight" }, root.Children.Select(c => c.Name));
            Assert.Equal(3, diag.Messages.Count);
            Assert.All(diag.Messages, m =>
            {
                Assert.Equal(ProfileSeverity.Warning, m.Severity);
                Assert.Equal("『;』のあとはコメントとして読みました。コメントは // で書きます。", m.Text);
            });
            Assert.Equal(12, diag.Messages[0].Column);
        }

        [Fact]
        public void TwoStatementsOnOneLineAreNotWarned()
        {
            ProfileNode root = Parse("Zone \"a\"{ From = 1; To = 2; }; Zone \"b\"{ Range = All; }", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Equal(2, root.Children.Count);
            Assert.Equal(2, root.Children[0].Children.Count);
        }

        [Fact]
        public void SemicolonAfterBraceIsEmptyStatement()
        {
            ProfileNode root = Parse("Target{ Map = \"a\"; };\n;\nZone \"x\"{ };", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Equal(2, root.Children.Count);
        }

        // ---- 致命的なエラー --------------------------------------------------

        [Fact]
        public void MissingSemicolonIsFatalAtEndOfLastValue()
        {
            Assert.Null(Parse("Zone \"浅草線 地下\"{\n    To = \"泉岳寺\", \"品川\", 629\n}\n", out ProfileDiagnostics diag));

            ProfileMessage fatal = Assert.Single(diag.Messages);
            Assert.Equal(ProfileSeverity.Fatal, fatal.Severity);
            Assert.Equal("「;」がありません。", fatal.Text);
            Assert.Equal(2, fatal.Line);
            Assert.Equal(26, fatal.Column);
            Assert.Equal("    To = \"泉岳寺\", \"品川\", 629", fatal.LineText);

            string[] lines = fatal.Format().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            Assert.Equal("BveShadow: 「test.txt」 2 行 26 文字目: 「;」がありません。", lines[0]);
            Assert.Equal("        To = \"泉岳寺\", \"品川\", 629", lines[1]);
            // 全角の文字の分は全角の空白で埋め、「^」が 629 のすぐ後ろに来るようにします。
            Assert.Equal("    " + "          " + "　　　" + "    " + "　　" + "      " + "^", lines[2]);
        }

        [Fact]
        public void MissingSemicolonBeforeNextStatementIsFatal()
        {
            Assert.Null(Parse("Fade = 60\nActive = no;", out ProfileDiagnostics diag));
            ProfileMessage fatal = Assert.Single(diag.Messages);
            Assert.Equal("「;」がありません。", fatal.Text);
            Assert.Equal(1, fatal.Line);
            Assert.Equal(10, fatal.Column);
        }

        [Fact]
        public void UnclosedBraceIsFatal()
        {
            Assert.Null(Parse("PluginHeader{ }\nZone \"a\"{\n  From = 1;\n", out ProfileDiagnostics diag));
            Assert.Equal("「{」(2 行目) に対応する「}」がありません。", Assert.Single(diag.Messages).Text);

            Assert.Null(Parse("If (a) { X = 1;", out ProfileDiagnostics reserved));
            Assert.Equal("「{」(1 行目) に対応する「}」がありません。", Assert.Single(reserved.Messages).Text);
        }

        [Fact]
        public void ExtraCloseBraceIsFatal()
        {
            Assert.Null(Parse("Zone \"a\"{ }\n}", out ProfileDiagnostics diag));
            ProfileMessage fatal = Assert.Single(diag.Messages);
            Assert.Equal("「}」に対応する「{」がありません。", fatal.Text);
            Assert.Equal(2, fatal.Line);
        }

        [Fact]
        public void UnexpectedTokenIsFatal()
        {
            Assert.Null(Parse("Zone \"a\" \"b\"{ }", out ProfileDiagnostics a));
            Assert.Equal("予期しない「\"b\"」です。", Assert.Single(a.Messages).Text);

            Assert.Null(Parse("Underground yes;", out ProfileDiagnostics b));
            Assert.Equal("予期しない「yes」です。", Assert.Single(b.Messages).Text);

            Assert.Null(Parse("= 1;", out ProfileDiagnostics c));
            Assert.Equal("予期しない「=」です。", Assert.Single(c.Messages).Text);
        }

        [Fact]
        public void InvalidCharacterIsFatal()
        {
            Assert.Null(Parse("Zone 浅草線{ }", out ProfileDiagnostics diag));
            ProfileMessage fatal = Assert.Single(diag.Messages);
            Assert.Equal("使えない文字『浅』です。名前は \"…\" で囲みます。", fatal.Text);
            Assert.Equal(6, fatal.Column);

            Assert.Null(Parse("Stations = 「押上」;", out ProfileDiagnostics brackets));
            Assert.Equal("使えない文字『「』です。名前は \"…\" で囲みます。", Assert.Single(brackets.Messages).Text);
        }

        [Fact]
        public void ReservedWordsComeBeforeNamedBlocks()
        {
            // If のすぐ後ろの Else は、その If の続きとして読みます。間に文があれば、対応する If の無い Else です。
            ProfileNode root = Parse("If \"x\"{ Zone \"a\"{ } } ELSE { }\nX = 1;\nelse { }\ncase 1:\n", out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Equal(new[] { "If", "X", "Else", "Case" }, root.Children.Select(c => c.Name));
            Assert.Equal(new[] { NodeKind.Reserved, NodeKind.Assignment, NodeKind.Reserved, NodeKind.Reserved }, root.Children.Select(c => c.Kind));
        }

        [Fact]
        public void LexicalFatalStopsLoad()
        {
            RouteProfileFile file = Load(Header + "/* 閉じない", out ProfileDiagnostics diag);

            Assert.Null(file);
            Assert.Equal(1, diag.Count(ProfileSeverity.Fatal));
        }

        // ---- 緯度と経度を囲まずに書いたときの手がかり (どれも致命的なエラーのままです) ----

        [Fact]
        public void UnquotedCoordinateMarksGetAHint()
        {
            const string hint = "度分秒や北緯・東経は \"…\" で囲んで書きます (例: \"北緯35度40分52秒\")。";

            Assert.Equal("使えない文字『°』です。" + hint, FatalText("Point = \"押上\", 35°40′52″, 139.8;"));
            Assert.Equal("使えない文字『度』です。" + hint, FatalText("Point = \"押上\", 35度40分52秒, 139.8;"));
            Assert.Equal("使えない文字『北』です。" + hint, FatalText("Latitude = 北緯35.68;"));
            Assert.Equal("使えない文字『東』です。" + hint, FatalText("Longitude = 東経139.76;"));
            Assert.Equal("使えない文字『南』です。" + hint, FatalText("Latitude = 南緯33.8;"));
            Assert.Equal("使えない文字『西』です。" + hint, FatalText("Longitude = 西経151.2;"));
            Assert.Equal("使えない文字『′』です。" + hint, FatalText("Latitude = 35 ′;"));

            // 囲まずに書いた駅名は、今までどおりの知らせです。
            Assert.Equal("使えない文字『北』です。名前は \"…\" で囲みます。", FatalText("Stations = 北千住;"));
            Assert.Equal("使えない文字『東』です。名前は \"…\" で囲みます。", FatalText("Stations = 東京;"));
            Assert.Equal("使えない文字『分』です。名前は \"…\" で囲みます。", FatalText("Stations = 分倍河原;"));
            Assert.Equal("使えない文字『度』です。名前は \"…\" で囲みます。", FatalText("Latitude = 35 度;"));
        }

        [Fact]
        public void QuoteInsideDmsGetsAHint()
        {
            // 地図から写した 35°40'52.4"N は、秒の " で文字列が終わります。
            Assert.Equal("「;」がありません。秒を \" で書くと文字列がそこで終わります。秒は ″ か '' か 秒 で書きます。",
                FatalText("Point = \"押上\", \"35°40'52.4\"N\", \"139°48'46.1\"E\";"));
            Assert.Equal("「;」がありません。秒を \" で書くと文字列がそこで終わります。秒は ″ か '' か 秒 で書きます。",
                FatalText("Point = \"押上\", \"35度40分52.4\"N\", \"139度48分46.1\"E\";"));

            // 度分秒でない文字列のあとは、今までどおりです。
            Assert.Equal("「;」がありません。", FatalText("Stations = \"押上\" \"浅草\";"));
            Assert.Equal("「;」がありません。", FatalText("Position = (1, 2, 3)\nMirror = yes;"));
        }

        [Fact]
        public void LeadingPlusGetsAHint()
        {
            const string hint = "ここに『+』は書けません。+ は書かずに数だけを書きます (TimeZone = 9; か \"UTC+9\")。";
            Assert.Equal(hint, FatalText("TimeZone = +9;"));
            Assert.Equal(hint, FatalText("Point = \"押上\", +35.7, +139.8;"));

            // 式の + は、今までどおりです。
            Assert.Equal("ここに『+』は書けません。", FatalText("From = 87432+382;"));
            Assert.Equal("ここに『+』は書けません。", FatalText("TimeZone = + ;"));
        }

        [Fact]
        public void CoordinatesThatNeedNoQuotes()
        {
            // 符号の付いた小数と、後ろに N・S・E・W を付けた小数は、囲まずに書けます。
            ProfileNode root = Parse("Point = 12500m, -33.8688, 151.2093E;\nPoint = 12.5km, 35.68N, 139.77E;", out ProfileDiagnostics diag);
            Assert.Empty(diag.Messages);

            List<ProfileValue> first = root.Children[0].Values;
            Assert.Equal(3, first.Count);
            Assert.Equal("m", first[0].Suffix);
            Assert.Equal(-33.8688, first[1].A);
            Assert.Equal("-33.8688", first[1].Text);
            Assert.Equal("E", first[2].Suffix);

            List<ProfileValue> second = root.Children[1].Values;
            Assert.Equal("km", second[0].Suffix);
            Assert.Equal("N", second[1].Suffix);
            Assert.Equal("35.68N", second[1].Display);
        }
    }
}
