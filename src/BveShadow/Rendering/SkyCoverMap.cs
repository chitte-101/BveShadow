using System;
using System.Collections.Generic;
using System.Diagnostics;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;

using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;
using NVector4 = System.Numerics.Vector4;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 上から見た覆い (SkyCover) と、運転台の日なた (CabShadow) の部分です。
    /// - 8 フレームに 1 回、運転台を中心に 160 m 四方を真上から見下ろした小さな高さの地図 (128 px、影の元だけ) を描きます。
    ///   影の元のシェーダーをそのまま使い、光を真下へ向けた正射影で描くので、各画素にはいちばん高い影の元の深度が残ります。
    /// - 毎フレーム、運転台のまわりと線路の前後の点を地図の座標にして SunProbe に渡し、上に物がある点の割合を SunProbe の a に書かせます。
    ///   運転台の目の少し上の点で影マップを 9 か所引いた日なたの割合は、SunProbe の b に書かせます。
    /// - 6 フレームに 1 回の読み戻し (SunProbe.Poll) で受け取った覆いの割合から、地下とみなすか (SkyCoverJudge) を決め、次の SunProbe に渡します。
    /// 毎フレームの経路は確保しません (地図の面は最初に 1 回作ります)。
    /// </summary>
    internal sealed partial class ShadowRenderer
    {
        private Texture CoverTexture;
        private Surface CoverSurface;
        private Surface CoverDepth;

        /// <summary>この GPU で上から見た地図を作れないことが分かったかどうかです。</summary>
        private bool CoverUnsupported;

        /// <summary>上から見た地図の範囲 (描いたときのもの) と、描いたときの運転台の位置 (地面に固定した座標系) です。</summary>
        private CascadeFit CoverFit;
        private NVector3 CoverCenter;

        /// <summary>上から見た地図が今の座標系で使えるかどうかと、描いてからのフレーム数です。</summary>
        private bool CoverValid;
        private int CoverAge;
        private int CoverOrientationEpoch = -1;

        /// <summary>
        /// 運転台がこれより動いていなければ (止まっているか、ごくゆっくり)、8 フレームおきの描き直しをしません [m]。
        /// 地図には動かない物しか描かないので、同じ場所で描き直しても同じ地図になるためです (毎回 400 回ほどの描画を省けます)。
        /// </summary>
        private const float CoverStillDistance = 0.5f;

        /// <summary>止まっていても、このフレーム数ごとには描き直します。ChangeAlpha で面が出入りしたときなどを拾うためです。</summary>
        private const int CoverSafetyFrames = 120;

        /// <summary>地図を描いたときの、遅れて読み込まれたテクスチャの数 (ModelInfo.TexturesResolved) です。増えたら描き直します。</summary>
        private int CoverTexturesResolved = -1;

        /// <summary>直前に上から見た地図を描いたときの描画回数です。</summary>
        public int LastCoverDraws { get; private set; }

        /// <summary>覆いを調べる点 (SkyCover.TapCount 個) と、そのうち地図の中にある点の数です。毎フレーム書き直します。</summary>
        private readonly NVector4[] CoverTaps = new NVector4[SkyCover.TapCount];
        private int CoverTapCount;

        /// <summary>線路の点を地面に固定した座標系へ移した作業用の配列です。足りないときだけ広げます。</summary>
        private NVector3[] TrackStable = new NVector3[64];

        /// <summary>上から見た覆いから、地下とみなすかを決める判定です。</summary>
        private readonly SkyCoverJudge CoverJudge = new SkyCoverJudge();
        private int SeenProbeReads = -1;

        /// <summary>上から見て全部覆われたまま進んだ所として、地下とみなしているかどうかです (調査用)。</summary>
        public bool CoverForcesUnderground => Settings.SkyCover && CoverJudge.Underground;

        // ---- 運転台の日なた ----

        /// <summary>運転台の点を、運転台の目からこれだけ上に置きます [m]。自車の箱を描くときは、箱の上面より上に上げます。</summary>
        private const float CabProbeHeight = 1f;

        /// <summary>運転台の点のまわり 9 か所を散らす半幅 [m] です。</summary>
        private const float CabProbeSpread = 0.6f;

        /// <summary>運転台の日なたを、前の値から寄せる速さです (毎フレーム)。木漏れ日のちらつきを抑える程度の軽いならしです。</summary>
        private const float CabProbeFollow = 0.25f;

        /// <summary>運転台の明暗の影の重みを、毎フレームならす時定数 [秒] です。6 フレームに 1 回の読み戻しの段差をならします。</summary>
        private const float CabShadeTimeConstant = 0.2f;

        /// <summary>前に運転台の明暗を求めたときの、描画の時計 (RenderClockTicks) です。</summary>
        private long CabShadeLastTicks;

        /// <summary>
        /// 運転台の明暗に使う影の重み (0〜1) です: (1 − 運転台の日なた) × 昼の度合い × 地上らしさ × 影の見え方 を、時間方向にならした値です。
        /// CabShadow = route なら 0 です。ShadowExtension がパネルの明るさの上限に lerp(1, CabShadowDim, 重み) を掛けます。
        /// </summary>
        public float CabShadeWeight { get; private set; }

        /// <summary>直前のフレームの昼の度合い (0〜1) です。調査用です。</summary>
        public float CabDayFactor { get; private set; }

        /// <summary>直前にパネルの明るさへ掛けた倍率と、そのとき路線が運転台の明るさを書いていたかどうかです。調査用に ShadowExtension が書きます。</summary>
        public float LastPanelFactor { get; set; } = 1f;
        public bool LastPanelRouteSet { get; set; }

        /// <summary>
        /// 運転台の明暗の影の重みを、毎フレーム求め直します。夜 (路線の光が暗いか、太陽が沈んだ) と地下では 0 です。
        /// 天候で影を薄くしているとき (曇天) はその分だけ弱め、雨や雪のマップで天候を路線に任せているときは 0 にします。
        /// </summary>
        private void UpdateCabShade(SceneState scene)
        {
            long cabNow = RenderClockTicks();
            float elapsed = (float)((cabNow - CabShadeLastTicks) / (double)Stopwatch.Frequency);
            CabShadeLastTicks = cabNow;
            if (Settings.CabShadowMode == CabShadowMode.Route)
            {
                CabShadeWeight = 0;
                CabDayFactor = 0;
                return;
            }

            bool cycle = DayCycleActive && !double.IsNaN(LastSunElevation);
            float day = DaylightFactor(scene) * (1 - SceneNightFactor) * (cycle ? DayLight.SunPower(LastSunElevation) : 1f);
            WeatherEffect weather = Settings.WeatherEffect ?? WeatherEffect.None;
            float look = RouteRainy && Settings.Weather == WeatherKind.Route ? 0f : weather.StrengthGain * weather.DarknessGain;
            float target = CabShade.Weight(Probe.CabSun, day, 1 - Frame.Underground, look);
            CabDayFactor = day;
            CabShadeWeight = CabShade.Follow(CabShadeWeight, target, elapsed, CabShadeTimeConstant);
        }

        /// <summary>
        /// 運転台の目の少し上の点を、その点を受け持ついちばん細かいカスケードの影マップ座標へ移します。
        /// 自車の箱を描いているときは、箱の上面より (許容差と散らす幅の分だけ) 上に置きます。箱の中や縁の点だと、太陽が低いときに自分の箱の影に入るためです。
        /// </summary>
        private void GetCabProbe(SceneState scene, out NVector4 point, out float spread, out float bias)
        {
            NVector3 up = NVector3.UnitY;
            float height = CabProbeHeight;
            if (scene.HasStableSpace)
            {
                NMatrix m = scene.BlockFromCamera;
                var blockUp = new NVector3(m.M12, m.M22, m.M32);
                if (blockUp.LengthSquared() > 1e-8f) up = NVector3.Normalize(blockUp);
                // 箱の上面は、レール (目から −Translation.Y) から箱の高さ (車両の指定の Car、無ければ OwnTrainHeight) 上です (UpdateOwnTrainGeometry と同じ)。
                if (HasOwnTrain) height = Math.Max(height, CurrentTrainOrigin.BoxHeight - m.Translation.Y + ProbeBias + CabProbeSpread);
            }
            NVector3 at = up * height;

            point = default;
            spread = 0;
            bias = 0;
            for (int cascade = 0; cascade < CascadeCount; cascade++)
            {
                CascadeFit fit = Fits[cascade];
                NMatrix toAtlas = fit.CameraToClip * ShadowMath.ClipToAtlas(cascade, CascadeCount);
                NVector3 shadow = NVector3.Transform(at, toAtlas);
                float tileLeft = (float)cascade / CascadeCount;
                float tileRight = (float)(cascade + 1) / CascadeCount;
                bool inside = shadow.X > tileLeft && shadow.X < tileRight && shadow.Y > 0 && shadow.Y < 1 && shadow.Z > 0 && shadow.Z < 1;
                if (!inside) continue;
                point = new NVector4(shadow.X, shadow.Y, shadow.Z, 1);
                spread = CabProbeSpread / Math.Max(fit.HalfExtent, 0.01f) * 0.5f / Math.Max(1, CascadeCount);
                bias = ProbeBias / Math.Max(fit.DepthRange, 0.01f);
                return;
            }
        }

        /// <summary>
        /// SunProbe に渡す、運転台の点と上から見た覆いの点です。上から見た地図が使えなければ覆いを数えさせません。
        /// </summary>
        private ProbeExtras GetProbeExtras(SceneState scene, IReadOnlyList<NVector3> trackPoints)
        {
            GetCabProbe(scene, out NVector4 cab, out float spread, out float bias);
            bool cover = PrepareCoverTaps(scene, trackPoints);
            return new ProbeExtras
            {
                CabPoint = cab,
                CabSpread = spread,
                CabBias = bias,
                CabFollow = ProbeCabFollow,
                CoverMap = cover ? CoverTexture : null,
                CoverTaps = cover ? CoverTaps : null,
                // 上から見て全部覆われたまま進んだ所と、昼なのに背景が真っ黒な所 (BackgroundCue) は、太陽の向きによらず地下へ寄せます。
                ForceUnderground = CoverForcesUnderground || BackgroundForcesUnderground,
                // 時刻による変化で太陽が地平線の近くか下にあるときは、影マップの判定を使いません (地上とみなし、覆いと背景の判定だけで地下へ寄せます)。
                SunTestOff = DayCycleActive && !DayLight.SunProbeUsable(LastSunElevation),
                // 影マップに使う光が低いときは、上から見た覆いが半分に届く所でだけ影マップの判定を使います (開けた所を地下とみなさないため)。
                // 上から見た覆いを使わない設定 (SkyCover = false)、地図を作れない装置、このフレームで覆いの割合が出ないとき (地面に固定した座標系が
                // 取れない、カメラが線路から離れていて地図の中の点が足りない) は、手がかりが影マップしか無いので今までどおりです。
                SunTestCover = DayLight.SunProbeCoverNeeded(DayLight.ElevationOf(scene.TravelStable.Y), cover, CoverTapCount, SkyCover.MinTaps),
            };
        }

        /// <summary>覆いを調べる点を、上から見た地図の座標にします。地図が使えなければ偽です。</summary>
        private bool PrepareCoverTaps(SceneState scene, IReadOnlyList<NVector3> trackPoints)
        {
            CoverTapCount = 0;
            if (!Settings.SkyCover || !CoverValid || !scene.HasStableSpace || CoverTexture is null) return false;
            if (!NMatrix.Invert(scene.BlockFromCamera, out NMatrix cameraFromBlock)) return false;

            // 線路の点 (ブロックの座標系) を、地面に固定した座標系へ移します。
            NMatrix blockToStable = cameraFromBlock * scene.StableFromCamera;
            int count = trackPoints.Count;
            if (TrackStable.Length < count) TrackStable = new NVector3[Math.Max(count, TrackStable.Length * 2)];
            for (int i = 0; i < count; i++) TrackStable[i] = NVector3.Transform(trackPoints[i], blockToStable);

            NVector3 cab = scene.StableFromCamera.Translation;
            NVector3 forward = ShadowMath.TransformDirection(new NVector3(0, 0, scene.Projection.Forward), scene.StableFromCamera);
            CoverTapCount = SkyCover.BuildTaps(TrackStable, count, cab, forward, in CoverFit, CoverTaps);
            return true;
        }

        /// <summary>
        /// 上から見た地図を、間隔が来たときだけ描き直します。地面に固定した座標系が取れないフレームでは描かず、覆いを数えません
        /// (カメラ空間で描くと、次に描き直すまでの間に地図がカメラと一緒に動いてしまうためです)。
        /// </summary>
        private void RenderCoverMap(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene, Surface target, Surface depth, Viewport viewport)
        {
            if (!Settings.SkyCover || CoverUnsupported || !scene.HasStableSpace)
            {
                CoverValid = false;
                return;
            }

            NVector3 cab = scene.StableFromCamera.Translation;
            CoverAge++;
            // 8 フレームおきの描き直しは、運転台が 0.5 m より動いたときだけです。6 m と高さ 4 m の決まりはそのままで、
            // 止まっていても 120 フレームに 1 回と、遅れてテクスチャが読み込まれたときには描き直します。
            bool moved = NVector3.DistanceSquared(cab, CoverCenter) > CoverStillDistance * CoverStillDistance;
            bool due = !CoverValid
                || CoverAge >= SkyCover.RefreshInterval && moved
                || CoverAge >= CoverSafetyFrames
                || SkyCover.HorizontalDistance(cab, CoverCenter) > SkyCover.RefreshDistance
                || Math.Abs(cab.Y - CoverCenter.Y) > 4f
                || ModelInfo.TexturesResolved != CoverTexturesResolved;
            if (!due || !EnsureCoverResources(device)) return;

            CoverFit = SkyCover.FitMap(cab, scene.StableFromCamera);
            CoverCenter = cab;
            CoverAge = 0;
            CoverTexturesResolved = ModelInfo.TexturesResolved;

            device.SetTexture(0, null);
            device.SetTexture(1, null);
            SetCommonStates(device, 1);
            device.SetRenderState(RenderState.ZWriteEnable, true);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.CullMode, (int)Cull.None);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)ColorWriteEnable.Red);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            SetModelTextureSampler(device);

            try
            {
                SetTarget(device, CoverSurface, CoverDepth, new Viewport(0, 0, SkyCover.MapResolution, SkyCover.MapResolution, 0, 1));
                device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 1, 1, 1), 1, 0);
                int drawCount = 0;
                int skipped = 0;
                // 動く物 (他の列車・信号) と自車の箱は描きません。覆いは線路の上の動かない物 (トンネル・屋根・高架) で決めます。
                DrawCasterRecords(device, draws, CoverFit, CasterSet.Static, ref drawCount, ref skipped, SkyCover.MapResolution, SkyCover.MaxCasterRadius);
                LastCoverDraws = drawCount;
                CoverValid = true;
            }
            finally
            {
                SetTarget(device, target, depth, viewport);
            }
        }

        private bool EnsureCoverResources(Device device)
        {
            if (CoverTexture != null) return true;
            Texture texture = null;
            Surface surface = null;
            Surface depth = null;
            try
            {
                texture = new Texture(device, SkyCover.MapResolution, SkyCover.MapResolution, 1, Usage.RenderTarget, Format.R32F, Pool.Default);
                surface = texture.GetSurfaceLevel(0);
                depth = Surface.CreateDepthStencil(device, SkyCover.MapResolution, SkyCover.MapResolution, Format.D24X8, MultisampleType.None, 0, true);
                CoverTexture = texture;
                CoverSurface = surface;
                CoverDepth = depth;
                CoverValid = false;
                return true;
            }
            catch (Exception exception)
            {
                depth?.Dispose();
                surface?.Dispose();
                texture?.Dispose();
                CoverUnsupported = true;
                CoverValid = false;
                Log.Write($"上から見た覆いの地図を作れないため、日の差さない場所の判定は太陽の向きだけで行います。{exception.Message}");
                return false;
            }
        }

        /// <summary>上から見た地図の面を手放します。次に使うときに作り直します。</summary>
        private void ReleaseCoverResources(bool dispose)
        {
            if (dispose)
            {
                CoverDepth?.Dispose();
                CoverSurface?.Dispose();
                CoverTexture?.Dispose();
            }
            CoverDepth = null;
            CoverSurface = null;
            CoverTexture = null;
            CoverValid = false;
            // デバイスを作り直したら、作れなかった面をもう一度試します。
            CoverUnsupported = false;
        }

        /// <summary>
        /// 新しく読み戻した覆いの割合で、地下とみなすかを決め直します。PollProbe から、新しい値が来たときだけ呼びます。
        /// SkyCover を切っているときは判定を始めからにしておきます。
        /// </summary>
        private void UpdateCoverJudge()
        {
            if (!Settings.SkyCover)
            {
                if (CoverJudge.Underground || CoverJudge.Covered > 0) CoverJudge.Reset();
                return;
            }
            if (CoverJudge.Update(Probe.CoveredAbove, TraceLocation) && Settings.RouteDebug)
            {
                Log.Write(CoverJudge.Underground
                    ? $"上から見た覆い: {TraceLocation:0} m から、全部覆われたまま進んだので地下とみなします (覆い {CoverJudge.Covered:0.00})。"
                    : $"上から見た覆い: {TraceLocation:0} m で切れ目が見えたので、地下とみなすのをやめます (覆い {CoverJudge.Covered:0.00})。");
            }
        }

        /// <summary>シナリオを開き直したときに、上から見た覆いの判定と地図を始めからにします。</summary>
        private void ResetCover()
        {
            CoverJudge.Reset();
            CoverValid = false;
            CoverAge = 0;
            CabShadeWeight = 0;
        }

        /// <summary>調査データ (scene.txt) に書く、上から見た覆いと運転台の明暗の様子です。</summary>
        private string DescribeSkyCover()
        {
            var text = new System.Text.StringBuilder();
            text.Append($"上から見た覆い (SkyCover = {(Settings.SkyCover ? "true" : "false")}): ");
            if (!Settings.SkyCover)
            {
                text.Append("使いません");
            }
            else
            {
                text.Append(CoverValid
                    ? $"地図 {SkyCover.MapResolution}px・{SkyCover.MapHalfExtent * 2:0} m 四方 ({CoverAge} フレーム前に描いた、描画 {LastCoverDraws} 回)"
                    : CoverUnsupported ? "地図を作れません" : "地図なし");
                text.Append($"、地図の中の点 {CoverTapCount}/{SkyCover.TapCount}、読み戻した覆い {Probe.CoveredAbove:0.00}");
                text.Append($"、地下とみなす {(CoverJudge.Underground ? "はい" : "いいえ")} (全部覆われたまま進んだ距離 {CoverJudge.CoveredDistance:0} m)");
            }
            text.AppendLine();
            text.Append($"運転台の明暗 (CabShadow = {Settings.CabShadow}、CabShadowDim = {Settings.CabShadowDim:0.##}): ");
            text.Append($"運転台の日なた {Probe.CabSun:0.00}、昼の度合い {CabDayFactor:0.00}、地下の度合い {Frame.Underground:0.00}、影の重み {CabShadeWeight:0.00}");
            text.Append($"、パネルの上限に掛けた倍率 {LastPanelFactor:0.00}、路線の運転台の明るさ {CabIlluminance:0.00}{(LastPanelRouteSet ? " (路線が書いた値)" : string.Empty)}");
            return text.ToString();
        }
    }
}
