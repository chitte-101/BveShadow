using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using BveShadow.Core;
using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>ストラクチャーと材質の表 (仕様 7.1〜7.7) の試験です。</summary>
    public class StructureRuleTableTests : ProfileTestBase
    {
        private const string KtkhFolder = @"G:\Documents\BveTs\Scenarios\nanakuro\KTKH\";
        private const string TonFolder = KtkhFolder + @"structures\KEIKYU_mike\wall\ton\";
        private const string MapPath = KtkhFolder + "810H_Map.txt";
        private const string ListPath = KtkhFolder + "810H_Structures.csv";

        private static readonly string[] Keywords =
        {
            "NoCastShadow", "NoReceiveShadow", "NoShadow", "AlwaysCastShadow", "AlwaysReceiveShadow",
            "HardCutout", "NoHardCutout", "LightSource", "NotLightSource", "Transparent", "AlphaZeroTest",
        };

        private static string Header(ProfileLayer layer)
            => "PluginHeader{ BveShadowVersion = 1.00; PluginType = " + (layer == ProfileLayer.L4User ? "User" : "Route") + "; }\n"
               + (layer == ProfileLayer.L2Distribution ? "Target{ Map = \"*.txt\"; }\n" : string.Empty);

        private static string DefaultPath(ProfileLayer layer)
        {
            switch (layer)
            {
                case ProfileLayer.L1Author: return KtkhFolder + "BveShadow.txt";
                case ProfileLayer.L2Distribution: return @"C:\BveEx\Extensions\BveShadow.Routes\KTKH.txt";
                default: return @"C:\BveEx\Extensions\BveShadow.user.txt";
            }
        }

        /// <summary>路線の指定のファイルを 1 つ読んで、層の Structure にします (致命的なエラーが無いことも確かめます)。</summary>
        private static LayerSpecs Layer(ProfileLayer layer, string body, string path = null)
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = ProfileCompiler.Load(Encoding.UTF8.GetBytes(Header(layer) + body), path ?? DefaultPath(layer), layer, diag);
            Assert.NotNull(file);
            Assert.DoesNotContain(diag.Messages, m => m.Severity == ProfileSeverity.Fatal);
            return LayerSpecs.FromFiles(layer, new[] { file });
        }

        private static LayerSpecs Rules(params string[] lines)
            => new LayerSpecs(ProfileLayer.L3Rules, ShadowRules.Parse(lines, null).ToStructureSpecs());

        private static StructureKeyInfo Key(string key, int model, string xFile = "ton_light5.x", string list = ListPath)
            => new StructureKeyInfo(key, list, xFile is null ? null : TonFolder + xFile, model);

        private static StructureRuleTable Build(IReadOnlyList<StructureKeyInfo> keys, int materials, ProfileDiagnostics diag, params LayerSpecs[] layers)
            => StructureRuleTable.Build(keys, layers, MapPath, null, id => materials, diag);

        private static StructureRuleTable Build(StructureKeyInfo key, int materials, params LayerSpecs[] layers)
            => Build(new[] { key }, materials, new ProfileDiagnostics(), layers);

        // ---- 今の rules.txt と同じ旗 -------------------------------------------

        [Fact]
        public void AgreesWithShadowRulesForEverySingleLine()
        {
            StructureKeyInfo[] keys = { Key("WallL19", 0), Key("wallr19", 1), Key("kasen_a", 2), Key("Freeobj1145", 3) };
            string[] materialForms = { "", "[0]", "[1, 3]" };

            // 1 行に書けるキーワードの組合せをすべて試します (材質番号の有無も)。
            for (int mask = 1; mask < 1 << Keywords.Length; mask++)
            {
                var words = new List<string>();
                for (int k = 0; k < Keywords.Length; k++) if ((mask & (1 << k)) != 0) words.Add(Keywords[k]);
                foreach (string materials in materialForms)
                {
                    string line = "WallL19" + materials + " = " + string.Join(" ", words);
                    AssertSameAsShadowRules(new[] { line }, keys, 4);
                }
            }
        }

        [Fact]
        public void AgreesWithShadowRulesForPairsOfLines()
        {
            StructureKeyInfo[] keys = { Key("WallL19", 0), Key("wallr19", 1), Key("kasen_a", 2), Key("Freeobj1145", 3) };
            string[] materialForms = { "", "[0]", "[2, 3]" };
            string[] patterns = { "Wall*", "WALLL19", "*19", "kasen*", "Wall?19", "*" };

            int p = 0;
            foreach (string first in Keywords)
                foreach (string second in Keywords)
                    foreach (string m1 in materialForms)
                        foreach (string m2 in materialForms)
                        {
                            string a = patterns[p % patterns.Length] + m1 + " = " + first;
                            string b = patterns[(p / patterns.Length + 1) % patterns.Length] + m2 + " = " + second;
                            p++;
                            AssertSameAsShadowRules(new[] { a, b }, keys, 4);
                        }
        }

        [Fact]
        public void AgreesWithShadowRulesForBundledStyleRules()
        {
            StructureKeyInfo[] keys = { Key("kasen_pole", 0), Key("WallL19", 1), Key("sign_a", 2), Key("glow", 3), Key("door", 4) };
            AssertSameAsShadowRules(new[]
            {
                "; コメントの行",
                "kasen* = NoCastShadow   ; 架線は影を落としません",
                "sign* = AlwaysReceiveShadow, HardCutout",
                "glow[1] = Transparent",
                "glow = LightSource",
                "door = NoHardCutout",
                "door[0, 2] = NotLightSource NoReceiveShadow",
                "WallL19[9, 10, 11] = LightSource",
                "bad[0] = HardCutout",
                "unknown = Nothing",
            }, keys, 12);
        }

        private static void AssertSameAsShadowRules(string[] lines, StructureKeyInfo[] keys, int materials)
        {
            ShadowRules rules = ShadowRules.Parse(lines, null);
            StructureRuleTable table = StructureRuleTable.Build(keys,
                new[] { new LayerSpecs(ProfileLayer.L3Rules, rules.ToStructureSpecs()) }, MapPath, null, id => materials, new ProfileDiagnostics());

            bool transparent = false;
            foreach (StructureKeyInfo key in keys)
            {
                ModelRules model = table.Get(key.ModelId);
                Assert.True(rules.GetFlags(key.Key) == model.ToModelFlags(), $"{string.Join(" / ", lines)}: {key.Key} 全体 {rules.GetFlags(key.Key)} ≠ {model.ToModelFlags()}");
                for (int i = 0; i < materials; i++)
                {
                    Assert.True(rules.GetFlags(key.Key, i) == model.ToFlags(i), $"{string.Join(" / ", lines)}: {key.Key}[{i}] {rules.GetFlags(key.Key, i)} ≠ {model.ToFlags(i)}");
                    if ((rules.GetFlags(key.Key, i) & ShadowFlags.Transparent) != 0) transparent = true;
                }
            }

            // 表の HasTransparent は、当たったキーに Transparent があるときだけ真です (rules.txt の HasTransparent は当たらない行も数えます)。
            Assert.Equal(transparent, table.HasTransparent);
        }

        [Fact]
        public void RulesTxtKeepsQuestionMarkLiteral()
        {
            // rules.txt は今と同じく * だけを使います。新しい書式では ? が 1 文字に当たります。
            StructureKeyInfo key = Key("WallL19", 0);
            Assert.Equal(ShadowFlags.None, Build(key, 4, Rules("Wall?19 = NoShadow")).Get(0).ToFlags(0));
            Assert.Equal(ShadowFlags.NoShadow, Build(key, 4, Layer(ProfileLayer.L1Author, "Structure \"Wall?19\"{ NoShadow = All; }")).Get(0).ToFlags(0));
        }

        [Fact]
        public void ToStructureSpecsKeepsLinesAndSplitsBothCutouts()
        {
            ShadowRules rules = ShadowRules.Parse(new[] { "; 頭のコメント", "a = HardCutout NoHardCutout NoShadow", "b[2, 0] = Transparent" }, null);
            List<StructureSpec> specs = rules.ToStructureSpecs().ToList();

            Assert.Equal(3, specs.Count);
            Assert.All(specs, s => Assert.True(s.LegacyKeyMatch));
            Assert.Equal(new[] { 2, 2, 3 }, specs.Select(s => s.Line).ToArray());
            Assert.Equal(HardCutoutMode.Yes, specs[0].HardCutout);
            Assert.Equal(HardCutoutMode.No, specs[1].HardCutout);
            Assert.True(specs[0].Ops.All(o => o.Selector.All));
            Assert.Equal(new[] { 0, 2 }, specs[2].Ops.Single().Selector.Indices);
            Assert.Equal(MaterialKeyword.Transparent, specs[2].Ops.Single().Keyword);
            Assert.Equal("BveShadow.rules.txt", specs[0].SourceFile);
        }

        // ---- 層の合成 (仕様 7.6) ----------------------------------------------

        [Fact]
        public void UpperLayerReplacesOnlyWrittenAxes()
        {
            ModelRules model = Build(Key("WallL19", 0), 5,
                Layer(ProfileLayer.L1Author, "Structure \"WallL19\"{ NoCastShadow = All; LightSource = 2; NoReceiveShadow = 3; }"),
                Layer(ProfileLayer.L4User, "Structure \"WallL19\"{ AlwaysCastShadow = 0; NotLightSource = 2; }")).Get(0);

            Assert.Equal(ShadowFlags.AlwaysCastShadow, model.ToFlags(0));
            Assert.Equal(ShadowFlags.NoCastShadow, model.ToFlags(1));
            Assert.Equal(ShadowFlags.NoCastShadow | ShadowFlags.NotLightSource, model.ToFlags(2));
            Assert.Equal(ShadowFlags.NoCastShadow | ShadowFlags.NoReceiveShadow, model.ToFlags(3));
            Assert.Equal(ShadowFlags.NoCastShadow, model.ToModelFlags());
        }

        [Fact]
        public void SameLayerKeepsAllFlagsSoNoWinsAsBefore()
        {
            // 同じ層 (L1 の 2 つのファイル) で食い違ったときは、今の実装と同じく旗を全部立てます。
            // 使う側では「しない」が「必ず」に、NotLightSource が LightSource に、NoHardCutout が HardCutout に勝ちます。
            LayerSpecs first = Layer(ProfileLayer.L1Author, "Structure \"WallL19\"{ NoCastShadow = 0; LightSource = 1; HardCutout = yes; }", KtkhFolder + "BveShadow.txt");
            LayerSpecs second = Layer(ProfileLayer.L1Author, "Structure \"Wall*\"{ AlwaysCastShadow = 0; NotLightSource = 1; HardCutout = no; }", KtkhFolder + "BveShadow.a.txt");
            LayerSpecs distribution = Layer(ProfileLayer.L2Distribution, "Structure \"WallL19\"{ NoReceiveShadow = 2; }");

            // 層の弱い順に並べ直すので、渡す順は問いません。
            ModelRules model = Build(Key("WallL19", 0), 3, distribution, first, second).Get(0);

            Assert.Equal(ShadowFlags.NoCastShadow | ShadowFlags.AlwaysCastShadow, model.ToFlags(0));
            Assert.Equal(ShadowFlags.LightSource | ShadowFlags.NotLightSource, model.ToFlags(1));
            Assert.Equal(ShadowFlags.NoReceiveShadow, model.ToFlags(2));
            Assert.Equal(ShadowFlags.HardCutout | ShadowFlags.NoHardCutout, model.ToModelFlags());
            Assert.Equal(new[] { "BveShadow.txt:2", "BveShadow.a.txt:2", "KTKH.txt:3" }, model.Sources);
        }

        [Fact]
        public void AutoShadowClearsLowerLayersButNotItsOwnLayer()
        {
            ModelRules model = Build(Key("WallL19", 0), 12,
                Layer(ProfileLayer.L1Author, "Structure{ XFile = \"KEIKYU_mike\\wall\\ton\\*.x\"; LightSource = 9-11; NoShadow = 0; AutoShadow = 0; Transparent = 4; HardCutout = yes; }"),
                Layer(ProfileLayer.L4User, "Structure{ XFile = \"KEIKYU_mike\\wall\\ton\\*.x\"; AutoShadow = 9-11, 4; HardCutout = auto; }")).Get(0);

            // 同じ層の AutoShadow は、何も書いていない軸だけを自動にします。
            Assert.Equal(ShadowFlags.NoShadow, model.ToFlags(0));
            for (int i = 9; i <= 11; i++) Assert.Equal(ShadowFlags.None, model.ToFlags(i));

            // AutoShadow は影の指定を取り消しますが、描く順 (Transparent) は読み込み時だけの指定なので残します。
            Assert.Equal(ShadowFlags.Transparent, model.ToFlags(4));
            Assert.True(model.HasTransparent);

            // HardCutout = auto は下の層の抜きの指定を取り消します。
            Assert.Equal(ShadowFlags.None, model.ToModelFlags());
        }

        [Fact]
        public void LightSourceAndAlwaysReceiveShadowReplaceEachOther()
        {
            // AlwaysReceiveShadow は光源の扱いもやめ、LightSource は光源なので影を受けません。上の層の方が勝ちます。
            ModelRules model = Build(Key("WallL19", 0), 3,
                Layer(ProfileLayer.L1Author, "Structure \"WallL19\"{ AlwaysReceiveShadow = 0; LightSource = 1; NoReceiveShadow = 2; }"),
                Layer(ProfileLayer.L4User, "Structure \"WallL19\"{ LightSource = 0; AlwaysReceiveShadow = 1; LightSource = 2; }")).Get(0);

            Assert.Equal(ShadowFlags.LightSource, model.ToFlags(0));
            Assert.Equal(ShadowFlags.AlwaysReceiveShadow, model.ToFlags(1));
            Assert.Equal(ShadowFlags.LightSource, model.ToFlags(2));
        }

        [Fact]
        public void RulesTxtIsAboveAuthorAndBelowUser()
        {
            LayerSpecs author = Layer(ProfileLayer.L1Author, "Structure \"WallL19\"{ LightSource = 2; AlwaysCastShadow = All; }");
            LayerSpecs rules = Rules("WallL19[2] = NotLightSource", "Wall* = NoCastShadow");

            ModelRules model = Build(Key("WallL19", 0), 4, rules, author).Get(0);
            Assert.Equal(ShadowFlags.NoCastShadow | ShadowFlags.NotLightSource, model.ToFlags(2));
            Assert.Equal(ShadowFlags.NoCastShadow, model.ToFlags(0));
            Assert.Equal(ShadowFlags.NoCastShadow, model.ToModelFlags());

            LayerSpecs user = Layer(ProfileLayer.L4User, "Structure \"WallL19\"{ AutoShadow = All; }");
            model = Build(Key("WallL19", 0), 4, author, rules, user).Get(0);
            for (int i = 0; i < 4; i++) Assert.Equal(ShadowFlags.None, model.ToFlags(i));
            Assert.Equal(ShadowFlags.None, model.ToModelFlags());
        }

        [Fact]
        public void ChangeMaterialMergesFieldsAndRestoreClearsLowerLayers()
        {
            ModelRules model = Build(Key("WallL19", 0), 13,
                Layer(ProfileLayer.L1Author,
                    "Structure \"WallL19\"{\n" +
                    "  ChangeMaterial{ MaterialID = 9-11; Diffuse = 1, 1, 1, 1; Emissive = 1, 1, 1; }\n" +
                    "  ChangeMaterial{ MaterialID = 10; Emissive = 0.5, 0.5, 0.5; }\n" +
                    "  ChangeMaterial{ MaterialID = 12; Power = 8; }\n" +
                    "}"),
                Layer(ProfileLayer.L4User,
                    "Structure \"WallL19\"{\n" +
                    "  ChangeMaterial{ MaterialID = 9; Emissive = 0.2, 0.2, 0.2; }\n" +
                    "  RestoreMaterial = 11, 12;\n" +
                    "  ChangeMaterial{ MaterialID = 12; Specular = 0, 0, 0; }\n" +
                    "}")).Get(0);

            Assert.True(model.HasChanges);
            Assert.Null(model.GetChange(8));

            ChangeFields m9 = model.GetChange(9);
            Assert.Equal(new[] { 1f, 1f, 1f, 1f }, m9.Diffuse);
            Assert.Equal(new[] { 0.2f, 0.2f, 0.2f }, m9.Emissive);
            Assert.Equal("BveShadow.txt:3", m9.SourceOf(ChangeField.Diffuse));
            Assert.Equal("BveShadow.user.txt:3", m9.SourceOf(ChangeField.Emissive));
            Assert.Null(m9.SourceOf(ChangeField.Power));

            // 同じ層では後に書いた物が勝ちます。
            Assert.Equal(new[] { 0.5f, 0.5f, 0.5f }, model.GetChange(10).Emissive);
            Assert.Equal("BveShadow.txt:4", model.GetChange(10).SourceOf(ChangeField.Emissive));

            // RestoreMaterial は下の層の欄を消します。同じ層の ChangeMaterial はそのまま当てます。
            Assert.Null(model.GetChange(11));
            ChangeFields m12 = model.GetChange(12);
            Assert.False(m12.Power.HasValue);
            Assert.Equal(new[] { 0f, 0f, 0f }, m12.Specular);

            // ChangeMaterial は旗を変えません。
            Assert.Equal(ShadowFlags.None, model.ToFlags(9));
        }

        [Fact]
        public void ChangeAlphaComposesAsAFieldOfChangeMaterial()
        {
            ModelRules model = Build(Key("car_a", 0), 6,
                Layer(ProfileLayer.L1Author,
                    "NightThreshold = 0.1;\n" +
                    "Structure \"car*\"{\n" +
                    "  ChangeAlpha = 1-3, NightAlpha;\n" +
                    "  ChangeMaterial{ MaterialID = 1; Emissive = 1, 1, 1; }\n" +
                    "  ChangeAlpha = 2, 0.5;\n" +
                    "  ChangeAlpha = 5, TunnelAlpha;\n" +
                    "}"),
                Layer(ProfileLayer.L4User,
                    "Structure \"car_a\"{\n" +
                    "  ChangeAlpha = 1, DarkAlpha;\n" +
                    "  RestoreMaterial = 3;\n" +
                    "}")).Get(0);

            Assert.True(model.HasChanges);
            Assert.Null(model.GetChange(0));

            // 上の層の ChangeAlpha が、下の層の ChangeAlpha だけを置き換えます。ChangeMaterial の欄はそのままです。
            ChangeFields m1 = model.GetChange(1);
            Assert.Equal(AlphaKind.DarkAlpha, m1.Alpha.Kind);
            Assert.Equal(new[] { 1f, 1f, 1f }, m1.Emissive);
            Assert.Equal("BveShadow.user.txt:3", m1.SourceOf(ChangeField.Alpha));
            Assert.Equal("BveShadow.txt:5", m1.SourceOf(ChangeField.Emissive));

            // 同じ層では後に書いた物が勝ちます。DayAlpha・NightAlpha の境は、そのファイルの NightThreshold です。
            ChangeFields m2 = model.GetChange(2);
            Assert.Equal(AlphaKind.Constant, m2.Alpha.Kind);
            Assert.Equal(0.5f, m2.Alpha.Value);
            Assert.True(m2.HasNoMaterialFields);

            // RestoreMaterial は下の層の ChangeAlpha も消します。
            Assert.Null(model.GetChange(3));
            Assert.Equal(AlphaKind.TunnelAlpha, model.GetChange(5).Alpha.Kind);

            ModelRules author = Build(Key("car_a", 0), 6, Layer(ProfileLayer.L1Author,
                "NightThreshold = 0.1;\nStructure \"car*\"{ ChangeAlpha = 1, NightAlpha; }")).Get(0);
            Assert.Equal(0.1f, author.GetChange(1).Alpha.NightThreshold);
            Assert.Equal("ChangeAlpha NightAlpha (NightThreshold 0.1)", author.GetChange(1).ToString());

            // 材質の数が分からないモデルでは、ChangeAlpha に書いた番号の最大 + 1 で表を作ります。
            ModelRules unknown = Build(Key("car_a", 0, xFile: null), -1, Layer(ProfileLayer.L1Author,
                "Structure \"car*\"{ ChangeAlpha = 7, NightAlpha; }")).Get(0);
            Assert.Equal(8, unknown.MaterialCount);
            Assert.Equal(AlphaKind.NightAlpha, unknown.GetChange(7).Alpha.Kind);
        }

        [Fact]
        public void SharedModelWarnsWhenChangeAlphaDiffers()
        {
            var diag = new ProfileDiagnostics();
            StructureKeyInfo[] keys = { Key("car_a", 0), Key("car_b", 0) };
            ModelRules model = Build(keys, 4, diag, Layer(ProfileLayer.L1Author, "Structure \"car_a\"{ ChangeAlpha = 1, NightAlpha; }")).Get(0);

            Assert.Equal(AlphaKind.NightAlpha, model.GetChange(1).Alpha.Kind);
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Warning && m.Text.Contains("同じモデル"));
        }

        // ---- 材質の選び方 (仕様 7.2) -------------------------------------------

        [Fact]
        public void TextureSelectsDifferentNumbersPerXFile()
        {
            // 浅草線のトンネル灯 (light.dds) は、ton_light5.x では 9〜11、ton.x では 10〜12、shild.x では 7〜12 番です。
            var tables = new Dictionary<string, XMaterialTable>(StringComparer.OrdinalIgnoreCase)
            {
                { TonFolder + "ton_light5.x", Table(14, 9, 10, 11) },
                { TonFolder + "ton.x", Table(15, 10, 11, 12) },
                { TonFolder + "shild.x", Table(13, 7, 8, 9, 10, 11, 12) },
            };
            StructureKeyInfo[] keys =
            {
                Key("WallL19", 0, "ton_light5.x"),
                Key("ton", 1, "ton.x"),
                Key("shild", 2, "shild.x"),
                new StructureKeyInfo("other", ListPath, KtkhFolder + @"structures\other\light.x", 3),
            };
            var counts = new Dictionary<int, int> { { 0, 14 }, { 1, 15 }, { 2, 13 }, { 3, 4 } };

            var diag = new ProfileDiagnostics();
            RouteProfileFile sample = ZoneResolverTests.LoadSample(diag);
            StructureRuleTable table = StructureRuleTable.Build(keys, new[] { LayerSpecs.FromFiles(ProfileLayer.L2Distribution, new[] { sample }) }, MapPath,
                path => tables.TryGetValue(path, out XMaterialTable found) ? found : null, id => counts[id], diag);

            Assert.Equal(new[] { 9, 10, 11 }, LightSources(table.Get(0), 14));
            Assert.Equal(new[] { 10, 11, 12 }, LightSources(table.Get(1), 15));
            Assert.Equal(new[] { 7, 8, 9, 10, 11, 12 }, LightSources(table.Get(2), 13));
            Assert.Same(ModelRules.Empty, table.Get(3));
            Assert.Equal(3, table.Count);
            Assert.DoesNotContain(diag.Messages, m => m.Severity != ProfileSeverity.Info);
        }

        [Fact]
        public void HitReportCountsOneStructureAlone()
        {
            // ログ (仕様 13.1、14.2.3) と RouteProfileCheck の「Structure (ファイル:行): キー n 件 …」の文です。
            // rules.txt の指定と混ざらないよう、その Structure だけで数えます。
            var tables = new Dictionary<string, XMaterialTable>(StringComparer.OrdinalIgnoreCase)
            {
                { TonFolder + "ton_light5.x", Table(14, 9, 10, 11) },
                { TonFolder + "ton.x", Table(15, 10, 11, 12) },
            };
            StructureKeyInfo[] keys =
            {
                Key("WallL19", 0, "ton_light5.x"),
                Key("WallR19", 0, "ton_light5.x"),
                Key("WallL6", 1, "ton.x"),
                new StructureKeyInfo("other", ListPath, KtkhFolder + @"structures\other\wall.x", 2),
            };
            var counts = new Dictionary<int, int> { { 0, 14 }, { 1, 15 }, { 2, 4 } };
            Func<string, XMaterialTable> xTables = path => path != null && tables.TryGetValue(path, out XMaterialTable found) ? found : null;
            Func<int, int, string> textureOf = (id, m) =>
            {
                XMaterialTable table = xTables(keys.First(k => k.ModelId == id).XPath);
                return table != null && m < table.Count ? table[m].TextureFile : null;
            };

            var diag = new ProfileDiagnostics();
            RouteProfileFile sample = ZoneResolverTests.LoadSample(diag);
            StructureSpec spec = Assert.Single(sample.Structures);
            string line = StructureHitReport.Describe(spec, ProfileLayer.L2Distribution, keys, MapPath, xTables, id => counts[id], textureOf);
            Assert.Equal("Structure (KTKH_浅草線.txt:243): キー 3 件 (モデル 2 個) に当たりました。扱いを変える材質 6 面、ChangeMaterial・ChangeAlpha の材質 0 面。"
                + "材質のテクスチャ: light.dds 6 面。", line);

            // 何にも当たらない Structure は文にしません (表を作るときに情報で出ます)。
            StructureSpec none = Layer(ProfileLayer.L4User, "Structure \"nothing*\"{ NoShadow = All; }").Specs[0];
            Assert.Null(StructureHitReport.Describe(none, ProfileLayer.L4User, keys, MapPath, xTables, id => counts[id], null));
        }

        [Fact]
        public void UnusableXFileWarnsOnceAndKeepsNumbers()
        {
            var tables = new Dictionary<string, XMaterialTable>(StringComparer.OrdinalIgnoreCase) { { TonFolder + "ton_light5.x", Table(14, 9, 10, 11) } };
            StructureKeyInfo[] keys = { Key("WallL19", 0, "ton_light5.x"), Key("binary", 1, "binary.x") };
            var diag = new ProfileDiagnostics();

            // ton_light5.x は BVE の材質の数 (13) と合わないので、テクスチャでは選びません。binary.x は読めません。
            StructureRuleTable table = StructureRuleTable.Build(keys,
                new[] { Layer(ProfileLayer.L1Author, "Structure{ LightSource = \"light.dds\", 2; NoShadow = \"*.dds\"; }") }, MapPath,
                path => tables.TryGetValue(path, out XMaterialTable found) ? found : null, id => 13, diag);

            Assert.Equal(new[] { 2 }, LightSources(table.Get(0), 13));
            Assert.Equal(new[] { 2 }, LightSources(table.Get(1), 13));

            List<ProfileMessage> warnings = diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).ToList();
            Assert.Equal(2, warnings.Count);
            Assert.Equal("『WallL19』の .x (ton_light5.x) の材質の並びを使えないので、テクスチャの名前 (\"light.dds\") で材質を選べません (材質の数が BVE の読んだものと合いません (.x は 14 個、BVE は 13 個))。番号の指定は使います。",
                warnings[0].Text);
            Assert.Contains("『binary』の .x (binary.x)", warnings[1].Text);
            Assert.Equal(2, warnings[0].Line);
        }

        [Fact]
        public void OutOfRangeNumbersAreReportedOnce()
        {
            var diag = new ProfileDiagnostics();
            ModelRules model = Build(new[] { Key("WallL19", 0) }, 14, diag,
                Layer(ProfileLayer.L1Author, "Structure \"WallL19\"{ LightSource = 14, 20; NoShadow = 12-15; ChangeMaterial{ MaterialID = 30; Power = 1; } }")).Get(0);

            Assert.Equal(ShadowFlags.NoShadow, model.ToFlags(12));
            Assert.Equal(ShadowFlags.NoShadow, model.ToFlags(13));
            Assert.Equal(14, model.MaterialCount);
            Assert.False(model.HasChanges);

            string[] infos = diag.Messages.Where(m => m.Severity == ProfileSeverity.Info).Select(m => m.Text).ToArray();
            Assert.Contains("材質番号 14 は『WallL19』(ton_light5.x、材質 14 個) の範囲外です。", infos);
            Assert.Contains("材質番号 20 は『WallL19』(ton_light5.x、材質 14 個) の範囲外です。", infos);
            Assert.Contains("材質番号 14-15 (12-15) は『WallL19』(ton_light5.x、材質 14 個) の範囲外です。", infos);
            Assert.Contains("材質番号 30 は『WallL19』(ton_light5.x、材質 14 個) の範囲外です。", infos);
            Assert.Equal(4, infos.Length);
        }

        [Fact]
        public void UnknownMaterialCountUsesHighestNumber()
        {
            StructureRuleTable table = StructureRuleTable.Build(new[] { Key("WallL19", 0) },
                new[] { Layer(ProfileLayer.L1Author, "Structure \"WallL19\"{ NoReceiveShadow = 3; NoCastShadow = All; }") }, MapPath, null, id => -1, new ProfileDiagnostics());
            ModelRules model = table.Get(0);

            Assert.Equal(4, model.MaterialCount);
            Assert.Equal(ShadowFlags.NoShadow, model.ToFlags(3));
            Assert.Equal(ShadowFlags.NoCastShadow, model.ToFlags(0));
            Assert.Equal(ShadowFlags.NoCastShadow, model.ToFlags(100));
        }

        // ---- 選び方 (仕様 7.1) ------------------------------------------------

        [Fact]
        public void SelectsByKeyListAndXFile()
        {
            StructureKeyInfo[] keys =
            {
                new StructureKeyInfo("Freeobj1145", KtkhFolder + "1682D_Structures③.csv", TonFolder + "ton.x", 0),
                new StructureKeyInfo("Freeobj1145", KtkhFolder + "other.csv", TonFolder + "ton.x", 1),
                new StructureKeyInfo("pole", KtkhFolder + "810H_Structures.csv", KtkhFolder + @"structures\pole.x", 2),
            };
            StructureRuleTable table = Build(keys, 2, new ProfileDiagnostics(), Layer(ProfileLayer.L1Author,
                "Structure \"freeobj*\"{ StructureList = \"*_Structures*.csv\"; NoShadow = All; }\n" +
                "Structure{ XFile = \"KEIKYU_mike\\wall\\ton\\*.x\"; LightSource = 1; }\n"));

            Assert.Equal(ShadowFlags.NoShadow, table.Get(0).ToFlags(0));
            Assert.Equal(ShadowFlags.NoShadow | ShadowFlags.LightSource, table.Get(0).ToFlags(1));
            Assert.Equal(ShadowFlags.None, table.Get(1).ToFlags(0));
            Assert.Equal(ShadowFlags.LightSource, table.Get(1).ToFlags(1));
            Assert.Same(ModelRules.Empty, table.Get(2));
        }

        [Fact]
        public void MapBlocksAndExcludeMapFilterStructures()
        {
            LayerSpecs author = Layer(ProfileLayer.L1Author,
                "Map \"nanakuro\\KTKH\\810H_Map*.txt\"{ Structure \"WallL19\"{ NoShadow = 0; } }\n" +
                "Structure \"WallL19\"{ ExcludeMap = \"*\\810H_Map.txt\"; NoCastShadow = 1; }\n");
            StructureKeyInfo[] keys = { Key("WallL19", 0) };

            StructureRuleTable table = StructureRuleTable.Build(keys, new[] { author }, MapPath, null, id => 2, new ProfileDiagnostics());
            Assert.Equal(ShadowFlags.NoShadow, table.Get(0).ToFlags(0));
            Assert.Equal(ShadowFlags.None, table.Get(0).ToFlags(1));
            Assert.Equal(1, table.SpecCount);

            table = StructureRuleTable.Build(keys, new[] { author }, KtkhFolder + "1110K_MapC.txt", null, id => 2, new ProfileDiagnostics());
            Assert.Equal(ShadowFlags.None, table.Get(0).ToFlags(0));
            Assert.Equal(ShadowFlags.NoCastShadow, table.Get(0).ToFlags(1));
        }

        [Fact]
        public void InvalidStructuresAreNotUsed()
        {
            StructureRuleTable table = Build(Key("WallL19", 0), 2, Layer(ProfileLayer.L1Author,
                "Structure \"WallL19\"{ ModelFileName = \"ton.x\"; NoShadow = All; }\n" +
                "Structure \"WallL19\"{ XFile = 1; NoShadow = All; }\n"));
            Assert.Same(ModelRules.Empty, table.Get(0));
            Assert.Equal(0, table.SpecCount);
        }

        [Fact]
        public void UnmatchedStructuresAreInformedExceptRulesTxt()
        {
            var diag = new ProfileDiagnostics();
            Build(new[] { Key("WallL19", 0) }, 2, diag,
                Layer(ProfileLayer.L1Author, "Structure \"Nothing\", \"Else\"{ NoShadow = All; }"),
                Rules("Nothing = NoShadow"));
            ProfileMessage info = Assert.Single(diag.Messages);
            Assert.Equal(ProfileSeverity.Info, info.Severity);
            Assert.Equal("Structure \"Nothing\", \"Else\" はこのマップのどのストラクチャーにも当たりません。", info.Text);
            Assert.Equal(2, info.Line);
        }

        // ---- 共有モデル (仕様 7.1) --------------------------------------------

        [Fact]
        public void SharedModelMergesKeysAndWarnsOnConflict()
        {
            StructureKeyInfo[] keys = { Key("WallL19", 5), Key("WallR19", 5) };
            var diag = new ProfileDiagnostics();
            StructureRuleTable table = Build(keys, 3, diag, Layer(ProfileLayer.L1Author, "Structure \"WallL19\"{ NoShadow = 0; }"));

            ModelRules model = table.Get(5);
            Assert.Equal(ShadowFlags.NoShadow, model.ToFlags(0));
            Assert.Equal(new[] { "WallL19", "WallR19" }, model.Keys);
            ProfileMessage warning = Assert.Single(diag.Messages);
            Assert.Equal(ProfileSeverity.Warning, warning.Severity);
            Assert.Equal("「WallL19」と「WallR19」は、BVE が同じモデル (ton_light5.x) を使い回しています。Structure \"WallL19\" は「WallL19」にだけ当たりますが、"
                + "モデルを共有する「WallR19」にも及びます (キーごとの指定が食い違うので、全部のキーの指定を合わせて当てます)。", warning.Text);
        }

        [Fact]
        public void SharedModelWithSameSpecsDoesNotWarn()
        {
            StructureKeyInfo[] keys = { Key("WallL19", 5), Key("WallR19", 5) };
            var diag = new ProfileDiagnostics();
            StructureRuleTable table = Build(keys, 3, diag, Layer(ProfileLayer.L1Author,
                "Structure \"WallL19\"{ NoShadow = 0; }\nStructure \"WallR19\"{ NoShadow = 0; }\nStructure \"Wall?19\"{ LightSource = 1; }"));

            Assert.Equal(ShadowFlags.NoShadow, table.Get(5).ToFlags(0));
            Assert.Equal(ShadowFlags.LightSource, table.Get(5).ToFlags(1));
            Assert.Empty(diag.Messages);
        }

        // ---- 表 -------------------------------------------------------------

        [Fact]
        public void EmptyTableAndCounts()
        {
            Assert.Same(ModelRules.Empty, StructureRuleTable.Empty.Get(0));
            Assert.Equal(ShadowFlags.None, ModelRules.Empty.ToFlags(3));
            Assert.Equal(ShadowFlags.None, ModelRules.Empty.ToModelFlags());
            Assert.Null(ModelRules.Empty.GetChange(0));
            Assert.True(ModelRules.Empty.IsEmpty);

            StructureKeyInfo[] keys = { Key("WallL19", 0), Key("glow", 1), Key("plain", 2) };
            StructureRuleTable table = Build(keys, 2, new ProfileDiagnostics(), Rules("WallL19 = NoShadow", "glow[1] = Transparent"));
            Assert.Equal(2, table.Count);
            Assert.True(table.HasTransparent);
            Assert.False(table.Get(0).HasTransparent);
            Assert.True(table.Get(1).HasTransparent);
            Assert.Equal(2, table.SpecCount);

            IStructureRules rules = table;
            Assert.Same(ModelRules.Empty, rules.Get(2));
        }

        [Fact]
        public void LookupsDoNotAllocate()
        {
            StructureRuleTable table = Build(Key("WallL19", 0), 13, Layer(ProfileLayer.L1Author,
                "Structure \"WallL19\"{ LightSource = 9-11; ChangeMaterial{ MaterialID = 9; Emissive = 1, 1, 1; } }"));
            ShadowFlags sink = ShadowFlags.None;
            int changes = 0;
            for (int i = 0; i < 100; i++) sink |= table.Get(0).ToFlags(i % 15);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
            {
                ModelRules model = table.Get(i % 3);
                sink |= model.ToFlags(i % 15) | model.ToModelFlags();
                if (model.GetChange(i % 15) != null) changes++;
            }
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.Equal(0, after - before);
            Assert.Equal(ShadowFlags.LightSource, sink);
            Assert.True(changes > 0);
        }

        /// <summary>材質の数と、light.dds を貼った材質の番号から、.x の材質の並びを作ります (ほかの材質は wall.dds)。</summary>
        private static XMaterialTable Table(int count, params int[] lights)
        {
            var textures = new string[count];
            for (int i = 0; i < count; i++) textures[i] = Array.IndexOf(lights, i) >= 0 ? "light.dds" : "wall.dds";
            Assert.True(XMaterialTable.TryParse(Encoding.UTF8.GetBytes(XMaterialTableTests.MakeX(textures)), null, out XMaterialTable table, out string reason), reason);
            return table;
        }

        private static int[] LightSources(ModelRules model, int count)
        {
            var result = new List<int>();
            for (int i = 0; i < count; i++) if ((model.ToFlags(i) & ShadowFlags.LightSource) != 0) result.Add(i);
            return result.ToArray();
        }
    }
}
