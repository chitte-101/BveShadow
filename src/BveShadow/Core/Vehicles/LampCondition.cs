using System.Collections.Generic;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// 条件を評価するときの、そのフレームの値です (車両の仕様 5.7)。毎フレーム値を入れ直す構造体で、配列は参照を持つだけです。
    /// </summary>
    public struct ConditionContext
    {
        /// <summary>
        /// ATS プラグインのパネルの値 (PanelArray) です。プラグインが読み込まれていないか配列が無ければ null で、
        /// そのあいだ atsN の条件は「分からない」ので、どれも偽です。
        /// </summary>
        public int[] Panel;

        /// <summary>DefineSwitch ごとの今の Entry の番号 (VehicleLightPlan.Switches の順) です。</summary>
        public int[] Switches;

        /// <summary>BVE のレバーサーの位置です (F・N・B のどれか 1 つ)。分からなければ None で、Reverser の条件は偽です。</summary>
        public ReverserSet Reverser;

        /// <summary>前照灯の状態です (Lit の Headlight・Low・High に使います)。</summary>
        public HeadlightMode Headlight;
    }

    /// <summary>
    /// 毎フレーム評価する条件の 1 つです (車両の仕様 9.1)。読み込み時の ConditionSpec を、種類・番号・値の範囲だけの形に直したものです。
    /// 評価は整数を比べるだけで、確保しません。同じ欄に並べた条件は「または」です (Any)。
    /// </summary>
    public readonly struct LampCondition
    {
        private static readonly IntRange[] NoValues = new IntRange[0];
        private static readonly int[] NoEntries = new int[0];

        /// <summary>条件が 1 つも無い並びです (書いていない欄)。</summary>
        public static readonly LampCondition[] None = new LampCondition[0];

        /// <summary>いつも偽の条件です。</summary>
        public static readonly LampCondition Never = new LampCondition(ConditionKind.Never, -1, null, -1, null, ReverserSet.None, "Never");

        public LampCondition(ConditionKind kind, int panelIndex, IntRange[] values, int switchIndex, int[] entries, ReverserSet reverser, string text)
        {
            Kind = kind;
            PanelIndex = panelIndex;
            Values = values ?? NoValues;
            SwitchIndex = switchIndex;
            Entries = entries ?? NoEntries;
            Reverser = reverser;
            Text = text;
        }

        public ConditionKind Kind { get; }

        /// <summary>パネルの番号 (atsN の N) です。Panel のときだけ使います。</summary>
        public int PanelIndex { get; }

        /// <summary>比べる値の範囲です。Panel で空なら「0 でない」です。書き換えないでください。</summary>
        public IntRange[] Values { get; }

        /// <summary>DefineSwitch の番号です (Switch のとき)。</summary>
        public int SwitchIndex { get; }

        /// <summary>当たりにする Entry の番号です (Switch のとき。どれかなら真)。書き換えないでください。</summary>
        public int[] Entries { get; }

        /// <summary>真にするレバーサーの位置です (Reverser のとき)。</summary>
        public ReverserSet Reverser { get; }

        /// <summary>書いたとおりの形です (ログに出すため)。</summary>
        public string Text { get; }

        /// <summary>パネルの値を読む条件かどうかです。</summary>
        public bool ReadsPanel => Kind == ConditionKind.Panel;

        /// <summary>
        /// 読み込み時の条件を直します。数だけの条件 (SubjectValue) は計画が Panel に直しているはずなので、ここに残っていれば偽にします。
        /// 番号の決まっていないスイッチの条件も偽です。
        /// </summary>
        public static LampCondition From(ConditionSpec spec)
        {
            if (spec is null) return Never;
            ConditionKind kind = spec.Kind;
            if (kind == ConditionKind.SubjectValue || (kind == ConditionKind.Switch && spec.SwitchIndex < 0)) kind = ConditionKind.Never;
            return new LampCondition(
                kind,
                spec.PanelIndex,
                spec.Values is null ? null : (IntRange[])spec.Values.Clone(),
                spec.SwitchIndex,
                spec.EntryIndices is null ? null : (int[])spec.EntryIndices.Clone(),
                spec.Reverser,
                spec.Text);
        }

        /// <summary>読み込み時の条件の並びを直します。null の要素 (使えなかった条件) は飛ばします。並びが null か空なら None です。</summary>
        public static LampCondition[] FromList(IReadOnlyList<ConditionSpec> specs)
        {
            if (specs is null || specs.Count == 0) return None;
            var list = new List<LampCondition>(specs.Count);
            foreach (ConditionSpec spec in specs)
                if (spec != null) list.Add(From(spec));
            return list.Count == 0 ? None : list.ToArray();
        }

        /// <summary>
        /// 条件が真かどうかです。パネルの値が分からない (Panel が null) か、番号が配列の外なら、atsN の条件は偽です。確保しません。
        /// </summary>
        public bool IsTrue(in ConditionContext context)
        {
            switch (Kind)
            {
                case ConditionKind.Always: return true;
                case ConditionKind.Headlight: return context.Headlight != HeadlightMode.Off;
                case ConditionKind.Low: return context.Headlight == HeadlightMode.Low;
                case ConditionKind.High: return context.Headlight == HeadlightMode.High;
                case ConditionKind.Panel:
                    {
                        int[] panel = context.Panel;
                        if (panel is null || PanelIndex < 0 || PanelIndex >= panel.Length) return false;
                        return Matches(panel[PanelIndex]);
                    }
                case ConditionKind.Switch:
                    {
                        int[] switches = context.Switches;
                        if (switches is null || SwitchIndex < 0 || SwitchIndex >= switches.Length) return false;
                        int value = switches[SwitchIndex];
                        int[] entries = Entries;
                        if (entries is null) return false;
                        for (int i = 0; i < entries.Length; i++)
                            if (entries[i] == value) return true;
                        return false;
                    }
                case ConditionKind.Reverser: return (Reverser & context.Reverser) != 0;
                default: return false;
            }
        }

        /// <summary>パネルの値 value がこの条件に当たるかです。値の範囲が無ければ「0 でない」です。</summary>
        public bool Matches(int value)
        {
            IntRange[] values = Values;
            if (values is null || values.Length == 0) return value != 0;
            for (int i = 0; i < values.Length; i++)
                if (values[i].Contains(value)) return true;
            return false;
        }

        /// <summary>並びのどれかが真かどうかです (同じ欄に並べた条件は「または」)。空の並びは偽です。確保しません。</summary>
        public static bool Any(LampCondition[] conditions, in ConditionContext context)
        {
            if (conditions is null) return false;
            for (int i = 0; i < conditions.Length; i++)
                if (conditions[i].IsTrue(in context)) return true;
            return false;
        }

        /// <summary>KeyWhen のように「書かなければいつも真」の欄です。空の並びは真、ほかは Any と同じです。</summary>
        public static bool AllowsAll(LampCondition[] conditions, in ConditionContext context)
            => conditions is null || conditions.Length == 0 || Any(conditions, in context);

        public override string ToString() => Text ?? Kind.ToString();
    }
}
