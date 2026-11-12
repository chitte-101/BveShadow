using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;

using SlimDX;

using BveTypes.ClassWrappers;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Sun;

using NVector3 = System.Numerics.Vector3;

namespace BveShadow
{
    /// <summary>
    /// 太陽の向きを、路線の初めの直線から測るための値を集める部分です (設計 sun-direction.md の 1.1、5.1、6、8)。
    /// - シナリオを読み込んだとき (ResolveSun): BVE の自軌道のカーブの節から線路の形 (TrackGeometry) を作り、
    ///   路線の指定の Sun{} と BveShadow.ini の値から、真北の向き・緯度と経度・UTC との差 (SunSite) を決めます。
    /// - ストラクチャーを描く前 (UpdateSunAnchor、TrackAnchor から): 地面に固定した座標系が、路線の初めの直線から見てどちらを向いているかを、
    ///   その向きを作り直したときにだけ求めます。遠くのブロックからも同じ向きが求まるかを確かめます。
    /// - 描いたあと (UpdateSunSnapshot): Sun{} から北が決まらない路線で、路線のもとの光を 1 回だけ控え、始まりの時刻の太陽とみなして北を推定します。
    /// 求めた値は描画側 (ShadowRenderer.SunSite、FrameRecorder.AnchorHeading) へ渡し、季節の太陽と設定した光の向きを、路線の初めの直線から測ります。
    /// 北の向きの決め方は BveShadow.ini の SunNorthMode で選びます (auto、noinfer、ini、legacy)。legacy では今までの式のままです。
    /// 毎フレームの処理 (UpdateSunAnchor の向きを保っているあいだと、記録を取り終えたあと) は、メモリを確保しません。
    /// </summary>
    internal sealed partial class ShadowExtension
    {
        /// <summary>推定の記録を待つ長さ [時] です。始まりから時計がこれだけ進んでも地上に出なければ、あきらめます。</summary>
        private const double SunSnapshotHours = 0.5;

        /// <summary>このシナリオの線路の形です。読めなかったら null です。</summary>
        private TrackGeometry SunTrack;

        /// <summary>このシナリオの、太陽の向きを決める場所の値です。決められなかったら null です。</summary>
        private SunSite Site;

        /// <summary>このシナリオで ResolveSun を呼び終えたかどうかです。</summary>
        private bool SunResolved;

        private string SunScenarioName;

        // ---- 作り直すときのために控える、作ったときの入力 ----

        /// <summary>当たった路線の指定のすべてです (SunNorthMode が ini か legacy のときは、Sun{} を使わないので Resolve には渡しません)。</summary>
        private IReadOnlyList<RouteProfileFile> SunFiles;
        private List<StationPoint> SunStations;
        private string SunMapPath;

        /// <summary>場所の値を作ったときの SunNorthMode と BveShadow.ini の値です。運転中に変わったら作り直します (RefreshSunSettings)。</summary>
        private string SunMode;
        private float SunIniNorth, SunIniLatitude, SunIniLongitude, SunIniMeridian;

        /// <summary>推定に使った季節の赤緯です。季節を変えたら、控えた記録から推定し直します。</summary>
        private float SunInferenceDeclination = float.NaN;

        /// <summary>一時停止の画面の「北の向きの補正」の説明に書いた、北の決め方です (変わったときだけ書き直します)。</summary>
        private int SunTrimHelpKey = int.MinValue;

        // ---- 地面に固定した座標系の向き ----

        private bool SunAnchorValid;
        private int SunAnchorEpoch;
        private int SunAnchorBlock = -1;
        private AnchorHeadingResult SunAnchor;
        private bool SunTrackChecked;

        /// <summary>線路の形を左右反転したかどうかです (AnchorHeading.Check が、曲率の符号が逆だと見つけたとき。シナリオごとに 1 回まで)。</summary>
        private bool SunTrackMirrored;

        /// <summary>地面に固定した座標系の向きを求めたときの、覚えているブロックの線路の向き [度] です。反転したときに、控えた記録の向きを直すのに使います。</summary>
        private double SunAnchorTrackHeading = double.NaN;
        private bool LoggedSunFlipped;
        private bool LoggedSunUnverified;
        private bool LoggedSunAnchorError;

        // ---- 路線の光からの推定 ----

        /// <summary>路線のもとの光の向きを、描画側へ渡すかどうかです。推定の記録を待っているあいだだけ真です。</summary>
        private bool SunWantsRawLight;

        /// <summary>推定の記録を取り終えた (か、あきらめた、か、要らない) かどうかです。真なら毎フレームの処理をしません。</summary>
        private bool SunSnapshotDone = true;

        /// <summary>このシナリオで自列車が 100 m を超えて跳んだかどうかです (DetectJump)。</summary>
        private bool SunJumped;

        private bool SunSawFlat;

        /// <summary>記録を取れる条件がそろったまま続いたフレームの数です。</summary>
        private int SunReadyFrames;

        /// <summary>記録を待ち始めてからのフレームの数です。</summary>
        private int SunSnapshotFrames;

        /// <summary>
        /// 記録を待ち始めてからこの数のフレームまでは、100 m を超える移動をジャンプと数えません。
        /// BVE が、描き始めたあとで自列車を始まりの駅へ置き直しても、推定をあきらめないようにするためです (そのときは、条件の数え直しだけをします)。
        /// </summary>
        private const int SunJumpGraceFrames = 60;

