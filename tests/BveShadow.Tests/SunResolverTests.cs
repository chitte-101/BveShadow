using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Sun;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// Sun{} の解決 (設計 5.2〜5.4) の試験です。作った線路の上の点を、決めた北の向き (ψ) で回して地図の緯度・経度にし、
    /// SunResolver がその ψ を求め直せるかを確かめます。
    /// </summary>
    public class SunResolverTests
    {
        private const double ToRadians = Math.PI / 180;
        private const double R = SunResolver.EarthRadius;
        private const string MapPath = @"C:\Routes\test\map.txt";

        private static readonly SunIniValues Ini = new SunIniValues(0, 35.7f, 139.7f, 135);

        // 3 km のまっすぐな線路、半径 2000 m の右カーブ 3 km、6 km の直線、半径 3000 m の左カーブ 4 km、そのあと直線です。
        private static TrackGeometry CurvedTrack()
            => TrackGeometry.Build(new[] { 0.0, 3000, 6000, 12000, 16000 }, new[] { 0.0, 1.0 / 2000, 0, -1.0 / 3000, 0 });

        private static TrackGeometry StraightTrack() => TrackGeometry.Build(new double[0], new double[0]);

        /// <summary>
        /// 線路の上の点 (距離程) を、真北が BVE の向きで psi 度にある世界の緯度・経度にします。
        /// 点の重心を (lat0, lon0) に置き、その点で地球に接する平面から球へ、まっすぐ下ろします。
        /// </summary>
        private static void RealPoints(TrackGeometry track, double[] locations, double psi, double lat0, double lon0, double scale,
            out double[] latitudes, out double[] longitudes)
        {
            int n = locations.Length;
            var xs = new double[n];
            var zs = new double[n];
            double cx = 0, cz = 0;
            for (int i = 0; i < n; i++)
            {
                track.PositionAt(locations[i], out xs[i], out zs[i]);
                cx += xs[i] / n;
                cz += zs[i] / n;
            }

            latitudes = new double[n];
            longitudes = new double[n];
            double cos = Math.Cos(psi * ToRadians), sin = Math.Sin(psi * ToRadians);
            for (int i = 0; i < n; i++)
            {
                double z = zs[i] - cz, x = xs[i] - cx;
                // (北 + i 東) = e^{−iψ} (z + i x)
                double north = (z * cos + x * sin) * scale;
                double east = (-z * sin + x * cos) * scale;
                FromTangent(lat0, lon0, north, east, out latitudes[i], out longitudes[i]);
            }
        }

        private static void FromTangent(double lat0, double lon0, double north, double east, out double latitude, out double longitude)
        {
            double phi = lat0 * ToRadians, lambda = lon0 * ToRadians;
            double[] v0 = { Math.Cos(phi) * Math.Cos(lambda), Math.Cos(phi) * Math.Sin(lambda), Math.Sin(phi) };
            double[] e = { -Math.Sin(lambda), Math.Cos(lambda), 0 };
            double[] nn = { -Math.Sin(phi) * Math.Cos(lambda), -Math.Sin(phi) * Math.Sin(lambda), Math.Cos(phi) };
            double a = north / R, b = east / R;
            double up = Math.Sqrt(1 - a * a - b * b);
            double x = v0[0] * up + nn[0] * a + e[0] * b;
            double y = v0[1] * up + nn[1] * a + e[1] * b;
            double z = v0[2] * up + nn[2] * a + e[2] * b;
            latitude = Math.Asin(z) / ToRadians;
            longitude = Math.Atan2(y, x) / ToRadians;
        }

        private static string N(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        private static string PointLines(double[] locations, double[] latitudes, double[] longitudes)
        {
            var text = new StringBuilder();
            for (int i = 0; i < locations.Length; i++)
                text.Append("    Point = ").Append(N(locations[i])).Append(", ").Append(N(latitudes[i])).Append(", ").Append(N(longitudes[i])).Append(";\n");
            return text.ToString();
        }

        private static RouteProfileFile Compile(string body, ProfileDiagnostics diag, ProfileLayer layer = ProfileLayer.L4User, string path = "BveShadow.user.txt")
        {
            string header = "PluginHeader{ BveShadowVersion = 1.00; PluginType = " + (layer == ProfileLayer.L4User ? "User" : "Route") + "; }\n"
                + (layer == ProfileLayer.L2Distribution ? "Target{ Map = \"*.txt\"; }\n" : string.Empty);
            RouteProfileFile file = ProfileCompiler.Load(Encoding.UTF8.GetBytes(header + body), path, layer, diag);
            Assert.NotNull(file);
            return file;
        }

        private static SunSite Resolve(string sunBody, TrackGeometry track, out ProfileDiagnostics diag, IReadOnlyList<StationPoint> stations = null)
        {
            diag = new ProfileDiagnostics();
            RouteProfileFile file = Compile("Sun{\n" + sunBody + "}\n", diag);
            Assert.Empty(diag.Messages);
            return SunResolver.Resolve(new[] { file }, track, stations, MapPath, Ini, diag);
        }

        private static string[] Warnings(ProfileDiagnostics diag)
            => diag.Messages.Where(m => m.Severity == ProfileSeverity.Warning).Select(m => m.Text).ToArray();

        private static string[] Infos(ProfileDiagnostics diag)
            => diag.Messages.Where(m => m.Severity == ProfileSeverity.Info).Select(m => m.Text).ToArray();

        private static double AngleDifference(double a, double b) => Math.Abs(SunPath.Wrap180(a - b));

        // ---- 点から北を求める ------------------------------------------------------------

        [Theory]
        [InlineData(33.7)]
        [InlineData(0.0)]
        [InlineData(181.5)]
        [InlineData(359.2)]
        public void TwoPointsRecoverNorth(double psi)
        {
            TrackGeometry track = CurvedTrack();
            double[] locations = { 1000, 13000 };
            RealPoints(track, locations, psi, 35.68, 139.77, 1, out double[] latitudes, out double[] longitudes);

            SunSite site = Resolve(PointLines(locations, latitudes, longitudes), track, out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Equal(SunSource.Profile, site.Source);
            Assert.Equal(SunNorthMethod.Points, site.Method);
            Assert.True(site.HasProfileNorth);
            Assert.False(site.NorthVaries);
            foreach (double location in new[] { -500.0, 1000, 7000, 13000, 40000 })
                Assert.True(AngleDifference(site.NorthAt(location), psi) < 0.01, $"距離程 {location}: {site.NorthAt(location)} 度、期待 {psi} 度");
            Assert.True(AngleDifference(site.GlobalNorth, psi) < 0.01);
            Assert.Equal(1.0, site.Scale, 4);
            Assert.True(site.MaxResidual < 1, $"ずれ {site.MaxResidual} m");
            Assert.Equal(2, site.Points.Count);
        }

        [Theory]
        // 赤道の近くでは、区間ごとの向きも全体の向きと 0.01 度以内で同じです。
        [InlineData("Global", 0.2, 101.5, 0.01)]
        [InlineData("Local", 0.2, 101.5, 0.01)]
        // 東京の緯度では、東西に 10 km 離れると真北の向き (子午線の向き) が 0.05 度ほど違います。区間ごとの向きは、その場所の真北に合います。
        [InlineData("Global", 35.68, 139.77, 0.01)]
        [InlineData("Local", 35.68, 139.77, 0.06)]
        public void ManyPointsRecoverNorth(string fit, double lat0, double lon0, double tolerance)
        {
            TrackGeometry track = CurvedTrack();
            double[] locations = { 500, 4000, 7500, 11000, 15000, 19000 };
            RealPoints(track, locations, 211.4, lat0, lon0, 1, out double[] latitudes, out double[] longitudes);

            SunSite site = Resolve(PointLines(locations, latitudes, longitudes) + "    Fit = " + fit + ";\n", track, out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Equal(SunNorthMethod.Points, site.Method);
            Assert.Equal(fit == "Local", site.NorthVaries);
            Assert.Equal(fit == "Local" ? SunFit.Local : SunFit.Global, site.Fit);
            for (double location = 0; location <= 20000; location += 500)
                Assert.True(AngleDifference(site.NorthAt(location), 211.4) < tolerance, $"距離程 {location}: {site.NorthAt(location)} 度");
            Assert.True(AngleDifference(site.GlobalNorth, 211.4) < 0.01);
            Assert.True(site.MaxResidual < 1);
            Assert.All(site.Points, p => Assert.True(p.Residual < 1));
        }

        [Fact]
        public void LocalFitFollowsADriftAlongTheRoute()
        {
            // まっすぐな 40 km の線路で、真北の向きが 30 度から 33 度へゆっくり変わる世界です (線路の向きの作りが地図と少しずつずれる路線)。
            // 赤道の近くに置くので、子午線の向きの差は入りません。
            const double length = 40000, psi0 = 30, drift = 3;
            TrackGeometry track = StraightTrack();
            var locations = new List<double>();
            var latitudes = new List<double>();
            var longitudes = new List<double>();
            double north = 0, east = 0;
            for (int metre = 0; metre <= length; metre++)
            {
                if (metre % 5000 == 0)
                {
                    FromTangent(0.1, 100, north - 15000, east + 9000, out double latitude, out double longitude);
                    locations.Add(metre);
                    latitudes.Add(latitude);
                    longitudes.Add(longitude);
                }
                // 線路の向き 0 度の方位は −ψ です。1 m ずつ進めます。
                double bearing = -(psi0 + drift * (metre + 0.5) / length) * ToRadians;
                north += Math.Cos(bearing);
                east += Math.Sin(bearing);
            }

            SunSite local = Resolve(PointLines(locations.ToArray(), latitudes.ToArray(), longitudes.ToArray()) + "    Fit = Local;\n", track, out ProfileDiagnostics diag);
            Assert.Empty(Warnings(diag));
            Assert.True(local.NorthVaries);
            Assert.Equal(SunNorthBasis.Local, local.Basis);

            // 区間の真ん中 (2.5 km〜37.5 km) では、その場所の向きに沿います。
            for (double location = 2500; location <= 37500; location += 1250)
            {
                double expected = psi0 + drift * location / length;
                Assert.True(AngleDifference(local.NorthAt(location), expected) < 0.02, $"距離程 {location}: {local.NorthAt(location)} 度、期待 {expected} 度");
            }
            // 端の外は、端の区間の向きのままです。
            Assert.Equal(local.NorthAt(2500), local.NorthAt(0), 9);
            Assert.Equal(local.NorthAt(2500), local.NorthAt(-9000), 9);
            Assert.Equal(local.NorthAt(37500), local.NorthAt(90000), 9);

            // 1 m あたりの変わり方は、節の間の傾き (3 度 ÷ 40 km) を超えません。
            double slope = drift / length;
            for (double location = 0; location < length; location += 137)
                Assert.True(Math.Abs(local.NorthAt(location + 1) - local.NorthAt(location)) <= slope * 1.05 + 1e-12);

            // Fit = Global では、どこでも真ん中の向き 1 つです。
            SunSite global = Resolve(PointLines(locations.ToArray(), latitudes.ToArray(), longitudes.ToArray()) + "    Fit = Global;\n", track, out _);
            Assert.False(global.NorthVaries);
            Assert.True(AngleDifference(global.NorthAt(0), psi0 + drift / 2) < 0.05, $"{global.NorthAt(0)}");
            Assert.Equal(global.NorthAt(0), global.NorthAt(40000));
            Assert.True(AngleDifference(local.GlobalNorth, global.GlobalNorth) < 1e-9);

            // 何も書かなければ Fit = Ends です。両端 (0 km と 40 km) の点を結んだ向き 1 つで、ジャンプしても北は変わりません。
            SunSite ends = Resolve(PointLines(locations.ToArray(), latitudes.ToArray(), longitudes.ToArray()), track, out ProfileDiagnostics endsDiag);
            Assert.Empty(Warnings(endsDiag));
            Assert.Equal(SunNorthBasis.Ends, ends.Basis);
            Assert.False(ends.NorthVaries);
            Assert.Equal(locations.First().ToString("0") + " m", ends.PairFrom);
            Assert.Equal(locations.Last().ToString("0") + " m", ends.PairTo);
            Assert.True(AngleDifference(ends.NorthAt(0), psi0 + drift / 2) < 0.05, $"{ends.NorthAt(0)}");
        }

        // ---- Line (北を決める 2 点を選ぶ) ---------------------------------------------------

        // 曲がった線路の上の 5 駅 (A〜E) を、真北が BVE の向きで psi 度の世界に置きます。shift [m] だけ、真ん中の C を線路の右へずらします
        // (マップの形が地図と違う区間の代わりです)。
        private static string FivePoints(TrackGeometry track, double psi, double shift, out StationPoint[] stations)
        {
            double[] locations = { 1000, 4000, 8000, 13000, 18000 };
            RealPoints(track, locations, psi, 35.4, 139.6, 1, out double[] latitudes, out double[] longitudes);
            // C の所の線路の方位は (線路の向き − ψ) で、その右は +90 度です。
            double right = (track.HeadingDegreesAt(locations[2]) - psi + 90) * ToRadians;
            FromTangent(latitudes[2], longitudes[2], shift * Math.Cos(right), shift * Math.Sin(right), out latitudes[2], out longitudes[2]);
            stations = locations.Select((l, i) => new StationPoint(((char)('A' + i)).ToString(), l, false)).ToArray();
            var body = new StringBuilder();
            for (int i = 0; i < locations.Length; i++)
                body.Append("    Point = \"").Append((char)('A' + i)).Append("\", ").Append(N(latitudes[i])).Append(", ").Append(N(longitudes[i])).Append(";\n");
            return body.ToString();
        }

        [Theory]
        [InlineData(47.3, 0.0)]
        [InlineData(47.3, 800.0)]
        [InlineData(212.0, 800.0)]
        public void LineTakesNorthFromItsTwoPoints(double psi, double shift)
        {
            TrackGeometry track = CurvedTrack();
            string points = FivePoints(track, psi, shift, out StationPoint[] stations);

            SunSite site = Resolve(points + "    Line = \"A\", \"E\";\n", track, out ProfileDiagnostics diag, stations);

            // 両端の点は正しいので、真ん中の区間が地図と違っても、北は psi のままです。Line は書いた人が選んだ組なので、ずれは知らせません。
            Assert.Empty(Warnings(diag));
            Assert.Equal(SunNorthBasis.Line, site.Basis);
            Assert.Equal(SunNorthMethod.Points, site.Method);
            Assert.False(site.NorthVaries);
            Assert.True(AngleDifference(site.NorthAt(0), psi) < 0.01, $"{site.NorthAt(0)} 度、期待 {psi} 度");
            Assert.Equal("A", site.PairFrom);
            Assert.Equal("E", site.PairTo);
            Assert.Equal(8, site.PairLine);
            Assert.InRange(site.PairChord, 13000, 15000);
            Assert.Equal(site.PairChord, site.PairTrackChord, 0);

            // 区間は 4 つ (A〜B、B〜C、C〜D、D〜E)。ずらした C の両側の区間だけが、決めた北から逆向きにずれます。
            // (ほかの区間の 0.1 度未満の差は、区間の所と重心の所の子午線の向きの差です。)
            Assert.Equal(new[] { "A〜B", "B〜C", "C〜D", "D〜E" }, site.Sections.Select(s => s.From + "〜" + s.To).ToArray());
            Assert.True(Math.Abs(site.Sections[0].Offset) < 0.1);
            Assert.True(Math.Abs(site.Sections[3].Offset) < 0.1);
            if (shift == 0)
            {
                Assert.All(site.Sections, s => Assert.True(Math.Abs(s.Offset) < 0.1));
                Assert.True(site.MaxResidual < 1);
                return;
            }
            Assert.True(Math.Abs(site.Sections[1].Offset) > 5, $"{site.Sections[1].Offset}");
            Assert.True(Math.Sign(site.Sections[1].Offset) == -Math.Sign(site.Sections[2].Offset));
            Assert.Equal(site.MaxSectionOffset, site.Sections.Max(s => Math.Abs(s.Offset)));

            // 点のずれは、決めた北で地図の点を回して重心を重ねた値です。C は 800 m のうち 4/5、ほかの点は 1/5 (160 m) ずれます。
            Assert.InRange(site.Points[2].Residual, 600, 680);
            foreach (int i in new[] { 0, 1, 3, 4 }) Assert.InRange(site.Points[i].Residual, 140, 180);
            Assert.Equal(site.Points[2].Residual, site.MaxResidual);

            // Line を書かないと (Fit = Global)、真ん中の点も北の向きに入ります。
            SunSite global = Resolve(points + "    Fit = Global;\n", track, out _, stations);
            Assert.Equal(SunNorthBasis.Global, global.Basis);
            Assert.True(AngleDifference(global.GlobalNorth, site.GlobalNorth) < 1e-9);
        }

        [Fact]
        public void FirstLineWhosePointsAreInTheMapIsUsed()
        {
            TrackGeometry track = CurvedTrack();
            string points = FivePoints(track, 120, 0, out StationPoint[] stations);
            const string lines =
                "    Line = \"A\", \"E\";\n" +
                "    Line = \"B\", \"D\";\n" +
                "    Line = \"A\", \"D\";\n";

            // E の無いマップでは、書いた順で 2 番目の B〜D を使います (A〜D のほうが長くても、書いた順です)。
            StationPoint[] withoutE = stations.Take(4).ToArray();
            SunSite second = Resolve(points + lines, track, out ProfileDiagnostics a, withoutE);
            Assert.Equal(SunNorthBasis.Line, second.Basis);
            Assert.Equal(("B", "D", 9), (second.PairFrom, second.PairTo, second.PairLine));
            Assert.Empty(Warnings(a));
            Assert.Equal("駅『E』がこのマップにないので、この点は使いません。", Assert.Single(Infos(a)));

            // どの Line の点もそろわないマップでは、Fit (既定は Ends) で決めます。A〜C の両端です。
            StationPoint[] onlyAtoC = stations.Take(3).ToArray();
            SunSite fallback = Resolve(points + lines, track, out ProfileDiagnostics b, onlyAtoC);
            Assert.Equal(SunNorthBasis.Ends, fallback.Basis);
            Assert.Equal(("A", "C", 0), (fallback.PairFrom, fallback.PairTo, fallback.PairLine));
            Assert.Contains("このマップには、Line の 2 点がそろう組が無いので、Fit = Ends で北の向きを決めます。", Infos(b));
            // 地図の点は 5 点の重心で接する平面から作ったので、重心から離れた A〜C では子午線の向きの差 (0.1 度未満) が入ります。
            Assert.True(AngleDifference(fallback.NorthAt(0), 120) < 0.1, $"{fallback.NorthAt(0)}");

            // Fit = Local と書けば、使える Line が無いマップでは区間ごとの向きです。
            SunSite local = Resolve(points + lines + "    Fit = Local;\n", track, out _, onlyAtoC);
            Assert.Equal(SunNorthBasis.Local, local.Basis);
        }

        [Fact]
        public void NoLineMessageNamesTheFitActuallyUsed()
        {
            TrackGeometry track = StraightTrack();
            double[] locations = { 0, 2500, 5000 };
            RealPoints(track, locations, 60, 35.5, 139.5, 1, out double[] latitudes, out double[] longitudes);
            // C はこのマップに無いので、Line = "A", "C" は使えません。
            StationPoint[] stations = { new StationPoint("A", 0, false), new StationPoint("B", 5000, false) };
            string points = "    Point = \"A\", " + N(latitudes[0]) + ", " + N(longitudes[0]) + ";\n"
                + "    Point = \"B\", " + N(latitudes[2]) + ", " + N(longitudes[2]) + ";\n"
                + "    Point = \"C\", " + N(latitudes[1]) + ", " + N(longitudes[1]) + ";\n"
                + "    Line = \"A\", \"C\";\n";

            // Fit = Local でも、使える点が 2 つ (区間が 1 つ) なので Global になります。知らせも Global と書きます。
            SunSite local = Resolve(points + "    Fit = Local;\n", track, out ProfileDiagnostics a, stations);
            Assert.Equal(SunNorthBasis.Global, local.Basis);
            Assert.Equal(SunFit.Global, local.FitInUse);
            Assert.Contains("このマップには、Line の 2 点がそろう組が無いので、Fit = Global で北の向きを決めます (Fit = Local の区間が 1 つだけなので)。", Infos(a));
            Assert.DoesNotContain(Infos(a), m => m.Contains("Fit = Local で北"));

            // Fit = Ends で、両端の点が地図で 1 km 離れていなければ (環状の線など)、Global になります。
            double[] loop = { 0, 2500, 5000 };
            var near = new double[2];
            FromTangent(35.5, 139.5, 0, 0, out latitudes[0], out longitudes[0]);
            FromTangent(35.5, 139.5, 1500, 0, out near[0], out near[1]);
            FromTangent(35.5, 139.5, 0, 600, out latitudes[2], out longitudes[2]);
            StationPoint[] loopStations = { new StationPoint("A", loop[0], false), new StationPoint("M", loop[1], false), new StationPoint("B", loop[2], false) };
            string loopPoints = "    Point = \"A\", " + N(latitudes[0]) + ", " + N(longitudes[0]) + ";\n"
                + "    Point = \"M\", " + N(near[0]) + ", " + N(near[1]) + ";\n"
                + "    Point = \"B\", " + N(latitudes[2]) + ", " + N(longitudes[2]) + ";\n"
                + "    Point = \"C\", 35.6, 139.6;\n"
                + "    Line = \"A\", \"C\";\n";
            SunSite ends = Resolve(loopPoints, track, out ProfileDiagnostics b, loopStations);
            Assert.Equal(SunFit.Ends, ends.Fit);
            Assert.Equal(SunNorthBasis.Global, ends.Basis);
            Assert.Contains("このマップには、Line の 2 点がそろう組が無いので、Fit = Global で北の向きを決めます (Fit = Ends の両端の点が 1 km 離れていないので)。", Infos(b));
            Assert.EndsWith("Fit = Ends の両端の点が 1 km 離れていないので、Global にしました。", ends.DescribeBasis());
        }

        [Fact]
        public void LineWhosePointsAreTooCloseInThisMapIsSkipped()
        {
            TrackGeometry track = CurvedTrack();
            string points = FivePoints(track, 30, 0, out StationPoint[] stations);
            // このマップでは B が A の 600 m 先にあります (地図では 3 km 離れています)。
            stations[1] = new StationPoint("B", 1600, false);
            SunSite site = Resolve(points + "    Line = \"A\", \"B\";\n    Line = \"A\", \"D\";\n", track, out ProfileDiagnostics diag, stations);
            Assert.Contains("Line 『A』〜『B』 の 2 点は、このマップでは 0.6 km しか離れていないので使いません。", Infos(diag));
            Assert.Equal(("A", "D"), (site.PairFrom, site.PairTo));
        }

        [Fact]
        public void HundredMetreErrorOnATenKilometreChordIsUnderOneDegree()
        {
            TrackGeometry track = StraightTrack();
            double[] locations = { 2000, 12000 };
            RealPoints(track, locations, 75, 35.68, 139.77, 1, out double[] latitudes, out double[] longitudes);
            // 2 つの点を、弦に直角な向きへ 50 m ずつ逆にずらします (合わせて 100 m)。弦の方位は 線路の向き − ψ = −75 度です。
            for (int i = 0; i < 2; i++)
            {
                double side = (i == 0 ? 1 : -1) * 50;
                double bearing = (-75 + 90) * ToRadians;
                FromTangent(latitudes[i], longitudes[i], side * Math.Cos(bearing), side * Math.Sin(bearing), out latitudes[i], out longitudes[i]);
            }

            SunSite site = Resolve(PointLines(locations, latitudes, longitudes), track, out ProfileDiagnostics diag);

            Assert.Empty(Warnings(diag));
            double error = AngleDifference(site.NorthAt(5000), 75);
            Assert.InRange(error, 0.4, 0.7);   // 100 m ÷ 10 km = 0.57 度
        }

        [Fact]
        public void SouthernHemisphereSite()
        {
            // シドニーの近くです。
            TrackGeometry track = CurvedTrack();
            double[] locations = { 0, 8000, 18000 };
            RealPoints(track, locations, 118.25, -33.87, 151.21, 1, out double[] latitudes, out double[] longitudes);

            SunSite site = Resolve(PointLines(locations, latitudes, longitudes), track, out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.True(AngleDifference(site.NorthAt(9000), 118.25) < 0.01, $"{site.NorthAt(9000)}");
            Assert.All(new[] { 0.0, 4000, 18000, 30000 }, l => Assert.InRange(site.LatitudeAt(l), -34.1, -33.6));
            Assert.Equal(latitudes[0], site.LatitudeAt(-100), 9);
            Assert.Equal(latitudes[2], site.LatitudeAt(50000), 9);
            Assert.Equal((latitudes[0] + latitudes[1]) / 2, site.LatitudeAt(4000), 9);
            Assert.Equal((longitudes[0] + longitudes[1]) / 2, site.LongitudeAt(4000), 9);
            // TimeZone を書いていないので、経度から見当を付けます (夏時間は入りません)。
            Assert.Equal(10, site.UtcOffsetHours);
            Assert.Equal(SunUtcOrigin.Estimated, site.UtcOrigin);
            Assert.True(site.SiteFromProfile);

            // 南半球の夏の正午ごろ、太陽は北にあります。
            double solar = site.SolarHoursAt(12, 9000);
            SunPath.Compute(solar, SunSeasonMath.Declination("summer", site.LatitudeAt(9000)), site.LatitudeAt(9000), out double elevation, out double azimuth);
            Assert.True(elevation > 75, $"高さ {elevation}");
            Assert.True(AngleDifference(azimuth, 0) < 30, $"方位 {azimuth}");
        }

        [Fact]
        public void SiteAcrossTheAntimeridian()
        {
            // フィジーのタベウニ島のあたりで、経度 180 度の線をまたぐ 30 km の線路です。
            TrackGeometry track = StraightTrack();
            double[] locations = { 0, 10000, 20000, 30000 };
            RealPoints(track, locations, 262.0, -16.8, 180.0, 1, out double[] latitudes, out double[] longitudes);
            // 線路の向き 0 度の方位は −262 度 = 98 度 (ほぼ東) なので、西経側へ抜けます。
            Assert.True(longitudes[0] > 179 && longitudes[3] < -179, $"{longitudes[0]} / {longitudes[3]}");

            SunSite site = Resolve(PointLines(locations, latitudes, longitudes) + "    TimeZone = 12;\n", track, out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.True(AngleDifference(site.NorthAt(15000), 262.0) < 0.01, $"{site.NorthAt(15000)}");
            Assert.True(site.MaxResidual < 1);

            // 経度は、180 度の線の所で反対側 (0 度の方) を回らずにつながります。
            double previous = site.LongitudeAt(0);
            for (double location = 0; location <= 30000; location += 250)
            {
                double longitude = site.LongitudeAt(location);
                Assert.True(longitude > -180 && longitude <= 180, $"経度 {longitude}");
                Assert.True(Math.Abs(longitude) > 179.8, $"距離程 {location}: 経度 {longitude}");
                Assert.True(SunPath.Wrap180(longitude - previous) >= -1e-12, "東へ進むので、経度は増え続けます。");
                previous = longitude;

                // 太陽の時刻は、時計とほとんど同じです (1 日ぶんずれません)。
                Assert.Equal(12, site.SolarHoursAt(12, location), 1);
            }
            Assert.Equal(12, site.UtcOffsetHours);
            Assert.Equal(SunUtcOrigin.Written, site.UtcOrigin);
        }

        // ---- Bearing、North、場所だけ ----------------------------------------------------

        [Fact]
        public void OnePointPlusBearing()
        {
            TrackGeometry track = CurvedTrack();
            // 距離程 9000 m (カーブを抜けた直線) で、距離程が増える向きは方位 119.8 度です。
            double heading = track.HeadingDegreesAt(9000);
            SunSite site = Resolve("    Point = 9000, 35.6285, 139.7387;\n    Bearing = 119.8;\n", track, out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Equal(SunSource.Profile, site.Source);
            Assert.Equal(SunNorthMethod.Bearing, site.Method);
            Assert.True(AngleDifference(site.NorthAt(0), heading - 119.8) < 1e-9);
            Assert.InRange(site.NorthAt(0), 0, 360);
            // 場所は、その 1 点です。
            Assert.Equal(35.6285, site.LatitudeAt(123), 9);
            Assert.Equal(139.7387, site.LongitudeAt(123), 9);
            Assert.Equal(9, site.UtcOffsetHours);

            // 線路の向きの方位を求め直すと、書いた Bearing に戻ります。
            Assert.Equal(119.8, SunYaw.BearingOf(heading, site.NorthAt(9000), 0), 9);
        }

        [Fact]
        public void BearingsWithTheirOwnPlaces()
        {
            TrackGeometry track = CurvedTrack();
            var stations = new[] { new StationPoint("品 川(KK01)", 1500, false), new StationPoint("横浜", 9000, false) };
            double first = track.HeadingDegreesAt(1500) - 100;
            double second = track.HeadingDegreesAt(9000) - (100 + track.HeadingDegreesAt(9000) - track.HeadingDegreesAt(1500) + 2);

            // 2 つの Bearing が 2 度違うので、真ん中になります。Latitude だけを書いた場所は、経度が ini の値です。
            SunSite site = Resolve(
                "    Bearing = \"品川\", 100;\n" +
                "    Bearing = 9000, " + N(SunSite.Wrap360(track.HeadingDegreesAt(9000) - second)) + ";\n" +
                "    Latitude = 35.5;\n", track, out ProfileDiagnostics diag, stations);

            Assert.Empty(Warnings(diag));
            Assert.Equal("Sun に Longitude が無いので、BveShadow.ini の SunLongitude (139.7) を使います。", Assert.Single(Infos(diag)));
            Assert.Equal(SunNorthMethod.Bearing, site.Method);
            Assert.True(AngleDifference(site.NorthAt(0), first - 1) < 1e-6, $"{site.NorthAt(0)} / {first} / {second}");
            Assert.Equal(35.5, site.LatitudeAt(0));
            Assert.Equal((double)139.7f, site.LongitudeAt(0));
            // 経度が ini の値なので、UTC との差も ini (TimeZoneMeridian ÷ 15) です。
            Assert.Equal(9, site.UtcOffsetHours);
            Assert.Equal(SunUtcOrigin.Ini, site.UtcOrigin);
        }

        [Fact]
        public void BearingMessages()
        {
            TrackGeometry track = CurvedTrack();

            // 場所の分からない Bearing (点が無い)。
            SunSite noPlace = Resolve("    Bearing = 90;\n    Latitude = 35; Longitude = 139;\n", track, out ProfileDiagnostics a);
            Assert.Equal("Bearing を測った場所が分かりません (Bearing = 場所, 方位; の形で書きます)。この Bearing を飛ばします。", Assert.Single(Warnings(a)));
            Assert.False(noPlace.HasProfileNorth);
            Assert.Equal(SunSource.Ini, noPlace.Source);

            // カーブの中 (半径 2000 m は知らせません。半径 600 m は知らせます)。
            TrackGeometry sharp = TrackGeometry.Build(new[] { 0.0, 1000, 2000 }, new[] { 0.0, 1.0 / 600, 0 });
            Resolve("    Bearing = 1500, 90;\n", sharp, out ProfileDiagnostics b);
            Assert.Equal("Bearing を測った所はカーブの中です。直線の所で測ると誤差が小さくなります。", Assert.Single(b.Messages).Text);
            Assert.Equal(ProfileSeverity.Info, b.Messages[0].Severity);
            Resolve("    Bearing = 4000, 90;\n", track, out ProfileDiagnostics c);
            Assert.Empty(c.Messages);

            // マップに無い駅で測った Bearing。
            SunSite missing = Resolve("    Bearing = \"大阪\", 90;\n", track, out ProfileDiagnostics d, new[] { new StationPoint("東京", 0, false) });
            Assert.Equal("駅『大阪』がこのマップにないので、この Bearing は使いません。", Assert.Single(d.Messages).Text);
            Assert.False(missing.HasProfileNorth);
        }

        [Fact]
        public void NorthOnly()
        {
            SunSite site = Resolve("    North = 33.5;\n", CurvedTrack(), out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.Equal(SunSource.Profile, site.Source);
            Assert.Equal(SunNorthMethod.North, site.Method);
            Assert.Equal(33.5, site.NorthAt(0));
            Assert.Equal(33.5, site.NorthAt(99999));
            // 場所は ini の値です。
            Assert.False(site.SiteFromProfile);
            Assert.Equal((double)35.7f, site.LatitudeAt(0));
            Assert.Equal(SunUtcOrigin.Ini, site.UtcOrigin);
            Assert.Equal("太陽の向き: 路線の指定「BveShadow.user.txt」(BveShadow.user.txt、2 行目) の Sun から決めました。"
                + "North に書いた値で、真北は BVE の向きで 33.5 度。緯度 35.70、経度 139.70、UTC+9 (BveShadow.ini)。", site.Describe());
        }

        [Fact]
        public void SiteOnlySunLeavesNorthToInferenceOrIni()
        {
            // ジャカルタ (南緯 6.2 度、東経 106.8 度)。北の向きは決めず、場所と UTC との差だけを決めます。
            SunSite site = Resolve("    Latitude = \"6.2S\";\n    Longitude = \"106.8E\";\n", CurvedTrack(), out ProfileDiagnostics diag);

            Assert.Empty(diag.Messages);
            Assert.False(site.HasProfileNorth);
            Assert.Equal(SunSource.Ini, site.Source);
            Assert.Equal(0, site.NorthAt(0));
            Assert.Equal(-6.2, site.LatitudeAt(0));
            Assert.Equal(106.8, site.LongitudeAt(0));
            Assert.Equal(7, site.UtcOffsetHours);
            Assert.Equal(SunUtcOrigin.Estimated, site.UtcOrigin);
            Assert.True(site.SiteFromProfile);
            Assert.Equal(-23.44, SunSeasonMath.Declination("summer", site.LatitudeAt(0)));

            // 推定した北を入れると、出どころが変わります。Sun から決まった北は、推定では置き換えません。
            site.SetFallbackNorth(SunSource.Inferred, 41.5, "太陽の北: …");
            Assert.Equal(SunSource.Inferred, site.Source);
            Assert.Equal(41.5, site.NorthAt(1234));
            Assert.Equal("推定", site.SourceName);
            Assert.Equal("太陽の北: …", site.InferenceMessage);

            SunSite fixedNorth = Resolve("    North = 10;\n", CurvedTrack(), out _);
            fixedNorth.SetFallbackNorth(SunSource.Inferred, 41.5, null);
            fixedNorth.SetFallbackNorth(SunSource.Ini, 5, null);
            Assert.Equal(SunSource.Profile, fixedNorth.Source);
            Assert.Equal(10, fixedNorth.NorthAt(0));
            // SunNorthMode = legacy のときだけ、Sun があっても今までどおりにします。
            fixedNorth.SetFallbackNorth(SunSource.Legacy, 0, null);
            Assert.Equal(SunSource.Legacy, fixedNorth.Source);
            Assert.False(fixedNorth.HasProfileNorth);
        }

        // ---- 強さの順の知らせ --------------------------------------------------------------

        [Fact]
        public void PointsBeatBearingNorthAndLatitude()
        {
            TrackGeometry track = CurvedTrack();
            double[] locations = { 1000, 13000 };
            RealPoints(track, locations, 50, 35.68, 139.77, 1, out double[] latitudes, out double[] longitudes);

            SunSite site = Resolve(
                PointLines(locations, latitudes, longitudes) +
                "    Bearing = 4000, 10;\n" +
                "    North = 200;\n" +
                "    Latitude = 10;\n" +
                "    Longitude = 20;\n", track, out ProfileDiagnostics diag);

            Assert.Equal(new[]
            {
                "Point の緯度と経度を使うので、Latitude と Longitude は使いません。",
                "点が 2 つ以上あるので、Bearing は使いません (5 行目)。",
                "Point から北の向きを決めたので、North は使いません。",
            }, Warnings(diag));
            Assert.Equal(SunNorthMethod.Points, site.Method);
            Assert.True(AngleDifference(site.NorthAt(0), 50) < 0.01);
            Assert.InRange(site.LatitudeAt(5000), 35.5, 35.9);

            // Bearing は North より強い。
            Resolve("    Bearing = 4000, 10;\n    North = 200;\n", track, out ProfileDiagnostics second);
            Assert.Equal("Bearing から北の向きを決めたので、North は使いません。", Assert.Single(Warnings(second)));
        }

        // ---- 駅の名前 ----------------------------------------------------------------------

        [Fact]
        public void StationNamesAreResolvedPerMap()
        {
            TrackGeometry track = CurvedTrack();
            double[] locations = { 1000, 8000, 13000 };
            RealPoints(track, locations, 31.2, 35.55, 139.7, 1, out double[] latitudes, out double[] longitudes);
            var stations = new[]
            {
                new StationPoint("押　上(A20)", 1000, false),
                new StationPoint("泉岳寺", 8000, false),
                new StationPoint("品川(KK01)", 13000, true),
            };
            string body =
                "    Point = \"押上\", " + N(latitudes[0]) + ", " + N(longitudes[0]) + ";\n" +
                "    Point = \"泉岳寺\", " + N(latitudes[1]) + ", " + N(longitudes[1]) + ";\n" +
                "    Point = \"品川\", " + N(latitudes[2]) + ", " + N(longitudes[2]) + ";\n" +
                "    Point = \"横浜\", 35.4658, 139.6223;\n" +
                "    TimeZone = 9;\n";

            SunSite site = Resolve(body, track, out ProfileDiagnostics diag, stations);

            // マップに無い駅の点は、情報を出して使いません (いくつかのマップに使う指定では普通のことです)。
            Assert.Empty(Warnings(diag));
            Assert.Equal("駅『横浜』がこのマップにないので、この点は使いません。", Assert.Single(Infos(diag)));
            Assert.Equal(6, diag.Messages[0].Line);
            Assert.Equal(new[] { "押上", "泉岳寺", "品川" }, site.Points.Select(p => p.Name).ToArray());
            Assert.Equal(new[] { 1000.0, 8000, 13000 }, site.Points.Select(p => p.Location).ToArray());
            Assert.True(AngleDifference(site.NorthAt(5000), 31.2) < 0.01);
            Assert.Equal(SunUtcOrigin.Written, site.UtcOrigin);

            string describe = site.Describe();
            Assert.Matches(new Regex("^太陽の向き: 路線の指定「BveShadow\\.user\\.txt」\\(BveShadow\\.user\\.txt、2 行目\\) の Sun から決めました。"
                + "使った点 3 つ \\(押上 1000 m、泉岳寺 8000 m、品川 13000 m\\)、真北は BVE の向きで 31\\.2 度、"
                + "点のずれ 最大 0 m、距離の比 1\\.00。北は両端の点『押上』〜『品川』\\(Fit = Ends\\) で決めました \\(地図で \\d+\\.\\d km、マップで \\d+\\.\\d km\\)。"
                + "点のずれ: 押上 0 m、泉岳寺 0 m、品川 0 m。区間の向きの差: 押上〜泉岳寺 0\\.0 度、泉岳寺〜品川 0\\.0 度。"
                + "緯度 35\\.\\d\\d〜35\\.\\d\\d、経度 139\\.\\d\\d〜139\\.\\d\\d、UTC\\+9 \\(書いた値\\)。$"), describe);
        }

        [Fact]
        public void TooFewStationsLeftIsAWarning()
        {
            TrackGeometry track = CurvedTrack();
            var stations = new[] { new StationPoint("押上", 1000, false) };

            SunSite one = Resolve("    Point = \"押上\", 35.7106, 139.8128;\n    Point = \"横浜\", 35.4658, 139.6223;\n", track, out ProfileDiagnostics a, stations);
            Assert.Equal("使える点が 1 つだけなので、Point からは北の向きを決めません (Bearing を足すか、もう 1 点書きます)。", Assert.Single(Warnings(a)));
            Assert.Equal("駅『横浜』がこのマップにないので、この点は使いません。", Assert.Single(Infos(a)));
            Assert.False(one.HasProfileNorth);
            // 残った 1 点は、場所には使います。
            Assert.Equal(35.7106, one.LatitudeAt(0));

            SunSite none = Resolve("    Point = \"泉岳寺\", 35.6384, 139.74;\n    Point = \"横浜\", 35.4658, 139.6223;\n", track, out ProfileDiagnostics b, stations);
            Assert.Equal("使える点が無いので、Point からは北の向きを決めません。", Assert.Single(Warnings(b)));
            Assert.Equal(2, Infos(b).Length);
            Assert.False(none.SiteFromProfile);

            // Bearing があれば、残った 1 点と合わせて決まるので、警告しません。
            SunSite withBearing = Resolve(
                "    Point = \"押上\", 35.7106, 139.8128;\n    Point = \"横浜\", 35.4658, 139.6223;\n    Bearing = 120;\n", track, out ProfileDiagnostics c, stations);
            Assert.Empty(Warnings(c));
            Assert.Equal(SunNorthMethod.Bearing, withBearing.Method);

            // 1 点だけを書いた Sun は、場所だけを決めます (警告しません)。
            SunSite single = Resolve("    Point = \"押上\", 35.7106, 139.8128;\n", track, out ProfileDiagnostics d, stations);
            Assert.Empty(d.Messages);
            Assert.False(single.HasProfileNorth);
            Assert.True(single.SiteFromProfile);
        }

        [Fact]
        public void DuplicateStationUsesTheFirst()
        {
            TrackGeometry track = StraightTrack();
            double[] locations = { 1000, 127450 };
            RealPoints(track, locations, 80, 35.1, 138.9, 1, out double[] latitudes, out double[] longitudes);
            var stations = new[]
            {
                new StationPoint("東京", 1000, false),
                new StationPoint("沼津", 127450, false),
                new StationPoint("沼津(2)", 127600, false),
            };

            SunSite site = Resolve(
                "    Point = \"東京\", " + N(latitudes[0]) + ", " + N(longitudes[0]) + ";\n" +
                "    Point = \"沼津\", " + N(latitudes[1]) + ", " + N(longitudes[1]) + ";\n", track, out ProfileDiagnostics diag, stations);

            Assert.Equal("駅『沼津』はこのマップに 2 つあります (127450 m、127600 m)。初めのほうを使います。", Assert.Single(diag.Messages).Text);
            Assert.Equal(ProfileSeverity.Warning, diag.Messages[0].Severity);
            Assert.Equal(127450, site.Points[1].Location);
            Assert.True(AngleDifference(site.NorthAt(0), 80) < 0.01);
        }

        // ---- 書き間違いらしい点の知らせ ----------------------------------------------------

        [Fact]
        public void ScaleMismatchIsReported()
        {
            // 線路の上では 9.8 km、地図では 12.4 km 離れた 2 点です。
            TrackGeometry track = StraightTrack();
            double[] locations = { 1000, 10800 };
            RealPoints(track, locations, 20, 35.68, 139.77, 12.4 / 9.8, out double[] latitudes, out double[] longitudes);

            SunSite site = Resolve(PointLines(locations, latitudes, longitudes), track, out ProfileDiagnostics diag);

            Assert.Equal("点の間の地図の距離 (12.4 km) と線路の上の距離 (9.8 km) が 21% 違います。点の距離程か座標を確かめてください。", Assert.Single(diag.Messages).Text);
            Assert.Equal(ProfileSeverity.Warning, diag.Messages[0].Severity);
            // 向きは使います。
            Assert.True(AngleDifference(site.NorthAt(0), 20) < 0.01);
            Assert.Equal(9.8 / 12.4, site.Scale, 3);

            // 10% までは知らせません。
            RealPoints(track, locations, 20, 35.68, 139.77, 1.08, out latitudes, out longitudes);
            Resolve(PointLines(locations, latitudes, longitudes), track, out ProfileDiagnostics fine);
            Assert.Empty(fine.Messages);
        }

        [Fact]
        public void OutlierPointIsReported()
        {
            TrackGeometry track = StraightTrack();
            double[] locations = { 0, 1600, 3200, 4800, 6400, 8000 };
            RealPoints(track, locations, 140, 35.68, 139.77, 1, out double[] latitudes, out double[] longitudes);
            // 4 つ目の点の座標を、1 km ずらします (別の駅の座標を書いた、など)。
            FromTangent(latitudes[3], longitudes[3], 700, 700, out latitudes[3], out longitudes[3]);
            var stations = locations.Select((l, i) => new StationPoint("駅" + (char)('A' + i), l, false)).ToArray();
            var body = new StringBuilder();
            for (int i = 0; i < locations.Length; i++)
                body.Append("    Point = \"駅").Append((char)('A' + i)).Append("\", ").Append(N(latitudes[i])).Append(", ").Append(N(longitudes[i])).Append(";\n");

            SunSite site = Resolve(body.ToString(), track, out ProfileDiagnostics diag, stations);

            string[] outliers = Warnings(diag).Where(w => w.Contains("ほかの点から決めた向きから")).ToArray();
            string outlier = Assert.Single(outliers);
            Assert.Matches(new Regex("^点『駅D』\\(6 行目\\) が、ほかの点から決めた向きから \\d+ m ずれています。座標か駅名を確かめてください。$"), outlier);
            Assert.InRange(site.Points[3].Residual, 600, 1000);
            Assert.Equal(site.Points[3].Residual, site.MaxResidual);
        }

        [Fact]
        public void SegmentDisagreementIsReported()
        {
            // まっすぐな 10 km の線路の 3 点で、真ん中の点だけを横へ 1247 m ずらすと、両側の区間が全体から 14 度ずつずれます。
            TrackGeometry track = StraightTrack();
            double[] locations = { 0, 5000, 10000 };
            RealPoints(track, locations, 0, 35.68, 139.77, 1, out double[] latitudes, out double[] longitudes);
            FromTangent(latitudes[1], longitudes[1], 0, 5000 * Math.Tan(14 * ToRadians), out latitudes[1], out longitudes[1]);
            var stations = new[] { new StationPoint("押上", 0, false), new StationPoint("浅草", 5000, false), new StationPoint("蔵前", 10000, false) };

            SunSite site = Resolve(
                "    Point = \"押上\", " + N(latitudes[0]) + ", " + N(longitudes[0]) + ";\n" +
                "    Point = \"浅草\", " + N(latitudes[1]) + ", " + N(longitudes[1]) + ";\n" +
                "    Point = \"蔵前\", " + N(latitudes[2]) + ", " + N(longitudes[2]) + ";\n", track, out ProfileDiagnostics diag, stations);

            string[] warnings = Warnings(diag);
            Assert.Contains("『押上』〜『浅草』の区間だけ向きが 14 度ずれています。どちらかの点を確かめてください。", warnings);
            Assert.Contains("『浅草』〜『蔵前』の区間だけ向きが 14 度ずれています。どちらかの点を確かめてください。", warnings);
            // 全体の向きは、両端の点で決まるので変わりません。
            Assert.True(AngleDifference(site.GlobalNorth, 0) < 0.05, $"{site.GlobalNorth}");
        }

        [Fact]
        public void MirroredPointsAreReported()
        {
            // 東と西を取り違えた (左右が反転した) 点です。3 点が一直線に並ばないよう、カーブをまたぎます。
            TrackGeometry track = TrackGeometry.Build(new[] { 0.0, 4000, 8000 }, new[] { 0.0, 1.0 / 2500, 0 });
            double[] locations = { 0, 4000, 8000, 12500 };
            RealPoints(track, locations, 60, 35.68, 139.77, 1, out double[] latitudes, out double[] longitudes);
            double middle = longitudes.Average();
            for (int i = 0; i < longitudes.Length; i++) longitudes[i] = 2 * middle - longitudes[i];

            Resolve(PointLines(locations, latitudes, longitudes), track, out ProfileDiagnostics diag);

            Assert.Contains("点の並びが左右反転しているようです。緯度と経度、または距離程の向きの取り違えがないか確かめてください。", Warnings(diag));
            // 反転と分かったときは、点ごとのずれと区間の知らせは重ねません。
            Assert.DoesNotContain(Warnings(diag), w => w.Contains("ずれています"));

            // 正しい向きの点では出ません。
            RealPoints(track, locations, 60, 35.68, 139.77, 1, out latitudes, out longitudes);
            Resolve(PointLines(locations, latitudes, longitudes), track, out ProfileDiagnostics fine);
            Assert.Empty(fine.Messages);
        }

        [Fact]
        public void PointsTooCloseGiveNoNorth()
        {
            TrackGeometry track = StraightTrack();
            double[] locations = { 1000, 1420 };
            RealPoints(track, locations, 10, 35.68, 139.77, 1, out double[] latitudes, out double[] longitudes);

            SunSite site = Resolve(PointLines(locations, latitudes, longitudes) + "    North = 77;\n", track, out ProfileDiagnostics diag);

            Assert.Equal("点が近すぎて北の向きを決められません (いちばん遠い 2 点で 420 m)。1 km 以上離れた点を書きます。", Assert.Single(diag.Messages).Text);
            // 点から決まらないので、North を使います。場所には点を使います。
            Assert.Equal(SunNorthMethod.North, site.Method);
            Assert.Equal(77, site.NorthAt(0));
            Assert.True(site.SiteFromProfile);
        }

        [Fact]
        public void SameLocationTwiceSkipsTheLater()
        {
            TrackGeometry track = StraightTrack();
            double[] locations = { 1000, 9000 };
            RealPoints(track, locations, 10, 35.68, 139.77, 1, out double[] latitudes, out double[] longitudes);

            SunSite site = Resolve(
                PointLines(locations, latitudes, longitudes) + "    Point = 9000.5, 35.0, 139.0;\n", track, out ProfileDiagnostics diag);

            Assert.Equal("同じ距離程の点が 2 つあります (4 行目と 5 行目)。後の点を飛ばします。", Assert.Single(diag.Messages).Text);
            Assert.Equal(2, site.Points.Count);
            Assert.True(AngleDifference(site.NorthAt(0), 10) < 0.01);
        }

        [Fact]
        public void LocationBeyondTheMapIsNoted()
        {
            TrackGeometry track = CurvedTrack();
            var stations = new[] { new StationPoint("始発", 200, false), new StationPoint("終点", 18000, false) };
            double[] locations = { 1000, 250000 };
            RealPoints(track, locations, 10, 35.68, 139.77, 1, out double[] latitudes, out double[] longitudes);

            SunSite site = Resolve(PointLines(locations, latitudes, longitudes), track, out ProfileDiagnostics diag, stations);

            Assert.Equal("距離程 250000 m はマップの線路の先です。直線が続くとして使います。", Assert.Single(diag.Messages).Text);
            Assert.Equal(ProfileSeverity.Info, diag.Messages[0].Severity);
            Assert.True(AngleDifference(site.NorthAt(0), 10) < 0.01);

            Resolve("    Point = -8000, 35.0, 139.0;\n", track, out ProfileDiagnostics before, stations);
            Assert.Equal("距離程 -8000 m はマップの線路の手前です。直線が続くとして使います。", Assert.Single(before.Messages).Text);

            // 端から 5 km までは知らせません。
            Resolve("    Point = 22000, 35.0, 139.0;\n    Point = -4000, 35.1, 139.0;\n", track, out ProfileDiagnostics near, stations);
            Assert.DoesNotContain(near.Messages, m => m.Text.Contains("マップの線路"));
        }

        [Fact]
        public void NearThePoleNorthIsRefused()
        {
            // 北極をはさんだ 2 点です (重心が極点)。
            SunSite site = Resolve("    Point = 0, 89.99, 0;\n    Point = 2200, 89.99, 180;\n", StraightTrack(), out ProfileDiagnostics diag);

            Assert.Equal("極点の近くでは北の向きが決まりません。North で書きます。", Assert.Single(Warnings(diag)));
            Assert.False(site.HasProfileNorth);
            // 緯度は極の近くのまま使えます (白夜と極夜)。
            Assert.Equal(89.99, site.LatitudeAt(1000), 9);

            // 極から少し離れれば決まります (北緯 80 度)。
            TrackGeometry track = StraightTrack();
            double[] locations = { 0, 20000 };
            RealPoints(track, locations, 15, 80, 20, 1, out double[] latitudes, out double[] longitudes);
            SunSite far = Resolve(PointLines(locations, latitudes, longitudes), track, out ProfileDiagnostics fine);
            Assert.Empty(Warnings(fine));
            Assert.True(AngleDifference(far.NorthAt(0), 15) < 0.01);
        }

        // ---- どの Sun を使うか --------------------------------------------------------------

        [Fact]
        public void HigherLayerWinsAsAWholeBlock()
        {
            TrackGeometry track = CurvedTrack();
            var diag = new ProfileDiagnostics();
            RouteProfileFile author = Compile("Sun{ North = 10; TimeZone = 8; Latitude = 1; Longitude = 2; }\n", diag, ProfileLayer.L1Author, @"C:\Routes\test\BveShadow.txt");
            RouteProfileFile routes = Compile("Sun{ North = 20; TimeZone = 9; }\n", diag, ProfileLayer.L2Distribution, @"C:\Ext\BveShadow.Routes\A.txt");
            RouteProfileFile user = Compile("Sun{ North = 30; }\n", diag, ProfileLayer.L4User, @"C:\Ext\BveShadow.user.txt");
            Assert.Empty(diag.Messages);

            // いちばん強い層 (利用者) の Sun をまるごと使います。弱い層の TimeZone や Latitude は混ぜません。
            SunSite site = SunResolver.Resolve(new[] { author, routes, user }, track, null, MapPath, Ini, diag);
            Assert.Empty(diag.Messages);
            Assert.Equal(30, site.NorthAt(0));
            Assert.Equal(SunUtcOrigin.Ini, site.UtcOrigin);
            Assert.False(site.SiteFromProfile);
            Assert.Equal(ProfileLayer.L4User, site.Spec.Layer);
            Assert.EndsWith("BveShadow.user.txt", site.FileName);

            // 並びの順には頼りません。
            SunSite reversed = SunResolver.Resolve(new[] { user, routes, author }, track, null, MapPath, Ini, diag);
            Assert.Equal(30, reversed.NorthAt(0));

            SunSite withoutUser = SunResolver.Resolve(new[] { author, routes }, track, null, MapPath, Ini, diag);
            Assert.Equal(20, withoutUser.NorthAt(0));
            Assert.Equal(9, withoutUser.UtcOffsetHours);
            Assert.Equal(SunUtcOrigin.Written, withoutUser.UtcOrigin);
            Assert.False(withoutUser.SiteFromProfile);

            // Sun の無いファイルは、強い層でも関係しません。
            RouteProfileFile empty = Compile("Zone \"a\"{ Range = All; }\n", diag, ProfileLayer.L4User, @"C:\Ext\BveShadow.user.txt");
            SunSite onlyAuthor = SunResolver.Resolve(new[] { author, empty }, track, null, MapPath, Ini, diag);
            Assert.Equal(10, onlyAuthor.NorthAt(0));
            Assert.Equal(1, onlyAuthor.LatitudeAt(0));
            Assert.Equal(8, onlyAuthor.UtcOffsetHours);
        }

        [Fact]
        public void MapBlockSunBeatsTheTopLevelSun()
        {
            TrackGeometry track = CurvedTrack();
            var diag = new ProfileDiagnostics();
            RouteProfileFile file = Compile(
                "Sun{ North = 10; }\n" +
                "Map \"other\\*.txt\"{ Sun{ North = 20; } }\n" +
                "Map \"test\\*.txt\"{ Sun{ North = 30; } }\n" +
                "Map \"test\\map.txt\"{ Sun{ North = 40; } }\n", diag);
            Assert.Empty(diag.Messages);

            // 当たった Map ブロックのうち、先に書いたものを使います。
            Assert.Equal(30, SunResolver.Resolve(new[] { file }, track, null, MapPath, Ini, diag).NorthAt(0));
            // 当たる Map ブロックが無いマップでは、ファイルの頭の Sun です。
            Assert.Equal(10, SunResolver.Resolve(new[] { file }, track, null, @"C:\Routes\third\map.txt", Ini, diag).NorthAt(0));
            Assert.Equal(20, SunResolver.Resolve(new[] { file }, track, null, @"C:\Routes\other\a.txt", Ini, diag).NorthAt(0));
            Assert.Empty(diag.Messages);
        }

        [Fact]
        public void TwoFilesOfTheSameLayerUseTheFirst()
        {
            var diag = new ProfileDiagnostics();
            RouteProfileFile a = Compile("Sun{ North = 10; }\n", diag, ProfileLayer.L2Distribution, @"C:\Ext\BveShadow.Routes\A.txt");
            RouteProfileFile b = Compile("\nSun{ North = 20; }\n", diag, ProfileLayer.L2Distribution, @"C:\Ext\BveShadow.Routes\B.txt");
            RouteProfileFile author = Compile("Sun{ North = 5; }\n", diag, ProfileLayer.L1Author, @"C:\Routes\test\BveShadow.txt");

            SunSite site = SunResolver.Resolve(new[] { author, a, b }, CurvedTrack(), null, MapPath, Ini, diag);

            ProfileMessage warning = Assert.Single(diag.Messages);
            Assert.Equal(ProfileSeverity.Warning, warning.Severity);
            Assert.Equal($"Sun が 2 つのファイルにあります ({a.FileName}、{b.FileName})。{a.FileName} の Sun を使います。", warning.Text);
            Assert.Equal(b.Path, warning.File);
            Assert.Equal(4, warning.Line);
            Assert.Equal(10, site.NorthAt(0));
        }

        // ---- Sun が無いとき、線路の形を読めなかったとき ------------------------------------

        [Fact]
        public void WithoutSunTheSiteIsTheIni()
        {
            var diag = new ProfileDiagnostics();
            var ini = new SunIniValues(12.5, 35.7f, 139.7f, 135);

            SunSite site = SunResolver.Resolve(null, CurvedTrack(), null, MapPath, ini, diag);

            Assert.Empty(diag.Messages);
            Assert.Equal(SunSource.Ini, site.Source);
            Assert.False(site.HasProfileNorth);
            Assert.Null(site.Spec);
            Assert.Equal(12.5, site.NorthAt(3000));
            Assert.Equal((double)35.7f, site.LatitudeAt(3000));
            Assert.Equal((double)139.7f, site.LongitudeAt(3000));
            Assert.Equal(9, site.UtcOffsetHours);
            Assert.Equal(SunUtcOrigin.Ini, site.UtcOrigin);
            // 太陽の時刻は、今までの式 (時計 + (経度 − 基準の経度) ÷ 15) と同じ値です。
            Assert.Equal(7.2 + (139.7f - 135f) / 15.0, site.SolarHoursAt(7.2, 3000), 12);
            Assert.Equal("ini", site.SourceName);

            SunSite plain = SunResolver.Resolve(new RouteProfileFile[0], CurvedTrack(), new StationPoint[0], MapPath, Ini, null);
            Assert.Equal("太陽の向き: 路線の指定に Sun が無く、推定もしないので、BveShadow.ini の値を使います (真北 0 度、緯度 35.7、経度 139.7、標準時 135 度)。",
                plain.Describe());

            plain.SetFallbackNorth(SunSource.Inferred, 33.72, "太陽の北: …");
            Assert.Equal("太陽の向き: 路線の指定に Sun が無いので、路線の光から推定しました (真北は BVE の向きで 33.7 度)。緯度 35.70、経度 139.70、UTC+9 (BveShadow.ini)。",
                plain.Describe());
        }

        [Fact]
        public void IniModeDoesNotSayTheProfileHasNoSun()
        {
            // SunNorthMode = ini では、路線の指定に Sun があっても Resolve に渡しません。そのときの知らせは「Sun が無い」ではなく、使わないことを書きます。
            SunSite site = SunResolver.Resolve(null, CurvedTrack(), null, MapPath, Ini, null);
            site.ProfileSunIgnored = true;

            Assert.Equal("太陽の向き: SunNorthMode = ini なので、路線の指定の Sun を使わず、BveShadow.ini の値を使います (真北 0 度、緯度 35.7、経度 139.7、標準時 135 度)。",
                site.Describe());
            Assert.DoesNotContain("Sun が無", site.Describe());
        }

        [Fact]
        public void MirroredTrackFixesTheSunWhenTheCurvatureSignIsReversed()
        {
            // 0 m から東 (方位 90 度) へ向かう線路が、1000 m から半径 1000 m のカーブで、TrackGeometry の向きで +30 度まで曲がります。
            // BVE が正の曲率を左へ曲げる世界 (符号が想定と逆) では、実際の線路は左へ 30 度曲がって、方位 60 度へ向かいます。
            double curveEnd = 1000 + Math.PI / 6 * 1000;
            TrackGeometry track = TrackGeometry.Build(new[] { 0.0, 1000, curveEnd }, new[] { 0.0, 1.0 / 1000, 0 });
            const double baseLocation = 1200, farLocation = 1600;
            double baseHeading = track.HeadingDegreesAt(baseLocation);
            double farHeading = track.HeadingDegreesAt(farLocation);
            Assert.Equal(30, farHeading, 9);

            // カーブの中で座標系を作り直した (ジャンプした) ところです。座標系は列車のいるブロックそのもの (m31 = 0、m33 = 1) です。
            // 実際の世界では、遠くのブロックは列車のブロックから見て左へ (farHeading − baseHeading) 度回っています。
            double turn = -(farHeading - baseHeading) * Math.PI / 180;
            double far31 = Math.Sin(turn), far33 = Math.Cos(turn);

            AnchorHeadingResult first = AnchorHeading.Check(baseHeading, 0, 1, farHeading, far31, far33);
            Assert.True(first.Flipped);

            // 線路の形を反転すると、想定どおりの式で合い、座標系の向きは実際の向き (−baseHeading) になります。
            TrackGeometry mirrored = track.Mirrored();
            AnchorHeadingResult second = AnchorHeading.Check(mirrored.HeadingDegreesAt(baseLocation), 0, 1, mirrored.HeadingDegreesAt(farLocation), far31, far33);
            Assert.True(second.Verified);
            Assert.False(second.Flipped);
            Assert.Equal(-baseHeading, second.Heading, 6);

            // Bearing = 0, 90 から決めた北と、朝の太陽 (方位 90 度) の向きです。実際の座標系の +Z は方位 90 − baseHeading 度を向いているので、
            // 太陽はその右 baseHeading 度にあります。反転前の値 (北はそのまま、座標系の向きだけ逆) では、左に描いていました。
            SunSite site = Resolve("    Bearing = 0, 90;\n", mirrored, out ProfileDiagnostics diag);
            Assert.Equal(SunNorthMethod.Bearing, site.Method);
            double yaw = SunYaw.Compute(site.Source, site.NorthAt(farLocation), 0, 90, second.Heading, 0);
            Assert.True(AngleDifference(yaw, baseHeading) < 1e-6, $"{yaw}");
            SunSite unmirrored = Resolve("    Bearing = 0, 90;\n", track, out _);
            double before = SunYaw.Compute(unmirrored.Source, unmirrored.NorthAt(farLocation), 0, 90, first.Heading, 0);
            Assert.True(AngleDifference(before, -baseHeading) < 1e-6, $"{before}");

            // 線路の向きの方位も、実際の向き (カーブの先で 60 度) になります。
            Assert.Equal(60, SunYaw.BearingOf(mirrored.HeadingDegreesAt(farLocation), site.NorthAt(farLocation), 0), 6);

            // 反転した形の位置は、X の符号だけが逆です。
            track.PositionAt(farLocation, out double x, out double z);
            mirrored.PositionAt(farLocation, out double mx, out double mz);
            Assert.Equal(-x, mx, 9);
            Assert.Equal(z, mz, 9);
            Assert.Equal(-track.CurvatureAt(1100), mirrored.CurvatureAt(1100));
        }

        [Fact]
        public void WithoutTrackGeometryTheSourceIsLegacy()
        {
            // 線路の形を読めなかったときは、北の向きを決められません。場所と UTC との差は使えます。
            var stations = new[] { new StationPoint("押上", 1000, false), new StationPoint("横浜", 30000, false) };
            SunSite site = Resolve(
                "    Point = \"押上\", 35.7106, 139.8128;\n    Point = \"横浜\", 35.4658, 139.6223;\n    North = 30;\n    TimeZone = 9;\n",
                null, out ProfileDiagnostics diag, stations);

            Assert.Empty(diag.Messages);
            Assert.Equal(SunSource.Legacy, site.Source);
            Assert.False(site.HasProfileNorth);
            Assert.Equal("従来", site.SourceName);
            Assert.Equal(35.7106, site.LatitudeAt(1000));
            Assert.Equal(35.4658, site.LatitudeAt(30000));
            Assert.Equal(SunUtcOrigin.Written, site.UtcOrigin);
            Assert.StartsWith("太陽の向き: 今までどおり走り始めの線路の向きから測ります (BveShadow.ini の SunNorth 0 度)。", site.Describe());

            SunSite none = SunResolver.Resolve(null, null, null, MapPath, Ini, null);
            Assert.Equal(SunSource.Legacy, none.Source);
        }

        [Fact]
        public void PerFrameQueriesDoNotAllocate()
        {
            TrackGeometry track = StraightTrack();
            double[] locations = { 0, 10000, 20000, 30000 };
            RealPoints(track, locations, 262.0, -16.8, 180.0, 1, out double[] latitudes, out double[] longitudes);
            SunSite site = Resolve(PointLines(locations, latitudes, longitudes) + "    Fit = Local;\n", track, out _);
            Assert.True(site.NorthVaries);
            site.NorthAt(1);
            site.LongitudeAt(1);
            site.SolarHoursAt(12, 1);
            SunYaw.Compute(site.Source, 1, 0, 1, 1, 0);

            long before = GC.GetAllocatedBytesForCurrentThread();
            double sum = 0;
            for (int i = 0; i < 20000; i++)
            {
                double location = i * 1.7 - 500;
                double north = site.NorthAt(location);
                double latitude = site.LatitudeAt(location);
                double solar = site.SolarHoursAt(7.2 + i * 1e-4, location);
                SunPath.Compute(solar, SunSeasonMath.Declination(23.44, latitude), latitude, out double elevation, out double azimuth);
                sum += SunYaw.Compute(site.Source, north, 0.5, azimuth, 140.3, 0) + elevation + site.LongitudeAt(location);
            }
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.False(double.IsNaN(sum));
            Assert.Equal(0, after - before);
        }
    }
}
