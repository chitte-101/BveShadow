using System;
using System.Threading.Tasks;

using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>ATS キーの押し始めの数え方 (KeyEdgeTracker) と、キーで数える前照灯の状態 (車両の仕様 9.3) の試験です。</summary>
    public class KeyEdgeTrackerTests : VehicleStateTestBase
    {
        // ---- 押し始めの数え方 -----------------------------------------------------------------

        [Fact]
        public void HoldingAKeyCountsOnce()
        {
            var keys = new KeyEdgeTracker();
            // 押しっぱなしで KeyDown が繰り返し来ても、KeyUp までは 1 回です。
            keys.KeyDown(KeyL);
            keys.KeyDown(KeyL);
            keys.KeyDown(KeyL);
            Assert.True(keys.IsDown(KeyL));
            keys.Consume();
            Assert.Equal(1, keys.Presses(KeyL));
            Assert.Equal(1 << KeyL, keys.PressedMask);

            keys.KeyDown(KeyL);
            keys.Consume();
            Assert.Equal(0, keys.Presses(KeyL));
            Assert.Equal(0, keys.PressedMask);

            keys.KeyUp(KeyL);
            Assert.False(keys.IsDown(KeyL));
            keys.KeyDown(KeyL);
            keys.Consume();
            Assert.Equal(1, keys.Presses(KeyL));
        }

        [Fact]
        public void PressesBetweenFramesAreAllCounted()
        {
            var keys = new KeyEdgeTracker();
            Press(keys, KeyD);
            Press(keys, KeyD);
            Press(keys, KeyE);
            keys.Consume();
            Assert.Equal(2, keys.Presses(KeyD));
            Assert.Equal(1, keys.Presses(KeyE));
            Assert.Equal((1 << KeyD) | (1 << KeyE), keys.PressedMask);
            keys.Consume();
            Assert.Equal(0, keys.Presses(KeyD));

            // 範囲の外の番号 (キーを書いていない -1 など) は無視します。
            keys.KeyDown(-1);
            keys.KeyDown(KeyEdgeTracker.KeyCount);
            keys.KeyUp(99);
            keys.Consume();
            Assert.Equal(0, keys.PressedMask);
            Assert.Equal(0, keys.Presses(-1));
            Assert.False(keys.IsDown(-1));
        }

        [Fact]
        public void ResetDropsPendingPressesButRemembersHeldKeys()
        {
            var keys = new KeyEdgeTracker();
            keys.KeyDown(KeyH);
            keys.Reset();
            keys.Consume();
            Assert.Equal(0, keys.Presses(KeyH));
            // 押したままの繰り返しを、新しい押し始めと数えません。
            keys.KeyDown(KeyH);
            keys.Consume();
            Assert.Equal(0, keys.Presses(KeyH));
        }

        [Fact]
        public async Task KeysFromAnotherThreadAreCounted()
        {
            var keys = new KeyEdgeTracker();
            await Task.Run(() =>
            {
                for (int i = 0; i < 500; i++) Press(keys, KeyE);
            });
            keys.Consume();
            Assert.Equal(500, keys.Presses(KeyE));
        }

        [Fact]
        public void AcceptAppliesKeyWhen()
        {
            var keys = new KeyEdgeTracker();
            LampCondition[] forward = LampCondition.FromList(new[] { new ConditionSpec { Kind = ConditionKind.Reverser, Reverser = ReverserSet.Forward } });
            Press(keys, KeyD);
            keys.Consume();
            Assert.Equal(1, keys.Accept(KeyD, null, new ConditionContext()));
            Assert.Equal(1, keys.Accept(KeyD, LampCondition.None, new ConditionContext()));
            Assert.Equal(0, keys.Accept(KeyD, forward, new ConditionContext { Reverser = ReverserSet.Neutral }));
            Assert.Equal(1, keys.Accept(KeyD, forward, new ConditionContext { Reverser = ReverserSet.Forward }));
            Assert.Equal(0, keys.Accept(KeyE, null, new ConditionContext()));
        }

        [Fact]
        public void CountingDoesNotAllocate()
        {
            var keys = new KeyEdgeTracker();
            Press(keys, KeyD);
            keys.Consume();
            long before = GC.GetAllocatedBytesForCurrentThread();
            int total = 0;
            for (int i = 0; i < 10000; i++)
            {
                keys.KeyDown(i % KeyEdgeTracker.KeyCount);
                if ((i & 1) == 0) keys.KeyUp(i % KeyEdgeTracker.KeyCount);
                keys.Consume();
                total += keys.Accept(i % KeyEdgeTracker.KeyCount, LampCondition.None, new ConditionContext());
            }
            Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
            Assert.True(total > 0);
        }

        // ---- キーで数える前照灯 -----------------------------------------------------------------

        [Fact]
        public void PowerKeyTogglesAndBeamKeyWorksOnlyWhileLit()
        {
            // jnr_locopack の形: D で消灯 ⇔ 点灯、E でロー ⇔ ハイ (前照灯が点いている時のみ)。
            VehicleLightState state = State("HeadlightState{ PowerKey = D; BeamKey = E; Initial = Off; }");
            Assert.True(state.HasVehicleSource);
            Assert.False(state.UsesPanelConditions);
            Assert.True(state.NeedsKeys);
            var keys = new KeyEdgeTracker();

            Assert.Equal(HeadlightMode.Off, Step(state, null, keys, high: true));
            Assert.Equal(HeadlightDecider.VehicleKeys, state.Decider);
            Assert.True(state.VehicleKnown);
            Assert.True(state.IgnoresHeadlightKey);

            // 初めが Off なら、点けたときはローです。
            Press(keys, KeyD);
            Assert.Equal(HeadlightMode.Low, Step(state, null, keys));
            Press(keys, KeyE);
            Assert.Equal(HeadlightMode.High, Step(state, null, keys));
            Press(keys, KeyD);
            Assert.Equal(HeadlightMode.Off, Step(state, null, keys));
            // 消えている間の BeamKey は受け付けません。
            Press(keys, KeyE);
            Assert.Equal(HeadlightMode.Off, Step(state, null, keys));
            // 点け直すと、前のビーム (ハイ) です。
            Press(keys, KeyD);
            Assert.Equal(HeadlightMode.High, Step(state, null, keys));
            // 押しっぱなしの繰り返しは 1 回です。
            keys.KeyDown(KeyE);
            keys.KeyDown(KeyE);
            Assert.Equal(HeadlightMode.Low, Step(state, null, keys));
            keys.KeyDown(KeyE);
            Assert.Equal(HeadlightMode.Low, Step(state, null, keys));
            keys.KeyUp(KeyE);

            // 駅ジャンプでは Initial に戻します。
            Assert.True(state.NotifyJump(keys));
            Assert.Equal(HeadlightMode.Off, Step(state, null, keys));
        }

        [Fact]
        public void BeamKeyAloneTogglesFromInitial()
        {
            // C-ATS の L キーのようにローとハイだけを入れ替える形 (キーだけで書いたとき)。
            VehicleLightState state = State("HeadlightState{ BeamKey = L; }");
            var keys = new KeyEdgeTracker();
            Assert.Equal(HeadlightMode.Low, Step(state, null, keys, high: true));
            Press(keys, KeyL);
            Assert.Equal(HeadlightMode.High, Step(state, null, keys));
            Press(keys, KeyL);
            Press(keys, KeyL);
            Assert.Equal(HeadlightMode.High, Step(state, null, keys));

            // キーの通知を購読できなかったときは、Initial のままです。
            VehicleLightState unsubscribed = State("HeadlightState{ BeamKey = L; Initial = High; }");
            Assert.Equal(HeadlightMode.High, Step(unsubscribed, null, null, high: false));
        }

        [Fact]
        public void KeyWhenLimitsTheHeadlightKeys()
        {
            // Bve_Smile30000 の形: レバーサーが前のときだけキーを受け付けます。
            VehicleLightState state = State("HeadlightState{ PowerKey = D; KeyWhen = Reverser, F; Initial = Off; }");
            var keys = new KeyEdgeTracker();
            Press(keys, KeyD);
            Assert.Equal(HeadlightMode.Off, Step(state, null, keys, reverser: ReverserSet.Neutral));
            // 偽のときに押した分は、あとで真になっても当てません。
            Assert.Equal(HeadlightMode.Off, Step(state, null, keys, reverser: ReverserSet.Forward));
            Press(keys, KeyD);
            Assert.Equal(HeadlightMode.Low, Step(state, null, keys, reverser: ReverserSet.Forward));
        }

        [Fact]
        public void KeysAreOnlyNoticesWhenPanelConditionsExist()
        {
            // パネルの条件とキーを両方書いたら、状態はパネルの値で決めます。
            VehicleLightState state = State("HeadlightState{ Subject = ats45; Low = 0; High = 1; BeamKey = L; }");
            Assert.False(state.NeedsKeys);
            var keys = new KeyEdgeTracker();
            Press(keys, KeyL);
            Assert.Equal(HeadlightMode.Low, Step(state, PanelValues(45, 0), keys));
            Assert.Equal(HeadlightDecider.VehiclePanel, state.Decider);
            // 押したことは、ログのために分かります。
            Assert.Equal(1 << KeyL, keys.PressedMask);
            Assert.False(state.NotifyJump(keys));
        }
    }
}
