namespace BveShadow.Core
{
    /// <summary>
    /// ObjectDrawer.Draw のうち、どれが BVE 自身の景色の描画 (メインの画面) かを見分けます。
    ///
    /// ITV (CCTV) のプラグインや MultiView・TS HUD の観戦画面は、Scenario.Draw の前処理の中で ObjectDrawer.Draw を呼び、
    /// 自分の面へ景色を描きます。BveShadow は Scenario.Draw に優先度「最後」の前処理を入れ (MainPassHooks)、
    /// ほかの拡張の前処理が済んだことを SceneStarting で知らせます。そのあとの最初の ObjectDrawer.Draw がメインの描画です。
    /// 入れ子で呼ばれた ObjectDrawer.Draw も、メインの描画ではありません。
    /// Scenario.Draw に割り込めないとき (Enabled が偽) は、これまでどおり ObjectDrawer.Draw のたびにメインとして扱います。
    /// </summary>
    internal sealed class MainPassTracker
    {
        /// <summary>メインの描画が見つからないまま、ほかの描画だけがこの回数続いたら、見分けをやめます。</summary>
        public const int GiveUpAfter = 240;

        private bool armed;
        private int depth;
        private int mainDepth = -1;
        private int othersSinceMain;

        /// <summary>メインの描画を見分けるかどうかです。偽なら、ObjectDrawer.Draw のたびにメインとして扱います。</summary>
        public bool Enabled { get; set; }

        /// <summary>メインの描画をしている最中かどうかです。</summary>
        public bool InMainPass => mainDepth >= 0;

        /// <summary>ほかの拡張が別の画面へ景色を描いた回数です (Reset まで数えます)。</summary>
        public long OtherPasses { get; private set; }

        /// <summary>見分けをやめたときに真になります (呼び出し元が 1 回ログに書いたら、偽に戻します)。</summary>
        public bool GaveUp { get; set; }

        /// <summary>Scenario.Draw の前処理の最後です。ほかの拡張が前処理で描く分は、もう済んでいます。</summary>
        public void SceneStarting()
        {
            // 例外で後処理が飛んだ描画が残っていても、ここで数え直します (前処理の中の描画は、どれも描き終えています)。
            depth = 0;
            mainDepth = -1;
            armed = true;
        }

        /// <summary>Scenario.Draw の後処理の最初です。</summary>
        public void SceneFinished() => armed = false;

        /// <summary>ObjectDrawer.Draw の前処理です。メインの描画なら真を返します。</summary>
        public bool Begin()
        {
            int level = depth++;
            if (Enabled && (!armed || mainDepth >= 0))
            {
                OtherPasses++;
                if (++othersSinceMain < GiveUpAfter) return false;
                // BVE が Scenario.Draw の外で景色を描く版でも、影が消えたままにならないようにします。
                Enabled = false;
                GaveUp = true;
            }
            othersSinceMain = 0;
            armed = false;
            mainDepth = level;
            return true;
        }

        /// <summary>ObjectDrawer.Draw の後処理です。メインの描画を描き終えたときに真を返します。</summary>
        public bool End()
        {
            if (depth > 0) depth--;
            if (depth != mainDepth) return false;
            mainDepth = -1;
            return true;
        }

        /// <summary>シナリオを閉じたときに数え直します。見分けるかどうか (Enabled) は変えません。</summary>
        public void Reset()
        {
            armed = false;
            depth = 0;
            mainDepth = -1;
            othersSinceMain = 0;
            OtherPasses = 0;
        }
    }
}
