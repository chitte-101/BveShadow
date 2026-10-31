using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 前照灯の状態の決め方 (車両の仕様 7.2・9.2・9.4) と、灯ごとの点灯・隠してよい絵の組 (7.3・8.6) の試験です。
    /// 9.2 の 5 つの形は、実在の車両のパネルの番号の使い方だけをまねています。
    /// </summary>
    public class HeadlightStateTests : VehicleStateTestBase
    {
        private const string CatsShape = "HeadlightState{ Subject = ats45; Low = 0; High = 1; }";
        private const string KeiseiShape = "HeadlightState{ Low = ats213; High = ats214; Default = Off; }";

        // ---- 9.2 の 5 つの形 -------------------------------------------------------------

        [Fact]
        public void OneValueInOrder()
        {
            // C-ATS の ats45: 0 = ロー、1 = ハイ、消灯なし。
            VehicleLightState state = State(CatsShape);
            Assert.True(state.HasVehicleSource);
            Assert.True(state.UsesPanelConditions);
            Assert.False(state.NeedsKeys);
            Assert.Equal(new[] { 45 }, state.PanelIndices);

            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, 0), high: true));
            Assert.Equal(HeadlightDecider.VehiclePanel, state.Decider);
            Assert.True(state.VehicleKnown);
            Assert.Equal(HeadlightUnknown.None, state.Unknown);
            Assert.True(state.IgnoresHeadlightKey);
            Assert.False(state.HeadlightChanged);

            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(45, 1)));
            Assert.True(state.HeadlightChanged);
            Assert.Equal(HeadlightMode.Low, state.PreviousHeadlight);

            // どれにも当たらない値は Default (書かなければロー) です。
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, 2), high: true));
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, -1), high: true));
            Assert.False(state.HeadlightChanged);
        }

        [Fact]
        public void TwoFlags()
        {
            // NNN2 の keisei.dll の ats213 (下向) と ats214 (上向)。両方 0 なら消灯です。
            VehicleLightState state = State(KeiseiShape);
            Assert.Equal(HeadlightMode.Off, Step(state, PanelValues(213, 0, 214, 0), high: true));
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(213, 1, 214, 0)));
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(213, 0, 214, 1)));
            // High は Low より先に調べます。
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(213, 1, 214, 1)));
            Assert.Equal(new[] { 213, 214 }, state.PanelIndices);
        }

        [Fact]
        public void PowerFlagAndHighFlag()
        {
            // δ 相鉄21000 の ats83 (前灯) と ats18 (ハイ)。
            VehicleLightState state = State("HeadlightState{ On = ats83; High = ats18; }");
            Assert.Equal(HeadlightMode.Off, Step(state, PanelValues(83, 0, 18, 1), high: true));
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(83, 1, 18, 0), high: true));
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(83, 1, 18, 1)));
        }

        [Fact]
        public void SelectorSwitchValue()
        {
            // kuusemi 315 系の ats29 = 2 で光る形。ほかの値は Default です。
            VehicleLightState state = State("HeadlightState{ Subject = ats29; High = 2; }");
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(29, 2)));
            foreach (int value in new[] { 0, 1, 3 }) Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(29, value), high: true));

            VehicleLightState off = State("HeadlightState{ Subject = ats29; High = 2; Low = 1; Default = Off; }");
            Assert.Equal(HeadlightMode.Off, Step(off, PanelValues(29, 0), high: true));
            Assert.Equal(HeadlightMode.Low, Step(off, PanelValues(29, 1)));
        }

        [Fact]
        public void SeparateNumbersPerLamp()
        {
            // L16 東京メトロ16000 の形: ロー = ats92、ハイ = ats222、尾灯 = ats223。
            VehicleLightState state = State("HeadlightState{ Low = ats92; High = ats222; Default = Off; }\n"
                + "Lamp \"尾灯\"{ Type = Tail; Position = 0.8, 1.2, -0.1; Mirror = yes; Lit = ats223; }");
            int head1 = LampIndex(state, VehicleLightPlan.ImplicitHeadlightName), head2 = LampIndex(state, VehicleLightPlan.ImplicitHeadlightName, true);
            int tail1 = LampIndex(state, "尾灯"), tail2 = LampIndex(state, "尾灯", true);
            Assert.Equal(4, state.LampCount);

            Assert.Equal(HeadlightMode.Off, Step(state, PanelValues()));
            Assert.Equal(0, state.LitMask);
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(92, 1)));
            Assert.Equal(Bits(head1, head2), state.LitMask);
            Assert.True(state.LitChanged);
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(222, 1, 223, 1)));
            Assert.Equal(Bits(head1, head2, tail1, tail2), state.LitMask);
            Assert.Equal(HeadlightMode.Off, Step(state, PanelValues(223, 1)));
            Assert.Equal(Bits(tail1, tail2), state.LitMask);
            Assert.True(state.IsLit(tail2));
            Assert.False(state.IsLit(head1));
        }

        [Fact]
        public void DefaultIsUsedWhenNothingMatches()
        {
            Assert.Equal(HeadlightMode.High, Step(State("HeadlightState{ Low = ats213; Default = High; }"), PanelValues()));
            Assert.Equal(HeadlightMode.Low, Step(State("HeadlightState{ Off = ats200; }"), PanelValues(), high: true));
            Assert.Equal(HeadlightMode.Off, Step(State("HeadlightState{ Off = ats200; }"), PanelValues(200, 1), high: true));
        }

        // ---- 分からないとき ---------------------------------------------------------------

        [Fact]
        public void ConfirmFirstWaitsForAValueOtherThanOff()
        {
            VehicleLightState state = State("HeadlightState{ Low = ats213; High = ats214; Default = Off; ConfirmFirst = yes; }");

            // 両方 0 は「消灯」か「プラグインがまだ出していない」か分からないので、BveShadow の切り替えのままです。
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(), high: true));
            Assert.Equal(HeadlightUnknown.WaitingForValue, state.Unknown);
            Assert.Equal(HeadlightDecider.BveShadow, state.Decider);
            Assert.False(state.VehicleKnown);
            Assert.False(state.IgnoresHeadlightKey);

            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(213, 1), high: true));
            Assert.Equal(HeadlightDecider.VehiclePanel, state.Decider);
            Assert.True(state.IgnoresHeadlightKey);

            // 一度確かめたあとは、消灯にも従います。駅ジャンプのあとも確かめ直しません。
            Assert.Equal(HeadlightMode.Off, Step(state, PanelValues(), high: true));
            state.NotifyJump(null);
            Assert.Equal(HeadlightMode.Off, Step(state, PanelValues(), high: true));
        }

        [Fact]
        public void PresetsConfirmFirstButCatsNeverWaits()
        {
            const string target = "Target{ AtsModule = \"C_ATS.dll\"; }\n";
            VehicleLightState keisei = PresetState(target + KeiseiShape);
            Assert.Equal(HeadlightMode.Low, Step(keisei, PanelValues(), high: false));
            Assert.Equal(HeadlightUnknown.WaitingForValue, keisei.Unknown);

            // C-ATS には消灯が無く 0 がローなので、待たずに従います。
            VehicleLightState cats = PresetState(target + CatsShape);
            Assert.Equal(HeadlightMode.Low, Step(cats, PanelValues(45, 0), high: true));
            Assert.Equal(HeadlightDecider.VehiclePanel, cats.Decider);
        }

        private static VehicleLightState PresetState(string body)
        {
            var diag = new ProfileDiagnostics();
            VehicleProfileFile file = VehicleProfileCompiler.Load(Encoding.UTF8.GetBytes(VehicleHeader + body), "C-ATS.txt", VehicleLayer.V0Preset, diag);
            VehicleLightPlan plan = VehicleLightPlan.Build(new[] { file }, Identity(), ShadowSettings.Default, diag);
            NoWarnings(diag);
            Assert.True(plan.HasPreset);
            return new VehicleLightState(plan);
        }

        [Fact]
        public void WithoutThePluginTheStateIsUnknown()
        {
            VehicleLightState state = State(CatsShape + "\nLamp \"急行灯\"{ Type = Marker; Position = 0.9, 1.5, -0.3; Lit = ats224; }");
            int marker = LampIndex(state, "急行灯");

            // プラグインが読み込まれていない間は BveShadow の切り替えに戻し、前照灯を消しません。atsN の Lit は偽です。
            Assert.Equal(HeadlightMode.High, Step(state, null, high: true));
            Assert.Equal(HeadlightUnknown.NoPanel, state.Unknown);
            Assert.True(state.UnknownChanged);
            Assert.Equal(HeadlightDecider.BveShadow, state.Decider);
            Assert.False(state.IgnoresHeadlightKey);
            Assert.False(state.IsLit(marker));
            Assert.True(state.IsLit(LampIndex(state, VehicleLightPlan.ImplicitHeadlightName)));

            Assert.Equal(HeadlightMode.Low, Step(state, null, high: false));
            Assert.False(state.UnknownChanged);

            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(45, 1, 224, 1)));
            Assert.Equal(HeadlightUnknown.None, state.Unknown);
            Assert.True(state.UnknownChanged);
            Assert.True(state.IsLit(marker));
        }

        [Fact]
        public void ConditionsWithoutPanelValuesDoNotNeedThePlugin()
        {
            VehicleLightState state = State("HeadlightState{ On = Reverser, F, N; }");
            Assert.True(state.UsesReverser);
            Assert.Equal(HeadlightMode.Low, Step(state, null, high: true, reverser: ReverserSet.Forward));
            Assert.Equal(HeadlightDecider.VehiclePanel, state.Decider);
            Assert.Equal(HeadlightMode.Off, Step(state, null, high: true, reverser: ReverserSet.Backward));
            // レバーサーの位置が分からなければ、Reverser の条件は偽です。
            Assert.Equal(HeadlightMode.Off, Step(state, null, high: true, reverser: ReverserSet.None));
        }

        // ---- TS HUD の固定と HeadlightControl ------------------------------------------------

        [Fact]
        public void PinFromTheHudLastsUntilFollowVehicle()
        {
            VehicleLightState state = State(CatsShape);
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, 0)));

            state.PinHeadlight(true);
            Assert.Equal(HeadlightMode.High, state.Pinned);
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(45, 0)));
            Assert.Equal(HeadlightDecider.Pinned, state.Decider);
            Assert.Equal(HeadlightMode.Low, state.VehicleHeadlight);
            // 固定していても、車両に従う車両では Ctrl+H は効きません (TS HUD で選び直します)。
            Assert.True(state.IgnoresHeadlightKey);

            state.PinHeadlight(false);
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, 1)));

            // 固定はシナリオの間続くので、駅ジャンプでは外れません。
            state.NotifyJump(null);
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, 1)));
            // 分からない間も、固定した値です。
            Assert.Equal(HeadlightMode.Low, Step(state, null, high: true));

            state.FollowVehicle();
            Assert.Null(state.Pinned);
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(45, 1)));
            Assert.Equal(HeadlightDecider.VehiclePanel, state.Decider);
        }

        [Fact]
        public void HeadlightControlBveShadowIgnoresTheVehicle()
        {
            VehicleLightState state = State(CatsShape);
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, 1), high: false, bveShadowControl: true));
            Assert.Equal(HeadlightDecider.BveShadow, state.Decider);
            Assert.False(state.IgnoresHeadlightKey);
            // 車両の値は評価し続けます (ログと、ini を戻したときのため)。
            Assert.True(state.VehicleKnown);
            Assert.Equal(HeadlightMode.High, state.VehicleHeadlight);

            // HeadlightControl = bveshadow の間は、TS HUD の固定も使いません。
            state.PinHeadlight(true);
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, 0), high: false, bveShadowControl: true));
            Assert.Equal(HeadlightMode.High, Step(state, PanelValues(45, 0), high: true, bveShadowControl: true));
        }

        [Fact]
        public void WithoutAProfileBveShadowDecidesAsToday()
        {
            var diag = new ProfileDiagnostics();
            VehicleLightPlan plan = VehicleLightPlan.Build(new VehicleProfileFile[0], Identity(), ShadowSettings.Default, diag);
            var state = new VehicleLightState(plan);

            Assert.False(state.HasVehicleSource);
            Assert.False(state.NeedsKeys);
            Assert.False(state.UsesReverser);
            Assert.Empty(state.PanelIndices);
            Assert.Equal(0, state.SwitchCount);

            var keys = new KeyEdgeTracker();
            Press(keys, KeyL);
            Assert.Equal(HeadlightMode.High, Step(state, null, keys, high: true));
            Assert.Equal(HeadlightDecider.BveShadow, state.Decider);
            Assert.Equal(HeadlightUnknown.NoSource, state.Unknown);
            Assert.False(state.IgnoresHeadlightKey);
            Assert.Equal(Bits(0, 1), state.LitMask);   // ini の暗黙の前照灯 2 灯。
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, 1), keys, high: false));
            Assert.Equal(Bits(0, 1), state.LitMask);
            Assert.Equal(ReplaceSet.Headlight | ReplaceSet.Always, state.Replaces);
            Assert.Equal(0, state.HideMask(HidePanelTable.Empty, true));
            Assert.Equal(0, state.HideMask(null, true));
        }

        // ---- 灯ごとの点灯 ---------------------------------------------------------------------

        [Fact]
        public void LampsFollowBeamsLitAndTheHudChoice()
        {
            VehicleLightState state = State(
                "Lamp \"主灯\"{ Type = Headlight; Position = 0.6, 3.2, -0.3; Mirror = yes; }\n"
                + "Lamp \"補助灯\"{ Type = Headlight; Position = 0, 2.0, -0.2; Beams = High; }\n"
                + "Lamp \"急行灯\"{ Type = Marker; Position = 0.9, 1.5, -0.3; Mirror = yes; Lit = ats224; }\n"
                + "Lamp \"標識灯\"{ Type = Marker; Position = 0, 1.0, -0.3; Lit = High; }\n"
                + KeiseiShape);
            int main1 = LampIndex(state, "主灯"), main2 = LampIndex(state, "主灯", true), aux = LampIndex(state, "補助灯");
            int express1 = LampIndex(state, "急行灯"), express2 = LampIndex(state, "急行灯", true), marker = LampIndex(state, "標識灯");
            Assert.Equal(6, state.LampCount);

            Step(state, PanelValues());
            Assert.Equal(0, state.LitMask);
            Step(state, PanelValues(213, 1));
            Assert.Equal(Bits(main1, main2), state.LitMask);
            Step(state, PanelValues(214, 1));
            Assert.Equal(Bits(main1, main2, aux, marker), state.LitMask);
            Step(state, PanelValues(224, 1));
            Assert.Equal(Bits(express1, express2), state.LitMask);

            // TS HUD の「急行灯・尾灯の光」: 点けるなら Lit を見ずに点け、消すなら点けません。前照灯には効きません。
            state.Update(Input(PanelValues(213, 1), lamps: VehicleLampChoice.On), null);
            Assert.Equal(Bits(main1, main2, express1, express2, marker), state.LitMask);
            state.Update(Input(PanelValues(213, 1, 224, 1), lamps: VehicleLampChoice.Off), null);
            Assert.Equal(Bits(main1, main2), state.LitMask);
        }

        // ---- 隠してよい絵の組 -----------------------------------------------------------------

        [Fact]
        public void ReplacesFollowTheSettingsNotTheMomentaryState()
        {
            VehicleLightPlan plan = Plan(KeiseiShape + "\n"
                + "Lamp \"急行灯\"{ Type = Marker; Position = 0.9, 1.5, -0.3; Mirror = yes; Lit = ats224; }\n"
                + "HidePanel \"前照灯の光\"{ Subject = ats213, ats214; }\n"
                + "HidePanel \"急行灯の絵\"{ Image = \"sw_b.png\"; Replaces = Marker; }", out ProfileDiagnostics diag);
            NoWarnings(diag);
            PanelFile file = Panel(Kq600Text, Kq600Panel);
            List<PanelElementInfo> elements = ElementsOf(file);
            HidePanelTable table = HidePanelResolver.Resolve(plan, file, elements, Sizes(), new ProfileDiagnostics());
            var state = new VehicleLightState(plan);
            int lb = SectionOf(file, "lb.png").HeaderLine, hb = SectionOf(file, "hb.png").HeaderLine, sw = SectionOf(file, "sw_b.png").HeaderLine;

            int[] Hidden() => HeaderLines(elements, table.IndicesFor(state.HideMask(table, true)));

            // プラグインが消灯にしていても (D3: 光っているかでは決めない)、BveShadow が描く設定なら隠します。
            state.Update(Input(PanelValues()), null);
            Assert.Equal(HeadlightMode.Off, state.Headlight);
            Assert.Equal(ReplaceSet.Headlight | ReplaceSet.Marker | ReplaceSet.Always, state.Replaces);
            Assert.Equal(new[] { lb, hb, sw }, Hidden());

            // TS HUD の前照灯「消す」などで前照灯を描かない設定なら、前照灯の光の絵は元に戻します。
            state.Update(Input(PanelValues(), headlights: false), null);
            Assert.Equal(new[] { sw }, Hidden());

            // 「急行灯・尾灯の光」を消す、または VehicleLamps を切れば、急行灯の絵は元に戻します。
            state.Update(Input(PanelValues(), lamps: VehicleLampChoice.Off), null);
            Assert.Equal(new[] { lb, hb }, Hidden());
            state.Update(Input(PanelValues(), glows: false), null);
            Assert.Equal(new[] { lb, hb }, Hidden());
        }

        // ---- 毎フレームの確保 -----------------------------------------------------------------

        [Fact]
        public void UpdateDoesNotAllocate()
        {
            VehicleLightState state = State(
                "HeadlightState{ Low = ats213; High = ats214; Default = Off; ConfirmFirst = yes; }\n"
                + "DefineSwitch \"急行灯\"{ Entry = \"消灯\"; Entry = \"点灯\", ats224; }\n"
                + "DefineSwitch \"種別\"{ Entry = \"普通\"; Entry = \"急行\"; Subject = ats30; }\n"
                + "DefineSwitch \"入換\"{ Entry = \"切\"; Entry = \"入\"; AtsKey = H; KeyWhen = Reverser, N; }\n"
                + "Lamp \"急行灯\"{ Type = Marker; Position = 0.9, 1.5, -0.3; Mirror = yes; Lit = \"急行灯\", \"点灯\"; }\n"
                + "Lamp \"尾灯\"{ Type = Tail; Position = 0.8, 1.2, -0.1; Mirror = yes; Lit = Reverser, F; Lit = \"入換\", \"入\"; }");
            var keys = new KeyEdgeTracker();
            int[] panel = PanelValues();
            ReverserSet[] reversers = { ReverserSet.Forward, ReverserSet.Neutral, ReverserSet.Backward };
            state.Update(Input(panel), keys);
            state.PinHeadlight(true);
            state.FollowVehicle();

            long before = GC.GetAllocatedBytesForCurrentThread();
            int lit = 0;
            for (int i = 0; i < 10000; i++)
            {
                panel[213] = i & 1;
                panel[214] = (i >> 1) & 1;
                panel[224] = (i >> 2) & 1;
                panel[30] = i % 3;
                if ((i & 7) == 0) Press(keys, KeyH);
                state.Update(Input((i & 15) == 15 ? null : panel, (i & 2) != 0, false, reversers[i % 3], (VehicleLampChoice)(i % 3)), keys);
                lit += state.LitMask + state.HideMask(HidePanelTable.Empty, true);
                if ((i & 255) == 0) state.NotifyJump(keys);
            }
            Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
            Assert.True(lit > 0);
        }
    }
}
