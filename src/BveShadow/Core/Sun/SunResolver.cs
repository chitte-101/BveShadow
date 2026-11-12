using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Sun
{
    /// <summary>
    /// 路線の指定の Sun{} と、線路の形と、マップの駅から、そのシナリオの太陽の向きの値 (SunSite) を作ります。
    /// どの Sun{} を使うかを層の順で決め、点から真北の向きを求め、書き間違いらしい点を知らせます。シナリオを読み込むときに 1 回だけ使います。
    /// 路線の指定が 1 つも無くても呼べます (そのときは BveShadow.ini の値の SunSite を返します)。
    /// </summary>
    internal static class SunResolver
    {
        /// <summary>地球の半径 [m] です。</summary>
        public const double EarthRadius = 6371000;

        /// <summary>北の向きを決めるのに要る、2 点の間の地図の距離 [m] です。</summary>
        public const double MinChord = 1000;

        /// <summary>Line の 2 点の地図の距離 [m] がこれより短ければ、書いたときに知らせます (北の向きの誤差が大きくなるため)。</summary>
        public const double LineMinChord = 2000;

        /// <summary>同じ点とみなす距離程の差 [m] です。</summary>
        public const double SameLocation = 1;

        /// <summary>マップの線路の外とみなす、端からの距離 [m] です。</summary>
        public const double BeyondMargin = 5000;

        /// <summary>地図の距離と線路の上の距離の比が、1 からこれより離れたら知らせます。</summary>
        public const double ScaleTolerance = 0.1;

        /// <summary>点のずれがこれ [m] か、点の広がりの 3% の大きいほうを超えたら知らせます。</summary>
        public const double ResidualLimit = 300;

        /// <summary>区間の向きが全体の向きからこれ [度] より離れたら知らせます。</summary>
        public const double SegmentLimit = 10;

        /// <summary>Bearing を測った所の曲率 [1/m] がこれより大きければ、カーブの中と知らせます (半径 800 m)。</summary>
        public const double CurveLimit = 1.0 / 800;

        private const double ToRadians = Math.PI / 180;

        /// <summary>
        /// そのマップで使う太陽の向きの値を作ります。files は当たった路線の指定 (ZoneResolver に渡すものと同じ並び)、track は線路の形
        /// (読めなかったら null。そのときは北の向きを決めず、出どころを Legacy にします)、stations はマップの駅、mapPath は読み込んだマップのパス、
        /// ini は BveShadow.ini の値です。知らせは diag に、Sun{} を書いたファイルと行を付けて書きます。
        /// </summary>
        public static SunSite Resolve(IReadOnlyList<RouteProfileFile> files, TrackGeometry track, IReadOnlyList<StationPoint> stations,
            string mapPath, SunIniValues ini, ProfileDiagnostics diag)
        {
            if (diag is null) diag = new ProfileDiagnostics();
            var site = new SunSite { Ini = ini, UtcOffsetHours = ini.TimeZoneMeridian / 15, UtcOrigin = SunUtcOrigin.Ini };
            site.SetSite(ini.Latitude, ini.Longitude);
            site.SetFallbackNorth(track is null ? SunSource.Legacy : SunSource.Ini, ini.North, null);

            SunSpec spec = Choose(files, PathPattern.Normalize(mapPath), diag, out string fileName);
            if (spec is null) return site;

            site.Spec = spec;
            site.FileName = fileName;
            site.Fit = spec.Fit;
            new Resolution(spec, track, stations ?? new StationPoint[0], ini, diag, site).Run();
            return site;
        }

        // ---- どの Sun を使うか ------------------------------------------------------------

        /// <summary>
        /// 使う Sun{} を選びます。いちばん強い層のファイルの Sun{} を、まるごと使います (点を混ぜません)。
        /// 1 つのファイルの中では、当たった Map ブロックの Sun{} がファイルの頭の Sun{} より先です。
        /// </summary>
        private static SunSpec Choose(IReadOnlyList<RouteProfileFile> files, string mapPath, ProfileDiagnostics diag, out string fileName)
        {
            fileName = null;
            if (files is null) return null;

            SunSpec best = null;
            RouteProfileFile bestFile = null;
            List<string> sameLayer = null;
            SunSpec firstExtra = null;
            foreach (RouteProfileFile file in files)
            {
                if (file is null) continue;
                SunSpec candidate = InFile(file, mapPath);
                if (candidate is null) continue;

                if (best is null || (int)file.Layer > (int)bestFile.Layer)
                {
                    best = candidate;
                    bestFile = file;
                    sameLayer = null;
                    firstExtra = null;
                }
                else if (file.Layer == bestFile.Layer)
                {
                    if (sameLayer is null) sameLayer = new List<string> { bestFile.FileName };
                    sameLayer.Add(file.FileName);
                    if (firstExtra is null) firstExtra = candidate;
                }
            }

            if (best is null) return null;
            if (sameLayer != null)
                diag.Warning(firstExtra.SourceFile, firstExtra.Line, 1,
                    $"Sun が {sameLayer.Count} つのファイルにあります ({string.Join("、", sameLayer)})。{bestFile.FileName} の Sun を使います。");
            fileName = bestFile.FileName;
            return best;
        }

        private static SunSpec InFile(RouteProfileFile file, string mapPath)
        {
            SunSpec top = null;
            foreach (SunSpec sun in file.Suns)
            {
                if (sun is null) continue;
                if (sun.MapCondition is null)
                {
                    if (top is null) top = sun;
                    continue;
                }
                if (sun.MapCondition.Matches(mapPath)) return sun;
            }
            return top;
        }

        // ---- 1 つの Sun を解く ------------------------------------------------------------

        // 使える点です。距離程と、地球の中心から見た向き (単位ベクトル) を持ちます。
        private sealed class Usable
        {
            public SunPointSpec Spec;
            public string Name;
            public double Location;
            public double X, Y, Z;      // 単位ベクトル
            public double TrackX, TrackZ; // 線路の上の位置
        }

        private sealed class Resolution
        {
            private readonly SunSpec Spec;
            private readonly TrackGeometry Track;
            private readonly IReadOnlyList<StationPoint> Stations;
            private readonly SunIniValues Ini;
            private readonly ProfileDiagnostics Diag;
            private readonly SunSite Site;
            private readonly List<Usable> Points = new List<Usable>();

            public Resolution(SunSpec spec, TrackGeometry track, IReadOnlyList<StationPoint> stations, SunIniValues ini, ProfileDiagnostics diag, SunSite site)
            {
                Spec = spec;
                Track = track;
                Stations = stations;
                Ini = ini;
                Diag = diag;
                Site = site;
            }

            private void Warn(int line, string text) => Diag.Warning(Spec.SourceFile, line, 1, text);
            private void Info(int line, string text) => Diag.Info(Spec.SourceFile, line, 1, text);

            public void Run()
            {
                CollectPoints();
                ResolveSite();
                if (Track is null) return;

                // 強い順に Point → Bearing → North です。
                bool decided = false;
                if (Points.Count >= 2) decided = FitPoints();
                else if (Spec.Points.Count >= 2 && Points.Count < 2 && !HasUsableBearingPlace() && !Spec.North.HasValue)
                {
                    Warn(Spec.Line, Points.Count == 1
                        ? "使える点が 1 つだけなので、Point からは北の向きを決めません (Bearing を足すか、もう 1 点書きます)。"
                        : "使える点が無いので、Point からは北の向きを決めません。");
                }

                if (decided)
                {
                    if (Spec.Bearings.Count > 0) Warn(Spec.Bearings[0].Line, $"点が 2 つ以上あるので、Bearing は使いません ({Spec.Bearings[0].Line} 行目)。");
                    if (Spec.North.HasValue) Warn(Spec.NorthLine, "Point から北の向きを決めたので、North は使いません。");
                    return;
                }

                if (Spec.Bearings.Count > 0 && ResolveBearings())
                {
                    if (Spec.North.HasValue) Warn(Spec.NorthLine, "Bearing から北の向きを決めたので、North は使いません。");
                    return;
                }

                if (Spec.North.HasValue) Site.SetProfileNorth(SunNorthMethod.North, Spec.North.Value, null, null);
            }

            // ---- 点 ----------------------------------------------------------------------

            private void CollectPoints()
            {
                foreach (SunPointSpec point in Spec.Points)
                {
                    if (!TryPlace(point.Location, point.Station, point.Line, "この点", out double location, out string name)) continue;

                    Usable same = null;
                    foreach (Usable other in Points)
                        if (Math.Abs(other.Location - location) < SameLocation) same = other;
                    if (same != null)
                    {
                        Warn(point.Line, $"同じ距離程の点が 2 つあります ({same.Spec.Line} 行目と {point.Line} 行目)。後の点を飛ばします。");
                        continue;
                    }

                    var usable = new Usable { Spec = point, Name = name, Location = location };
                    UnitVector(point.Latitude, point.Longitude, out usable.X, out usable.Y, out usable.Z);
                    if (Track != null) Track.PositionAt(location, out usable.TrackX, out usable.TrackZ);
                    Points.Add(usable);
                }
                Points.Sort((a, b) => a.Location.CompareTo(b.Location));
            }

            /// <summary>
            /// 場所 (距離程か駅の名前) を、このマップの距離程にします。駅がマップに無ければ情報を書いて偽を返します。
            /// what は「この点」「この Bearing 」で、知らせの文の「…は使いません」の前に入れます。
            /// </summary>
            private bool TryPlace(double? written, string station, int line, string what, out double location, out string name)
            {
                location = 0;
                name = null;
                if (station != null)
                {
                    int count = 0;
                    StationPoint first = default(StationPoint);
                    StringBuilder list = null;
                    foreach (StationPoint candidate in Stations)
                    {
                        if (!StationMatcher.Matches(station, candidate.Name)) continue;
                        if (count == 0) first = candidate;
                        if (list is null) list = new StringBuilder();
                        if (count > 0) list.Append('、');
                        list.Append(ProfileText.FormatNumber(candidate.Location)).Append(" m");
                        count++;
                    }
                    if (count == 0)
                    {
                        Info(line, $"駅『{station}』がこのマップにないので、{what}は使いません。");
                        return false;
                    }
                    if (count > 1) Warn(line, $"駅『{station}』はこのマップに {count} つあります ({list})。初めのほうを使います。");
                    location = first.Location;
                    name = station;
                    return true;
                }

                if (!written.HasValue) return false;
                location = written.Value;
                name = ProfileText.FormatNumber(location) + " m";
                CheckBeyond(location, line);
                return true;
            }

            // 距離程が、線路とマップの駅のある範囲から 5 km より外なら知らせます (書き間違いかもしれないため)。使うのは使います。
            private void CheckBeyond(double location, int line)
            {
                double last = double.NegativeInfinity;
                double first = double.PositiveInfinity;
                if (Track != null && Track.NodeCount > 0)
                {
                    last = Track.LastLocation;
                    first = Math.Min(0, Track.FirstLocation);
                }
                foreach (StationPoint station in Stations)
                {
                    if (station.Location > last) last = station.Location;
                    if (station.Location < first) first = station.Location;
                }
                if (double.IsInfinity(last) || double.IsInfinity(first)) return;

                if (location > last + BeyondMargin)
                    Info(line, $"距離程 {ProfileText.FormatNumber(location)} m はマップの線路の先です。直線が続くとして使います。");
                else if (location < first - BeyondMargin)
                    Info(line, $"距離程 {ProfileText.FormatNumber(location)} m はマップの線路の手前です。直線が続くとして使います。");
            }

            // ---- 場所 (緯度・経度・UTC との差) ----------------------------------------------

            private void ResolveSite()
            {
                double zoneLatitude, zoneLongitude;
                bool longitudeFromSun;
                if (Points.Count > 0)
                {
                    if (Spec.Latitude.HasValue || Spec.Longitude.HasValue)
                        Warn(Spec.LatitudeLine > 0 ? Spec.LatitudeLine : Spec.LongitudeLine, "Point の緯度と経度を使うので、Latitude と Longitude は使いません。");

                    int n = Points.Count;
                    var locations = new double[n];
                    var latitudes = new double[n];
                    var longitudes = new double[n];
                    var sitePoints = new SunSitePoint[n];
                    for (int i = 0; i < n; i++)
                    {
                        Usable point = Points[i];
                        locations[i] = point.Location;
                        latitudes[i] = point.Spec.Latitude;
                        // 経度は、前の点からの差を −180〜180 度に直してつなぎます (180 度の線をまたいでも跳びません)。
                        longitudes[i] = i == 0 ? point.Spec.Longitude : longitudes[i - 1] + SunPath.Wrap180(point.Spec.Longitude - longitudes[i - 1]);
                        sitePoints[i] = new SunSitePoint
                        {
                            Name = point.Name,
                            Location = point.Location,
                            Latitude = point.Spec.Latitude,
                            Longitude = point.Spec.Longitude,
                            Line = point.Spec.Line,
                        };
                    }
                    Site.SetSite(locations, latitudes, longitudes);
                    Site.Points = sitePoints;
                    Site.SiteFromProfile = true;

                    Centroid(Points, out double cx, out double cy, out double cz);
                    zoneLatitude = Math.Asin(Math.Max(-1, Math.Min(1, cz))) / ToRadians;
                    zoneLongitude = Math.Atan2(cy, cx) / ToRadians;
                    longitudeFromSun = true;
                }
                else
                {
                    if (Spec.Latitude.HasValue != Spec.Longitude.HasValue)
                    {
                        if (Spec.Latitude.HasValue)
                            Info(Spec.LatitudeLine, $"Sun に Longitude が無いので、BveShadow.ini の SunLongitude ({Fmt(Ini.Longitude)}) を使います。");
                        else
                            Info(Spec.LongitudeLine, $"Sun に Latitude が無いので、BveShadow.ini の SunLatitude ({Fmt(Ini.Latitude)}) を使います。");
                    }
                    zoneLatitude = Spec.Latitude ?? Ini.Latitude;
                    zoneLongitude = Spec.Longitude ?? Ini.Longitude;
                    longitudeFromSun = Spec.Longitude.HasValue;
                    Site.SetSite(zoneLatitude, zoneLongitude);
                    Site.SiteFromProfile = Spec.Latitude.HasValue || Spec.Longitude.HasValue;
                }

                if (Spec.UtcOffset.HasValue)
                {
                    Site.UtcOffsetHours = Spec.UtcOffset.Value;
                    Site.UtcOrigin = SunUtcOrigin.Written;
                }
                else if (longitudeFromSun)
                {
                    Site.UtcOffsetHours = UtcOffset.Estimate(zoneLatitude, zoneLongitude);
                    Site.UtcOrigin = SunUtcOrigin.Estimated;
                }
            }

            // ---- 点から北の向きを決める -----------------------------------------------------

            private bool FitPoints()
            {
                int n = Points.Count;

                // いちばん遠い 2 点です。
                double span = 0;
                int farA = 0, farB = 1;
                for (int i = 0; i < n; i++)
                    for (int j = i + 1; j < n; j++)
                    {
                        double chord = RealChord(Points[i], Points[j]);
                        if (chord > span)
                        {
                            span = chord;
                            farA = i;
                            farB = j;
                        }
                    }
                if (span < MinChord)
                {
                    Warn(Spec.Line, $"点が近すぎて北の向きを決められません (いちばん遠い 2 点で {span.ToString("0", CultureInfo.InvariantCulture)} m)。1 km 以上離れた点を書きます。");
                    return false;
                }

                Centroid(Points, out double mx, out double my, out double mz);
                if (Math.Abs(Math.Asin(Math.Max(-1, Math.Min(1, mz))) / ToRadians) > 90 - 0.01)
                {
                    Warn(Spec.Line, "極点の近くでは北の向きが決まりません。North で書きます。");
                    return false;
                }

                // 全体の当てはめです。地図の点を、点の重心で接する平面に写し、線路の上の位置と重ねる回転を求めます。
                var realN = new double[n];
                var realE = new double[n];
                var trackZ = new double[n];
                var trackX = new double[n];
                double meanN = 0, meanE = 0, meanZ = 0, meanX = 0;
                for (int i = 0; i < n; i++)
                {
                    Tangent(mx, my, mz, Points[i].X - mx, Points[i].Y - my, Points[i].Z - mz, out realN[i], out realE[i]);
                    trackZ[i] = Points[i].TrackZ;
                    trackX[i] = Points[i].TrackX;
                    meanN += realN[i];
                    meanE += realE[i];
                    meanZ += trackZ[i];
                    meanX += trackX[i];
                }
                meanN /= n;
                meanE /= n;
                meanZ /= n;
                meanX /= n;

                double re = 0, im = 0, mirrorRe = 0, mirrorIm = 0, realSquare = 0;
                for (int i = 0; i < n; i++)
                {
                    realN[i] -= meanN;
                    realE[i] -= meanE;
                    trackZ[i] -= meanZ;
                    trackX[i] -= meanX;
                    // c_b × conj(c_r)。c = 北 (前) + i × 東 (右) です。
                    re += trackZ[i] * realN[i] + trackX[i] * realE[i];
                    im += trackX[i] * realN[i] - trackZ[i] * realE[i];
                    // 左右を反転した線路 (conj(c_b)) との当てはめです。
                    mirrorRe += trackZ[i] * realN[i] - trackX[i] * realE[i];
                    mirrorIm += -trackX[i] * realN[i] - trackZ[i] * realE[i];
                    realSquare += realN[i] * realN[i] + realE[i] * realE[i];
                }

                double psi = Math.Atan2(im, re);
                double scale = realSquare > 0 ? Math.Sqrt(re * re + im * im) / realSquare : 1;
                double cos = Math.Cos(psi), sin = Math.Sin(psi);
                double mirrorPsi = Math.Atan2(mirrorIm, mirrorRe);
                double mirrorCos = Math.Cos(mirrorPsi), mirrorSin = Math.Sin(mirrorPsi);

                var residuals = new double[n];
                double square = 0, mirrorSquare = 0, maxResidual = 0;
                for (int i = 0; i < n; i++)
                {
                    double rz = realN[i] * cos - realE[i] * sin;
                    double rx = realN[i] * sin + realE[i] * cos;
                    double dz = trackZ[i] - rz, dx = trackX[i] - rx;
                    residuals[i] = Math.Sqrt(dz * dz + dx * dx);
                    square += dz * dz + dx * dx;
                    if (residuals[i] > maxResidual) maxResidual = residuals[i];

                    double mz2 = realN[i] * mirrorCos - realE[i] * mirrorSin;
                    double mx2 = realN[i] * mirrorSin + realE[i] * mirrorCos;
                    double ez = trackZ[i] - mz2, ex = -trackX[i] - mx2;
                    mirrorSquare += ez * ez + ex * ex;
                }
                double rms = Math.Sqrt(square / n);
                double mirrorRms = Math.Sqrt(mirrorSquare / n);

                double globalNorth = SunSite.Wrap360(psi / ToRadians);
                Site.GlobalNorth = globalNorth;
                Site.Scale = scale;

                // どの点で北を決めるかです。Line (書いた順で、両方の点がこのマップにある初めの組)、無ければ Fit で決めます。
                SunNorthBasis basis = ChooseBasis(out Usable pairA, out Usable pairB, out SunLineSpec line);
                double north = globalNorth;
                if (basis == SunNorthBasis.Line || basis == SunNorthBasis.Ends)
                {
                    north = SunSite.Wrap360(SegmentNorth(pairA, pairB));
                    // 点のずれは、その北の向きで地図の点を回して、重心を重ねたときの値にします。
                    double northCos = Math.Cos(north * ToRadians), northSin = Math.Sin(north * ToRadians);
                    maxResidual = 0;
                    var pairResiduals = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        double rz = realN[i] * northCos - realE[i] * northSin;
                        double rx = realN[i] * northSin + realE[i] * northCos;
                        double dz = trackZ[i] - rz, dx = trackX[i] - rx;
                        pairResiduals[i] = Math.Sqrt(dz * dz + dx * dx);
                        if (pairResiduals[i] > maxResidual) maxResidual = pairResiduals[i];
                    }
                    for (int i = 0; i < n; i++) Site.Points[i].Residual = pairResiduals[i];
                }
                else
                {
                    pairA = Points[farA];
                    pairB = Points[farB];
                    for (int i = 0; i < n; i++) Site.Points[i].Residual = residuals[i];
                }
                Site.MaxResidual = maxResidual;
                Site.PairFrom = pairA.Name;
                Site.PairTo = pairB.Name;
                Site.PairLine = line?.Line ?? 0;
                Site.PairChord = RealChord(pairA, pairB);
                Site.PairTrackChord = TrackChord(pairA, pairB);
                // Line は書いた人が選んだ組なので、マップの形と地図の形の違い (点のずれ、区間の向き) は知らせずに、報告 (ログと scene.txt) に書きます。
                bool checkShape = basis != SunNorthBasis.Line;

                // 確かめ: 距離の比、左右の反転、外れた点。
                if (Math.Abs(scale - 1) > ScaleTolerance)
                {
                    double trackChord = TrackChord(Points[farA], Points[farB]);
                    double percent = Math.Abs(trackChord - span) / span * 100;
                    Warn(Spec.Line, $"点の間の地図の距離 ({Km(span)} km) と線路の上の距離 ({Km(trackChord)} km) が {percent.ToString("0", CultureInfo.InvariantCulture)}% 違います。"
                        + "点の距離程か座標を確かめてください。");
                }
                bool mirrored = n >= 3 && mirrorRms < 0.5 * rms && rms > 0.05 * span;
                if (mirrored)
                    Warn(Spec.Line, "点の並びが左右反転しているようです。緯度と経度、または距離程の向きの取り違えがないか確かめてください。");
                if (n >= 3 && !mirrored && checkShape)
                {
                    double limit = Math.Max(ResidualLimit, 0.03 * span);
                    for (int i = 0; i < n; i++)
                    {
                        if (residuals[i] <= limit) continue;
                        Warn(Points[i].Spec.Line, $"点『{Points[i].Name}』({Points[i].Spec.Line} 行目) が、ほかの点から決めた向きから "
                            + $"{residuals[i].ToString("0", CultureInfo.InvariantCulture)} m ずれています。座標か駅名を確かめてください。");
                    }
                }

                // 区間ごとの向きです。隣の点までが 1 km に足りなければ、その先の点までを 1 つの区間にします。
                // 区間の向きの差は、使う北の向き (Fit = Local では全体の向き) からの差です。
                var knotLocations = new List<double>();
                var knotValues = new List<double>();
                var sections = new List<SunSiteSection>();
                double reference = basis == SunNorthBasis.Local ? globalNorth : north;
                {
                    int from = 0;
                    while (from < n - 1)
                    {
                        int to = from + 1;
                        while (to < n && RealChord(Points[from], Points[to]) < MinChord) to++;
                        if (to >= n) break;

                        double segment = SegmentNorth(Points[from], Points[to]);
                        sections.Add(new SunSiteSection { From = Points[from].Name, To = Points[to].Name, Offset = SunPath.Wrap180(segment - reference) });
                        if (n >= 3)
                        {
                            // 全体の向きの近く (±180 度以内) の値にして、距離程に沿ってなめらかにつなぎます。
                            double near = globalNorth + SunPath.Wrap180(segment - globalNorth);
                            double off = Math.Abs(near - globalNorth);
                            if (off > SegmentLimit && !mirrored && checkShape)
                                Warn(Points[to].Spec.Line, $"『{Points[from].Name}』〜『{Points[to].Name}』の区間だけ向きが {off.ToString("0", CultureInfo.InvariantCulture)} 度ずれています。"
                                    + "どちらかの点を確かめてください。");
                            knotLocations.Add((Points[from].Location + Points[to].Location) * 0.5);
                            knotValues.Add(near);
                        }
                        from = to;
                    }
                }
                Site.Sections = sections.ToArray();

                if (basis == SunNorthBasis.Local && knotLocations.Count >= 2)
                {
                    Site.Basis = SunNorthBasis.Local;
                    Site.SetProfileNorth(SunNorthMethod.Points, globalNorth, knotLocations.ToArray(), knotValues.ToArray());
                }
                else
                {
                    // 区間が 1 つしか無い Fit = Local は、全体の向き 1 つと同じです。
                    Site.Basis = basis == SunNorthBasis.Local ? SunNorthBasis.Global : basis;
                    Site.SetProfileNorth(SunNorthMethod.Points, north, null, null);
                }

                if (basis != SunNorthBasis.Line && Spec.Lines.Count > 0)
                {
                    // 書いた Fit を使えずに Global に戻したときは、そのわけも書きます (報告の「北の決め方」と同じ Fit になります)。
                    string reason = Site.FitFallbackReason;
                    Info(Spec.Lines[0].Line, $"このマップには、Line の 2 点がそろう組が無いので、Fit = {Site.FitInUse} で北の向きを決めます"
                        + (reason.Length > 0 ? $" ({reason})。" : "。"));
                }
                return true;
            }

            /// <summary>
            /// 北の向きを決める点を選びます。Line を書いた順に見て、両方の点がこのマップにあり、1 km 以上離れている初めの組を使います。
            /// そのような組が無ければ、Fit で決めます (Ends なら、線路の上でいちばん離れた 2 点です)。
            /// </summary>
            private SunNorthBasis ChooseBasis(out Usable a, out Usable b, out SunLineSpec chosen)
            {
                a = null;
                b = null;
                chosen = null;
                foreach (SunLineSpec line in Spec.Lines)
                {
                    Usable first = Find(line.A), second = Find(line.B);
                    if (first is null || second is null) continue;
                    double distance = Math.Min(RealChord(first, second), TrackChord(first, second));
                    if (distance < MinChord)
                    {
                        Info(line.Line, $"Line {line.DisplayName} の 2 点は、このマップでは {Km(distance)} km しか離れていないので使いません。");
                        continue;
                    }
                    a = first;
                    b = second;
                    chosen = line;
                    return SunNorthBasis.Line;
                }

                // 使える Line が無いことは、使う Fit が決まってから (Resolve の終わりで) 知らせます。
                if (Spec.Fit == SunFit.Ends)
                {
                    Usable first = Points[0], second = Points[Points.Count - 1];
                    if (Math.Min(RealChord(first, second), TrackChord(first, second)) >= MinChord)
                    {
                        a = first;
                        b = second;
                        return SunNorthBasis.Ends;
                    }
                    return SunNorthBasis.Global;
                }
                return Spec.Fit == SunFit.Local ? SunNorthBasis.Local : SunNorthBasis.Global;
            }

            private Usable Find(SunPointSpec spec)
            {
                foreach (Usable point in Points)
                    if (ReferenceEquals(point.Spec, spec)) return point;
                return null;
            }

            // 2 点の中点で接する平面で、線路の上の向きと地図の向きの差 (真北の BVE の向き) [度] を求めます。
            private static double SegmentNorth(Usable a, Usable b)
            {
                double mx = a.X + b.X, my = a.Y + b.Y, mz = a.Z + b.Z;
                double length = Math.Sqrt(mx * mx + my * my + mz * mz);
                mx /= length;
                my /= length;
                mz /= length;
                Tangent(mx, my, mz, b.X - a.X, b.Y - a.Y, b.Z - a.Z, out double north, out double east);
                double dz = b.TrackZ - a.TrackZ, dx = b.TrackX - a.TrackX;
                return Math.Atan2(dx * north - dz * east, dz * north + dx * east) / ToRadians;
            }

            // ---- Bearing --------------------------------------------------------------------

            private bool HasUsableBearingPlace()
            {
                foreach (SunBearingSpec bearing in Spec.Bearings)
                    if (bearing.HasPlace || Points.Count == 1) return true;
                return false;
            }

            private bool ResolveBearings()
            {
                double sumSin = 0, sumCos = 0;
                int used = 0;
                bool curveNoted = false;
                foreach (SunBearingSpec bearing in Spec.Bearings)
                {
                    double location;
                    if (bearing.HasPlace)
                    {
                        if (!TryPlace(bearing.Location, bearing.Station, bearing.Line, "この Bearing ", out location, out _)) continue;
                    }
                    else if (Points.Count == 1)
                    {
                        location = Points[0].Location;
                    }
                    else
                    {
                        Warn(bearing.Line, "Bearing を測った場所が分かりません (Bearing = 場所, 方位; の形で書きます)。この Bearing を飛ばします。");
                        continue;
                    }

                    if (Math.Abs(Track.CurvatureAt(location)) > CurveLimit && !curveNoted)
                    {
                        Info(bearing.Line, "Bearing を測った所はカーブの中です。直線の所で測ると誤差が小さくなります。");
                        curveNoted = true;
                    }

                    // その場所で距離程が増える向き (線路の向き) の方位が Bearing なので、真北は 線路の向き − Bearing です。
                    double north = (Track.HeadingDegreesAt(location) - bearing.Degrees) * ToRadians;
                    sumSin += Math.Sin(north);
                    sumCos += Math.Cos(north);
                    used++;
                }

                if (used == 0) return false;
                if (Math.Sqrt(sumSin * sumSin + sumCos * sumCos) < 1e-9 * used)
                {
                    Warn(Spec.Bearings[0].Line, "Bearing から求めた北の向きが、互いに打ち消し合っています。Bearing を確かめてください。");
                    return false;
                }
                Site.SetProfileNorth(SunNorthMethod.Bearing, SunSite.Wrap360(Math.Atan2(sumSin, sumCos) / ToRadians), null, null);
                return true;
            }

            // ---- 計算 -----------------------------------------------------------------------

            private static double RealChord(Usable a, Usable b)
            {
                double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
                return EarthRadius * Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }

            private static double TrackChord(Usable a, Usable b)
            {
                double dx = a.TrackX - b.TrackX, dz = a.TrackZ - b.TrackZ;
                return Math.Sqrt(dx * dx + dz * dz);
            }

            private static string Km(double metres) => (metres / 1000).ToString("0.0", CultureInfo.InvariantCulture);

            private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>2 つの緯度・経度 [度] の間の、まっすぐ測った距離 [m] です。</summary>
        internal static double GroundDistance(double latitudeA, double longitudeA, double latitudeB, double longitudeB)
        {
            UnitVector(latitudeA, longitudeA, out double ax, out double ay, out double az);
            UnitVector(latitudeB, longitudeB, out double bx, out double by, out double bz);
            double dx = ax - bx, dy = ay - by, dz = az - bz;
            return EarthRadius * Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>緯度と経度 [度] の、地球の中心から見た向き (単位ベクトル) です。</summary>
        internal static void UnitVector(double latitude, double longitude, out double x, out double y, out double z)
        {
            double phi = latitude * ToRadians, lambda = longitude * ToRadians;
            double cos = Math.Cos(phi);
            x = cos * Math.Cos(lambda);
            y = cos * Math.Sin(lambda);
            z = Math.Sin(phi);
        }

        // 点の向きの重心 (正規化した単位ベクトル) です。
        private static void Centroid(List<Usable> points, out double x, out double y, out double z)
        {
            x = 0;
            y = 0;
            z = 0;
            foreach (Usable point in points)
            {
                x += point.X;
                y += point.Y;
                z += point.Z;
            }
            double length = Math.Sqrt(x * x + y * y + z * z);
            if (length < 1e-12)
            {
                // 地球の反対側どうしの点です。向きは決まりませんが、0 では割りません。
                x = points[0].X;
                y = points[0].Y;
                z = points[0].Z;
                return;
            }
            x /= length;
            y /= length;
            z /= length;
        }

        /// <summary>
        /// 単位ベクトル (mx, my, mz) の所で地球に接する平面の上で、差のベクトル (dx, dy, dz) の北向きと東向きの成分 [m] を求めます。
        /// 経度の差ではなく 3 次元のベクトルで求めるので、180 度の線をまたいでも同じ式です。
        /// </summary>
        internal static void Tangent(double mx, double my, double mz, double dx, double dy, double dz, out double north, out double east)
        {
            double horizontal = Math.Sqrt(mx * mx + my * my);
            double cosLambda = horizontal > 1e-12 ? mx / horizontal : 1;
            double sinLambda = horizontal > 1e-12 ? my / horizontal : 0;
            // 東 E = (−sinλ, cosλ, 0)、北 N = (−sinφ cosλ, −sinφ sinλ, cosφ)。sinφ = mz、cosφ = horizontal です。
            east = EarthRadius * (-sinLambda * dx + cosLambda * dy);
            north = EarthRadius * (-mz * cosLambda * dx - mz * sinLambda * dy + horizontal * dz);
        }
    }
}
