using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 古い形が残った取り置きの影マップを、どのカスケードからいっしょに描き直すか (StaleCascades) のテストです。
    /// </summary>
    public class StaleCascadesTests
    {
        [Fact]
        public void WithoutLinksNearestFirstOnePerFrameAndC0AtOnce()
        {
            var links = new int[4];
            // つながりが無ければ今までどおり、手前の 0 番と、ほかで近い 1 枚です。
            Assert.Equal(0b0011, StaleCascades.Pick(0b1111, links, 4));
            Assert.Equal(0b0100, StaleCascades.Pick(0b1100, links, 4));
            Assert.Equal(0b0001, StaleCascades.Pick(0b0001, links, 4));
            Assert.Equal(0, StaleCascades.Pick(0, links, 4));
        }

        [Fact]
        public void ObjectSpanningCascadesRedrawsThemTogether()
        {
            var links = new int[4];
            // 1 つの物が 0〜3 番にかかる (ChangeAlpha で影を落とし始めた長い建物など)。
            StaleCascades.Link(links, 0b1111);
            Assert.Equal(0b1111, StaleCascades.Pick(0b1111, links, 4));
        }

        [Fact]
        public void LinksAreFollowedTransitively()
        {
            var links = new int[4];
            // 物 A が 1・2 番に、物 B が 2・3 番にかかります。どこかで分けると、どちらかの影が境で古い形と新しい形に分かれます。
            StaleCascades.Link(links, 0b0110);
            StaleCascades.Link(links, 0b1100);
            Assert.Equal(0b1110, StaleCascades.Pick(0b1110, links, 4));
            Assert.Equal(0b1110, StaleCascades.Group(links, 3, 4));
        }

        [Fact]
        public void SeparateObjectsKeepTheOnePerFrameSpread()
        {
            var links = new int[4];
            // 物 A は 1・2 番、物 B は 3 番だけにかかります。B は次のフレームへ回します。
            StaleCascades.Link(links, 0b0110);
            Assert.Equal(0b0110, StaleCascades.Pick(0b1110, links, 4));
            // 0 番が古いときは、0 番のつながりと、ほかの近い 1 組です。
            var nearLinks = new int[4];
            StaleCascades.Link(nearLinks, 0b0011);
            Assert.Equal(0b0111, StaleCascades.Pick(0b0111, nearLinks, 4));
        }

        [Fact]
        public void PickNeverIncludesCascadesThatAreNotStale()
        {
            var links = new int[4];
            StaleCascades.Link(links, 0b1111);
            // 3 番はもう描き直してあります (余白が尽きて描き直した、など)。
            Assert.Equal(0b0111, StaleCascades.Pick(0b0111, links, 4));
            // カスケードが 2 枚のときは、2 番より奥を返しません。
            Assert.Equal(0b0011, StaleCascades.Pick(0b1111, links, 2));
        }
    }
}
