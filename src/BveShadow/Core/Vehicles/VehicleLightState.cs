using System;
using System.Collections.Generic;

namespace BveShadow.Core.Vehicles
{
    /// <summary>TS HUD の「急行灯・尾灯の光」の選び方です (車両の仕様 11.2)。</summary>
    public enum VehicleLampChoice
    {
        /// <summary>車両に合わせる: 灯ごとの Lit のとおりです。</summary>
        Vehicle,

        /// <summary>点ける: Lit を見ずに点けます。</summary>
        On,

        /// <summary>消す: 描きません。運転台の光の絵も元に戻します。</summary>
        Off,
    }

    /// <summary>前照灯の状態を何で決めたかです。</summary>
    public enum HeadlightDecider
    {
        /// <summary>BveShadow の切り替え (HeadlightKey・TS HUD・ini の HeadlightBeam) です。指定の無い車両は、いつもこれです。</summary>
        BveShadow,

        /// <summary>TS HUD の「前照灯」で選んだハイかローの固定です (そのシナリオの間、「車両に合わせる」を選ぶまで)。</summary>
        Pinned,

        /// <summary>車両の HeadlightState の条件 (ふつうは ATS プラグインのパネルの値) です。</summary>
        VehiclePanel,

        /// <summary>車両の ATS キー (PowerKey・BeamKey) を数えた値です。</summary>
        VehicleKeys,
    }

    /// <summary>車両の前照灯の状態が「分からない」理由です (車両の仕様 7.2)。分からない間は、BveShadow の切り替えに戻します。</summary>
    public enum HeadlightUnknown
    {
        /// <summary>分かります。</summary>
        None,

        /// <summary>HeadlightState が無いか、Active = no で止めてあります。</summary>
        NoSource,

        /// <summary>パネルの値で決める指定なのに、ATS プラグインが読み込まれていないか、パネルの配列がありません。</summary>
        NoPanel,

        /// <summary>ConfirmFirst で、まだ Off 以外の値を一度も読んでいません。</summary>
        WaitingForValue,
    }

    /// <summary>運転台の光の絵を隠してよい灯の組です (HidePanel の Replaces。車両の仕様 8.6)。</summary>
    [Flags]
    public enum ReplaceSet
    {
        None = 0,

        /// <summary>前照灯を BveShadow が描く設定です。</summary>
        Headlight = 1,

        /// <summary>急行灯・標識灯を BveShadow が描く設定です。</summary>
        Marker = 2,

        /// <summary>尾灯を BveShadow が描く設定です。</summary>
        Tail = 4,

        /// <summary>BveShadow が効いています (Replaces = Always)。</summary>
        Always = 8,
    }

    /// <summary>
    /// VehicleLightState.Update に渡す、そのフレームの値です。BveEx の値と設定を、呼ぶ側 (ShadowExtension) が詰めて渡します。
    /// 配列は参照を持つだけで、確保しません。
    /// </summary>
    public struct VehicleStateInput
    {
        /// <summary>
        /// ATS プラグインのパネルの値 (AtsPlugin.PanelArray) です。プラグインが読み込まれていない (IsPluginLoaded が偽) か、配列が無ければ null です。
        /// </summary>
        public int[] Panel;

        /// <summary>BVE のレバーサーの位置です (F・N・B のどれか 1 つ)。分からなければ None です。</summary>
        public ReverserSet Reverser;

        /// <summary>BveShadow の切り替えのビームです (Renderer.HighBeam。HeadlightKey・TS HUD・ini の HeadlightBeam で変わる)。</summary>
        public bool BveShadowHigh;

        /// <summary>ini の HeadlightControl = bveshadow かどうかです。真なら、車両の状態を見ずに BveShadow の切り替えで決めます。</summary>
        public bool BveShadowControl;

        /// <summary>前照灯を BveShadow が描く設定かどうかです (LocalLights、Headlight が off でない、HeadlightIntensity &gt; 0)。隠す絵の組に使います。</summary>
        public bool HeadlightsEnabled;

        /// <summary>急行灯・標識灯・尾灯を BveShadow が描く設定かどうかです (LocalLights と VehicleLamps)。隠す絵の組に使います。</summary>
        public bool LampsEnabled;

        /// <summary>TS HUD の「急行灯・尾灯の光」です。</summary>
        public VehicleLampChoice Lamps;
    }

