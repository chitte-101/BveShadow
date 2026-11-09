using System.Diagnostics;
using System.Threading;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// ATS キー 16 個 (S、A1、A2、B1、B2、C1、C2、D、E、F、G、H、I、J、K、L) の押し始めを数えます (車両の仕様 9.3)。
    /// <list type="bullet">
    /// <item>BVE のキーの通知 (KeyDown・KeyUp) を受ける側 (AtsKeyWatcher) は、KeyDown と KeyUp を呼ぶだけです。
    /// 押し始めだけを数え、KeyUp が来るまでの KeyDown (押しっぱなしの繰り返し) は数えません。</item>
    /// <item>KeyUp が届かなかったとき (押したまま別の窓へ移ったときなど) のために、押している印は 2 つの場合に外します。
    /// BVE の画面が手前に無いと分かったとき (<see cref="ReleaseAll"/>) と、前の KeyDown から <see cref="RepeatGap"/> 秒より長くあいて KeyDown が来たときです。
    /// 押しっぱなしの繰り返しは、Windows の設定でいちばん遅くても 1 秒ほどの間隔で来るので、それより長くあいた KeyDown は押し直しです。
    /// プラグインも同じ KeyDown を受けるので、数えないとプラグインの値と食い違います。</item>
    /// <item>描き始めに Consume を 1 回呼ぶと、前の Consume から押し始めた回数が Presses に移ります。</item>
    /// <item>KeyWhen は Accept で当てます。偽のときに押した分は、受け付けずに捨てます。</item>
    /// </list>
    /// 通知が描画と別のスレッドから来ても取りこぼさないように、押した回数は Interlocked で足し、Consume で取り出します (未確認 U6 への備え)。
    /// 確保しません。
    /// </summary>
    public sealed class KeyEdgeTracker
    {
        /// <summary>ATS キーの数です。番号は VehicleProfileCompiler.AtsKeyNames と同じ並びです。</summary>
        public const int KeyCount = 16;

        /// <summary>
        /// 押している間の KeyDown の間隔の上限 [秒] です。これより長くあいて来た KeyDown は、KeyUp が届かなかったとみなして押し始めと数えます。
        /// Windows のキーの繰り返しは、いちばん遅い設定でも初めの 1 回が 1 秒ほど、そのあとは 0.4 秒ほどの間隔です。
        /// </summary>
        public const double RepeatGap = 1.5;

        private static readonly long RepeatGapTicks = (long)(Stopwatch.Frequency * RepeatGap);

        /// <summary>前の Consume から押し始めた回数です (通知の側が足します)。</summary>
        private readonly int[] pending = new int[KeyCount];

        /// <summary>今押しているかどうかです (通知の側と ReleaseAll が書きます)。</summary>
        private readonly bool[] down = new bool[KeyCount];

        /// <summary>最後に KeyDown が来た時刻 (Stopwatch の値) です。</summary>
        private readonly long[] lastDown = new long[KeyCount];

        /// <summary>今のフレームで押し始めた回数です (Consume で決まります)。</summary>
        private readonly int[] presses = new int[KeyCount];

        /// <summary>今のフレームで押し始めたキーのビット (1 &lt;&lt; 番号) です。ログに使います。</summary>
        public int PressedMask { get; private set; }

        /// <summary>BVE のキーの通知で、ATS キー key が押されました。範囲の外の番号は無視します。</summary>
        public void KeyDown(int key) => KeyDown(key, Stopwatch.GetTimestamp());

        /// <summary>
        /// ATS キー key が、時刻 timestamp (Stopwatch の値) に押されました。押している間の繰り返しは数えません。
        /// ただし前の KeyDown から <see cref="RepeatGap"/> 秒より長くあいていれば、KeyUp が届かなかったとみなして押し始めと数えます。
        /// </summary>
        public void KeyDown(int key, long timestamp)
        {
            if (key < 0 || key >= KeyCount) return;
            long last = lastDown[key];
            lastDown[key] = timestamp;
            if (down[key] && timestamp - last <= RepeatGapTicks) return;
            down[key] = true;
            Interlocked.Increment(ref pending[key]);
        }

        /// <summary>BVE のキーの通知で、ATS キー key が離されました。</summary>
        public void KeyUp(int key)
        {
            if (key < 0 || key >= KeyCount) return;
            down[key] = false;
        }

        /// <summary>
        /// 押している印をすべて外します。BVE の画面が手前に無いと分かったときに呼びます。離したことの通知 (KeyUp) は手前の窓へ行き、BVE には届かないので、
        /// 印が残ると、戻って次に押したときを押し始めと数えないためです。まだ当てていない押し始めは残します。
        /// </summary>
        public void ReleaseAll()
        {
            for (int key = 0; key < KeyCount; key++) down[key] = false;
        }

        /// <summary>今押しているかどうかです (通知で分かった範囲で)。</summary>
        public bool IsDown(int key) => key >= 0 && key < KeyCount && down[key];

        /// <summary>前の Consume から押し始めた回数を、今のフレームの Presses に移します。描き始めに 1 回呼びます。</summary>
        public void Consume()
        {
            int mask = 0;
            for (int key = 0; key < KeyCount; key++)
            {
                int count = Interlocked.Exchange(ref pending[key], 0);
                presses[key] = count;
                if (count > 0) mask |= 1 << key;
            }
            PressedMask = mask;
        }

        /// <summary>今のフレームで key を押し始めた回数です。範囲の外の番号 (キーを書いていない -1 など) は 0 です。</summary>
        public int Presses(int key) => key >= 0 && key < KeyCount ? presses[key] : 0;

        /// <summary>
        /// 今のフレームで key を押し始めた回数のうち、受け付けるものです。keyWhen (KeyWhen) を書いていて、それが偽なら 0 です。
        /// 押していなければ KeyWhen を評価しません。確保しません。
        /// </summary>
        public int Accept(int key, LampCondition[] keyWhen, in ConditionContext context)
        {
            int count = Presses(key);
            if (count == 0) return 0;
            return LampCondition.AllowsAll(keyWhen, in context) ? count : 0;
        }

        /// <summary>
        /// まだ当てていない押し始めと、今のフレームの押し始めを捨てます (駅ジャンプのとき)。押しているかどうかは残します
        /// (押しっぱなしのまま繰り返し来る KeyDown を、新しい押し始めと数えないため)。
        /// </summary>
        public void Reset()
        {
            for (int key = 0; key < KeyCount; key++)
            {
                Interlocked.Exchange(ref pending[key], 0);
                presses[key] = 0;
            }
            PressedMask = 0;
        }
    }
}
