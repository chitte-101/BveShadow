using System;
using System.Collections.Generic;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 構文の木から路線の指定 (RouteProfileFile) を作ります (仕様 4.1 の 2 段目)。
    /// 置き場所の誤り、知らない文、書けない項目、値の誤りは、その文だけ警告して飛ばし、残りは使います。
    /// 致命的なエラーにするのは、ファイルの頭 (PluginHeader・BveShadowVersion・PluginType) と、BveShadow.Routes のファイルの Target の抜けだけです。
    /// 路線の場所に置いた車両の指定 (PluginType = Vehicle) は、情報を出して使いません (車両の仕様 3.5)。
    /// 読み込み時にだけ使います。
    /// </summary>
    public static class ProfileCompiler
    {
        /// <summary>本体の知っている版です。</summary>
        public const double KnownVersion = 1.00;

        /// <summary>
        /// ファイルのバイト列を読んで (文字コードの判定 → 字句 → 構文 → 意味) 路線の指定を作ります。構文は路線の読み方 (ProfileSyntax.Route) で読みます。
        /// 致命的なエラーがあれば、ProfileDiagnostics に書いて null を返します。車両の指定だったときも、情報を書いて null を返します。
        /// </summary>
        public static RouteProfileFile Load(byte[] bytes, string path, ProfileLayer layer, ProfileDiagnostics diag)
        {
            if (diag is null) diag = new ProfileDiagnostics();
            int fatalBefore = diag.Count(ProfileSeverity.Fatal, path);

            string text = ProfileText.Decode(bytes, path, out string encodingName, diag);
            List<ProfileToken> tokens = ProfileLexer.Tokenize(text, path, diag);
            if (diag.Count(ProfileSeverity.Fatal, path) > fatalBefore) return null;

            ProfileNode root = ProfileParser.Parse(tokens, path, diag, ProfileSyntax.Route);
            if (root is null || diag.Count(ProfileSeverity.Fatal, path) > fatalBefore) return null;

            RouteProfileFile file = Compile(root, layer, path, diag);
            if (file != null) file.EncodingName = encodingName;
            return file;
        }

        /// <summary>構文の木から路線の指定を作ります。致命的なエラーがあるか、車両の指定だったときは null を返します。</summary>
        public static RouteProfileFile Compile(ProfileNode root, ProfileLayer layer, string path, ProfileDiagnostics diag)
        {
            if (root is null) return null;
            return new Compilation(root, layer, path, diag).Run();
        }

        /// <summary>文を書けるブロックの種類です。</summary>
        private enum Context
        {
            Top,
            Header,
            Target,
            Map,
            Zone,
            Range,
            Structure,
            ChangeMaterial,
            Sun,
        }

        /// <summary>ブロックの種類ごとの、代入の形で書ける語です (仕様 4.2)。並びは Context と同じです。</summary>
        private static readonly string[][] AssignWords =
        {
            new[] { "NightThreshold" },
            new[] { "BveShadowVersion", "PluginType", "PluginName", "PluginAuthor", "Description" },
            new[] { "RouteTitle", "Scenario", "Map", "ExcludeMap", "StructureList" },
            new[] { "ExcludeMap" },
            new[]
            {
                "From", "To", "Range", "Stations", "Within", "Before", "After", "Fade", "Active", "Track", "ExcludeMap",
                "Underground", "Platform", "TunnelLighting", "TunnelAmbient",
                "WhiteBalance", "SaturationScale", "Exposure", "FlatLight",
                "StrengthScale", "AmbientOcclusionScale", "GlareScale", "LocalLightScale",
            },
            new[] { "From", "To" },
            new[]
            {
                "StructureList", "XFile", "ExcludeMap", "CastShadow", "HardCutout",
                "NoCastShadow", "NoReceiveShadow", "NoShadow", "Transparent", "AlphaZeroTest",
                "AlwaysCastShadow", "AlwaysReceiveShadow", "LightSource", "NotLightSource", "AutoShadow", "RestoreMaterial", "ChangeAlpha",
            },
            new[] { "MaterialID", "Diffuse", "Ambient", "Specular", "Emissive", "Power" },
            new[] { "Point", "Line", "Bearing", "Latitude", "Longitude", "TimeZone", "North", "Fit" },
        };

        /// <summary>ブロックの種類ごとの、ブロックの形で書ける語です。並びは Context と同じです。</summary>
        private static readonly string[][] BlockWords =
        {
            new[] { "PluginHeader", "Target", "Zone", "Structure", "Map", "Sun" },
            new string[0],
            new string[0],
            new[] { "Zone", "Structure", "Map", "Sun" },
            new[] { "Range" },
            new string[0],
            new[] { "ChangeMaterial" },
            new string[0],
            new string[0],
        };

        /// <summary>知らせに使うブロックの名前です。並びは Context と同じです。</summary>
        private static readonly string[] PlaceNames = { "ファイルの頭", "PluginHeader", "Target", "Map ブロック", "Zone", "Range", "Structure", "ChangeMaterial", "Sun" };

        /// <summary>「『X』は…には書けません」の … に入れる形です。並びは Context と同じです。</summary>
        private static readonly string[] InsideNames =
            { "ファイルの頭", " PluginHeader の中", " Target の中", " Map ブロックの中", " Zone の中", " Range の中", " Structure の中", " ChangeMaterial の中", " Sun の中" };

        private static readonly Dictionary<string, MaterialKeyword> MaterialKeywords = new Dictionary<string, MaterialKeyword>(StringComparer.OrdinalIgnoreCase)
        {
            { "NoCastShadow", MaterialKeyword.NoCastShadow },
            { "NoReceiveShadow", MaterialKeyword.NoReceiveShadow },
            { "NoShadow", MaterialKeyword.NoShadow },
            { "Transparent", MaterialKeyword.Transparent },
            { "AlphaZeroTest", MaterialKeyword.AlphaZeroTest },
            { "AlwaysCastShadow", MaterialKeyword.AlwaysCastShadow },
            { "AlwaysReceiveShadow", MaterialKeyword.AlwaysReceiveShadow },
            { "LightSource", MaterialKeyword.LightSource },
            { "NotLightSource", MaterialKeyword.NotLightSource },
            { "AutoShadow", MaterialKeyword.AutoShadow },
        };

        /// <summary>RailSim の語で、BveShadow では効かないものです (仕様 10 章)。</summary>
        private static readonly string[] IneffectiveRailSimWords = { "EnvMap", "BumpMap", "ChangeTexture", "ChangeModel" };

        /// <summary>ChangeAlpha の最後の値に書ける語です (RailSim の DayAlpha・NightAlpha と、BveShadow 独自の DarkAlpha・TunnelAlpha)。</summary>
        private static readonly string[] AlphaWords = { "DayAlpha", "NightAlpha", "DarkAlpha", "TunnelAlpha" };

        /// <summary>
        /// RailSim の環境プラグインのブロックの語です。LensFlare (太陽と前照灯の両方で使う語) と Headlight (車両などの語) は、別の知らせにします。
        /// Sun は BveShadow でも使う語 (太陽の向きを決める路線の事実) なので、ここには入れません。
        /// </summary>
        private static readonly string[] EnvironmentBlocks = { "Lighting", "Whiteout" };

        private static bool ContainsWord(string[] words, string name)
        {
            foreach (string word in words) if (string.Equals(word, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string Canonical(string[] words, string name)
        {
            foreach (string word in words) if (string.Equals(word, name, StringComparison.OrdinalIgnoreCase)) return word;
            return name;
        }

        private static string BlockForm(string word)
        {
            switch (word.ToLowerInvariant())
            {
                case "pluginheader": return "PluginHeader{ … }";
                case "target": return "Target{ … }";
                case "zone": return "Zone \"名前\"{ … }";
                case "structure": return "Structure \"キー\"{ … }";
                case "map": return "Map \"パターン\"{ … }";
                case "range": return "Range{ From = …; To = …; }";
                case "changematerial": return "ChangeMaterial{ MaterialID = …; … }";
                case "sun": return "Sun{ Point = …; }";
                default: return word + "{ … }";
            }
        }

        private sealed class Compilation
        {
            private readonly ProfileNode Root;
            private readonly ProfileLayer Layer;
            private readonly string FilePath;
            private readonly ProfileDiagnostics Diag;
            private RouteProfileFile File;

            /// <summary>本体より新しい版のファイルです。知らない指定は警告ではなく情報にします。</summary>
            private bool NewerVersion;

            public Compilation(ProfileNode root, ProfileLayer layer, string path, ProfileDiagnostics diag)
            {
                Root = root;
                Layer = layer;
                FilePath = path;
                Diag = diag;
            }

            /// <summary>この層の PluginType です。L1・L2 は Route、L4 (と L3) は User です。</summary>
            private string ExpectedType => Layer == ProfileLayer.L1Author || Layer == ProfileLayer.L2Distribution ? "Route" : "User";

            public RouteProfileFile Run()
            {
                File = new RouteProfileFile { Path = FilePath, FileName = SafeFileName(FilePath), Layer = Layer };
                List<ProfileNode> children = Root.Children;

                if (children.Count == 0 || children[0].Kind != NodeKind.Block || !children[0].Is("PluginHeader"))
                {
                    if (children.Count > 0) Fatal(children[0], "PluginHeader がありません。");
                    else Diag?.Fatal(FilePath, 1, 1, "PluginHeader がありません。");
                    return null;
                }

                // 路線の場所 (マップのフォルダー、BveShadow.Routes) に置いた車両の指定は、致命的なエラーにせず、使わないことだけを知らせます。
                // 版の数え方も路線とは別なので、ファイルの頭のほかの欄より先に調べます (車両の仕様 3.5)。
                ProfileNode vehicleType = ExpectedType == "Route" ? VehicleTypeStatement(children[0]) : null;
                if (vehicleType != null)
                {
                    Info(vehicleType, "車両の指定 (PluginType = Vehicle) なので、路線の指定としては読みません。");
                    return null;
                }
                if (!CompileHeader(children[0])) return null;

                if (Layer == ProfileLayer.L2Distribution)
                {
                    bool hasTarget = false;
                    foreach (ProfileNode child in children) if (child.Kind == NodeKind.Block && child.Is("Target")) hasTarget = true;
                    if (!hasTarget)
                    {
                        Fatal(children[0], "Target がありません (BveShadow.Routes のファイルには必須です)。");
                        return null;
                    }
                }

                for (int i = 1; i < children.Count; i++) CompileTop(children[i]);

                // ChangeAlpha の DayAlpha・NightAlpha の境は、ファイルの頭の NightThreshold です (書いた位置によりません)。
                float threshold = (float)(File.NightThreshold ?? MaterialAlpha.DefaultNightThreshold);
                foreach (StructureSpec structure in File.Structures)
                    foreach (ChangeAlphaSpec alpha in structure.Alphas) alpha.NightThreshold = threshold;

                if (Layer == ProfileLayer.L2Distribution && (File.Target is null || File.Target.IsEmpty))
                {
                    Diag?.Fatal(FilePath, File.Target?.Line ?? children[0].Line, 1, "Target に使える欄がありません (BveShadow.Routes のファイルには必須です)。");
                    return null;
                }
                return File;
            }

            /// <summary>PluginHeader の中の「PluginType = Vehicle;」の文です。無ければ null です。</summary>
            private static ProfileNode VehicleTypeStatement(ProfileNode header)
            {
                foreach (ProfileNode child in header.Children)
                    if (child.Kind == NodeKind.Assignment && child.Is("PluginType") && child.Values.Count == 1 && child.Values[0].IsWord("Vehicle")) return child;
                return null;
            }

            private static string SafeFileName(string path)
            {
                if (string.IsNullOrEmpty(path)) return path;
                try
                {
                    return System.IO.Path.GetFileName(path);
                }
                catch (ArgumentException)
                {
                    int separator = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
                    return separator < 0 ? path : path.Substring(separator + 1);
                }
            }

            // ---- 知らせ -------------------------------------------------------

            private void Fatal(ProfileNode node, string text) => Diag?.Fatal(FilePath, node.Line, node.Column, text);
            private void Warn(ProfileNode node, string text) => Diag?.Warning(FilePath, node.Line, node.Column, text);
            private void Warn(ProfileValue value, string text) => Diag?.Warning(FilePath, value.Line, value.Column, text);
            private void Info(ProfileNode node, string text) => Diag?.Info(FilePath, node.Line, node.Column, text);

            private static string Fmt(double value) => ProfileText.FormatNumber(value);

            /// <summary>
            /// 受け付けなかった文を知らせます。予約語、形の違い、RailSim の効かない語、ini のキー (理由付き)、置き場所の誤り、
            /// 知らない語 (もしかして付き) の順に調べます。
            /// </summary>
            private void Reject(ProfileNode node, Context context)
            {
                string name = node.Name;
                if (node.Kind == NodeKind.Reserved)
                {
                    // BveShadow.user.txt の DefineSwitch は、車両のスイッチ (通過標識灯など) を書き換えるつもりのことが多いので、書く所も添えます。
                    if (Layer == ProfileLayer.L4User && name == "DefineSwitch")
                        Warn(node, ReservedMessage(name) + "車両のスイッチ (通過標識灯など) なら、Vehicle \"パターン\"{ … } の中に書きます。");
                    else
                        Warn(node, ReservedMessage(name));
                    return;
                }

                string skipped = node.Kind == NodeKind.Block ? "このブロックを飛ばします。" : "この文を飛ばします。";
                string[] assignWords = AssignWords[(int)context];
                string[] blockWords = BlockWords[(int)context];
                if (node.Kind == NodeKind.Block && ContainsWord(assignWords, name))
                {
                    Warn(node, $"『{name}』は {Canonical(assignWords, name)} = …; の形で書きます。{skipped}");
                    return;
                }
                if (node.Kind == NodeKind.Assignment && ContainsWord(blockWords, name))
                {
                    Warn(node, $"『{name}』は {BlockForm(Canonical(blockWords, name))} の形で書きます。{skipped}");
                    return;
                }

                string railSim = RailSimMessage(node);
                if (railSim != null)
                {
                    Warn(node, railSim);
                    return;
                }

                string vehicle = VehicleMessage(node, context);
                if (vehicle != null)
                {
                    Warn(node, vehicle);
                    return;
                }

                if (IniKeyCatalog.TryGet(name, out IniKeyInfo info))
                {
                    Warn(node, info.AuthorMessage);
                    return;
                }

                string places = PlacesFor(name);
                if (places != null)
                {
                    Warn(node, $"『{name}』は{InsideNames[(int)context]}には書けません ({places} に書きます)。{skipped}");
                    return;
                }

                string suggestion = Suggest(name, context);
                string text = suggestion is null ? $"不明な指定「{name}」を飛ばしました。" : $"不明な指定「{name}」を飛ばしました (もしかして {suggestion})。";
                if (NewerVersion) Info(node, text);
                else Warn(node, text);
            }

            private static string ReservedMessage(string word)
            {
                switch (word)
                {
                    case "DefineSwitch":
                    case "SetSwitch":
                        return $"v1 ではスイッチは使えません。この {word} は当てません。";
                    case "Case":
                    case "Default":
                        return $"『{word}』は ApplySwitch の中にだけ書けます。v1 では条件は使えません。";
                    default:
                        return $"v1 では条件は使えません。この {word} の中身は当てません。";
                }
            }

            /// <summary>RailSim の語で BveShadow では効かないものなら、その知らせを返します (仕様 10 章)。</summary>
            private static string RailSimMessage(ProfileNode node)
            {
                string name = node.Name;
                if (ContainsWord(IneffectiveRailSimWords, name)) return $"『{name}』は BveShadow では効きません。";
                if (node.Is("ModelFileName"))
                    return "『ModelFileName』は RailSim では読み込むモデルの指定です。既にあるストラクチャーを .x で選ぶには XFile と書きます。";
                if (node.Is("Object3D")) return "『Object3D』は RailSim で新しい物を作る語です。既にあるストラクチャーを選ぶには Structure と書きます。";
                // Sun のブロックは、ファイルの頭と Map ブロックで読みます。ほかの所に書いたブロックは、置き場所の誤りとして知らせます。
                if (node.Kind == NodeKind.Assignment && node.Is("Sun")) return $"『{name}』は Sun{{ Point = …; }} の形で書きます。この文を飛ばします。";
                if (node.Is("Lighting") || (node.Kind == NodeKind.Block && ContainsWord(EnvironmentBlocks, name)))
                    return $"『{name}』は環境プラグインの語です。BveShadow.ini で利用者が決めます。";
                // RailSim の Headlight は車両などに付けるレンズフレアの語で、環境の語ではありません (車両の仕様 3.5)。
                // 代入の形 (Headlight = …;) は、BveShadow.ini のキーとして知らせます。
                if (node.Kind == NodeKind.Block && node.Is("Headlight"))
                    return $"『{name}』は路線の指定には書けません。自列車の灯は車両の指定 (BveShadow.Vehicle.txt) に Lamp で書きます。";
                if (node.Kind == NodeKind.Block && node.Is("LensFlare"))
                    return $"『{name}』は RailSim では太陽 (Sun) と前照灯 (Headlight) の中に書くレンズフレアの語です。太陽のまぶしさは BveShadow.ini で利用者が決めます。";
                if (node.Is("NightThreshold"))
                    return "『NightThreshold』はファイルの頭に書きます (ChangeAlpha の DayAlpha と NightAlpha の境です。RailSim と同じく sin(太陽の高さ) で −1〜1)。"
                        + "BveShadow.ini の同名キーは BVE の光の明るさ (0〜2) で意味が違います。この文を飛ばします。";
                if (node.Is("EnvInfo")) return $"『{name}』は使えません。緯度と経度は Sun{{ Point = …; }} か Sun{{ Latitude = …; Longitude = …; }} で書きます。";
                return null;
            }

            /// <summary>
            /// 車両の指定のブロック (Vehicle、Lamp、HeadlightState など) なら、その知らせを返します (車両の仕様 4.3)。
            /// BveShadow.user.txt のファイルの頭の Vehicle ブロックは、ここに来る前に黙って飛ばしています。
            /// </summary>
            private string VehicleMessage(ProfileNode node, Context context)
            {
                if (node.Kind != NodeKind.Block || !ProfileParser.IsVehicleBlock(node.Name)) return null;
                string name = node.Name;
                if (Layer != ProfileLayer.L4User)
                    return $"『{name}』は車両の指定 (BveShadow.Vehicle.txt) の語です。路線の指定には書けません。このブロックを飛ばします。";
                if (node.Is("Vehicle"))
                    return $"『{name}』は{InsideNames[(int)context]}には書けません (BveShadow.user.txt のファイルの頭に書きます)。このブロックを飛ばします。";
                return $"『{name}』は車両の指定の語です。BveShadow.user.txt では Vehicle \"パターン\"{{ … }} の中に書きます。このブロックを飛ばします。";
            }

            /// <summary>その語を書けるブロックの名前を並べます。どこにも書けなければ null です。</summary>
            private static string PlacesFor(string name)
            {
                var places = new List<string>();
                for (int i = 0; i < PlaceNames.Length; i++)
                    if (ContainsWord(AssignWords[i], name) || ContainsWord(BlockWords[i], name)) places.Add(PlaceNames[i]);
                return places.Count == 0 ? null : string.Join("、", places);
            }

            /// <summary>そのブロックで書ける語のうち、編集距離 2 以内でいちばん近いものです。3 文字未満の語には添えません。</summary>
            private static string Suggest(string name, Context context)
            {
                if (name is null || name.Length < 3) return null;
                string best = null;
                int bestDistance = 3;
                foreach (string[] words in new[] { AssignWords[(int)context], BlockWords[(int)context] })
                    foreach (string word in words)
                    {
                        int distance = EditDistance.Compute(name, word);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            best = word;
                        }
                    }
                return best;
            }

            // ---- 値の読み方 ----------------------------------------------------

            /// <summary>組 ( … ) の中の値、単位の付いた数、色を探します。あれば警告して偽を返します (その文を飛ばします)。</summary>
            private bool CheckPlainValues(ProfileNode node)
            {
                foreach (ProfileValue value in node.Values)
                {
                    if (value.Group > 0)
                    {
                        // 組を書ける欄は車両の指定にだけあります。今までは構文の段で致命的なエラーでしたが、この文だけを飛ばします (車両の仕様 4.1)。
                        Warn(value, "この欄に組 ( … ) は書けません (括弧を外して 1, 2, 3 のように書きます)。この文を飛ばします。");
                        return false;
                    }
                    if (value.Suffix != null)
                    {
                        Warn(value, $"単位は書きません ({value.Text}{value.Suffix} → {value.Text})。この文を飛ばします。");
                        return false;
                    }
                    if (value.Kind == ValueKind.Color)
                    {
                        Warn(value, "v1 には色を書く欄がありません。この文を飛ばします。");
                        return false;
                    }
                }
                return true;
            }

            private bool CheckCount(ProfileNode node, int count)
            {
                if (node.Values.Count == count) return true;
                Warn(node, $"値の個数が違います ({node.Name} は {count} 個)。この文を飛ばします。");
                return false;
            }

            /// <summary>値の範囲を外れた数を、範囲の端に丸めて警告します。</summary>
            private double Clamp(ProfileValue value, double min, double max)
            {
                double x = value.A;
                if (x >= min && x <= max) return x;
                double clamped = x < min ? min : max;
                Warn(value, $"{value.Text} は範囲 ({Fmt(min)}〜{Fmt(max)}) の外なので {Fmt(clamped)} にしました。");
                return clamped;
            }

            /// <summary>1 つの数を読み、範囲に丸めます。</summary>
            private bool TryNumber(ProfileNode node, double min, double max, out double result)
            {
                result = 0;
                if (!CheckPlainValues(node) || !CheckCount(node, 1)) return false;
                ProfileValue value = node.Values[0];
                if (!IsPlainNumber(node, value)) return false;
                result = Clamp(value, min, max);
                return true;
            }

            /// <summary>範囲 (9-11) でない数かどうかです。違えば警告します。</summary>
            private bool IsPlainNumber(ProfileNode node, ProfileValue value)
            {
                if (value.Kind == ValueKind.Number) return true;
                if (value.Kind == ValueKind.Range) Warn(value, "式は書けません。数は 1 つで書きます。この文を飛ばします。");
                else Warn(value, $"『{node.Name}』は数で書きます。この文を飛ばします。");
                return false;
            }

            private bool TryInteger(ProfileNode node, out int result)
            {
                result = 0;
                if (!CheckPlainValues(node) || !CheckCount(node, 1)) return false;
                ProfileValue value = node.Values[0];
                if (!IsPlainNumber(node, value)) return false;
                if (!value.IsIntegerText || Math.Abs(value.A) > int.MaxValue)
                {
                    Warn(value, "整数を書く欄です。この文を飛ばします。");
                    return false;
                }
                result = (int)value.A;
                return true;
            }

            private bool TryYesNo(ProfileNode node, out bool result)
            {
                result = false;
                if (!CheckPlainValues(node) || !CheckCount(node, 1)) return false;
                ProfileValue value = node.Values[0];
                if (value.IsWord("yes")) result = true;
                else if (!value.IsWord("no"))
                {
                    Warn(value, $"『{node.Name}』は yes か no で書きます。この文を飛ばします。");
                    return false;
                }
                return true;
            }

            private bool TrySwitch(ProfileNode node, out ZoneSwitch result)
            {
                result = ZoneSwitch.Auto;
                if (!CheckPlainValues(node) || !CheckCount(node, 1)) return false;
                ProfileValue value = node.Values[0];
                if (value.IsWord("yes")) result = ZoneSwitch.Yes;
                else if (value.IsWord("no")) result = ZoneSwitch.No;
                else if (!value.IsWord("auto"))
                {
                    Warn(value, $"『{node.Name}』は yes、no、auto のどれかで書きます。この文を飛ばします。");
                    return false;
                }
                return true;
            }

            /// <summary>"…" で囲んだ値を読みます。パターンなら整え、.. があれば警告します。誤りがあれば警告して偽を返し、何も足しません。</summary>
            private bool ReadStrings(ProfileNode node, List<string> list, bool pathPattern)
            {
                if (node.Values.Count == 0)
                {
                    Warn(node, $"『{node.Name}』に値がありません。この文を飛ばします。");
                    return false;
                }
                var read = new List<string>(node.Values.Count);
                foreach (ProfileValue value in node.Values)
                {
                    if (value.Kind != ValueKind.String || value.Text.Trim().Length == 0)
                    {
                        Warn(value, $"『{node.Name}』には \"…\" で囲んだ{(pathPattern ? "パターン" : "名前")}を書きます。この文を飛ばします。");
                        return false;
                    }
                    string text = pathPattern ? PathPattern.NormalizePattern(value.Text) : value.Text.Trim();
                    if (pathPattern) WarnParentSegment(value.Line, value.Column, text);
                    read.Add(text);
                }
                list.AddRange(read);
                return true;
            }

            private void WarnParentSegment(int line, int column, string pattern)
            {
                if (PathPattern.HasParentSegment(pattern))
                    Diag?.Warning(FilePath, line, column,
                        $"パターン「{pattern}」に『..』があります。パターンはパスの末尾と比べるので、『..』の部分はどのパスにも当たりません (RailSim の相対パスを写したときの誤りかもしれません)。");
            }

            private void Set<T>(ref ZoneValue<T> slot, T value, ProfileNode node)
            {
                if (slot.Set) Warn(node, $"『{node.Name}』を 2 回書きました ({slot.Line} 行目)。後の値を使います。");
                slot = new ZoneValue<T>(value, node.Line);
            }

            // ---- ファイルの頭 --------------------------------------------------

            private bool CompileHeader(ProfileNode node)
            {
                bool versionSeen = false, typeSeen = false;
                var description = new List<string>();
                if (node.BlockArgs.Count > 0) Warn(node, "PluginHeader に名前は書けません。名前を無視しました。");

                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "bveshadowversion":
                                {
                                    if (child.Values.Count != 1 || child.Values[0].Kind != ValueKind.Number || child.Values[0].Suffix != null)
                                    {
                                        Fatal(child, "不正なバージョンです。");
                                        return false;
                                    }
                                    double version = child.Values[0].A;
                                    if (version < KnownVersion - 0.005)
                                    {
                                        Fatal(child, "不正なバージョンです。");
                                        return false;
                                    }
                                    if (version > KnownVersion + 0.005)
                                    {
                                        Warn(child, "未対応バージョンです。知らない指定は飛ばします。");
                                        NewerVersion = true;
                                    }
                                    if (versionSeen) Warn(child, "BveShadowVersion を 2 回書きました。後の値を使います。");
                                    File.Header.Version = version;
                                    versionSeen = true;
                                    continue;
                                }
                            case "railsimversion":
                                Fatal(child, "RailSimVersion ではなく BveShadowVersion と書きます。");
                                return false;
                            case "plugintype":
                                {
                                    string type = child.Values.Count == 1 && (child.Values[0].Kind == ValueKind.Identifier || child.Values[0].Kind == ValueKind.String)
                                        ? child.Values[0].Text.Trim()
                                        : null;
                                    if (!string.Equals(type, ExpectedType, StringComparison.OrdinalIgnoreCase))
                                    {
                                        Fatal(child, $"不正なプラグインタイプです (この場所には {ExpectedType} を置きます)。");
                                        return false;
                                    }
                                    File.Header.Type = ExpectedType;
                                    typeSeen = true;
                                    continue;
                                }
                            case "pluginname":
                                File.Header.Name = ReadOneString(child) ?? File.Header.Name;
                                continue;
                            case "pluginauthor":
                                File.Header.Author = ReadOneString(child) ?? File.Header.Author;
                                continue;
                            case "description":
                                {
                                    var lines = new List<string>();
                                    foreach (ProfileValue value in child.Values)
                                    {
                                        if (value.Kind != ValueKind.String)
                                        {
                                            Warn(value, "『Description』には \"…\" で囲んだ文を書きます。この文を飛ばします。");
                                            lines = null;
                                            break;
                                        }
                                        lines.Add(value.Text);
                                    }
                                    if (lines != null) description.AddRange(lines);
                                    continue;
                                }
                        }
                    }
                    Reject(child, Context.Header);
                }

                if (!versionSeen)
                {
                    Fatal(node, "BveShadowVersion がありません。");
                    return false;
                }
                if (!typeSeen)
                {
                    Fatal(node, $"PluginType がありません (この場所には {ExpectedType} を置きます)。");
                    return false;
                }
                File.Header.Description = description.ToArray();
                return true;
            }

            private string ReadOneString(ProfileNode node)
            {
                if (node.Values.Count == 1 && node.Values[0].Kind == ValueKind.String) return node.Values[0].Text;
                Warn(node, $"『{node.Name}』には \"…\" で囲んだ名前を 1 つ書きます。この文を飛ばします。");
                return null;
            }

            // ---- ファイルの頭の文、Target、Map ----------------------------------

            private void CompileTop(ProfileNode node)
            {
                if (node.Kind == NodeKind.Block)
                {
                    switch (node.Name.ToLowerInvariant())
                    {
                        case "pluginheader":
                            Warn(node, "PluginHeader はファイルの最初に 1 つだけ書きます。このブロックを飛ばします。");
                            return;
                        case "target":
                            if (File.Target != null)
                            {
                                Warn(node, $"Target は 1 つのファイルに 1 つだけ書けます ({File.Target.Line} 行目)。この Target を飛ばします。");
                                return;
                            }
                            CompileTarget(node);
                            return;
                        case "zone":
                            CompileZone(node, null);
                            return;
                        case "structure":
                            CompileStructure(node, null);
                            return;
                        case "map":
                            CompileMap(node, null);
                            return;
                        case "sun":
                            CompileSun(node, null);
                            return;
                        case "vehicle":
                            // BveShadow.user.txt の Vehicle "パターン"{ … } は、車両の段が車両の読み方で読み直して使います。
                            // 路線の段では黙って飛ばします (車両の仕様 3.5)。路線のファイルでは警告します (Reject)。
                            if (Layer == ProfileLayer.L4User) return;
                            break;
                    }
                }
                else if (node.Kind == NodeKind.Assignment && node.Is("NightThreshold"))
                {
                    // RailSim の環境プラグイン (Lighting) と同じく sin(太陽の高さ) で書きます。このファイルの ChangeAlpha にだけ効きます。
                    if (TryNumber(node, -1, 1, out double threshold))
                    {
                        if (File.NightThreshold.HasValue) Warn(node, "『NightThreshold』を 2 回書きました。後の値を使います。");
                        File.NightThreshold = threshold;
                    }
                    return;
                }
                Reject(node, Context.Top);
            }

            private void CompileTarget(ProfileNode node)
            {
                var routeTitle = new List<string>();
                var scenario = new List<string>();
                var map = new List<string>();
                var exclude = new List<string>();
                var lists = new List<string>();
                if (node.BlockArgs.Count > 0) Warn(node, "Target に名前は書けません。名前を無視しました。");

                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "routetitle":
                                ReadStrings(child, routeTitle, false);
                                continue;
                            case "scenario":
                                ReadStrings(child, scenario, true);
                                continue;
                            case "map":
                                ReadStrings(child, map, true);
                                continue;
                            case "excludemap":
                                ReadStrings(child, exclude, true);
                                continue;
                            case "structurelist":
                                ReadStrings(child, lists, true);
                                continue;
                        }
                    }
                    Reject(child, Context.Target);
                }

                File.Target = new TargetSpec
                {
                    RouteTitle = routeTitle.ToArray(),
                    Scenario = scenario.ToArray(),
                    Map = map.ToArray(),
                    ExcludeMap = exclude.ToArray(),
                    StructureList = lists.ToArray(),
                    Line = node.Line,
                };
                if (File.Target.IsEmpty && Layer != ProfileLayer.L2Distribution)
                    Warn(node, "Target に使える欄がありません。すべてのシナリオに当たります。");
            }

            private void CompileMap(ProfileNode node, MapCondition parent)
            {
                var include = new List<string>();
                foreach (string arg in node.BlockArgs)
                {
                    string pattern = PathPattern.NormalizePattern(arg);
                    if (pattern.Length == 0)
                    {
                        Warn(node, "Map ブロックに空のパターンがあります。このパターンを飛ばします。");
                        continue;
                    }
                    WarnParentSegment(node.Line, node.Column, pattern);
                    include.Add(pattern);
                }
                if (include.Count == 0)
                {
                    Warn(node, "Map ブロックにパターンがありません (Map \"パターン\"{ … })。このブロックを飛ばします。");
                    return;
                }

                // ExcludeMap は、書いた位置によらず Map ブロック全体に効きます。
                var exclude = new List<string>();
                foreach (ProfileNode child in node.Children)
                    if (child.Kind == NodeKind.Assignment && child.Is("ExcludeMap")) ReadStrings(child, exclude, true);
                var condition = new MapCondition(include.ToArray(), exclude.ToArray(), parent);

                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment && child.Is("ExcludeMap")) continue;
                    if (child.Kind == NodeKind.Block)
                    {
                        if (child.Is("Zone"))
                        {
                            CompileZone(child, condition);
                            continue;
                        }
                        if (child.Is("Structure"))
                        {
                            CompileStructure(child, condition);
                            continue;
                        }
                        if (child.Is("Map"))
                        {
                            CompileMap(child, condition);
                            continue;
                        }
                        if (child.Is("Sun"))
                        {
                            CompileSun(child, condition);
                            continue;
                        }
                    }
                    Reject(child, Context.Map);
                }
            }

            // ---- Sun ---------------------------------------------------------------

            /// <summary>RailSim の環境プラグインの Sun の中に書く語です。BveShadow の Sun{} とは中身が違うので、別の知らせにします。</summary>
            private static readonly string[] RailSimSunWords = { "LensFlare", "Color", "Size", "Texture", "Direction" };

            /// <summary>
            /// Sun ブロック (太陽の向きを決める路線の事実) を読みます。ファイルの頭と Map ブロックの中に、1 つずつ書けます。
            /// 緯度と経度はここで読み、駅の名前は読み込んだマップごとに SunResolver が距離程に直します。
            /// </summary>
            private void CompileSun(ProfileNode node, MapCondition condition)
            {
                foreach (SunSpec other in File.Suns)
                {
                    if (!ReferenceEquals(other.MapCondition, condition)) continue;
                    Warn(node, $"Sun は 1 つの場所に 1 つだけ書けます ({other.Line} 行目)。この Sun を飛ばします。");
                    return;
                }
                if (node.BlockArgs.Count > 0) Warn(node, "Sun に名前は書けません。名前を無視しました。");

                var sun = new SunSpec { SourceFile = FilePath, Layer = Layer, MapCondition = condition, Line = node.Line };
                bool fitSeen = false, zoneSeen = false;
                // Line は、Sun の中の Point を全部読んでから結びます (Point より前に書いてもかまいません)。
                List<ProfileNode> lines = null;
                foreach (ProfileNode child in node.Children)
                {
                    if (ContainsWord(RailSimSunWords, child.Name) && child.Kind != NodeKind.Reserved)
                    {
                        Warn(child, $"『{child.Name}』は RailSim の環境プラグインの Sun の語です。BveShadow の Sun{{}} には Point、Bearing、TimeZone などを書きます。");
                        continue;
                    }
                    if (child.Kind != NodeKind.Assignment)
                    {
                        Reject(child, Context.Sun);
                        continue;
                    }

                    switch (child.Name.ToLowerInvariant())
                    {
                        case "point":
                            {
                                SunPointSpec point = ReadSunPoint(child);
                                if (point != null) sun.Points.Add(point);
                                continue;
                            }
                        case "line":
                            {
                                if (lines is null) lines = new List<ProfileNode>();
                                lines.Add(child);
                                continue;
                            }
                        case "bearing":
                            {
                                SunBearingSpec bearing = ReadSunBearing(child);
                                if (bearing != null) sun.Bearings.Add(bearing);
                                continue;
                            }
                        case "latitude":
                        case "longitude":
                            {
                                bool isLatitude = child.Is("Latitude");
                                string word = isLatitude ? "Latitude" : "Longitude";
                                if (!CheckSunValues(child, "この文を飛ばします。") || !CheckCount(child, 1)) continue;
                                Sun.CoordinateAxis axis = isLatitude ? Sun.CoordinateAxis.Latitude : Sun.CoordinateAxis.Longitude;
                                if (!Sun.GeoCoordinate.TryParse(child.Values[0], axis, out double degrees, out Sun.CoordinateNote note, out string error))
                                {
                                    Warn(child.Values[0], error + "この文を飛ばします。");
                                    continue;
                                }
                                if (note.Info != null) Diag?.Info(FilePath, child.Values[0].Line, child.Values[0].Column, note.Info);
                                if ((isLatitude ? sun.Latitude : sun.Longitude).HasValue) Warn(child, $"『{word}』を 2 回書きました。後の値を使います。");
                                if (isLatitude)
                                {
                                    sun.Latitude = degrees;
                                    sun.LatitudeLine = child.Line;
                                }
                                else
                                {
                                    sun.Longitude = degrees;
                                    sun.LongitudeLine = child.Line;
                                }
                                continue;
                            }
                        case "timezone":
                            {
                                if (!CheckSunValues(child, "この文を飛ばします。") || !CheckCount(child, 1)) continue;
                                if (!Sun.UtcOffset.TryParse(child.Values[0], out double hours, out string info, out string error))
                                {
                                    Warn(child.Values[0], error + "この文を飛ばします。");
                                    continue;
                                }
                                if (info != null) Diag?.Info(FilePath, child.Values[0].Line, child.Values[0].Column, info);
                                if (zoneSeen) Warn(child, "『TimeZone』を 2 回書きました。後の値を使います。");
                                sun.UtcOffset = hours;
                                zoneSeen = true;
                                continue;
                            }
                        case "north":
                            {
                                if (!CheckPlainValues(child) || !CheckCount(child, 1) || !IsPlainNumber(child, child.Values[0])) continue;
                                if (sun.North.HasValue) Warn(child, "『North』を 2 回書きました。後の値を使います。");
                                sun.North = WrapDegrees(child.Values[0].A);
                                sun.NorthLine = child.Line;
                                continue;
                            }
                        case "fit":
                            {
                                if (!CheckPlainValues(child) || !CheckCount(child, 1)) continue;
                                ProfileValue value = child.Values[0];
                                SunFit fit;
                                if (value.IsWord("Local")) fit = SunFit.Local;
                                else if (value.IsWord("Global")) fit = SunFit.Global;
                                else if (value.IsWord("Ends")) fit = SunFit.Ends;
                                else
                                {
                                    Warn(value, "『Fit』は Local、Global、Ends のどれかで書きます。この文を飛ばします。");
                                    continue;
                                }
                                if (fitSeen) Warn(child, "『Fit』を 2 回書きました。後の値を使います。");
                                sun.Fit = fit;
                                fitSeen = true;
                                continue;
                            }
                    }
                    Reject(child, Context.Sun);
                }

                if (lines != null)
                    foreach (ProfileNode line in lines)
                    {
                        SunLineSpec spec = ReadSunLine(line, sun.Points);
                        if (spec != null) sun.Lines.Add(spec);
                    }

                if (sun.IsEmpty)
                {
                    // 中の文を 1 つずつ知らせてあるときは、重ねて知らせません。
                    if (node.Children.Count == 0) Warn(node, "Sun に何も書いていません (Point、Bearing、Latitude などを書きます)。この Sun を飛ばします。");
                    return;
                }
                File.Suns.Add(sun);
            }

            /// <summary>Sun の中の値に、範囲 (9-11)、組 ( … )、色が無いことを確かめます。あれば警告して偽を返します。</summary>
            private bool CheckSunValues(ProfileNode node, string skipped)
            {
                foreach (ProfileValue value in node.Values)
                {
                    if (value.Group > 0 || value.Kind == ValueKind.Range)
                    {
                        Warn(value, $"{Canonical(AssignWords[(int)Context.Sun], node.Name)} の値に範囲や組は書けません。{skipped}");
                        return false;
                    }
                    if (value.Kind == ValueKind.Color)
                    {
                        Warn(value, $"v1 には色を書く欄がありません。{skipped}");
                        return false;
                    }
                }
                return true;
            }

            /// <summary>Point = 場所, 緯度, 経度; か Point = 場所, "緯度, 経度"; を読みます。誤りなら警告して null を返します。</summary>
            private SunPointSpec ReadSunPoint(ProfileNode node)
            {
                const string Skipped = "この点を飛ばします。";
                const string HowTo = "Point には 場所 (距離程か \"駅名\")、緯度、経度 を書きます (例: Point = \"押上\", 35.7106, 139.8128;)。" + Skipped;
                if (!CheckSunValues(node, Skipped)) return null;

                List<ProfileValue> values = node.Values;
                if (values.Count != 2 && values.Count != 3)
                {
                    Warn(node, HowTo);
                    return null;
                }

                var point = new SunPointSpec { Line = node.Line };
                if (!ReadSunPlace(node, values[0], Skipped, HowTo, out point.Location, out point.Station, out point.SourceText)) return null;

                double latitude, longitude;
                Sun.CoordinateNote note;
                string error;
                bool ok;
                ProfileValue at = values[1];
                if (values.Count == 3)
                {
                    ok = Sun.GeoCoordinate.TryParsePair(values[1], values[2], out latitude, out longitude, out note, out error);
                }
                else
                {
                    // 地図から写した "緯度, 経度" を、そのまま 1 つの文字列で書いた形です。
                    if (values[1].Kind != ValueKind.String || !Sun.GeoCoordinate.TrySplitPair(values[1].Text, out string first, out string second))
                    {
                        Warn(node, HowTo);
                        return null;
                    }
                    ok = Sun.GeoCoordinate.TryParsePair(first, second, out latitude, out longitude, out note, out error);
                }
                if (!ok)
                {
                    Warn(at, error + Skipped);
                    return null;
                }
                if (note.Warning != null) Warn(at, note.Warning);
                if (note.Info != null) Diag?.Info(FilePath, at.Line, at.Column, note.Info);

                point.Latitude = latitude;
                point.Longitude = longitude;
                return point;
            }

            /// <summary>
            /// Line = 点, 点; を読みます。点は、同じ Sun の Point に書いた駅名か距離程を、そのとおりに書きます。
            /// 誤りなら警告して null を返します。2 点が地図で 2 km より近ければ、警告して使います。
            /// </summary>
            private SunLineSpec ReadSunLine(ProfileNode node, List<SunPointSpec> points)
            {
                const string Skipped = "この Line を飛ばします。";
                const string HowTo = "Line には、この Sun の Point を 2 つ書きます (例: Line = \"高砂\", \"金沢文庫\";)。" + Skipped;
                if (!CheckSunValues(node, Skipped)) return null;
                if (node.Values.Count != 2)
                {
                    Warn(node, HowTo);
                    return null;
                }

                var found = new SunPointSpec[2];
                for (int i = 0; i < 2; i++)
                {
                    ProfileValue value = node.Values[i];
                    if (!ReadSunPlace(node, value, Skipped, HowTo, out double? location, out string station, out string text)) return null;
                    foreach (SunPointSpec point in points)
                    {
                        bool same = station != null
                            ? point.Station != null && string.Equals(StationMatcher.Key(point.Station), StationMatcher.Key(station), StringComparison.Ordinal)
                            : point.Location.HasValue && Math.Abs(point.Location.Value - location.Value) < Sun.SunResolver.SameLocation;
                        if (!same) continue;
                        found[i] = point;
                        break;
                    }
                    if (found[i] is null)
                    {
                        Warn(value, $"Line の『{text}』は、この Sun の Point にありません。Point に書いた駅名か距離程を、そのとおりに書きます。{Skipped}");
                        return null;
                    }
                }

                if (ReferenceEquals(found[0], found[1]))
                {
                    Warn(node, $"Line に同じ点『{found[0].DisplayName}』を 2 回書きました。{Skipped}");
                    return null;
                }

                var line = new SunLineSpec { A = found[0], B = found[1], Line = node.Line };
                double chord = Sun.SunResolver.GroundDistance(line.A.Latitude, line.A.Longitude, line.B.Latitude, line.B.Longitude);
                if (chord < Sun.SunResolver.LineMinChord)
                    Warn(node, $"Line {line.DisplayName} の 2 点は {(chord / 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} km しか離れていません。"
                        + "北の向きの誤差が大きくなるので、2 km 以上離れた点を結びます。");
                return line;
            }

            /// <summary>Bearing = 方位; か Bearing = 場所, 方位; を読みます。誤りなら警告して null を返します。</summary>
            private SunBearingSpec ReadSunBearing(ProfileNode node)
            {
                const string Skipped = "この文を飛ばします。";
                const string HowTo = "Bearing には方位 (真北から時計回りの度) を書きます (例: Bearing = 119.8; か Bearing = \"品川\", 119.8;)。" + Skipped;
                if (!CheckSunValues(node, Skipped)) return null;

                List<ProfileValue> values = node.Values;
                if (values.Count != 1 && values.Count != 2)
                {
                    Warn(node, HowTo);
                    return null;
                }

                var bearing = new SunBearingSpec { Line = node.Line };
                if (values.Count == 2 && !ReadSunPlace(node, values[0], Skipped, HowTo, out bearing.Location, out bearing.Station, out _)) return null;

                ProfileValue degrees = values[values.Count - 1];
                if (degrees.Kind != ValueKind.Number || degrees.Suffix != null || double.IsNaN(degrees.A) || double.IsInfinity(degrees.A))
                {
                    Warn(degrees, HowTo);
                    return null;
                }
                bearing.Degrees = WrapDegrees(degrees.A);
                return bearing;
            }

            /// <summary>
            /// 場所 (距離程の数か "駅名") を読みます。距離程は m (単位なしか m) か km で書けます。km で書いたときは、直した値を情報で知らせます。
            /// </summary>
            private bool ReadSunPlace(ProfileNode node, ProfileValue value, string skipped, string howTo,
                out double? location, out string station, out string sourceText)
            {
                location = null;
                station = null;
                sourceText = value.Display;
                if (value.Kind == ValueKind.String)
                {
                    string name = value.Text.Trim();
                    if (name.Length == 0)
                    {
                        Warn(value, howTo);
                        return false;
                    }
                    station = name;
                    sourceText = name;
                    return true;
                }
                if (value.Kind != ValueKind.Number)
                {
                    Warn(value, howTo);
                    return false;
                }

                if (value.Suffix is null || string.Equals(value.Suffix, "m", StringComparison.OrdinalIgnoreCase))
                {
                    location = value.A;
                    return true;
                }
                if (string.Equals(value.Suffix, "km", StringComparison.OrdinalIgnoreCase))
                {
                    location = value.A * 1000;
                    Diag?.Info(FilePath, value.Line, value.Column, $"{value.Display} を距離程 {Fmt(location.Value)} m として読みました。");
                    return true;
                }
                Warn(value, $"距離程は m か km で書きます (『{value.Display}』)。{skipped}");
                return false;
            }

            /// <summary>角度 [度] を 0 以上 360 未満に直します。</summary>
            private static double WrapDegrees(double degrees)
            {
                double wrapped = degrees - 360 * Math.Floor(degrees / 360);
                return wrapped >= 360 ? 0 : wrapped;
            }

            // ---- Zone ------------------------------------------------------------

            private void CompileZone(ProfileNode node, MapCondition condition)
            {
                if (node.BlockArgs.Count != 1)
                {
                    Warn(node, "Zone には名前を 1 つ書きます (Zone \"名前\"{ … })。この Zone を飛ばします。");
                    return;
                }
                SplitQualifier(node.BlockArgs[0].Trim(), out string qualifier, out string name);
                if (name.Length == 0)
                {
                    Warn(node, "Zone の名前が空です。この Zone を飛ばします。");
                    return;
                }
                if (name[0] == '_')
                {
                    Warn(node, $"『_』で始まる Zone の名前 (「{name}」) は、将来のスイッチのために予約しています。この Zone を使いません。");
                    return;
                }

                var zone = new ZoneSpec { Name = name, QualifierFile = qualifier, SourceFile = FilePath, MapCondition = condition, Line = node.Line };

                bool hasStations = false;
                foreach (ProfileNode child in node.Children)
                    if (child.Kind == NodeKind.Assignment && child.Is("Stations")) hasStations = true;

                var direct = new RangeSpec { Line = node.Line };
                ProfileNode directFrom = null, directTo = null;
                List<string> stations = null, within = null;
                double? before = null, after = null;
                ProfileNode beforeAfterNode = null, withinNode = null;
                var exclude = new List<string>();
                bool trackInvalid = false;

                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Block && child.Is("Range"))
                    {
                        if (hasStations)
                        {
                            Warn(child, "Stations と Range は一緒に書けません。このブロックを飛ばします。");
                            continue;
                        }
                        RangeSpec range = CompileRange(child);
                        if (range != null) zone.Ranges.Add(range);
                        continue;
                    }
                    if (child.Kind != NodeKind.Assignment)
                    {
                        Reject(child, Context.Zone);
                        continue;
                    }

                    string lower = child.Name.ToLowerInvariant();
                    switch (lower)
                    {
                        case "from":
                        case "to":
                            {
                                bool isFrom = lower == "from";
                                if (hasStations)
                                {
                                    Warn(child, $"Stations と {(isFrom ? "From" : "To")} は一緒に書けません。この文を飛ばします。");
                                    continue;
                                }
                                if (isFrom && directFrom is null) directFrom = child;
                                if (!isFrom && directTo is null) directTo = child;
                                if (TryEdge(child, isFrom ? "From" : "To", out EdgeSpec edge)) (isFrom ? direct.From : direct.To).Add(edge);
                                continue;
                            }
                        case "range":
                            if (hasStations)
                            {
                                Warn(child, "Stations と Range は一緒に書けません。この文を飛ばします。");
                                continue;
                            }
                            if (child.Values.Count == 1 && child.Values[0].Kind == ValueKind.Identifier && child.Values[0].IsWord("All"))
                                zone.Ranges.Add(new RangeSpec { All = true, Line = child.Line });
                            else
                                Warn(child, "Range は Range = All; か Range{ From = …; To = …; } で書きます。この文を飛ばします。");
                            continue;
                        case "stations":
                            {
                                var read = new List<string>();
                                if (ReadStrings(child, read, false))
                                {
                                    if (stations is null) stations = new List<string>();
                                    stations.AddRange(read);
                                }
                                continue;
                            }
                        case "within":
                            {
                                var read = new List<string>();
                                if (ReadStrings(child, read, false))
                                {
                                    if (within is null) within = new List<string>();
                                    within.AddRange(read);
                                    if (withinNode is null) withinNode = child;
                                }
                                continue;
                            }
                        case "before":
                        case "after":
                            if (TryNumber(child, 0, 1000, out double distance))
                            {
                                if (lower == "before")
                                {
                                    if (before.HasValue) Warn(child, "『Before』を 2 回書きました。後の値を使います。");
                                    before = distance;
                                }
                                else
                                {
                                    if (after.HasValue) Warn(child, "『After』を 2 回書きました。後の値を使います。");
                                    after = distance;
                                }
                                if (beforeAfterNode is null) beforeAfterNode = child;
                            }
                            continue;
                        case "fade":
                            if (TryFade(child, out FadeSpec fade))
                            {
                                if (zone.Fade.HasValue) Warn(child, "『Fade』を 2 回書きました。後の値を使います。");
                                zone.Fade = fade;
                            }
                            continue;
                        case "active":
                            if (TryYesNo(child, out bool active))
                            {
                                if (zone.Active.HasValue) Warn(child, "『Active』を 2 回書きました。後の値を使います。");
                                zone.Active = active;
                            }
                            continue;
                        case "track":
                            if (TryInteger(child, out int track) && track != 0)
                            {
                                Warn(child, "Track は予約です。v1 は自軌道 (Track = 0) だけです。この Zone を使いません。");
                                trackInvalid = true;
                            }
                            continue;
                        case "excludemap":
                            ReadStrings(child, exclude, true);
                            continue;
                    }
                    if (!CompileZoneValue(child, zone.Values)) Reject(child, Context.Zone);
                }

                if (directFrom != null || directTo != null)
                {
                    RangeSpec range = FinishRange(direct, directFrom, directTo);
                    if (range != null) zone.Ranges.Insert(0, range);
                }

                if (within != null && stations is null)
                {
                    Warn(withinNode, "Within は Stations と一緒に書きます (Stations を、書いた Zone の中の駅に絞ります)。Within を飛ばします。");
                    within = null;
                }
                if ((before.HasValue || after.HasValue) && stations is null && zone.Ranges.Count > 0)
                    Warn(beforeAfterNode, "Before と After は Stations の範囲に使います。From と To の範囲には効きません。");

                if (stations != null || within != null || before.HasValue || after.HasValue)
                {
                    zone.Stations = new StationsSpec
                    {
                        Patterns = stations?.ToArray(),
                        Within = within?.ToArray(),
                        Before = before,
                        After = after,
                    };
                }
                zone.ExcludeMap = exclude.ToArray();
                zone.HasRangeStatements = zone.Ranges.Count > 0 || stations != null;

                if (trackInvalid) return;
                if (condition is null && UsesNumberEdge(zone))
                    Info(node, $"Zone『{zone.DisplayName}』は距離程を数で書いています。同じ路線でもマップによって距離程が違うので、Map ブロックの中に書いてください。");
                File.Zones.Add(zone);
            }

            /// <summary>"KTKH_浅草線.txt:地下駅" を、ファイル名と Zone の名前に分けます。: の左が .txt で終わるときだけ分けます。</summary>
            private static void SplitQualifier(string written, out string qualifier, out string name)
            {
                int colon = written.IndexOf(':');
                while (colon > 0)
                {
                    string left = written.Substring(0, colon).Trim();
                    if (left.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        qualifier = left;
                        name = written.Substring(colon + 1).Trim();
                        return;
                    }
                    colon = written.IndexOf(':', colon + 1);
                }
                qualifier = null;
                name = written;
            }

            private static bool UsesNumberEdge(ZoneSpec zone)
            {
                foreach (RangeSpec range in zone.Ranges)
                {
                    foreach (EdgeSpec edge in range.From) if (edge.Kind == EdgeKind.Number) return true;
                    foreach (EdgeSpec edge in range.To) if (edge.Kind == EdgeKind.Number) return true;
                }
                return false;
            }

            private RangeSpec CompileRange(ProfileNode node)
            {
                if (node.BlockArgs.Count > 0) Warn(node, "Range に名前は書けません。名前を無視しました。");
                var range = new RangeSpec { Line = node.Line };
                ProfileNode from = null, to = null;
                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment && (child.Is("From") || child.Is("To")))
                    {
                        bool isFrom = child.Is("From");
                        if (isFrom && from is null) from = child;
                        if (!isFrom && to is null) to = child;
                        if (TryEdge(child, isFrom ? "From" : "To", out EdgeSpec edge)) (isFrom ? range.From : range.To).Add(edge);
                        continue;
                    }
                    Reject(child, Context.Range);
                }
                if (from is null && to is null)
                {
                    Warn(node, "Range に From と To がありません。このブロックを飛ばします。");
                    return null;
                }
                return FinishRange(range, from, to);
            }

            /// <summary>From と To の候補がそろった範囲を返します。片方だけなら警告して null です。</summary>
            private RangeSpec FinishRange(RangeSpec range, ProfileNode from, ProfileNode to)
            {
                if (to is null)
                {
                    Warn(from, "From だけでは範囲になりません。To も書いてください。この範囲を使いません。");
                    return null;
                }
                if (from is null)
                {
                    Warn(to, "To だけでは範囲になりません。From も書いてください。この範囲を使いません。");
                    return null;
                }
                // 候補がどれも誤りだったときは、候補ごとに警告してあります。
                if (range.From.Count == 0 || range.To.Count == 0) return null;
                if (AllMapEnd(range.From) && AllMapEnd(range.To))
                {
                    Warn(from, "両方の端を MapEnd にはできません。マップ全体なら Range = All; と書きます。この範囲を使いません。");
                    return null;
                }
                return range;
            }

            private static bool AllMapEnd(List<EdgeSpec> edges)
            {
                foreach (EdgeSpec edge in edges) if (edge.Kind != EdgeKind.MapEnd) return false;
                return true;
            }

            /// <summary>範囲の端の 1 つの候補を読みます (仕様 6.2)。誤りなら警告して偽を返します (その候補を使いません)。</summary>
            private bool TryEdge(ProfileNode node, string label, out EdgeSpec edge)
            {
                edge = new EdgeSpec { Line = node.Line };
                if (!CheckPlainValues(node)) return false;
                List<ProfileValue> values = node.Values;
                switch (values.Count)
                {
                    case 1:
                        {
                            ProfileValue a = values[0];
                            if (a.Kind == ValueKind.Number)
                            {
                                edge.Kind = EdgeKind.Number;
                                edge.Number = a.A;
                                return true;
                            }
                            if (a.Kind == ValueKind.Range)
                            {
                                Warn(a, "式は書けません。距離程は 1 つの数で書きます。この候補を使いません。");
                                return false;
                            }
                            if (IsStation(a))
                            {
                                edge.Kind = EdgeKind.Station;
                                edge.Station = a.Text.Trim();
                                return true;
                            }
                            if (a.Kind == ValueKind.Identifier && a.IsWord("MapEnd"))
                            {
                                Warn(a, "MapEnd のあとに駅を書きます: MapEnd, \"駅\"。この候補を使いません。");
                                return false;
                            }
                            break;
                        }
                    case 2:
                        {
                            ProfileValue a = values[0], b = values[1];
                            if (a.Kind == ValueKind.Identifier && a.IsWord("MapEnd") && IsStation(b))
                            {
                                edge.Kind = EdgeKind.MapEnd;
                                edge.Station = b.Text.Trim();
                                return true;
                            }
                            if (IsStation(a) && b.Kind == ValueKind.Number)
                            {
                                Warn(node, $"方の駅を書いてください: \"{a.Text.Trim()}\", \"方の駅\", {b.Text}。この候補を使いません。");
                                return false;
                            }
                            if (b.Kind == ValueKind.Range)
                            {
                                Warn(b, "式は書けません。距離程は 1 つの数で書きます。この候補を使いません。");
                                return false;
                            }
                            break;
                        }
                    case 3:
                        {
                            ProfileValue a = values[0], b = values[1], c = values[2];
                            if (IsStation(a) && IsStation(b) && c.Kind == ValueKind.Number)
                            {
                                edge.Kind = EdgeKind.Offset;
                                edge.Station = a.Text.Trim();
                                edge.Toward = b.Text.Trim();
                                edge.Offset = c.A;
                                return true;
                            }
                            if (c.Kind == ValueKind.Range)
                            {
                                Warn(c, "式は書けません。距離は 1 つの数で書きます。この候補を使いません。");
                                return false;
                            }
                            break;
                        }
                    default:
                        Warn(node, $"値の個数が違います ({label} は 1〜3 個)。この候補を使いません。");
                        return false;
                }
                Warn(node, $"{label} の書き方が違います。数、\"駅\"、\"駅\", \"方の駅\", 距離、MapEnd, \"駅\" のどれかで書きます。この候補を使いません。");
                return false;
            }

            private static bool IsStation(ProfileValue value) => value.Kind == ValueKind.String && value.Text.Trim().Length > 0;

            private bool TryFade(ProfileNode node, out FadeSpec fade)
            {
                fade = FadeSpec.Default;
                if (!CheckPlainValues(node)) return false;
                if (node.Values.Count < 1 || node.Values.Count > 2)
                {
                    Warn(node, "値の個数が違います (Fade は 1〜2 個)。この文を飛ばします。");
                    return false;
                }
                ProfileValue length = node.Values[0];
                if (!IsPlainNumber(node, length)) return false;

                FadePosition position = FadePosition.Inside;
                if (node.Values.Count == 2)
                {
                    ProfileValue where = node.Values[1];
                    if (where.IsWord("inside")) position = FadePosition.Inside;
                    else if (where.IsWord("center")) position = FadePosition.Center;
                    else if (where.IsWord("outside")) position = FadePosition.Outside;
                    else
                    {
                        Warn(where, "Fade の位置は inside、center、outside のどれかで書きます。この文を飛ばします。");
                        return false;
                    }
                }
                fade = new FadeSpec(Clamp(length, 0, 500), position);
                return true;
            }

            /// <summary>区間の値 (仕様 6.5 の 12 項目) なら読んで真を返します。値の誤りも、読んだ (警告した) ものとして真です。</summary>
            private bool CompileZoneValue(ProfileNode node, ZoneValues values)
            {
                switch (node.Name.ToLowerInvariant())
                {
                    case "underground":
                        if (TrySwitch(node, out ZoneSwitch underground)) Set(ref values.Underground, underground, node);
                        return true;
                    case "platform":
                        if (TrySwitch(node, out ZoneSwitch platform)) Set(ref values.Platform, platform, node);
                        return true;
                    case "tunnellighting":
                        if (TryTunnelLighting(node, out ZoneTunnelLighting lighting)) Set(ref values.TunnelLighting, lighting, node);
                        return true;
                    case "tunnelambient":
                        SetNumber(ref values.TunnelAmbient, node, 0, 1);
                        return true;
                    case "whitebalance":
                        if (TryWhiteBalance(node, out WhiteBalanceValue balance)) Set(ref values.WhiteBalance, balance, node);
                        return true;
                    case "saturationscale":
                        SetNumber(ref values.SaturationScale, node, 0, 1);
                        return true;
                    case "exposure":
                        SetNumber(ref values.Exposure, node, -1, 1.5);
                        return true;
                    case "flatlight":
                        SetNumber(ref values.FlatLight, node, 0, 1);
                        return true;
                    case "strengthscale":
                        SetNumber(ref values.StrengthScale, node, 0, 1);
                        return true;
                    case "ambientocclusionscale":
                        SetNumber(ref values.AmbientOcclusionScale, node, 0, 1);
                        return true;
                    case "glarescale":
                        SetNumber(ref values.GlareScale, node, 0, 1);
                        return true;
                    case "locallightscale":
                        SetNumber(ref values.LocalLightScale, node, 0, 1);
                        return true;
                    default:
                        return false;
                }
            }

            private void SetNumber(ref ZoneValue<float> slot, ProfileNode node, double min, double max)
            {
                if (TryNumber(node, min, max, out double value)) Set(ref slot, (float)value, node);
            }

            private bool TryTunnelLighting(ProfileNode node, out ZoneTunnelLighting result)
            {
                result = ZoneTunnelLighting.Route;
                if (!CheckPlainValues(node) || !CheckCount(node, 1)) return false;
                ProfileValue value = node.Values[0];
                if (value.IsWord("dark")) result = ZoneTunnelLighting.Dark;
                else if (!value.IsWord("route"))
                {
                    Warn(value, "Zone の TunnelLighting は dark か route で書きます (区間の外は route です)。この文を飛ばします。");
                    return false;
                }
                return true;
            }

            /// <summary>WhiteBalance = K [, Tint] [, Screen か Light]; を読みます。</summary>
            private bool TryWhiteBalance(ProfileNode node, out WhiteBalanceValue result)
            {
                result = new WhiteBalanceValue();
                if (!CheckPlainValues(node)) return false;
                List<ProfileValue> values = node.Values;
                if (values.Count < 1 || values.Count > 3)
                {
                    Warn(node, "値の個数が違います (WhiteBalance は 1〜3 個)。この文を飛ばします。");
                    return false;
                }

                // 形を先に調べてから、数を丸めます (誤った文に丸めの警告を出さないため)。
                int tintIndex = -1, modeIndex = -1;
                bool ok = values[0].Kind == ValueKind.Number;
                for (int i = 1; ok && i < values.Count; i++)
                {
                    ProfileValue value = values[i];
                    if (i == 1 && value.Kind == ValueKind.Number) tintIndex = i;
                    else if (modeIndex < 0 && (value.IsWord("Screen") || value.IsWord("Light"))) modeIndex = i;
                    else ok = false;
                    if (modeIndex >= 0 && i != values.Count - 1) ok = false;
                }
                if (!ok)
                {
                    Warn(node, "WhiteBalance は 色温度 [, Tint] [, Screen か Light] の形で書きます (例: 3200 / 3200, 0, Light)。この文を飛ばします。");
                    return false;
                }

                result.Kelvin = (float)Clamp(values[0], 2000, 20000);
                if (tintIndex >= 0)
                {
                    result.Tint = (float)Clamp(values[tintIndex], -1, 1);
                    result.HasTint = true;
                }
                result.Mode = modeIndex >= 0 && values[modeIndex].IsWord("Light") ? WhiteBalanceMode.Light : WhiteBalanceMode.Screen;
                return true;
            }

            // ---- Structure -------------------------------------------------------

            private void CompileStructure(ProfileNode node, MapCondition condition)
            {
                var spec = new StructureSpec { MapCondition = condition, SourceFile = FilePath, Line = node.Line };
                bool selectionError = false;

                var keys = new List<string>();
                foreach (string arg in node.BlockArgs)
                {
                    string key = arg.Trim();
                    if (key.Length == 0)
                    {
                        Warn(node, "Structure のキーのパターンが空です。");
                        selectionError = true;
                        continue;
                    }
                    keys.Add(key);
                }

                var lists = new List<string>();
                var xFiles = new List<string>();
                var exclude = new List<string>();
                foreach (ProfileNode child in node.Children)
                {
                    if (child.Is("ModelFileName") && child.Kind != NodeKind.Reserved)
                    {
                        Warn(child, "『ModelFileName』は RailSim では読み込むモデルの指定です。既にあるストラクチャーを .x で選ぶには XFile と書きます (この Structure は使いません)。");
                        spec.Invalid = true;
                        continue;
                    }
                    if (child.Kind == NodeKind.Block && child.Is("ChangeMaterial"))
                    {
                        ChangeMaterialSpec change = CompileChangeMaterial(child);
                        if (change != null) spec.Changes.Add(change);
                        continue;
                    }
                    if (child.Kind != NodeKind.Assignment)
                    {
                        Reject(child, Context.Structure);
                        continue;
                    }

                    switch (child.Name.ToLowerInvariant())
                    {
                        case "structurelist":
                            if (!ReadStrings(child, lists, true)) selectionError = true;
                            continue;
                        case "xfile":
                            if (!ReadStrings(child, xFiles, true)) selectionError = true;
                            continue;
                        case "excludemap":
                            if (!ReadStrings(child, exclude, true)) selectionError = true;
                            continue;
                        case "castshadow":
                            if (CheckPlainValues(child) && CheckCount(child, 1))
                            {
                                ProfileValue value = child.Values[0];
                                if (value.IsWord("no")) spec.CastShadowNo = true;
                                else if (value.IsWord("yes"))
                                    Warn(child, "CastShadow = yes は自動のままです。必ず落とすなら AlwaysCastShadow = All; と書きます。この文を飛ばします。");
                                else
                                    Warn(value, "『CastShadow』は yes か no で書きます (書けるのは no だけです)。この文を飛ばします。");
                            }
                            continue;
                        case "hardcutout":
                            if (TryHardCutout(child, out HardCutoutMode mode))
                            {
                                if (spec.HardCutout.HasValue) Warn(child, "『HardCutout』を 2 回書きました。後の値を使います。");
                                spec.HardCutout = mode;
                            }
                            continue;
                        case "restorematerial":
                            {
                                MaterialSelector selector = ReadSelector(child);
                                if (selector != null)
                                {
                                    if (spec.Restore is null) spec.Restore = new MaterialSelector();
                                    spec.Restore.AddFrom(selector);
                                }
                                continue;
                            }
                        case "changealpha":
                            {
                                ChangeAlphaSpec alpha = ReadChangeAlpha(child);
                                if (alpha != null) spec.Alphas.Add(alpha);
                                continue;
                            }
                    }

                    if (MaterialKeywords.TryGetValue(child.Name, out MaterialKeyword keyword))
                    {
                        MaterialSelector selector = ReadSelector(child);
                        if (selector != null) spec.Ops.Add(new MaterialOp(keyword, selector, child.Line));
                        continue;
                    }
                    Reject(child, Context.Structure);
                }

                spec.KeyPatterns = keys.ToArray();
                spec.StructureList = lists.ToArray();
                spec.XFile = xFiles.ToArray();
                spec.ExcludeMap = exclude.ToArray();

                if (selectionError)
                {
                    spec.Invalid = true;
                    Warn(node, "選ぶ条件に誤りがあるので、この Structure を使いません。");
                }
                else if (!spec.Invalid && spec.SelectsAll)
                {
                    Info(node, "選ぶ条件 (キー、StructureList、XFile) を 1 つも書いていないので、この Structure はすべてのキーに当たります。");
                }
                File.Structures.Add(spec);
            }

            private bool TryHardCutout(ProfileNode node, out HardCutoutMode result)
            {
                result = HardCutoutMode.Auto;
                if (!CheckPlainValues(node) || !CheckCount(node, 1)) return false;
                ProfileValue value = node.Values[0];
                if (value.IsWord("yes")) result = HardCutoutMode.Yes;
                else if (value.IsWord("no")) result = HardCutoutMode.No;
                else if (!value.IsWord("auto"))
                {
                    Warn(value, "『HardCutout』は yes、no、auto のどれかで書きます。この文を飛ばします。");
                    return false;
                }
                return true;
            }

            /// <summary>材質の並び (仕様 7.2: 番号、9-11、All、"テクスチャ名") を読みます。誤りがあれば警告して null を返します。</summary>
            private MaterialSelector ReadSelector(ProfileNode node) => ReadSelector(node, node.Values.Count);

            /// <summary>先頭から count 個の値を材質の並びとして読みます (ChangeAlpha の最後の値はアルファです)。</summary>
            private MaterialSelector ReadSelector(ProfileNode node, int count)
            {
                if (!CheckPlainValues(node)) return null;
                if (count <= 0)
                {
                    Warn(node, $"『{node.Name}』に材質がありません。番号、9-11、All、\"テクスチャ名\" で選びます。この文を飛ばします。");
                    return null;
                }

                var selector = new MaterialSelector();
                for (int i = 0; i < count; i++)
                {
                    ProfileValue value = node.Values[i];
                    switch (value.Kind)
                    {
                        case ValueKind.Number:
                            if (!IsMaterialIndex(value, value.A)) return null;
                            selector.Indices.Add((int)value.A);
                            break;
                        case ValueKind.Range:
                            if (!IsMaterialIndex(value, value.A) || !IsMaterialIndex(value, value.B)) return null;
                            if (value.A > value.B)
                            {
                                Warn(value, $"材質番号の範囲は小さい番号から書きます ({value.Text})。この文を飛ばします。");
                                return null;
                            }
                            selector.Ranges.Add(new IntRange((int)value.A, (int)value.B));
                            break;
                        case ValueKind.String:
                            {
                                string pattern = value.Text.Trim();
                                if (pattern.Length == 0)
                                {
                                    Warn(value, "テクスチャの名前が空です。この文を飛ばします。");
                                    return null;
                                }
                                selector.TexturePatterns.Add(pattern);
                                break;
                            }
                        default:
                            if (value.IsWord("All"))
                            {
                                selector.All = true;
                                break;
                            }
                            Warn(value, $"材質は 番号、9-11、All、\"テクスチャ名\" で選びます (「{value.Text}」は使えません)。この文を飛ばします。");
                            return null;
                    }
                }
                return selector;
            }

            private bool IsMaterialIndex(ProfileValue value, double index)
            {
                if (!value.IsIntegerText)
                {
                    Warn(value, "整数を書く欄です。この文を飛ばします。");
                    return false;
                }
                if (index < 0 || index > int.MaxValue)
                {
                    Warn(value, $"材質番号は 0 以上の整数で書きます ({value.Text})。この文を飛ばします。");
                    return false;
                }
                return true;
            }

            /// <summary>
            /// ChangeAlpha = 材質の並び, 値; を読みます (仕様 7.5.1)。値は 0〜1 の数か、DayAlpha・NightAlpha (RailSim と同じ) か、
            /// DarkAlpha・TunnelAlpha (BveShadow 独自) です。RailSim は材質番号を 1 つしか書けませんが、ここでは 7.2 の並びを書けます。
            /// </summary>
            private ChangeAlphaSpec ReadChangeAlpha(ProfileNode node)
            {
                if (!CheckPlainValues(node)) return null;
                if (node.Values.Count < 2)
                {
                    Warn(node, "ChangeAlpha は 材質, 値 の形で書きます (ChangeAlpha = 3, NightAlpha;)。この文を飛ばします。");
                    return null;
                }

                ProfileValue last = node.Values[node.Values.Count - 1];
                var alpha = new ChangeAlphaSpec { Line = node.Line };
                if (last.Kind == ValueKind.Number)
                {
                    alpha.Kind = AlphaKind.Constant;
                    alpha.Value = (float)Clamp(last, 0, 1);
                }
                else if (last.Kind == ValueKind.Range)
                {
                    Warn(last, "式は書けません。ChangeAlpha の値は 0〜1 の数か DayAlpha、NightAlpha、DarkAlpha、TunnelAlpha で書きます。この文を飛ばします。");
                    return null;
                }
                else if (last.Kind == ValueKind.Identifier && ContainsWord(AlphaWords, last.Text))
                {
                    switch (Canonical(AlphaWords, last.Text))
                    {
                        case "DayAlpha": alpha.Kind = AlphaKind.DayAlpha; break;
                        case "NightAlpha": alpha.Kind = AlphaKind.NightAlpha; break;
                        case "DarkAlpha": alpha.Kind = AlphaKind.DarkAlpha; break;
                        default: alpha.Kind = AlphaKind.TunnelAlpha; break;
                    }
                }
                else
                {
                    Warn(last, $"ChangeAlpha の値は 0〜1 の数か DayAlpha、NightAlpha、DarkAlpha、TunnelAlpha で書きます (「{last.Text}」は使えません)。この文を飛ばします。");
                    return null;
                }

                alpha.Target = ReadSelector(node, node.Values.Count - 1);
                return alpha.Target is null ? null : alpha;
            }

            private ChangeMaterialSpec CompileChangeMaterial(ProfileNode node)
            {
                if (node.BlockArgs.Count > 0) Warn(node, "ChangeMaterial に名前は書けません。名前を無視しました。");
                var change = new ChangeMaterialSpec { Line = node.Line };

                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "materialid":
                                {
                                    MaterialSelector selector = ReadSelector(child);
                                    if (selector != null)
                                    {
                                        if (change.Target != null) Warn(child, "『MaterialID』を 2 回書きました。後の値を使います。");
                                        change.Target = selector;
                                    }
                                    continue;
                                }
                            case "diffuse":
                                SetColor(ref change.Diffuse, child, 4);
                                continue;
                            case "ambient":
                                SetColor(ref change.Ambient, child, 3);
                                continue;
                            case "specular":
                                SetColor(ref change.Specular, child, 3);
                                continue;
                            case "emissive":
                                SetColor(ref change.Emissive, child, 3);
                                continue;
                            case "power":
                                if (TryNumber(child, 0, 1000, out double power))
                                {
                                    if (change.Power.HasValue) Warn(child, "『Power』を 2 回書きました。後の値を使います。");
                                    change.Power = (float)power;
                                }
                                continue;
                        }
                    }
                    Reject(child, Context.ChangeMaterial);
                }

                if (change.Target is null)
                {
                    Warn(node, "ChangeMaterial には MaterialID が要ります。この ChangeMaterial を飛ばします。");
                    return null;
                }
                if (change.Diffuse is null && change.Ambient is null && change.Specular is null && change.Emissive is null && !change.Power.HasValue)
                {
                    Warn(node, "ChangeMaterial に書き換える欄 (Diffuse、Ambient、Specular、Emissive、Power) がありません。この ChangeMaterial を飛ばします。");
                    return null;
                }
                if (change.Diffuse != null && change.Diffuse[3] < 1)
                    Warn(node, "Diffuse のアルファを 1 より小さくしても、描く回 (1 回目か 2 回目か) は変わりません。");
                return change;
            }

            /// <summary>色 (0〜1 の数を count 個) を読みます。</summary>
            private void SetColor(ref float[] slot, ProfileNode node, int count)
            {
                if (!CheckPlainValues(node) || !CheckCount(node, count)) return;
                foreach (ProfileValue value in node.Values)
                    if (!IsPlainNumber(node, value)) return;

                var color = new float[count];
                for (int i = 0; i < count; i++) color[i] = (float)Clamp(node.Values[i], 0, 1);
                if (slot != null) Warn(node, $"『{node.Name}』を 2 回書きました。後の値を使います。");
                slot = color;
            }
        }
    }
}