        /// <summary>
        /// 条件がこの数のフレームだけ続いてから、記録を取ります。走り始めの数フレームは、地下かどうかの判定 (影マップでの判定) がまだ落ち着いていないので、
        /// トンネルの中で始まるシナリオで、トンネルの光を取ってしまわないようにします。
        /// </summary>
        private const int SunReadyFrameCount = 30;
        private double SunStartClock = double.NaN;
        private SunInferenceSnapshot SunSnapshot;
        private SunInferenceResult SunInferred;
        private bool SunInferredValid;

        /// <summary>
        /// 記録の候補です。条件がそろった初めのフレームで取り、そこから推定した北をすぐ描画に使います (仮の北)。
        /// 条件が 30 フレーム続いたら、この候補をそのまま記録にするので、記録を取ったときに北の向き (影の向き) は変わりません。
        /// 地下に入ったら (トンネルの光かもしれないので) 捨て、地上に出た初めのフレームで取り直します。
        /// </summary>
        private SunInferenceSnapshot SunCandidate;
        private bool SunCandidateValid;
        private float SunCandidateDeclination = float.NaN;

        /// <summary>候補と記録を取ったときの、覚えているブロックの線路の向き [度] です (SunAnchorTrackHeading)。</summary>
        private double SunCandidateTrackHeading = double.NaN;
        private double SunSnapshotTrackHeading = double.NaN;

        private Func<object, double> BlockDirectionGetter;
        private bool BlockDirectionGetterTried;

        /// <summary>シナリオを閉じたときと、次のシナリオを読み込む前に、太陽の向きの値を捨てます。</summary>
        private void ResetSunSession()
        {
            SunTrack = null;
            Site = null;
            SunResolved = false;
            SunScenarioName = null;
            SunFiles = null;
            SunStations = null;
            SunMapPath = null;
            SunMode = null;
            SunInferenceDeclination = float.NaN;
            SunSnapshotFrames = 0;
            SunAnchorValid = false;
            SunAnchorBlock = -1;
            SunAnchor = default;
            SunTrackChecked = false;
            SunTrackMirrored = false;
            SunAnchorTrackHeading = double.NaN;
            SunCandidate = default;
            SunCandidateValid = false;
            SunCandidateDeclination = float.NaN;
            SunCandidateTrackHeading = double.NaN;
            SunSnapshotTrackHeading = double.NaN;
            LoggedSunFlipped = false;
            LoggedSunUnverified = false;
            LoggedSunAnchorError = false;
            SunWantsRawLight = false;
            SunSnapshotDone = true;
            SunJumped = false;
            SunSawFlat = false;
            SunReadyFrames = 0;
            SunStartClock = double.NaN;
            SunSnapshot = default;
            SunInferred = default;
            SunInferredValid = false;
            Recorder.AnchorHeading = double.NaN;
            Recorder.TrainHeading = double.NaN;
            Recorder.BaseHeading = double.NaN;
            Renderer.RawRouteLightDirection = null;
            Renderer.SunSite = null;
            Renderer.SunLocation = double.NaN;
        }

        // ---- シナリオを読み込んだとき -------------------------------------------------------

        /// <summary>
        /// 線路の形を読み、太陽の向きの値 (SunSite) を作って、ログに書きます。files は当たった路線の指定 (無ければ null)、stations はマップの駅
        /// (Zone に使ったものと同じ。無ければ、Sun{} があるときにここで読みます)、diag は路線の指定の知らせの入れ先 (無ければログだけ) です。
        /// 失敗しても、影の描画と路線の指定は続けます (太陽の向きは今までどおりです)。
        /// </summary>
        private void ResolveSun(Scenario scenario, IReadOnlyList<RouteProfileFile> files, List<StationPoint> stations, string mapPath, ProfileDiagnostics diag)
        {
            SunResolved = true;
            try
            {
                try { SunScenarioName = Path.GetFileName(BveHacker.ScenarioInfo?.Path); }
                catch (Exception) { SunScenarioName = null; }

                long started = Stopwatch.GetTimestamp();
                SunTrack = ReadTrackGeometry(scenario);
                long read = Stopwatch.GetTimestamp();

                bool ownDiag = diag is null;
                if (ownDiag) diag = new ProfileDiagnostics();
                if (stations is null && HasSun(files)) stations = ReadStationPoints(scenario?.Map);
                SunFiles = files;
                SunStations = stations;
                SunMapPath = mapPath;
                Site = BuildSunSite(diag);
                long done = Stopwatch.GetTimestamp();
                if (ownDiag) ReportProfileDiagnostics(diag, true);

                double readMs = (read - started) * 1000.0 / Stopwatch.Frequency;
                double fitMs = (done - read) * 1000.0 / Stopwatch.Frequency;
                if (SunTrack is null)
                {
                    Log.Write("線路の形を読めなかったので、北の向きは今までどおり (走り始めの線路の向き) です。");
                    Log.Write(Site.Describe());
                }
                else if (SunMode == ShadowSettings.SunNorthLegacy)
                {
                    Log.Write("線路の形: " + TrackSummary(readMs, fitMs));
                    Log.Write("太陽の向き: SunNorthMode = legacy なので、今までの式で決めます。" + Site.Describe().Substring("太陽の向き: ".Length));
                }
                else
                {
                    Log.Write("線路の形: " + TrackSummary(readMs, fitMs));
                    // SunNorthMode = ini で路線の指定に Sun があるときは、Describe がそう書きます (ProfileSunIgnored)。
                    if (Site.HasProfileNorth || SunMode != ShadowSettings.SunNorthAuto)
                    {
                        Log.Write(Site.Describe());
                    }
                    else
                    {
                        // Sun{} から北が決まらないので、地上を走り始めたフレームで路線の光から推定します (UpdateSunSnapshot)。
                        Log.Write("太陽の向き: " + (Site.Spec is null ? "路線の指定に Sun が無いので、" : $"路線の指定「{Site.FileName}」の Sun から北の向きが決まらないので、")
                            + "地上を走り始めたときに、路線の光 (Light.Direction) から北を推定します。" + Site.DescribeSite() + "。");
                        SunSnapshotDone = false;
                        SunWantsRawLight = true;
                    }
                }
                Renderer.SunSite = Site;
            }
            catch (Exception ex)
            {
                SunTrack = null;
                Site = null;
                Renderer.SunSite = null;
                SunSnapshotDone = true;
                SunWantsRawLight = false;
                Log.Write("太陽の向きの値を作れませんでした。北の向きは今までどおり (走り始めの線路の向き) です。", ex);
            }
        }

