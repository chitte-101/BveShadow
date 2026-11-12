using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Sun
{
    /// <summary>真北の向きの出どころです。</summary>
    internal enum SunSource
    {
        /// <summary>路線の指定の Sun{} (Point、Bearing、North) から決めました。</summary>
        Profile,

        /// <summary>路線の光 (Light.Direction) を、始まりの時刻の太陽とみなして推定しました。</summary>
        Inferred,

        /// <summary>BveShadow.ini の SunNorth です (路線の初めの直線の向きから測ります)。</summary>
        Ini,

        /// <summary>今までどおり、走り始めの線路の向きから測ります (SunNorthMode = legacy か、線路の形を読めなかったとき)。</summary>
        Legacy,
    }

    /// <summary>路線の指定の Sun{} のどの欄から北の向きを決めたかです。</summary>
    internal enum SunNorthMethod
    {
        /// <summary>Sun{} からは決まっていません。</summary>
        None,

        /// <summary>2 つ以上の Point です。</summary>
        Points,

        /// <summary>Bearing です。</summary>
        Bearing,

        /// <summary>North です。</summary>
        North,
    }

    /// <summary>点から北の向きを決めたとき、どの点で決めたかです。</summary>
    internal enum SunNorthBasis
    {
        /// <summary>点からは決めていません。</summary>
        None,

        /// <summary>Line に書いた 2 点を結んで決めました。</summary>
        Line,

        /// <summary>Fit = Ends: 線路の上でいちばん離れた 2 点を結んで決めました。</summary>
        Ends,

        /// <summary>Fit = Global: すべての点から 1 つの向きを決めました。</summary>
        Global,

        /// <summary>Fit = Local: 区間ごとの向きを距離程に沿ってつなぎました。</summary>
        Local,
    }

    /// <summary>隣り合う点の区間です。地図の向きと線路の上の向きの差を、使う北の向きと比べた値を持ちます (知らせと scene.txt に出します)。</summary>
    internal sealed class SunSiteSection
    {
        public string From;
        public string To;

        /// <summary>この区間で地図と線路の上の向きを合わせる北の向きの、使う北の向きからの差 [度] (−180〜180) です。</summary>
        public double Offset;
    }

    /// <summary>UTC との差の出どころです。</summary>
    internal enum SunUtcOrigin
    {
        /// <summary>Sun{} の TimeZone に書いた値です。</summary>
        Written,

        /// <summary>Sun{} の経度から見当を付けた値です。</summary>
        Estimated,

        /// <summary>BveShadow.ini の TimeZoneMeridian ÷ 15 です。</summary>
        Ini,
    }

    /// <summary>BveShadow.ini の、太陽の向きに関わる値です (Sun{} で決まらないぶんに使います)。</summary>
    internal struct SunIniValues
    {
        /// <summary>SunNorth [度] です。</summary>
        public double North;

        /// <summary>SunLatitude [度] です。</summary>
        public double Latitude;

        /// <summary>SunLongitude [度] です。</summary>
        public double Longitude;

        /// <summary>TimeZoneMeridian [度] です。</summary>
        public double TimeZoneMeridian;

        public SunIniValues(double north, double latitude, double longitude, double timeZoneMeridian)
        {
            North = north;
            Latitude = latitude;
            Longitude = longitude;
            TimeZoneMeridian = timeZoneMeridian;
        }
    }

    /// <summary>北の向きと場所を決めるのに使った 1 つの点です (知らせと scene.txt に出します)。</summary>
    internal sealed class SunSitePoint
    {
        /// <summary>書いた名前 (駅の名前か、距離程) です。</summary>
        public string Name;

        /// <summary>距離程 [m] です。</summary>
        public double Location;

        public double Latitude;
        public double Longitude;

        /// <summary>
        /// 使う北の向きで地図の点を回し、点の重心を重ねたときの、線路の上の位置とのずれ [m] です (Fit = Local では全体の向き)。
        /// 向きを決めていなければ NaN です。
        /// </summary>
        public double Residual = double.NaN;

        public int Line;
    }

    /// <summary>
    /// 1 つのシナリオで使う、太陽の向きを決める場所の値です。距離程ごとの真北の向き (BVE の向き)、緯度、経度と、UTC との差を持ちます。
    /// シナリオを読み込むときに SunResolver が作ります。NorthAt・LatitudeAt・LongitudeAt は毎フレーム呼べます (メモリを確保しません)。
    /// </summary>
    internal sealed class SunSite
    {
        // 真北の向き [度] です。節が 2 つ以上あれば距離程に沿って折れ線でつなぎ、端の外は端の値です。無ければ ConstantNorth です。
        private double[] northLocations;
        private double[] northValues;
        private double constantNorth;

        // 場所です。点が 2 つ以上あれば距離程に沿って折れ線でつなぎます。経度は 180 度をまたいでも続くように直した値です。
        private double[] siteLocations;
        private double[] siteLatitudes;
        private double[] siteLongitudes;
        private double constantLatitude;
        private double constantLongitude;

        /// <summary>真北の向きの出どころです。</summary>
        public SunSource Source { get; private set; }

        /// <summary>路線の指定の Sun{} のどの欄から北の向きを決めたかです。Source が Profile でなければ None です。</summary>
        public SunNorthMethod Method { get; private set; }

        /// <summary>UTC との差 [時間] です。</summary>
        public double UtcOffsetHours { get; internal set; }

        /// <summary>UTC との差の出どころです。</summary>
        public SunUtcOrigin UtcOrigin { get; internal set; }

        /// <summary>場所 (緯度と経度) を Sun{} から決めたかどうかです。偽なら BveShadow.ini の値です (片方だけ ini のときも真です)。</summary>
        public bool SiteFromProfile { get; internal set; }

        /// <summary>使った Sun{} です。無ければ null です。</summary>
        public SunSpec Spec { get; internal set; }

        /// <summary>
        /// 当たった路線の指定に Sun{} があるのに、北の向きの決め方 (SunNorthMode = ini か legacy) のために使わなかったかどうかです。
        /// 真なら、知らせ (Describe) に「Sun が無い」とは書きません。
        /// </summary>
        public bool ProfileSunIgnored { get; internal set; }

        /// <summary>使った Sun{} を書いたファイルの名前です。無ければ null です。</summary>
        public string FileName { get; internal set; }

        /// <summary>使った点です (距離程の順)。北の向きを決めた点と、場所を決めた点は同じです。</summary>
        public IReadOnlyList<SunSitePoint> Points { get; internal set; } = new SunSitePoint[0];

        /// <summary>点から決めたときの決め方です。</summary>
        public SunFit Fit { get; internal set; }

        /// <summary>すべての点から決めた 1 つの向き [度] です。点から決めていなければ NaN です。</summary>
        public double GlobalNorth { get; internal set; } = double.NaN;

        /// <summary>地図の距離に対する線路の上の距離の比です。点から決めていなければ NaN です。</summary>
        public double Scale { get; internal set; } = double.NaN;

        /// <summary>点のずれの最大 [m] です。点から決めていなければ NaN です。</summary>
        public double MaxResidual { get; internal set; } = double.NaN;

        /// <summary>点から北の向きを決めたとき、どの点で決めたかです。</summary>
        public SunNorthBasis Basis { get; internal set; }

        /// <summary>北の向きを決めた 2 点 (Line か Ends) の名前です。Global と Local では、いちばん遠い 2 点です。</summary>
        public string PairFrom { get; internal set; }
        public string PairTo { get; internal set; }

        /// <summary>使った Line の行です。Line で決めていなければ 0 です。</summary>
        public int PairLine { get; internal set; }

        /// <summary>その 2 点の間の、地図の距離と、マップの線路の上の距離 (まっすぐ測った長さ) [m] です。</summary>
        public double PairChord { get; internal set; } = double.NaN;
        public double PairTrackChord { get; internal set; } = double.NaN;

        /// <summary>隣り合う点の区間 (1 km に足りない区間は次の点までつなぎます) と、その向きの差です。</summary>
        public IReadOnlyList<SunSiteSection> Sections { get; internal set; } = new SunSiteSection[0];

        /// <summary>区間の向きの差の、いちばん大きい値 (絶対値) [度] です。区間が無ければ NaN です。</summary>
        public double MaxSectionOffset
        {
            get
            {
                double max = double.NaN;
                foreach (SunSiteSection section in Sections)
                    if (!(Math.Abs(section.Offset) <= max)) max = Math.Abs(section.Offset);
                return max;
            }
        }

        /// <summary>BveShadow.ini の値です (知らせに使います)。</summary>
        public SunIniValues Ini { get; internal set; }

        /// <summary>推定したときの知らせです (SunInference の文)。無ければ null です。</summary>
        public string InferenceMessage { get; private set; }

        /// <summary>Sun{} から北の向きが決まったかどうかです。</summary>
        public bool HasProfileNorth => Method != SunNorthMethod.None;

        /// <summary>真北の向きが距離程で変わるかどうかです (Fit = Local で区間が 2 つ以上)。</summary>
        public bool NorthVaries => northLocations != null;

        /// <summary>
        /// 距離程 location [m] での真北の向き [度] です。BVE の向き (路線の初めの直線から時計回り) で、真北がどちらにあるかを表します。
        /// 方位 β の向きは、BVE の向きで NorthAt + β です。距離程に沿ってなめらかに変わるよう、0〜360 度には丸めません。
        /// Source が Legacy のときは使いません (BveShadow.ini の SunNorth を返します)。
        /// </summary>
        public double NorthAt(double location)
            => northLocations is null ? constantNorth : Interpolate(northLocations, northValues, location);

        /// <summary>距離程 location [m] での緯度 [度] です。</summary>
        public double LatitudeAt(double location)
            => siteLocations is null ? constantLatitude : Interpolate(siteLocations, siteLatitudes, location);

        /// <summary>距離程 location [m] での経度 [度] (−180 より大きく 180 以下) です。</summary>
        public double LongitudeAt(double location)
        {
            double longitude = siteLocations is null ? constantLongitude : Interpolate(siteLocations, siteLongitudes, location);
            return longitude > -180 && longitude <= 180 ? longitude : GeoCoordinate.NormalizeLongitude(longitude);
        }

        /// <summary>距離程 location [m] での太陽の時刻 [時] です。clockHours は時計の時刻です。</summary>
        public double SolarHoursAt(double clockHours, double location)
            => SunPath.SolarHours(clockHours, LongitudeAt(location), 15 * UtcOffsetHours);

        // ---- 作るとき (SunResolver と、読み込みのあとの推定) ---------------------------

        /// <summary>Sun{} から決めた向きを入れます。knots が 2 つ以上あれば、距離程に沿って折れ線でつなぎます。</summary>
        internal void SetProfileNorth(SunNorthMethod method, double north, double[] knotLocations, double[] knotValues)
        {
            Source = SunSource.Profile;
            Method = method;
            constantNorth = north;
            if (knotLocations != null && knotLocations.Length >= 2)
            {
                northLocations = knotLocations;
                northValues = knotValues;
            }
            else
            {
                northLocations = null;
                northValues = null;
                if (knotValues != null && knotValues.Length == 1) constantNorth = knotValues[0];
            }
        }

        /// <summary>
        /// Sun{} から向きが決まらなかったときの向きを入れます (推定、ini、今までどおり)。Sun{} から決まっているときは、Legacy のときだけ替えます。
        /// 推定の知らせ (message) は、scene.txt と説明に使います。読み込みのあと 1 回だけ呼びます (毎フレームは呼びません)。
        /// </summary>
        public void SetFallbackNorth(SunSource source, double north, string message)
        {
            if (source == SunSource.Profile) return;
            if (HasProfileNorth && source != SunSource.Legacy) return;
            Source = source;
            Method = SunNorthMethod.None;
            constantNorth = north;
            northLocations = null;
            northValues = null;
            InferenceMessage = source == SunSource.Inferred ? message : null;
        }

        internal void SetSite(double latitude, double longitude)
        {
            constantLatitude = latitude;
            constantLongitude = longitude;
            siteLocations = null;
            siteLatitudes = null;
            siteLongitudes = null;
        }

        internal void SetSite(double[] locations, double[] latitudes, double[] longitudes)
        {
            if (locations is null || locations.Length == 0) return;
            if (locations.Length == 1)
            {
                SetSite(latitudes[0], longitudes[0]);
                return;
            }
            siteLocations = locations;
            siteLatitudes = latitudes;
            siteLongitudes = longitudes;
        }

        // 折れ線の値です。端の外は端の値にします。xs は小さい順です。
        private static double Interpolate(double[] xs, double[] ys, double x)
        {
            int last = xs.Length - 1;
            if (!(x > xs[0])) return ys[0];
            if (x >= xs[last]) return ys[last];

            int low = 0, high = last;
            while (high - low > 1)
            {
                int middle = low + ((high - low) >> 1);
                if (xs[middle] <= x) low = middle;
                else high = middle;
            }
            double span = xs[high] - xs[low];
            if (!(span > 0)) return ys[low];
            double t = (x - xs[low]) / span;
            return ys[low] + (ys[high] - ys[low]) * t;
        }

        // ---- 知らせ -------------------------------------------------------------------

        /// <summary>
        /// 読み込みのときにログへ書く 1 行です (「太陽の向き: …」)。出どころ、使った点、真北の向き、場所、UTC との差を書きます。
        /// </summary>
        public string Describe()
        {
            var text = new StringBuilder("太陽の向き: ");
            switch (Source)
            {
                case SunSource.Profile:
                    text.Append("路線の指定「").Append(FileName).Append("」(")
                        .Append(Spec != null ? ProfileCatalog.PlaceName(Spec.Layer) : "").Append("、").Append(Spec?.Line ?? 0).Append(" 行目) の Sun から決めました。");
                    if (Method == SunNorthMethod.Points)
                    {
                        text.Append("使った点 ").Append(Points.Count).Append(" つ (").Append(PointList()).Append(")、真北は BVE の向きで ")
                            .Append(Degrees(NorthFromPair ? constantNorth : GlobalNorth)).Append(" 度");
                        if (NorthVaries)
                        {
                            MinMax(northValues, out double min, out double max);
                            // 0 度をまたぐ範囲 (359〜2 度) は、丸めずに −1〜2 度と書きます。
                            text.Append(" (区間ごと ").Append(F1(Near(min, GlobalNorth))).Append('〜').Append(F1(Near(max, GlobalNorth))).Append(" 度)");
                        }
                        text.Append("、点のずれ 最大 ").Append(Fmt(MaxResidual, "0")).Append(" m、距離の比 ").Append(Fmt(Scale, "0.00")).Append('。');
                        text.Append(DescribeFit());
                    }
                    else if (Method == SunNorthMethod.Bearing)
                    {
                        text.Append("Bearing から、真北は BVE の向きで ").Append(Degrees(constantNorth)).Append(" 度。");
                    }
                    else
                    {
                        text.Append("North に書いた値で、真北は BVE の向きで ").Append(Degrees(constantNorth)).Append(" 度。");
                    }
                    text.Append(DescribeSite()).Append('。');
                    return text.ToString();

                case SunSource.Inferred:
                    text.Append(Spec != null ? "路線の指定の Sun から北の向きが決まらないので、" : "路線の指定に Sun が無いので、")
                        .Append("路線の光から推定しました (真北は BVE の向きで ").Append(Degrees(constantNorth)).Append(" 度)。")
                        .Append(DescribeSite()).Append('。');
                    return text.ToString();

                case SunSource.Legacy:
                    text.Append("今までどおり走り始めの線路の向きから測ります (BveShadow.ini の SunNorth ").Append(Fmt(Ini.North, "0.###")).Append(" 度)。")
                        .Append(DescribeSite()).Append('。');
                    return text.ToString();

                default:
                    if (Spec is null)
                    {
                        text.Append(ProfileSunIgnored
                                ? "SunNorthMode = ini なので、路線の指定の Sun を使わず、BveShadow.ini の値を使います (真北 "
                                : "路線の指定に Sun が無く、推定もしないので、BveShadow.ini の値を使います (真北 ").Append(Fmt(constantNorth, "0.###"))
                            .Append(" 度、緯度 ").Append(Fmt(Ini.Latitude, "0.###")).Append("、経度 ").Append(Fmt(Ini.Longitude, "0.###"))
                            .Append("、標準時 ").Append(Fmt(Ini.TimeZoneMeridian, "0.###")).Append(" 度)。");
                    }
                    else
                    {
                        text.Append("路線の指定「").Append(FileName).Append("」の Sun から北の向きが決まらず、推定もしないので、BveShadow.ini の SunNorth (")
                            .Append(Fmt(constantNorth, "0.###")).Append(" 度) を使います。").Append(DescribeSite()).Append('。');
                    }
                    return text.ToString();
            }
        }

        /// <summary>北の向きを 2 点 (Line か Fit = Ends) を結んで決めたかどうかです。</summary>
        public bool NorthFromPair => Basis == SunNorthBasis.Line || Basis == SunNorthBasis.Ends;

        /// <summary>実際に使った Fit です (Line で決めたときと、点から決めていないときは、書いた Fit)。書いた Fit と違うのは、Global に戻したときだけです。</summary>
        public SunFit FitInUse
        {
            get
            {
                switch (Basis)
                {
                    case SunNorthBasis.Ends: return SunFit.Ends;
                    case SunNorthBasis.Global: return SunFit.Global;
                    case SunNorthBasis.Local: return SunFit.Local;
                    default: return Fit;
                }
            }
        }

        /// <summary>
        /// 書いた Fit を使えず Global に戻したわけです (「Fit = Ends の両端の点が 1 km 離れていない」など)。戻していなければ空です。
        /// </summary>
        public string FitFallbackReason
        {
            get
            {
                if (Basis != SunNorthBasis.Global || Fit == SunFit.Global) return string.Empty;
                return Fit == SunFit.Ends
                    ? "Fit = Ends の両端の点が 1 km 離れていないので"
                    : "Fit = Local の区間が 1 つだけなので";
            }
        }

        /// <summary>
        /// 北の向きをどの点で決めたかの文です (「北は Line『高砂』〜『金沢文庫』(30 行目) で決めました (地図で 52.3 km、マップで 51.9 km)。」)。
        /// 点から決めていなければ空です。
        /// </summary>
        public string DescribeBasis()
        {
            var text = new StringBuilder();
            switch (Basis)
            {
                case SunNorthBasis.Line:
                    text.Append("北は Line『").Append(PairFrom).Append("』〜『").Append(PairTo).Append("』(").Append(PairLine).Append(" 行目) で決めました");
                    break;
                case SunNorthBasis.Ends:
                    text.Append("北は両端の点『").Append(PairFrom).Append("』〜『").Append(PairTo).Append("』(Fit = Ends) で決めました");
                    break;
                case SunNorthBasis.Global:
                    text.Append("北はすべての点 (Fit = Global) で決めました");
                    break;
                case SunNorthBasis.Local:
                    text.Append("北は区間ごとの向き (Fit = Local) で決めました");
                    break;
                default:
                    return string.Empty;
            }
            if (!double.IsNaN(PairChord))
            {
                if (NorthFromPair) text.Append(" (地図で ");
                else text.Append(" (いちばん遠い『").Append(PairFrom).Append("』〜『").Append(PairTo).Append("』が地図で ");
                text.Append(Km(PairChord)).Append(" km、マップで ").Append(Km(PairTrackChord)).Append(" km)");
            }
            text.Append('。');
            string reason = FitFallbackReason;
            if (reason.Length > 0) text.Append(reason).Append("、Global にしました。");
            return text.ToString();
        }

        /// <summary>
        /// 決め方、点ごとのずれ、区間ごとの向きの差を、知らせに入れる形にします。区間の向きの差は、使う北の向き (Fit = Local では全体の向き) からの差です。
        /// </summary>
        public string DescribeFit()
        {
            var text = new StringBuilder(DescribeBasis());
            if (Points.Count > 0 && !double.IsNaN(Points[0].Residual))
            {
                text.Append("点のずれ: ");
                for (int i = 0; i < Points.Count; i++)
                {
                    if (i > 0) text.Append('、');
                    text.Append(Points[i].Name).Append(' ').Append(Fmt(Points[i].Residual, "0")).Append(" m");
                }
                text.Append('。');
            }
            if (Sections.Count > 0) text.Append("区間の向きの差: ").Append(SectionList("、")).Append('。');
            return text.ToString();
        }

        /// <summary>区間の向きの差を並べます (「高砂〜青砥 +1.2 度」)。</summary>
        public string SectionList(string separator)
        {
            var text = new StringBuilder();
            for (int i = 0; i < Sections.Count; i++)
            {
                if (i > 0) text.Append(separator);
                SunSiteSection section = Sections[i];
                text.Append(section.From).Append('〜').Append(section.To).Append(' ').Append(Signed(section.Offset)).Append(" 度");
            }
            return text.ToString();
        }

        private static string Signed(double degrees)
        {
            string text = Math.Abs(degrees).ToString("0.0", CultureInfo.InvariantCulture);
            if (text == "0.0") return "0.0";
            return (degrees < 0 ? "-" : "+") + text;
        }

        private static string Km(double metres) => (metres / 1000).ToString("0.0", CultureInfo.InvariantCulture);

        /// <summary>場所と UTC との差を、知らせに入れる形にします (「緯度 35.47〜35.71、経度 139.62〜139.81、UTC+9 (書いた値)」)。</summary>
        public string DescribeSite()
        {
            var text = new StringBuilder();
            if (siteLocations != null)
            {
                MinMax(siteLatitudes, out double minLatitude, out double maxLatitude);
                MinMax(siteLongitudes, out double minLongitude, out double maxLongitude);
                text.Append("緯度 ").Append(Fmt(minLatitude, "0.00")).Append('〜').Append(Fmt(maxLatitude, "0.00"))
                    .Append("、経度 ").Append(Fmt(GeoCoordinate.NormalizeLongitude(minLongitude), "0.00")).Append('〜')
                    .Append(Fmt(GeoCoordinate.NormalizeLongitude(maxLongitude), "0.00"));
            }
            else
            {
                text.Append("緯度 ").Append(Fmt(constantLatitude, "0.00")).Append("、経度 ").Append(Fmt(GeoCoordinate.NormalizeLongitude(constantLongitude), "0.00"));
            }
            text.Append('、').Append(UtcOffset.Format(UtcOffsetHours)).Append(" (").Append(UtcOriginName).Append(')');
            return text.ToString();
        }

        /// <summary>UTC との差の出どころの名前です (書いた値、経度から推定、BveShadow.ini)。</summary>
        public string UtcOriginName
        {
            get
            {
                switch (UtcOrigin)
                {
                    case SunUtcOrigin.Written: return "書いた値";
                    case SunUtcOrigin.Estimated: return "経度から推定";
                    default: return "BveShadow.ini";
                }
            }
        }

        /// <summary>出どころの名前です (路線の指定、推定、ini、従来)。一時停止の画面の説明と scene.txt に使います。</summary>
        public string SourceName
        {
            get
            {
                switch (Source)
                {
                    case SunSource.Profile: return "路線の指定";
                    case SunSource.Inferred: return "推定";
                    case SunSource.Ini: return "ini";
                    default: return "従来";
                }
            }
        }

        private string PointList()
        {
            var text = new StringBuilder();
            for (int i = 0; i < Points.Count; i++)
            {
                if (i > 0) text.Append('、');
                SunSitePoint point = Points[i];
                // 距離程で書いた点は、名前がそのまま距離程です。
                if (point.Name != null && point.Name.EndsWith(" m", StringComparison.Ordinal)) text.Append(point.Name);
                else text.Append(point.Name).Append(' ').Append(ProfileText.FormatNumber(point.Location)).Append(" m");
            }
            return text.ToString();
        }

        private static void MinMax(double[] values, out double min, out double max)
        {
            min = double.PositiveInfinity;
            max = double.NegativeInfinity;
            foreach (double value in values)
            {
                if (value < min) min = value;
                if (value > max) max = value;
            }
        }

        /// <summary>角度 [度] を 0 以上 360 未満に直します。</summary>
        public static double Wrap360(double degrees)
        {
            double wrapped = degrees - 360 * Math.Floor(degrees / 360);
            return wrapped >= 360 ? 0 : wrapped;
        }

        // reference に近い側 (±180 度以内) の値にします。
        private static double Near(double degrees, double reference) => reference + SunPath.Wrap180(degrees - reference);

        private static string Degrees(double degrees) => F1(Wrap360(degrees));

        private static string F1(double value)
        {
            string text = value.ToString("0.0", CultureInfo.InvariantCulture);
            // 359.96 を丸めた「360.0」は「0.0」と書きます。
            return text == "360.0" ? "0.0" : text;
        }

        private static string Fmt(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
    }
}