    /// <summary>
    /// 車両の灯火の、運転中の状態です (車両の仕様 7.1・7.2・9 章)。シナリオを開いたときに計画 (VehicleLightPlan) から 1 回作り、描き始めに Update を 1 回呼びます。
    /// Update は、スイッチの値 → 前照灯の状態 → 灯ごとの点灯のビット列 → 隠してよい絵の組 (Replaces) の順に決めます。確保しません。
    /// <list type="bullet">
    /// <item>前照灯の状態は、HeadlightControl = bveshadow なら BveShadow の切り替え、TS HUD で固定していればその値、
    /// 車両の状態が分かればその値、分からなければ BveShadow の切り替えです。</item>
    /// <item>車両の状態は、パネルの条件 (On・Off・Low・High) があればそれで決め (キーは使わない)、キーだけならキーを数えた値です。
    /// ConfirmFirst なら、Off 以外の値を一度読むまで「分からない」です。</item>
    /// <item>駅ジャンプでは、キーで数える値を Initial に戻します (NotifyJump)。TS HUD の固定と ConfirmFirst の確かめは残します。</item>
    /// </list>
    /// 状態は設定 (ShadowSettings) の外に持つので、TS HUD の操作で設定を読み直しても消えません。
    /// </summary>
    public sealed class VehicleLightState
    {
        /// <summary>点灯のビット列に入れられる灯の数です (計画の灯は前照灯 8 灯とにじみ 8 灯の 16 灯までなので、足ります)。</summary>
        public const int MaxLamps = 31;

        private sealed class SwitchRule
        {
            public SwitchSource Source;
            public int Subject;
            public int AtsKey;
            public int EntryCount;
            public int Initial;
            public int Fallback;

            /// <summary>Entry ごとの条件です。Conditioned が偽の Entry の値は使いません。</summary>
            public LampCondition[] EntryConditions;
            public bool[] Conditioned;

            public LampCondition[] KeyWhen;

            /// <summary>値がパネルの値で決まるかどうかです (Subject か、パネルを読む条件つきの Entry)。分からない間は Initial のままにします。</summary>
            public bool ReadsPanel;
        }

        private readonly VehicleLightPlan plan;
        private readonly SwitchRule[] switches;
        private readonly int[] switchValues;

        // 前照灯の状態の出どころ (HeadlightState)。
        private readonly bool hasSource;
        private readonly bool usesConditions;
        private readonly bool usesKeys;
        private readonly bool stateReadsPanel;
        private readonly bool confirmFirst;
        private readonly LampCondition[] stateOn;
        private readonly LampCondition[] stateOff;
        private readonly LampCondition[] stateLow;
        private readonly LampCondition[] stateHigh;
        private readonly LampCondition[] stateKeyWhen;
        private readonly HeadlightMode defaultMode;
        private readonly HeadlightMode initialMode;
        private readonly int powerKey;
        private readonly int beamKey;

        // 灯。
        private readonly int lampCount;
        private readonly LampType[] lampTypes;
        private readonly BeamSet[] lampBeams;
        private readonly LampCondition[][] lampLit;
        private readonly bool hasHeadlights;
        private readonly bool hasMarkers;
        private readonly bool hasTails;

        // 運転中の値。
        private ConditionContext context;
        private bool confirmed;
        private HeadlightMode keyMode;
        private HeadlightMode keyBeam;
        private HeadlightMode? pinned;
        private bool updated;

        /// <summary>前のフレームの自列車の距離程 [m] です (NoteLocation)。分からなければ NaN です。</summary>
        private double lastLocation = double.NaN;