        private string TrackSummary(double readMs, double fitMs)
            => SunTrack.NodeCount == 0
                ? $"カーブの節 0 個 (まっすぐな線路)。読み取り {readMs:0.0} ms、太陽の向きの計算 {fitMs:0.0} ms。"
                : $"カーブの節 {SunTrack.NodeCount} 個、{SunTrack.FirstLocation:0}〜{SunTrack.LastLocation:0} m。読み取り {readMs:0.0} ms、太陽の向きの計算 {fitMs:0.0} ms。";

        /// <summary>
        /// 今の SunNorthMode と BveShadow.ini の値で、場所の値を作ります。ini と legacy では路線の指定の Sun{} を使いません (いつも ini の値です)。
        /// legacy では、北の向きの出どころを「従来」にします (描画は今までの式のままです)。
        /// </summary>
        private SunSite BuildSunSite(ProfileDiagnostics diag)
        {
            SunMode = Settings.SunNorthMode;
            SunIniNorth = Settings.SunNorth;
            SunIniLatitude = Settings.SunLatitude;
            SunIniLongitude = Settings.SunLongitude;
            SunIniMeridian = Settings.TimeZoneMeridian;
            var ini = new SunIniValues(SunIniNorth, SunIniLatitude, SunIniLongitude, SunIniMeridian);
            bool useProfile = SunMode == ShadowSettings.SunNorthAuto || SunMode == ShadowSettings.SunNorthNoInfer;
            SunSite site = SunResolver.Resolve(useProfile ? SunFiles : null, SunTrack, SunStations, SunMapPath, ini, diag);
            site.ProfileSunIgnored = !useProfile && HasSun(SunFiles);
            if (SunMode == ShadowSettings.SunNorthLegacy) site.SetFallbackNorth(SunSource.Legacy, ini.North, null);
            return site;
        }

        /// <summary>
        /// 運転中に、北の向きに関わる設定 (SunNorthMode、SunNorth、SunLatitude、SunLongitude、TimeZoneMeridian) か季節が変わっていたら、
        /// 場所の値を作り直し、控えた記録から北を推定し直します。変わっていなければ何もしません (メモリを確保しません)。
        /// 推定は季節の太陽の向きを使うので、あとから季節を選んだときも、ここで選んだ季節に合わせて求め直します。
        /// </summary>
        private void RefreshSunSettings()
        {
            SunSite site = Site;
            if (site is null) return;
            try
            {
                bool sameIni = SunMode == Settings.SunNorthMode && SunIniNorth == Settings.SunNorth && SunIniLatitude == Settings.SunLatitude
                    && SunIniLongitude == Settings.SunLongitude && SunIniMeridian == Settings.TimeZoneMeridian;
                float declination = Settings.SunDeclination;
                bool sameSeason = declination == SunInferenceDeclination || float.IsNaN(declination) && float.IsNaN(SunInferenceDeclination);
                if (sameIni && !SunSnapshotDone && SunCandidateValid
                    && !(declination == SunCandidateDeclination || float.IsNaN(declination) && float.IsNaN(SunCandidateDeclination)))
                {
                    // 記録を待っているあいだに季節が変わりました。仮の北を、その季節で求め直します。
                    ApplySunCandidate(site);
                    return;
                }
                if (sameIni && (sameSeason || !SunInferredValid)) return;

                if (!sameIni)
                {
                    site = BuildSunSite(new ProfileDiagnostics());
                    Site = site;
                    Renderer.SunSite = site;
                    bool infer = SunMode == ShadowSettings.SunNorthAuto && SunTrack != null && !site.HasProfileNorth;
                    if (!infer)
                    {
                        // 推定をしない決め方になりました。記録を待っていたら、やめます。
                        if (!SunSnapshotDone) StopSunSnapshot();
                    }
                    else if (SunInferredValid && SunSnapshot.Captured)
                    {
                        ApplySunInference(site);
                    }
                    else if (!SunSnapshotDone)
                    {
                        // 記録を待っています。候補があれば、新しい場所の値で仮の北を求め直します。
                        if (SunCandidateValid) ApplySunCandidate(site);
                    }
                    else if (!SunInferredValid)
                    {
                        // 推定をする決め方に変わりました。これから記録を取ります。
                        SunSnapshotDone = false;
                        SunWantsRawLight = true;
                    }
                    Log.Write("太陽の向き: 設定が変わったので、求め直しました。" + site.Describe().Substring("太陽の向き: ".Length));
                }
                else if (SunSnapshot.Captured && SunMode == ShadowSettings.SunNorthAuto && !site.HasProfileNorth)
                {
                    ApplySunInference(site);
                    Log.Write(SunInferred.Message + " (季節が変わったので、求め直しました)");
                    if (SunInferred.Note != null) Log.Write("太陽の北: " + SunInferred.Note);
                }
                else
                {
                    SunInferenceDeclination = declination;
                }
            }
            catch (Exception ex)
            {
                // 同じ失敗を毎フレーム繰り返さないよう、今の設定を「作ったときの値」として覚えます。
                SunMode = Settings.SunNorthMode;
                SunIniNorth = Settings.SunNorth;
                SunIniLatitude = Settings.SunLatitude;
                SunIniLongitude = Settings.SunLongitude;
                SunIniMeridian = Settings.TimeZoneMeridian;
                SunInferenceDeclination = Settings.SunDeclination;
                Log.Write("太陽の向きの値を作り直せませんでした。前の値を使い続けます。", ex);
            }
        }

