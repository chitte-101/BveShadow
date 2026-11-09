using System;

using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// BVE のキーの通知を購読して ATS キーの押し始めを数える部品 (AtsKeyWatcher。車両の仕様 9.3) の試験です。
    /// BVE の InputManager と Mackoy.Bvets.InputEventArgs は使えないので、同じ形 (KeyDown・KeyUp の通知、Axis と Value) の偽物で確かめます。
    /// </summary>
    public class AtsKeyWatcherTests
    {
        // ---- BVE の型の形だけをまねた偽物 ----------------------------------------------------

        /// <summary>Mackoy.Bvets.InputEventArgs の形 (int の Axis と Value のプロパティ) です。</summary>
        public sealed class FakeInputEventArgs : EventArgs
        {
            public FakeInputEventArgs(int axis, int value)
            {
                Axis = axis;
                Value = value;
            }

            public int Axis { get; }
            public int Value { get; }
        }

        /// <summary>Mackoy.Bvets.InputEventHandler の形です。</summary>
        public delegate void FakeInputEventHandler(object sender, FakeInputEventArgs e);

        /// <summary>BveTypes の InputManager の形 (KeyDown・KeyUp の通知) です。</summary>
        public sealed class FakeInputManager
        {
            public event FakeInputEventHandler KeyDown;
            public event FakeInputEventHandler KeyUp;

            public bool HasHandlers => KeyDown != null || KeyUp != null;

            public void Down(FakeInputEventArgs e) => KeyDown?.Invoke(this, e);
            public void Up(FakeInputEventArgs e) => KeyUp?.Invoke(this, e);
            public void Down(int axis, int value) => Down(new FakeInputEventArgs(axis, value));
            public void Up(int axis, int value) => Up(new FakeInputEventArgs(axis, value));
        }

        /// <summary>Axis と Value がフィールドの、値の型の通知です (どちらの形でも読めることを確かめます)。</summary>
        public struct FieldArgs
        {
            public short Axis;
            public int Value;
        }

        public delegate void FieldHandler(object sender, FieldArgs e);

        public sealed class FieldManager
        {
            public event FieldHandler KeyDown;
            public event FieldHandler KeyUp;

            public void Down(short axis, int value) => KeyDown?.Invoke(this, new FieldArgs { Axis = axis, Value = value });
            public void Up(short axis, int value) => KeyUp?.Invoke(this, new FieldArgs { Axis = axis, Value = value });
        }

        /// <summary>通知の形が違う (引数が 1 つ) 受け口です。</summary>
        public sealed class OddManager
        {
            public event Action<int> KeyDown;
            public event Action<int> KeyUp;

            public bool HasHandlers => KeyDown != null || KeyUp != null;
        }

        /// <summary>KeyUp が無い受け口です。</summary>
        public sealed class HalfManager
        {
            public event FakeInputEventHandler KeyDown;

            public bool HasHandlers => KeyDown != null;
        }

        private const int KeyD = 7;
        private const int KeyL = 15;

        // ---- 購読と数え方 ----------------------------------------------------------------

        [Fact]
        public void AtsKeyPressesReachTheTracker()
        {
            var manager = new FakeInputManager();
            var keys = new KeyEdgeTracker();
            AtsKeyWatcher watcher = AtsKeyWatcher.Start(manager, keys, out string error);
            Assert.NotNull(watcher);
            Assert.Null(error);
            Assert.True(watcher.IsWatching);
            Assert.True(manager.HasHandlers);

            // ATS L (Axis −2、Value 15) を押して離します。
            manager.Down(AtsKeyWatcher.AtsAxis, KeyL);
            Assert.True(keys.IsDown(KeyL));
            manager.Up(AtsKeyWatcher.AtsAxis, KeyL);
            Assert.False(keys.IsDown(KeyL));
            keys.Consume();
            Assert.Equal(1, keys.Presses(KeyL));
            Assert.Equal(1 << KeyL, keys.PressedMask);

            // 押しっぱなしで繰り返し来る KeyDown は、1 回と数えます。
            manager.Down(AtsKeyWatcher.AtsAxis, KeyD);
            manager.Down(AtsKeyWatcher.AtsAxis, KeyD);
            manager.Down(AtsKeyWatcher.AtsAxis, KeyD);
            keys.Consume();
            Assert.Equal(1, keys.Presses(KeyD));
            manager.Up(AtsKeyWatcher.AtsAxis, KeyD);
            manager.Down(AtsKeyWatcher.AtsAxis, KeyD);
            keys.Consume();
            Assert.Equal(1, keys.Presses(KeyD));

            // 警笛 (Axis −1)、システムキー (−3)、ハンドル (1・2) は ATS キーではありません。
            manager.Down(-1, 0);
            manager.Down(-3, 9);
            manager.Down(1, 3);
            manager.Down(2, KeyL);
            // 範囲の外の値と、空の通知も無視します。
            manager.Down(AtsKeyWatcher.AtsAxis, 16);
            manager.Down(AtsKeyWatcher.AtsAxis, -1);
            manager.Down(null);
            keys.Consume();
            Assert.Equal(0, keys.PressedMask);
        }

        [Fact]
        public void DisposeUnsubscribes()
        {
            var manager = new FakeInputManager();
            var keys = new KeyEdgeTracker();
            AtsKeyWatcher watcher = AtsKeyWatcher.Start(manager, keys, out _);
            watcher.Dispose();
            Assert.False(watcher.IsWatching);
            Assert.False(manager.HasHandlers);

            // 外したあとのキーは数えません。2 回外しても構いません。
            manager.Down(AtsKeyWatcher.AtsAxis, KeyL);
            keys.Consume();
            Assert.Equal(0, keys.Presses(KeyL));
            watcher.Dispose();
        }

        [Fact]
        public void FieldsAndValueTypesAreReadToo()
        {
            var manager = new FieldManager();
            var keys = new KeyEdgeTracker();
            AtsKeyWatcher watcher = AtsKeyWatcher.Start(manager, keys, out string error);
            Assert.NotNull(watcher);
            Assert.Null(error);
            manager.Down(AtsKeyWatcher.AtsAxis, KeyD);
            manager.Up(AtsKeyWatcher.AtsAxis, KeyD);
            keys.Consume();
            Assert.Equal(1, keys.Presses(KeyD));
            watcher.Dispose();
        }

        [Fact]
        public void UnusableManagersAreReportedAndLeftAlone()
        {
            var keys = new KeyEdgeTracker();
            Assert.Null(AtsKeyWatcher.Start(null, keys, out string noManager));
            Assert.Contains("InputManager", noManager);

            Assert.Null(AtsKeyWatcher.Start(new object(), keys, out string noEvents));
            Assert.Contains("KeyDown", noEvents);

            var half = new HalfManager();
            Assert.Null(AtsKeyWatcher.Start(half, keys, out string missingUp));
            Assert.NotNull(missingUp);
            Assert.False(half.HasHandlers);

            // 通知の形が違えば購読しません (片方だけ入ったままにしません)。
            var odd = new OddManager();
            Assert.Null(AtsKeyWatcher.Start(odd, keys, out string oddShape));
            Assert.NotNull(oddShape);
            Assert.False(odd.HasHandlers);

            Assert.Throws<ArgumentNullException>(() => AtsKeyWatcher.Start(new FakeInputManager(), null, out _));
        }

        /// <summary>Axis を読むと例外になる通知です (受け口が BVE のキーの処理へ例外を出さないことを確かめます)。</summary>
        public sealed class BrokenArgs : EventArgs
        {
            public int Axis => throw new InvalidOperationException("壊れた通知");
            public int Value => 0;
        }

        public delegate void BrokenHandler(object sender, BrokenArgs e);

        public sealed class BrokenManager
        {
            public event BrokenHandler KeyDown;
            public event BrokenHandler KeyUp;

            public void Down() => KeyDown?.Invoke(this, new BrokenArgs());
            public void Up() => KeyUp?.Invoke(this, new BrokenArgs());
        }

        [Fact]
        public void BrokenNotificationsDoNotThrowIntoBve()
        {
            var manager = new BrokenManager();
            var keys = new KeyEdgeTracker();
            AtsKeyWatcher watcher = AtsKeyWatcher.Start(manager, keys, out string error);
            Assert.NotNull(watcher);
            Assert.Null(error);
            manager.Down();
            manager.Up();
            keys.Consume();
            Assert.Equal(0, keys.PressedMask);
            watcher.Dispose();
        }

        [Fact]
        public void NotificationsDoNotAllocate()
        {
            var manager = new FakeInputManager();
            var keys = new KeyEdgeTracker();
            AtsKeyWatcher watcher = AtsKeyWatcher.Start(manager, keys, out _);
            var down = new FakeInputEventArgs(AtsKeyWatcher.AtsAxis, KeyL);
            var horn = new FakeInputEventArgs(-1, 0);
            for (int i = 0; i < 10; i++)
            {
                manager.Down(down);
                manager.Up(down);
                keys.Consume();
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            int total = 0;
            for (int i = 0; i < 1000; i++)
            {
                manager.Down(down);
                manager.Down(horn);
                manager.Up(down);
                keys.Consume();
                total += keys.Presses(KeyL);
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Equal(1000, total);
            watcher.Dispose();
        }

        // ---- 物理キーの名前 --------------------------------------------------------------

        /// <summary>Mackoy.Bvets.Preferences の形 (KeyAssignment.Ats が仮想キーコードの配列) です。</summary>
        public sealed class FakeKeyAssignment
        {
            public int[] Ats { get; set; }
        }

        public sealed class FakePreferences
        {
            public FakeKeyAssignment KeyAssignment { get; set; }
        }

        /// <summary>BVE の既定の割り当てです (S = Space、A1 = Insert、…、D = 2、…、L = 0)。</summary>
        private static readonly int[] DefaultCodes = { 0x20, 0x2D, 0x2E, 0x24, 0x23, 0x21, 0x22, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x30 };

        [Fact]
        public void PhysicalKeyNamesComeFromTheAssignment()
        {
            var preferences = new FakePreferences { KeyAssignment = new FakeKeyAssignment { Ats = DefaultCodes } };
            int[] codes = AtsKeyWatcher.ReadAtsKeyCodes(preferences);
            Assert.Same(DefaultCodes, codes);
            Assert.Null(AtsKeyWatcher.ReadAtsKeyCodes(null));
            Assert.Null(AtsKeyWatcher.ReadAtsKeyCodes(new object()));
            Assert.Null(AtsKeyWatcher.ReadAtsKeyCodes(new FakePreferences()));

            Assert.Equal("ATS L (0 キー)", AtsKeyWatcher.Describe(KeyL, codes));
            Assert.Equal("ATS D (2 キー)", AtsKeyWatcher.Describe(KeyD, codes));
            Assert.Equal("ATS S (Space キー)", AtsKeyWatcher.Describe(0, codes));
            Assert.Equal("ATS A1 (Insert キー)", AtsKeyWatcher.Describe(1, codes));
            // 割り当てが読めないときと、分からないコードは、ATS キーの名前だけです。
            Assert.Equal("ATS L", AtsKeyWatcher.Describe(KeyL, null));
            Assert.Equal("ATS H", AtsKeyWatcher.Describe(11, new int[16]));
            Assert.Equal("ATS K", AtsKeyWatcher.Describe(14, new[] { 0x30 }));

            Assert.Equal("テンキー 5", AtsKeyWatcher.KeyName(0x65));
            Assert.Equal("F1", AtsKeyWatcher.KeyName(0x70));
            Assert.Equal("W", AtsKeyWatcher.KeyName(0x57));
            Assert.Null(AtsKeyWatcher.KeyName(0));
            Assert.Null(AtsKeyWatcher.KeyName(0xFF));
        }
    }
}
