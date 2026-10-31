using System.Threading;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// ATS キー 16 個 (S、A1、A2、B1、B2、C1、C2、D、E、F、G、H、I、J、K、L) の押し始めを数えます (車両の仕様 9.3)。
    /// <list type="bullet">
    /// <item>BVE のキーの通知 (KeyDown・KeyUp) を受ける側 (AtsKeyWatcher) は、KeyDown と KeyUp を呼ぶだけです。
    /// 押し始めだけを数え、KeyUp が来るまでの KeyDown (押しっぱなしの繰り返し) は数えません。</item>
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

        /// <summary>前の Consume から押し始めた回数です (通知の側が足します)。</summary>
        private readonly int[] pending = new int[KeyCount];

        /// <summary>今押しているかどうかです (通知の側だけが書きます)。</summary>
        private readonly bool[] down = new bool[KeyCount];

        /// <summary>今のフレームで押し始めた回数です (Consume で決まります)。</summary>
        private readonly int[] presses = new int[KeyCount];

        /// <summary>今のフレームで押し始めたキーのビット (1 &lt;&lt; 番号) です。ログに使います。</summary>
        public int PressedMask { get; private set; }

        /// <summary>BVE のキーの通知で、ATS キー key が押されました。範囲の外の番号は無視します。</summary>
        public void KeyDown(int key)
        {
            if (key < 0 || key >= KeyCount) return;
            if (down[key]) return;
            down[key] = true;
            Interlocked.Increment(ref pending[key]);
        }

        /// <summary>BVE のキーの通知で、ATS キー key が離されました。</summary>
        public void KeyUp(int key)
        {
            if (key < 0 || key >= KeyCount) return;
            down[key] = false;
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