        /// <summary>計画から状態を作ります。キーで数える値と、出どころの無いスイッチは Initial から始めます。</summary>
        public VehicleLightState(VehicleLightPlan plan)
        {
            this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
            var panelIndices = new SortedSet<int>();

            // スイッチ。
            SwitchPlan[] switchPlans = plan.Switches ?? new SwitchPlan[0];
            switches = new SwitchRule[switchPlans.Length];
            switchValues = new int[switchPlans.Length];
            for (int s = 0; s < switchPlans.Length; s++)
            {
                SwitchPlan sp = switchPlans[s];
                int count = sp.Entries.Length;
                var rule = new SwitchRule
                {
                    Source = sp.Source,
                    Subject = sp.Subject,
                    AtsKey = sp.AtsKey,
                    EntryCount = count,
                    Initial = Clamp(sp.Initial, count),
                    Fallback = Clamp(sp.Fallback, count),
                    EntryConditions = new LampCondition[count],
                    Conditioned = new bool[count],
                    KeyWhen = LampCondition.FromList(sp.KeyWhen),
                };
                for (int e = 0; e < count; e++)
                {
                    // 条件の無い Entry と、計画が使えないとした条件の Entry は、条件つきの Entry として当たることがありません。
                    ConditionSpec spec = e < sp.EntryConditions.Length ? sp.EntryConditions[e] : null;
                    rule.EntryConditions[e] = spec is null ? LampCondition.Never : LampCondition.From(spec);
                    rule.Conditioned[e] = spec != null;
                }
                if (rule.Source == SwitchSource.Subject && rule.Subject >= 0) panelIndices.Add(rule.Subject);
                Collect(rule.EntryConditions, panelIndices);
                Collect(rule.KeyWhen, panelIndices);
                switches[s] = rule;
                switchValues[s] = rule.Initial;
            }
            MarkSwitchesReadingPanel();

            // 前照灯の状態。
            HeadlightStatePlan state = plan.HeadlightState;
            hasSource = state != null;
            stateOn = hasSource ? LampCondition.FromList(state.On) : LampCondition.None;
            stateOff = hasSource ? LampCondition.FromList(state.Off) : LampCondition.None;
            stateLow = hasSource ? LampCondition.FromList(state.Low) : LampCondition.None;
            stateHigh = hasSource ? LampCondition.FromList(state.High) : LampCondition.None;
            stateKeyWhen = hasSource ? LampCondition.FromList(state.KeyWhen) : LampCondition.None;
            usesConditions = stateOn.Length > 0 || stateOff.Length > 0 || stateLow.Length > 0 || stateHigh.Length > 0;
            defaultMode = hasSource ? state.Default : HeadlightMode.Low;
            initialMode = hasSource ? state.Initial : HeadlightMode.Low;
            powerKey = hasSource ? state.PowerKey : -1;
            beamKey = hasSource ? state.BeamKey : -1;
            usesKeys = hasSource && !usesConditions && (powerKey >= 0 || beamKey >= 0);
            // 計画が使えない条件だけの欄を外したので、出どころが残っていなければ「出どころが無い」と同じにします。
            if (hasSource && !usesConditions && !usesKeys) hasSource = false;
            // ConfirmFirst はパネルの値を確かめる決まりなので、キーだけで数える状態には使いません (キーの値は Initial から BveShadow が数えるため)。
            confirmFirst = hasSource && usesConditions && state.ConfirmFirst;
            stateReadsPanel = ReadsPanel(stateOn) || ReadsPanel(stateOff) || ReadsPanel(stateLow) || ReadsPanel(stateHigh);
            Collect(stateOn, panelIndices);
            Collect(stateOff, panelIndices);
            Collect(stateLow, panelIndices);
            Collect(stateHigh, panelIndices);
            Collect(stateKeyWhen, panelIndices);

            // 灯。隠してよい絵の組には、BveShadow が描くことのある灯だけを数えます。後ろの端の灯は、編成が短いときしか描かないので
            // (VehicleLightOutputBuilder.RearLampsDrawable)、長い編成の尾灯の光の絵は隠しません (代わりの光が無いのに絵だけ消さないため)。
            LampPlan[] lamps = plan.Lamps ?? new LampPlan[0];
            bool rearDrawn = VehicleLightOutputBuilder.RearLampsDrawable(plan.Car);
            lampCount = Math.Min(lamps.Length, MaxLamps);
            lampTypes = new LampType[lampCount];
            lampBeams = new BeamSet[lampCount];
            lampLit = new LampCondition[lampCount][];
            for (int i = 0; i < lampCount; i++)
            {
                LampPlan lamp = lamps[i];
                lampTypes[i] = lamp.Type;
                lampBeams[i] = lamp.Beams;
                lampLit[i] = LampCondition.FromList(lamp.Lit);
                Collect(lampLit[i], panelIndices);
                if (lamp.Type == LampType.Headlight) hasHeadlights = true;
                else if (lamp.End == LampEnd.Rear && !rearDrawn) continue;
                else if (lamp.Type == LampType.Marker) hasMarkers = true;
                else hasTails = true;
            }

            var indices = new int[panelIndices.Count];
            panelIndices.CopyTo(indices);
            PanelIndices = indices;
            NeedsKeys = usesKeys || HasKeySwitch();
            UsesReverser = HasReverserCondition();

            keyMode = initialMode;
            keyBeam = initialMode == HeadlightMode.Off ? HeadlightMode.Low : initialMode;
            context.Switches = switchValues;
        }

