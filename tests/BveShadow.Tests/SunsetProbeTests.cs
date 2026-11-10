using System;
using System.IO;
using System.Numerics;

using BveShadow.Core;
using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 季節を選んだ時刻による変化で、日没後 (夏 → 冬に変えた夕方など) に画面が一度暗くなってから明るく戻る不具合の試験です。
    /// 描画側は太陽を 1.5 度より下へ向けないので、日没後の影マップは地平線すれすれの光で描かれ、SunProbe が開けた所でも「地下」と判定していました。
    /// 地下の度合いの分だけ時刻の倍率を 1 へ戻すので (BlockLight)、夜の光が路線の昼の光に戻っていました。
    /// </summary>
    public class SunsetProbeTests
    {
        private static readonly LightColors Bve = new LightColors(new Vector3(0.9f, 0.85f, 0.8f), new Vector3(0.45f, 0.5f, 0.55f));

        private static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

        private static LightColors Applied(double elevation, float probeAbove)
        {
            BlockLightParams p = BlockLightParams.Neutral;
            p.TimeDiffuseGain = DayLight.SunGain(elevation);
            p.TimeAmbientGain = DayLight.AmbientGain(elevation);
            BlockLight.Compute(in Bve, BlockLightSample.Outside(0f), probeAbove, true, false, in p, out LightColors undimmed, out LightColors applied);
            return applied;
        }

        [Fact]
        public void UndergroundProbeUndoesTheNightLight()
        {
            // 冬の 17:30 (東京) の太陽は高さ −11 度ほどです。地上と判定していれば夜の光、地下と判定すると路線の昼の光のままです。
            // これが「暗くなったあと、線路も物も明るく戻る」見え方です (SunProbe が地下へ寄るのに 1〜2 秒かかります)。
            LightColors above = Applied(-11.3, 1f);
            LightColors underground = Applied(-11.3, 0f);
            Assert.True(Luminance(above.Diffuse + above.Ambient) < 0.25f * Luminance(Bve.Diffuse + Bve.Ambient));
            Assert.Equal(Bve.Diffuse, underground.Diffuse);
            Assert.Equal(Bve.Ambient, underground.Ambient);
        }

        [Fact]
        public void ProbeIsNotTrustedBelowTheClampedSun()
        {
            // 描画側が影マップに使う太陽の高さの下限 (ShadowRenderer の Math.Max(elevation, 1.5)) より上で、余裕を見た値です。
            Assert.True(DayLight.ProbeMinElevation > 1.5);
            Assert.True(DayLight.SunProbeUsable(double.NaN));
            Assert.True(DayLight.SunProbeUsable(3));
            Assert.True(DayLight.SunProbeUsable(15.6));
            Assert.False(DayLight.SunProbeUsable(2.9));
            Assert.False(DayLight.SunProbeUsable(1.5));
            Assert.False(DayLight.SunProbeUsable(-11.3));
        }

        [Fact]
        public void ProbeUsableCoversEveryElevationWhereTheSunStillCastsShadows()
        {
            // 判定を使わない高さでは、直射光はもう弱いはずです (日なたと日陰の差が小さいので、地上とみなしても見た目は変わりません)。
            for (double e = -30; e < DayLight.ProbeMinElevation; e += 0.25)
                Assert.True(DayLight.SunPower(e) < 0.45f, $"高さ {e} 度で直射光 {DayLight.SunPower(e)}");
        }

        [Fact]
        public void ShaderIgnoresTheShadowMapAfterSunsetButKeepsTheForcedUnderground()
        {
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SunProbe.hlsl"));
            int gate = source.IndexOf("if (g_CabParams.w > 0.95 || (g_CabParams.w > 0 && cover < g_CabParams.w))", StringComparison.Ordinal);
            int force = source.IndexOf("target *= 1 - force;", StringComparison.Ordinal);
            Assert.True(gate > 0, "日没後の分岐がありません。");
            Assert.True(force > gate, "覆いと背景の判定 (force) は、日没後の分岐のあとに掛けます (夜のトンネルを地下とみなすため)。");
            Assert.Contains("target = 1;", source.Substring(gate, force - gate));
        }

        [Fact]
        public void NightReceiverSkipStillFiresWhenTheSunTestIsOff()
        {
            // 日没後に地上とみなすと、時刻による変化の光の向き (ShadowExtension の UseSunDirection) は、描画側が地平線の 1.5 度上に留めた太陽になります。
            // その向きでは DaylightFactor (光の高さから MinSunElevation を引いて 3 度で割った値) が 0 以下なので、夜の受け手の省略
            // (nightReceivers: CoveredShadow == 0 && DaylightFactor <= 0) が効き、この修正で夜の GPU の仕事は増えません。曇りで真上へ寄せる分も、地平線近くでは寄せません。
            ShadowSettings defaults = ShadowSettings.Default;
            Assert.Equal(0f, defaults.CoveredShadow);
            const double clampedPitch = 1.5;
            Assert.False(DayLight.SunProbeUsable(clampedPitch));
            foreach (float tilt in new[] { 0f, 0.3f, 0.7f, 1f })
            {
                for (double yaw = 0; yaw < 360; yaw += 45)
                {
                    double pitch = clampedPitch * Math.PI / 180, y = yaw * Math.PI / 180;
                    var toLight = new Vector3((float)(Math.Cos(pitch) * Math.Sin(y)), (float)Math.Sin(pitch), (float)(Math.Cos(pitch) * Math.Cos(y)));
                    toLight = ShadowMath.TiltTowardZenith(toLight, tilt, Vector3.UnitY, defaults.MinSunElevation);
                    double elevation = Math.Asin(Math.Max(-1, Math.Min(1, toLight.Y / toLight.Length()))) * 180 / Math.PI;
                    double daylight = Math.Max(0, Math.Min(1, (elevation - defaults.MinSunElevation) / 3.0));
                    Assert.True(daylight <= 0, $"曇り {tilt}、方位 {yaw} 度で DaylightFactor {daylight}");
                }
            }

            // 描画側の式と省略の条件が、上の前提のままかを確かめます。省略の条件は SunProbe の値に依りません。
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ShadowRenderer.cs"));
            Assert.Contains("pitchDegrees = Math.Max(elevation, 1.5);", source);
            Assert.Contains("double t = (elevation - start) / 3.0;", source);
            string skip = Array.Find(source.Split('\n'), line => line.Contains("bool nightReceivers ="));
            Assert.NotNull(skip);
            Assert.Contains("Settings.CoveredShadow == 0 && DaylightFactor(scene) <= 0", skip);
            Assert.DoesNotContain("ProbeAbove", skip);
            Assert.DoesNotContain("SunTestOff", skip);
        }

        [Fact]
        public void NightReceiverSkipReadsTheSunHeightInTheGroundFrame()
        {
            // 装置の光はカメラの座標で渡されます。勾配やカメラの傾きで、地平線の 1.5 度上に留めた太陽が、カメラの座標では 2 度 (MinSunElevation) を超えます。
            ShadowSettings defaults = ShadowSettings.Default;
            double pitch = 1.5 * Math.PI / 180;
            var travelStable = -new Vector3(0, (float)Math.Sin(pitch), (float)Math.Cos(pitch));
            foreach (double tiltDegrees in new[] { -5.0, -1.0, 0.6, 3.0, 10.0 })
            {
                // カメラを横の軸で傾けます (上り・下り勾配、見上げた運転台)。
                Matrix4x4 stableFromCamera = Matrix4x4.CreateRotationX((float)(tiltDegrees * Math.PI / 180)) * Matrix4x4.CreateTranslation(120, 4, -900);
                Assert.True(Matrix4x4.Invert(stableFromCamera, out Matrix4x4 cameraFromStable));
                Vector3 device = ShadowMath.TransformDirection(travelStable, cameraFromStable);
                Vector3 back = ShadowMath.TransformDirection(ShadowMath.TransformDirection(device, Matrix4x4.Identity), stableFromCamera);
                double elevation = Math.Asin(-back.Y / back.Length()) * 180 / Math.PI;
                Assert.InRange(elevation, 1.49, 1.51);
                Assert.True((elevation - defaults.MinSunElevation) / 3.0 <= 0, $"カメラの傾き {tiltDegrees} 度");
            }
            // カメラの座標のまま読むと、0.6 度の傾きで 2 度を超えることがあります (この修正の前の式)。
            {
                Matrix4x4 stableFromCamera = Matrix4x4.CreateRotationX((float)(-0.6 * Math.PI / 180));
                Assert.True(Matrix4x4.Invert(stableFromCamera, out Matrix4x4 cameraFromStable));
                Vector3 a = ShadowMath.TransformDirection(travelStable, cameraFromStable);
                Matrix4x4.Invert(Matrix4x4.CreateRotationX((float)(0.6 * Math.PI / 180)), out Matrix4x4 other);
                Vector3 b = ShadowMath.TransformDirection(travelStable, other);
                double worst = Math.Max(Math.Asin(-a.Y), Math.Asin(-b.Y)) * 180 / Math.PI;
                Assert.True(worst > defaults.MinSunElevation, $"カメラの座標での高さ {worst}");
            }

            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ShadowRenderer.cs"));
            int at = source.IndexOf("private float DaylightFactor(SceneState scene)", StringComparison.Ordinal);
            Assert.True(at > 0);
            string body = source.Substring(at, 500);
            Assert.Contains("if (scene.HasStableSpace)", body);
            Assert.Contains("ShadowMath.TransformDirection(ShadowMath.TransformDirection(direction, scene.ViewMatrix), scene.StableFromCamera)", body);
        }

        [Fact]
        public void LowSunCoverRuleNeedsACoverReading()
        {
            // 覆いの割合が出ないフレーム (地図が無い、地図の中の点が足りない) では、覆いを見ません。SunProbe.hlsl は覆いを 0 と読むので、
            // 見させると低い光のトンネルを地上とみなし、覆いの判定 (SkyCoverJudge) も働かないので、地下と判定する手がかりが無くなります。
            Assert.Equal(DayLight.LowSunCover, DayLight.SunProbeCoverNeeded(6, true, SkyCover.MinTaps, SkyCover.MinTaps));
            Assert.Equal(DayLight.LowSunCover, DayLight.SunProbeCoverNeeded(6, true, SkyCover.TapCount, SkyCover.MinTaps));
            Assert.Equal(0f, DayLight.SunProbeCoverNeeded(6, false, SkyCover.TapCount, SkyCover.MinTaps));
            Assert.Equal(0f, DayLight.SunProbeCoverNeeded(6, true, SkyCover.MinTaps - 1, SkyCover.MinTaps));
            // 線路が見つからないとき (カメラが線路から離れている) の点は、運転台の上の 3 つだけです。
            Assert.Equal(0f, DayLight.SunProbeCoverNeeded(6, true, 3, SkyCover.MinTaps));
            Assert.Equal(0f, DayLight.SunProbeCoverNeeded(35, true, SkyCover.TapCount, SkyCover.MinTaps));

            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SkyCoverMap.cs"));
            Assert.Contains("SunTestCover = DayLight.SunProbeCoverNeeded(DayLight.ElevationOf(scene.TravelStable.Y), cover, CoverTapCount, SkyCover.MinTaps),", source);
            // シェーダーが数える点の数の下限も同じ値です。
            Assert.Contains("extras.CabBias, SkyCover.MinTaps,", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SunProbe.cs")));
        }

        [Fact]
        public void LowSunNeedsCoverBeforeTheShadowMapMayCallItUnderground()
        {
            // 低い光 (路線の Light.Direction が低い路線、朝夕) は、開けた所でも線路脇の建物に遮られます。上に物が無ければ地下とみなしません。
            Assert.Equal(DayLight.LowSunCover, DayLight.SunProbeCoverNeeded(1.5));
            Assert.Equal(DayLight.LowSunCover, DayLight.SunProbeCoverNeeded(3));
            Assert.Equal(DayLight.LowSunCover, DayLight.SunProbeCoverNeeded(6));
            Assert.Equal(DayLight.LowSunCover, DayLight.SunProbeCoverNeeded(11.9));
            // 高い光と、高さが分からないときは今までどおり (覆いを見ません) です。
            Assert.Equal(0f, DayLight.SunProbeCoverNeeded(12));
            Assert.Equal(0f, DayLight.SunProbeCoverNeeded(35));
            Assert.Equal(0f, DayLight.SunProbeCoverNeeded(double.NaN));
            // シェーダーは 0.95 より大きい値を「判定を使わない」(日没後) と読むので、覆いの割合はそれより小さくします。
            Assert.InRange(DayLight.LowSunCover, 0.05f, 0.9f);
            Assert.True(DayLight.LowSunElevation > DayLight.ProbeMinElevation);
        }

        [Fact]
        public void LowSunCoverIsReachedInATunnelButNotUnderABridge()
        {
            // 覆いを調べる点は 16 点 (運転台 3、前 9、後ろ 4) です。トンネルの中では全部、運転台が入口に着いたときは前の 9 点が覆われます。
            Assert.Equal(16, SkyCover.TapCount);
            Assert.True(16 / 16f >= DayLight.LowSunCover);
            Assert.True(9 / 16f >= DayLight.LowSunCover);
            // 運転台が出口を出たとき (後ろの 4 点と運転台の 3 点だけ) と、幅 25 m ほどの跨線橋の下 (運転台の 3 点と前後 2 点ずつ) では届きません。
            Assert.True(7 / 16f < DayLight.LowSunCover);
            // 全部覆われた所を地下とみなす判定 (SkyCoverJudge) より先に効きます。
            Assert.True(DayLight.LowSunCover < SkyCoverJudge.ReleaseCover);
        }

        [Theory]
        [InlineData(-1f, 90.0)]
        [InlineData(0f, 0.0)]
        [InlineData(-0.5f, 30.0)]
        [InlineData(-0.052336f, 3.0)]
        public void ElevationComesFromTheDownwardPartOfTheLight(float travelY, double expected)
        {
            Assert.Equal(expected, DayLight.ElevationOf(travelY), 3);
        }

        [Fact]
        public void ShaderKeepsTheForcedUndergroundAfterTheLowSunGateAndReadsTheCoverFirst()
        {
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SunProbe.hlsl"));
            int cover = source.IndexOf("float cover = g_Sample.w > 0.5 && counted >= g_CabParams.z ? covered / max(counted, 1) : 0;", StringComparison.Ordinal);
            int gate = source.IndexOf("cover < g_CabParams.w", StringComparison.Ordinal);
            int force = source.IndexOf("target *= 1 - force;", StringComparison.Ordinal);
            Assert.True(cover > 0 && gate > cover, "覆いの割合は、低い太陽の分岐より前に求めます。");
            Assert.True(force > gate, "覆いと背景の判定 (force) は、低い太陽の分岐のあとに掛けます (低い太陽のトンネルを地下とみなすため)。");
        }
    }
}