        /// <summary>控えた記録と今の季節から北を推定し、場所の値に入れます。推定できなければ BveShadow.ini の SunNorth にします。</summary>
        private void ApplySunInference(SunSite site)
        {
            SunInferenceSnapshot snapshot = SunSnapshot;
            double iniNorth = site.Ini.North;
            SunInferenceDeclination = Settings.SunDeclination;
            SunInferred = SunInference.Infer(snapshot, site.LatitudeAt(snapshot.Location), site.LongitudeAt(snapshot.Location), site.UtcOffsetHours,
                SunInferenceDeclination, iniNorth);
            SunInferredValid = true;
            if (SunInferred.Ok) site.SetFallbackNorth(SunSource.Inferred, SunInferred.North, SunInferred.Message);
            else site.SetFallbackNorth(SunSource.Ini, iniNorth, null);
        }

        /// <summary>
        /// 記録の候補から北を推定し、仮の北として場所の値に入れます (ログには書きません)。推定できなければ BveShadow.ini の SunNorth にします。
        /// 記録を取るときは同じ候補から同じ式で求めるので、仮の北と記録から求めた北は同じ値になり、影の向きは変わりません。
        /// 候補を取ったフレームと、記録を待つあいだに季節や設定が変わったときだけ呼びます (毎フレームは呼びません)。
        /// </summary>
        private void ApplySunCandidate(SunSite site)
        {
            SunInferenceSnapshot candidate = SunCandidate;
            SunCandidateDeclination = Settings.SunDeclination;
            SunInferenceResult result = SunInference.Infer(candidate, site.LatitudeAt(candidate.Location), site.LongitudeAt(candidate.Location),
                site.UtcOffsetHours, SunCandidateDeclination, site.Ini.North);
            if (result.Ok) site.SetFallbackNorth(SunSource.Inferred, result.North, result.Message);
            else site.SetFallbackNorth(SunSource.Ini, site.Ini.North, null);
        }

        /// <summary>
        /// 一時停止の画面の「北の向きの補正」の説明に、今の北の決め方 (路線の指定、推定、ini、従来) を書きます。決め方が変わったときだけ書き直します。
        /// </summary>
        private void UpdateSunTrimRow()
        {
            SunSite site = Site;
            bool legacy = Settings.SunNorthMode == ShadowSettings.SunNorthLegacy || site != null && site.Source == SunSource.Legacy;
            int key = site is null ? -1 : legacy ? 100 : (int)site.Source;
            if (key == SunTrimHelpKey) return;
            SunTrimHelpKey = key;
            RuntimeItem item = RuntimeItemCatalog.Find(RuntimeItemCatalog.SunNorthTrimId);
            if (item is null) return;
            VisualToolBridge.Describe(item.Id, item.Group, item.Level, item.Order, RuntimeItemCatalog.PersistOf(item),
                RuntimeItemCatalog.SunNorthTrimHelp(site?.SourceName, site != null && legacy));
        }

        /// <summary>
        /// 自列車が 100 m を超えて跳んだことを覚えます (DetectJump から)。路線の光は線路に付いて回るので、跳んだ先の光からは北を推定しません。
        /// 記録を待ち始めてすぐの移動は、BVE が自列車を始まりの駅へ置いただけかもしれないので、ジャンプと数えず、条件を数え直します。
        /// </summary>
        private void NoteSunJump()
        {
            if (SunSnapshotDone) return;
            if (SunSnapshotFrames > SunJumpGraceFrames)
            {
                SunJumped = true;
                return;
            }
            SunReadyFrames = 0;
            SunStartClock = double.NaN;
            // 置き直す前の場所で取った候補は使いません (置き直したフレームは影マップも作り直すので、仮の北が替わっても目立ちません)。
            SunCandidateValid = false;
        }