        // ---- 計画から分かること ---------------------------------------------------

        /// <summary>もとの計画です。</summary>
        public VehicleLightPlan Plan => plan;

        /// <summary>
        /// 車両に前照灯の状態の出どころ (使える HeadlightState) があるかどうかです。偽の車両では、TS HUD のハイ・ローは今までどおり
        /// BveShadow の切り替え (Renderer.HighBeam) を変え、固定 (PinHeadlight) は使いません。
        /// </summary>
        public bool HasVehicleSource => hasSource;

        /// <summary>前照灯の状態をパネルの条件で決めるかどうかです (偽でキーを書いていれば、キーで数えます)。</summary>
        public bool UsesPanelConditions => hasSource && usesConditions;

        /// <summary>ATS キーの押し始めで値が変わる物 (キーだけの HeadlightState か、AtsKey のスイッチ) があるかどうかです。偽ならキーの通知を購読しなくてよいです。</summary>
        public bool NeedsKeys { get; }

        /// <summary>Reverser の条件があるかどうかです。偽ならレバーサーの通知を購読しなくてよいです。</summary>
        public bool UsesReverser { get; }

        /// <summary>
        /// 条件とスイッチが読むパネルの番号 (小さい順、重なり無し) です。シナリオを開いたときに、配列の外の番号を 1 回だけ警告するのに使います。
        /// 書き換えないでください。
        /// </summary>
        public int[] PanelIndices { get; }

        /// <summary>点灯のビット列に入れた灯の数です (計画の Lamps の頭から)。</summary>
        public int LampCount => lampCount;

        /// <summary>DefineSwitch の数です。</summary>
        public int SwitchCount => switches.Length;

        // ---- 運転中の値 ----------------------------------------------------------

        /// <summary>今のフレームの前照灯の状態です (描く側はこれと設定で決めます)。</summary>
        public HeadlightMode Headlight { get; private set; } = HeadlightMode.Low;

        /// <summary>前のフレームの前照灯の状態です (ログに使います)。</summary>
        public HeadlightMode PreviousHeadlight { get; private set; } = HeadlightMode.Low;

        /// <summary>このフレームで前照灯の状態が変わったかどうかです (最初の Update では偽です)。</summary>
        public bool HeadlightChanged { get; private set; }

        /// <summary>前照灯の状態を何で決めたかです。</summary>
        public HeadlightDecider Decider { get; private set; } = HeadlightDecider.BveShadow;

        /// <summary>車両の前照灯の状態が分かったかどうかです (TS HUD の固定と HeadlightControl に関わらず評価します)。</summary>
        public bool VehicleKnown { get; private set; }

        /// <summary>車両の前照灯の状態です (VehicleKnown のときだけ意味があります)。</summary>
        public HeadlightMode VehicleHeadlight { get; private set; } = HeadlightMode.Low;

        /// <summary>車両の状態が分からない理由です (最初の Update までは None です)。</summary>
        public HeadlightUnknown Unknown { get; private set; } = HeadlightUnknown.None;

        /// <summary>
        /// このフレームで Unknown が前のフレームと変わったかどうかです (最初の Update では、分からなければ真です)。
        /// 「プラグインが読み込まれていません」をシナリオで 1 回だけログに書くのに使います。
        /// </summary>
        public bool UnknownChanged { get; private set; }

        /// <summary>
        /// BveShadow の HeadlightKey (Ctrl+H) を効かなくするかどうかです (車両の仕様 9.4、決めたこと D4)。
        /// HeadlightControl = bveshadow でなく、車両の状態が分かっている間は真です (TS HUD で固定していても)。
        /// </summary>
        public bool IgnoresHeadlightKey { get; private set; }

        /// <summary>TS HUD で固定したビーム (Low か High) です。固定していなければ null です。</summary>
        public HeadlightMode? Pinned => pinned;

