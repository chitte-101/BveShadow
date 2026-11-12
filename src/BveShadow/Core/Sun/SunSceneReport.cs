using System;
using System.Globalization;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Sun
{
    /// <summary>調査データ (scene.txt) の「[太陽の向き]」に書く、そのフレームの値です。</summary>
    internal struct SunSceneValues
    {
        /// <summary>自列車の距離程 [m] です。分からなければ NaN です。</summary>
        public double TrainLocation { get; set; }

        /// <summary>自列車の所の線路の向き [度] (BVE の向き) です。分からなければ NaN です。</summary>
        public double TrainHeading { get; set; }

        /// <summary>地面に固定した座標系の +Z の向き [度] (BVE の向き) です。分からなければ NaN です。</summary>
        public double AnchorHeading { get; set; }

        /// <summary>地面に固定した座標系の向きを作り直した回数です (FrameRecorder.AnchorOrientationEpoch)。</summary>
        public int AnchorEpoch { get; set; }

        /// <summary>地面に固定した座標系の向きを、遠くのブロックで確かめた結果です。</summary>
        public AnchorHeadingResult AnchorCheck { get; set; }

        /// <summary>太陽の位置を決める時計の時刻 [時] です (SunClock と SunTimeOffset を入れた値)。季節を選んでいなければ NaN です。</summary>
        public double ClockHours { get; set; }

        /// <summary>季節の赤緯 [度] (北半球での値) です。季節を選んでいなければ NaN です。</summary>
        public double SeasonDeclination { get; set; }

        /// <summary>季節の名前 (SunSeason) です。</summary>
        public string SeasonName { get; set; }

        /// <summary>路線の光からの推定を、まだ決めていない (記録を待っている) かどうかです。</summary>
        public bool InferencePending { get; set; }

        /// <summary>推定に使った記録です。取れていなければ Captured が偽です。</summary>
        public SunInferenceSnapshot Snapshot { get; set; }

        /// <summary>推定の結果の文です (できなかった理由を含みます)。推定をしていなければ null です。</summary>
        public string InferenceMessage { get; set; }

        /// <summary>推定に添える文 (高さが大きく違うとき) です。無ければ null です。</summary>
        public string InferenceNote { get; set; }

        /// <summary>北の向きの補正 (SunNorthTrim) [度] です。</summary>
        public double Trim { get; set; }

        /// <summary>SunNorthMode = legacy かどうかです。</summary>
        public bool LegacyMode { get; set; }

        /// <summary>直前のフレームで、太陽の向きを路線の初めの直線から測って描いたかどうかです (ShadowRenderer.SunInRouteFrame)。</summary>
        public bool DrawnInRouteFrame { get; set; }

        /// <summary>
        /// 距離程で変わる真北の向きを、描画がゆっくり追っているときの、いま描画に使っている向き [度] です (ShadowRenderer.SunNorthInUse)。
        /// 追っていなければ NaN です。
        /// </summary>
        public double NorthInUse { get; set; }
    }

    /// <summary>
    /// 調査データ (scene.txt) の「[太陽の向き]」を作ります。出どころ、真北の向き、場所、自列車の所の線路の方位、
    /// 地面に固定した座標系の向き、その場所で求めた太陽、使った点を書きます。
    /// 「真北から ○ 度」の行は、まっすぐな所で地図と比べて、北の向きが合っているかを確かめるためのものです。
    /// </summary>
    internal static class SunSceneReport
    {
        public const string Title = "[太陽の向き]";

        /// <summary>北の向きが決まっているのに、今までの式で描いたフレームに書く行です (地面に固定した座標系の向きが分からないとき)。</summary>
        public const string DrawnLegacy = "描画: このフレームは、座標系の向きが分からないので、今までの式 (走り始めの線路の向きから SunNorth を測ります) で描いています。";

        public static string Build(SunSite site, in SunSceneValues v)
        {
            var text = new StringBuilder();
            text.AppendLine(Title);
            if (site is null)
            {
                text.AppendLine("太陽の向きの値がありません (シナリオを読み込んだときに決められませんでした)。");
                return text.ToString();
            }

            text.Append("出どころ: ").AppendLine(SourceLine(site, in v));

            bool hasLocation = !double.IsNaN(v.TrainLocation);
            double location = hasLocation ? v.TrainLocation : 0;
            bool hasNorth = site.Source != SunSource.Legacy && !v.LegacyMode;
            if (hasNorth && !v.DrawnInRouteFrame) text.AppendLine(DrawnLegacy);
            double north = site.NorthAt(location);
            if (hasNorth)
            {
                text.Append("真北の BVE の向き: ").Append(Degrees(north)).Append(site.NorthVaries ? " 度 (この距離程)" : " 度");
                // 距離程で変わる北は、描画がゆっくり追います。追い付いていないときは、描画に使っている値も書きます。
                if (site.NorthVaries && !double.IsNaN(v.NorthInUse) && Math.Abs(v.NorthInUse - north) >= 0.05)
                    text.Append("、描画に使っている向き ").Append(Degrees(v.NorthInUse)).Append(" 度 (ゆっくり追っています)");
                text.Append("、補正 SunNorthTrim ").Append(Fmt(v.Trim, "0.###")).AppendLine(" 度");
            }
            else
                text.AppendLine("真北の BVE の向き: 決めていません (今までどおり、走り始めの線路の向きから測ります)");

            double latitude = site.LatitudeAt(location), longitude = site.LongitudeAt(location);
            text.Append("場所: ").Append(latitude < 0 ? "南緯 " : "北緯 ").Append(Fmt(Math.Abs(latitude), "0.0000"))
                .Append(longitude < 0 ? "、西経 " : "、東経 ").Append(Fmt(Math.Abs(longitude), "0.0000"))
                .Append('、').Append(UtcOffset.Format(site.UtcOffsetHours)).Append(" (").Append(site.UtcOriginName).AppendLine(")");

            text.Append("自列車: 距離程 ").Append(hasLocation ? Fmt(v.TrainLocation, "0.0") + " m" : "(分かりません)");
            if (double.IsNaN(v.TrainHeading))
            {
                text.AppendLine("、線路の向き (分かりません)");
            }
            else
            {
                text.Append("、線路の向き BVE ").Append(Degrees(v.TrainHeading)).Append(" 度");
                if (hasNorth)
                {
                    double bearing = SunYaw.BearingOf(v.TrainHeading, north, v.Trim);
                    text.Append(" = 真北から ").Append(Degrees(bearing)).Append(" 度 (").Append(SunYaw.CompassName(bearing)).Append(')');
                }
                text.AppendLine();
            }

            text.Append("地面に固定した座標系: ");
            if (double.IsNaN(v.AnchorHeading))
            {
                text.AppendLine("向きが分かりません");
            }
            else
            {
                text.Append("BVE の向き ").Append(Degrees(v.AnchorHeading)).Append(" 度 (epoch ").Append(v.AnchorEpoch.ToString(CultureInfo.InvariantCulture));
                if (v.AnchorCheck.Verified) text.Append("、確かめ ").Append(Fmt(v.AnchorCheck.Difference, "0.00")).Append(" 度");
                else text.Append("、遠くのブロックとの差 ").Append(Fmt(v.AnchorCheck.Difference, "0.00")).Append(" 度で確かめられていません");
                if (v.AnchorCheck.Flipped) text.Append("、線路の向きの符号が逆だったので、線路の形を反転して求めています");
                text.AppendLine(")");
            }

            if (double.IsNaN(v.ClockHours) || double.IsNaN(v.SeasonDeclination))
            {
                text.AppendLine("太陽: 季節を選んでいないので、求めていません (路線の光のままです)。");
            }
            else
            {
                double solar = site.SolarHoursAt(v.ClockHours, location);
                double declination = SunSeasonMath.Declination(v.SeasonDeclination, latitude, v.LegacyMode);
                SunPath.Compute(solar, declination, latitude, out double elevation, out double azimuth);
                text.Append("太陽 (この場所で求めた値): 時計 ").Append(Clock(v.ClockHours)).Append("、太陽の時刻 ").Append(Clock(solar))
                    .Append("、赤緯 ").Append(Fmt(declination, "0.##")).Append(" (").Append(v.SeasonName ?? "?")
                    .Append(v.LegacyMode ? "、従来どおり北半球の赤緯" : SunSeasonMath.IsSouthern(latitude) ? "、南半球" : "、北半球")
                    .Append(")、方位 ").Append(Fmt(azimuth, "0.0"))
                    .Append(" 度、高さ ").Append(Fmt(elevation, "0.0")).AppendLine(" 度");
            }

            if (site.Points.Count > 0)
            {
                text.Append("点: ");
                for (int i = 0; i < site.Points.Count; i++)
                {
                    SunSitePoint point = site.Points[i];
                    if (i > 0) text.Append(" | ");
                    // 距離程で書いた点は、名前がそのまま距離程です。
                    if (point.Name != null && point.Name.EndsWith(" m", StringComparison.Ordinal)) text.Append(point.Name);
                    else text.Append(point.Name).Append(' ').Append(Fmt(point.Location, "0")).Append(" m");
                    text.Append(' ').Append(Fmt(point.Latitude, "0.0000")).Append('/').Append(Fmt(point.Longitude, "0.0000"));
                    if (!double.IsNaN(point.Residual)) text.Append(" ずれ ").Append(Fmt(point.Residual, "0")).Append(" m");
                }
                text.AppendLine();
            }

            // どの 2 点で北を決めたかと、区間ごとの向きの差 (使う北の向きからの差) です。マップの形が地図と違う所が分かります。
            if (site.Method == SunNorthMethod.Points && site.Basis != SunNorthBasis.None)
            {
                text.Append("北の決め方: ").AppendLine(site.DescribeBasis());
                if (site.Sections.Count > 0)
                    text.Append("区間の向きの差 (最大 ").Append(Fmt(site.MaxSectionOffset, "0.0")).Append(" 度): ").AppendLine(site.SectionList(" | "));
            }

            if (!string.IsNullOrEmpty(v.InferenceMessage)) text.Append("推定: ").AppendLine(v.InferenceMessage);
            if (!string.IsNullOrEmpty(v.InferenceNote)) text.Append("推定: ").AppendLine(v.InferenceNote);
            return text.ToString();
        }

        private static string SourceLine(SunSite site, in SunSceneValues v)
        {
            if (v.LegacyMode) return "従来 (SunNorthMode = legacy なので、走り始めの線路の向きから測ります)";
            switch (site.Source)
            {
                case SunSource.Profile:
                    var text = new StringBuilder("路線の指定 (");
                    text.Append(site.FileName).Append(' ').Append((site.Spec?.Line ?? 0).ToString(CultureInfo.InvariantCulture)).Append(" 行目、");
                    if (site.Method == SunNorthMethod.Points)
                    {
                        text.Append("点 ").Append(site.Points.Count.ToString(CultureInfo.InvariantCulture)).Append(" つ、");
                        if (site.Basis == SunNorthBasis.Line) text.Append("Line ").Append(site.PairLine.ToString(CultureInfo.InvariantCulture)).Append(" 行目");
                        else
                        {
                            // 書いた Fit を使えずに Global に戻したときは、使った Fit と書いた Fit の両方を書きます。
                            text.Append("Fit = ").Append(site.FitInUse);
                            if (site.FitInUse != site.Fit) text.Append(" (書いたのは ").Append(site.Fit).Append(')');
                        }
                    }
                    else text.Append(site.Method == SunNorthMethod.Bearing ? "Bearing" : "North");
                    return text.Append(')').ToString();

                case SunSource.Inferred:
                    return v.Snapshot.Captured
                        ? "推定 (路線の光、" + Clock(v.Snapshot.ClockHours) + "、距離程 " + Fmt(v.Snapshot.Location, "0") + " m)"
                        : "推定 (路線の光)";

                case SunSource.Legacy:
                    return "従来 (線路の形を読めなかったので、走り始めの線路の向きから測ります)";

                default:
                    return "ini (BveShadow.ini の SunNorth " + Fmt(site.Ini.North, "0.###") + " 度)"
                        + (v.InferencePending ? "。路線の光からの推定は、地上を走り始めてから決めます" : string.Empty);
            }
        }

        // 時刻 [時] を「6:42」の形にします。
        internal static string Clock(double hours)
        {
            double wrapped = hours - 24 * Math.Floor(hours / 24);
            int minutes = (int)Math.Floor(wrapped * 60 + 0.5);
            if (minutes >= 24 * 60) minutes -= 24 * 60;
            return (minutes / 60).ToString(CultureInfo.InvariantCulture) + ":" + (minutes % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        private static string Degrees(double degrees)
        {
            string text = SunSite.Wrap360(degrees).ToString("0.0", CultureInfo.InvariantCulture);
            return text == "360.0" ? "0.0" : text;
        }

        private static string Fmt(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
    }
}
