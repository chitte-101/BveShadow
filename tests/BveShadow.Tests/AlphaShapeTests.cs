using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 「抜き」のテクスチャと「わざと薄くしてある」テクスチャを分ける判定の試験です。
    ///
    /// ここを外すと実害が出ます。柵を抜きと見ないと縁が白く浮き、ホームドアのガラスを
    /// 抜きと見ると消えてしまいます。実際にその両方を踏んだので、形を作って押さえます。
    /// </summary>
    public class AlphaShapeTests
    {
        private const int Size = 64;

        /// <summary>縁をなめらかにした細い線を並べた、柵のような絵です。</summary>
        private static byte[] Fence()
        {
            var alpha = new byte[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    int phase = x % 8;
                    // 8 画素ごとに、不透明 1 画素とその両隣の半端な画素を置きます。
                    alpha[y * Size + x] = phase == 0 ? (byte)255 : (phase == 1 || phase == 7 ? (byte)128 : (byte)0);
                }
            }
            return alpha;
        }

        /// <summary>枠が不透明、窓が一様に薄い、ホームドアのような絵です。</summary>
        private static byte[] Window(int windowSize)
        {
            var alpha = new byte[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    bool inside = x >= 4 && x < 4 + windowSize && y >= 4 && y < 4 + windowSize;
                    bool frame = x < 2 || y < 2 || x >= Size - 2 || y >= Size - 2;
                    alpha[y * Size + x] = inside ? (byte)96 : (frame ? (byte)255 : (byte)0);
                }
            }
            return alpha;
        }

        [Fact]
        public void FenceIsStencil()
        {
            AlphaShape shape = AlphaShape.Of(Fence(), Size, Size);

            Assert.True(shape.IsStencil, shape.Reason);
            // ふちの画素は、どれも隣に透明か不透明を持ちます。
            Assert.Equal(0, shape.Inside);
        }

        [Theory]
        [InlineData(8)]
        [InlineData(24)]
        [InlineData(48)]
        public void TranslucentWindowIsNotStencil(int windowSize)
        {
            // 窓が小さくても見分けられないといけません。全体に占める面積は小さくても、
            // その内側の画素はすべて中間だからです。
            AlphaShape shape = AlphaShape.Of(Window(windowSize), Size, Size);

            Assert.False(shape.IsStencil);
            Assert.StartsWith("inside/middle=", shape.Reason);
        }

        [Fact]
        public void FullyOpaqueIsNotStencil()
        {
            var alpha = new byte[Size * Size];
            for (int i = 0; i < alpha.Length; i++) alpha[i] = 255;

            AlphaShape shape = AlphaShape.Of(alpha, Size, Size);

            Assert.False(shape.IsStencil);
            Assert.StartsWith("clear=", shape.Reason);
        }

        [Fact]
        public void SmoothGradientIsNotStencil()
        {
            // 端から端へ薄れていく板です。ぼかした絵なので抜きではありません。
            var alpha = new byte[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++) alpha[y * Size + x] = (byte)(x * 255 / (Size - 1));
            }

            AlphaShape shape = AlphaShape.Of(alpha, Size, Size);

            Assert.False(shape.IsStencil);
        }

        [Fact]
        public void HardCutIsStencil()
        {
            // 透明と不透明しかない、色抜きで作った絵です。中間がないので必ず抜きです。
            var alpha = new byte[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++) alpha[y * Size + x] = x % 4 == 0 ? (byte)255 : (byte)0;
            }

            AlphaShape shape = AlphaShape.Of(alpha, Size, Size);

            Assert.True(shape.IsStencil, shape.Reason);
            Assert.Equal(0, shape.Middle);
            Assert.False(shape.IsSoft);
        }

        [Fact]
        public void FenceEdgesAreNotSoft()
        {
            // 縁の半端な画素は、拡大や縮小でできたものです。ぼかした絵ではありません。
            Assert.False(AlphaShape.Of(Fence(), Size, Size).IsSoft);
        }

        [Fact]
        public void DirtWithoutClearTexelsIsSoft()
        {
            // 全体が薄い汚れの板です。抜けた画素がほとんどなくても、ぼかした絵として扱います。
            // 硬く抜くとまだらになるので、このような面を含むモデルは合成を切りません。
            var alpha = new byte[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++) alpha[y * Size + x] = (byte)(60 + (x + y) % 40);
            }

            AlphaShape shape = AlphaShape.Of(alpha, Size, Size);

            Assert.False(shape.IsStencil);
            Assert.True(shape.IsSoft);
        }
    }
}
