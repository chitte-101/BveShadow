using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>DefineSwitch の値の決め方 (車両の仕様 5.8) の試験です。</summary>
    public class SwitchTests : VehicleStateTestBase
    {
        [Fact]
        public void ConditionedEntryIsTheLastOneThatMatches()
        {
            VehicleLightState state = State(
                "DefineSwitch \"急行灯\"{ Entry = \"消灯\"; Entry = \"点灯\", ats224; Entry = \"減光\", ats225; }\n"
                + "Lamp \"急行灯\"{ Type = Marker; Position = 0.9, 1.5, -0.3; Lit = \"急行灯\", \"点灯\"; }");
            int marker = LampIndex(state, "急行灯");
            Assert.False(state.NeedsKeys);

            Step(state, PanelValues());
            Assert.Equal(0, state.SwitchValue(0));
            Assert.False(state.IsLit(marker));
            Step(state, PanelValues(224, 1));
            Assert.Equal(1, state.SwitchValue(0));
            Assert.True(state.IsLit(marker));
            // 当たったうち、最後に書いた Entry です (「消灯 < 点灯 < 減光」の順に書けば後ろが勝つ)。
            Step(state, PanelValues(224, 1, 225, 1));
            Assert.Equal(2, state.SwitchValue(0));
            Assert.False(state.IsLit(marker));
            Step(state, PanelValues(225, 1));
            Assert.Equal(2, state.SwitchValue(0));
        }

        [Fact]
        public void WithoutAMatchTheFirstEntryWithoutConditionIsUsed()
        {
            VehicleLightState state = State("DefineSwitch \"s\"{ Entry = \"a\", ats1; Entry = \"b\"; Entry = \"c\", ats2; }");
            Step(state, PanelValues());
            Assert.Equal(1, state.SwitchValue(0));
            Step(state, PanelValues(1, 1));
            Assert.Equal(0, state.SwitchValue(0));

            // どの Entry にも条件があれば、どれにも当たらないときは 0 番です。
            VehicleLightState all = State("DefineSwitch \"s\"{ Entry = \"a\", ats1; Entry = \"b\", ats2; }");
            Step(all, PanelValues(2, 1));
            Assert.Equal(1, all.SwitchValue(0));
            Step(all, PanelValues());
            Assert.Equal(0, all.SwitchValue(0));
        }

        [Fact]
        public void SubjectGivesTheEntryNumberAndOutOfRangeIsZero()
        {
            VehicleLightState state = State("DefineSwitch \"種別\"{ Entry = \"普通\"; Entry = \"急行\"; Entry = \"特急\"; Subject = ats30; Initial = \"急行\"; }");
            Assert.Equal(new[] { 30 }, state.PanelIndices);
            // 最初の Update の前は Initial です。
            Assert.Equal(1, state.SwitchValue(0));

            Step(state, PanelValues(30, 2));
            Assert.Equal(2, state.SwitchValue(0));
            Step(state, PanelValues(30, 0));
            Assert.Equal(0, state.SwitchValue(0));
            Step(state, PanelValues(30, 3));
            Assert.Equal(0, state.SwitchValue(0));
            Step(state, PanelValues(30, -1));
            Assert.Equal(0, state.SwitchValue(0));
            Step(state, new int[30]);
            Assert.Equal(0, state.SwitchValue(0));

            // ATS プラグインが読み込まれていない間は、パネルで決まるスイッチは Initial です。
            Step(state, null);
            Assert.Equal(1, state.SwitchValue(0));
        }

        [Fact]
        public void ConditionedSwitchReadingThePanelKeepsInitialWithoutThePlugin()
        {
            VehicleLightState state = State("DefineSwitch \"急行灯\"{ Entry = \"消灯\"; Entry = \"点灯\", ats224; Initial = \"点灯\"; }\n"
                + "DefineSwitch \"後\"{ Entry = \"切\"; Entry = \"入\", \"急行灯\", \"点灯\"; }");
            Step(state, null);
            Assert.Equal(1, state.SwitchValue(0));
            // パネルで決まるスイッチを条件に使うスイッチも、パネルの値が分からない間は Initial (書かなければ最初の Entry) です。
            Assert.Equal(0, state.SwitchValue(1));
            Step(state, PanelValues(224, 1));
            Assert.Equal(1, state.SwitchValue(0));
            // 前に書いたスイッチは、同じフレームの値で評価します。
            Assert.Equal(1, state.SwitchValue(1));
            Step(state, PanelValues());
            Assert.Equal(0, state.SwitchValue(0));
            Assert.Equal(0, state.SwitchValue(1));
        }

        [Fact]
        public void AtsKeyStepsToTheNextEntryAndWraps()
        {
            VehicleLightState state = State("DefineSwitch \"入換\"{ Entry = \"切\"; Entry = \"入\"; Entry = \"減\"; AtsKey = H; }");
            Assert.True(state.NeedsKeys);
            var keys = new KeyEdgeTracker();

            Step(state, null, keys);
            Assert.Equal(0, state.SwitchValue(0));
            Press(keys, KeyH);
            Step(state, null, keys);
            Assert.Equal(1, state.SwitchValue(0));
            Press(keys, KeyH);
            Step(state, null, keys);
            Assert.Equal(2, state.SwitchValue(0));
            // 最後の次は 0 番です。
            Press(keys, KeyH);
            Step(state, null, keys);
            Assert.Equal(0, state.SwitchValue(0));
            // 1 フレームに 2 回押せば 2 つ進みます。
            Press(keys, KeyH);
            Press(keys, KeyH);
            Step(state, null, keys);
            Assert.Equal(2, state.SwitchValue(0));
            // ほかのキーでは変わりません。
            Press(keys, KeyL);
            Step(state, null, keys);
            Assert.Equal(2, state.SwitchValue(0));
        }

        [Fact]
        public void AtsKeyFollowsKeyWhenAndInitialAndJumps()
        {
            VehicleLightState state = State("DefineSwitch \"入換\"{ Entry = \"切\"; Entry = \"入\"; AtsKey = H; KeyWhen = Reverser, N; Initial = \"入\"; }");
            Assert.True(state.UsesReverser);
            var keys = new KeyEdgeTracker();
            Assert.Equal(1, state.SwitchValue(0));

            // KeyWhen が偽のときに押した分は受け付けず、あとで真になっても当てません。
            Press(keys, KeyH);
            Step(state, null, keys, reverser: ReverserSet.Forward);
            Assert.Equal(1, state.SwitchValue(0));
            Step(state, null, keys, reverser: ReverserSet.Neutral);
            Assert.Equal(1, state.SwitchValue(0));
            Press(keys, KeyH);
            Step(state, null, keys, reverser: ReverserSet.Neutral);
            Assert.Equal(0, state.SwitchValue(0));

            // 駅ジャンプでは Initial に戻します。
            Assert.True(state.NotifyJump(keys));
            Assert.Equal(1, state.SwitchValue(0));
            Step(state, null, keys, reverser: ReverserSet.Neutral);
            Assert.Equal(1, state.SwitchValue(0));
        }

        [Fact]
        public void SwitchWithoutSourceKeepsInitial()
        {
            VehicleLightState state = State("DefineSwitch \"通過標識灯\"{ Entry = \"消灯\"; Entry = \"点灯\"; Initial = \"点灯\"; }\n"
                + "Lamp \"通過標識灯\"{ Type = Marker; Position = 0.95, 1.38, -0.35; Mirror = yes; Lit = \"通過標識灯\", \"点灯\"; }");
            var keys = new KeyEdgeTracker();
            Press(keys, KeyH);
            Step(state, PanelValues(1, 1), keys);
            Assert.Equal(1, state.SwitchValue(0));
            Assert.True(state.IsLit(LampIndex(state, "通過標識灯")));
            Assert.True(state.IsLit(LampIndex(state, "通過標識灯", true)));
            // 出どころの無いスイッチと、パネルで決まるスイッチは、ジャンプで戻す物がありません。
            Assert.False(state.NotifyJump(keys));
            Assert.Equal(-1, state.SwitchValue(1));
        }
    }
}
