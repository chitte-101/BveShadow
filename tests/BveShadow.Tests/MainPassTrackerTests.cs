using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// ObjectDrawer.Draw のうち BVE 自身の景色の描画だけをメインとして扱う見分け (MainPassTracker) の試験です。
    /// ITV (CCTV) のプラグインと MultiView は、Scenario.Draw の前処理で ObjectDrawer.Draw を呼んで別の画面へ景色を描きます。
    /// </summary>
    public class MainPassTrackerTests
    {
        private static MainPassTracker Gate() => new MainPassTracker { Enabled = true };

        /// <summary>1 フレームの流れです: ほかの拡張の前処理で描く回数 → Scenario.Draw の前処理の最後 → BVE 自身の描画 → 後処理。</summary>
        private static bool Frame(MainPassTracker gate, int otherPassesBefore, out int mainCount)
        {
            mainCount = 0;
            for (int i = 0; i < otherPassesBefore; i++)
            {
                if (gate.Begin()) mainCount++;
                if (gate.End()) mainCount++;
            }
            gate.SceneStarting();
            bool begun = gate.Begin();
            Assert.True(gate.InMainPass);
            bool ended = gate.End();
            gate.SceneFinished();
            Assert.False(gate.InMainPass);
            return begun && ended;
        }

        [Fact]
        public void OnlyBveOwnDrawIsMain()
        {
            MainPassTracker gate = Gate();
            for (int frame = 0; frame < 8; frame++)
            {
                // ITV は 4 フレームに 1 回、4 チャンネル分を描きます。MultiView は左右の 2 画面です。
                int others = (frame % 4 == 0 ? 4 : 0) + 2;
                Assert.True(Frame(gate, others, out int mainInOthers));
                Assert.Equal(0, mainInOthers);
            }
            Assert.Equal(4 * 2 + 2 * 8, gate.OtherPasses);
            Assert.True(gate.Enabled);
        }

        [Fact]
        public void DrawsAfterTheSceneAreNotMain()
        {
            MainPassTracker gate = Gate();
            gate.SceneStarting();
            Assert.True(gate.Begin());
            Assert.True(gate.End());
            // Scenario.Draw の中で 2 回目に描かれた景色や、後処理で描かれた景色はメインではありません。
            Assert.False(gate.Begin());
            Assert.False(gate.End());
            gate.SceneFinished();
            Assert.False(gate.Begin());
            Assert.False(gate.InMainPass);
            Assert.False(gate.End());
        }

        [Fact]
        public void NestedDrawInsideTheMainDrawIsNotMain()
        {
            MainPassTracker gate = Gate();
            gate.SceneStarting();
            Assert.True(gate.Begin());
            Assert.False(gate.Begin());
            Assert.True(gate.InMainPass);
            Assert.False(gate.End());
            Assert.True(gate.InMainPass);
            Assert.True(gate.End());
            Assert.False(gate.InMainPass);
        }

        [Fact]
        public void MissingPostfixIsRecoveredAtTheNextScene()
        {
            MainPassTracker gate = Gate();
            // ほかの拡張の描画が例外で止まり、後処理が呼ばれなかった場合です。
            Assert.False(gate.Begin());
            gate.SceneStarting();
            Assert.True(gate.Begin());
            Assert.True(gate.End());
        }

        [Fact]
        public void WithoutTheSceneHookEveryDrawIsMain()
        {
            var gate = new MainPassTracker();
            for (int i = 0; i < 3; i++)
            {
                Assert.True(gate.Begin());
                Assert.True(gate.InMainPass);
                Assert.True(gate.End());
            }
            Assert.Equal(0, gate.OtherPasses);
        }

        [Fact]
        public void GivesUpWhenBveNeverDrawsInsideTheScene()
        {
            MainPassTracker gate = Gate();
            for (int i = 1; i < MainPassTracker.GiveUpAfter; i++)
            {
                Assert.False(gate.Begin());
                Assert.False(gate.End());
            }
            Assert.False(gate.GaveUp);
            // ここで見分けをやめ、これまでどおりメインとして扱います。
            Assert.True(gate.Begin());
            Assert.True(gate.GaveUp);
            Assert.False(gate.Enabled);
            Assert.True(gate.End());
            Assert.True(gate.Begin());
            Assert.True(gate.End());
        }

        [Fact]
        public void MainDrawResetsTheGiveUpCount()
        {
            MainPassTracker gate = Gate();
            for (int round = 0; round < 3; round++)
            {
                for (int i = 0; i < MainPassTracker.GiveUpAfter - 2; i++)
                {
                    Assert.False(gate.Begin());
                    Assert.False(gate.End());
                }
                Assert.True(Frame(gate, 0, out _));
            }
            Assert.True(gate.Enabled);
        }

        [Fact]
        public void ResetKeepsEnabled()
        {
            MainPassTracker gate = Gate();
            Assert.False(gate.Begin());
            gate.Reset();
            Assert.True(gate.Enabled);
            Assert.Equal(0, gate.OtherPasses);
            Assert.False(gate.InMainPass);
            Assert.True(Frame(gate, 1, out _));
        }
    }
}