        private static bool HasSun(IReadOnlyList<RouteProfileFile> files)
        {
            if (files is null) return false;
            foreach (RouteProfileFile file in files)
                if (file != null && file.Suns.Count > 0) return true;
            return false;
        }

        /// <summary>
        /// BVE の自軌道のカーブの節 (Map.MyTrack.Curves) から、線路の形を作ります。緩和曲線は 1 m ごとの節になっているので、
        /// 節は数万個になります。BveTypes の包みを節ごとに作らないよう、読む口を作って実体から直に読みます (作れなければ包みで読みます)。
        /// BVE の見張りの節 (−8.99e307) は TrackGeometry.Build が飛ばします。読めなければ null を返します。
        /// </summary>
        private TrackGeometry ReadTrackGeometry(Scenario scenario)
        {
            try
            {
                MyTrack track = scenario?.Map?.MyTrack;
                if (track is null) return null;

                List<double> locations, curvatures;
                if (!TryReadCurvesDirect(track, out locations, out curvatures))
                {
                    CurveList curves = track.Curves;
                    int count = curves.Count;
                    locations = new List<double>(count);
                    curvatures = new List<double>(count);
                    for (int i = 0; i < count; i++)
                    {
                        MapObjectBase node = curves[i];
                        if (node is null) continue;
                        locations.Add(node.Location);
                        curvatures.Add(Curve.FromSource(node.Src).Curvature);
                    }
                }
                return TrackGeometry.Build(locations, curvatures);
            }
            catch (Exception ex)
            {
                Log.Write("自軌道のカーブを読み取れませんでした。", ex);
                return null;
            }
        }