        /// <summary>灯ごとの点灯のビット列です (1 &lt;&lt; 計画の Lamps の番号)。設定 (LocalLights・Headlight など) の入り切りは描く側で掛けます。</summary>
        public int LitMask { get; private set; }

        /// <summary>このフレームで LitMask が変わったかどうかです。</summary>
        public bool LitChanged { get; private set; }

        /// <summary>運転台の光の絵を隠してよい灯の組です (HideMask で HidePanelTable のマスクに直します)。</summary>
        public ReplaceSet Replaces { get; private set; } = ReplaceSet.Always;

        /// <summary>計画の Lamps の番号 lamp の灯が点いているかどうかです。</summary>
        public bool IsLit(int lamp) => lamp >= 0 && lamp < lampCount && (LitMask & (1 << lamp)) != 0;

        /// <summary>DefineSwitch の今の Entry の番号です (VehicleLightPlan.Switches の順)。</summary>
        public int SwitchValue(int index) => index >= 0 && index < switchValues.Length ? switchValues[index] : -1;

        // ---- TS HUD とジャンプ ---------------------------------------------------

        /// <summary>
        /// TS HUD の「前照灯」でハイかローを選んだとき、そのシナリオの間 (「車両に合わせる」を選ぶまで) その値に固定します。
        /// HeadlightControl = bveshadow の間は使いません。TS HUD からの変更は、ほかの設定と同じく次の Tick か描き始めに当てます (Update と同じスレッドで呼びます)。
        /// </summary>
        public void PinHeadlight(bool high) => pinned = high ? HeadlightMode.High : HeadlightMode.Low;

        /// <summary>TS HUD の「車両に合わせる」です。固定をやめ、車両の状態 (分からなければ BveShadow の切り替え) に戻します。</summary>
        public void FollowVehicle() => pinned = null;

        /// <summary>前のフレームからこれを超えて動いたら駅ジャンプとみなす距離 [m] です (路線の指定と描画の側の見分けと同じ 100 m)。</summary>
        public const double JumpDistance = Profile.ZoneOverlay.JumpDistance;

        /// <summary>
        /// 描き始めに、BveShadow を切っているフレームも含めて毎フレーム、自列車の距離程 [m] を渡します。
        /// 前のフレームから <see cref="JumpDistance"/> を超えて動いていたら、駅ジャンプとみなして真を返します (戻すのは呼ぶ側が <see cref="NotifyJump"/> で行います)。
        /// キーで数える値は BveShadow を切っている間も数えるので、距離程も同じフレームで追います。描画の側のジャンプの見分け (BveShadow が効いているフレームだけで追う) を使うと、
        /// 切っている間に走った距離を入れ直したときにジャンプと取り違え、プラグインと合っていた値を Initial に戻してしまうためです。
        /// location が NaN (シナリオが無いなど) のフレームの次は、ジャンプとみなしません。確保しません。
        /// </summary>
        public bool NoteLocation(double location)
        {
            double last = lastLocation;
            lastLocation = location;
            return !double.IsNaN(last) && !double.IsNaN(location) && Math.Abs(location - last) > JumpDistance;
        }

        /// <summary>
        /// 駅ジャンプのときに呼びます。キーで数える前照灯の値と AtsKey のスイッチを Initial に戻し、まだ当てていないキーの押し始めを捨てます。
        /// パネルで決める値は次の Update で読み直すので、そのままです。TS HUD の固定と、ConfirmFirst で一度確かめたことは残します。
        /// 戻した物があれば真を返します (ログに書くため)。
        /// </summary>
        public bool NotifyJump(KeyEdgeTracker keys)
        {
            keys?.Reset();
            bool reset = false;
            if (usesKeys)
            {
                keyMode = initialMode;
                keyBeam = initialMode == HeadlightMode.Off ? HeadlightMode.Low : initialMode;
                reset = true;
            }
            for (int s = 0; s < switches.Length; s++)
            {
                if (switches[s].Source != SwitchSource.Key) continue;
                switchValues[s] = switches[s].Initial;
                reset = true;
            }
            return reset;
        }

        // ---- 毎フレーム ----------------------------------------------------------

