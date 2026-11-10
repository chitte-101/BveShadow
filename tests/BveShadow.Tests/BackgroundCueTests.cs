using System;
using System.Numerics;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>背景の暗さ (地下の手がかり) の、背景の表・平均の明るさ・地下とみなす判定の試験です。</summary>
    public class BackgroundCueTests
    {
        /// <summary>
        /// 西武有楽町線の形をまねた表です。0 m の明るい空 (0)、10000 m に空 (0) と真っ黒 (1) を続けて書き (後に書いた真っ黒が勝ちます)、
        /// 22075 m で明るい空 (0) に戻ります。
        /// </summary>
        private static BackgroundCue SubwayLike()
        {
            var cue = new BackgroundCue();
            cue.SetChanges(new double[] { 0, 10000, 10000, 22075 }, new[] { 0, 0, 1, 0 }, 2);
            cue.SetLuminance(0, 0.91f);
            cue.SetLuminance(1, 0f);
            return cue;
        }

        [Fact]
        public void BackgroundAtLocationTakesLastChangeAtOrBefore()
        {
            BackgroundCue cue = SubwayLike();
            Assert.Equal(4, cue.ChangeCount);
            Assert.Equal(2, cue.ModelCount);
            Assert.Equal(1, cue.DarkModelCount);

            Assert.Equal(-1, cue.ModelAt(-5));
            Assert.Equal(0, cue.ModelAt(0));
            Assert.Equal(0, cue.ModelAt(9999.9));
            // 同じ距離程に 2 つ書いたら、後に書いたほうです。
            Assert.Equal(1, cue.ModelAt(10000));
            Assert.Equal(1, cue.ModelAt(19995));
            Assert.Equal(1, cue.ModelAt(22074.9));
            Assert.Equal(0, cue.ModelAt(22075));
            Assert.Equal(0, cue.ModelAt(50000));
            Assert.Equal(-1, cue.ModelAt(double.NaN));
        }

        [Fact]
        public void ChangesAreSortedKeepingWrittenOrderForSameLocation()
        {
            var cue = new BackgroundCue();
            // 並びが崩れていても距離程の順に直し、同じ距離程は書いた順のまま (後に書いた 2 が勝つ) にします。範囲の外の番号は分からない (−1) にします。
            cue.SetChanges(new double[] { 500, 100, 500, 300 }, new[] { 1, 0, 2, 7 }, 3);
            Assert.Equal(100, cue.ChangeLocation(0));
            Assert.Equal(300, cue.ChangeLocation(1));
            Assert.Equal(-1, cue.ChangeModel(1));
            Assert.Equal(0, cue.ModelAt(200));
            Assert.Equal(-1, cue.ModelAt(400));
            Assert.Equal(2, cue.ModelAt(500));
            Assert.True(float.IsNaN(cue.LuminanceOf(2)));
        }

        [Fact]
        public void DarkBackgroundInDaytimeCountsAsUnderground()
        {
            BackgroundCue cue = SubwayLike();
            Assert.False(cue.Update(5000, 1));
            Assert.False(cue.Underground);

            // 小竹向原 (19995 m) は真っ黒な背景の中です。昼なので地下とみなします。
            Assert.True(cue.Update(19995, 1));
            Assert.True(cue.Underground);
            Assert.Equal(1, cue.CurrentModel);
            Assert.Equal(0f, cue.CurrentLuminance);

            // 地上に出て空の背景に戻ったら、すぐにやめます (SunProbe が前の値から少しずつ寄せます)。
            Assert.True(cue.Update(22100, 1));
            Assert.False(cue.Underground);
        }

        [Fact]
        public void NeverUsedAtNight()
        {
            BackgroundCue cue = SubwayLike();
            Assert.False(cue.Update(19995, 0));
            Assert.False(cue.Underground);
            Assert.False(cue.Update(19995, BackgroundCue.DayEnter - 0.01f));
            Assert.False(cue.Underground);
            Assert.False(cue.Update(19995, float.NaN));
            Assert.False(cue.Underground);
        }

        [Fact]
        public void DayCycleNightKeepsTheCueOnARouteBuiltForDaytime()
        {
            // 時刻による変化の夜 (今の光の昼の度合いは 0) でも、路線がもともと昼として作られていれば、真っ黒な背景の所は地下です。
            // 日没後は SunProbe が影マップの判定を使わないので、天井の物が無い地下を見分けられるのはこの手がかりだけです。
            BackgroundCue cue = SubwayLike();
            float night = BackgroundCue.DayFactor(0f, true, 1f);
            Assert.Equal(1f, night);
            Assert.True(cue.Update(19995, night));
            Assert.True(cue.Underground);
            // 朝夕 (太陽の強さが入る値に届かない) も同じです。昼は今までどおり、今の光で決まります。
            Assert.Equal(1f, BackgroundCue.DayFactor(0.3f, true, 1f));
            Assert.Equal(0.9f, BackgroundCue.DayFactor(0.9f, true, 0.6f));
            // 地上に出て空の背景に戻ったら、夜でもやめます。
            Assert.True(cue.Update(22100, night));
            Assert.False(cue.Underground);

            // 夜として作られた路線 (BVE の光が暗い) では、背景が暗くて当たり前なので使いません。
            cue = SubwayLike();
            Assert.False(cue.Update(19995, BackgroundCue.DayFactor(0f, true, 0.1f)));
            Assert.False(cue.Underground);
            // 時刻による変化を使わないときと、路線の光が分からないときは、今までどおりです。
            Assert.Equal(0f, BackgroundCue.DayFactor(0f, false, 1f));
            Assert.Equal(0.2f, BackgroundCue.DayFactor(0.2f, true, float.NaN));
        }

        [Fact]
        public void RendererComparesTheRouteLightWhenTheDayCycleIsOn()
        {
            // 描画側は、時刻による変化を使うときだけ、BVE が付けたままの光 (RouteBaseLight) の昼の度合いと比べます。
            string source = System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "BackgroundDarkness.cs"));
            Assert.Contains("day = BackgroundCue.DayFactor(day, true, routeDay);", source);
            Assert.Contains("RouteBaseLight.Value", source);
            string light = System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "ShadowExtension.Light.cs"));
            Assert.Contains("Renderer.RouteBaseLight = TrainBaseLight;", light);
        }

        [Fact]
        public void DayFactorHasHysteresis()
        {
            BackgroundCue cue = SubwayLike();
            Assert.True(cue.Update(19995, BackgroundCue.DayEnter));
            // 夕方に昼の度合いが少し下がっても、入る値と出る値の間なら地下のままです。
            Assert.False(cue.Update(19996, 0.3f));
            Assert.True(cue.Underground);
            Assert.False(cue.Update(19997, BackgroundCue.DayLeave));
            Assert.True(cue.Underground);
            // 夜になったらやめ、昼の度合いが入る値に戻るまでは地下とみなしません。
            Assert.True(cue.Update(19998, BackgroundCue.DayLeave - 0.01f));
            Assert.False(cue.Underground);
            Assert.False(cue.Update(19999, 0.4f));
            Assert.False(cue.Underground);
            Assert.True(cue.Update(20000, 0.6f));
            Assert.True(cue.Underground);
        }

        [Fact]
        public void JumpGoesStraightToTheBackgroundThere()
        {
            BackgroundCue cue = SubwayLike();
            Assert.False(cue.Update(30000, 1));
            // 地上の駅から地下の駅へ跳んでも、跳んだ先の背景で決めます (持ち越すものはありません)。
            Assert.True(cue.Update(19995, 1));
            Assert.True(cue.Update(5000, 1));
            Assert.False(cue.Underground);
        }

        [Fact]
        public void UnknownOrMissingBackgroundIsNotUsed()
        {
            var none = new BackgroundCue();
            Assert.Equal(0, none.ChangeCount);
            Assert.False(none.Update(100, 1));
            Assert.Equal(-1, none.CurrentModel);

            // 明るさが分からない背景 (テクスチャを読めなかったもの) は、暗いとはみなしません。
            var unknown = new BackgroundCue();
            unknown.SetChanges(new double[] { 0 }, new[] { 0 }, 1);
            Assert.False(unknown.Update(100, 1));
            Assert.True(float.IsNaN(unknown.CurrentLuminance));
            Assert.Equal(0, unknown.DarkModelCount);

            // 最初の変わり目より手前も使いません。
            BackgroundCue cue = SubwayLike();
            cue.SetChanges(new double[] { 10000 }, new[] { 1 }, 2);
            cue.SetLuminance(1, 0);
            Assert.False(cue.Update(9000, 1));
            Assert.True(cue.Update(10000, 1));

            cue.Clear();
            Assert.Equal(0, cue.ChangeCount);
            Assert.False(cue.Underground);
            Assert.False(cue.Update(10000, 1));
        }

        [Fact]
        public void DarkThresholdIsStrict()
        {
            Assert.True(BackgroundCue.IsDark(0));
            Assert.True(BackgroundCue.IsDark(0.049f));
            Assert.False(BackgroundCue.IsDark(BackgroundCue.DarkLuminance));
            Assert.False(BackgroundCue.IsDark(0.5f));
            Assert.False(BackgroundCue.IsDark(float.NaN));

            var cue = new BackgroundCue();
            cue.SetChanges(new double[] { 0 }, new[] { 0 }, 1);
            // 夜空のような暗い青 (平均 0.06) は真っ黒ではありません。
            cue.SetLuminance(0, 0.06f);
            Assert.False(cue.Update(10, 1));
            cue.SetLuminance(0, -1);
            Assert.Equal(0f, cue.LuminanceOf(0));
            Assert.True(cue.Update(10, 1));
        }

        [Fact]
        public void MeanColorReadsBgraAndIgnoresAlpha()
        {
            // 2 × 2 画素: 黒、白、赤 (透明)、青。並びは B、G、R、A です。
            byte[] pixels =
            {
                0, 0, 0, 255,
                255, 255, 255, 255,
                0, 0, 255, 0,
                255, 0, 0, 255,
            };
            Vector3 mean = BackgroundCue.MeanColor(pixels, 2, 2);
            Assert.Equal(0.5f, mean.X, 4);
            Assert.Equal(0.25f, mean.Y, 4);
            Assert.Equal(0.5f, mean.Z, 4);

            Vector3 black = BackgroundCue.MeanColor(new byte[16 * 4], 4, 4);
            Assert.Equal(0f, BackgroundCue.Luminance(black));

            Assert.True(float.IsNaN(BackgroundCue.MeanColor(new byte[4], 2, 2).X));
            Assert.True(float.IsNaN(BackgroundCue.MeanColor(null, 1, 1).X));
            Assert.True(float.IsNaN(BackgroundCue.MeanColor(new byte[4], 0, 1).X));
        }

        [Fact]
        public void MaterialLuminanceUsesTextureAsIs()
        {
            Assert.Equal(1f, BackgroundCue.Luminance(Vector3.One), 4);

            // テクスチャがあれば、材質の色で暗くしません (BVE が背景を照らすかが分からないため、暗いと取り違えないようにします)。
            float sky = BackgroundCue.MaterialLuminance(true, new Vector3(0.9f), Vector3.Zero, Vector3.Zero);
            Assert.Equal(0.9f, sky, 4);
            float black = BackgroundCue.MaterialLuminance(true, Vector3.Zero, Vector3.One, Vector3.One);
            Assert.Equal(0f, black);

            // テクスチャが無ければ、拡散色と自己発光の色を足したもの (1 まで) です。
            Assert.Equal(0f, BackgroundCue.MaterialLuminance(false, Vector3.One, Vector3.Zero, Vector3.Zero));
            Assert.Equal(1f, BackgroundCue.MaterialLuminance(false, Vector3.Zero, new Vector3(0.8f), new Vector3(0.5f)), 4);
            float blue = BackgroundCue.MaterialLuminance(false, Vector3.Zero, new Vector3(0, 0, 0.3f), Vector3.Zero);
            Assert.Equal(0.0722f * 0.3f, blue, 4);
            Assert.True(BackgroundCue.IsDark(blue));
        }
    }
}