        /// <summary>カーブの節を、BVE の実体から直に読みます。口を作れなければ偽を返します。</summary>
        private bool TryReadCurvesDirect(MyTrack track, out List<double> locations, out List<double> curvatures)
        {
            locations = null;
            curvatures = null;
            try
            {
                var listGetter = BveHacker.BveTypes.GetClassInfoOf<MyTrack>().GetSourcePropertyGetterOf(nameof(MyTrack.Curves)).Source as MethodInfo;
                Func<object, double> location = LightHooks.CreateGetter<double>(BveHacker.BveTypes.GetClassInfoOf<MapObjectBase>()
                    .GetSourcePropertyGetterOf(nameof(MapObjectBase.Location)).Source as MethodInfo);
                Func<object, double> curvature = LightHooks.CreateGetter<double>(BveHacker.BveTypes.GetClassInfoOf<Curve>()
                    .GetSourcePropertyGetterOf(nameof(Curve.Curvature)).Source as MethodInfo);
                if (listGetter is null || location is null || curvature is null) return false;
                if (!(listGetter.Invoke(track.Src, null) is IList source)) return false;

                int count = source.Count;
                var ls = new List<double>(count);
                var ks = new List<double>(count);
                for (int i = 0; i < count; i++)
                {
                    object node = source[i];
                    if (node is null) continue;
                    ls.Add(location(node));
                    ks.Add(curvature(node));
                }
                locations = ls;
                curvatures = ks;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ---- 地面に固定した座標系の向き -----------------------------------------------------

        /// <summary>地面に固定した座標系の向きを、分からないことにします (TrackAnchor が失敗したとき)。</summary>
        private void DropSunAnchor()
        {
            SunAnchorValid = false;
            Recorder.AnchorHeading = double.NaN;
            Recorder.TrainHeading = double.NaN;
            Recorder.BaseHeading = double.NaN;
        }

        /// <summary>
        /// 線路の形を左右反転し (曲率の符号を逆にし)、それを使う値をすべて作り直します: 場所の値 (Sun{} の点と Bearing から決める北の向き)、
        /// 控えた推定の記録と候補の座標系の向き、推定した北。シナリオごとに 1 回までです。
        /// 記録の座標系の向きは θ_A = θ_b − a (θ_b はブロックの線路の向き、a は行列から求めた回り) で、反転すると −θ_b − a になるので、2 θ_b を引きます。
        /// </summary>
        private void MirrorSunTrack()
        {
            SunTrackMirrored = true;
            SunTrack = SunTrack.Mirrored();
            if (SunSnapshot.Captured && !double.IsNaN(SunSnapshotTrackHeading)) SunSnapshot.AnchorHeading -= 2 * SunSnapshotTrackHeading;
            if (SunCandidateValid && !double.IsNaN(SunCandidateTrackHeading)) SunCandidate.AnchorHeading -= 2 * SunCandidateTrackHeading;
            SunSnapshotTrackHeading = -SunSnapshotTrackHeading;
            SunCandidateTrackHeading = -SunCandidateTrackHeading;

            SunSite site = BuildSunSite(new ProfileDiagnostics());
            Site = site;
            Renderer.SunSite = site;
            if (SunMode == ShadowSettings.SunNorthAuto && !site.HasProfileNorth)
            {
                if (SunInferredValid && SunSnapshot.Captured) ApplySunInference(site);
                else if (!SunSnapshotDone && SunCandidateValid) ApplySunCandidate(site);
            }
            Log.Write("太陽の向き: 線路の形を反転して、求め直しました。" + site.Describe().Substring("太陽の向き: ".Length));
        }

        /// <summary>
        /// 地面に固定した座標系の +Z の、BVE の向き (路線の初めの直線から時計回り) を求めて、描く物の記録に入れます (設計 1.1)。
        /// 求め直すのは、その座標系の向きを作り直したとき (ジャンプ、シナリオの読み直し) と初めのフレームだけです。そのあいだは同じ値を使い続けるので、
        /// float の誤差で影マップが揺れません。StableAnchor = false のときは、座標系が列車のいるブロックに付いて回るので、ブロックが替わるたびに求め直します。
        /// 覚えているブロック (AnchorBlock。ふつうは列車のいるブロック) の向きと行列から求め、描いているうちでいちばん遠いブロックからも求めて比べます。
        /// </summary>
        private void UpdateSunAnchor(StructureBlockAccess access, object[] rawBlocks,
            BveTypes.ClassWrappers.Extensions.WrappedArray<StructureBlock> blocks, int min, int max)
        {
            TrackGeometry track = SunTrack;
            if (track is null)
            {
                if (SunAnchorValid) DropSunAnchor();
                return;
            }

            try
            {
                int epoch = Recorder.AnchorOrientationEpoch;
                if (!SunAnchorValid || epoch != SunAnchorEpoch || !Settings.StableAnchor && AnchorBlock != SunAnchorBlock)
                {
                    SunAnchorEpoch = epoch;
                    SunAnchorBlock = AnchorBlock;
                    SunAnchorValid = false;
                    if (AnchorBlock >= min && AnchorBlock < max)
                    {
                        int far = max - 1 - AnchorBlock >= AnchorBlock - min ? max - 1 : min;
                        BlockForwardInAnchor(AnchorBlockWorld, out double near31, out double near33);
                        BlockForwardInAnchor(BlockWorld(access, rawBlocks, blocks, far), out double far31, out double far33);
                        double nearHeading = track.HeadingDegreesAt(BlockLength * AnchorBlock);
                        SunAnchor = AnchorHeading.Check(nearHeading, near31, near33, track.HeadingDegreesAt(BlockLength * far), far31, far33);
                        if (SunAnchor.Flipped && !SunTrackMirrored)
                        {
                            // 曲率の符号が想定と逆でした。線路の形を左右反転し、北の向きも作り直してから、反転した形で求め直します。
                            if (!LoggedSunFlipped)
                            {
                                LoggedSunFlipped = true;
                                Log.Write("線路の形: " + AnchorHeading.FlippedMessage);
                            }
                            MirrorSunTrack();
                            track = SunTrack;
                            nearHeading = track.HeadingDegreesAt(BlockLength * AnchorBlock);
                            SunAnchor = AnchorHeading.Check(nearHeading, near31, near33, track.HeadingDegreesAt(BlockLength * far), far31, far33);
                        }
                        if (SunTrackMirrored)
                        {
                            // 反転した形でさらに逆と出たら、その向きは反転前の形のものなので使わず、確かめられなかったことにします。
                            if (SunAnchor.Flipped)
                                SunAnchor = new AnchorHeadingResult
                                {
                                    Heading = AnchorHeading.FromBaseToAnchor(nearHeading, near31, near33),
                                    Verified = false,
                                    Difference = SunAnchor.Difference,
                                };
                            // scene.txt に、線路の形を反転したことを書きます。
                            SunAnchor.Flipped = true;
                        }
                        SunAnchorTrackHeading = nearHeading;
                        SunAnchorValid = true;
                        if (!SunAnchor.Verified && !LoggedSunUnverified)
                        {
                            LoggedSunUnverified = true;
                            Log.Write($"線路の形: 地面に固定した座標系の向きを確かめられませんでした (ブロック {AnchorBlock} と {far} から求めた向きの差 {SunAnchor.Difference:0.00} 度)。"
                                + "列車のいるブロックから求めた向きを使います。");
                        }
                        if (!SunTrackChecked) CheckBlockDirections(track, rawBlocks, blocks, min, max);
                    }
                    Recorder.AnchorHeading = SunAnchorValid ? SunAnchor.Heading : double.NaN;
                }

                double location = LastFrameLocation;
                Recorder.TrainHeading = double.IsNaN(location) ? double.NaN : track.HeadingDegreesAt(location);

                // BVE の描画の基準 (列車のいるブロックの座標) の向きです。覚えているブロックの向きと、その行列 (ブロックの座標 → 描画の基準) から求めます。
                // 地面に固定した座標系が使えないフレームで、描画側がこの座標で太陽の向きを決めます。
                if (AnchorBlock >= 0)
                {
                    Matrix world = AnchorBlockWorld;
                    double blockHeading = track.HeadingDegreesAt(BlockLength * AnchorBlock);
                    // 曲率の符号が逆だったときは、線路の形をもう反転してあるので、同じ式のままです。
                    Recorder.BaseHeading = AnchorHeading.FromBaseToAnchor(blockHeading, world.M31, world.M33);
                }
                else
                {
                    Recorder.BaseHeading = double.NaN;
                }
            }
            catch (Exception ex)
            {
                DropSunAnchor();
                if (!LoggedSunAnchorError)
                {
                    LoggedSunAnchorError = true;
                    Log.Write("地面に固定した座標系の向きを求められませんでした。", ex);
                }
            }
        }

        /// <summary>
        /// ブロックの +Z (線路の進む向き) を、地面に固定した座標系で見た向きの X と Z です。world はブロックの行列 (ブロックの座標 → BVE の描画の基準) です。
        /// 行ベクトルの並びなので、ブロックの +Z は world の 3 行目で、それを BaseToAnchor で移します。
        /// </summary>
        private void BlockForwardInAnchor(Matrix world, out double x, out double z)
        {
            System.Numerics.Matrix4x4 m = BaseToAnchor;
            x = (double)world.M31 * m.M11 + (double)world.M32 * m.M21 + (double)world.M33 * m.M31;
            z = (double)world.M31 * m.M13 + (double)world.M32 * m.M23 + (double)world.M33 * m.M33;
        }

        /// <summary>
        /// BVE が読み込みのときにブロックへ入れた向き (StructureBlock.Direction) と、カーブの節から求めた向きを、描いているブロックで比べます。
        /// シナリオごとに 1 回だけ行い、いちばん大きい差をログに書きます (設計 1 の確かめ)。
        /// </summary>
        private void CheckBlockDirections(TrackGeometry track, object[] rawBlocks,
            BveTypes.ClassWrappers.Extensions.WrappedArray<StructureBlock> blocks, int min, int max)
        {
            SunTrackChecked = true;
            try
            {
                if (!BlockDirectionGetterTried)
                {
                    BlockDirectionGetterTried = true;
                    try
                    {
                        BlockDirectionGetter = LightHooks.CreateGetter<double>(BveHacker.BveTypes.GetClassInfoOf<StructureBlock>()
                            .GetSourcePropertyGetterOf(nameof(StructureBlock.Direction)).Source as MethodInfo);
                    }
                    catch (Exception)
                    {
                        BlockDirectionGetter = null;
                    }
                }

                double worst = 0;
                int worstBlock = -1, count = 0;
                for (int i = min; i < max; i++)
                {
                    double direction;
                    if (rawBlocks != null) direction = BlockDirectionGetter != null ? BlockDirectionGetter(rawBlocks[i]) : StructureBlock.FromSource(rawBlocks[i]).Direction;
                    else direction = blocks[i].Direction;
                    double difference = Math.Abs(SunPath.Wrap180((direction - track.HeadingAt(BlockLength * i)) * (180 / Math.PI)));
                    if (double.IsNaN(difference)) continue;
                    count++;
                    if (difference > worst)
                    {
                        worst = difference;
                        worstBlock = i;
                    }
                }
                string line = $"線路の形: ブロックの向きとの差 最大 {worst:0.###} 度 (描いているブロック {count} 個)。";
                if (worst > AnchorHeading.Tolerance)
                    line += $" ブロック {worstBlock} (距離程 {worstBlock * BlockLength:0} m) で差が大きいので、求めた北の向きがその分ずれるかもしれません。";
                Log.Write(line);
            }
            catch (Exception ex)
            {
                Log.Write("線路の形: ブロックの向きを読めなかったので、カーブの節から求めた向きを確かめていません。", ex);
            }
        }

        // ---- 路線の光からの推定の記録 -------------------------------------------------------

        /// <summary>
        /// 路線の光から北を推定するための記録を取ります (設計 6)。Sun{} から北が決まらないシナリオで、次の条件がそろった初めのフレームに 1 回だけ取ります:
        /// 自列車が地下にいない、地面に固定した座標系の向きが分かっている、ジャンプの前である、始まりから時計が 30 分進む前である
        /// (この条件が 30 フレーム続いたときに取ります)。
        /// 記録にするのは、条件がそろった初めのフレームで取った候補です。候補を取ったフレームから、その候補で推定した北 (仮の北) を描画に使うので、
        /// 30 フレーム後に記録を取ったときに影の向きが一度に回ることはありません (SunCandidate)。
        /// 光は、時刻による変化や天候が向きを置き換える前の、路線のもとの光です。時刻は BVE の時計そのまま (SunClock と SunTimeOffset を足さない) です。
        /// 取れたら (か、あきらめたら) すぐに推定してログに書き、以後は何もしません。
        /// </summary>
        private void UpdateSunSnapshot()
        {
            try
            {
                SunSite site = Site;
                if (site is null || SunTrack is null || !BveHacker.IsScenarioCreated)
                {
                    StopSunSnapshot();
                    return;
                }

                if (SunSnapshotFrames < int.MaxValue) SunSnapshotFrames++;
                double clock = BveHacker.Scenario.TimeManager.TimeMilliseconds / 3600000.0;
                if (double.IsNaN(SunStartClock)) SunStartClock = clock;
                double heading = Recorder.AnchorHeading;
                double location = LastFrameLocation;

                if (SunJumped)
                {
                    FinishSunSnapshot(default, true);
                    return;
                }
                if (Math.Abs(clock - SunStartClock) > SunSnapshotHours)
                {
                    // 候補を取ってから条件が続いているあいだに時間が切れたら、候補を記録にします (仮の北のままにして、影を回しません)。
                    // 直射光の無い路線のまま時間が切れたら、その理由で知らせます。
                    if (SunCandidateValid && SunReadyFrames > 0)
                    {
                        SunSnapshotTrackHeading = SunCandidateTrackHeading;
                        FinishSunSnapshot(SunCandidate, false);
                        return;
                    }
                    FinishSunSnapshot(SunSawFlat
                        ? new SunInferenceSnapshot(true, false, 0, 0, 0, double.IsNaN(heading) ? 0 : heading, clock, double.IsNaN(location) ? 0 : location)
                        : default, false);
                    return;
                }

                NVector3? light = Renderer.RawRouteLightStable;
                if (double.IsNaN(heading) || double.IsNaN(location) || FrameValues.Underground > 0.5f)
                {
                    SunReadyFrames = 0;
                    // 地下の光は使いません。候補を捨てて、地上に出た初めのフレームで取り直します (地下では影が見えないので、仮の北が替わっても目立ちません)。
                    if (FrameValues.Underground > 0.5f) SunCandidateValid = false;
                    return;
                }
                if (Renderer.FlatRoute)
                {
                    SunSawFlat = true;
                    SunReadyFrames = 0;
                    return;
                }
                if (!light.HasValue)
                {
                    SunReadyFrames = 0;
                    return;
                }

                if (!SunCandidateValid)
                {
                    // 条件がそろった初めのフレームで候補を取り、そこから推定した北をすぐ描画に使います。
                    // 30 フレーム待ってから北を替えると、そのフレームで影が一度に回るからです。
                    bool isDefault = false;
                    Matrix? transform = Renderer.RouteLightTransform;
                    if (transform.HasValue)
                    {
                        Matrix m = transform.Value;
                        isDefault = SunInference.IsDefaultTransform(m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33);
                    }
                    NVector3 travel = light.Value;
                    SunCandidate = new SunInferenceSnapshot(false, isDefault, travel.X, travel.Y, travel.Z, heading, clock, location);
                    SunCandidateTrackHeading = SunAnchorTrackHeading;
                    SunCandidateValid = true;
                    ApplySunCandidate(site);
                }
                if (++SunReadyFrames < SunReadyFrameCount) return;

                // 条件が続いたので、候補をそのまま記録にします。北は仮の北と同じ値になります。
                SunSnapshotTrackHeading = SunCandidateTrackHeading;
                FinishSunSnapshot(SunCandidate, false);
            }
            catch (Exception ex)
            {
                StopSunSnapshot();
                Log.Write("路線の光から北を推定するための記録を取れませんでした。BveShadow.ini の SunNorth を使います。", ex);
            }
        }

        private void StopSunSnapshot()
        {
            SunSnapshotDone = true;
            SunWantsRawLight = false;
            SunCandidateValid = false;
            Renderer.RawRouteLightDirection = null;
        }

        /// <summary>記録 (取れなかったら Captured が偽) から北を推定し、ログに書きます。推定できたら、太陽の向きの値に入れます。</summary>
        private void FinishSunSnapshot(SunInferenceSnapshot snapshot, bool jumped)
        {
            StopSunSnapshot();
            SunSite site = Site;
            SunSnapshot = snapshot;
            if (snapshot.Captured)
            {
                ApplySunInference(site);
            }
            else
            {
                SunInferenceDeclination = Settings.SunDeclination;
                SunInferred = SunInference.NotCaptured(jumped, site.Ini.North);
                SunInferredValid = true;
                // 仮の北を使っていたら、BveShadow.ini の SunNorth に戻します (ジャンプのときは影マップも作り直します)。
                site.SetFallbackNorth(SunSource.Ini, site.Ini.North, null);
            }

            string where = snapshot.Captured
                ? $" (シナリオ {SunScenarioName ?? "?"}、距離程 {snapshot.Location:0} m、地面に固定した座標系の向き {SunSite.Wrap360(snapshot.AnchorHeading):0.0} 度"
                    + (Renderer.RouteLightFixed ? "、地面に固定した光" : string.Empty) + ")"
                : string.Empty;
            Log.Write(SunInferred.Message + where);
            if (SunInferred.Note != null) Log.Write("太陽の北: " + SunInferred.Note);
        }

        // ---- 調査データ ---------------------------------------------------------------------

        /// <summary>調査データ (scene.txt) の「[太陽の向き]」です。</summary>
        private string DescribeSunForCapture()
        {
            var values = new SunSceneValues
            {
                TrainLocation = ReportLocation(),
                TrainHeading = Recorder.TrainHeading,
                AnchorHeading = Recorder.AnchorHeading,
                AnchorEpoch = Recorder.AnchorOrientationEpoch,
                AnchorCheck = SunAnchor,
                ClockHours = float.IsNaN(Settings.SunDeclination) ? double.NaN : ReadSceneHours(),
                SeasonDeclination = Settings.SunDeclination,
                SeasonName = Settings.SunSeason,
                InferencePending = !SunSnapshotDone,
                Snapshot = SunSnapshot,
                InferenceMessage = SunInferredValid ? SunInferred.Message : null,
                InferenceNote = SunInferredValid ? SunInferred.Note : null,
                Trim = Settings.SunNorthTrim,
                LegacyMode = Settings.SunNorthMode == ShadowSettings.SunNorthLegacy,
                DrawnInRouteFrame = Renderer.SunInRouteFrame,
                NorthInUse = Renderer.SunNorthInUse,
            };
            return SunSceneReport.Build(Site, in values);
        }
    }
}
