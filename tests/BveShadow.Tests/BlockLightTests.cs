using System;
using System.Numerics;

using BveShadow.Core;
using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>ブロックごとの BVE の光 (仕様 6.7 の 13〜14) の試験です。</summary>
    public class BlockLightTests
    {
        private static readonly LightColors Bve = new LightColors(new Vector3(0.9f, 0.85f, 0.8f), new Vector3(0.45f, 0.5f, 0.55f));

        /// <summary>
        /// 今の ShadowExtension.OnMapLightApplied の光の色の計算を写したものです (向きは除く)。路線の指定が無いときは、これと同じ値になります。
        /// </summary>
        private static void OldOnMapLightApplied(LightColors bve, bool dark, bool tunnelStations, float stationFactor, float undergroundFactor,
            bool cycle, Vector3 sunGain, Vector3 ambientGain, Vector3 weatherDiffuse, Vector3 weatherAmbient, float tunnelAmbient,
            out LightColors light, out LightColors? undimmed)
        {
            float underground = dark ? undergroundFactor * (tunnelStations ? 1 - stationFactor : 1) : 0f;
            Vector3 diffuse = bve.Diffuse, ambient = bve.Ambient;
            if (cycle)
            {
                float sky = 1 - undergroundFactor;
                diffuse = diffuse * Vector3.Lerp(Vector3.One, sunGain, sky);
                ambient = ambient * Vector3.Lerp(Vector3.One, ambientGain, sky);
            }
            diffuse = diffuse * weatherDiffuse;
            ambient = ambient * weatherAmbient;
            undimmed = null;
            if (underground > 0.001f)
            {
                undimmed = new LightColors(diffuse, ambient);
                float a = 1 - underground * (1 - tunnelAmbient);
                diffuse = diffuse * new Vector3(1 - underground);
                ambient = ambient * new Vector3(a);
            }
            light = new LightColors(diffuse, ambient);
        }

        private static void AssertClose(Vector3 expected, Vector3 actual, float tolerance = 1e-6f)
        {
            Assert.InRange(Math.Abs(expected.X - actual.X), 0, tolerance);
            Assert.InRange(Math.Abs(expected.Y - actual.Y), 0, tolerance);
            Assert.InRange(Math.Abs(expected.Z - actual.Z), 0, tolerance);
        }

        [Theory]
        [InlineData(false, true, 0f, 0f, false)]
        [InlineData(true, true, 0f, 1f, false)]
        [InlineData(true, true, 0.4f, 0.8f, true)]
        [InlineData(true, false, 0.4f, 0.8f, true)]
        [InlineData(true, true, 1f, 1f, true)]
        [InlineData(false, true, 0.5f, 0.6f, true)]
        public void WithoutZonesMatchesCurrentLight(bool dark, bool tunnelStations, float stationFactor, float undergroundFactor, bool cycle)
        {
            var sunGain = new Vector3(1.1f, 0.9f, 0.6f);
            var ambientGain = new Vector3(0.7f, 0.8f, 1.0f);
            var weatherDiffuse = new Vector3(0.6f, 0.62f, 0.66f);
            var weatherAmbient = new Vector3(1.2f, 1.2f, 1.25f);
            const float TunnelAmbient = 0.35f;

            OldOnMapLightApplied(Bve, dark, tunnelStations, stationFactor, undergroundFactor, cycle, sunGain, ambientGain, weatherDiffuse, weatherAmbient, TunnelAmbient,
                out LightColors expected, out LightColors? expectedUndimmed);

            BlockLightParams p = BlockLightParams.Neutral;
            p.TimeDiffuseGain = cycle ? sunGain : Vector3.One;
            p.TimeAmbientGain = cycle ? ambientGain : Vector3.One;
            p.WeatherDiffuseGain = weatherDiffuse;
            p.WeatherAmbientGain = weatherAmbient;
            p.UndoWeatherUnderground = false;
            // ini の auto は、路線の指定が無ければ route と同じです。
            p.IniDark = dark ? 1f : float.NaN;
            p.TunnelStations = tunnelStations;
            BlockLightSample s = BlockLightSample.Outside(stationFactor);

            // 路線の指定が無い (Underground の Zone が無い) ので、遠いブロックも自列車の判定を使います。
            BlockLight.Compute(in Bve, in s, 1 - undergroundFactor, false, false, in p, out LightColors undimmed, out LightColors applied);

            AssertClose(expected.Diffuse, applied.Diffuse);
            AssertClose(expected.Ambient, applied.Ambient);
            if (expectedUndimmed.HasValue)
            {
                AssertClose(expectedUndimmed.Value.Diffuse, undimmed.Diffuse);
                AssertClose(expectedUndimmed.Value.Ambient, undimmed.Ambient);
            }
        }

        private static BlockLightSample DarkTunnel(float tunnelAmbient)
        {
            BlockLightSample s = BlockLightSample.Outside(0f);
            // Underground = yes、Platform = no、TunnelLighting = dark を重み 1 で重ねた値です。
            s.SunlitK = 0;
            s.SunlitC = 0;
            s.PlatformK = 0;
            s.PlatformC = 0;
            s.Dark = 1;
            s.TunnelAmbient = tunnelAmbient;
            s.DeclaredZone = true;
            return s;
        }

        [Fact]
        public void DarkZoneDimsAndKeepsTunnelAmbient()
        {
            BlockLightParams p = BlockLightParams.Neutral;
            p.IniDark = float.NaN;
            BlockLightSample s = DarkTunnel(0.12f);

            BlockLight.Compute(in Bve, in s, 1f, false, true, in p, out LightColors undimmed, out LightColors applied, out float dim, out float flat);

            Assert.Equal(1f, dim);
            Assert.Equal(0f, flat);
            AssertClose(Vector3.Zero, applied.Diffuse);
            AssertClose(Bve.Ambient * 0.12f, applied.Ambient);
            AssertClose(Bve.Diffuse, undimmed.Diffuse);

            // ini の route は区間の dark より強く、暗くしません。ini の TunnelAmbient も区間の値より強く効きます。
            p.IniDark = 0;
            BlockLight.Compute(in Bve, in s, 1f, false, true, in p, out undimmed, out applied, out dim, out flat);
            Assert.Equal(0f, dim);
            AssertClose(Bve.Diffuse, applied.Diffuse);
            p.IniDark = float.NaN;
            p.IniTunnelAmbient = 0.3f;
            BlockLight.Compute(in Bve, in s, 1f, false, true, in p, out undimmed, out applied);
            AssertClose(Bve.Ambient * 0.3f, applied.Ambient);
        }

        [Fact]
        public void PlatformKeepsLightWhenTunnelStations()
        {
            BlockLightParams p = BlockLightParams.Neutral;
            p.IniDark = float.NaN;
            BlockLightSample s = DarkTunnel(0.12f);
            s.PlatformC = 0.75f;

            BlockLight.Compute(in Bve, in s, 1f, false, true, in p, out LightColors undimmed, out LightColors applied, out float dim, out float flat);
            Assert.Equal(0.25f, dim, 6);

            p.TunnelStations = false;
            BlockLight.Compute(in Bve, in s, 1f, false, true, in p, out undimmed, out applied, out dim, out flat);
            Assert.Equal(1f, dim, 6);
        }

        [Fact]
        public void RouteDarkWithoutLocalLightsKeepsHalfAmbient()
        {
            BlockLightParams p = BlockLightParams.Neutral;
            p.IniDark = float.NaN;
            p.LocalLightsUnavailable = true;
            BlockLightSample s = DarkTunnel(0.12f);

            BlockLight.Compute(in Bve, in s, 1f, false, true, in p, out LightColors undimmed, out LightColors applied);
            AssertClose(Bve.Ambient * 0.5f, applied.Ambient);

            // 利用者が ini で dark を選んだときは、そのままです。
            p.IniDark = 1;
            BlockLight.Compute(in Bve, in s, 1f, false, true, in p, out undimmed, out applied);
            AssertClose(Bve.Ambient * 0.12f, applied.Ambient);
        }

        [Fact]
        public void FlatLightMovesDirectLightToAmbient()
        {
            BlockLightParams p = BlockLightParams.Neutral;
            BlockLightSample s = BlockLightSample.Outside(0f);
            s.FlatLight = 0.7f;
            p.RouteLight = 0.5f;

            BlockLight.Compute(in Bve, in s, 1f, false, false, in p, out LightColors undimmed, out LightColors applied, out float dim, out float flat);

            Assert.Equal(0.35f, flat, 6);
            AssertClose(Bve.Diffuse * 0.65f, applied.Diffuse);
            AssertClose(Bve.Ambient + Bve.Diffuse * 0.35f, applied.Ambient);
            // 弱める前の光 (信号用) は、向きの無い光にしません。
            AssertClose(Bve.Diffuse, undimmed.Diffuse);
        }

        [Fact]
        public void LightWhiteBalanceKeepsLuminanceAndLimitsGain()
        {
            Vector3 neutral = BlockLight.BalanceGain(6500, 0);
            AssertClose(Vector3.One, neutral, 1e-5f);

            Vector3 warm = BlockLight.BalanceGain(3200, 0);
            // 3200 K の光で照らした絵を白へ戻すので、青を強め、赤を弱めます。灰色の明るさは保ちます。
            Assert.True(warm.Z > 1 && warm.X < 1);
            Assert.Equal(1f, 0.2126f * warm.X + 0.7152f * warm.Y + 0.0722f * warm.Z, 4);

            Vector3 extreme = BlockLight.BalanceGain(2000, 1);
            Assert.True(extreme.Z <= BlockLight.MaxBalanceGain);
            Assert.True(extreme.X >= 0 && extreme.Y >= 0);

            BlockLightParams p = BlockLightParams.Neutral;
            BlockLightSample s = BlockLightSample.Outside(0f, p.BaseMired, 0);
            s.HasLightWb = true;
            s.LightMired = 1e6f / 3200;
            BlockLight.Compute(in Bve, in s, 1f, false, false, in p, out LightColors undimmed, out LightColors applied);
            AssertClose(Bve.Diffuse * warm, applied.Diffuse, 1e-4f);

            // RouteWhiteBalance = 0 なら掛けません。0.5 なら、ミレッドのずれが半分の色温度です。
            p.RouteWhiteBalance = 0;
            BlockLight.Compute(in Bve, in s, 1f, false, false, in p, out undimmed, out applied);
            AssertClose(Bve.Diffuse, applied.Diffuse);
            p.RouteWhiteBalance = 0.5f;
            BlockLight.Compute(in Bve, in s, 1f, false, false, in p, out undimmed, out applied);
            Vector3 half = BlockLight.BalanceGain(ColorTemperature.FromMired(p.BaseMired + 0.5f * (1e6f / 3200 - p.BaseMired)), 0);
            AssertClose(Bve.Diffuse * half, applied.Diffuse, 1e-4f);
        }

        [Fact]
        public void WeatherAndTimeAreUndoneUnderground()
        {
            BlockLightParams p = BlockLightParams.Neutral;
            p.TimeDiffuseGain = new Vector3(0.2f);
            p.TimeAmbientGain = new Vector3(0.4f);
            p.WeatherDiffuseGain = new Vector3(0.6f);
            p.WeatherAmbientGain = new Vector3(1.2f);
            p.UndoWeatherUnderground = true;
            p.IniDark = 0;

            // 地下 (U = 1) では、時刻と天候の倍率を 1 へ戻します。
            BlockLightSample tunnel = DarkTunnel(0.12f);
            BlockLight.Compute(in Bve, in tunnel, 1f, false, true, in p, out LightColors undimmed, out LightColors applied);
            AssertClose(Bve.Diffuse, undimmed.Diffuse);
            AssertClose(Bve.Ambient, undimmed.Ambient);

            // 地上 (U = 0) では全部掛けます。
            BlockLightSample ground = BlockLightSample.Outside(0f);
            BlockLight.Compute(in Bve, in ground, 1f, false, true, in p, out undimmed, out applied);
            AssertClose(Bve.Diffuse * 0.2f * 0.6f, applied.Diffuse);
            AssertClose(Bve.Ambient * 0.4f * 1.2f, applied.Ambient);

            // 路線の指定が無いとき (UndoWeatherUnderground = false) は、今までどおり天候を地下でも掛けます。
            p.UndoWeatherUnderground = false;
            BlockLight.Compute(in Bve, in tunnel, 1f, false, true, in p, out undimmed, out applied);
            AssertClose(Bve.Diffuse * 0.6f, undimmed.Diffuse);
        }

        [Fact]
        public void FarUndeclaredBlocksCountAsGroundOnlyWithUndergroundZones()
        {
            BlockLightParams p = BlockLightParams.Neutral;
            p.IniDark = 1;
            BlockLightSample undeclared = BlockLightSample.Outside(0f);

            // 自列車はトンネルの中 (SunProbe の判定 0)。Underground の Zone がある路線では、遠いブロックは地上とみなします。
            BlockLight.Compute(in Bve, in undeclared, 0f, false, true, in p, out LightColors undimmed, out LightColors applied, out float dim, out float flat);
            Assert.Equal(0f, dim);
            // 自列車から 50 m 以内なら、SunProbe の判定を使います。
            BlockLight.Compute(in Bve, in undeclared, 0f, true, true, in p, out undimmed, out applied, out dim, out flat);
            Assert.Equal(1f, dim);
            // Underground の Zone が無ければ、今と同じく画面全体で自列車の判定を使います。
            BlockLight.Compute(in Bve, in undeclared, 0f, false, false, in p, out undimmed, out applied, out dim, out flat);
            Assert.Equal(1f, dim);
        }

        private static ShadowSettings Parse(params string[] lines)
        {
            var warnings = new System.Collections.Generic.List<string>();
            var all = new System.Collections.Generic.List<string> { "[Shadow]", "IniVersion = 2" };
            all.AddRange(lines);
            ShadowSettings settings = ShadowSettings.Parse(all, warnings);
            Assert.Empty(warnings);
            return settings;
        }

        [Theory]
        [InlineData("clear")]
        [InlineData("overcast")]
        public void WithoutProfileWeatherIsUndoneUnderground(string weather)
        {
            // 路線の指定が無くても、利用者が選んだ天候は地下では外し、路線の光に戻します (半蔵門線のトンネルが晴天のときだけ暗くなっていた不具合)。
            ShadowSettings settings = Parse("Weather = " + weather);
            BlockLightParams p = BlockLightParams.FromSettings(settings, false);
            Assert.True(p.UndoWeatherUnderground);
            BlockLightSample s = BlockLightSample.Outside(0f, p.BaseMired, p.BaseTint);

            // 地下 (SunProbe の判定 0) では、天候の倍率を掛けない路線の光のままです。
            BlockLight.Compute(in Bve, in s, 0f, true, false, in p, out LightColors undimmed, out LightColors applied);
            AssertClose(Bve.Diffuse, applied.Diffuse);
            AssertClose(Bve.Ambient, applied.Ambient);
            AssertClose(Bve.Diffuse, undimmed.Diffuse);

            // 地上では天候の倍率をそのまま掛けます (今までと 1 ビットも違いません)。
            BlockLight.Compute(in Bve, in s, 1f, true, false, in p, out undimmed, out applied);
            Assert.Equal(Bve.Diffuse * settings.WeatherDiffuseGain, applied.Diffuse);
            Assert.Equal(Bve.Ambient * settings.WeatherAmbientGain, applied.Ambient);
        }

        [Fact]
        public void FromSettingsReadsIniChoices()
        {
            BlockLightParams route = BlockLightParams.FromSettings(Parse("Weather = route"), false);
            Assert.False(route.UndoWeatherUnderground);
            AssertClose(Vector3.One, route.WeatherDiffuseGain);
            Assert.True(float.IsNaN(route.IniDark));
            Assert.True(float.IsNaN(route.IniTunnelAmbient));
            Assert.True(route.FlatSun);

            Assert.Equal(1f, BlockLightParams.FromSettings(Parse("TunnelLighting = dark"), false).IniDark);
            Assert.Equal(0f, BlockLightParams.FromSettings(Parse("TunnelLighting = route"), false).IniDark);
            Assert.Equal(0.2f, BlockLightParams.FromSettings(Parse("TunnelAmbient = 0.2"), false).IniTunnelAmbient, 5);
            Assert.False(BlockLightParams.FromSettings(Parse("FlatLightSun = off"), false).FlatSun);
            // 雨や雪のマップで天候を路線に任せているときは、直射光の無い路線に太陽を足しません。晴天を選べば足します。
            Assert.False(BlockLightParams.FromSettings(Parse("Weather = route"), true).FlatSun);
            Assert.True(BlockLightParams.FromSettings(Parse("Weather = clear"), true).FlatSun);
        }

        [Fact]
        public void FlatRouteSunUsesBlockUnderground()
        {
            // 直射光の無い路線 (Light.Diffuse がほぼ 0) です。今の OnMapLightApplied と同じく、地上では環境光の一部を直射光に回します。
            var flatBve = new LightColors(new Vector3(0.005f), new Vector3(0.6f, 0.62f, 0.65f));
            Assert.True(BlockLight.IsFlatRoute(in flatBve));
            Assert.False(BlockLight.IsFlatRoute(in Bve));

            BlockLightParams p = BlockLightParams.Neutral;
            p.FlatSun = true;
            p.FlatSunShare = 0.5f;
            BlockLightSample ground = BlockLightSample.Outside(0f);

            // 自列車の判定が 0.6 の地上らしさなら、回す割合は 0.5 × 0.6 です (今の式: FlatLightSunShare × (1 − UndergroundFactor))。
            BlockLight.Compute(in flatBve, in ground, 0.6f, true, false, in p, out LightColors undimmed, out LightColors applied);
            float share = 0.5f * 0.6f;
            Assert.Equal(flatBve.Ambient * new Vector3(share), applied.Diffuse);
            Assert.Equal(flatBve.Ambient * new Vector3(1 - 0.6f * share), applied.Ambient);

            // Underground の Zone がある路線で、自列車から遠い宣言の無いブロックは地上なので、いっぱいに回します。
            BlockLight.Compute(in flatBve, in ground, 0f, false, true, in p, out undimmed, out applied);
            AssertClose(flatBve.Ambient * 0.5f, applied.Diffuse);

            // 地下と宣言したブロックでは回しません (路線の一様な光のまま。今と同じく、ほぼ 0 の直射光は 0 にします)。
            BlockLightSample tunnel = DarkTunnel(0.35f);
            tunnel.Dark = 0;
            BlockLight.Compute(in flatBve, in tunnel, 1f, false, true, in p, out undimmed, out applied);
            AssertClose(Vector3.Zero, applied.Diffuse);
            AssertClose(flatBve.Ambient, applied.Ambient);

            // FlatLightSun = off なら回しません。
            p.FlatSun = false;
            BlockLight.Compute(in flatBve, in ground, 1f, true, false, in p, out undimmed, out applied);
            AssertClose(flatBve.Diffuse, applied.Diffuse);
        }

        [Fact]
        public void TrainBlockLightDoesNotDependOnOtherBlocks()
        {
            // BveShadow の描画が読む光 (自列車のブロックの弱める前の光) は、ほかのブロックの並びや、先に求めたブロックに左右されません。
            BlockLightParams p = BlockLightParams.Neutral;
            p.IniDark = float.NaN;
            p.TimeDiffuseGain = new Vector3(0.9f);
            BlockLightSample train = DarkTunnel(0.12f);
            train.SunlitK = 0.3f;

            BlockLight.Compute(in Bve, in train, 0.4f, true, true, in p, out LightColors first, out LightColors firstApplied);
            var others = new[] { BlockLightSample.Outside(1f), DarkTunnel(0.5f), BlockLightSample.Outside(0f) };
            for (int round = 0; round < 3; round++)
            {
                for (int i = 0; i < others.Length; i++)
                {
                    BlockLightSample other = others[(i + round) % others.Length];
                    BlockLight.Compute(in Bve, in other, 0.4f, false, true, in p, out LightColors u, out LightColors a);
                }
                BlockLight.Compute(in Bve, in train, 0.4f, true, true, in p, out LightColors again, out LightColors againApplied);
                Assert.Equal(first.Diffuse, again.Diffuse);
                Assert.Equal(first.Ambient, again.Ambient);
                Assert.Equal(firstApplied.Diffuse, againApplied.Diffuse);
            }
        }
    }
}
