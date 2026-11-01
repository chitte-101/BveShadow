using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// 同梱のプリセットのうち、Target の AtsModule は当たったのに、そのモジュールの md5 がどれにも当たらなかったものです
    /// (確かめていない版の keisei.dll など。車両の仕様 14.4)。ログと下書きに使います。
    /// </summary>
    public sealed class PresetNearMiss
    {
        public PresetNearMiss(VehicleProfileFile file, AtsModuleInfo module, string md5)
        {
            File = file;
            Module = module;
            Md5 = md5;
        }

        /// <summary>当てなかったプリセットのファイルです。</summary>
        public VehicleProfileFile File { get; }

        /// <summary>AtsModule に当たったモジュールです。</summary>
        public AtsModuleInfo Module { get; }

        /// <summary>そのモジュールの md5 (小文字の 16 進) です。読めなければ null です。</summary>
        public string Md5 { get; }
    }

    /// <summary>
    /// 車両の灯火の診断の文を組み立てます (車両の仕様 12 章)。シナリオを開いたときのログ、正面から見た灯の並び、
    /// VehicleDebug のパネルの部品の表 (CSV) と下書き、調査データ (scene.txt) の節です。
    /// 文字列を作るだけの純粋な処理で、ファイルは読み書きしません (画像の大きさは sizeOf で受け取ります)。
    /// BVE の中 (ShadowExtension) と、BVE を起動せずに確かめる道具 (RouteProfileCheck の --vehicle) の両方で使います。
    /// シナリオを開いたときと、知らせを書くときにだけ呼びます (毎フレームは呼びません)。
    /// </summary>
    public static class VehicleReport
    {
        /// <summary>見せかけの光の候補とみなす、1 コマが [This] の範囲に占める割合の下限 [%] です (車両の仕様 12.2)。</summary>
        public const double CandidateCoverage = 25;

        /// <summary>ログに並べる節の数の上限です。超えた分は「ほか n 個」とまとめます。</summary>
        public const int MaxListed = 20;

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>名前に含まれていれば、見せかけの光の候補の理由として添える語です (自動で隠すのには使いません)。</summary>
        private static readonly string[] LightWords = { "light", "beam", "head", "lamp" };

        // ---- 数と名前の書き方 ------------------------------------------------------------------

        private static string M(double value) => value.ToString("0.00", Inv);

        private static string Percent(double value) => double.IsNaN(value) ? "?" : value.ToString("0.#", Inv);

        /// <summary>前照灯の状態の名前です (消灯・ロー・ハイ)。</summary>
        public static string ModeName(HeadlightMode mode) => mode == HeadlightMode.High ? "ハイ" : mode == HeadlightMode.Low ? "ロー" : "消灯";

        /// <summary>ATS キーの名前です。codes (BVE のキーの割り当て) があれば物理キーの名前を添えます (「ATS L (0 キー)」)。</summary>
        public static string KeyName(int key, int[] codes) => AtsKeyWatcher.Describe(key, codes);

        /// <summary>
        /// 車両ファイルの名前から、診断のファイルの名前に使う部分を作ります (拡張子を除き、ファイル名に使えない字を _ にします)。分からなければ「vehicle」です。
        /// </summary>
        public static string FileStem(string vehiclePath)
        {
            string name = AtsModuleInfo.SafeFileName(vehiclePath);
            if (string.IsNullOrWhiteSpace(name)) return "vehicle";
            int dot = name.LastIndexOf('.');
            if (dot > 0) name = name.Substring(0, dot);
            var text = new StringBuilder(name.Length);
            char[] invalid = System.IO.Path.GetInvalidFileNameChars();
            foreach (char c in name) text.Append(Array.IndexOf(invalid, c) >= 0 || c == ' ' ? '_' : c);
            return text.Length == 0 ? "vehicle" : text.ToString();
        }

        /// <summary>パスの末尾の count 段です (下書きの Target に使います)。パスが分からなければ null です。</summary>
        public static string PathTail(string path, int count)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string[] parts = path.Trim().Replace('/', '\\').Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            int start = Math.Max(0, parts.Length - count);
            // ドライブ名 (C:) は Target のパターンに入れません。
            if (start == 0 && parts.Length > 0 && parts[0].EndsWith(":", StringComparison.Ordinal)) start = 1;
            return start >= parts.Length ? null : string.Join("\\", parts, start, parts.Length - start);
        }

        // ---- 識別とパネル ------------------------------------------------------------------------

        /// <summary>
        /// パネルファイルの 1 行です。例:「…\Panel_v\panelA.txt (Version 1.0、UTF-8、節 22 個 = [This] 1 個 + 計器の節 21 個、BVE の部品と結び付いた節 22 個 / 部品 22 個)」。
        /// match は突き合わせの結果です (BVE の外では null)。
        /// </summary>
        public static string DescribePanel(PanelFile file, PanelMatch match)
        {
            if (file is null) return "パネルファイルを読めませんでした";
            string header = !file.HeaderRecognized ? "見出しが分かりません"
                : file.Header.StartsWith("version", StringComparison.OrdinalIgnoreCase) ? "Version " + file.HeaderVersion
                : "BveTs Instrument Panel " + file.HeaderVersion;
            int thisCount = 0;
            foreach (PanelSection section in file.Sections) if (section.Kind == PanelSectionKind.This) thisCount++;
            string text = $"{file.Path} ({header}、{file.EncodingName}、節 {file.Sections.Count} 個 = [This] {thisCount} 個 + 計器の節 {file.Elements.Count} 個";
            int noElement = file.Elements.Count - file.ElementSectionCount;
            if (noElement > 0) text += $" (うち BVE6 で部品にならない節 {noElement} 個)";
            if (match != null && match.Elements.Count > 0) text += $"、BVE の部品と結び付いた節 {match.MatchedCount} 個 / 部品 {match.Elements.Count} 個";
            return text + ")";
        }

        /// <summary>パネルの節のうち、BVE の部品が見つからないもの (画像が無いなど) を並べた行です。無ければ空です (車両の仕様 8.4)。</summary>
        public static List<string> DescribeUnmatched(PanelMatch match)
        {
            var lines = new List<string>();
            if (match is null || match.File is null || match.Elements.Count == 0 || match.UnmatchedSections.Count == 0) return lines;
            lines.Add($"パネルの節のうち、BVE の部品が見つからないもの {match.UnmatchedSections.Count} 個 (画像が無いなど。この節は隠せません):");
            int shown = 0;
            foreach (PanelSection section in match.UnmatchedSections)
            {
                if (shown++ >= MaxListed)
                {
                    lines.Add($"  ほか {match.UnmatchedSections.Count - MaxListed} 個");
                    break;
                }
                lines.Add("  " + section.Describe());
            }
            return lines;
        }

        /// <summary>
        /// 同梱のプリセットのうち、AtsModule は当たったのに md5 が違ったものです (確かめていない版のプラグイン)。
        /// md5 は Target の判定で既に求めてあります (identity のキャッシュ)。
        /// </summary>
        public static List<PresetNearMiss> PresetNearMisses(VehicleLightPlan plan, VehicleIdentity identity)
        {
            var misses = new List<PresetNearMiss>();
            if (plan?.Files is null || identity is null) return misses;
            foreach (VehicleFileMatch match in plan.Files)
            {
                VehicleProfileFile file = match.File;
                if (match.Matched || file.Layer != VehicleLayer.V0Preset || file.Target is null || !file.Target.UsesHash || file.Target.AtsModule.Length == 0) continue;
                for (int i = 0; i < identity.AtsModules.Count; i++)
                {
                    AtsModuleInfo module = identity.AtsModules[i];
                    if (!PathPattern.MatchAnySuffix(file.Target.AtsModule, module.Path)) continue;
                    string md5 = identity.GetModuleHash(i);
                    bool hit = false;
                    if (md5 != null)
                        foreach (string prefix in file.Target.AtsModuleHash)
                            if (md5.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) hit = true;
                    if (!hit) misses.Add(new PresetNearMiss(file, module, md5));
                }
            }
            return misses;
        }

        /// <summary>プリセットを当てなかった理由の 1 行です (「プリセット keisei.txt は当てません。…」)。</summary>
        public static string DescribeNearMiss(PresetNearMiss miss)
        {
            string md5 = miss.Md5 is null ? "読めません" : miss.Md5.Substring(0, Math.Min(VehicleTargetSpec.MinHashDigits, miss.Md5.Length));
            return $"プリセット {miss.File.FileName} は当てません。{miss.Module.FileName} (md5 {md5}) は、プリセットで番号の意味を確かめたビルドではありません。"
                + "番号を確かめたら、車両の指定 (BveShadow.Vehicles の *.txt) に同じ形で書けます。";
        }

        /// <summary>
        /// 古い ini (HeadlightColor = halogen など) のままの利用者に、車両の色を使う書き方を知らせる 1 行です (車両の仕様 7.4)。
        /// 車両の指定に前照灯の色が無いか、ini が auto なら null です。
        /// </summary>
        public static string HeadlightColorHint(VehicleLightPlan plan, ShadowSettings settings)
        {
            if (plan?.Lamps is null || settings is null || settings.HeadlightColorAuto) return null;
            foreach (LampPlan lamp in plan.Lamps)
                if (lamp.Type == LampType.Headlight && lamp.ColorWritten)
                    return $"車両の指定の前照灯の色 ({ColorName(lamp)}) を使うには、BveShadow.ini を HeadlightColor = auto にします (いまは HeadlightColor = {settings.HeadlightColor} なので、そちらの色で描きます)。";
            return null;
        }

        /// <summary>
        /// Line・Element で選んだ HidePanel のうち、Target が何枚ものパネルに当たりうるファイルのものに出す情報です (車両の仕様 5.9)。
        /// パネルごとに行と番号が違うことがあり、別の部品を指してしまうためです。返すのは (HidePanel, 文) の組で、ファイルと行は HidePanel の File と Line です。
        /// </summary>
        public static List<KeyValuePair<HidePanelPlan, string>> LineElementNotes(VehicleLightPlan plan)
        {
            var notes = new List<KeyValuePair<HidePanelPlan, string>>();
            if (plan?.HidePanels is null) return notes;
            foreach (HidePanelPlan hide in plan.HidePanels)
            {
                if (hide.Lines.Length == 0 && hide.Elements.Length == 0) continue;
                if (IsSinglePanel(hide.Panels)) continue;
                VehicleTargetSpec target = null;
                bool found = false;
                foreach (VehicleFileMatch match in plan.Files)
                    if (match.Matched && string.Equals(match.File.Path, hide.File, StringComparison.OrdinalIgnoreCase))
                    {
                        target = match.File.Target;
                        found = true;
                    }
                if (found && target != null && (IsSinglePanel(target.Panel) || target.Panel.Length == 0 && IsSinglePanel(target.Vehicle))) continue;
                notes.Add(new KeyValuePair<HidePanelPlan, string>(hide,
                    $"HidePanel「{hide.Name}」は {(hide.Lines.Length > 0 ? "Line" : "Element")} で選んでいます。この指定は何枚ものパネルの車両に当たるかもしれません。"
                    + "パネルごとに行と番号が違うことがあるので、Subject と Image で選ぶか、Panel 欄でパネルを 1 枚に絞ります。"));
            }
            return notes;
        }

        /// <summary>パターンの並びが、ワイルドカードの無いパス 1 つだけかどうかです。</summary>
        private static bool IsSinglePanel(string[] patterns)
            => patterns != null && patterns.Length == 1 && patterns[0].IndexOf('*') < 0 && patterns[0].IndexOf('?') < 0;

        // ---- 前照灯の状態 ------------------------------------------------------------------------

        /// <summary>
        /// 前照灯の状態の出どころの 1 行です。例:「ats45 (0 = ロー、1 = ハイ、ほか = ロー)。車両のキー ATS L (0 キー)」、
        /// 「ロー ats213 が 0 でないとき、ハイ ats214 が 0 でないとき、どれでもなければ消灯」。codes は BVE のキーの割り当てです (読めなければ null)。
        /// </summary>
        public static string DescribeHeadlightState(HeadlightStatePlan state, int[] codes)
        {
            if (state is null) return "指定がありません (ハイとローは BveShadow の切り替えで決めます)";
            var text = new StringBuilder();
            if (state.HasConditions)
            {
                if (IsSubjectList(state))
                {
                    var entries = new List<string>();
                    foreach (ConditionSpec c in state.Off) entries.Add(Values(c.Values) + " = 消灯");
                    foreach (ConditionSpec c in state.Low) entries.Add(Values(c.Values) + " = ロー");
                    foreach (ConditionSpec c in state.High) entries.Add(Values(c.Values) + " = ハイ");
                    entries.Add("ほか = " + ModeName(state.Default));
                    text.Append($"ats{state.Subject} ({string.Join("、", entries)})");
                }
                else
                {
                    var parts = new List<string>();
                    if (state.On.Length > 0) parts.Add("点灯は " + Conditions(state.On, null) + "、そうでなければ消灯");
                    if (state.Off.Length > 0) parts.Add("消灯 " + Conditions(state.Off, null));
                    if (state.Low.Length > 0) parts.Add("ロー " + Conditions(state.Low, null));
                    if (state.High.Length > 0) parts.Add("ハイ " + Conditions(state.High, null) + (state.Low.Length > 0 ? " (ローと両方なら、ハイ)" : string.Empty));
                    parts.Add("どれでもなければ" + ModeName(state.Default));
                    text.Append(string.Join("、", parts));
                }
                if (state.HasKeys) text.Append("。車両のキー ").Append(Keys(state, codes)).Append(" (知らせにだけ使い、状態はパネルの値で決めます)");
                if (state.ConfirmFirst) text.Append("。消灯以外の値を一度読むまでは BveShadow の切り替えで描きます (ConfirmFirst)");
            }
            else if (state.HasKeys)
            {
                text.Append("ATS キーを数えます: ").Append(Keys(state, codes)).Append("。初めは").Append(ModeName(state.Initial));
            }
            else
            {
                text.Append("使える条件がありません (BveShadow の切り替えで決めます)");
            }
            if (state.HasKeys && state.KeyWhen.Length > 0) text.Append("。キーは ").Append(Conditions(state.KeyWhen, null)).Append("だけ受け付けます");
            return text.ToString();
        }

        /// <summary>前照灯の状態の条件 (On・Off・Low・High) が読むパネルの番号です (小さい順、重なり無し)。</summary>
        public static int[] StatePanelIndices(HeadlightStatePlan state)
        {
            var indices = new SortedSet<int>();
            if (state != null)
                foreach (ConditionSpec[] list in new[] { state.On, state.Off, state.Low, state.High })
                    foreach (ConditionSpec c in list)
                        if (c.Kind == ConditionKind.Panel && c.PanelIndex >= 0) indices.Add(c.PanelIndex);
            var result = new int[indices.Count];
            indices.CopyTo(result);
            return result;
        }

        /// <summary>すべての条件が、Subject の番号の数だけの条件 (Low = 0; など) かどうかです。</summary>
        private static bool IsSubjectList(HeadlightStatePlan state)
        {
            if (state.Subject < 0 || state.On.Length > 0) return false;
            foreach (ConditionSpec[] list in new[] { state.Off, state.Low, state.High })
                foreach (ConditionSpec c in list)
                    if (c.Kind != ConditionKind.Panel || c.PanelIndex != state.Subject || c.Values.Length == 0) return false;
            return true;
        }

        private static string Keys(HeadlightStatePlan state, int[] codes)
        {
            var parts = new List<string>();
            if (state.PowerKey >= 0) parts.Add("点灯と消灯 " + KeyName(state.PowerKey, codes));
            if (state.BeamKey >= 0 && state.BeamKey != state.PowerKey) parts.Add("ハイとロー " + KeyName(state.BeamKey, codes));
            return string.Join("、", parts);
        }

        private static string Values(IntRange[] values)
        {
            var parts = new List<string>();
            foreach (IntRange range in values) parts.Add(range.ToString());
            return string.Join("・", parts);
        }

        /// <summary>条件の並びを「…のとき」の文にします (並べたものは「または」)。plan があれば、スイッチの今の値の手がかりに使います。</summary>
        public static string Conditions(ConditionSpec[] conditions, VehicleLightPlan plan)
        {
            if (conditions is null || conditions.Length == 0) return "いつも";
            var parts = new List<string>();
            foreach (ConditionSpec c in conditions) parts.Add(Condition(c));
            return string.Join("か、", parts);
        }

        /// <summary>条件 1 つを「…のとき」の文にします。</summary>
        public static string Condition(ConditionSpec c)
        {
            switch (c.Kind)
            {
                case ConditionKind.Always: return "いつも";
                case ConditionKind.Never: return "(点かない条件)";
                case ConditionKind.Headlight: return "前照灯が点いているとき";
                case ConditionKind.Low: return "前照灯がローのとき";
                case ConditionKind.High: return "前照灯がハイのとき";
                case ConditionKind.Panel:
                    return c.Values.Length == 0 ? $"ats{c.PanelIndex} が 0 でないとき" : $"ats{c.PanelIndex} が {Values(c.Values)} のとき";
                case ConditionKind.SubjectValue: return $"Subject の値が {Values(c.Values)} のとき";
                case ConditionKind.Switch: return $"DefineSwitch「{c.SwitchName}」が「{string.Join("」か「", c.SwitchEntries)}」のとき";
                case ConditionKind.Reverser:
                    {
                        var positions = new List<string>();
                        if ((c.Reverser & ReverserSet.Forward) != 0) positions.Add("F");
                        if ((c.Reverser & ReverserSet.Neutral) != 0) positions.Add("N");
                        if ((c.Reverser & ReverserSet.Backward) != 0) positions.Add("B");
                        return $"レバーサーが {string.Join("・", positions)} のとき";
                    }
                default: return c.Text ?? c.Kind.ToString();
            }
        }

        // ---- 灯 ----------------------------------------------------------------------------------

        /// <summary>灯の色の名前です。例:「HID (4300 K)」「#FF2A10」「ini の HeadlightColor (3400 K)」。</summary>
        public static string ColorName(LampPlan lamp)
        {
            string gain = lamp.ColorGain < 0.999f ? $"、明るさ ×{lamp.ColorGain.ToString("0.##", Inv)}" : string.Empty;
            if (float.IsNaN(lamp.Kelvin))
            {
                Vector3 c = lamp.Color;
                return $"#{Byte(c.X):X2}{Byte(c.Y):X2}{Byte(c.Z):X2}{gain}";
            }
            string kelvin = lamp.Kelvin.ToString("0", Inv) + " K";
            if (lamp.Type == LampType.Headlight && !lamp.ColorWritten) return $"BveShadow.ini の HeadlightColor ({kelvin})";
            if (Math.Abs(lamp.Kelvin - 3400) < 0.5f) return "ハロゲン (3400 K)" + gain;
            if (Math.Abs(lamp.Kelvin - 4300) < 0.5f) return "HID (4300 K)" + gain;
            if (Math.Abs(lamp.Kelvin - 5700) < 0.5f) return "LED (5700 K)" + gain;
            return kelvin + gain;
        }

        private static int Byte(float value) => (int)Math.Round(Math.Max(0, Math.Min(1, value)) * 255);

        /// <summary>灯の左右の位置です。例:「運転士から見て右 1.05 m」「左 1.05 m」「中心線の上」。</summary>
        public static string Side(float x)
        {
            if (x > 0.005f) return $"運転士から見て右 {M(x)} m";
            if (x < -0.005f) return $"運転士から見て左 {M(-x)} m";
            return "中心線の上";
        }

        /// <summary>灯の前後の位置です。例:「前の端の面の 0.62 m 奥」。</summary>
        public static string Depth(float z, LampEnd end)
        {
            string face = end == LampEnd.Rear ? "後ろの端の面" : "前の端の面";
            if (z < -0.005f) return $"{face}の {M(-z)} m 奥";
            if (z > 0.005f) return $"{face}より {M(z)} m 外";
            return face + "の上";
        }

        /// <summary>
        /// 灯を名前ごとに 1 行にします (車両の仕様 12.1)。state があれば、急行灯・標識灯・尾灯がいま点いているかを添えます。
        /// 最後に前照灯の群の光り方 (ロー・ハイの円すいと届く距離) の行を足します。
        /// </summary>
        public static List<string> DescribeLamps(VehicleLightPlan plan, VehicleLightState state)
        {
            var lines = new List<string>();
            if (plan?.Lamps is null) return lines;
            bool rearDrawn = VehicleLightOutputBuilder.RearLampsDrawable(plan.Car);
            foreach (List<int> group in LampGroups(plan.Lamps))
            {
                LampPlan first = plan.Lamps[group[0]];
                var parts = new List<string>();
                parts.Add(Positions(plan.Lamps, group));
                parts.Add(ColorName(first));
                if (first.Type == LampType.Headlight)
                {
                    if (first.Beams == BeamSet.High) parts.Add("ハイのときだけ点く");
                    else if (first.Beams == BeamSet.Low) parts.Add("ローのときだけ点く");
                    if (!IsDefaultHeadlightLit(first.Lit)) parts.Add("点くのは " + Conditions(first.Lit, plan));
                    if (!first.Shadow) parts.Add("影の中心には入れない");
                }
                else
                {
                    parts.Add($"届く距離 {first.Range.ToString("0.#", Inv)} m、光の縁 {first.OuterAngle.ToString("0", Inv)}°");
                    string lit = IsAlways(first.Lit) ? "いつも点く" : "点くのは " + Conditions(first.Lit, plan);
                    if (state != null)
                    {
                        bool any = false;
                        foreach (int index in group) if (state.IsLit(index)) any = true;
                        lit += any ? " (いまは点いています)" : " (いまは消えています)";
                    }
                    parts.Add(lit);
                    if (first.End == LampEnd.Rear)
                        parts.Add(rearDrawn
                            ? $"最後尾 ({M(plan.Car.Length)} m 後ろ)"
                            : $"最後尾 ({M(plan.Car.Length)} m 後ろ)。運転台の視点ではほとんど見えないので、描きません (編成が {VehicleLightOutputBuilder.MaxRearTrainLength.ToString("0", Inv)} m 以下のときだけ描きます)");
                }
                string implicitNote = first.Implicit ? " (BveShadow.ini の HeadlightHeight・HeadlightSpacing から作った前照灯)" : string.Empty;
                lines.Add($"Lamp「{first.Name}」 {first.Type} {group.Count} 灯{implicitNote}: {string.Join("、", parts)}");
            }
            if (plan.HeadlightCount > 0 && plan.LowBeam != null && plan.HighBeam != null)
            {
                float height = HeadlightHeight(plan.Lamps);
                lines.Add($"前照灯の光り方: ロー {Beam(plan.LowBeam, height)}、ハイ {Beam(plan.HighBeam, height)}");
            }
            return lines;
        }

        private static string Beam(BeamPlan beam, float height)
            => $"{beam.Angle.ToString("0.#", Inv)}°/{beam.Range.ToString("0", Inv)} m (光軸 {beam.PitchDegrees(height).ToString("0.##", Inv)}°)";

        private static float HeadlightHeight(LampPlan[] lamps)
        {
            double sum = 0, weight = 0;
            foreach (LampPlan lamp in lamps)
            {
                if (lamp.Type != LampType.Headlight) continue;
                double w = Math.Max(lamp.Intensity, 1e-3);
                sum += lamp.Position.Y * w;
                weight += w;
            }
            return weight > 0 ? (float)(sum / weight) : 0f;
        }

        private static bool IsAlways(ConditionSpec[] lit) => lit.Length == 0 || lit.Length == 1 && lit[0].Kind == ConditionKind.Always;

        private static bool IsDefaultHeadlightLit(ConditionSpec[] lit)
            => lit.Length == 0 || lit.Length == 1 && (lit[0].Kind == ConditionKind.Headlight || lit[0].Kind == ConditionKind.Always);

        /// <summary>灯を名前と種類と端でまとめます (Mirror の 2 灯は同じ名前)。並びは計画の順です。</summary>
        private static List<List<int>> LampGroups(LampPlan[] lamps)
        {
            var groups = new List<List<int>>();
            for (int i = 0; i < lamps.Length; i++)
            {
                LampPlan lamp = lamps[i];
                List<int> group = null;
                foreach (List<int> g in groups)
                {
                    LampPlan head = lamps[g[0]];
                    if (string.Equals(head.Name, lamp.Name, StringComparison.OrdinalIgnoreCase) && head.Type == lamp.Type && head.End == lamp.End) group = g;
                }
                if (group is null)
                {
                    group = new List<int>();
                    groups.Add(group);
                }
                group.Add(i);
            }
            return groups;
        }

        private static string Positions(LampPlan[] lamps, List<int> group)
        {
            LampPlan a = lamps[group[0]];
            // Mirror の 2 灯は「右 1.05 m と左 1.05 m」と 1 つにまとめます。
            if (group.Count == 2)
            {
                LampPlan b = lamps[group[1]];
                if (Math.Abs(a.Position.X + b.Position.X) < 0.005f && Math.Abs(a.Position.Y - b.Position.Y) < 0.005f && Math.Abs(a.Position.Z - b.Position.Z) < 0.005f
                    && Math.Abs(a.Position.X) >= 0.005f)
                {
                    float x = Math.Abs(a.Position.X);
                    return $"運転士から見て右 {M(x)} m と左 {M(x)} m、高さ {M(a.Position.Y)} m、{Depth(a.Position.Z, a.End)}";
                }
            }
            var parts = new List<string>();
            foreach (int index in group)
            {
                LampPlan lamp = lamps[index];
                parts.Add($"{Side(lamp.Position.X)}・高さ {M(lamp.Position.Y)} m・{Depth(lamp.Position.Z, lamp.End)}");
            }
            return string.Join(" と ", parts);
        }

        /// <summary>
        /// 正面から見た灯の並びです (車両の仕様 12.1)。高さごとに 1 行で、見る人の左から右へ並べます。
        /// 正面から見る人には、運転士から見て右 (+x) が左に見えます。後ろの端の灯は、後ろから見た並びとして別に書きます。
        /// </summary>
        public static List<string> FrontView(VehicleLightPlan plan)
        {
            var lines = new List<string>();
            if (plan?.Lamps is null || plan.Lamps.Length == 0) return lines;
            AddView(lines, plan.Lamps, LampEnd.Front, "正面から見た灯の並び (見る人の左から右へ。見る人の左が、運転士から見て右 (x が +) です):");
            AddView(lines, plan.Lamps, LampEnd.Rear, "後ろから見た灯の並び (最後尾。見る人の左が、後ろの端から外を向いて右 (x が +) です):");
            return lines;
        }

        private static void AddView(List<string> lines, LampPlan[] lamps, LampEnd end, string title)
        {
            var rows = new SortedDictionary<int, List<LampPlan>>();
            foreach (LampPlan lamp in lamps)
            {
                if (lamp.End != end) continue;
                // 高さは 5 cm ごとにそろえて、同じ行に並べます。
                int key = -(int)Math.Round(lamp.Position.Y * 20);
                if (!rows.TryGetValue(key, out List<LampPlan> row)) rows.Add(key, row = new List<LampPlan>());
                row.Add(lamp);
            }
            if (rows.Count == 0) return;
            lines.Add(title);
            foreach (KeyValuePair<int, List<LampPlan>> row in rows)
            {
                List<LampPlan> items = row.Value;
                items.Sort((p, q) => q.Position.X.CompareTo(p.Position.X));
                var tokens = new List<string>();
                foreach (LampPlan lamp in items)
                {
                    string x = lamp.Position.X >= 0 ? "+" + M(lamp.Position.X) : "-" + M(-lamp.Position.X);
                    tokens.Add($"{Symbol(lamp.Type)} {lamp.Name} x{x}");
                }
                lines.Add($"  高さ {M(items[0].Position.Y)} m: {string.Join("   ", tokens)}");
            }
            lines.Add("  (◎ 前照灯、○ 急行灯・標識灯、● 尾灯)");
        }

        private static string Symbol(LampType type) => type == LampType.Headlight ? "◎" : type == LampType.Marker ? "○" : "●";

        // ---- 運転台の光の絵 ----------------------------------------------------------------------

        /// <summary>Replaces の組が隠す時機の言葉です。</summary>
        public static string FollowsName(ReplacesKind kind)
        {
            switch (kind)
            {
                case ReplacesKind.Headlight: return "前照灯を描いている間";
                case ReplacesKind.Marker: return "急行灯・標識灯を描いている間";
                case ReplacesKind.Tail: return "尾灯を描いている間";
                default: return "BveShadow が効いている間";
            }
        }

        /// <summary>
        /// HidePanel ごとの結果の行です (車両の仕様 12.1)。例:
        /// 「HidePanel「前照灯の光の絵」(V2、前照灯を描いている間) → panelA.txt:116 Element 10 DigitalNumber ats45 hdlight2.png (100%)」。
        /// 前の HidePanel と同じ部品は「重なりは 1 つに数えます」と添え、同じ Subject で残した部品も並べます。最後に組ごとの数の行を足します。
        /// </summary>
        public static List<string> DescribeHidePanels(HidePanelTable table, PanelFile file, PanelMatch match, Func<string, ImageSize> sizeOf)
        {
            var lines = new List<string>();
            if (table is null || table.Results.Length == 0) return lines;
            if (sizeOf is null) sizeOf = new ImageHeader.Cache().SizeOf;
            var listed = new HashSet<string>(StringComparer.Ordinal);
            foreach (HidePanelResult result in table.Results)
            {
                if (result?.Plan is null) continue;
                string layer = VehicleProfileCompiler.LayerName(result.Plan.Layer);
                if (!result.Used)
                {
                    lines.Add($"HidePanel「{result.Plan.Name}」({layer}): 使いません。{result.Reason}");
                    continue;
                }
                lines.Add($"HidePanel「{result.Plan.Name}」({layer}、{FollowsName(result.Follows)}) → 部品 {result.Hits.Count} 個:");
                var hitSections = new HashSet<PanelSection>();
                foreach (HidePanelHit hit in result.Hits)
                {
                    if (hit.Section != null) hitSections.Add(hit.Section);
                    string key = hit.Section != null ? "s" + hit.Section.Index : "e" + hit.Element;
                    string again = listed.Add(key) ? string.Empty : " (前の HidePanel と同じ部品です。重なりは 1 つに数えます)";
                    lines.Add("  " + DescribeHit(hit, file, match, sizeOf) + again);
                }
                List<PanelSection> kept = KeptSections(result, file, hitSections);
                if (kept.Count > 0)
                {
                    var names = new List<string>();
                    foreach (PanelSection section in kept)
                    {
                        if (names.Count >= MaxListed) break;
                        names.Add(DescribeSection(section, file, match, sizeOf));
                    }
                    lines.Add("  残した同じ Subject の部品: " + string.Join("、", names));
                }
            }
            foreach (HideGroup group in table.Groups)
                lines.Add($"隠す部品 {group.Elements.Length} 個 ({FollowsName(group.Replaces)}{(group.FromPreset ? "。同梱のプリセットの分で、VehiclePanelHide = auto のときだけ" : string.Empty)})");
            return lines;
        }

        /// <summary>HidePanel の Subject と同じ Subject なのに、隠さなかった節です (表示灯など)。Subject を書いていなければ空です。</summary>
        private static List<PanelSection> KeptSections(HidePanelResult result, PanelFile file, HashSet<PanelSection> hits)
        {
            var kept = new List<PanelSection>();
            if (file is null || result.Plan.Subjects.Length == 0) return kept;
            var subjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string subject in result.Plan.Subjects)
                if (PanelSubject.TryParse(subject, out string name, out int index)) subjects.Add(name + index.ToString(Inv));
            foreach (PanelSection section in file.Elements)
            {
                if (!section.CreatesElement || hits.Contains(section) || section.Subject is null) continue;
                if (subjects.Contains(section.SubjectName + section.SubjectIndex.ToString(Inv))) kept.Add(section);
            }
            return kept;
        }

        /// <summary>当たった部品 1 つの短い形です。例:「panelA.txt:116 Element 10 DigitalNumber ats45 hdlight2.png (100%)」。</summary>
        public static string DescribeHit(HidePanelHit hit, PanelFile file, PanelMatch match, Func<string, ImageSize> sizeOf)
        {
            if (hit.Section != null) return DescribeSection(hit.Section, file, match, sizeOf);
            PanelElementInfo info = match != null && hit.Element >= 0 && hit.Element < match.Elements.Count ? match.Elements[hit.Element] : null;
            return info is null ? $"部品 {hit.Element}" : $"部品 {hit.Element} ({info.Describe()}、パネルファイルの節と結び付きません)";
        }

        private static string DescribeSection(PanelSection section, PanelFile file, PanelMatch match, Func<string, ImageSize> sizeOf)
        {
            PanelElementInfo info = InfoOf(section, match);
            double share = HidePanelResolver.CoverageOf(section, info, file, sizeOf);
            string name = PanelSection.FileNameOf(file?.Path) ?? "パネル";
            string image = ShownImageName(section, sizeOf) ?? "画像なし";
            return $"{name}:{section.HeaderLine} Element {section.Element} {section.Name} {section.Subject ?? "-"} {image} ({Percent(share)}%)";
        }

        private static PanelElementInfo InfoOf(PanelSection section, PanelMatch match)
        {
            if (match is null) return null;
            int element = match.ElementOf(section);
            return element >= 0 && element < match.Elements.Count ? match.Elements[element] : null;
        }

        /// <summary>
        /// ログと下書きに出す画像の名前です。昼の画像が小さな透明の絵 (null.png など、夜だけ光る型) なら夜の画像の名前にします。
        /// 大きさが分からなければ、昼の画像 (無ければ夜の画像) の名前です。
        /// </summary>
        public static string ShownImageName(PanelSection section, Func<string, ImageSize> sizeOf)
        {
            string day = PanelSection.FileNameOf(section.DaytimeImage);
            string night = PanelSection.FileNameOf(section.NighttimeImage);
            if (day is null || night is null || sizeOf is null) return day ?? night;
            ImageSize daySize = sizeOf(section.DaytimeImagePath);
            ImageSize nightSize = sizeOf(section.NighttimeImagePath);
            if (daySize.IsKnown && nightSize.IsKnown && (double)nightSize.Width * nightSize.Height > 16.0 * daySize.Width * daySize.Height) return night;
            return day;
        }

        // ---- VehicleDebug: パネルの部品の表 (CSV) ---------------------------------------------------

        /// <summary>CSV の見出しの行です。</summary>
        public const string PanelCsvHeader = "line,element,section,subject,day_image,night_image,frame_size,coverage,layer,location,bve_element,hidden,hide_panel,comment,candidate";

        /// <summary>
        /// パネルの部品の表 (車両の仕様 12.2) を CSV にします。1 行が 1 つの節です (最後に、どの節とも結べなかった BVE の部品を足します)。
        /// 列は、行、Element、節、Subject、昼の画像、夜の画像、1 コマの大きさ、[This] に占める割合 [%]、Layer、Location、BVE の部品と結べたか、
        /// 隠すか (隠す時機)、効いた HidePanel (名前とファイル:行)、節の直前のコメント、見せかけの光の候補の印です。
        /// match は BVE の外では null で、結べたかの列は空です。
        /// </summary>
        public static string PanelCsv(PanelFile file, PanelMatch match, HidePanelTable table, Func<string, ImageSize> sizeOf)
        {
            var csv = new StringBuilder();
            csv.AppendLine(PanelCsvHeader);
            if (file is null) return csv.ToString();
            if (sizeOf is null) sizeOf = new ImageHeader.Cache().SizeOf;
            bool hasElements = match != null && match.Elements.Count > 0;
            foreach (PanelSection section in file.Sections)
            {
                PanelElementInfo info = InfoOf(section, match);
                double share = section.Kind == PanelSectionKind.This ? double.NaN : HidePanelResolver.CoverageOf(section, info, file, sizeOf);
                string bound = !hasElements ? string.Empty
                    : match.ElementOf(section) >= 0 ? "yes"
                    : section.CreatesElement ? "no"
                    : string.Empty;
                HiddenBy(table, section, -1, out string hidden, out string sources);
                csv.AppendLine(string.Join(",",
                    $"{section.HeaderLine}-{section.EndLine}",
                    section.Kind == PanelSectionKind.This ? "This" : section.Element.ToString(Inv),
                    Csv(section.Name),
                    Csv(section.Subject),
                    Csv(section.DaytimeImage),
                    Csv(section.NighttimeImage),
                    FrameSize(section, sizeOf),
                    double.IsNaN(share) ? string.Empty : share.ToString("0.##", Inv),
                    section.Layer.ToString(Inv),
                    section.HasLocation ? $"{section.X} {section.Y}" : string.Empty,
                    bound,
                    Csv(hidden),
                    Csv(sources),
                    Csv(section.Comment),
                    Csv(CandidateMark(section, share))));
            }
            if (hasElements)
                foreach (int element in match.UnmatchedElements)
                {
                    PanelElementInfo info = match.Elements[element];
                    if (info is null) continue;
                    HiddenBy(table, null, element, out string hidden, out string sources);
                    csv.AppendLine(string.Join(",",
                        string.Empty, string.Empty,
                        Csv(info.Kind.HasValue ? info.Kind.Value.ToString() : "?"),
                        Csv(info.IsAts ? "ats" + info.SubjectIndex.ToString(Inv) : info.SubjectArray.ToString()),
                        Csv(info.DaytimeImagePath), Csv(info.NighttimeImagePath),
                        info.Width > 0 && info.Height > 0 ? $"{info.Width}x{info.Height}" : string.Empty,
                        string.Empty,
                        info.Layer.ToString(Inv),
                        info.HasLocation ? $"{info.X} {info.Y}" : string.Empty,
                        "yes (パネルファイルの節と結び付きません)",
                        Csv(hidden), Csv(sources), string.Empty, string.Empty));
                }
            return csv.ToString();
        }

        /// <summary>その節 (か部品) を隠す組と、当てた HidePanel (名前とファイル:行) です。</summary>
        private static void HiddenBy(HidePanelTable table, PanelSection section, int element, out string hidden, out string sources)
        {
            var kinds = new List<string>();
            var names = new List<string>();
            if (table != null)
                foreach (HidePanelResult result in table.Results)
                {
                    if (result?.Plan is null || !result.Used) continue;
                    bool hit = false;
                    foreach (HidePanelHit h in result.Hits)
                        if (section != null ? ReferenceEquals(h.Section, section) : h.Section is null && h.Element == element) hit = true;
                    if (!hit) continue;
                    string kind = result.Follows + (result.Plan.Layer == VehicleLayer.V0Preset ? " (プリセット)" : string.Empty);
                    if (!kinds.Contains(kind)) kinds.Add(kind);
                    names.Add($"{result.Plan.Name} ({PanelSection.FileNameOf(result.Plan.File) ?? "?"}:{result.Plan.Line})");
                }
            hidden = string.Join(" ", kinds);
            sources = string.Join(" / ", names);
        }

        /// <summary>1 コマの大きさです (昼と夜の大きい方。DigitalNumber は幅 × Interval)。分からなければ空です。</summary>
        private static string FrameSize(PanelSection section, Func<string, ImageSize> sizeOf)
        {
            ImageSize best = ImageSize.Unknown;
            foreach (string path in new[] { section.DaytimeImagePath, section.NighttimeImagePath })
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                ImageSize size = sizeOf(path);
                if (!size.IsKnown) continue;
                if (section.Kind == PanelSectionKind.DigitalNumber && section.Interval > 0) size.Height = Math.Min(size.Height, section.Interval);
                if ((double)size.Width * size.Height > (double)best.Width * best.Height) best = size;
            }
            return best.IsKnown ? $"{best.Width}x{best.Height}" : string.Empty;
        }

        /// <summary>
        /// 見せかけの光の候補かどうかの印です (車両の仕様 12.2)。Subject が atsN で、PilotLamp か DigitalNumber で、1 コマが画面の 25% 以上を覆う節です。
        /// 名前 (light・beam・head・lamp) は理由として添えるだけで、候補かどうかには使いません。
        /// </summary>
        public static bool IsCandidate(PanelSection section, double share)
            => section.IsAts && (section.Kind == PanelSectionKind.PilotLamp || section.Kind == PanelSectionKind.DigitalNumber)
                && !double.IsNaN(share) && share + 1e-9 >= CandidateCoverage;

        /// <summary>候補には入れないが、名前が光の絵らしい ats の絵かどうかです (画面の 5% 以上を覆う PilotLamp か DigitalNumber で、画像の名前に light などを含む)。</summary>
        private static bool LooksNamedLikeLight(PanelSection section, double share)
        {
            if (!section.IsAts || section.Kind != PanelSectionKind.PilotLamp && section.Kind != PanelSectionKind.DigitalNumber) return false;
            if (double.IsNaN(share) || share < 5) return false;
            string name = (PanelSection.FileNameOf(section.DaytimeImage) + " " + PanelSection.FileNameOf(section.NighttimeImage)).ToLowerInvariant();
            foreach (string word in LightWords)
                if (name.IndexOf(word, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        private static string CandidateMark(PanelSection section, double share)
        {
            if (!IsCandidate(section, share)) return LooksNamedLikeLight(section, share) ? $"名前だけ (画面の {CandidateCoverage.ToString("0", Inv)}% 未満)" : string.Empty;
            string name = (PanelSection.FileNameOf(section.DaytimeImage) + " " + PanelSection.FileNameOf(section.NighttimeImage)).ToLowerInvariant();
            foreach (string word in LightWords)
                if (name.IndexOf(word, StringComparison.Ordinal) >= 0) return $"候補 (画像の名前に {word})";
            return "候補";
        }

        private static string Csv(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (value.IndexOf(',') < 0 && value.IndexOf('"') < 0 && value.IndexOf('\n') < 0 && value.IndexOf('\r') < 0) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        // ---- VehicleDebug: 下書き -----------------------------------------------------------------

        /// <summary>
        /// 指定もプリセットも当たらない車両の下書きです (車両の仕様 12.2)。Target (車両ファイルのパスの末尾 3 段) と、見せかけの光の候補ごとに
        /// コメントアウトした HeadlightState と HidePanel を書き、節の直前のコメントを横に写します。どちらがハイかは自動では決めません
        /// (同じプラグインでも作者で番号の意味が逆の例があるため)。nearMisses (確かめていない版のプリセット) があれば、プリセットと同じ形も書きます。
        /// </summary>
        public static string Draft(VehicleIdentity identity, PanelFile file, PanelMatch match, Func<string, ImageSize> sizeOf,
            IReadOnlyList<PresetNearMiss> nearMisses, DateTime now)
        {
            if (sizeOf is null) sizeOf = new ImageHeader.Cache().SizeOf;
            var text = new StringBuilder();
            string vehicleName = AtsModuleInfo.SafeFileName(identity?.VehiclePath) ?? "車両";
            text.AppendLine("// =====================================================================");
            text.AppendLine($"//  {vehicleName} の灯火の指定の下書き (BveShadow が VehicleDebug = true で書きました。{now.ToString("yyyy-MM-dd HH:mm", Inv)})");
            text.AppendLine($"//  車両: {identity?.VehiclePath ?? "(分かりません)"}");
            text.AppendLine($"//  パネル: {identity?.PanelPath ?? "(分かりません)"}");
            text.AppendLine($"//  ATS: {identity?.AtsPath ?? "(ありません)"}{(identity != null && identity.AtsModules.Count > 0 ? " (モジュール: " + identity.DescribeModules() + ")" : string.Empty)}");
            text.AppendLine("//  使い方: このファイルを <拡張>\\BveShadow.Vehicles\\ に写し、使う行の // を外して直します。");
            text.AppendLine("//  ハイとローのどちらの番号かは、自動では決めていません。節の直前のコメントと、BveShadow.log の");
            text.AppendLine("//  「押した ATS キーと変わったパネルの番号」の行を見て決めます。書き方は docs/vehicle-syntax.md です。");
            text.AppendLine("// =====================================================================");
            text.AppendLine();
            text.AppendLine("PluginHeader{");
            text.AppendLine("    BveShadowVersion = 1.00;");
            text.AppendLine("    PluginType = Vehicle;");
            text.AppendLine($"    PluginName = \"{Quote(vehicleName)} の灯火 (下書き)\";");
            text.AppendLine("}");
            text.AppendLine();
            string tail = PathTail(identity?.VehiclePath, 3);
            text.AppendLine("Target{");
            text.AppendLine(tail is null ? "    // Vehicle = \"作者のフォルダー\\車両のフォルダー\\*.txt\";   // 車両ファイルのパスが分からなかったので、書いてください" : $"    Vehicle = \"{Quote(tail)}\";   // 同じフォルダーのほかの車両にも当てるなら、ファイル名を * にします");
            text.AppendLine("}");
            text.AppendLine();

            if (nearMisses != null)
                foreach (PresetNearMiss miss in nearMisses) AppendNearMiss(text, miss);

            var candidates = new List<KeyValuePair<PanelSection, double>>();
            // 25% に届かなくても、名前で光の絵らしい ats の大きめの絵 (タイルに分けた光の絵など) は、別に並べます (自動では候補にしません)。
            var named = new List<KeyValuePair<PanelSection, double>>();
            if (file != null)
                foreach (PanelSection section in file.Elements)
                {
                    if (!section.CreatesElement) continue;
                    double share = HidePanelResolver.CoverageOf(section, InfoOf(section, match), file, sizeOf);
                    if (IsCandidate(section, share)) candidates.Add(new KeyValuePair<PanelSection, double>(section, share));
                    else if (LooksNamedLikeLight(section, share)) named.Add(new KeyValuePair<PanelSection, double>(section, share));
                }

            if (file is null)
            {
                text.AppendLine("// パネルファイルを読めなかったので、見せかけの光の候補は探していません。");
            }
            else if (candidates.Count == 0)
            {
                text.AppendLine($"// 見せかけの光の候補は見つかりませんでした (Subject が atsN で、画面の {CandidateCoverage.ToString("0", Inv)}% 以上を覆う PilotLamp か DigitalNumber はありません)。");
                text.AppendLine("// 小さな絵を並べた光や、名前で分かる光の絵があれば、HidePanel に Image か Element で書きます。");
            }
            else
            {
                AppendCandidates(text, candidates, file, sizeOf);
            }
            if (named.Count > 0)
            {
                text.AppendLine();
                text.AppendLine($"// 名前が光の絵らしいものの、画面の {CandidateCoverage.ToString("0", Inv)}% に届かないので候補に入れなかった絵です。");
                text.AppendLine("// 1 枚に収まらない光の絵をいくつかに分けて並べたパネルなら、HidePanel に Subject と Image を書けば隠せます (Subject だけでは隠れません)。");
                foreach (KeyValuePair<PanelSection, double> item in named)
                {
                    PanelSection section = item.Key;
                    string comment = section.Comment.Length > 0 ? "   コメント: " + section.Comment : string.Empty;
                    text.AppendLine($"//   {section.HeaderLine} 行目 Element {section.Element} [{section.Name}] {section.Subject} {ShownImageName(section, sizeOf)} (画面の {Percent(item.Value)}%){comment}");
                }
            }

            text.AppendLine();
            text.AppendLine("// 前照灯の位置です。測って書きます (前の端の面・車体の中心線・レール面から [m]。x は運転士から見て右が +)。");
            text.AppendLine("// Lamp \"前照灯\"{");
            text.AppendLine("//     Type = Headlight;");
            text.AppendLine("//     Position = 1.00, 3.30, -0.30;");
            text.AppendLine("//     Mirror = yes;");
            text.AppendLine("// }");
            return text.ToString();
        }

        private static void AppendCandidates(StringBuilder text, List<KeyValuePair<PanelSection, double>> candidates, PanelFile file, Func<string, ImageSize> sizeOf)
        {
            text.AppendLine($"// 見せかけの光の候補 (Subject が atsN で、画面の {CandidateCoverage.ToString("0", Inv)}% 以上を覆う PilotLamp か DigitalNumber) です。");
            var subjects = new List<int>();
            var images = new List<string>();
            foreach (KeyValuePair<PanelSection, double> candidate in candidates)
            {
                PanelSection section = candidate.Key;
                string comment = section.Comment.Length > 0 ? "   コメント: " + section.Comment : string.Empty;
                text.AppendLine($"//   {section.HeaderLine} 行目 Element {section.Element} [{section.Name}] {section.Subject} {ShownImageName(section, sizeOf)} (画面の {Percent(candidate.Value)}%){comment}");
                if (!subjects.Contains(section.SubjectIndex)) subjects.Add(section.SubjectIndex);
                string image = ShownImageName(section, sizeOf);
                if (image != null && !images.Contains(image)) images.Add(image);
            }
            text.AppendLine();

            // 1 つの番号の DigitalNumber なら、コマの番号がビームです。番号が 2 つなら、ふつうはローとハイの 2 つの真偽です。
            bool digital = subjects.Count == 1 && candidates[0].Key.Kind == PanelSectionKind.DigitalNumber;
            text.AppendLine("// 前照灯の状態です。キーを押してパネルの値を確かめ、ローとハイを書きます。");
            text.AppendLine("// HeadlightState{");
            if (digital)
            {
                text.AppendLine($"//     Subject = ats{subjects[0]};");
                text.AppendLine("//     Low = 0;          // コマ 0 と 1 のどちらがローかは、絵とログで確かめます");
                text.AppendLine("//     High = 1;");
            }
            else
            {
                foreach (int subject in subjects)
                {
                    string where = string.Empty;
                    foreach (KeyValuePair<PanelSection, double> candidate in candidates)
                        if (candidate.Key.SubjectIndex == subject && where.Length == 0)
                            where = $"   // {candidate.Key.HeaderLine} 行目{(candidate.Key.Comment.Length > 0 ? " " + candidate.Key.Comment : string.Empty)}";
                    text.AppendLine($"//     Low = ats{subject};{where}   (ハイなら High = ats{subject}; にします)");
                }
                text.AppendLine("//     Default = Off;    // どれも 0 なら消灯です。消灯の状態が無いプラグインなら、この行を消します");
            }
            text.AppendLine("// }");
            text.AppendLine();
            text.AppendLine("// 運転台の光の絵です。BveShadow が前照灯を描いている間だけ隠します。");
            text.AppendLine("// HidePanel \"前照灯の光の絵\"{");
            var subjectNames = new List<string>();
            foreach (int subject in subjects) subjectNames.Add("ats" + subject.ToString(Inv));
            text.AppendLine($"//     Subject = {string.Join(", ", subjectNames)};");
            var quoted = new List<string>();
            foreach (string image in images) quoted.Add("\"" + Quote(image) + "\"");
            text.AppendLine($"//     Image = {string.Join(", ", quoted)};");
            text.AppendLine("// }");
        }

        /// <summary>確かめていない版のプリセットと同じ形の HeadlightState と HidePanel を、コメントアウトして書きます。</summary>
        private static void AppendNearMiss(StringBuilder text, PresetNearMiss miss)
        {
            text.AppendLine("// " + DescribeNearMiss(miss));
            text.AppendLine($"// プリセット {miss.File.FileName} と同じ形です。番号の意味が同じと確かめたら、// を外します。");
            foreach (HeadlightStateSpec state in miss.File.States)
            {
                text.AppendLine("// HeadlightState{");
                if (state.Subject.HasValue) text.AppendLine($"//     Subject = ats{state.Subject.Value};");
                AppendConditions(text, "On", state.On);
                AppendConditions(text, "Off", state.Off);
                AppendConditions(text, "Low", state.Low);
                AppendConditions(text, "High", state.High);
                if (state.Default.HasValue) text.AppendLine($"//     Default = {state.Default.Value};");
                if (state.PowerKey.HasValue) text.AppendLine($"//     PowerKey = {KeyLetter(state.PowerKey.Value)};");
                if (state.BeamKey.HasValue) text.AppendLine($"//     BeamKey = {KeyLetter(state.BeamKey.Value)};");
                text.AppendLine("// }");
            }
            foreach (HidePanelSpec hide in miss.File.HidePanels)
            {
                text.AppendLine($"// HidePanel \"{Quote(hide.Name)}\"{{");
                if (hide.Subjects != null) text.AppendLine($"//     Subject = {string.Join(", ", hide.Subjects)};");
                if (hide.Kinds != null)
                {
                    var kinds = new List<string>();
                    foreach (PanelElementKind kind in hide.Kinds) kinds.Add(kind.ToString());
                    text.AppendLine($"//     Kind = {string.Join(", ", kinds)};");
                }
                if (hide.Coverage.HasValue) text.AppendLine($"//     Coverage = {hide.Coverage.Value.ToString("0.##", Inv)};");
                text.AppendLine("// }");
            }
            text.AppendLine();
        }

        private static void AppendConditions(StringBuilder text, string field, List<ConditionSpec> conditions)
        {
            if (conditions is null) return;
            foreach (ConditionSpec c in conditions) text.AppendLine($"//     {field} = {c.Text};");
        }

        private static string KeyLetter(int key)
            => key >= 0 && key < VehicleProfileCompiler.AtsKeyNames.Length ? VehicleProfileCompiler.AtsKeyNames[key] : key.ToString(Inv);

        /// <summary>文字列の中に書けない " を、似た全角の字にします (指定のファイルの文字列にはエスケープが無いため)。</summary>
        private static string Quote(string value) => (value ?? string.Empty).Replace('"', '”');

        // ---- 調査データ (scene.txt) -------------------------------------------------------------

        /// <summary>
        /// scene.txt に書く「車両の灯火」の節です (車両の仕様 12.2)。前照灯の状態と出どころ、点いている灯の数、描いたにじみの数、
        /// 隠している部品の数と隠し方、VehicleOrigin の出どころを書きます。plan が null なら、車両の指定を読んでいないことだけを書きます。
        /// </summary>
        public static string DescribeCapture(VehicleLightPlan plan, VehicleLightState state, VehicleLightOutput output, VehicleOrigin origin, string originMode,
            int glowsDrawn, int hiddenElements, string hideMethod, string headlightSource, string notUsedReason)
        {
            var text = new StringBuilder();
            text.AppendLine("車両の灯火 (車両の仕様 12.2):");
            if (plan is null || state is null)
            {
                text.AppendLine("  " + (notUsedReason ?? "このシナリオでは車両の灯火の指定を読んでいません。"));
                return text.ToString();
            }
            var files = new List<string>();
            foreach (VehicleFileMatch match in plan.Files)
                if (match.Matched) files.Add($"[{VehicleProfileCompiler.LayerName(match.File.Layer)}] {match.File.FileName}");
            text.AppendLine("  使うファイル: " + (files.Count == 0 ? "なし (今までどおり ini の前照灯 2 灯)" : string.Join("、", files)));
            if (notUsedReason != null) text.AppendLine("  " + notUsedReason);

            string decider;
            switch (state.Decider)
            {
                case HeadlightDecider.VehiclePanel: decider = "車両の " + (headlightSource ?? "条件"); break;
                case HeadlightDecider.VehicleKeys: decider = "車両のキー " + (headlightSource ?? string.Empty); break;
                case HeadlightDecider.Pinned: decider = "一時停止の画面で固定"; break;
                default: decider = "BveShadow の切り替え"; break;
            }
            string unknown = state.Unknown == HeadlightUnknown.NoPanel ? " (パネルの値がありません)"
                : state.Unknown == HeadlightUnknown.WaitingForValue ? " (ConfirmFirst で値を待っています)"
                : string.Empty;
            text.AppendLine($"  前照灯の状態: {ModeName(state.Headlight)} ({decider}){unknown}");
            int headLit = 0, glowLit = 0;
            LampPlan[] lamps = plan.Lamps ?? new LampPlan[0];
            for (int i = 0; i < lamps.Length; i++)
            {
                if (!state.IsLit(i)) continue;
                if (lamps[i].Type == LampType.Headlight) headLit++;
                else glowLit++;
            }
            text.AppendLine($"  点いている灯: 前照灯 {headLit} 灯 (描くのは {(output.Active ? output.HeadCount : 0)} 灯にまとめたもの)、急行灯・標識灯・尾灯 {glowLit} 灯 (このフレームで描いたにじみ {glowsDrawn} 灯)");
            text.AppendLine($"  運転台の光の絵: 隠している部品 {hiddenElements} 個 ({hideMethod ?? "隠しません"})");
            text.AppendLine("  灯の原点: " + origin.Describe(originMode));
            return text.ToString();
        }
    }
}