        /// <summary>
        /// 描き始めに 1 回呼びます。keys (キーの通知を購読していなければ null) は、ここで Consume して今のフレームの押し始めを取り出します。
        /// スイッチ → 前照灯の状態 → 灯ごとの点灯 → 隠してよい絵の組の順に決めます。確保しません。
        /// </summary>
        public void Update(in VehicleStateInput input, KeyEdgeTracker keys)
        {
            keys?.Consume();
            context.Panel = input.Panel;
            context.Switches = switchValues;
            context.Reverser = input.Reverser;
            // スイッチ・HeadlightState・KeyWhen の条件には前照灯の状態を書けないので、ここでは前のフレームの値のままで構いません。
            context.Headlight = Headlight;

            UpdateSwitches(keys);
            UpdateHeadlightKeys(keys);
            HeadlightUnknown previousUnknown = Unknown;
            EvaluateVehicle(out HeadlightDecider vehicleDecider);
            UnknownChanged = Unknown != previousUnknown;

            HeadlightMode bveShadow = input.BveShadowHigh ? HeadlightMode.High : HeadlightMode.Low;
            HeadlightMode mode;
            HeadlightDecider decider;
            if (input.BveShadowControl)
            {
                mode = bveShadow;
                decider = HeadlightDecider.BveShadow;
            }
            else if (pinned.HasValue)
            {
                mode = pinned.Value;
                decider = HeadlightDecider.Pinned;
            }
            else if (VehicleKnown)
            {
                mode = VehicleHeadlight;
                decider = vehicleDecider;
            }
            else
            {
                mode = bveShadow;
                decider = HeadlightDecider.BveShadow;
            }
            IgnoresHeadlightKey = !input.BveShadowControl && VehicleKnown;
            PreviousHeadlight = updated ? Headlight : mode;
            HeadlightChanged = updated && mode != Headlight;
            Headlight = mode;
            Decider = decider;
            context.Headlight = mode;

            int previousLit = LitMask;
            LitMask = EvaluateLamps(mode, input.Lamps);
            LitChanged = updated && LitMask != previousLit;

            ReplaceSet replaces = ReplaceSet.Always;
            if (input.HeadlightsEnabled && hasHeadlights) replaces |= ReplaceSet.Headlight;
            if (input.LampsEnabled && input.Lamps != VehicleLampChoice.Off)
            {
                if (hasMarkers) replaces |= ReplaceSet.Marker;
                if (hasTails) replaces |= ReplaceSet.Tail;
            }
            Replaces = replaces;
            updated = true;
        }

        /// <summary>
        /// 今のフレームで隠してよい組のマスクです (HidePanelTable.MaskFor)。IsActive・車両の指定・VehiclePanelHide が off でないことは、呼ぶ側が先に調べます。
        /// presets は VehiclePanelHide = auto (プリセットの HidePanel も使う) かどうかです。確保しません。
        /// </summary>
        public int HideMask(HidePanelTable table, bool presets)
        {
            if (table is null) return 0;
            ReplaceSet r = Replaces;
            return table.MaskFor((r & ReplaceSet.Headlight) != 0, (r & ReplaceSet.Marker) != 0, (r & ReplaceSet.Tail) != 0, (r & ReplaceSet.Always) != 0, presets);
        }

        /// <summary>
        /// スイッチの値を決めます (車両の仕様 5.8)。並びの順に決め、前のスイッチは今のフレームの値、後のスイッチは前のフレームの値で条件を評価します。
        /// パネルの値で決まるスイッチは、パネルの値が分からない間は Initial です。
        /// </summary>
        private void UpdateSwitches(KeyEdgeTracker keys)
        {
            int[] panel = context.Panel;
            for (int s = 0; s < switches.Length; s++)
            {
                SwitchRule rule = switches[s];
                int value = switchValues[s];
                switch (rule.Source)
                {
                    case SwitchSource.Subject:
                        if (panel is null)
                        {
                            value = rule.Initial;
                        }
                        else
                        {
                            // パネルの値をそのまま Entry の番号にします。範囲の外 (配列の外の番号も) は 0 番です。
                            int raw = rule.Subject >= 0 && rule.Subject < panel.Length ? panel[rule.Subject] : 0;
                            value = raw >= 0 && raw < rule.EntryCount ? raw : 0;
                        }
                        break;
                    case SwitchSource.Conditions:
                        if (panel is null && rule.ReadsPanel)
                        {
                            value = rule.Initial;
                        }
                        else
                        {
                            // 当たったうち最後に書いた Entry です。どれにも当たらなければ、条件の無い最初の Entry (無ければ 0 番) です。
                            value = rule.Fallback;
                            for (int e = 0; e < rule.EntryCount; e++)
                                if (rule.Conditioned[e] && rule.EntryConditions[e].IsTrue(in context)) value = e;
                        }
                        break;
                    case SwitchSource.Key:
                        {
                            int presses = keys is null ? 0 : keys.Accept(rule.AtsKey, rule.KeyWhen, in context);
                            if (presses > 0 && rule.EntryCount > 0) value = (value + presses) % rule.EntryCount;
                        }
                        break;
                    default:
                        value = rule.Initial;
                        break;
                }
                switchValues[s] = value;
            }
        }

