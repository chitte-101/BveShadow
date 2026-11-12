using System;
using System.Collections.Generic;
using System.Numerics;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>車両の指定の層です (車両の仕様 3.1)。下の値ほど弱い層です。V3 は欠番です (路線の L3 = rules.txt に当たる物が無いため)。</summary>
    public enum VehicleLayer
    {
        /// <summary>&lt;拡張&gt;\BveShadow.Vehicles\Presets\*.txt (BveShadow に同梱するプリセット)。Target が必須です。</summary>
        V0Preset,

        /// <summary>車両ファイルのフォルダーの 1 つ上の BveShadow.Vehicle.txt と BveShadow.Vehicle.*.txt (車両の作者)。Target が必須です。</summary>
        V1Parent,

        /// <summary>実際に読み込んだ車両ファイルと同じフォルダーの BveShadow.Vehicle.txt と BveShadow.Vehicle.*.txt (車両の作者)。Target は省けます。</summary>
        V1Author,

        /// <summary>&lt;拡張&gt;\BveShadow.Vehicles\ の下の *.txt (Presets を除く。利用者が入れる、他人の車両に足す指定)。Target が必須です。</summary>
        V2Distribution,

        /// <summary>&lt;拡張&gt;\BveShadow.user.txt の中の Vehicle "パターン"{ … } ブロック (利用者)。</summary>
        V4User,
    }

    /// <summary>灯の種類です (車両の仕様 5.4)。</summary>
    public enum LampType
    {
        /// <summary>前照灯です。円すいで線路やトンネルを照らします。描くときは群を 2 灯にまとめます。</summary>
        Headlight,

        /// <summary>急行灯・通過標識灯・標識灯です。前に向いたにじみで、数 m しか届きません。</summary>
        Marker,

        /// <summary>尾灯です。後ろに向いたにじみです。</summary>
        Tail,
    }

    /// <summary>灯が付く端の面です。</summary>
    public enum LampEnd
    {
        /// <summary>先頭車の前の端の面です。</summary>
        Front,

        /// <summary>編成の最後尾の面です。座標は「後ろの運転台に立って外を向いたとき」で取ります (車両の仕様 6.1)。</summary>
        Rear,
    }

    /// <summary>前照灯の灯が点くビームです (Lamp の Beams)。</summary>
    [Flags]
    public enum BeamSet
    {
        None = 0,
        Low = 1,
        High = 2,
        Both = Low | High,
    }

    /// <summary>前照灯の状態です。</summary>
    public enum HeadlightMode
    {
        Off,
        Low,
        High,
    }

    /// <summary>運転台の部品の種類です (HidePanel の Kind)。</summary>
    public enum PanelElementKind
    {
        PilotLamp,
        Needle,
        DigitalNumber,
        DigitalGauge,
    }

    /// <summary>HidePanel がどの灯の代わりかです (車両の仕様 8.6)。</summary>
    public enum ReplacesKind
    {
        /// <summary>前照灯を BveShadow が描いている間だけ隠します (既定)。</summary>
        Headlight,

        /// <summary>急行灯・標識灯を描いている間だけ隠します。</summary>
        Marker,

        /// <summary>尾灯を描いている間だけ隠します。</summary>
        Tail,

        /// <summary>BveShadow が効いている間はいつも隠します (RailSim の "_SHADOW" と同じ考え方)。</summary>
        Always,

        /// <summary>名前で選んだ Lamp を描いている間だけ隠します。</summary>
        Lamp,
    }

    /// <summary>条件の種類です (車両の仕様 5.7)。</summary>
    public enum ConditionKind
    {
        /// <summary>いつも真です。</summary>
        Always,

        /// <summary>いつも偽です。</summary>
        Never,

        /// <summary>前照灯の状態がロー・ハイのとき (Lit だけ)。</summary>
        Headlight,

        /// <summary>前照灯の状態がローのとき (Lit だけ)。</summary>
        Low,

        /// <summary>前照灯の状態がハイのとき (Lit だけ)。</summary>
        High,

        /// <summary>パネルの値 (atsN) です。Values が空なら「0 でない」、あればそのどれかに等しいときです。</summary>
        Panel,

        /// <summary>
        /// 数だけの条件 (<c>Low = 0;</c>) です。HeadlightState の Subject の値と比べます。
        /// VehicleLightPlan が Subject を当てて Panel に直すので、計画の中には残りません。
        /// </summary>
        SubjectValue,

        /// <summary>DefineSwitch がその Entry のどれかのとき (<c>"通過標識灯", "点灯"</c>) です。</summary>
        Switch,

        /// <summary>BVE のレバーサーの位置です (<c>Reverser, F</c>)。</summary>
        Reverser,
    }

    /// <summary>レバーサーの位置の組です (条件の Reverser)。</summary>
    [Flags]
    public enum ReverserSet
    {
        None = 0,

        /// <summary>前 (F) です。</summary>
        Forward = 1,

        /// <summary>中立 (N) です。</summary>
        Neutral = 2,

        /// <summary>後 (B) です。</summary>
        Backward = 4,
    }

    /// <summary>
    /// 条件の 1 つです (Lit、HeadlightState の欄、Entry、KeyWhen)。読み込み時の形で、毎フレームの評価は LampCondition が受け持ちます。
    /// コンパイルしたファイルの物はキャッシュで使い回すので、書き換えません。VehicleLightPlan は名前を番号に直した写し (Clone) を作ります。
    /// </summary>
    public sealed class ConditionSpec
    {
        public ConditionKind Kind;

        /// <summary>パネルの番号 (atsN の N) です。Panel のときだけ使います。</summary>
        public int PanelIndex = -1;

        /// <summary>比べる値の範囲です (路線の指定と同じ IntRange。From ≦ To にそろえてあります)。Panel で空なら「0 でない」です。SubjectValue では 1 つ以上あります。</summary>
        public IntRange[] Values = new IntRange[0];

        /// <summary>DefineSwitch の名前です (Switch のとき)。</summary>
        public string SwitchName;

        /// <summary>DefineSwitch の Entry の名前です (Switch のとき。どれかに当たれば真)。</summary>
        public string[] SwitchEntries = new string[0];

        /// <summary>計画で決めたスイッチの番号です (VehicleLightPlan.Switches の添字)。決まっていなければ -1 です。</summary>
        public int SwitchIndex = -1;

        /// <summary>計画で決めた Entry の番号です (SwitchEntries と同じ並び)。</summary>
        public int[] EntryIndices = new int[0];

        /// <summary>レバーサーの位置です (Reverser のとき)。</summary>
        public ReverserSet Reverser;

        /// <summary>書いたとおりの形です (ログに出すため)。</summary>
        public string Text;

        public string File;
        public int Line;

        /// <summary>同じ中身の写しです (配列も写します)。</summary>
        public ConditionSpec Clone()
        {
            var copy = (ConditionSpec)MemberwiseClone();
            copy.Values = (IntRange[])Values.Clone();
            copy.SwitchEntries = (string[])SwitchEntries.Clone();
            copy.EntryIndices = (int[])EntryIndices.Clone();
            return copy;
        }

        /// <summary>いつも偽の条件です。</summary>
        public static ConditionSpec Never(string text, string file, int line)
            => new ConditionSpec { Kind = ConditionKind.Never, Text = text ?? "Never", File = file, Line = line };

        /// <summary>いつも真の条件です。</summary>
        public static ConditionSpec Always(string text, string file, int line)
            => new ConditionSpec { Kind = ConditionKind.Always, Text = text ?? "Always", File = file, Line = line };

        public override string ToString() => Text ?? Kind.ToString();
    }

    /// <summary>色の書き方です (Lamp の Color)。</summary>
    public enum LampColorKind
    {
        /// <summary>auto です。既定の色 (Headlight は ini の HeadlightColor、ほかは Type の既定) に戻します。</summary>
        Auto,

        /// <summary>色温度 [K] です (halogen = 3400、hid = 4300、led = 5700 も)。</summary>
        Kelvin,

        /// <summary>#RRGGBB か #AARRGGBB です。</summary>
        Rgb,
    }

    /// <summary>Lamp の Color の値です。</summary>
    public struct LampColorSpec
    {
        public LampColorKind Kind;

        /// <summary>色温度 [K] です (Kelvin のとき)。</summary>
        public float Kelvin;

        /// <summary>書いた色 (0〜1、sRGB の値のまま) です (Rgb のとき)。</summary>
        public Vector3 Rgb;

        /// <summary>明るさに掛ける値です。#AARRGGBB の AA ÷ 255 (RailSim と同じくアルファが先頭)。ほかは 1 です。</summary>
        public float Gain;

        /// <summary>書いたとおりの形です。</summary>
        public string Text;
    }

    /// <summary>灯の位置の書き方です。</summary>
    public enum LampPlaceKind
    {
        /// <summary>Position: 前の端の面・中心線・レール面からの位置です。</summary>
        Position,

        /// <summary>SourceCoord: RailSim の座標 (車体の中心が原点) です。z − FrontLimit に直して使います (車両の仕様 6.3)。</summary>
        SourceCoord,
    }

    /// <summary>灯の位置です。</summary>
    public struct LampPlace
    {
        public LampPlaceKind Kind;

        /// <summary>x (運転士から見て右が +)、y (上)、z (前) [m] です。</summary>
        public Vector3 Value;

        public string File;
        public int Line;
    }

    /// <summary>前照灯の光軸の決め方です (HighBeam・LowBeam の Pitch と AimAt)。</summary>
    public struct BeamAim
    {
        /// <summary>真なら AimAt (距離と高さ)、偽なら Pitch (角度) です。</summary>
        public bool IsAimAt;

        /// <summary>光軸の上下の傾き [度] です (+ が上)。Pitch のとき。</summary>
        public double Pitch;

        /// <summary>光軸が「レール面からの高さ」まで下りる距離 [m] です。AimAt のとき。</summary>
        public double Distance;

        /// <summary>AimAt の高さ [m] です。省けば 0 (レール面) です。</summary>
        public double Height;

        public int Line;
    }

    /// <summary>
    /// Vehicle "パターン"{ … } ブロックで絞る条件です (車両の仕様 3.3)。入れ子のブロックは Parent でたどり、全部を満たすときだけ当たります。
    /// パターンを書かない Vehicle{ … } は、すべての車両に当たります (BveShadow.user.txt の例 14.5)。
    /// </summary>
    public sealed class VehicleCondition
    {
        public VehicleCondition(string[] include, VehicleCondition parent, int line)
        {
            Include = include ?? new string[0];
            Parent = parent;
            Line = line;
        }

        /// <summary>Vehicle "パターン", … のパターンです (どれかに当たれば当たり)。空ならすべての車両です。</summary>
        public string[] Include { get; }

        /// <summary>外側の Vehicle ブロックの条件です。無ければ null です。</summary>
        public VehicleCondition Parent { get; }

        public int Line { get; }

        /// <summary>実際に読み込んだ車両ファイル (整えたフルパス) が、この条件と外側の条件をすべて満たすかどうかです。</summary>
        public bool Matches(string vehiclePath)
        {
            for (VehicleCondition c = this; c != null; c = c.Parent)
                if (c.Include.Length > 0 && !PathPattern.MatchAnySuffix(c.Include, vehiclePath)) return false;
            return true;
        }

        /// <summary>条件が null (ファイル全体) か、当たるかどうかです。</summary>
        public static bool Allows(VehicleCondition condition, string vehiclePath) => condition is null || condition.Matches(vehiclePath);
    }

    /// <summary>
    /// 当てる車両 (Target) です (車両の仕様 3.2)。違う欄は「かつ」、同じ欄に並べた値は「または」、書かなかった欄は調べません。
    /// 路線の TargetSpec と同じ決まりです。
    /// </summary>
    public sealed class VehicleTargetSpec
    {
        /// <summary>md5 の頭を比べるときに要る桁数です。これより短い値は使いません。</summary>
        public const int MinHashDigits = 12;

        public string[] Vehicle = new string[0];
        public string[] ExcludeVehicle = new string[0];
        public string[] Panel = new string[0];
        public string[] AtsPlugin = new string[0];
        public string[] AtsModule = new string[0];

        /// <summary>md5 の頭 (16 進、小文字にそろえたもの) です。</summary>
        public string[] AtsModuleHash = new string[0];

        /// <summary>
        /// AtsModuleHash を書いたのに、使える値 (12 桁以上の 16 進) が 1 つも無かったかどうかです。
        /// そのときは、欄を書かなかったことにせず、どの車両にも当てません (短い値でプリセットが広く当たってしまわないため)。
        /// </summary>
        public bool AtsModuleHashUnusable;

        public string[] VehicleTitle = new string[0];
        public string[] Scenario = new string[0];
        public int Line;

        /// <summary>欄を 1 つも書いていないかどうかです。</summary>
        public bool IsEmpty =>
            Vehicle.Length == 0 && ExcludeVehicle.Length == 0 && Panel.Length == 0 && AtsPlugin.Length == 0 && AtsModule.Length == 0
            && AtsModuleHash.Length == 0 && !AtsModuleHashUnusable && VehicleTitle.Length == 0 && Scenario.Length == 0;

        /// <summary>md5 を比べる欄があるかどうかです (並びの DLL の md5 を計算するかを決めるため)。</summary>
        public bool UsesHash => AtsModuleHash.Length > 0;

        /// <summary>
        /// 車両に当たるかどうかを調べます。reason には、どの欄のどのパターンで当たったか・外れたかを書きます (ログに出すため)。
        /// md5 は、AtsModuleHash を書いたときだけ identity から求めます (計算は識別の側がキャッシュします)。
        /// </summary>
        public bool Matches(VehicleIdentity identity, out string reason)
        {
            var hits = new List<string>();
            string vehiclePath = identity?.VehiclePath;

            if (!MatchField("Vehicle", Vehicle, vehiclePath, hits, out reason)) return false;
            foreach (string pattern in ExcludeVehicle)
                if (PathPattern.MatchSuffix(pattern, vehiclePath))
                {
                    reason = $"ExcludeVehicle「{pattern}」が {vehiclePath} に当たったので外しました。";
                    return false;
                }
            if (!MatchField("Panel", Panel, identity?.PanelPath, hits, out reason)) return false;
            if (!MatchField("AtsPlugin", AtsPlugin, identity?.AtsPath, hits, out reason)) return false;

            // AtsModule で当たったモジュール (書いていなければ並びのすべて) が、AtsModuleHash を比べる相手です。
            IReadOnlyList<AtsModuleInfo> modules = identity?.AtsModules ?? (IReadOnlyList<AtsModuleInfo>)new AtsModuleInfo[0];
            var candidates = new List<int>();
            if (AtsModule.Length > 0)
            {
                string hit = null;
                for (int i = 0; i < modules.Count; i++)
                    foreach (string pattern in AtsModule)
                        if (PathPattern.MatchSuffix(pattern, modules[i].Path))
                        {
                            if (hit is null) hit = $"AtsModule「{pattern}」が {modules[i].FileName}";
                            candidates.Add(i);
                            break;
                        }
                if (hit is null)
                {
                    reason = modules.Count == 0
                        ? "AtsModule を比べる ATS のモジュールの並びがありません。"
                        : $"AtsModule のどのパターンも ATS のモジュール ({ModuleNames(modules)}) に当たりません。";
                    return false;
                }
                hits.Add(hit);
            }
            else
            {
                for (int i = 0; i < modules.Count; i++) candidates.Add(i);
            }

            if (AtsModuleHashUnusable)
            {
                reason = $"AtsModuleHash に使える値 ({MinHashDigits} 桁以上の 16 進) がありません。";
                return false;
            }
            if (AtsModuleHash.Length > 0)
            {
                string hit = null;
                foreach (int index in candidates)
                {
                    string md5 = identity.GetModuleHash(index);
                    if (md5 is null) continue;
                    foreach (string prefix in AtsModuleHash)
                        if (md5.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            hit = $"AtsModuleHash「{prefix}」が {modules[index].FileName}";
                            break;
                        }
                    if (hit != null) break;
                }
                if (hit is null)
                {
                    reason = candidates.Count == 0
                        ? "AtsModuleHash を比べる ATS のモジュールがありません。"
                        : $"AtsModuleHash のどの値も、ATS のモジュールの md5 ({HashList(identity, candidates)}) に当たりません。";
                    return false;
                }
                hits.Add(hit);
            }

            if (VehicleTitle.Length > 0)
            {
                string title = identity?.VehicleTitle?.Trim() ?? string.Empty;
                string hit = null;
                foreach (string pattern in VehicleTitle)
                    if (PathPattern.MatchWhole(pattern, title))
                    {
                        hit = pattern;
                        break;
                    }
                if (hit is null)
                {
                    reason = $"VehicleTitle が「{title}」に当たりません。";
                    return false;
                }
                hits.Add($"VehicleTitle「{hit}」");
            }

            if (!MatchField("Scenario", Scenario, identity?.ScenarioPath, hits, out reason)) return false;

            reason = hits.Count == 0 ? "Target の欄が無いので、すべての車両に当たります。" : "Target の " + string.Join("、", hits) + " に当たりました。";
            return true;
        }

        private static bool MatchField(string field, string[] patterns, string path, List<string> hits, out string reason)
        {
            reason = null;
            if (patterns.Length == 0) return true;
            if (string.IsNullOrEmpty(path))
            {
                reason = $"{field} を比べる相手 (のパス) が分かりません。";
                return false;
            }
            foreach (string pattern in patterns)
                if (PathPattern.MatchSuffix(pattern, path))
                {
                    hits.Add($"{field}「{pattern}」が {path}");
                    return true;
                }
            reason = $"{field} のどのパターンも {path} に当たりません。";
            return false;
        }

        private static string ModuleNames(IReadOnlyList<AtsModuleInfo> modules)
        {
            var names = new List<string>();
            foreach (AtsModuleInfo module in modules) names.Add(module.FileName);
            return string.Join("、", names);
        }

        private static string HashList(VehicleIdentity identity, List<int> candidates)
        {
            var list = new List<string>();
            foreach (int index in candidates)
            {
                string md5 = identity.GetModuleHash(index);
                AtsModuleInfo module = identity.AtsModules[index];
                list.Add(module.FileName + " " + (md5 is null ? "読めません" : md5.Substring(0, Math.Min(MinHashDigits, md5.Length))));
            }
            return string.Join("、", list);
        }
    }

    /// <summary>Car{ … } と TrainInfo{ … } です (車両の仕様 5.3)。欄はすべて、書かなければ null です。</summary>
    public sealed class CarSpec
    {
        /// <summary>運転士の目から前の端の面まで [m] です。NaN は auto (BVE の [ViewPoint] から) です。</summary>
        public double? EyeToFront;

        /// <summary>運転士の目の左右の位置 [m] です (+ が右)。NaN は auto です。</summary>
        public double? EyeOffset;

        /// <summary>車体の中心から前の端まで [m] です (RailSim の SourceCoord を読むため)。</summary>
        public double? FrontLimit;

        /// <summary>TrainInfo{ FrontLimit } の値です。Car の FrontLimit を書いた層があれば、そちらが勝ちます。</summary>
        public double? TrainInfoFrontLimit;

        /// <summary>編成の長さ [m] です (尾灯の位置)。</summary>
        public double? Length;

        /// <summary>自車の影の箱の幅と高さ [m] です。</summary>
        public double? Width;
        public double? Height;

        /// <summary>TrainInfo{ … } から読んだものかどうかです (重なりの知らせに使います)。</summary>
        public bool FromTrainInfo;

        public VehicleCondition Condition;
        public string File;
        public int Line;
    }

    /// <summary>Lamp "名前"{ … } です (車両の仕様 5.4)。欄はすべて、書かなければ null です。既定は VehicleLightPlan が重ねたあとで決めます。</summary>
    public sealed class LampSpec
    {
        public string Name;
        public LampType? Type;

        /// <summary>Position か SourceCoord です。同じブロックに両方を書いたときは Position です。</summary>
        public LampPlace? Place;

        public bool? Mirror;
        public bool? Shadow;
        public bool? Active;
        public LampEnd? End;

        /// <summary>にじみの向き (正規化したもの) です。</summary>
        public Vector3? Direction;

        public LampColorSpec? Color;
        public double? Intensity;
        public double? Range;
        public double? HalfDistance;
        public double? Angle;
        public double? OuterAngle;
        public BeamSet? Beams;

        /// <summary>いつ点くかです。何度も書けば「または」です。書かなければ null です。</summary>
        public List<ConditionSpec> Lit;

        public VehicleCondition Condition;
        public string File;
        public int Line;
    }

    /// <summary>HighBeam{ … } と LowBeam{ … } です (車両の仕様 5.5)。欄はすべて、書かなければ null です。</summary>
    public sealed class BeamSpec
    {
        /// <summary>HighBeam なら真、LowBeam なら偽です。</summary>
        public bool High;

        public double? Angle;
        public double? OuterAngle;
        public double? Range;
        public double? HalfDistance;

        /// <summary>Pitch か AimAt です。同じブロックに両方を書いたときは、後に書いた方です。</summary>
        public BeamAim? Aim;

        public double? Intensity;

        public VehicleCondition Condition;
        public string File;
        public int Line;
    }

    /// <summary>HeadlightState{ … } です (車両の仕様 5.6)。欄はすべて、書かなければ null です。</summary>
    public sealed class HeadlightStateSpec
    {
        /// <summary>数だけの条件の相手 (atsN の N) です。</summary>
        public int? Subject;

        public List<ConditionSpec> On;
        public List<ConditionSpec> Off;
        public List<ConditionSpec> Low;
        public List<ConditionSpec> High;
        public HeadlightMode? Default;
        public HeadlightMode? Initial;

        /// <summary>ATS キーの番号 (0 = S、1 = A1、…、15 = L) です。</summary>
        public int? PowerKey;
        public int? BeamKey;

        public List<ConditionSpec> KeyWhen;
        public bool? ConfirmFirst;
        public bool? Active;

        public VehicleCondition Condition;
        public string File;
        public int Line;
    }

    /// <summary>DefineSwitch の Entry の 1 つです。</summary>
    public sealed class SwitchEntrySpec
    {
        public string Name;

        /// <summary>条件つきの Entry の条件です。無ければ null です。</summary>
        public ConditionSpec Condition;

        public int Line;
    }

    /// <summary>DefineSwitch "名前"{ … } です (車両の仕様 5.8)。欄はすべて、書かなければ null です。</summary>
    public sealed class SwitchSpec
    {
        public string Name;

        /// <summary>選択肢です (0 番から)。書けば、下の層の Entry を丸ごと置き換えます。</summary>
        public List<SwitchEntrySpec> Entries;

        public int? Subject;
        public int? AtsKey;
        public List<ConditionSpec> KeyWhen;

        /// <summary>初めの値 (Entry の名前) です。</summary>
        public string Initial;

        /// <summary>RailSim の GroupCommon です。受け付けるだけで使いません。</summary>
        public string GroupCommon;

        public bool? Active;

        public VehicleCondition Condition;
        public string File;
        public int Line;
    }

    /// <summary>HidePanel "名前"{ … } です (車両の仕様 5.9)。欄はすべて、書かなければ null です。部品の選び方は HidePanelResolver が受け持ちます。</summary>
    public sealed class HidePanelSpec
    {
        public string Name;

        /// <summary>パネルファイルの計器の節の通し番号です (1 から、[This] は数えない)。</summary>
        public List<IntRange> Elements;

        /// <summary>パネルファイルの行です (1 から)。その行を含む節を選びます。</summary>
        public List<IntRange> Lines;

        /// <summary>部品の Subject の名前 (ats45、kmph など) です。</summary>
        public List<string> Subjects;

        /// <summary>画像のパターン (昼か夜の画像のどちらかがパスの末尾で当たる) です。</summary>
        public List<string> Images;

        /// <summary>このパネルファイルのときだけ使うパターンです。</summary>
        public List<string> Panels;

        public List<PanelElementKind> Kinds;

        /// <summary>1 コマが [This] の範囲に占める割合の下限 [%] です。</summary>
        public double? Coverage;

        public ReplacesKind? Replaces;

        /// <summary>Replaces = "Lamp の名前" のときの名前です。</summary>
        public string ReplacesLamp;

        public bool? Active;

        public VehicleCondition Condition;
        public string File;
        public int Line;

        /// <summary>部品の選び方 (Element・Line・Subject・Image・Coverage) を 1 つでも書いたかどうかです。</summary>
        public bool HasSelector => Elements != null || Lines != null || Subjects != null || Images != null || Coverage.HasValue;
    }

    /// <summary>
    /// RailSim の Headlight{ … } (照らさないレンズフレア) です (車両の仕様 5.10)。v1 では描かず、保存して知らせるだけです。
    /// </summary>
    public sealed class RailSimHeadlightSpec
    {
        public string AttachObject;
        public Vector3? SourceCoord;
        public Vector3? Direction;
        public double? MaxDistance;
        public bool HasLensFlare;

        public VehicleCondition Condition;
        public string File;
        public int Line;
    }

    /// <summary>
    /// 1 つの車両の指定のファイルを読んだ結果です。文は種類ごとに、書いた順に並べます。Vehicle ブロックの中の文は Condition を持ちます。
    /// キャッシュで使い回すので、読んだあとは書き換えません。
    /// </summary>
    public sealed class VehicleProfileFile
    {
        public string Path;
        public string FileName;
        public VehicleLayer Layer;

        /// <summary>BveShadow.dll に入れたプリセットから読んだかです (ログに「BveShadow.dll に同梱」と書くため)。</summary>
        public bool BuiltIn;

        /// <summary>どの文字コードで読んだかです (ログに書くため)。</summary>
        public string EncodingName;

        public ProfileHeader Header = new ProfileHeader();

        /// <summary>Target です。書かなければ null です (V1 の同じフォルダーと V4 だけ省けます)。</summary>
        public VehicleTargetSpec Target;

        public List<CarSpec> Cars = new List<CarSpec>();
        public List<LampSpec> Lamps = new List<LampSpec>();
        public List<BeamSpec> Beams = new List<BeamSpec>();
        public List<HeadlightStateSpec> States = new List<HeadlightStateSpec>();
        public List<SwitchSpec> Switches = new List<SwitchSpec>();
        public List<HidePanelSpec> HidePanels = new List<HidePanelSpec>();
        public List<RailSimHeadlightSpec> RailSimHeadlights = new List<RailSimHeadlightSpec>();

        /// <summary>md5 を比べる Target かどうかです。</summary>
        public bool UsesHash => Target != null && Target.UsesHash;

        public override string ToString() => $"{Path} ({VehicleProfileCompiler.LayerName(Layer)})";
    }
}
