using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// 構文の木から車両の指定 (VehicleProfileFile) を作ります (車両の仕様 4 章・5 章)。字句と構文の段は路線の指定と同じ部品を使い、
    /// 構文は車両の読み方 (ProfileSyntax.Vehicle) で読みます。
    /// 置き場所の誤り、知らない文、値の誤りは、その文だけ警告して飛ばし、残りは使います。範囲の外の値は端に丸めて警告します。
    /// 致命的なエラーにするのは、字句・構文の誤り、ファイルの頭 (PluginHeader・BveShadowVersion・PluginType) と、プリセットと配布のファイルの Target の抜けです。
    /// 車両の場所に置いた路線の指定 (PluginType = Route) は、情報を出して使いません (車両の仕様 3.5)。
    /// 既定値はここでは決めず、VehicleLightPlan が層を重ねたあとで決めます。読み込み時にだけ使います。
    /// PluginHeader の読み方は ProfileCompiler を写さず、同じ文言で小さく持ちます (路線の段と別に直せるように)。
    /// </summary>
    public static class VehicleProfileCompiler
    {
        /// <summary>本体の知っている車両の指定の版です (路線の指定の版とは別に数えます)。</summary>
        public const double KnownVersion = 1.00;

        /// <summary>
        /// ファイルのバイト列を読んで (文字コードの判定 → 字句 → 構文 → 意味) 車両の指定を作ります。
        /// 致命的なエラーがあれば、ProfileDiagnostics に書いて null を返します。路線の指定だったときも、情報を書いて null を返します。
        /// BveShadow.user.txt (V4) は路線の段も読むので、Vehicle ブロックの外の知らせ (字句の警告など) は路線の段に任せ、ここでは書きません。
        /// 致命的なエラーだけは、どちらの段でも書きます。
        /// </summary>
        public static VehicleProfileFile Load(byte[] bytes, string path, VehicleLayer layer, ProfileDiagnostics diag)
        {
            if (diag is null) diag = new ProfileDiagnostics();
            ProfileDiagnostics work = layer == VehicleLayer.V4User ? new ProfileDiagnostics() : diag;
            int fatalBefore = work.Count(ProfileSeverity.Fatal, path);

            string text = ProfileText.Decode(bytes, path, out string encodingName, work);
            List<ProfileToken> tokens = ProfileLexer.Tokenize(text, path, work);
            ProfileNode root = null;
            VehicleProfileFile file = null;
            if (work.Count(ProfileSeverity.Fatal, path) == fatalBefore)
            {
                root = ProfileParser.Parse(tokens, path, work, ProfileSyntax.Vehicle);
                if (root != null && work.Count(ProfileSeverity.Fatal, path) == fatalBefore)
                {
                    file = Compile(root, layer, path, work);
                    if (file != null) file.EncodingName = encodingName;
                }
            }

            if (layer == VehicleLayer.V4User) CopyUserMessages(work, diag, root, path);
            return file;
        }

        /// <summary>構文の木から車両の指定を作ります。致命的なエラーがあるか、路線の指定だったときは null を返します。</summary>
        public static VehicleProfileFile Compile(ProfileNode root, VehicleLayer layer, string path, ProfileDiagnostics diag)
        {
            if (root is null) return null;
            return new Compilation(root, layer, path, diag).Run();
        }

        /// <summary>層の短い名前です (V0〜V4)。</summary>
        public static string LayerName(VehicleLayer layer)
        {
            switch (layer)
            {
                case VehicleLayer.V0Preset: return "V0";
                case VehicleLayer.V1Parent: return "V1 (1 つ上)";
                case VehicleLayer.V1Author: return "V1";
                case VehicleLayer.V2Distribution: return "V2";
                default: return "V4";
            }
        }

        /// <summary>置き場所の名前です (知らせに使います)。</summary>
        public static string PlaceName(VehicleLayer layer)
        {
            switch (layer)
            {
                case VehicleLayer.V0Preset: return VehicleCatalog.DistributionFolderName + "\\" + VehicleCatalog.PresetFolderName;
                case VehicleLayer.V1Parent: return "車両ファイルのフォルダーの 1 つ上";
                case VehicleLayer.V1Author: return "車両ファイルのフォルダー";
                case VehicleLayer.V2Distribution: return VehicleCatalog.DistributionFolderName;
                default: return ProfileCatalog.UserFileName;
            }
        }

        /// <summary>ATS キーの名前です (BVE の並び: S, A1, A2, B1, B2, C1, C2, D, E, F, G, H, I, J, K, L)。</summary>
        public static readonly string[] AtsKeyNames = { "S", "A1", "A2", "B1", "B2", "C1", "C2", "D", "E", "F", "G", "H", "I", "J", "K", "L" };

        /// <summary>パネルの番号 (atsN の N) の上限です。</summary>
        public const int MaxPanelIndex = 1023;

        /// <summary>
        /// BveShadow.user.txt の知らせのうち、Vehicle ブロックの中の行についてのものと、致命的なエラーだけを写します。
        /// ほかは路線の段が同じファイルを読んで書くので、2 回書かないためです。
        /// </summary>
        private static void CopyUserMessages(ProfileDiagnostics work, ProfileDiagnostics diag, ProfileNode root, string path)
        {
            var ranges = new List<KeyValuePair<int, int>>();
            if (root != null)
                foreach (ProfileNode child in root.Children)
                    if (child.Kind == NodeKind.Block && child.Is("Vehicle")) ranges.Add(new KeyValuePair<int, int>(child.Line, LastLine(child)));

            foreach (ProfileMessage message in work.Messages)
            {
                bool keep = message.Severity == ProfileSeverity.Fatal;
                if (!keep && string.Equals(message.File, path, StringComparison.OrdinalIgnoreCase))
                    foreach (KeyValuePair<int, int> range in ranges)
                        if (message.Line >= range.Key && message.Line <= range.Value)
                        {
                            keep = true;
                            break;
                        }
                if (!keep && !string.Equals(message.File, path, StringComparison.OrdinalIgnoreCase)) keep = true;
                if (keep) diag.AddRange(new[] { message });
            }
        }

        /// <summary>節とその中の文・値のうち、いちばん後ろの行です (閉じ括弧の行は分からないので含みません)。</summary>
        private static int LastLine(ProfileNode node)
        {
            int last = node.Line;
            foreach (ProfileValue value in node.Values) last = Math.Max(last, value.Line);
            foreach (ProfileNode child in node.Children) last = Math.Max(last, LastLine(child));
            return last;
        }

        /// <summary>文を書けるブロックの種類です。</summary>
        private enum Context
        {
            Top,
            Header,
            Target,
            Scope,
            Car,
            TrainInfo,
            Lamp,
            Beam,
            State,
            Switch,
            HidePanel,
            RailSimHeadlight,
        }

        /// <summary>ブロックの種類ごとの、代入の形で書ける語です。並びは Context と同じです。</summary>
        private static readonly string[][] AssignWords =
        {
            new string[0],
            new[] { "BveShadowVersion", "PluginType", "PluginName", "PluginAuthor", "Description" },
            new[] { "Vehicle", "ExcludeVehicle", "Panel", "AtsPlugin", "AtsModule", "AtsModuleHash", "VehicleTitle", "Scenario" },
            new string[0],
            new[] { "EyeToFront", "EyeOffset", "FrontLimit", "Length", "Width", "Height" },
            new[] { "FrontLimit", "TailLimit", "MaxVelocity", "MaxAcceleration", "MaxDeceleration", "TiltSpeed", "DoorClosingTime" },
            new[]
            {
                "Type", "Position", "SourceCoord", "Direction", "Mirror", "Shadow", "Active", "End", "Color",
                "Intensity", "Range", "HalfDistance", "Angle", "OuterAngle", "Beams", "Lit",
            },
            new[] { "Angle", "OuterAngle", "Range", "HalfDistance", "Pitch", "AimAt", "Intensity" },
            new[] { "Subject", "On", "Off", "Low", "High", "Default", "Initial", "PowerKey", "BeamKey", "KeyWhen", "ConfirmFirst", "Active" },
            new[] { "Entry", "Subject", "AtsKey", "KeyWhen", "Initial", "GroupCommon", "Active" },
            new[] { "Element", "Line", "Subject", "Image", "Panel", "Kind", "Coverage", "Replaces", "Active" },
            new[] { "AttachObject", "SourceCoord", "Direction", "MaxDistance" },
        };

        private static readonly string[] ScopedBlocks =
            { "Vehicle", "Car", "TrainInfo", "Lamp", "HighBeam", "LowBeam", "HeadlightState", "DefineSwitch", "HidePanel", "Headlight" };

        /// <summary>ブロックの種類ごとの、ブロックの形で書ける語です。並びは Context と同じです。</summary>
        private static readonly string[][] BlockWords =
        {
            new[] { "PluginHeader", "Target", "Vehicle", "Car", "TrainInfo", "Lamp", "HighBeam", "LowBeam", "HeadlightState", "DefineSwitch", "HidePanel", "Headlight" },
            new string[0],
            new string[0],
            ScopedBlocks,
            new string[0],
            new string[0],
            new string[0],
            new string[0],
            new string[0],
            new string[0],
            new string[0],
            new[] { "LensFlare" },
        };

        /// <summary>知らせに使うブロックの名前です。並びは Context と同じです。</summary>
        private static readonly string[] PlaceNames =
            { "ファイルの頭", "PluginHeader", "Target", "Vehicle ブロック", "Car", "TrainInfo", "Lamp", "HighBeam・LowBeam", "HeadlightState", "DefineSwitch", "HidePanel", "Headlight (RailSim)" };

        /// <summary>「『X』は…には書けません」の … に入れる形です。並びは Context と同じです。</summary>
        private static readonly string[] InsideNames =
        {
            "ファイルの頭", " PluginHeader の中", " Target の中", " Vehicle ブロックの中", " Car の中", " TrainInfo の中", " Lamp の中",
            " HighBeam・LowBeam の中", " HeadlightState の中", " DefineSwitch の中", " HidePanel の中", " Headlight の中",
        };

        /// <summary>路線の指定の語です。車両のファイルに書いたら、路線の指定に書くよう知らせます。</summary>
        private static readonly string[] RouteWords =
            { "Zone", "Structure", "Map", "Range", "ChangeMaterial", "NightThreshold", "RouteTitle", "ExcludeMap", "StructureList", "XFile" };

        /// <summary>RailSim の車両のモデルの語です。BveShadow の車両の指定では使いません。</summary>
        private static readonly string[] RailSimModelWords =
        {
            "PrimaryAssembly", "Axle", "Body", "Object3D", "FrontCabin", "TailCabin", "Particle", "DefineAnimation",
            "ModelFileName", "ChangeTexture", "ChangeModel", "ChangeAlpha", "EnvMap", "BumpMap", "Sound3D", "FrontCamera", "TailCamera",
        };

        /// <summary>TrainInfo のうち、受け付けるだけで使わない欄です。</summary>
        private static readonly string[] TrainInfoIgnored = { "TailLimit", "MaxVelocity", "MaxAcceleration", "MaxDeceleration", "TiltSpeed", "DoorClosingTime" };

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
                case "vehicle": return "Vehicle \"パターン\"{ … }";
                case "lamp": return "Lamp \"名前\"{ … }";
                case "defineswitch": return "DefineSwitch \"名前\"{ … }";
                case "hidepanel": return "HidePanel \"名前\"{ … }";
                default: return word + "{ … }";
            }
        }

        /// <summary>条件を書く欄の種類です。書ける条件の形が違います。</summary>
        private enum ConditionUse
        {
            /// <summary>Lamp の Lit です。Headlight・Low・High を書けます。</summary>
            Lit,

            /// <summary>HeadlightState の On・Off・Low・High です。数だけの条件 (Subject の値) を書けます。</summary>
            State,

            /// <summary>KeyWhen と、DefineSwitch の条件つきの Entry です。</summary>
            Other,
        }

        private sealed class Compilation
        {
            private readonly ProfileNode Root;
            private readonly VehicleLayer Layer;
            private readonly string FilePath;
            private readonly ProfileDiagnostics Diag;
            private VehicleProfileFile File;

            /// <summary>本体より新しい版のファイルです。知らない指定は警告ではなく情報にします。</summary>
            private bool NewerVersion;

            /// <summary>Vehicle ブロックごとの番号です。同じブロックに 1 つずつのブロック (Car など) を 2 回書いたかを調べるのに使います。</summary>
            private readonly Dictionary<VehicleCondition, int> ScopeIds = new Dictionary<VehicleCondition, int>();

            /// <summary>「種類|ブロックの番号|名前」ごとの、最初に書いた行です。</summary>
            private readonly Dictionary<string, int> FirstLines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            public Compilation(ProfileNode root, VehicleLayer layer, string path, ProfileDiagnostics diag)
            {
                Root = root;
                Layer = layer;
                FilePath = path;
                Diag = diag;
            }

            /// <summary>この層の PluginType です。V4 は User、ほかは Vehicle です。</summary>
            private string ExpectedType => Layer == VehicleLayer.V4User ? "User" : "Vehicle";

            /// <summary>Target が必須で、無ければ致命的なエラーにする層かどうかです (プリセットと配布)。</summary>
            private bool TargetRequiredFatal => Layer == VehicleLayer.V0Preset || Layer == VehicleLayer.V2Distribution;

            public VehicleProfileFile Run()
            {
                File = new VehicleProfileFile { Path = FilePath, FileName = SafeFileName(FilePath), Layer = Layer };
                List<ProfileNode> children = Root.Children;

                if (children.Count == 0 || children[0].Kind != NodeKind.Block || !children[0].Is("PluginHeader"))
                {
                    if (children.Count > 0) Fatal(children[0], "PluginHeader がありません。");
                    else Diag?.Fatal(FilePath, 1, 1, "PluginHeader がありません。");
                    return null;
                }

                // 車両の場所に置いた路線の指定は、致命的なエラーにせず、使わないことだけを知らせます (車両の仕様 3.5)。
                if (Layer != VehicleLayer.V4User)
                {
                    ProfileNode routeType = TypeStatement(children[0], "Route");
                    if (routeType != null)
                    {
                        Info(routeType, "路線の指定 (PluginType = Route) なので、車両の指定としては読みません。");
                        return null;
                    }
                }
                if (!CompileHeader(children[0])) return null;

                if (Layer == VehicleLayer.V4User)
                {
                    // BveShadow.user.txt では、ファイルの頭の Vehicle ブロックの中だけを読みます。ほかは路線の段の文です。
                    foreach (ProfileNode child in children)
                        if (child.Kind == NodeKind.Block && child.Is("Vehicle")) CompileScope(child, null);
                    return File;
                }

                bool hasTarget = false;
                foreach (ProfileNode child in children) if (child.Kind == NodeKind.Block && child.Is("Target")) hasTarget = true;
                if (!hasTarget)
                {
                    if (TargetRequiredFatal)
                    {
                        Fatal(children[0], $"Target がありません ({PlaceName(Layer)} のファイルには必須です)。");
                        return null;
                    }
                    if (Layer == VehicleLayer.V1Parent)
                    {
                        Warn(children[0], "Target がありません。車両ファイルのフォルダーの 1 つ上に置いたファイルには Target が必須です。このファイルを使いません。");
                        return null;
                    }
                }

                for (int i = 1; i < children.Count; i++) CompileTop(children[i]);

                if (File.Target != null && File.Target.IsEmpty)
                {
                    if (TargetRequiredFatal)
                    {
                        Diag?.Fatal(FilePath, File.Target.Line, 1, $"Target に使える欄がありません ({PlaceName(Layer)} のファイルには必須です)。");
                        return null;
                    }
                    if (Layer == VehicleLayer.V1Parent)
                    {
                        Diag?.Warning(FilePath, File.Target.Line, 1, "Target に使える欄がありません。車両ファイルのフォルダーの 1 つ上に置いたファイルには Target が必須です。このファイルを使いません。");
                        return null;
                    }
                    Diag?.Warning(FilePath, File.Target.Line, 1, "Target に使える欄がありません。このフォルダーのすべての車両に当たります。");
                    File.Target = null;
                }
                return File;
            }

            /// <summary>PluginHeader の中の「PluginType = その型;」の文です。無ければ null です。</summary>
            private static ProfileNode TypeStatement(ProfileNode header, string type)
            {
                foreach (ProfileNode child in header.Children)
                    if (child.Kind == NodeKind.Assignment && child.Is("PluginType") && child.Values.Count == 1 && child.Values[0].IsWord(type)) return child;
                return null;
            }

            private static string SafeFileName(string path) => AtsModuleInfo.SafeFileName(path);

            // ---- 知らせ -------------------------------------------------------

            private void Fatal(ProfileNode node, string text) => Diag?.Fatal(FilePath, node.Line, node.Column, text);
            private void Warn(ProfileNode node, string text) => Diag?.Warning(FilePath, node.Line, node.Column, text);
            private void Warn(ProfileValue value, string text) => Diag?.Warning(FilePath, value.Line, value.Column, text);
            private void Info(ProfileNode node, string text) => Diag?.Info(FilePath, node.Line, node.Column, text);
            private void Info(ProfileValue value, string text) => Diag?.Info(FilePath, value.Line, value.Column, text);

            private static string Fmt(double value) => ProfileText.FormatNumber(value);

            private static string Skipped(ProfileNode node) => node.Kind == NodeKind.Block ? "このブロックを飛ばします。" : "この文を飛ばします。";

            /// <summary>
            /// 受け付けなかった文を知らせます。予約語、形の違い、路線の語、RailSim の語、ini のキー (対応する語付き)、置き場所の誤り、
            /// 知らない語 (もしかして付き) の順に調べます。
            /// </summary>
            private void Reject(ProfileNode node, Context context)
            {
                string name = node.Name;
                if (node.Kind == NodeKind.Reserved)
                {
                    Warn(node, ReservedMessage(name));
                    return;
                }

                string skipped = Skipped(node);
                // 代入の形の ini のキーは、どのブロックの欄の名前でもなければ、ブロックの語と同じ名前 (Headlight = auto;) でも ini のキーとして知らせます。
                // 欄の名前でもある語 (Intensity など) は、書ける場所の知らせを先にします。
                bool iniKey = IniKeyCatalog.TryGet(name, out IniKeyInfo info);
                if (iniKey && node.Kind == NodeKind.Assignment && !IsAssignWord(name))
                {
                    Warn(node, IniMessage(info, skipped));
                    return;
                }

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

                if (ContainsWord(RouteWords, name))
                {
                    Warn(node, $"『{name}』は路線の指定 (BveShadow.txt) の語です。車両の指定には書けません。{skipped}");
                    return;
                }
                if (ContainsWord(RailSimModelWords, name))
                {
                    Warn(node, $"『{name}』は RailSim のモデルの語です。BveShadow の車両の指定では使いません (自列車の形は BVE が描きます)。{skipped}");
                    return;
                }

                string places = PlacesFor(name);
                if (places != null)
                {
                    Warn(node, $"『{name}』は{InsideNames[(int)context]}には書けません ({places} に書きます)。{skipped}");
                    return;
                }
                if (iniKey)
                {
                    Warn(node, IniMessage(info, skipped));
                    return;
                }

                string suggestion = Suggest(name, context);
                string text = suggestion is null ? $"不明な指定「{name}」を飛ばしました。" : $"不明な指定「{name}」を飛ばしました (もしかして {suggestion})。";
                if (NewerVersion) Info(node, text);
                else Warn(node, text);
            }

            /// <summary>
            /// ini のキーを書いたときの知らせです。車両の指定に対応する語があれば、それを知らせて「この文を飛ばします。」を添えます (車両の仕様 11.3)。
            /// 無ければ路線の指定と同じ区分の文言から、路線の作者向けの添え書きを外したものです。表と文言は IniKeyCatalog (IniKeyInfo.VehicleMessage) が持ちます。
            /// </summary>
            private static string IniMessage(IniKeyInfo info, string skipped)
                => info.VehicleHint != null ? info.VehicleMessage + skipped : info.VehicleMessage;

            /// <summary>どれかのブロックの代入の形の欄の名前かどうかです。</summary>
            private static bool IsAssignWord(string name)
            {
                foreach (string[] words in AssignWords) if (ContainsWord(words, name)) return true;
                return false;
            }

            private static string ReservedMessage(string word)
            {
                switch (word)
                {
                    case "SetSwitch":
                        return "v1 では SetSwitch は使えません。この文を飛ばします。";
                    case "Case":
                    case "Default":
                        return $"『{word}』は ApplySwitch の中にだけ書けます。v1 では条件は使えません。";
                    case "DefineSwitch":
                        return "DefineSwitch は DefineSwitch \"名前\"{ Entry = \"…\"; } の形で書きます。";
                    default:
                        return $"v1 では {word} は使えません。この {word} の中身は当てません。"
                            + "BVE の自列車では、前の端の灯は End = Front (既定)、後ろの端の灯は Type = Tail と書きます。If の外に出してください。";
                }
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

            /// <summary>同じブロックに 1 つずつのブロック (Car など) や同じ名前を 2 回書いたら知らせます。最初の行を覚えます。</summary>
            private void NoteRepeat(string kind, string name, VehicleCondition condition, ProfileNode node, string display)
            {
                if (condition != null && !ScopeIds.ContainsKey(condition)) ScopeIds[condition] = ScopeIds.Count + 1;
                int scope = condition is null ? 0 : ScopeIds[condition];
                string key = kind + "|" + scope + "|" + (name ?? string.Empty);
                if (FirstLines.TryGetValue(key, out int first))
                    Info(node, $"{display}を 2 回書きました ({first} 行目)。後のブロックの値で書き換えます。");
                else
                    FirstLines[key] = node.Line;
            }

            // ---- 値の読み方 ----------------------------------------------------

            /// <summary>組 ( … ) の中の値、単位の付いた数、色を探します。あれば警告して偽を返します (その文を飛ばします)。</summary>
            private bool CheckPlainValues(ProfileNode node)
            {
                foreach (ProfileValue value in node.Values)
                {
                    if (value.Group > 0)
                    {
                        Warn(value, $"『{node.Name}』に組 ( … ) は書けません (括弧を外して書きます)。この文を飛ばします。");
                        return false;
                    }
                    if (value.Suffix != null)
                    {
                        Warn(value, $"単位は書きません ({value.Text}{value.Suffix} → {value.Text})。この文を飛ばします。");
                        return false;
                    }
                    if (value.Kind == ValueKind.Color)
                    {
                        Warn(value, $"『{node.Name}』には色を書けません。この文を飛ばします。");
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

            /// <summary>範囲 (「,」が抜けた数の並び) なら警告して偽を返します。</summary>
            private bool CheckNotRange(ProfileNode node, ProfileValue value)
            {
                if (value.Kind == ValueKind.Number) return true;
                if (value.Kind == ValueKind.Range) Warn(value, $"範囲 ({value.Text}) は書けません。『,』が抜けていませんか。この文を飛ばします。");
                else Warn(value, $"『{node.Name}』は数で書きます。この文を飛ばします。");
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
                if (!CheckNotRange(node, value)) return false;
                result = Clamp(value, min, max);
                return true;
            }

            /// <summary>1 つの数か auto を読みます。auto なら NaN を返します。</summary>
            private bool TryNumberOrAuto(ProfileNode node, double min, double max, out double result)
            {
                result = double.NaN;
                if (node.Values.Count == 1 && node.Values[0].IsWord("auto")) return true;
                if (node.Values.Count == 1 && node.Values[0].Kind == ValueKind.Identifier)
                {
                    Warn(node.Values[0], $"『{node.Name}』は数か auto で書きます。この文を飛ばします。");
                    return false;
                }
                return TryNumber(node, min, max, out result);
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

            /// <summary>決まった語のどれか 1 つを読みます。words の並びの番号を返します。</summary>
            private bool TryWord(ProfileNode node, string[] words, out int index)
            {
                index = -1;
                if (!CheckPlainValues(node) || !CheckCount(node, 1)) return false;
                ProfileValue value = node.Values[0];
                for (int i = 0; i < words.Length; i++)
                    if (value.IsWord(words[i]))
                    {
                        index = i;
                        return true;
                    }
                Warn(value, $"『{node.Name}』は {string.Join("、", words)} のどれかで書きます。この文を飛ばします。");
                return false;
            }

            /// <summary>"…" で囲んだ値を 1 つ読みます。</summary>
            private string ReadOneString(ProfileNode node)
            {
                if (node.Values.Count == 1 && node.Values[0].Kind == ValueKind.String && node.Values[0].Group == 0) return node.Values[0].Text;
                Warn(node, $"『{node.Name}』には \"…\" で囲んだ名前を 1 つ書きます。この文を飛ばします。");
                return null;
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
                    if (value.Kind != ValueKind.String || value.Group > 0 || value.Text.Trim().Length == 0)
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
                        $"パターン「{pattern}」に『..』があります。パターンはパスの末尾と比べるので、『..』の部分はどのパスにも当たりません。");
            }

            /// <summary>
            /// x, y, z の 3 つの数を読みます (<c>1.05, 3.23, -0.62</c> か組 <c>(1.05, 3.23, -0.62)</c>)。
            /// 「,」が抜けて範囲になった値には「『,』が抜けていませんか」と知らせます。
            /// </summary>
            private bool TryVector(ProfileNode node, out Vector3 result)
            {
                result = Vector3.Zero;
                int group = node.Values.Count > 0 ? node.Values[0].Group : 0;
                foreach (ProfileValue value in node.Values)
                {
                    if (value.Group != group)
                    {
                        Warn(value, $"『{node.Name}』の組は 1 つだけ書きます ((x, y, z) か x, y, z)。この文を飛ばします。");
                        return false;
                    }
                    if (value.Suffix != null)
                    {
                        Warn(value, $"単位は書きません ({value.Text}{value.Suffix} → {value.Text})。この文を飛ばします。");
                        return false;
                    }
                    if (!CheckNotRange(node, value)) return false;
                }
                if (node.Values.Count != 3)
                {
                    Warn(node, $"値の個数が違います ({node.Name} は x, y, z の 3 個)。この文を飛ばします。");
                    return false;
                }
                result = new Vector3((float)node.Values[0].A, (float)node.Values[1].A, (float)node.Values[2].A);
                return true;
            }

            /// <summary>整数か整数の範囲 (<c>1-3</c>、負の数も可) の並びを読みます。</summary>
            private bool TryIntRanges(ProfileNode node, int start, List<IntRange> list, int min, int max)
            {
                var read = new List<IntRange>();
                for (int i = start; i < node.Values.Count; i++)
                {
                    ProfileValue value = node.Values[i];
                    if (value.Group > 0 || value.Suffix != null || (value.Kind != ValueKind.Number && value.Kind != ValueKind.Range))
                    {
                        Warn(value, $"『{node.Name}』には整数か範囲 (1-3) を並べます。この文を飛ばします。");
                        return false;
                    }
                    if (!value.IsIntegerText)
                    {
                        Warn(value, $"『{node.Name}』には整数を書きます ({value.Text})。この文を飛ばします。");
                        return false;
                    }
                    double a = value.A, b = value.Kind == ValueKind.Range ? value.B : value.A;
                    if (a < min || a > max || b < min || b > max)
                    {
                        Warn(value, $"{value.Text} は範囲 ({min}〜{max}) の外です。この文を飛ばします。");
                        return false;
                    }
                    read.Add(new IntRange((int)Math.Min(a, b), (int)Math.Max(a, b)));
                }
                if (read.Count == 0)
                {
                    Warn(node, $"『{node.Name}』に値がありません。この文を飛ばします。");
                    return false;
                }
                list.AddRange(read);
                return true;
            }

            /// <summary>atsN の N です。atsN の形でなければ -1 です。</summary>
            private static int PanelIndexOf(ProfileValue value)
            {
                if (value.Kind != ValueKind.Identifier || value.Text is null || value.Text.Length < 4) return -1;
                if (!value.Text.StartsWith("ats", StringComparison.OrdinalIgnoreCase)) return -1;
                string digits = value.Text.Substring(3);
                foreach (char c in digits) if (c < '0' || c > '9') return -1;
                if (digits.Length > 6) return int.MaxValue;
                return int.Parse(digits, CultureInfo.InvariantCulture);
            }

            /// <summary>Subject = atsN; を読みます。</summary>
            private bool TryPanelRef(ProfileNode node, out int index)
            {
                index = -1;
                if (!CheckPlainValues(node) || !CheckCount(node, 1)) return false;
                ProfileValue value = node.Values[0];
                index = PanelIndexOf(value);
                if (index < 0)
                {
                    Warn(value, $"『{node.Name}』はパネルの番号 (ats45 の形) で書きます。この文を飛ばします。");
                    return false;
                }
                if (index > MaxPanelIndex)
                {
                    Warn(value, $"パネルの番号は ats0〜ats{MaxPanelIndex} で書きます ({value.Text})。この文を飛ばします。");
                    return false;
                }
                return true;
            }

            /// <summary>ATS キー (S、A1、…、L) を読みます。</summary>
            private bool TryAtsKey(ProfileNode node, out int key)
            {
                key = -1;
                if (!CheckPlainValues(node) || !CheckCount(node, 1)) return false;
                ProfileValue value = node.Values[0];
                for (int i = 0; i < AtsKeyNames.Length; i++)
                    if (value.IsWord(AtsKeyNames[i]))
                    {
                        key = i;
                        return true;
                    }
                Warn(value, $"『{node.Name}』は ATS キーの名前 ({string.Join("、", AtsKeyNames)}) で書きます。この文を飛ばします。");
                return false;
            }

            /// <summary>Off・Low・High のどれかを読みます。</summary>
            private bool TryMode(ProfileNode node, out HeadlightMode mode)
            {
                mode = HeadlightMode.Low;
                if (!TryWord(node, new[] { "Off", "Low", "High" }, out int index)) return false;
                mode = (HeadlightMode)index;
                return true;
            }

            /// <summary>
            /// 条件を読みます (車両の仕様 5.7)。start から後ろの値を 1 つの条件として読みます。
            /// atsN [, 値の並び]、"スイッチ名", "Entry 名", …、Reverser, F/N/B、Always、Never、Headlight・Low・High (Lit だけ)、
            /// 値の並びだけ (HeadlightState の欄だけ) です。
            /// </summary>
            private ConditionSpec ReadCondition(ProfileNode node, int start, ConditionUse use)
            {
                int count = node.Values.Count - start;
                if (count <= 0)
                {
                    Warn(node, $"『{node.Name}』に条件がありません。この文を飛ばします。");
                    return null;
                }
                for (int i = start; i < node.Values.Count; i++)
                {
                    ProfileValue value = node.Values[i];
                    if (value.Group > 0 || value.Suffix != null || value.Kind == ValueKind.Color)
                    {
                        Warn(value, $"条件には{(value.Group > 0 ? "組 ( … ) " : value.Suffix != null ? "単位" : "色")}を書けません。この文を飛ばします。");
                        return null;
                    }
                }

                ProfileValue first = node.Values[start];
                var parts = new List<string>();
                for (int i = start; i < node.Values.Count; i++) parts.Add(node.Values[i].Display);
                var condition = new ConditionSpec { Text = string.Join(", ", parts), File = FilePath, Line = node.Line };

                if (first.Kind == ValueKind.Identifier)
                {
                    int panel = PanelIndexOf(first);
                    if (panel >= 0)
                    {
                        if (panel > MaxPanelIndex)
                        {
                            Warn(first, $"パネルの番号は ats0〜ats{MaxPanelIndex} で書きます ({first.Text})。この文を飛ばします。");
                            return null;
                        }
                        condition.Kind = ConditionKind.Panel;
                        condition.PanelIndex = panel;
                        if (count > 1)
                        {
                            var values = new List<IntRange>();
                            if (!TryIntRanges(node, start + 1, values, int.MinValue + 1, int.MaxValue)) return null;
                            condition.Values = values.ToArray();
                        }
                        return condition;
                    }

                    if (first.IsWord("Reverser"))
                    {
                        if (count < 2)
                        {
                            Warn(first, "レバーサーの条件は Reverser, F のように位置 (F・N・B) を続けて書きます。この文を飛ばします。");
                            return null;
                        }
                        ReverserSet set = ReverserSet.None;
                        for (int i = start + 1; i < node.Values.Count; i++)
                        {
                            ProfileValue value = node.Values[i];
                            if (value.IsWord("F")) set |= ReverserSet.Forward;
                            else if (value.IsWord("N")) set |= ReverserSet.Neutral;
                            else if (value.IsWord("B")) set |= ReverserSet.Backward;
                            else
                            {
                                Warn(value, "レバーサーの位置は F・N・B のどれかで書きます。この文を飛ばします。");
                                return null;
                            }
                        }
                        condition.Kind = ConditionKind.Reverser;
                        condition.Reverser = set;
                        return condition;
                    }

                    string keyword = null;
                    foreach (string word in new[] { "Always", "Never", "Headlight", "Low", "High" })
                        if (first.IsWord(word)) keyword = word;
                    if (keyword != null)
                    {
                        if (count != 1)
                        {
                            Warn(node.Values[start + 1], $"『{keyword}』の後ろには何も書きません。この文を飛ばします。");
                            return null;
                        }
                        bool stateWord = keyword != "Always" && keyword != "Never";
                        if (stateWord && use != ConditionUse.Lit)
                        {
                            Warn(first, $"『{keyword}』(前照灯の状態) の条件は Lamp の Lit にだけ書けます。この文を飛ばします。");
                            return null;
                        }
                        switch (keyword)
                        {
                            case "Always": condition.Kind = ConditionKind.Always; break;
                            case "Never": condition.Kind = ConditionKind.Never; break;
                            case "Headlight": condition.Kind = ConditionKind.Headlight; break;
                            case "Low": condition.Kind = ConditionKind.Low; break;
                            default: condition.Kind = ConditionKind.High; break;
                        }
                        return condition;
                    }

                    Warn(first, $"条件『{first.Text}』は分かりません (ats45 か ats45, 1 の形、\"スイッチ名\", \"Entry 名\"、Reverser, F、Always、Never などで書きます)。この文を飛ばします。");
                    return null;
                }

                if (first.Kind == ValueKind.String)
                {
                    if (count < 2)
                    {
                        Warn(first, "スイッチの条件は \"スイッチ名\", \"Entry 名\" の形で書きます。この文を飛ばします。");
                        return null;
                    }
                    var entries = new List<string>();
                    for (int i = start + 1; i < node.Values.Count; i++)
                    {
                        ProfileValue value = node.Values[i];
                        if (value.Kind != ValueKind.String || value.Text.Trim().Length == 0)
                        {
                            Warn(value, "スイッチの条件の Entry の名前は \"…\" で囲んで書きます。この文を飛ばします。");
                            return null;
                        }
                        entries.Add(value.Text.Trim());
                    }
                    if (first.Text.Trim().Length == 0)
                    {
                        Warn(first, "スイッチの名前が空です。この文を飛ばします。");
                        return null;
                    }
                    condition.Kind = ConditionKind.Switch;
                    condition.SwitchName = first.Text.Trim();
                    condition.SwitchEntries = entries.ToArray();
                    return condition;
                }

                // 値の並びだけの条件です。HeadlightState の Subject の値と比べます。
                if (use != ConditionUse.State)
                {
                    Warn(first, "数だけの条件は HeadlightState の中にだけ書けます (ほかの所では ats45, 1 のようにパネルの番号を書きます)。この文を飛ばします。");
                    return null;
                }
                var subjectValues = new List<IntRange>();
                if (!TryIntRanges(node, start, subjectValues, int.MinValue + 1, int.MaxValue)) return null;
                condition.Kind = ConditionKind.SubjectValue;
                condition.Values = subjectValues.ToArray();
                return condition;
            }

            private void AddCondition(ref List<ConditionSpec> list, ProfileNode node, ConditionUse use)
            {
                ConditionSpec condition = ReadCondition(node, 0, use);
                if (condition is null) return;
                if (list is null) list = new List<ConditionSpec>();
                list.Add(condition);
            }

            // ---- ファイルの頭 --------------------------------------------------

            private bool CompileHeader(ProfileNode node)
            {
                // BveShadow.user.txt の頭は路線の段も調べて知らせるので、ここでは致命的なものだけを調べ、ほかの知らせは書きません。
                bool quiet = Layer == VehicleLayer.V4User;
                bool versionSeen = false, typeSeen = false;
                var description = new List<string>();
                if (node.BlockArgs.Count > 0 && !quiet) Warn(node, "PluginHeader に名前は書けません。名前を無視しました。");

                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "bveshadowversion":
                                {
                                    if (child.Values.Count != 1 || child.Values[0].Kind != ValueKind.Number || child.Values[0].Suffix != null || child.Values[0].Group > 0)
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
                                    if (version > KnownVersion + 0.005 && !quiet)
                                    {
                                        Warn(child, "未対応バージョンです。知らない指定は飛ばします。");
                                        NewerVersion = true;
                                    }
                                    if (versionSeen && !quiet) Warn(child, "BveShadowVersion を 2 回書きました。後の値を使います。");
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
                                File.Header.Name = quiet ? HeaderString(child) : ReadOneString(child) ?? File.Header.Name;
                                continue;
                            case "pluginauthor":
                                File.Header.Author = quiet ? HeaderString(child) : ReadOneString(child) ?? File.Header.Author;
                                continue;
                            case "description":
                                {
                                    var lines = new List<string>();
                                    foreach (ProfileValue value in child.Values)
                                    {
                                        if (value.Kind != ValueKind.String)
                                        {
                                            if (!quiet) Warn(value, "『Description』には \"…\" で囲んだ文を書きます。この文を飛ばします。");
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
                    if (!quiet) Reject(child, Context.Header);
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

            private static string HeaderString(ProfileNode node)
                => node.Values.Count == 1 && node.Values[0].Kind == ValueKind.String ? node.Values[0].Text : null;

            // ---- ファイルの頭の文、Target、Vehicle ----------------------------------

            private void CompileTop(ProfileNode node)
            {
                if (node.Kind == NodeKind.Block)
                {
                    if (node.Is("PluginHeader"))
                    {
                        Warn(node, "PluginHeader はファイルの最初に 1 つだけ書きます。このブロックを飛ばします。");
                        return;
                    }
                    if (node.Is("Target"))
                    {
                        if (File.Target != null)
                        {
                            Warn(node, $"Target は 1 つのファイルに 1 つだけ書けます ({File.Target.Line} 行目)。この Target を飛ばします。");
                            return;
                        }
                        CompileTarget(node);
                        return;
                    }
                }
                CompileScoped(node, null, Context.Top);
            }

            /// <summary>ファイルの頭と Vehicle ブロックの中に書ける文です。</summary>
            private void CompileScoped(ProfileNode node, VehicleCondition condition, Context context)
            {
                if (node.Kind == NodeKind.Block)
                {
                    switch (node.Name.ToLowerInvariant())
                    {
                        case "vehicle": CompileScope(node, condition); return;
                        case "car": CompileCar(node, condition); return;
                        case "traininfo": CompileTrainInfo(node, condition); return;
                        case "lamp": CompileLamp(node, condition); return;
                        case "highbeam": CompileBeam(node, condition, true); return;
                        case "lowbeam": CompileBeam(node, condition, false); return;
                        case "headlightstate": CompileState(node, condition); return;
                        case "defineswitch": CompileSwitch(node, condition); return;
                        case "hidepanel": CompileHidePanel(node, condition); return;
                        case "headlight": CompileRailSimHeadlight(node, condition); return;
                        case "pluginheader":
                        case "target":
                            if (context == Context.Scope)
                            {
                                Warn(node, $"『{node.Name}』は Vehicle ブロックの中には書けません (ファイルの頭に書きます)。このブロックを飛ばします。");
                                return;
                            }
                            break;
                    }
                }
                Reject(node, context);
            }

            private void CompileTarget(ProfileNode node)
            {
                var vehicle = new List<string>();
                var exclude = new List<string>();
                var panel = new List<string>();
                var atsPlugin = new List<string>();
                var atsModule = new List<string>();
                var hashes = new List<string>();
                var title = new List<string>();
                var scenario = new List<string>();
                bool hashWritten = false;
                if (node.BlockArgs.Count > 0) Warn(node, "Target に名前は書けません。名前を無視しました。");

                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "vehicle": ReadStrings(child, vehicle, true); continue;
                            case "excludevehicle": ReadStrings(child, exclude, true); continue;
                            case "panel": ReadStrings(child, panel, true); continue;
                            case "atsplugin": ReadStrings(child, atsPlugin, true); continue;
                            case "atsmodule": ReadStrings(child, atsModule, true); continue;
                            case "vehicletitle": ReadStrings(child, title, false); continue;
                            case "scenario": ReadStrings(child, scenario, true); continue;
                            case "atsmodulehash":
                                {
                                    var raw = new List<string>();
                                    if (!ReadStrings(child, raw, false)) continue;
                                    hashWritten = true;
                                    for (int i = 0; i < raw.Count; i++)
                                    {
                                        string hash = raw[i].Trim().ToLowerInvariant();
                                        ProfileValue value = child.Values[i];
                                        if (!IsHex(hash))
                                        {
                                            Warn(value, $"AtsModuleHash「{raw[i]}」は 16 進の数字 (0〜9 と a〜f) で書きます。この値を使いません。");
                                            continue;
                                        }
                                        if (hash.Length < VehicleTargetSpec.MinHashDigits)
                                        {
                                            Warn(value, $"AtsModuleHash「{raw[i]}」が短すぎます (md5 の頭を {VehicleTargetSpec.MinHashDigits} 桁以上書きます)。この値を使いません。");
                                            continue;
                                        }
                                        hashes.Add(hash);
                                    }
                                    continue;
                                }
                        }
                    }
                    Reject(child, Context.Target);
                }

                File.Target = new VehicleTargetSpec
                {
                    Vehicle = vehicle.ToArray(),
                    ExcludeVehicle = exclude.ToArray(),
                    Panel = panel.ToArray(),
                    AtsPlugin = atsPlugin.ToArray(),
                    AtsModule = atsModule.ToArray(),
                    AtsModuleHash = hashes.ToArray(),
                    AtsModuleHashUnusable = hashWritten && hashes.Count == 0,
                    VehicleTitle = title.ToArray(),
                    Scenario = scenario.ToArray(),
                    Line = node.Line,
                };
                if (File.Target.AtsModuleHashUnusable)
                    Warn(node, "AtsModuleHash に使える値がありません。このファイルはどの車両にも当てません。");
                if (File.Target.UsesHash && atsModule.Count == 0)
                    Info(node, "AtsModuleHash は、AtsModule を書かなければ ATS のモジュールの並びのすべてと比べます。");
            }

            private static bool IsHex(string text)
            {
                if (string.IsNullOrEmpty(text)) return false;
                foreach (char c in text)
                    if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
                return true;
            }

            private void CompileScope(ProfileNode node, VehicleCondition parent)
            {
                var include = new List<string>();
                foreach (string arg in node.BlockArgs)
                {
                    string pattern = PathPattern.NormalizePattern(arg);
                    if (pattern.Length == 0)
                    {
                        Warn(node, "Vehicle ブロックに空のパターンがあります。このパターンを飛ばします。");
                        continue;
                    }
                    WarnParentSegment(node.Line, node.Column, pattern);
                    include.Add(pattern);
                }
                if (node.BlockArgs.Count > 0 && include.Count == 0)
                {
                    Warn(node, "Vehicle ブロックに使えるパターンがありません。このブロックを飛ばします。");
                    return;
                }
                var condition = new VehicleCondition(include.ToArray(), parent, node.Line);
                foreach (ProfileNode child in node.Children) CompileScoped(child, condition, Context.Scope);
            }

            // ---- Car と TrainInfo ------------------------------------------------

            private void CompileCar(ProfileNode node, VehicleCondition condition)
            {
                if (node.BlockArgs.Count > 0) Warn(node, "Car に名前は書けません。名前を無視しました。");
                NoteRepeat("Car", null, condition, node, "Car ");
                var car = new CarSpec { Condition = condition, File = FilePath, Line = node.Line };
                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        double value;
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "eyetofront":
                                if (TryNumberOrAuto(child, -20, 20, out value)) car.EyeToFront = value;
                                continue;
                            case "eyeoffset":
                                if (TryNumberOrAuto(child, -3, 3, out value)) car.EyeOffset = value;
                                continue;
                            case "frontlimit":
                                if (TryNumber(child, 0, 100, out value)) car.FrontLimit = value;
                                continue;
                            case "length":
                                if (TryNumber(child, 0, 2000, out value)) car.Length = value;
                                continue;
                            case "width":
                                if (TryNumber(child, 0, 10, out value)) car.Width = value;
                                continue;
                            case "height":
                                if (TryNumber(child, 0, 10, out value)) car.Height = value;
                                continue;
                        }
                    }
                    Reject(child, Context.Car);
                }
                File.Cars.Add(car);
            }

            private void CompileTrainInfo(ProfileNode node, VehicleCondition condition)
            {
                if (node.BlockArgs.Count > 0) Warn(node, "TrainInfo に名前は書けません。名前を無視しました。");
                var car = new CarSpec { Condition = condition, File = FilePath, Line = node.Line, FromTrainInfo = true };
                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        if (child.Is("FrontLimit"))
                        {
                            if (TryNumber(child, 0, 100, out double value)) car.TrainInfoFrontLimit = value;
                            continue;
                        }
                        if (ContainsWord(TrainInfoIgnored, child.Name))
                        {
                            Info(child, $"『{Canonical(TrainInfoIgnored, child.Name)}』は BveShadow では使いません (TrainInfo では FrontLimit だけを使います)。");
                            continue;
                        }
                    }
                    Reject(child, Context.TrainInfo);
                }
                if (car.TrainInfoFrontLimit.HasValue) File.Cars.Add(car);
            }

            // ---- Lamp ----------------------------------------------------------

            /// <summary>ブロックの名前 (<c>Lamp "名前"</c> の名前) を 1 つ読みます。無ければ警告して null を返します。</summary>
            private string BlockName(ProfileNode node, string form)
            {
                if (node.BlockArgs.Count == 1 && node.BlockArgs[0].Trim().Length > 0) return node.BlockArgs[0].Trim();
                Warn(node, $"{node.Name} には名前を 1 つ書きます ({form})。このブロックを飛ばします。");
                return null;
            }

            private void CompileLamp(ProfileNode node, VehicleCondition condition)
            {
                string name = BlockName(node, "Lamp \"名前\"{ … }");
                if (name is null) return;
                NoteRepeat("Lamp", name, condition, node, $"Lamp「{name}」");
                var lamp = new LampSpec { Name = name, Condition = condition, File = FilePath, Line = node.Line };
                LampPlace? position = null, source = null;

                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        double value;
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "type":
                                if (TryWord(child, new[] { "Headlight", "Marker", "Tail" }, out int type)) lamp.Type = (LampType)type;
                                continue;
                            case "position":
                                if (TryVector(child, out Vector3 p))
                                    position = new LampPlace { Kind = LampPlaceKind.Position, Value = p, File = FilePath, Line = child.Line };
                                continue;
                            case "sourcecoord":
                                if (TryVector(child, out Vector3 s))
                                    source = new LampPlace { Kind = LampPlaceKind.SourceCoord, Value = s, File = FilePath, Line = child.Line };
                                continue;
                            case "direction":
                                if (TryVector(child, out Vector3 d))
                                {
                                    if (d.LengthSquared() < 1e-12f) Warn(child, "『Direction』の向きが 0 です。この文を飛ばします。");
                                    else lamp.Direction = Vector3.Normalize(d);
                                }
                                continue;
                            case "mirror":
                                if (TryYesNo(child, out bool mirror)) lamp.Mirror = mirror;
                                continue;
                            case "shadow":
                                if (TryYesNo(child, out bool shadow)) lamp.Shadow = shadow;
                                continue;
                            case "active":
                                if (TryYesNo(child, out bool active)) lamp.Active = active;
                                continue;
                            case "end":
                                if (TryWord(child, new[] { "Front", "Rear" }, out int end)) lamp.End = (LampEnd)end;
                                continue;
                            case "color":
                                if (TryColor(child, out LampColorSpec color)) lamp.Color = color;
                                continue;
                            case "intensity":
                                if (TryNumber(child, 0, 2, out value)) lamp.Intensity = value;
                                continue;
                            case "range":
                                if (TryNumber(child, 0.5, 20, out value)) lamp.Range = value;
                                continue;
                            case "halfdistance":
                                if (TryNumber(child, 0.05, 20, out value)) lamp.HalfDistance = value;
                                continue;
                            case "angle":
                                if (TryNumber(child, 0, 90, out value)) lamp.Angle = value;
                                continue;
                            case "outerangle":
                                if (TryNumber(child, 0, 180, out value)) lamp.OuterAngle = value;
                                continue;
                            case "beams":
                                if (TryBeams(child, out BeamSet beams)) lamp.Beams = beams;
                                continue;
                            case "lit":
                                AddCondition(ref lamp.Lit, child, ConditionUse.Lit);
                                continue;
                        }
                    }
                    Reject(child, Context.Lamp);
                }

                if (position.HasValue && source.HasValue)
                    Diag?.Warning(FilePath, source.Value.Line, 0, $"Lamp「{name}」に Position と SourceCoord を両方書きました。Position を使います。");
                lamp.Place = position ?? source;
                File.Lamps.Add(lamp);
            }

            private bool TryBeams(ProfileNode node, out BeamSet beams)
            {
                beams = BeamSet.None;
                if (!CheckPlainValues(node)) return false;
                if (node.Values.Count == 0 || node.Values.Count > 2)
                {
                    Warn(node, "『Beams』は High か Low、または High, Low と書きます。この文を飛ばします。");
                    return false;
                }
                foreach (ProfileValue value in node.Values)
                {
                    if (value.IsWord("High")) beams |= BeamSet.High;
                    else if (value.IsWord("Low")) beams |= BeamSet.Low;
                    else
                    {
                        Warn(value, "『Beams』は High か Low で書きます。この文を飛ばします。");
                        return false;
                    }
                }
                return true;
            }

            /// <summary>
            /// 色を読みます: auto、halogen (3400 K)、hid (4300 K)、led (5700 K)、色温度 2500〜9000 [K]、#RRGGBB、#AARRGGBB。
            /// 色温度の後ろの K は、情報を出して受け付けます (6000K)。
            /// </summary>
            private bool TryColor(ProfileNode node, out LampColorSpec color)
            {
                color = new LampColorSpec { Gain = 1 };
                if (!CheckCount(node, 1)) return false;
                ProfileValue value = node.Values[0];
                if (value.Group > 0)
                {
                    Warn(value, "『Color』に組 ( … ) は書けません。この文を飛ばします。");
                    return false;
                }
                color.Text = value.Display;
                if (value.Kind == ValueKind.Identifier || value.Kind == ValueKind.String)
                {
                    string word = value.Text.Trim().ToLowerInvariant();
                    switch (word)
                    {
                        case "auto": color.Kind = LampColorKind.Auto; return true;
                        case "halogen": color.Kind = LampColorKind.Kelvin; color.Kelvin = 3400f; return true;
                        case "hid": color.Kind = LampColorKind.Kelvin; color.Kelvin = 4300f; return true;
                        case "led": color.Kind = LampColorKind.Kelvin; color.Kelvin = 5700f; return true;
                    }
                    Warn(value, "『Color』は halogen、hid、led、auto、色温度 (2500〜9000)、#RRGGBB、#AARRGGBB のどれかで書きます。この文を飛ばします。");
                    return false;
                }
                if (value.Kind == ValueKind.Number)
                {
                    if (value.Suffix != null)
                    {
                        if (!string.Equals(value.Suffix, "K", StringComparison.OrdinalIgnoreCase))
                        {
                            Warn(value, $"単位は書きません ({value.Text}{value.Suffix} → {value.Text})。この文を飛ばします。");
                            return false;
                        }
                        Info(value, $"色温度の K は書かなくてもかまいません ({value.Text}{value.Suffix} → {value.Text})。");
                    }
                    color.Kind = LampColorKind.Kelvin;
                    color.Kelvin = (float)Clamp(value, 2500, 9000);
                    return true;
                }
                if (value.Kind == ValueKind.Color)
                {
                    string hex = value.Text.TrimStart('#');
                    if (hex.Length != 6 && hex.Length != 8)
                    {
                        Warn(value, "色は #RRGGBB か #AARRGGBB で書きます。この文を飛ばします。");
                        return false;
                    }
                    uint bits = uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    float alpha = hex.Length == 8 ? (bits >> 24 & 0xFF) / 255f : 1f;
                    color.Kind = LampColorKind.Rgb;
                    color.Rgb = new Vector3((bits >> 16 & 0xFF) / 255f, (bits >> 8 & 0xFF) / 255f, (bits & 0xFF) / 255f);
                    color.Gain = alpha;
                    if (hex.Length == 8 && alpha <= 0) Warn(value, $"色 {value.Text} のアルファ (先頭の 2 桁) が 0 なので、この灯は光りません。");
                    return true;
                }
                if (value.Kind == ValueKind.Range) Warn(value, $"範囲 ({value.Text}) は書けません。『,』が抜けていませんか。この文を飛ばします。");
                else Warn(value, "『Color』は halogen、hid、led、auto、色温度、#RRGGBB、#AARRGGBB のどれかで書きます。この文を飛ばします。");
                return false;
            }

            // ---- HighBeam・LowBeam ------------------------------------------------

            private void CompileBeam(ProfileNode node, VehicleCondition condition, bool high)
            {
                string label = high ? "HighBeam" : "LowBeam";
                if (node.BlockArgs.Count > 0) Warn(node, $"{label} に名前は書けません。名前を無視しました。");
                NoteRepeat(label, null, condition, node, label + " ");
                var beam = new BeamSpec { High = high, Condition = condition, File = FilePath, Line = node.Line };
                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        double value;
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "angle":
                                if (TryNumber(child, 1, 60, out value)) beam.Angle = value;
                                continue;
                            case "outerangle":
                                if (TryNumber(child, 1, 85, out value)) beam.OuterAngle = value;
                                continue;
                            case "range":
                                if (TryNumber(child, 10, 400, out value)) beam.Range = value;
                                continue;
                            case "halfdistance":
                                if (TryNumber(child, 1, 400, out value)) beam.HalfDistance = value;
                                continue;
                            case "intensity":
                                if (TryNumber(child, 0, 2, out value)) beam.Intensity = value;
                                continue;
                            case "pitch":
                                if (TryNumber(child, -10, 10, out value))
                                {
                                    if (beam.Aim.HasValue) Warn(child, $"{label} に Pitch と AimAt を両方書きました。後に書いた Pitch を使います。");
                                    beam.Aim = new BeamAim { IsAimAt = false, Pitch = value, Line = child.Line };
                                }
                                continue;
                            case "aimat":
                                if (TryAimAt(child, out BeamAim aim))
                                {
                                    if (beam.Aim.HasValue) Warn(child, $"{label} に Pitch と AimAt を両方書きました。後に書いた AimAt を使います。");
                                    beam.Aim = aim;
                                }
                                continue;
                        }
                    }
                    Reject(child, Context.Beam);
                }
                File.Beams.Add(beam);
            }

            /// <summary>AimAt = 距離 [, 高さ]; を読みます。高さを省けば 0 (レール面) です。</summary>
            private bool TryAimAt(ProfileNode node, out BeamAim aim)
            {
                aim = new BeamAim { IsAimAt = true, Line = node.Line };
                if (!CheckPlainValues(node)) return false;
                if (node.Values.Count < 1 || node.Values.Count > 2)
                {
                    Warn(node, "『AimAt』は 距離 [m] か 距離, 高さ [m] で書きます。この文を飛ばします。");
                    return false;
                }
                foreach (ProfileValue value in node.Values) if (!CheckNotRange(node, value)) return false;
                aim.Distance = Clamp(node.Values[0], 5, 400);
                aim.Height = node.Values.Count == 2 ? Clamp(node.Values[1], 0, 5) : 0;
                return true;
            }

            // ---- HeadlightState --------------------------------------------------

            private void CompileState(ProfileNode node, VehicleCondition condition)
            {
                if (node.BlockArgs.Count > 0) Warn(node, "HeadlightState に名前は書けません。名前を無視しました。");
                NoteRepeat("HeadlightState", null, condition, node, "HeadlightState ");
                var state = new HeadlightStateSpec { Condition = condition, File = FilePath, Line = node.Line };
                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "subject":
                                if (TryPanelRef(child, out int subject)) state.Subject = subject;
                                continue;
                            case "on": AddCondition(ref state.On, child, ConditionUse.State); continue;
                            case "off": AddCondition(ref state.Off, child, ConditionUse.State); continue;
                            case "low": AddCondition(ref state.Low, child, ConditionUse.State); continue;
                            case "high": AddCondition(ref state.High, child, ConditionUse.State); continue;
                            case "default":
                                if (TryMode(child, out HeadlightMode mode)) state.Default = mode;
                                continue;
                            case "initial":
                                if (TryMode(child, out HeadlightMode initial)) state.Initial = initial;
                                continue;
                            case "powerkey":
                                if (TryAtsKey(child, out int power)) state.PowerKey = power;
                                continue;
                            case "beamkey":
                                if (TryAtsKey(child, out int beam)) state.BeamKey = beam;
                                continue;
                            case "keywhen": AddCondition(ref state.KeyWhen, child, ConditionUse.Other); continue;
                            case "confirmfirst":
                                if (TryYesNo(child, out bool confirm)) state.ConfirmFirst = confirm;
                                continue;
                            case "active":
                                if (TryYesNo(child, out bool active)) state.Active = active;
                                continue;
                        }
                    }
                    Reject(child, Context.State);
                }
                File.States.Add(state);
            }

            // ---- DefineSwitch ----------------------------------------------------

            private void CompileSwitch(ProfileNode node, VehicleCondition condition)
            {
                string name = BlockName(node, "DefineSwitch \"名前\"{ … }");
                if (name is null) return;
                NoteRepeat("DefineSwitch", name, condition, node, $"DefineSwitch「{name}」");
                var spec = new SwitchSpec { Name = name, Condition = condition, File = FilePath, Line = node.Line };
                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "entry":
                                {
                                    if (child.Values.Count == 0 || child.Values[0].Kind != ValueKind.String || child.Values[0].Group > 0 || child.Values[0].Text.Trim().Length == 0)
                                    {
                                        Warn(child, "『Entry』は \"名前\" か \"名前\", 条件 の形で書きます。この文を飛ばします。");
                                        continue;
                                    }
                                    var entry = new SwitchEntrySpec { Name = child.Values[0].Text.Trim(), Line = child.Line };
                                    if (child.Values.Count > 1)
                                    {
                                        entry.Condition = ReadCondition(child, 1, ConditionUse.Other);
                                        if (entry.Condition is null) continue;
                                    }
                                    if (spec.Entries is null) spec.Entries = new List<SwitchEntrySpec>();
                                    foreach (SwitchEntrySpec other in spec.Entries)
                                        if (string.Equals(other.Name, entry.Name, StringComparison.OrdinalIgnoreCase))
                                            Warn(child, $"DefineSwitch「{name}」に同じ名前の Entry「{entry.Name}」が 2 つあります ({other.Line} 行目)。条件では前の Entry を指します。");
                                    spec.Entries.Add(entry);
                                    continue;
                                }
                            case "subject":
                                if (TryPanelRef(child, out int subject)) spec.Subject = subject;
                                continue;
                            case "atskey":
                                if (TryAtsKey(child, out int key)) spec.AtsKey = key;
                                continue;
                            case "keywhen": AddCondition(ref spec.KeyWhen, child, ConditionUse.Other); continue;
                            case "initial":
                                {
                                    string initial = ReadOneString(child);
                                    if (initial != null) spec.Initial = initial.Trim();
                                    continue;
                                }
                            case "groupcommon":
                                {
                                    string group = ReadOneString(child);
                                    if (group != null)
                                    {
                                        spec.GroupCommon = group;
                                        Info(child, "『GroupCommon』は受け付けるだけです (自列車は 1 編成なので使いません)。");
                                    }
                                    continue;
                                }
                            case "active":
                                if (TryYesNo(child, out bool active)) spec.Active = active;
                                continue;
                        }
                    }
                    Reject(child, Context.Switch);
                }
                File.Switches.Add(spec);
            }

            // ---- HidePanel -------------------------------------------------------

            private void CompileHidePanel(ProfileNode node, VehicleCondition condition)
            {
                string name = BlockName(node, "HidePanel \"名前\"{ … }");
                if (name is null) return;
                NoteRepeat("HidePanel", name, condition, node, $"HidePanel「{name}」");
                var hide = new HidePanelSpec { Name = name, Condition = condition, File = FilePath, Line = node.Line };
                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "element":
                                {
                                    var list = new List<IntRange>();
                                    if (TryIntRanges(child, 0, list, 1, 100000)) hide.Elements = Append(hide.Elements, list);
                                    continue;
                                }
                            case "line":
                                {
                                    var list = new List<IntRange>();
                                    if (TryIntRanges(child, 0, list, 1, 10000000)) hide.Lines = Append(hide.Lines, list);
                                    continue;
                                }
                            case "subject":
                                {
                                    var list = ReadSubjects(child);
                                    if (list != null) hide.Subjects = Append(hide.Subjects, list);
                                    continue;
                                }
                            case "image":
                                {
                                    var list = new List<string>();
                                    if (ReadStrings(child, list, true)) hide.Images = Append(hide.Images, list);
                                    continue;
                                }
                            case "panel":
                                {
                                    var list = new List<string>();
                                    if (ReadStrings(child, list, true)) hide.Panels = Append(hide.Panels, list);
                                    continue;
                                }
                            case "kind":
                                {
                                    var list = ReadKinds(child);
                                    if (list != null) hide.Kinds = Append(hide.Kinds, list);
                                    continue;
                                }
                            case "coverage":
                                if (TryNumber(child, 0, 100, out double coverage)) hide.Coverage = coverage;
                                continue;
                            case "replaces":
                                ReadReplaces(child, hide);
                                continue;
                            case "active":
                                if (TryYesNo(child, out bool active)) hide.Active = active;
                                continue;
                        }
                    }
                    Reject(child, Context.HidePanel);
                }
                File.HidePanels.Add(hide);
            }

            private static List<T> Append<T>(List<T> list, List<T> items)
            {
                if (list is null) list = new List<T>();
                list.AddRange(items);
                return list;
            }

            /// <summary>部品の Subject の名前の並びを読みます。true は書けません (運転台の背景などを隠さないため)。</summary>
            private List<string> ReadSubjects(ProfileNode node)
            {
                if (!CheckPlainValues(node)) return null;
                if (node.Values.Count == 0)
                {
                    Warn(node, "『Subject』に値がありません。この文を飛ばします。");
                    return null;
                }
                var list = new List<string>();
                foreach (ProfileValue value in node.Values)
                {
                    if (value.Kind != ValueKind.Identifier)
                    {
                        Warn(value, "『Subject』はパネルの Subject の名前 (ats45、kmph など) を並べて書きます。この文を飛ばします。");
                        return null;
                    }
                    if (value.IsWord("true"))
                    {
                        Warn(value, "Subject = true の部品 (運転台の絵など) は隠せません。この値を使いません。");
                        continue;
                    }
                    if (PanelIndexOf(value) > MaxPanelIndex)
                    {
                        Warn(value, $"パネルの番号は ats0〜ats{MaxPanelIndex} で書きます ({value.Text})。この値を使いません。");
                        continue;
                    }
                    list.Add(value.Text);
                }
                return list.Count == 0 ? null : list;
            }

            private List<PanelElementKind> ReadKinds(ProfileNode node)
            {
                if (!CheckPlainValues(node)) return null;
                string[] names = { "PilotLamp", "Needle", "DigitalNumber", "DigitalGauge" };
                var list = new List<PanelElementKind>();
                foreach (ProfileValue value in node.Values)
                {
                    int index = -1;
                    for (int i = 0; i < names.Length; i++) if (value.IsWord(names[i])) index = i;
                    if (index < 0)
                    {
                        Warn(value, $"『Kind』は {string.Join("、", names)} のどれかを並べて書きます。この文を飛ばします。");
                        return null;
                    }
                    list.Add((PanelElementKind)index);
                }
                if (list.Count == 0)
                {
                    Warn(node, "『Kind』に値がありません。この文を飛ばします。");
                    return null;
                }
                return list;
            }

            private void ReadReplaces(ProfileNode node, HidePanelSpec hide)
            {
                if (!CheckPlainValues(node) || !CheckCount(node, 1)) return;
                ProfileValue value = node.Values[0];
                if (value.Kind == ValueKind.String)
                {
                    string lamp = value.Text.Trim();
                    if (lamp.Length == 0)
                    {
                        Warn(value, "『Replaces』の Lamp の名前が空です。この文を飛ばします。");
                        return;
                    }
                    hide.Replaces = ReplacesKind.Lamp;
                    hide.ReplacesLamp = lamp;
                    return;
                }
                string[] words = { "Headlight", "Marker", "Tail", "Always" };
                for (int i = 0; i < words.Length; i++)
                    if (value.IsWord(words[i]))
                    {
                        hide.Replaces = (ReplacesKind)i;
                        hide.ReplacesLamp = null;
                        return;
                    }
                Warn(value, "『Replaces』は Headlight、Marker、Tail、Always か \"Lamp の名前\" で書きます。この文を飛ばします。");
            }

            // ---- RailSim の Headlight ------------------------------------------------

            private void CompileRailSimHeadlight(ProfileNode node, VehicleCondition condition)
            {
                var flare = new RailSimHeadlightSpec { Condition = condition, File = FilePath, Line = node.Line };
                if (node.BlockArgs.Count > 0) Warn(node, "Headlight に名前は書けません。名前を無視しました。");
                foreach (ProfileNode child in node.Children)
                {
                    if (child.Kind == NodeKind.Assignment)
                    {
                        switch (child.Name.ToLowerInvariant())
                        {
                            case "attachobject":
                                flare.AttachObject = ReadOneString(child);
                                continue;
                            case "sourcecoord":
                                if (TryVector(child, out Vector3 source)) flare.SourceCoord = source;
                                continue;
                            case "direction":
                                if (TryVector(child, out Vector3 direction)) flare.Direction = direction;
                                continue;
                            case "maxdistance":
                                if (TryNumber(child, 0, 100000, out double distance)) flare.MaxDistance = distance;
                                continue;
                        }
                    }
                    else if (child.Kind == NodeKind.Block && child.Is("LensFlare"))
                    {
                        // フレアの中身は v1 では描かないので、調べません。
                        flare.HasLensFlare = true;
                        continue;
                    }
                    Reject(child, Context.RailSimHeadlight);
                }

                Info(node, "『Headlight』は RailSim のレンズフレアの語です (v1 では描きません)。" + RailSimLampHint(flare));
                File.RailSimHeadlights.Add(flare);
            }

            /// <summary>
            /// RailSim の Headlight から写せる Lamp の 1 行の知らせです。RailSim は灯ごとに Headlight を書き、Mirror が無いので、
            /// 前を向いた Headlight ごとに名前を変えます (「前照灯」「前照灯 2」…。同じ名前で写すと、後の灯の位置で書き換えて 1 灯になるため)。
            /// 先に書いた Headlight と左右対称なら、その Lamp に Mirror = yes; を足せば済むことを添えます。
            /// 後ろを向いた Headlight (Direction の z が負) は、前照灯にはしません (尾灯などを前の端の前照灯として写さないため)。
            /// </summary>
            private string RailSimLampHint(RailSimHeadlightSpec flare)
            {
                if (IsRearFacing(flare))
                    return "この Headlight は後ろを向いている (Direction の z が負) ので、前照灯の Lamp にはしません。尾灯なら、Type = Tail の Lamp を、後ろの端から外を向いて見た Position で書きます。";

                int count = 0;
                string mirrorOf = null;
                foreach (RailSimHeadlightSpec previous in File.RailSimHeadlights)
                {
                    if (IsRearFacing(previous)) continue;
                    count++;
                    if (mirrorOf is null && flare.SourceCoord.HasValue && previous.SourceCoord.HasValue && Mirrors(previous.SourceCoord.Value, flare.SourceCoord.Value))
                        mirrorOf = RailSimLampName(count);
                }
                string name = RailSimLampName(count + 1);
                string lamp = flare.SourceCoord.HasValue
                    ? $"Lamp \"{name}\"{{ Type = Headlight; SourceCoord = ({Fmt(flare.SourceCoord.Value.X)}, {Fmt(flare.SourceCoord.Value.Y)}, {Fmt(flare.SourceCoord.Value.Z)}); }}"
                    : $"Lamp \"{name}\"{{ Type = Headlight; SourceCoord = (x, y, z); }}";
                string text = "周りを照らすには Lamp を書きます: " + lamp;
                if (mirrorOf != null) text += $" (Lamp「{mirrorOf}」と左右対称なので、Lamp「{mirrorOf}」に Mirror = yes; を足すなら、この行は要りません)";
                return text;
            }

            private static string RailSimLampName(int index) => index <= 1 ? "前照灯" : "前照灯 " + index.ToString(CultureInfo.InvariantCulture);

            private static bool IsRearFacing(RailSimHeadlightSpec flare) => flare.Direction.HasValue && flare.Direction.Value.Z < 0;

            /// <summary>a と b が中心線をはさんで左右対称 (x の符号だけが逆で、中心線の上ではない) かどうかです。</summary>
            private static bool Mirrors(Vector3 a, Vector3 b)
                => Math.Abs(a.X) > 0.025f && Math.Abs(a.X + b.X) < 0.01f && Math.Abs(a.Y - b.Y) < 0.01f && Math.Abs(a.Z - b.Z) < 0.01f;
        }
    }
}