        /// <summary>
        /// キーで数える前照灯の値を進めます (車両の仕様 9.3)。PowerKey は押すたびに消灯と点灯を入れ替え (点けるときは前のビーム)、
        /// BeamKey は点いている間だけ、押すたびにローとハイを入れ替えます。KeyWhen が偽のときに押した分は受け付けません。
        /// パネルの条件を書いた指定では、状態はパネルの値で決めるので数えません。
        /// </summary>
        private void UpdateHeadlightKeys(KeyEdgeTracker keys)
        {
            if (!usesKeys || keys is null) return;
            int power = keys.Accept(powerKey, stateKeyWhen, in context);
            // 2 回押せば元に戻るので、奇数回のときだけ入れ替えます。
            if ((power & 1) != 0)
            {
                if (keyMode == HeadlightMode.Off)
                {
                    keyMode = keyBeam;
                }
                else
                {
                    keyBeam = keyMode;
                    keyMode = HeadlightMode.Off;
                }
            }
            // PowerKey と BeamKey に同じキーを書いたときは、PowerKey として数えます (1 回押して 2 回入れ替えないため)。
            if (beamKey == powerKey) return;
            int beam = keys.Accept(beamKey, stateKeyWhen, in context);
            if ((beam & 1) != 0 && keyMode != HeadlightMode.Off)
            {
                keyMode = keyMode == HeadlightMode.Low ? HeadlightMode.High : HeadlightMode.Low;
                keyBeam = keyMode;
            }
        }

        /// <summary>
        /// 車両の前照灯の状態を評価します (車両の仕様 7.2 の 3)。On を書いていて偽 → Off、Off に当たる → Off、High に当たる → High、
        /// Low に当たる → Low、どれでもない → Default。キーだけの指定はキーで数えた値です。
        /// </summary>
        private void EvaluateVehicle(out HeadlightDecider decider)
        {
            decider = HeadlightDecider.VehiclePanel;
            if (!hasSource)
            {
                SetUnknown(HeadlightUnknown.NoSource);
                return;
            }
            if (!usesConditions)
            {
                decider = HeadlightDecider.VehicleKeys;
                SetKnown(keyMode);
                return;
            }
            if (stateReadsPanel && context.Panel is null)
            {
                SetUnknown(HeadlightUnknown.NoPanel);
                return;
            }

            HeadlightMode mode;
            if (stateOn.Length > 0 && !LampCondition.Any(stateOn, in context)) mode = HeadlightMode.Off;
            else if (LampCondition.Any(stateOff, in context)) mode = HeadlightMode.Off;
            else if (LampCondition.Any(stateHigh, in context)) mode = HeadlightMode.High;
            else if (LampCondition.Any(stateLow, in context)) mode = HeadlightMode.Low;
            else mode = defaultMode;

            // プラグインがその番号を出していない車両で、前照灯がずっと消えたままにならないように、Off 以外を一度読むまで待ちます。
            if (confirmFirst && !confirmed)
            {
                if (mode == HeadlightMode.Off)
                {
                    SetUnknown(HeadlightUnknown.WaitingForValue);
                    return;
                }
                confirmed = true;
            }
            SetKnown(mode);
        }

        private void SetKnown(HeadlightMode mode)
        {
            VehicleKnown = true;
            VehicleHeadlight = mode;
            Unknown = HeadlightUnknown.None;
        }

        private void SetUnknown(HeadlightUnknown reason)
        {
            VehicleKnown = false;
            Unknown = reason;
        }

        /// <summary>
        /// 灯ごとの点灯を決めます (車両の仕様 7.3)。前照灯の灯は、状態がロー・ハイで、その灯の Beams にその状態があり、Lit が真のときです。
        /// 急行灯・標識灯・尾灯は Lit のとおりで、TS HUD で「点ける」なら Lit を見ずに点け、「消す」なら点けません。
        /// </summary>
        private int EvaluateLamps(HeadlightMode mode, VehicleLampChoice choice)
        {
            BeamSet beam = mode == HeadlightMode.High ? BeamSet.High : mode == HeadlightMode.Low ? BeamSet.Low : BeamSet.None;
            int mask = 0;
            for (int i = 0; i < lampCount; i++)
            {
                bool lit;
                if (lampTypes[i] == LampType.Headlight) lit = beam != BeamSet.None && (lampBeams[i] & beam) != 0 && LampCondition.Any(lampLit[i], in context);
                else if (choice == VehicleLampChoice.On) lit = true;
                else if (choice == VehicleLampChoice.Off) lit = false;
                else lit = LampCondition.Any(lampLit[i], in context);
                if (lit) mask |= 1 << i;
            }
            return mask;
        }

        // ---- 作るときの下ごしらえ ------------------------------------------------

        private static int Clamp(int index, int count) => index >= 0 && index < count ? index : 0;

        private static void Collect(LampCondition[] conditions, SortedSet<int> indices)
        {
            if (conditions is null) return;
            foreach (LampCondition condition in conditions)
                if (condition.Kind == ConditionKind.Panel && condition.PanelIndex >= 0) indices.Add(condition.PanelIndex);
        }

        /// <summary>
        /// どのスイッチの値がパネルの値で決まるかを印します。Subject のスイッチと、パネルを読む条件つきの Entry のスイッチに加え、
        /// そういうスイッチを条件に使うスイッチもです (変わらなくなるまで繰り返します)。
        /// </summary>
        private void MarkSwitchesReadingPanel()
        {
            foreach (SwitchRule rule in switches)
            {
                if (rule.Source == SwitchSource.Subject) rule.ReadsPanel = true;
                else if (rule.Source == SwitchSource.Conditions)
                    for (int e = 0; e < rule.EntryCount; e++)
                        if (rule.Conditioned[e] && rule.EntryConditions[e].ReadsPanel) rule.ReadsPanel = true;
            }
            for (int pass = 0; pass < switches.Length; pass++)
            {
                bool changed = false;
                foreach (SwitchRule rule in switches)
                {
                    if (rule.ReadsPanel || rule.Source != SwitchSource.Conditions) continue;
                    for (int e = 0; e < rule.EntryCount; e++)
                        if (rule.Conditioned[e] && ReadsPanel(rule.EntryConditions[e]))
                        {
                            rule.ReadsPanel = true;
                            changed = true;
                            break;
                        }
                }
                if (!changed) break;
            }
        }

        /// <summary>条件がパネルの値を読むか、パネルの値で決まるスイッチを見るかです。</summary>
        private bool ReadsPanel(LampCondition condition)
        {
            if (condition.Kind == ConditionKind.Panel) return true;
            if (condition.Kind != ConditionKind.Switch) return false;
            int s = condition.SwitchIndex;
            return s >= 0 && s < switches.Length && switches[s].ReadsPanel;
        }

        private bool ReadsPanel(LampCondition[] conditions)
        {
            foreach (LampCondition condition in conditions)
                if (ReadsPanel(condition)) return true;
            return false;
        }

        private bool HasKeySwitch()
        {
            foreach (SwitchRule rule in switches)
                if (rule.Source == SwitchSource.Key && rule.AtsKey >= 0) return true;
            return false;
        }

        private bool HasReverserCondition()
        {
            if (HasReverser(stateOn) || HasReverser(stateOff) || HasReverser(stateLow) || HasReverser(stateHigh) || HasReverser(stateKeyWhen)) return true;
            foreach (SwitchRule rule in switches)
            {
                if (HasReverser(rule.KeyWhen)) return true;
                for (int e = 0; e < rule.EntryCount; e++)
                    if (rule.Conditioned[e] && rule.EntryConditions[e].Kind == ConditionKind.Reverser) return true;
            }
            foreach (LampCondition[] lit in lampLit)
                if (HasReverser(lit)) return true;
            return false;
        }

        private static bool HasReverser(LampCondition[] conditions)
        {
            foreach (LampCondition condition in conditions)
                if (condition.Kind == ConditionKind.Reverser) return true;
            return false;
        }
    }
}
