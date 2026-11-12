using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;

using BoundingSphere = BveShadow.Core.BoundingSphere;

using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;
using NVector4 = System.Numerics.Vector4;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 記録したモデルから影マップを作り、BVE が描いた画面に影を乗算で重ねます。
    /// </summary>
    internal sealed partial class ShadowRenderer : IDisposable
    {
        private const int MaxCascades = 4;

        private readonly ShadowSettings Settings;
        private readonly float[] Constant4 = new float[4];
        private readonly Matrix[] CascadeMatrices = new Matrix[MaxCascades];
        private readonly SunGlare Glare;
        /// <summary>
        /// 路線が指定した、いまいる場所の運転台の明るさです。1 で明るく、0 で暗い区間です。
        /// 指定が無い路線では 1 になります。
        /// </summary>
        public float CabIlluminance { get; set; } = 1;

        /// <summary>調査用の記録に添える、自列車の距離程 [m] です。</summary>
        public double TraceLocation { get; set; }

        /// <summary>調査用の記録の書き込み先です。null なら記録しません。</summary>
        public string TracePath { get; set; }

        /// <summary>調査用に走行中の画面を連続して保存するフォルダーです。null なら保存しません。</summary>
        public string SequenceDirectory { get; set; }

        private int SequenceSaved;

        /// <summary>影を重ねた画面を、1 コマずつ番号を付けて保存します。走行中に影が出てくる様子をコマ送りで見るためです。</summary>
        private void SaveSequenceFrame(Device device, Surface target)
        {
            if (SequenceDirectory is null || SequenceSaved >= Settings.SequenceFrames) return;
            if (Settings.SequenceFrom > 0 && TraceLocation < Settings.SequenceFrom) return;
            try
            {
                Directory.CreateDirectory(SequenceDirectory);
                DiagnosticsCapture.SaveColorSurface(device, target,
                    Path.Combine(SequenceDirectory, $"{SequenceSaved:0000}_{TraceLocation:0.0}.png"));
                SequenceSaved++;
            }
            catch (Exception)
            {
                SequenceDirectory = null;
            }
        }

        private System.IO.StreamWriter TraceWriter;
        private int TracedFrames;
        private readonly System.Diagnostics.Stopwatch TraceClock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>シナリオの時刻です。0 時からの経過時間 [時]。分からないときは NaN です。</summary>
        public double SceneTimeHours { get; set; } = double.NaN;

        /// <summary>季節から計算した太陽の高さと方位です。調査用表示に出します。</summary>
        public double LastSunElevation { get; private set; } = double.NaN;
        public double LastSunAzimuth { get; private set; } = double.NaN;

        /// <summary>
        /// 影を引くときにタップを広げる半径 [テクセル] です。タップの間隔は常に 1 テクセルで、
        /// この値で広がりだけを変えます。間隔を広げると細い物が隙間に落ちてちらつきます。
        /// 0 にすると 1 点だけを引きます。平らな面には平らな影が出ます。
        /// </summary>
        private int FilterTexels => Math.Max(0, Math.Min(4, (int)Math.Round(Settings.Softness)));

        private readonly SunProbe Probe = new SunProbe();
        private readonly Bloom Bloom;
        private readonly ColorGrade Grade;
        private long GlareLastTicks;
        private readonly CascadeFit[] Fits = new CascadeFit[MaxCascades];

        /// <summary>カスケードごとの、最後に描いた影マップの位置合わせです。間引くフレームはこれを使い回します。</summary>
        private readonly CascadeFit[] CachedFits = new CascadeFit[MaxCascades];
        private readonly bool[] CachedFitValid = new bool[MaxCascades];

        /// <summary>このフレームで描き直すカスケードです。</summary>
        private readonly bool[] RefreshCascade = new bool[MaxCascades];

        /// <summary>
        /// カスケードごとの描き直しの理由です (0: 使い回した、1: 間隔どおり、2: 光の向きが変わった、3: カメラが余白を出た、4: 使い回せる影マップが無かった、
        /// 5: 余白が尽きる前に、ほかに描き直す物の無いフレームで先に描き直した (RebuildAhead))。
        /// 性能の集計に使います。
        /// </summary>
        public int[] CascadeRefreshState { get; } = new int[MaxCascades];

        /// <summary>カスケードごとの、使い回している影マップを描いたときの光の進む向き (地面に固定した座標系) です。</summary>
        private readonly NVector3[] CachedTravel = new NVector3[MaxCascades];
        private int CascadeFrame;

        /// <summary>
        /// 光の向きがこれ以上ずれたら、間引くカスケードの使い回しをやめます (cos 0.5°)。
        /// 光の向きは急に変わらないよう少しずつ追従させているので、カーブの続く区間ではほぼ毎フレームわずかに動きます。
        /// 遠いカスケードでは 0.5° のずれは影の位置で数 cm にしかならず、1 テクセル (11〜28 cm) より小さいので見えません。
        /// </summary>
        private const float CascadeReuseCos = 0.99996f;

        /// <summary>使い回している影マップを捨てます。影マップを作り直したときや、デバイスを手放したときに呼びます。</summary>
        /// <summary>取っておいた影マップと、間引くための影マップの範囲を捨て、次のフレームですべて描き直します。</summary>
        public void InvalidateCascadeCache()
        {
            ClearNearCache();
            InvalidateFar();
        }

        /// <summary>
        /// 運転中に影マップに関わる設定を変えたときに呼びます。手前のカスケードは捨てて次のフレームで描き直し、
        /// 遠景の影マップは描き上がった 1 枚 (FarStatic) を出したまま、もう 1 枚 (FarBuild) へ描き直して入れ替えます。
        /// 遠くの影が消えたり、薄い所から濃くなったりしないようにするためです。
        /// 解像度やカスケードの数を変えて影マップの面を作り直すときは、遠景の影マップも面ごと作り直します (描き上がるまで遠くの影は出ません)。
        /// </summary>
        public void RedrawShadowMaps()
        {
            ClearNearCache();
            RequestFarRedraw();
        }

        /// <summary>
        /// 運転中に、影を落とす光の向きが跳ぶ設定 (季節、時刻のずれ、天候など。RuntimeItemCatalog.LightDirectionKeys) を変えたときに呼びます。
        /// 遠景の影マップを捨てます。前の向きの影を出したまま描き直すと、描き終えたフレームで遠くの影の向きと長さが跳ぶためです。
        /// 描き上がるまでは最後のカスケードの手前で影を薄め、描き上がったら少しずつ濃くします (ジャンプのあとと同じです)。
        /// 手前のカスケードは、光が動いたフレームで描き直されるので、ここでは捨てません。
        /// </summary>
        public void DropFarShadows() => InvalidateFar();

        /// <summary>手前のカスケードの、取っておいた影マップと間引くための範囲を捨てます。</summary>
        private void ClearNearCache()
        {
            Array.Clear(CachedFitValid, 0, CachedFitValid.Length);
            Array.Clear(StaticValid, 0, StaticValid.Length);
            Array.Clear(ShadowTileSynced, 0, ShadowTileSynced.Length);
            Array.Clear(StaticStale, 0, StaticStale.Length);
            Array.Clear(StaleLinks, 0, StaleLinks.Length);
            Array.Clear(SliceTracked, 0, SliceTracked.Length);
        }

        // ---- 地下で省く処理 (仕様 6.8) ----
        // Underground = yes の Zone の「芯」にいるあいだは、太陽の影マップ・ガラス越しの影・SunProbe・まぶしさを描きません。
        // 芯に入ったフレームで影マップを「全部が影」に消し、芯を出たら近いカスケードから 1 フレームに 1 枚ずつ作り直します。

        /// <summary>直前のフレームで芯にいたかどうかです。</summary>
        private bool InSunlessCore;

        /// <summary>芯に入ってから、影マップを「全部が影」に消したかどうかです。装置の面を作り直したら消し直します。</summary>
        private bool CoreAtlasCleared;

        /// <summary>このフレームの描画の初めに、影マップを「全部が影」に消すかどうかです。</summary>
        private bool AtlasClearPending;

        /// <summary>このフレームの描画の初めに、SunProbe を初期化するかどうかと、その値 (地上らしさ) です。</summary>
        private bool ProbeSeedPending;
        private float ProbeSeedValue;

        /// <summary>
        /// カスケードごとの、受け手が影を引いてよいかどうかです。芯を出て作り直している間は、まだ作っていないカスケードを偽にし、
        /// そのカスケードの範囲には影を出しません。芯の中では「全部が影」に消した影マップを引くので真です。
        /// </summary>
        private readonly bool[] CascadeReady = { true, true, true, true };

        /// <summary>芯を出て作り直している最中なら、このフレームで作るカスケードの番号です。作り直していなければ −1 です。</summary>
        private int ResumeStage = -1;

        /// <summary>直前のフレームで、芯にいて太陽の影マップを省いたかどうかです (調査の出力用)。</summary>
        public bool SkippedSunShadows => InSunlessCore;

        /// <summary>芯を出て影マップを作り直している最中なら、次に作るカスケードの番号です。作り直していなければ −1 です (調査の出力用)。</summary>
        public int CascadeResumeStage => ResumeStage;

        /// <summary>
        /// 調査データ (scene.txt) に書く、路線の指定の様子を返します (仕様 13.4)。ShadowExtension が渡します。保存するフレームでだけ呼びます。
        /// </summary>
        public Func<string> ProfileReport { get; set; }

        /// <summary>調査データを保存したときのログの 1 行に添える、マップと距離程と区間の短いまとめを返します。保存するフレームでだけ呼びます。</summary>
        public Func<string> ProfileSummary { get; set; }

        /// <summary>
        /// 芯の出入りを調べ、このフレームの扱いを決めます。作り直している最中 (このフレームの初めの時点) なら真を返します。
        /// 芯に入ったら影マップを消す予約をし、出たら作り直しを始めて SunProbe の初期化を予約します。
        /// ジャンプで芯の外へ出たときは、少しずつではなく、このフレームで全部を作り直します。
        /// </summary>
        private bool UpdateSunlessCore()
        {
            bool core = Frame.SunlessCore;
            if (core)
            {
                if (!InSunlessCore)
                {
                    InSunlessCore = true;
                    CoreAtlasCleared = false;
                    ResumeStage = -1;
                    InvalidateCascadeCache();
                }
                // 芯の中では、消した影マップ (全部が影) をそのまま引きます。
                for (int i = 0; i < CascadeReady.Length; i++) CascadeReady[i] = true;
                if (!CoreAtlasCleared) AtlasClearPending = true;
                LastCasterDraws = 0;
                LastDynamicCasterDraws = 0;
                return false;
            }

            if (InSunlessCore)
            {
                InSunlessCore = false;
                InvalidateCascadeCache();
                bool jumped = LocationJumped;
                // SunProbe は、その場所の区間の値 (C_U) で初期化します。跳んだ先は芯の端ではないので、判定が地上を指すとみなした値 (K_U + C_U) にします。
                float seed = jumped ? Frame.SunlitK + Frame.SunlitC : Frame.SunlitC;
                ProbeSeedValue = Math.Max(0f, Math.Min(1f, seed));
                ProbeSeedPending = true;
                if (jumped || CascadeCount <= 1)
                {
                    ResumeStage = -1;
                    for (int i = 0; i < CascadeReady.Length; i++) CascadeReady[i] = true;
                }
                else
                {
                    ResumeStage = 0;
                    for (int i = 0; i < CascadeReady.Length; i++) CascadeReady[i] = false;
                }
                if (Settings.RouteDebug)
                    Log.Write($"路線の指定: {TraceLocation:0} m で芯を出ました。影マップを{(jumped ? "このフレームで全部" : "近いカスケードから 1 フレームに 1 枚ずつ")}作り直します (SunProbe の初期値 {ProbeSeedValue:0.00})。");
            }
            return ResumeStage >= 0;
        }

        /// <summary>影マップ (と取り置き用の影マップ) を、どの受け手から見ても影になる値 (深度 0) で消します。</summary>
        private void ClearAtlasToShadow(Device device)
        {
            AtlasClearPending = false;
            // 消したあとのいつもの影マップは、取っておいた影と動く物の重ね合わせではありません。次は 1 枚まるごと写します。
            Array.Clear(ShadowTileSynced, 0, ShadowTileSynced.Length);
            if (ShadowSurface is null) return;
            var full = new Viewport(0, 0, AtlasWidth, AtlasHeight, 0, 1);
            SetTarget(device, ShadowSurface, ShadowDepth, full);
            device.Clear(ClearFlags.Target, new Color4(0, 0, 0, 0), 1, 0);
            if (StaticSurface != null)
            {
                SetTarget(device, StaticSurface, ShadowDepth, full);
                device.Clear(ClearFlags.Target, new Color4(0, 0, 0, 0), 1, 0);
            }
            CoreAtlasCleared = true;
        }

        // ---- 先に用意する面とシェーダー (仕様 1.3) ----

        /// <summary>次の描画で、色の補正・局所光・前照灯の影マップの面とシェーダーを先に用意するかどうかです。</summary>
        private bool PrewarmRequested;

        /// <summary>
        /// 次の描画で、色の補正の面とシェーダー、局所光のシェーダー、前照灯の影マップを用意します。
        /// 路線の指定に色・明るさ・暗いトンネルの区間があるとき、シナリオを読み込んだあとの最初のフレームと、装置を作り直したあとの最初のフレームに呼びます。
        /// 最初の坑口で、面の作成とシェーダーのコンパイルで引っかからないようにするためです。
        /// </summary>
        public void RequestPrewarm() => PrewarmRequested = true;

        private bool LoggedMultisamplePrewarm;

        /// <summary>色の補正・局所光・前照灯の影マップの面とシェーダーを用意します。失敗しても、使うときにもう一度作るので、ログに書くだけです。</summary>
        public void Prewarm(Device device)
        {
            PrewarmRequested = false;
            try
            {
                using (SurfaceLease target = DeviceSurfaces.RenderTarget(0))
                {
                    if (target.Value != null && !Grade.Prewarm(device, target.Value.Description) && !LoggedMultisamplePrewarm)
                    {
                        LoggedMultisamplePrewarm = true;
                        Log.Write("画面がマルチサンプルなので、路線の指定の画面の色 (WhiteBalance の Screen、SaturationScale、Exposure) は効きません (WhiteBalance の Light は効きます)。");
                    }
                }
                if (Settings.LocalLights)
                {
                    if (LocalLightShader is null) LocalLightShader = ShaderSet.Compile(device, "LocalLight.hlsl");
                    if (LightCompositeShader is null) LightCompositeShader = ShaderSet.CompilePixelShader(device, "LightComposite.hlsl", "ps_2_0");
                    if (Settings.HeadlightShadow && Settings.Headlight != "off") EnsureSpotResources(device);
                }
            }
            catch (Exception ex)
            {
                Log.Write("色の補正と局所光の面を先に用意できませんでした (使うときに作ります)。", ex);
            }
        }

        // ---- 動かない物の影の取り置き ----
        // 建物や線路の影は、カメラが動いても地面に対しては動きません。地面に固定した座標系で描いた影マップを取っておき、
        // カメラがその範囲を出るまで使い回します。毎フレームは、取っておいた影を写してから、動く物の影だけを描き足します。

        /// <summary>動かない物の影だけを描いて取っておく影マップです。形は ShadowAtlas と同じです。</summary>
        private Texture StaticAtlas;
        private Surface StaticSurface;

        /// <summary>カスケードごとの、取っておいた影マップの範囲 (地面に固定した座標系) です。</summary>
        private readonly CascadeFit[] StaticFits = new CascadeFit[MaxCascades];
        private readonly bool[] StaticValid = new bool[MaxCascades];
        private readonly NVector3[] StaticTravel = new NVector3[MaxCascades];

        /// <summary>取り置きの影マップを描いたときの北の向き [度] (SceneState.DriftNorth) です。</summary>
        private readonly double[] StaticNorth = new double[MaxCascades];
        private readonly int[] StaticAge = new int[MaxCascades];

        /// <summary>取っておいた影マップを描いたときの距離帯の半径 [m] です。ズームで距離帯が縮んだら細かく描き直します。</summary>
        private readonly float[] StaticSliceRadius = new float[MaxCascades];

        /// <summary>このフレームで、光の向きのずれか年齢を理由に描き直したかどうかです。1 フレームに 1 枚までにします。</summary>
        private bool StaticSoftRebuildUsed;

        private int SeenAnchorEpoch = -1;
        private int SeenTexturesResolved = -1;

        /// <summary>
        /// 取っておいた影を、範囲を出なくてもこのフレーム数で描き直します。
        /// あとから読み込まれたテクスチャ (抜きのある板) や、遠くで新しく描かれ始めたブロックを拾うためです。
        /// </summary>
        private const int StaticMaxAge = 600;

        /// <summary>このフレームで、取っておいた影を使うかどうかです。</summary>
        private bool StaticCacheActive;

        // ---- 取っておいた影の写し戻し ----
        // 毎フレーム、いつもの影マップへ取っておいた影を写し、その上に動く物を描き足します。1 枚まるごと写すと、
        // 2048 px の R32F で 1 枚 16 MB を毎フレーム写すことになります (3 枚で GPU 0.3 ms ほど)。
        // 前のフレームに動く物を描き足した範囲の外は、取っておいた影のままなので、その範囲だけを写し戻せば同じ結果になります。

        /// <summary>カスケードごとの、前のフレームに動く物を描き足した範囲 (アトラスの画素) です。次のフレームは、この範囲だけを写し戻します。</summary>
        private readonly DirtyRectList[] DynamicRects = NewRectLists();

        /// <summary>このフレームに描き足す範囲を集める作業用の一覧です。描き足したら DynamicRects と入れ替えます。</summary>
        private readonly DirtyRectList[] NextDynamicRects = NewRectLists();

        /// <summary>
        /// カスケードごとの、前のフレームに描き足した物の並び (動く物の行列と面、自車の箱、選び方の設定) です。
        /// このフレームの並びとまったく同じなら、いつもの影マップのその 1 枚はもう出来上がっているので、写し戻しも描き足しも省きます。
        /// </summary>
        private readonly FrameSignature[] DynamicSignatures = NewSignatures();
        private readonly FrameSignature[] NextDynamicSignatures = NewSignatures();

        /// <summary>
        /// カスケードごとに、いつもの影マップのその 1 枚が「取っておいた影 + DynamicRects の中に描き足した動く物」になっているかどうかです。
        /// 偽なら、次は 1 枚まるごと写します (影マップを作った・消した・取っておいた影を描き直した・作り直している間に飛ばした、など)。
        /// </summary>
        private readonly bool[] ShadowTileSynced = new bool[MaxCascades];

        /// <summary>直前のフレームで、取っておいた影を 1 枚まるごと写した枚数と、範囲だけ写した長方形の数です。調査用です。</summary>
        public int LastStaticTileCopies { get; private set; }
        public int LastStaticRectCopies { get; private set; }

        private static DirtyRectList[] NewRectLists()
        {
            var lists = new DirtyRectList[MaxCascades];
            for (int i = 0; i < lists.Length; i++) lists[i] = new DirtyRectList();
            return lists;
        }

        private static FrameSignature[] NewSignatures()
        {
            var signatures = new FrameSignature[MaxCascades];
            // 他の列車 (数両で数百の面) が初めて来たフレームに配列を広げないよう、初めから少し大きく用意します (1 つ 9 KB ほど)。
            for (int i = 0; i < signatures.Length; i++) signatures[i] = new FrameSignature(1024, 128);
            return signatures;
        }

        /// <summary>この GPU で、影マップ (R32F) に小さいほうを残す合成ができないことが分かったかどうかです。</summary>
        private bool StaticCacheUnsupported;

        /// <summary>
        /// 他の列車を見分けられるかどうかです (Train.DrawCars への割り込みができたか)。
        /// 見分けられないと他の列車の影が止まって見えるので、取り置きを使いません。
        /// </summary>
        public bool CanSeparateDynamic { get; set; }

        private float StaticMargin(int cascade)
        {
            IReadOnlyList<float> margins = Settings.StaticCacheMargin;
            if (margins is null || margins.Count == 0) return 1.2f;
            return margins[Math.Min(cascade, margins.Count - 1)];
        }

        /// <summary>その形式の描画先へ、合成 (ブレンド) しながら描けるかどうかです。</summary>
        private bool SupportsBlendableFormat(Device device, Format format)
        {
            try
            {
                CreationParameters creation = device.CreationParameters;
                DisplayMode mode = device.GetDisplayMode(0);
                return device.Direct3D.CheckDeviceFormat(creation.AdapterOrdinal, creation.DeviceType, mode.Format,
                    Usage.RenderTarget | Usage.QueryPostPixelShaderBlending, ResourceType.Texture, format);
            }
            catch (SlimDXException)
            {
                return false;
            }
        }

        /// <summary>取り置き用の影マップを用意します。用意できなければ偽を返し、毎フレームすべてを描き直します。</summary>
        private bool EnsureStaticAtlas(Device device)
        {
            if (StaticCacheUnsupported) return false;
            if (StaticAtlas != null) return true;

            // 動く物を重ねるときに、深度バッファーを使わず「小さいほう (光源に近いほう) を残す」合成を使います。
            // 浮動小数点の描画先での合成に対応しない GPU では使えません。
            // 取っておいた影は StretchRect で写すので、テクスチャの面から写せることも要ります。
            bool blendable = (DeviceCaps.PrimitiveMiscCaps & PrimitiveMiscCaps.BlendOperation) != 0
                && (DeviceCaps.DeviceCaps2 & DeviceCaps2.CanStretchRectFromTextures) != 0;
            if (blendable)
            {
                try
                {
                    CreationParameters creation = device.CreationParameters;
                    DisplayMode mode = device.GetDisplayMode(0);
                    blendable = device.Direct3D.CheckDeviceFormat(creation.AdapterOrdinal, creation.DeviceType, mode.Format,
                        Usage.RenderTarget | Usage.QueryPostPixelShaderBlending, ResourceType.Texture, Format.R32F);
                }
                catch (SlimDXException)
                {
                    blendable = false;
                }
            }
            if (!blendable)
            {
                StaticCacheUnsupported = true;
                Log.Write("この GPU は影マップ (R32F) への合成か、テクスチャからの写し (StretchRect) に対応しないので、動かない物の影を使い回しません。");
                return false;
            }

            Texture atlas = null;
            try
            {
                atlas = new Texture(device, AtlasWidth, AtlasHeight, 1, Usage.RenderTarget, Format.R32F, Pool.Default);
                StaticSurface = atlas.GetSurfaceLevel(0);
                StaticAtlas = atlas;
            }
            catch (SlimDXException ex)
            {
                atlas?.Dispose();
                StaticSurface = null;
                StaticCacheUnsupported = true;
                Log.Write("取り置き用の影マップを作れないので、動かない物の影を使い回しません: " + ex.Message);
                return false;
            }
            Array.Clear(StaticValid, 0, StaticValid.Length);
            return true;
        }

        private int CascadeInterval(int cascade)
        {
            IReadOnlyList<int> intervals = Settings.CascadeUpdateInterval;
            if (intervals is null || intervals.Count == 0) return 1;
            return Math.Max(1, intervals[Math.Min(cascade, intervals.Count - 1)]);
        }
        private readonly float[] CascadeFar = new float[MaxCascades];
        private readonly float[] CascadeDepthBias = new float[MaxCascades];
        private readonly float[] CascadeNormalOffset = new float[MaxCascades];
        private readonly OverlayVertex[] QuadVertices = new OverlayVertex[4];
        private readonly Vector3[] TrainCorners = new Vector3[8];

        /// <summary>自車の箱の 8 つの角 (カメラ空間) です。取っておいた影へ描き足す範囲を求めるのに使います。</summary>
        private readonly NVector3[] TrainCornerPoints = new NVector3[8];
        private readonly Vector3[] TrainVertices = new Vector3[36];
        private static readonly int[] TrainFaces = { 0, 1, 2, 0, 2, 3, 5, 4, 7, 5, 7, 6, 4, 0, 3, 4, 3, 7, 1, 5, 6, 1, 6, 2, 3, 2, 6, 3, 6, 7, 4, 5, 1, 4, 1, 0 };

        private Device OwnerDevice;
        private Capabilities DeviceCaps;
        private DeviceSurfaces DeviceSurfaces;
        private SurfaceLease[] ExtraTargets = Array.Empty<SurfaceLease>();
        private ShaderSet Caster;
        private ShaderSet Receiver;
        private PixelShader Overlay;
        private int FrameCount;
        private int StatsLogCount;
        private Texture MaskTexture;
        private Surface MaskSurface;

        /// <summary>
        /// 影マスクが 1 を超える値 (明るくする倍率) を持てるかどうかです (16 ビット浮動小数点のとき)。
        /// 持てるときは、合成を 2 倍乗算にして、BVE が暗く描きすぎた面を明るくできます。
        /// </summary>
        private bool MaskCanBrighten;

        // アンビエントオクルージョン (AO) の面です。画面と同じ大きさです。
        // 奥行きの画像 (AoDepthTexture) は、AoPacked でなければ奥行きだけ (R32F)、AoPacked なら面の向きと奥行き (A32B32G32R32F) です。
        private Texture AoDepthTexture;
        private Surface AoDepthSurface;

        /// <summary>
        /// AO の面の向きの画像です (向き × 0.5 + 0.5、A2B10G10R10 か A8R8G8B8)。奥行きの画像と同じ大きさで、奥行きを描くときに 2 枚目の描画先にします。
        /// AoPacked のときは使わず null です。
        /// </summary>
        private Texture AoNormalTexture;
        private Surface AoNormalSurface;

        /// <summary>
        /// AO の奥行きと面の向きを、1 枚の 128 ビットの画像に書くかどうかです。描画先を 2 枚同時に使えない GPU (SimultaneousRTCount が 2 未満) のときだけ真です。
        /// AO のシェーダーをコンパイルするときに決めます。AO で何度も引くのは奥行きだけなので、ふだんは 4 バイトの画像に分けて、読む量を減らします。
        /// </summary>
        private bool AoPacked;

        /// <summary>AO の面の向きの画像の形式です。</summary>
        private Format AoNormalFormat = Format.A8R8G8B8;

        /// <summary>AO の奥行きの画像のための深度バッファです。画面より広い範囲を描くので、BVE のものは使えません。</summary>
        private Surface AoZSurface;
        private int AoDepthWidth;
        private int AoDepthHeight;
        private Texture AoTexture;
        private Surface AoSurface;
        private Texture AoBlurTexture;
        private Surface AoBlurSurface;
        private ShaderSet AoDepthShader;
        private PixelShader AoShader;
        private PixelShader AoBlurShader;
        private ShaderSet AoUnlitShader;

        /// <summary>このフレームで AO を求めたかどうかです。求めていなければ合成で掛けません。</summary>
        private bool HasAo;

        /// <summary>調査用に、AO の代わりに面の向きを色で書き出します。</summary>
        private bool AoDebugNormals;
        private Surface MultisampleMaskSurface;
        private int MaskWidth;
        private int MaskHeight;
        private MultisampleType MaskMultisample;
        private int MaskMultisampleQuality;
        private PixelShader Composite;
        private Texture ShadowAtlas;
        private Surface ShadowSurface;
        private Surface ShadowDepth;

        /// <summary>影マップと同じ配置で、ガラス越しに光が通る割合を持つ面です。白なら素通しです。</summary>
        private Texture GlassAtlas;
        private Surface GlassLightSurface;

        /// <summary>同じ配置で、いちばん光源側にあるガラスの深度を持つ面です。</summary>
        private Texture GlassDepthAtlas;
        private Surface GlassDepthSurface;
        private Surface GlassZ;

        /// <summary>ガラスの面の 1 カスケードぶんの解像度です。影マップの半分です。</summary>
        private int GlassResolution => Math.Max(1, Resolution / 2);

        /// <summary>前のフレームでガラスを書き込んだかどうかです。書いていなければ白のままなので消し直しません。</summary>
        private bool GlassDirty = true;

        /// <summary>
        /// ガラスの面に、いまのガラスを全部のカスケードで描いてあるかどうかです。ガラスが無くなって消したときや、面を作り直したときは偽です。
        /// 偽のあいだにガラスが現れたら、そのフレームで全部のカスケードのガラスを描きます (描き直す番のカスケードだけだと、奥のカスケードでは
        /// 取っておいた影マップを描き直すまでガラス越しの影が出ず、近づくと急に現れます)。
        /// </summary>
        private bool GlassShown;
        private ShaderSet GlassCaster;
        private StateBlock SavedState;

        /// <summary>
        /// 最初のフレームで作る重いシェーダーを、裏のスレッドで先にコンパイルし始めます。拡張機能を読み込んだときに呼びます。
        /// シナリオを読み込んでいる間に終わるので、最初のフレームと、ガラスやインスタンスを初めて使うフレームで、コンパイルを待ちません。
        /// AoDepth は、描画先を 2 枚同時に使える装置の物 (定義なし) だけです。古い装置の物 (AO_PACKED) は、使うときにコンパイルします。
        /// </summary>
        public static void PrepareShaders()
        {
            ShaderSet.PrepareInBackground(
                new ShaderSet.Request("ShadowCaster.hlsl", null, true),
                new ShaderSet.Request("GlassCaster.hlsl", null, true),
                new ShaderSet.Request("ShadowReceiver.hlsl", null, false),
                new ShaderSet.Request("AoDepth.hlsl", null, true));
        }

        public ShadowRenderer(ShadowSettings settings, DiagnosticsCapture capture)
        {
            Settings = settings;
            Capture = capture;
            Glare = new SunGlare(settings);
            Bloom = new Bloom(settings);
            Grade = new ColorGrade(settings);
            // 最初のフレームの値が書かれるまでは、路線の指定が無いときの値 (地上、駅の外) にしておきます。
            Core.Profile.ZoneState outside = Core.Profile.ZoneState.Outside(ColorTemperature.ToMired(settings.RouteTemperature), settings.RouteTint);
            Zone = outside;
            Frame = Core.Profile.TrainFrame.Compute(settings, in outside, 1f, 0f);
            PrepareReorigin();
            // 時間で進める物 (まぶしさのちらつき、運転台の明暗) は、今までどおり作ったときから測り始めます。
            FixedClockTicks = GlareLastTicks = CabShadeLastTicks = Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// 画面全体の絵作りに渡す、フレームごとの色温度・Tint・明るさ・彩度の倍率です (路線の指定の区間で変わる値)。
        /// null なら設定から求めます (路線の指定が無いときの今までの動きです)。
        /// </summary>
        public ColorGradeInputs? GradeInputs
        {
            get => Grade.Inputs;
            set => Grade.Inputs = value;
        }

        /// <summary>
        /// 自列車の距離程で重ねた区間の値です (仕様 6.5〜6.7)。路線の指定が無いときは区間の外の値です。フレームの描き始めに ShadowExtension が書きます。
        /// 描画で使う値は <see cref="Frame"/> にまとめてあります。これは調査の出力のために持ちます。
        /// </summary>
        public Core.Profile.ZoneState Zone { get; set; }

        /// <summary>
        /// 自列車の位置で画面全体に 1 つ決まる、フレームごとの値です (地下と駅の度合い、影・AO・まぶしさの濃さ、局所光、画面の色)。
        /// フレームの描き始めに ShadowExtension が書きます。書かれるまでは、路線の指定が無いときの値です。
        /// </summary>
        public Core.Profile.TrainFrame Frame { get; set; }

        /// <summary>
        /// 路線の光として読む光です。BveShadow がブロックごとに光を変えるので、自列車のブロックの「弱める前の光」(暗いトンネルの扱いで
        /// 暗くする前の光) を ShadowExtension が渡します (仕様 6.7 の 18)。null なら装置の光 (device.GetLight(0)) のままです。
        /// 夜の度合いはこの光で決めます。BVE が描いた明るさを求め直すのは、描いた物ごとに記録した光 (DrawRecord.LightAmbient・LightDiffuse) です。
        /// </summary>
        public Light? SceneLightOverride { get; set; }

        /// <summary>このフレームで自列車が 100 m を超えて動いたかどうかです (ジャンプ)。影マップを省く芯を出たときに、少しずつではなく一度に作り直します。</summary>
        public bool LocationJumped { get; set; }

        private readonly DiagnosticsCapture Capture;

        public int LastCasterDraws { get; private set; }

        /// <summary>高すぎるため影の元から除いたモデルの数です。</summary>
        public int LastSkippedHighCasters { get; private set; }
        public int LastReceiverDraws { get; private set; }

        /// <summary>重ね描きで面ごとに送る値 (c20〜c23) です。描画のたびに配列を作らないよう使い回します。</summary>
        private readonly float[] SubsetConstants = new float[16];

        /// <summary>重ね描きで、頭打ちする面だけ頂点シェーダーに送る値 (c9〜c10) です。</summary>
        private readonly float[] VertexLitConstants = new float[8];

        /// <summary>AO の奥行きで面ごとに送る値 (c0〜c1) です。</summary>
        private readonly float[] AoSubsetConstants = new float[8];

        /// <summary>直前のフレームでガラスを描いた回数です。</summary>
        public int LastGlassDraws { get; private set; }
        private int GlassDrawCount;

        /// <summary>AO の奥行きの頂点シェーダーに渡す、前方を指す Z の符号です。描画のたびに配列を作らないよう使い回します。</summary>
        private readonly float[] AoForward = new float[4];

        /// <summary>AO の奥行きの画像を描いた回数です。</summary>
        public int LastAoDraws { get; private set; }

        /// <summary>工程ごとの所要時間を測ります。MeasurePerformance が真のときだけ使います。</summary>
        public PerfTimer Perf { get; } = new PerfTimer();

        /// <summary>工程ごとの所要時間を測るかどうかです。</summary>
        public bool MeasurePerformance { get; set; }

        /// <summary>直前のフレームの所要時間を、集計に使えるかどうかです。調査データを保存したフレームは偽です。</summary>
        public bool LastFrameMeasured { get; private set; }

        private bool HasLoggedFirstFrame;

        /// <summary>前のフレームで使った、地面に固定した座標系での光の向きです。影マップの位置を安定させるために使い回します。</summary>
        private NVector3? LatchedTravel;

        /// <summary>BVE が今のフレームで付けた、路線の光の向き (デバイスの座標) です。BveShadow が向きを変える前の値です。</summary>
        public NVector3? RouteLightDirection { get; set; }

        /// <summary>
        /// 路線のもとの光の向き (デバイスの座標) です。時刻による変化や天候で向きを置き換える前の、BVE が付けたままの値です。
        /// 路線の光から北を推定する記録を待っているあいだだけ書かれます (それ以外は null)。
        /// </summary>
        public NVector3? RawRouteLightDirection { get; set; }

        /// <summary>RawRouteLightDirection を、地面に固定した座標系に直した向き (光の進む向き) です。その座標系が無いフレームは null です。</summary>
        public NVector3? RawRouteLightStable { get; private set; }

        /// <summary>調査データ (scene.txt) に添える「[太陽の向き]」を作る口です。</summary>
        public Func<string> SunReport { get; set; }

        /// <summary>
        /// このシナリオの、太陽の向きを決める場所の値 (真北の BVE の向き、緯度と経度、UTC との差) です。シナリオを読み込んだときに ShadowExtension が渡します。
        /// null のとき (BVE の外で動かすときなど) と SunNorthMode = legacy のときは、今までの式 (BveShadow.ini の値と、地面に固定した座標系の向き) で決めます。
        /// </summary>
        public Core.Sun.SunSite SunSite { get; set; }

        /// <summary>自列車の距離程 [m] です。場所の値を距離程に沿って読むのに使います。分からなければ NaN (路線の初めの値) です。</summary>
        public double SunLocation { get; set; } = double.NaN;

        /// <summary>このフレームで、太陽の向きと設定した光の向きを、路線の初めの直線から測ったかどうかです (偽なら今までの式です)。</summary>
        public bool SunInRouteFrame { get; private set; }

        // 距離程に沿って変わる真北の向きを、ゆっくり追わせた値と、追い始めたときの場所の値・座標系・距離程です。
        private double SunNorthFollowed = double.NaN;
        private Core.Sun.SunSite SunNorthFollowedSite;
        private int SunNorthFollowedEpoch;
        private double SunNorthFollowedLocation = double.NaN;

        /// <summary>
        /// 距離程 location での真北の向き [度] です。北が距離程で変わらない路線では、求めた値そのままです。
        /// 距離程で変わる路線 (Sun{} の Fit = Local) では、走るにつれて変わる分を、上限の速さ (SunYaw.NorthFollowRate) までで追います。
        /// 場所の値が替わったとき、座標系の向きを作り直したとき (ジャンプ)、距離程が 100 m を超えて跳んだときは、追わずにその場の値にします
        /// (そのフレームは、光の向きも影マップも作り直すフレームです)。メモリを確保しません。
        /// </summary>
        private double FollowSunNorth(Core.Sun.SunSite site, double location, int epoch)
        {
            double target = site.NorthAt(location);
            if (!site.NorthVaries)
            {
                SunNorthFollowed = double.NaN;
                SunNorthFollowedSite = null;
                return target;
            }

            bool snap = double.IsNaN(SunNorthFollowed) || !ReferenceEquals(site, SunNorthFollowedSite) || epoch != SunNorthFollowedEpoch
                || double.IsNaN(location) || double.IsNaN(SunNorthFollowedLocation) || Math.Abs(location - SunNorthFollowedLocation) > 100;
            SunNorthFollowedSite = site;
            SunNorthFollowedEpoch = epoch;
            SunNorthFollowedLocation = location;
            SunNorthFollowed = snap ? target : Core.Sun.SunYaw.Follow(SunNorthFollowed, target, Core.Sun.SunYaw.NorthFollowRate * FrameSeconds);
            return SunNorthFollowed;
        }

        /// <summary>直前のフレームで描画に使った真北の向き [度] です。距離程で変わる北を追っていなければ NaN です (調査の出力用)。</summary>
        public double SunNorthInUse => SunNorthFollowed;

        /// <summary>路線の光の指定 (Light.Direction の回転) です。変わったら、路線が光の向きを変えたとみなします。</summary>
        public Matrix? RouteLightTransform { get; set; }

        /// <summary>路線の光が、もとから地面に固定されているかどうか (IsFixedToGround) です。</summary>
        public bool RouteLightFixed { get; set; }

        /// <summary>地面に対して固定した光の、光源へ向かう向き (カメラ空間) です。次のフレームの BVE の光をこれにそろえます。</summary>
        public NVector3? PinnedTowardCamera { get; private set; }

        /// <summary>このフレームで、路線の光を地面に対して固定したかどうかです。</summary>
        private bool LightPinned;

        // 地面に対して固定した光の向き (地面に固定した座標系) と、固定したときの路線の指定・座標系・曇天の寄せ方です。
        private NVector3? PinnedStable;
        private Matrix PinnedTransform;
        private int PinnedEpoch;
        private float PinnedTilt;

        private static bool SameTransform(Matrix a, Matrix b)
        {
            const float e = 1e-5f;
            return Math.Abs(a.M11 - b.M11) < e && Math.Abs(a.M12 - b.M12) < e && Math.Abs(a.M13 - b.M13) < e
                && Math.Abs(a.M21 - b.M21) < e && Math.Abs(a.M22 - b.M22) < e && Math.Abs(a.M23 - b.M23) < e
                && Math.Abs(a.M31 - b.M31) < e && Math.Abs(a.M32 - b.M32) < e && Math.Abs(a.M33 - b.M33) < e;
        }

        /// <summary>調査の記録用に、BVE の光の向きを地面に固定した座標系と、いまのブロックの座標系で表したものです。</summary>
        private NVector3 TraceBveStable, TraceBveBlock;

        /// <summary>光の向きを合わせ直している最中かどうかです。</summary>
        private bool Realigning;

        /// <summary>光の向きをこれ以上ずれたら合わせ直します (3°)。</summary>
        private static readonly float LightHoldCos = (float)Math.Cos(3 * Math.PI / 180);

        /// <summary>合わせ直しは、ずれがこれより小さくなったら止めます (0.3°)。</summary>
        private static readonly float LightSettleCos = (float)Math.Cos(0.3 * Math.PI / 180);

        /// <summary>カスケード 1 枚の解像度です。GPU のテクスチャ上限に合わせて設定値より小さくなることがあります。</summary>
        private int Resolution;

        private int CascadeCount => Settings.CascadeDistances.Count;
        private int AtlasWidth => Resolution * CascadeCount;

        /// <summary>今ある影マップを作ったときのカスケードの数です。</summary>
        private int AtlasCascades;
        private int AtlasHeight => Resolution;

        /// <summary>
        /// 記録した描画ごとの、カメラ空間での包み球です。影マップの 4 枚のカスケード、ガラス、重ね描き、AO で
        /// 何度も使うので、フレームの初めに 1 回だけ求めます。
        /// </summary>
        private BoundingSphere[] DrawBounds = new BoundingSphere[0];

        /// <summary>3D の描画範囲の幅 [px] です。重ね描きで、画面で小さすぎる物を見分けるのに使います。</summary>
        private int ReceiverViewportWidth;

        /// <summary>このフレームのカメラの視野の判定です (ShadowMath.IntersectsView と同じ結果で、平方根をフレームの初めに 1 度だけ求めます)。</summary>
        private ViewCull SceneView;

        /// <summary>
        /// 記録のうち、動く物 (他の列車・信号) の番号です。取っておいた影に描き足すときは、これだけを見ます。
        /// 半透明パスの記録で 2 回目の面を持つ物 (ガラスなど) と、床下の疑似影の板を持つ物の番号も、同じくフレームの初めに 1 回だけ集めます。
        /// どれも記録の順 (小さい番号から) に並びます。配列は足りなくなったときだけ広げます。
        /// </summary>
        private int[] DynamicDraws = new int[64];
        private int DynamicDrawCount;
        private int[] LateDraws = new int[64];
        private int LateDrawCount;
        private int[] FakeShadowDraws = new int[16];
        private int FakeShadowDrawCount;

        /// <summary>
        /// 記録ごとの、影マップ・AO で何度も見る印 (RecordTransparent など) と、カメラ空間での高さを求める変換の 2 列目
        /// (ModelInfo.MinCameraHeight) です。DrawBounds と同じく、フレームの初めに 1 回だけ集めます。
        /// 記録そのもの (DrawRecord) を読まずに条件を見られるので、カスケードごとに何千件も見るときに速くなります。
        /// </summary>
        private byte[] RecordBits = new byte[0];

        /// <summary>
        /// このフレームの記録の入れ物 (FrameRecorder.RecordArray) です。先頭の draws.Count 件が記録で、draws[i] と同じ物です。
        /// 何千件も見る所 (ComputeDrawBounds、まとめて描く工程) は、1 件ずつ写さずにここから参照で読みます。
        /// </summary>
        private DrawRecord[] FrameRecords = new DrawRecord[0];
        private NVector4[] RecordHeights = new NVector4[0];

        private const byte RecordTransparent = 1;
        private const byte RecordSignalGlare = 2;
        private const byte RecordDynamic = 4;

        private void ComputeDrawBounds(IReadOnlyList<DrawRecord> draws)
        {
            if (DrawBounds.Length < draws.Count) DrawBounds = new BoundingSphere[Math.Max(draws.Count, DrawBounds.Length * 2)];
            if (RecordBits.Length < draws.Count)
            {
                RecordBits = new byte[DrawBounds.Length];
                RecordHeights = new NVector4[DrawBounds.Length];
            }
            DynamicDrawCount = 0;
            LateDrawCount = 0;
            FakeShadowDrawCount = 0;
            // 同じモデルの記録をまとめて描く工程のために、記録をモデルごとに並べ直します (ShadowRenderer.Instancing.cs)。
            BeginModelGroups(draws.Count);
            // 記録は 1 件ずつ写さずに、入れ物の配列から参照で読みます。
            DrawRecord[] records = FrameRecords;
            int count = draws.Count;
            for (int i = 0; i < count; i++) AddDrawInfo(i, in records[i]);
            FinishModelGroups(draws.Count);
            SortByGroup(LateDraws, LateDrawCount, ref LateGroupedDraws);
        }

        /// <summary>記録 i の包み球と印を求め、フレームごとの番号の並びに足します (ComputeDrawBounds から呼びます)。</summary>
        private void AddDrawInfo(int i, in DrawRecord draw)
        {
            ModelInfo model = draw.Model;
            DrawBounds[i] = model.LocalBounds.Transform(in draw.ModelToCamera);
            RecordHeights[i] = new NVector4(draw.ModelToCamera.M12, draw.ModelToCamera.M22, draw.ModelToCamera.M32, draw.ModelToCamera.M42);
            RecordBits[i] = (byte)((draw.TransparentPass ? RecordTransparent : 0) | (draw.IsSignalGlare ? RecordSignalGlare : 0) | (draw.IsDynamic ? RecordDynamic : 0));
            if (draw.IsDynamic) AddIndex(ref DynamicDraws, ref DynamicDrawCount, i);
            if (draw.TransparentPass && model.HasLateSubset) AddIndex(ref LateDraws, ref LateDrawCount, i);
            if (model.FakeShadows.Length > 0) AddIndex(ref FakeShadowDraws, ref FakeShadowDrawCount, i);
            if (!draw.TransparentPass && !draw.ZWrite) AddIndex(ref AoOrderedDraws, ref AoOrderedDrawCount, i);
            AddToModelGroup(i, model);
        }

        private static void AddIndex(ref int[] list, ref int count, int index)
        {
            if (count >= list.Length) Array.Resize(ref list, list.Length * 2);
            list[count++] = index;
        }

        public void Render(Device device, FrameRecorder frame)
        {
            LastFrameMeasured = false;
            long cpuStart = MeasurePerformance ? Stopwatch.GetTimestamp() : 0;
            IReadOnlyList<DrawRecord> draws = frame.Draws;
            if (draws.Count == 0) return;
            FrameRecords = frame.RecordArray;
            MeasureFrameSeconds();

            // 地面に固定した座標系を作り直したら、その座標系で描いて取っておいた影と、覚えている光の向きは別の場所のものです。
            if (frame.AnchorEpoch != SeenAnchorEpoch)
            {
                SeenAnchorEpoch = frame.AnchorEpoch;
                SeenOrigin = frame.AnchorOrigin;
                InvalidateCascadeCache();
                LatchedTravel = null;
                Realigning = false;
                // 上から見た地図も、前の座標系で描いたものなので描き直します。
                CoverValid = false;
            }
            else if (!SameOrigin(frame.AnchorOrigin, SeenOrigin))
            {
                // 原点だけを移したとき (数 km ごと) は、取っておいた影も光の向きも上から見た地図もそのまま使い、位置合わせだけを移した分ずらします。
                // 影が跳ばず、そのフレームで全部を描き直すこともありません。
                var shift = new NVector3((float)(frame.AnchorOrigin.X - SeenOrigin.X), (float)(frame.AnchorOrigin.Y - SeenOrigin.Y), (float)(frame.AnchorOrigin.Z - SeenOrigin.Z));
                SeenOrigin = frame.AnchorOrigin;
                CarryReorigin(shift);
            }
            // StableAnchor = false では、座標系の基準がブロックごとに付け替わります (原点の番号は変わらず、向きの番号だけが進みます)。
            // 上から見た地図は前の基準で描いたものになるので、そのときも描き直します。
            if (frame.AnchorOrientationEpoch != CoverOrientationEpoch)
            {
                CoverOrientationEpoch = frame.AnchorOrientationEpoch;
                CoverValid = false;
            }

            bool hasScene = TryReadScene(device, frame, out SceneState scene, out string reason);
            LogFirstFrame(frame, hasScene, scene, reason);
            if (!hasScene) return;
            // 夜の度合いは、局所光を描かないときも求めておきます (ChangeAlpha の NightAlpha が次のフレームで使います)。
            SceneNightFactor = NightFactor(scene);
            // 運転台の明暗 (CabShadow) の影の重みです。読み戻した運転台の日なたを、毎フレームならします。
            UpdateCabShade(scene);
            // 自列車の位置の背景が真っ黒で昼なら、地下とみなします (下の SunProbe に渡します)。
            UpdateBackgroundCue(device, scene);
            // 時刻による変化では、次のフレームの BVE の光をこの向き (季節と時刻から求めた太陽) にそろえます。
            SunTowardCamera = DayCycleActive || FlatRoute ? scene.TowardLight : (NVector3?)null;
            // 路線の光を地面に対して固定したときも、次のフレームの BVE の光をこの向きにそろえます。
            PinnedTowardCamera = LightPinned ? scene.TowardLight : (NVector3?)null;

            EnsureResources(device);
            Instances.BeginFrame(device);
            ComputeDrawBounds(draws);
            SceneView = new ViewCull(scene.Projection);
            ReceiverViewportWidth = device.Viewport.Width;
            if (PrewarmRequested) Prewarm(device);

            // 影マップを省く芯 (仕様 6.8) に入ったか、出たかを見ます。装置への書き込み (影マップの消去、SunProbe の初期化) は下の描画の中で行います。
            bool resuming = UpdateSunlessCore();
            bool core = InSunlessCore;

            // 遠いカスケードは間引いて描き直します。光の向きが変わったら、使い回しをやめます。
            CascadeFrame++;

            // 動かない物の影を取っておけるのは、地面に固定した座標系が取れていて、他の列車を見分けられるときだけです。
            bool anchored = scene.HasStableSpace && Settings.StableAnchor;
            bool useStatic = Settings.StaticShadowCache && CanSeparateDynamic && anchored && EnsureStaticAtlas(device);
            StaticSoftRebuildUsed = false;
            if (useStatic != StaticCacheActive)
            {
                // 切り替わったら、どちらの影マップも描き直します。
                InvalidateCascadeCache();
                StaticCacheActive = useStatic;
            }
            // 遅れて読み込まれたテクスチャがあれば、抜きの無い四角のまま取っておいた影を描き直します。ChangeAlpha で影を落とすかどうかが
            // 変わった面も同じです。描き直すのは、その物が範囲にかかるカスケードだけです。取り置きを使っていないときは、使い始めるときに全部描きます。
            int texturesResolved = ModelInfo.TexturesResolved;
            int alphaCrossings = MaterialOverrides.AlphaCrossings;
            if (StaticCacheActive)
            {
                MarkStaleCascades(draws, scene, texturesResolved != SeenTexturesResolved, alphaCrossings != SeenAlphaCrossings);
                ApplyStaleCascades();
            }
            SeenTexturesResolved = texturesResolved;
            SeenAlphaCrossings = alphaCrossings;
            Array.Clear(ProactiveCandidate, 0, ProactiveCandidate.Length);

            float forwardRatio = CascadeBands.MinForwardRatio(scene.Projection);
            for (int i = 0; i < CascadeCount; i++)
            {
                float far = Settings.CascadeDistances[i];

                // 奥のカスケードを手前へ少し伸ばし、境界で 2 枚を混ぜられるようにします。カスケードはカメラからのまっすぐな距離で選ぶので、
                // 画面の隅で混ぜ始める画素 (視線の向きにはもっと手前) も入るよう伸ばします (CascadeBands.SliceNear)。
                float near = CascadeBands.SliceNear(Settings.CascadeDistances, i, Settings.CascadeBlend, scene.Projection.Near, forwardRatio);
                BoundingSphere slice = ShadowMath.SliceBoundingSphere(scene.Projection, near, far);

                // いちばん手前のカスケードは、カメラより後ろまで広げます。
                // 走行中に足元の数 m へ影が落ちないのを防ぎます。
                if (i == 0 && Settings.NearExtension > 0)
                {
                    slice = ShadowMath.ExtendBackward(slice, scene.Projection, Settings.NearExtension);
                }

                // 芯では影マップを描きません。芯を出たあとは、近いカスケードから 1 フレームに 1 枚ずつ作り直します (仕様 6.8)。
                // 描かないカスケードも、受け手が影マップを引く位置合わせだけは求めておきます (芯では「全部が影」に消した影マップを引きます)。
                // 取っておいた影は捨てるので、作り直す番が来たカスケードは、使い回せる影マップが無いものとして描き直します。
                if (core || resuming && i > ResumeStage)
                {
                    Fits[i] = ShadowMath.FitCascade(slice, NVector3.Zero, scene.StableFromCamera, scene.LightRotation, Resolution, Settings.CasterBackDistance, FilterTexels, SeenOrigin);
                    CachedFitValid[i] = false;
                    StaticValid[i] = false;
                    RefreshCascade[i] = false;
                    CascadeRefreshState[i] = 0;
                    continue;
                }

                if (StaticCacheActive)
                {
                    FrameSlices[i] = slice;
                    FitStaticCascade(i, slice, scene);
                    continue;
                }

                int interval = CascadeInterval(i);
                bool staggered = interval > 1 && anchored;
                bool refresh = true;
                int state = 1;
                bool lightSame = NVector3.Dot(CachedTravel[i], scene.TravelStable) >= CascadeReuseCos;
                if (staggered && !CachedFitValid[i]) state = 4;
                else if (staggered && !lightSame) state = 2;
                if (staggered && CachedFitValid[i] && lightSame && (CascadeFrame + i) % interval != 0)
                {
                    // 前に描いた影マップが、いまのカメラから見てもまだこの距離帯を覆っていれば使い回します。
                    CascadeFit cached = CachedFits[i].Rebase(scene.StableFromCamera);
                    if (ShadowMath.CoversSphere(cached, slice, Resolution, FilterTexels + 1, Settings.CasterBackDistance))
                    {
                        Fits[i] = cached;
                        refresh = false;
                        state = 0;
                    }
                    else
                    {
                        state = 3;
                    }
                }
                CascadeRefreshState[i] = state;

                if (refresh)
                {
                    // 間引くカスケードは、次に描き直すまでカメラが動いても覆えるよう、範囲を少し広げて描きます。
                    // 遠いカスケードの半径は 100 m を超えるので、4% でも数 m の余白になります。
                    BoundingSphere fitSphere = staggered ? new BoundingSphere(slice.Center, slice.Radius * 1.04f) : slice;
                    Fits[i] = ShadowMath.FitCascade(fitSphere, NVector3.Zero, scene.StableFromCamera, scene.LightRotation, Resolution, Settings.CasterBackDistance, FilterTexels, SeenOrigin);
                    CachedFits[i] = Fits[i];
                    CachedFitValid[i] = staggered;
                    CachedTravel[i] = scene.TravelStable;
                }
                RefreshCascade[i] = refresh;
            }
            if (StaticCacheActive && !core && !resuming) RebuildAhead(scene);
            // 遠景の影マップの範囲と、描き直しを始めるかどうかを決めます (ShadowRenderer.Far.cs)。
            UpdateFar(device, scene, core, resuming, anchored);
            if (resuming)
            {
                // このフレームで作るカスケードから、受け手が影を引けるようにします。
                if (ResumeStage < CascadeCount) CascadeReady[ResumeStage] = true;
                ResumeStage++;
                if (ResumeStage >= CascadeCount)
                {
                    ResumeStage = -1;
                    for (int i = 0; i < CascadeReady.Length; i++) CascadeReady[i] = true;
                }
            }
            WriteTrace(scene);

            using (SurfaceLease targetLease = DeviceSurfaces.RenderTarget(0))
            using (SurfaceLease depthLease = DeviceSurfaces.DepthStencil())
            {
                Surface originalTarget = targetLease.Value;
                Surface originalDepth = depthLease.Value;
                Viewport originalViewport = device.Viewport;
                int capturedTargets = 0;
                ReadBveSampler(device);
                SavedState.Capture();
                bool measuring = MeasurePerformance;
                bool captured = false;
                if (measuring) Perf.BeginFrame(device, cpuStart);
                try
                {
                    for (int i = 0; i < ExtraTargets.Length; i++)
                    {
                        ExtraTargets[i] = DeviceSurfaces.RenderTarget(i + 1);
                        capturedTargets++;
                        if (ExtraTargets[i].Value != null) device.SetRenderTarget(i + 1, null);
                    }
                    // 芯に入ったフレームで、影マップを 1 回だけ「全部が影」に消します。古い影マップを読み残しても日なたが出ません。
                    // 芯を出たフレームでは、SunProbe をその場所の区間の値で初期化します (6 フレームに 1 回の読み戻しの遅れを埋めるため)。
                    if (AtlasClearPending) ClearAtlasToShadow(device);
                    if (ProbeSeedPending)
                    {
                        ProbeSeedPending = false;
                        Probe.Seed(device, originalTarget, originalViewport, ProbeSeedValue);
                    }

                    // 芯では、太陽の影マップ・ガラス越しの影・SunProbe を描きません (仕様 6.8)。
                    if (!core) RenderCasters(device, draws, scene);
                    if (measuring) Perf.Lap(PerfPhase.Casters);
                    if (!core) RenderGlass(device, draws);
                    if (measuring) Perf.Lap(PerfPhase.Glass);
                    SetTarget(device, originalTarget, originalDepth, originalViewport);

                    // 影マップができたところで、自列車から太陽が見えているかを調べます。
                    // トンネルの中など、もともと日が差さない場所で画面全体が暗くならないようにします。
                    // 上から見た覆いの地図 (8 フレームに 1 回) もここで描き、SunProbe に覆いを数えさせます。
                    // 芯を出て作り直している間は、まだ作っていないカスケードを引かないよう、初期化した値のまま待ちます。
                    if (!core && !resuming)
                    {
                        RenderCoverMap(device, draws, scene, originalTarget, originalDepth, originalViewport);
                        RenderSunProbe(device, scene, originalTarget, originalViewport, frame.TrackPoints);
                    }
                    if (JumpSettleFrames > 0) JumpSettleFrames--;
                    if (measuring) Perf.Lap(PerfPhase.Probe);

                    if (Capture.ShouldCapture())
                    {
                        // 画像の保存に何秒もかかるので、このフレームは集計に使いません。
                        captured = true;
                        RenderWithCapture(device, frame, scene, originalTarget, originalDepth, originalViewport);
                    }
                    else
                    {
                        RenderMask(device, draws, scene, Settings.DebugView, originalDepth, originalViewport, false);
                        if (measuring) Perf.Lap(PerfPhase.Mask);
                        RenderAmbientOcclusion(device, draws, scene, originalDepth, originalViewport);
                        if (measuring) Perf.Lap(PerfPhase.Ao);
                        SetTarget(device, originalTarget, null, originalViewport);
                        CompositeMask(device, originalViewport, Settings.DebugView >= 2);
                        RenderLocalLights(device, draws, scene, originalTarget, originalDepth, originalViewport);
                        RenderSky(device, scene, originalTarget, originalDepth, originalViewport);
                        SetTarget(device, originalTarget, null, originalViewport);
                        RenderGlare(device, scene, originalViewport);
                        if (measuring) Perf.Lap(PerfPhase.Post);
                    }
                    if (Settings.ShowShadowMap) RenderOverlay(device, originalViewport);
                    // 車両の指定を書く人のための、灯の位置の目印です (VehicleDebug。車両の仕様 12.2)。
                    if (Settings.VehicleDebug) RenderVehicleMarkers(device, scene, originalViewport);
                    LogStats(frame);
                    SaveSequenceFrame(device, originalTarget);
                    if (measuring)
                    {
                        Perf.EndFrame(captured);
                        LastFrameMeasured = !captured;
                    }
                }
                finally
                {
                    // ステートブロックはレンダーターゲットと深度面を保存しません。
                    // 先に元の面へ戻すと、サイズの違う影マップの深度面との組合せを避けられます。
                    try
                    {
                        SetTarget(device, originalTarget, originalDepth, originalViewport);
                        for (int i = 0; i < capturedTargets; i++) device.SetRenderTarget(i + 1, ExtraTargets[i].Value);
                    }
                    finally
                    {
                        try
                        {
                            SavedState.Apply();
                            device.Viewport = originalViewport;
                        }
                        finally
                        {
                            for (int i = 0; i < capturedTargets; i++)
                            {
                                ExtraTargets[i].Dispose();
                                ExtraTargets[i] = default;
                            }
                        }
                    }
                }
            }
        }

        private static void SetTarget(Device device, Surface target, Surface depth, Viewport viewport)
        {
            device.DepthStencilSurface = null;
            device.SetRenderTarget(0, target);
            device.DepthStencilSurface = depth;
            device.Viewport = viewport;
        }

        private bool TryReadScene(Device device, FrameRecorder frame, out SceneState scene, out string reason)
        {
            scene = default;
            reason = null;

            if (!device.IsLightEnabled(0))
            {
                reason = "ライト 0 が無効です。";
                return false;
            }
            Light light = device.GetLight(0);
            if (light.Type != LightType.Directional)
            {
                reason = $"ライト 0 が平行光源ではありません ({light.Type})。";
                return false;
            }

            NMatrix projectionMatrix = MatrixConvert.ToNumerics(device.GetTransform(TransformState.Projection));
            if (!CameraProjection.TryFrom(projectionMatrix, out CameraProjection projection))
            {
                reason = "透視投影の行列を読み取れません。";
                return false;
            }

            NMatrix view = MatrixConvert.ToNumerics(device.GetTransform(TransformState.View));
            // 路線の光を地面に対して固定しているときは、デバイスの光はもう固定した向きなので、BVE が付けた元の向きを使います。
            NVector3 routeDirection = RouteLightDirection ?? new NVector3(light.Direction.X, light.Direction.Y, light.Direction.Z);
            NVector3 travel = ShadowMath.TransformDirection(routeDirection, view);
            if (travel.LengthSquared() < 1e-8f)
            {
                reason = "光源の向きが 0 です。";
                return false;
            }
            travel = NVector3.Normalize(travel);

            // BVE が自分の陰影に使った光の向き (カメラ空間) です。下で太陽の向きを上書きしたり固定したりする前に取っておきます。
            NVector3 bveTravel = travel;

            // 地面に固定した座標系で影マップの位置をそろえると、走行中の影のちらつきが減ります。
            // 原点から遠い座標では float の精度が足りないため、その場合はカメラ空間のまま使います。
            // BVE の描画の基準はブロックごとに付け替わるので、付け替えを打ち消した座標系を使います。
            bool hasStableSpace = frame.StructureView.HasValue;
            NMatrix cameraFromStable = frame.StructureView.HasValue ? frame.AnchorToBase * frame.StructureView.Value * view : NMatrix.Identity;
            if (!NMatrix.Invert(cameraFromStable, out NMatrix stableFromCamera) || stableFromCamera.Translation.Length() > 10000)
            {
                stableFromCamera = NMatrix.Identity;
                cameraFromStable = NMatrix.Identity;
                hasStableSpace = false;
            }
            NVector3 travelStable = NVector3.Normalize(ShadowMath.TransformDirection(travel, stableFromCamera));

            // 路線のもとの光を、同じ変換で地面に固定した座標系に直します (北の推定の記録に使います。描画には使いません)。
            RawRouteLightStable = null;
            if (RawRouteLightDirection.HasValue && hasStableSpace)
            {
                NVector3 rawTravel = ShadowMath.TransformDirection(RawRouteLightDirection.Value, view);
                if (rawTravel.LengthSquared() >= 1e-8f)
                    RawRouteLightStable = NVector3.Normalize(ShadowMath.TransformDirection(NVector3.Normalize(rawTravel), stableFromCamera));
            }

            // 自車の箱は、いまのブロックの座標系 (線路の向きとレールの高さ) で組みます。
            NMatrix blockFromCamera = NMatrix.Identity;
            if (hasStableSpace && !NMatrix.Invert(frame.StructureView.Value * view, out blockFromCamera)) blockFromCamera = NMatrix.Identity;
            TraceBveStable = travelStable;
            TraceBveBlock = NVector3.Normalize(ShadowMath.TransformDirection(bveTravel, blockFromCamera));

            // 路線の Light 構文を無視して、設定した向きの太陽にします。
            // 季節を指定しているときは、シナリオの時刻から太陽の位置を計算します。
            // 運転しているあいだも時計は進むので、夕方に向かって影が伸びていきます。
            double pitchDegrees = Settings.LightPitch;
            double yawDegrees = Settings.LightYaw;
            // 直射光の無い路線 (FlatLightSun) では、路線の光に向きが無いので、設定した向き (LightPitch・LightYaw) の太陽にします。
            bool overrideLight = Settings.LightOverride || FlatRoute;

            // 北の向きは、路線の初めの直線の向き (BVE のマップの座標) から測ります。地面に固定した座標系は、走り始めやジャンプのたびに
            // そのときの線路の向きで作り直すので、それを基準にすると、同じ路線でも始める駅で太陽の向きが変わってしまいます。
            // 地面に固定した座標系が使えないフレームは、列車のいるブロックの座標で向きを決めます (太陽がカメラに付いて回らないようにします)。
            // 場所の値が無いとき、座標系の向きが分からないとき、SunNorthMode = legacy のときは、今までの式のままです。
            bool legacyMode = Settings.SunNorthMode == ShadowSettings.SunNorthLegacy;
            Core.Sun.SunSite site = legacyMode ? null : SunSite;
            bool blockFrame = !hasStableSpace && frame.StructureView.HasValue;
            double frameHeading = hasStableSpace ? frame.AnchorHeading : blockFrame ? frame.BaseHeading : double.NaN;
            bool routeFrame = Core.Sun.SunYaw.UsesRouteFrame(legacyMode, site, frameHeading);
            SunInRouteFrame = routeFrame;
            // 設定した向きの太陽 (LightOverride と、直射光の無い路線) も、同じ基準から測ります。
            yawDegrees = Core.Sun.SunYaw.OverrideYaw(routeFrame, yawDegrees, frameHeading);
            double driftNorth = double.NaN;

            if (!float.IsNaN(Settings.SunDeclination) && !double.IsNaN(SceneTimeHours))
            {
                double elevation, azimuth;
                if (site != null)
                {
                    // 場所 (緯度と経度) は、自列車の距離程での値です。時計 (標準時) を太陽の時刻に直し、南半球では季節をその場所の季節に直します。
                    double location = SunLocation;
                    double latitude = site.LatitudeAt(location);
                    double solarHours = site.SolarHoursAt(SceneTimeHours, location);
                    double declination = BveShadow.Core.Sun.SunSeasonMath.Declination(Settings.SunDeclination, latitude);
                    SunPath.Compute(solarHours, declination, latitude, out elevation, out azimuth);
                    double north = routeFrame ? FollowSunNorth(site, location, frame.AnchorOrientationEpoch) : 0;
                    yawDegrees = Core.Sun.SunYaw.SeasonYaw(routeFrame, site.Source, north, Settings.SunNorthTrim, azimuth, frameHeading, Settings.SunNorth);
                    // 距離程で変わる北を追った分は、取っておいた影マップの描き直しに数えません (NorthDriftFree)。
                    if (routeFrame && !blockFrame && site.NorthVaries) driftNorth = north;
                }
                else
                {
                    // 時計 (標準時) を太陽の時刻に直します。経度 1 度で 4 分ずれます。南半球では、季節をその場所の季節に直します
                    // (SunNorthMode = legacy では、今までどおり直しません)。
                    double solarHours = SunPath.SolarHours(SceneTimeHours, Settings.SunLongitude, Settings.TimeZoneMeridian);
                    double declination = BveShadow.Core.Sun.SunSeasonMath.Declination(Settings.SunDeclination, Settings.SunLatitude, legacyMode);
                    SunPath.Compute(solarHours, declination, Settings.SunLatitude,
                        out elevation, out azimuth);
                    yawDegrees = Settings.SunNorth + azimuth;
                }

                // 地平線すれすれでは影が際限なく伸びるので、少し上に留めます。
                pitchDegrees = Math.Max(elevation, 1.5);
                overrideLight = true;
                LastSunElevation = elevation;
                LastSunAzimuth = azimuth;
            }

            // 路線の光 (Light.Direction) は、BVE では線路の向きに合わせて回ります (IsFixedToGround でない光)。
            // そのままだとカーブで建物の影まで回ってしまうので、路線の指定が変わらないあいだは、地面に対して向きを固定します。
            // 指定が変わったとき (路線が光の向きを変えた所) と、地面の座標系を作り直したとき (ジャンプ) だけ合わせ直します。
            LightPinned = false;
            if (!overrideLight && hasStableSpace && !Settings.RouteLightFollowsTrack && !RouteLightFixed && RouteLightTransform.HasValue)
            {
                Matrix transform = RouteLightTransform.Value;
                bool same = PinnedStable.HasValue && PinnedEpoch == frame.AnchorOrientationEpoch
                    && PinnedTilt == Settings.WeatherLightTilt && SameTransform(PinnedTransform, transform);
                if (same)
                {
                    travelStable = PinnedStable.Value;
                    travel = NVector3.Normalize(ShadowMath.TransformDirection(travelStable, cameraFromStable));
                }
                else
                {
                    PinnedStable = travelStable;
                    PinnedTransform = transform;
                    PinnedEpoch = frame.AnchorOrientationEpoch;
                    PinnedTilt = Settings.WeatherLightTilt;
                }
                LightPinned = true;
            }

            if (overrideLight)
            {
                double pitch = pitchDegrees * Math.PI / 180;
                double yaw = yawDegrees * Math.PI / 180;
                var toLight = new NVector3(
                    (float)(Math.Cos(pitch) * Math.Sin(yaw)),
                    (float)Math.Sin(pitch),
                    (float)(Math.Cos(pitch) * Math.Cos(yaw)));
                // 曇りの日は、上書きした太陽も BVE の光と同じだけ真上へ寄せます。地平線の下の太陽は寄せません。
                toLight = ShadowMath.TiltTowardZenith(toLight, Settings.WeatherLightTilt, NVector3.UnitY, Settings.MinSunElevation);
                if (routeFrame && blockFrame)
                {
                    // 地面に固定した座標系が無いフレームです。向きは列車のいるブロックの座標で決めたので、そこからカメラの座標へ移します
                    // (このフレームは、影マップもカメラの座標で作ります)。
                    travel = NVector3.Normalize(ShadowMath.TransformDirection(-toLight, frame.StructureView.Value * view));
                    travelStable = travel;
                }
                else
                {
                    travelStable = NVector3.Normalize(-toLight);
                    travel = NVector3.Normalize(ShadowMath.TransformDirection(travelStable, cameraFromStable));
                }
            }

            // 光の向きが変わるたびに影マップを向け直すと、影の輪郭が揺れます。
            // BVE の光は線路の向きに合わせてブロックごとに回り、車体の動揺でもわずかに揺れるので、
            // ずれが小さいあいだは前の向きのまま固定し、大きくなったらゆっくり合わせ直します。
            // 合わせ始めたら、ほぼ一致するまで続けます。境目で行ったり来たりしないためです。
            // 季節と時刻から求めた太陽や、設定で上書きした太陽は、ゆっくりなめらかに動くので固定しません (固定すると 3° ずれるごとに影が 0.65 秒ほどで回ります)。
            // 影マップは、取っておいた影のずれが半テクセルを超えたときに描き直します (StaticLightTolerance)。
            // 合わせ直す速さは時間で決めるので、60 fps でも 90 fps でも同じ速さです。
            {
                float hold = Settings.StableAnchor ? LightHoldCos : 0.9998f;
                float settle = Settings.StableAnchor ? LightSettleCos : 0.9998f;
                float rate = LightFollow.Rate(Settings.StableAnchor ? 0.04f : 0.08f, FrameSeconds);
                travelStable = LightFollow.Step(LatchedTravel, travelStable, overrideLight, hold, settle, rate, ref Realigning);
            }
            LatchedTravel = travelStable;

            Color4 ambient = new Color4(device.GetRenderState(RenderState.Ambient));
            // 路線の光は、自列車のブロックの「弱める前の光」です (渡されていなければ装置の光)。装置の光は、自列車の位置で実際に当てた光です。
            Light routeLight = SceneLightOverride ?? light;
            bool fogEnabled = device.GetRenderState(RenderState.FogEnable) != 0
                && ((FogMode)device.GetRenderState(RenderState.FogTableMode) == FogMode.Linear || (FogMode)device.GetRenderState(RenderState.FogVertexMode) == FogMode.Linear);
            Capabilities caps = ReferenceEquals(device, OwnerDevice) && DeviceCaps != null ? DeviceCaps : device.Capabilities;

            scene = new SceneState
            {
                Projection = projection,
                ProjectionMatrix = projectionMatrix,
                StableFromCamera = stableFromCamera,
                LightRotation = ShadowMath.LightRotation(travelStable),
                TravelStable = travelStable,
                ViewMatrix = view,
                StructureView = frame.StructureView,
                RawLightDirection = new NVector3(light.Direction.X, light.Direction.Y, light.Direction.Z),
                ViewIsIdentity = view.IsIdentity,
                StableOffset = stableFromCamera.Translation,
                BlockFromCamera = blockFromCamera,
                HasStableSpace = hasStableSpace,
                DriftNorth = driftNorth,
                TowardLight = -travel,
                BveTowardLight = -bveTravel,
                LightAmbient = new NVector3(routeLight.Ambient.Red, routeLight.Ambient.Green, routeLight.Ambient.Blue),
                LightDiffuse = new NVector3(routeLight.Diffuse.Red, routeLight.Diffuse.Green, routeLight.Diffuse.Blue),
                AppliedAmbient = new NVector3(light.Ambient.Red, light.Ambient.Green, light.Ambient.Blue),
                AppliedDiffuse = new NVector3(light.Diffuse.Red, light.Diffuse.Green, light.Diffuse.Blue),
                GlobalAmbient = new NVector3(ambient.Red, ambient.Green, ambient.Blue),
                DepthMode = device.GetRenderState(RenderState.ZEnable),
                SupportsDepthBias = (caps.RasterCaps & RasterCaps.DepthBias) != 0,
                SupportsSlopeBias = (caps.RasterCaps & RasterCaps.SlopeScaleDepthBias) != 0,
                FogEnabled = fogEnabled,
                FogStart = IntBitsToFloat(device.GetRenderState(RenderState.FogStart)),
                FogEnd = IntBitsToFloat(device.GetRenderState(RenderState.FogEnd)),
            };
            return true;
        }

        /// <summary>
        /// 取っておいた影マップが、いまのカメラから見てもこの距離帯を覆っているかを調べ、覆っていなければ描き直す範囲を決めます。
        /// </summary>
        private void FitStaticCascade(int i, BoundingSphere slice, SceneState scene)
        {
            CachedFitValid[i] = false;
            StaticAge[i]++;
            NVector3 centerStable = TrackSlice(i, slice, scene);
            bool rebuild = true;
            int state;
            if (!StaticValid[i])
            {
                state = 4;
            }
            else
            {
                CascadeFit cached = StaticFits[i].Rebase(scene.StableFromCamera);
                // いまの距離帯を覆っていなければ、影が欠けるのですぐ描き直します。
                // ズームで距離帯が縮んだときも、粗いまま使わずに細かく描き直します。
                bool covers = ShadowMath.CoversSphere(cached, slice, Resolution, FilterTexels + 1, Settings.CasterBackDistance)
                    && slice.Radius * 1.15f >= StaticSliceRadius[i];
                if (!covers)
                {
                    state = 3;
                }
                else
                {
                    bool lightMoved = LightMovedBeyond(StaticTravel[i], NorthDriftFree(scene, StaticNorth[i]), StaticLightTolerance(i, scene));
                    bool old = StaticAge[i] > StaticMaxAge;
                    // 光の向きのずれと年齢による描き直しは、急ぎません。いちばん手前 (描く物が少ない) 以外は、
                    // 1 フレームに 1 枚までにして、カーブで光を合わせ直す間や停車中に重いフレームが重ならないようにします。
                    if ((lightMoved || old) && (i == 0 || !StaticSoftRebuildUsed))
                    {
                        state = lightMoved ? 2 : 1;
                        if (i > 0) StaticSoftRebuildUsed = true;
                    }
                    else
                    {
                        Fits[i] = cached;
                        rebuild = false;
                        state = 0;
                        // 遠いカスケードは、このまま進むと ProactiveFrames 以内に余白が尽きるなら、先に描き直す候補にします (RebuildAhead)。
                        if (i > 0 && !ShadowMath.CoversAhead(StaticFits[i], centerStable, SliceVelocity[i], ProactiveFrames, slice.Radius,
                            Resolution, FilterTexels + 1, Settings.CasterBackDistance))
                        {
                            ProactiveCandidate[i] = true;
                            ProactiveSlack[i] = ShadowMath.CoverSlack(StaticFits[i], centerStable, slice.Radius, Resolution, FilterTexels + 1, Settings.CasterBackDistance);
                        }
                    }
                }
            }

            if (rebuild) RebuildStaticCascade(i, slice, scene, state);
            CascadeRefreshState[i] = state;
            RefreshCascade[i] = rebuild;
        }

        /// <summary>
        /// 光の向きが tolerance [rad] より大きくずれたかどうかです。
        /// ごく小さな角度は cos では float の丸めに埋もれるので、向きの差の長さで比べます (|a - b| ≒ 角度)。
        /// </summary>
        private static bool LightMovedBeyond(NVector3 cached, NVector3 current, float tolerance)
            => NVector3.DistanceSquared(cached, current) > tolerance * tolerance;

        /// <summary>北の向きを追った分のうち、取っておいた影マップの描き直しに数えない量の上限 [度] です。</summary>
        private const double NorthDriftAllowance = 0.25;

        /// <summary>
        /// 取っておいた影マップと比べる光の向きです。距離程で変わる北 (Fit = Local) を追って回った分は、取っておいた影マップを描いたときの北
        /// cachedNorth まで戻して比べます。北の向きの変化だけで影マップを描き直さないためです (走っているあいだは、範囲が外れるときや
        /// 年齢 (StaticMaxAge) で描き直すので、そのときに今の北になります。北を追う速さは SunYaw.NorthFollowRate までなので、
        /// そのあいだのずれはわずかです)。戻す量が NorthDriftAllowance を超えたら戻さず、ふつうに比べます。メモリを確保しません。
        /// </summary>
        private static NVector3 NorthDriftFree(in SceneState scene, double cachedNorth)
        {
            NVector3 travel = scene.TravelStable;
            double drift = scene.DriftNorth - cachedNorth;
            if (!(Math.Abs(drift) > 0) || !(Math.Abs(drift) <= NorthDriftAllowance)) return travel;
            return Core.Sun.SunYaw.RotateYaw(travel, -drift);
        }

        /// <summary>
        /// 取っておいた影を使い続けてよい、光の向きのずれの上限 [rad] を返します。
        /// 太陽が時刻とともに動くときや、BVE の光がカーブで回るときに、描き直しで影が跳んで見えないよう、
        /// 影の先のずれがそのカスケードの半テクセルに収まるうちだけ使い回します。
        /// 高さ h の物の影の先は、光が dθ 回ると h × dθ / sin²(太陽の高さ) ほど動きます (太陽が低いほど大きく動きます)。
        /// 近いカスケードはテクセルが細かいので、光が動いている間はほぼ毎フレーム描き直します (描く物が少なく軽いです)。
        /// </summary>
        private float StaticLightTolerance(int cascade, SceneState scene)
        {
            const float CasterHeight = 15f;
            float sinElevation = Math.Max(0.1f, -scene.TravelStable.Y);
            float lengthScale = CasterHeight / (sinElevation * sinElevation);
            float texel = StaticFits[cascade].TexelSize(Resolution);
            // 0.5° より大きくは許しません (いままでの間引きと同じ上限です)。
            return Math.Min(0.5f * texel / lengthScale, 0.5f * (float)Math.PI / 180);
        }

        /// <summary>影マップに描く記録の選び方です。</summary>
        private enum CasterSet
        {
            All,

            /// <summary>動かない物だけです。取り置き用の影マップに描きます。</summary>
            Static,

            /// <summary>動く物 (他の列車・信号) だけです。取っておいた影に重ねます。</summary>
            Dynamic,
        }

        private void RenderCasters(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene)
        {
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

            int drawCount = 0;
            int skipped = 0;
            UpdateOwnTrainGeometry(scene);
            var full = new Viewport(0, 0, AtlasWidth, AtlasHeight, 0, 1);
            LastStaticTileCopies = 0;
            LastStaticRectCopies = 0;

            if (!StaticCacheActive)
            {
                // 取っておいた影を使わないあいだは、いつもの影マップに動かない物も描くので、次に使うときは 1 枚まるごと写します。
                Array.Clear(ShadowTileSynced, 0, ShadowTileSynced.Length);
                SetTarget(device, ShadowSurface, ShadowDepth, full);
                for (int cascade = 0; cascade < CascadeCount; cascade++)
                {
                    // 間引くフレームは、前の影マップをそのまま残します。
                    if (!RefreshCascade[cascade]) continue;

                    // 描き直すカスケードの範囲だけを消します (ビューポートの中だけが消えます)。
                    device.Viewport = new Viewport(cascade * Resolution, 0, Resolution, Resolution, 0, 1);
                    device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 1, 1, 1), 1, 0);
                    DrawCasterRecords(device, draws, Fits[cascade], CasterSet.All, ref drawCount, ref skipped);
                    RenderOwnTrain(device, Fits[cascade]);
                }
            }
            else
            {
                // 1. 取り置き用の影マップのうち、範囲を出たカスケードだけを、動かない物で描き直します。
                SetTarget(device, StaticSurface, ShadowDepth, full);
                for (int cascade = 0; cascade < CascadeCount; cascade++)
                {
                    if (!RefreshCascade[cascade]) continue;
                    device.Viewport = new Viewport(cascade * Resolution, 0, Resolution, Resolution, 0, 1);
                    device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 1, 1, 1), 1, 0);
                    DrawCasterRecords(device, draws, Fits[cascade], CasterSet.Static, ref drawCount, ref skipped);
                }

                // 2. 取っておいた影を写し、その上に動く物 (他の列車・信号・自分の列車) を描き足します。
                //    深度バッファーは使わず、小さいほう (光源に近いほう) の深度を残す合成で重ねます。
                //    影マップには光源からの深度そのものを書いているので、深度テストで隠したのと同じ結果になります。
                //    写すのは、前のフレームに動く物を描き足した範囲だけです。その外は、前に写した取っておいた影のままなので、
                //    1 枚まるごと写してから描き足したのと、画素まで同じ結果になります。
                SetTarget(device, ShadowSurface, null, full);
                device.SetRenderState(RenderState.ZEnable, 0);
                device.SetRenderState(RenderState.ZWriteEnable, false);
                device.SetRenderState(RenderState.AlphaBlendEnable, true);
                device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
                device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Minimum);
                device.SetRenderState(RenderState.SourceBlend, (int)Blend.One);
                device.SetRenderState(RenderState.DestinationBlend, (int)Blend.One);
                int dynamicCount = 0;
                for (int cascade = 0; cascade < CascadeCount; cascade++)
                {
                    // 芯を出て作り直している間、まだ作っていないカスケードは受け手が引かないので、写しも描き足しもしません。
                    // 写していないので、引けるようになったら 1 枚まるごと写します。
                    if (!CascadeReady[cascade])
                    {
                        ShadowTileSynced[cascade] = false;
                        continue;
                    }

                    DirtyRectList next = NextDynamicRects[cascade];
                    FrameSignature nextSignature = NextDynamicSignatures[cascade];
                    CollectDynamicCasters(draws, cascade, next, nextSignature);

                    DirtyRectList previous = DynamicRects[cascade];
                    bool wholeTile = !ShadowTileSynced[cascade] || RefreshCascade[cascade] || previous.Overflowed;
                    // 動く物も自車の箱も前のフレームとまったく同じなら、この 1 枚はもう出来上がっています (停車中など)。
                    if (!wholeTile && nextSignature.SameAs(DynamicSignatures[cascade])) continue;

                    if (wholeTile)
                    {
                        var tile = new System.Drawing.Rectangle(cascade * Resolution, 0, Resolution, Resolution);
                        device.StretchRectangle(StaticSurface, tile, ShadowSurface, tile, TextureFilter.None);
                        LastStaticTileCopies++;
                    }
                    else
                    {
                        for (int r = 0; r < previous.Count; r++)
                        {
                            PixelRect rect = previous[r];
                            var area = new System.Drawing.Rectangle(rect.Left, rect.Top, rect.Width, rect.Height);
                            device.StretchRectangle(StaticSurface, area, ShadowSurface, area, TextureFilter.None);
                        }
                        LastStaticRectCopies += previous.Count;
                    }
                    device.Viewport = new Viewport(cascade * Resolution, 0, Resolution, Resolution, 0, 1);
                    DrawCasterRecords(device, draws, Fits[cascade], CasterSet.Dynamic, ref dynamicCount, ref skipped);
                    RenderOwnTrain(device, Fits[cascade]);

                    // このフレームに描き足した範囲と並びを、次のフレームのために残します (配列は入れ替えて使い回します)。
                    NextDynamicRects[cascade] = previous;
                    DynamicRects[cascade] = next;
                    NextDynamicSignatures[cascade] = DynamicSignatures[cascade];
                    DynamicSignatures[cascade] = nextSignature;
                    ShadowTileSynced[cascade] = true;
                }
                drawCount += dynamicCount;
                LastDynamicCasterDraws = dynamicCount;
                device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
                device.SetRenderState(RenderState.AlphaBlendEnable, false);
            }

            // 遠景の影マップ (描き直しの続きと、新しいブロックの四角) です。時間は影マップの工程に数えます。
            RenderFar(device, draws, scene);
            drawCount += LastFarDraws;

            LastCasterDraws = drawCount;
            LastSkippedHighCasters = skipped / Math.Max(1, CascadeCount);
        }

        /// <summary>
        /// このフレームにカスケード cascade へ描き足す動く物 (他の列車・信号・自分の列車) の範囲と、描く物の並びを集めます。
        /// 描く物の選び方は DrawCasterRecords (CasterSet.Dynamic) と同じです (同じ PassesCasterRecord と PassesCasterSubset を使います)。
        /// 範囲は包み球を光源のクリップ空間へ移した四角を、ぼかしの半径 + 2 テクセル広げたもので、描いた画素はすべてこの中に入ります。
        /// </summary>
        private void CollectDynamicCasters(IReadOnlyList<DrawRecord> draws, int cascade, DirtyRectList rects, FrameSignature signature)
        {
            rects.Clear();
            signature.Clear();
            CascadeFit fit = Fits[cascade];
            var cull = new CascadeCull(in fit);
            int tileLeft = cascade * Resolution;
            int pad = FilterTexels + 2;
            float minRadius = fit.TexelSize(Resolution) * 0.75f;
            int skipped = 0;

            // 描く物の選び方を変える設定も並びに入れます。運転中に設定を変えたフレームで、前の絵を使い回さないためです。
            signature.Add(Settings.CastFromTranslucent ? 1 : 0);
            signature.Add(Settings.AlphaThreshold);
            signature.Add((int)Settings.CutoutShadow);
            signature.Add(Settings.CasterMaxHeight);
            signature.Add(Resolution);

            for (int k = 0; k < DynamicDrawCount; k++)
            {
                int drawIndex = DynamicDraws[k];
                DrawRecord draw = draws[drawIndex];
                if (!PassesCasterRecord(in draw, drawIndex, in cull, minRadius, float.PositiveInfinity, ref skipped, out bool aboveLimit)) continue;

                DirtyRects.SphereToClip(DrawBounds[drawIndex], fit.CameraToClip, out float minX, out float minY, out float maxX, out float maxY);
                rects.Add(DirtyRects.FromClip(minX, minY, maxX, maxY, tileLeft, 0, Resolution, pad));

                ModelInfo model = draw.Model;
                signature.AddReference(model);
                signature.Add(draw.ModelToCamera * fit.CameraToClip);
                foreach (SubsetInfo subset in model.Subsets)
                {
                    if (!PassesCasterSubset(subset, in draw, aboveLimit)) continue;
                    Texture texture = subset.UsableTexture;
                    signature.Add(subset.Index);
                    signature.AddReference(texture);
                    signature.Add(texture is null ? 0 : draw.AlphaRef);
                    signature.Add(subset.Alpha);
                }
            }

            if (HasOwnTrain && DirtyRects.PointsToClip(TrainCornerPoints, TrainCornerPoints.Length, fit.CameraToClip,
                out float trainMinX, out float trainMinY, out float trainMaxX, out float trainMaxY))
            {
                rects.Add(DirtyRects.FromClip(trainMinX, trainMinY, trainMaxX, trainMaxY, tileLeft, 0, Resolution, pad));
                signature.Add(1);
                signature.Add(fit.CameraToClip);
                for (int i = 0; i < TrainCornerPoints.Length; i++) signature.Add(TrainCornerPoints[i]);
            }
            else
            {
                signature.Add(0);
            }

            // 重なった範囲 (つながった客車など) をまとめて、写し戻しの回数を減らします。まとめても範囲は広がるだけです。
            rects.Coalesce();
        }

        /// <summary>1 枚のカスケードへ、記録した物の影を描きます。</summary>
        /// <param name="resolution">描く面の 1 枚の解像度 [px] です。0 ならカスケードの解像度です (上から見た地図では、その地図の解像度を渡します)。</param>
        /// <param name="maxRadius">これより大きい物 (包み球の半径 [m]) は描きません。上から見た地図で、空や雲の板を除くのに使います。</param>
        private void DrawCasterRecords(Device device, IReadOnlyList<DrawRecord> draws, CascadeFit fit, CasterSet set, ref int drawCount, ref int skipped,
            int resolution = 0, float maxRadius = float.PositiveInfinity)
        {
            if (resolution <= 0) resolution = Resolution;

            // 影マップの 1 テクセルより小さい物体は、描いても影の形になりません。
            // 遠いカスケードほど効き、描画の回数を大きく減らせます。
            float minRadius = fit.TexelSize(resolution) * 0.75f;
            device.SetVertexShaderConstant(4, HalfPixelFor(resolution));

            // 動かない物 (取っておかないときは全部) は、深度テストでいちばん光源側の面が残るので、描く順によりません。
            // 同じモデルをまとめてインスタンスで描き、まとめられないモデルの記録だけを、あとで 1 つずつ描きます。
            if (set != CasterSet.Dynamic && DrawCasterGroups(device, draws, fit, set, minRadius, maxRadius, ref drawCount, ref skipped))
            {
                // この記録は条件を通ったもの (高すぎて除く物は数え終えたもの) なので、もう一度見ても数は増えません。
                if (PerDrawCount > 0) DrawCasterList(device, draws, fit, set, PerDrawRecords, PerDrawCount, minRadius, maxRadius, ref drawCount, ref skipped);
                return;
            }

            // 動く物だけを描くときは、フレームの初めに集めた番号 (DynamicDraws) だけを見ます。並びは記録の順のままです。
            bool dynamicOnly = set == CasterSet.Dynamic;
            DrawCasterList(device, draws, fit, set, dynamicOnly ? DynamicDraws : null, dynamicOnly ? DynamicDrawCount : draws.Count, minRadius, maxRadius, ref drawCount, ref skipped);
        }

        /// <summary>
        /// 1 枚のカスケードへ、記録した物の影を 1 つずつ描きます。indices が null なら記録の 0 番から count 件、そうでなければ indices の先頭 count 件の記録です。
        /// </summary>
        private void DrawCasterList(Device device, IReadOnlyList<DrawRecord> draws, CascadeFit fit, CasterSet set, int[] indices, int count,
            float minRadius, float maxRadius, ref int drawCount, ref int skipped)
        {
            // 同じ設定を描画のたびに送り直さないよう、いまの状態を覚えておきます。
            // 自車の箱 (RenderOwnTrain) がカスケードの終わりに状態を変えるので、カスケードごとに忘れます。
            int currentVariant = -1;
            Texture currentTexture = null;
            bool textureSet = false;
            float currentAlphaRef = float.NaN;
            float currentAlpha = float.NaN;
            ModelInfo bound = null;
            var cull = new CascadeCull(in fit);

            for (int k = 0; k < count; k++)
            {
                int drawIndex = indices is null ? k : indices[k];
                DrawRecord draw = draws[drawIndex];
                if (set == CasterSet.Static && draw.IsDynamic) continue;
                if (!PassesCasterRecord(in draw, drawIndex, in cull, minRadius, maxRadius, ref skipped, out bool aboveLimit)) continue;

                ModelInfo model = draw.Model;
                if (model.Variant != currentVariant)
                {
                    Caster.Apply(device, model.Variant);
                    currentVariant = model.Variant;
                }
                device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * fit.CameraToClip));

                foreach (SubsetInfo subset in model.Subsets)
                {
                    if (!PassesCasterSubset(subset, in draw, aboveLimit)) continue;

                    Texture casterTexture = subset.UsableTexture;
                    if (!textureSet || !ReferenceEquals(casterTexture, currentTexture))
                    {
                        device.SetTexture(0, casterTexture);
                        currentTexture = casterTexture;
                        textureSet = true;
                    }
                    // BVE がアルファテストをしていたときだけ、同じ基準値で抜きます。
                    float alphaRef = casterTexture is null ? 0 : draw.AlphaRef;
                    if (alphaRef != currentAlphaRef || subset.Alpha != currentAlpha)
                    {
                        SetPixelConstant(device, 4, alphaRef, subset.Alpha, 0, 0);
                        currentAlphaRef = alphaRef;
                        currentAlpha = subset.Alpha;
                    }
                    model.Draw(device, subset, ref bound);
                    drawCount++;
                }
            }
        }

        /// <summary>
        /// 記録が、このカスケードの影マップに描く物かどうかです (面ごとの条件は <see cref="PassesCasterSubset"/>)。
        /// 高すぎて除いた物は skipped に数えます。aboveLimit は、高さの上限より上にある物 (面ごとに AlwaysCastShadow の面だけ描く) かどうかです。
        /// </summary>
        private bool PassesCasterRecord(in DrawRecord draw, int drawIndex, in CascadeCull cull, float minRadius, float maxRadius, ref int skipped, out bool aboveLimit)
        {
            aboveLimit = false;
            ModelInfo model = draw.Model;
            // 2 回目 (半透明パス) の記録は、同じモデルの 1 回目の記録と対になっています。
            // 影を落とす不透明な面は 1 回目の記録で描くので、2 回目でも描くと同じ影を二重に描くことになります。
            if (draw.TransparentPass) return false;
            if (model.MeshDisposed || !model.CanCast || draw.IsSignalGlare) return false;
            return PassesCasterBounds(drawIndex, model, in cull, minRadius, maxRadius, ref skipped, out aboveLimit);
        }

        /// <summary>
        /// <see cref="PassesCasterRecord"/> のうち、高さの上限と包み球の条件です。記録そのものは読まず、フレームの初めに集めた値
        /// (DrawBounds と RecordHeights) で見ます。半透明パス・光芒・モデルの条件は、呼ぶ側が先に見ておきます。
        /// </summary>
        private bool PassesCasterBounds(int drawIndex, ModelInfo model, in CascadeCull cull, float minRadius, float maxRadius, ref int skipped, out bool aboveLimit)
        {
            // 空や雲の板は、カメラのはるか上に広がっていて影マップを埋めつくすので除きます。
            // 面ごとに AlwaysCastShadow と指定した面だけは、下で描きます。
            aboveLimit = !model.ForceCast && Settings.CasterMaxHeight > 0 && model.MinCameraHeight(RecordHeights[drawIndex]) > Settings.CasterMaxHeight;
            if (aboveLimit && !model.AnySubsetForceCast)
            {
                skipped++;
                return false;
            }

            BoundingSphere bounds = DrawBounds[drawIndex];
            if (bounds.Radius < minRadius || bounds.Radius > maxRadius) return false;
            return cull.Intersects(in bounds);
        }

        /// <summary>記録の面が影を落とすかどうかです。</summary>
        private bool PassesCasterSubset(SubsetInfo subset, in DrawRecord draw, bool aboveLimit)
        {
            // 2 回目に描かれる面 (ガラスなど) は、影を落としません。
            if (subset.IsLate || subset.IsHidden) return false;

            // 影を落とさない指定の面と、光芒の板 (光は物ではないので影を落としません) は除きます。
            if (!subset.CanCast || subset.IsGlowSprite && !subset.ForceCast) return false;
            if (aboveLimit && !subset.ForceCast) return false;

            // ほぼ透明な面は影を落としません。ガラス屋根のように少し透ける面は落とします。
            if (subset.Alpha < (Settings.CastFromTranslucent ? 0.05f : Settings.AlphaThreshold)) return false;
            if (!draw.Model.ForceCast && !subset.ForceCast && IsCutoutDraw(subset, draw) && (Settings.CutoutShadow == CutoutShadowMode.None || Settings.CutoutShadow == CutoutShadowMode.ReceiveOnly)) return false;
            return true;
        }

        /// <summary>直前のフレームで、取っておいた影に重ねた動く物の描画回数です。</summary>
        public int LastDynamicCasterDraws { get; private set; }

        /// <summary>
        /// 調査用に、影マップの位置合わせに関わる値を 1 フレーム 1 行で書き出します。
        /// 走行中に影が跳ぶとき、地面に固定したはずの座標系や光の向きが飛んでいないかを見ます。
        /// </summary>
        private void WriteTrace(SceneState scene)
        {
            if (TracePath is null || TracedFrames >= Settings.TraceFrames) return;
            try
            {
                if (TraceWriter is null)
                {
                    TraceWriter = new System.IO.StreamWriter(TracePath, false, System.Text.Encoding.UTF8);
                    TraceWriter.WriteLine("frame,ms,location,stable_cam_x,stable_cam_y,stable_cam_z,light_x,light_y,light_z,c0_cam_clip_x,c0_cam_clip_y,c0_half,c3_cam_clip_x,c3_cam_clip_y,has_stable,bve_stable_x,bve_stable_y,bve_stable_z,bve_block_x,bve_block_y,bve_block_z");
                }
                NMatrix camera = scene.StableFromCamera;
                NVector3 c0 = NVector3.Transform(NVector3.Zero, Fits[0].CameraToClip);
                NVector3 c3 = NVector3.Transform(NVector3.Zero, Fits[CascadeCount - 1].CameraToClip);
                string F(double v) => v.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
                TraceWriter.WriteLine(string.Join(",", TracedFrames, F(TraceClock.Elapsed.TotalMilliseconds), F(TraceLocation),
                    F(camera.M41), F(camera.M42), F(camera.M43),
                    F(LatchedTravel?.X ?? 0), F(LatchedTravel?.Y ?? 0), F(LatchedTravel?.Z ?? 0),
                    F(c0.X), F(c0.Y), F(Fits[0].HalfExtent), F(c3.X), F(c3.Y), scene.HasStableSpace ? 1 : 0,
                    F(TraceBveStable.X), F(TraceBveStable.Y), F(TraceBveStable.Z), F(TraceBveBlock.X), F(TraceBveBlock.Y), F(TraceBveBlock.Z)));
                TracedFrames++;
                if (TracedFrames >= Settings.TraceFrames)
                {
                    TraceWriter.Dispose();
                    TraceWriter = null;
                }
            }
            catch (Exception)
            {
                TracePath = null;
            }
        }

        /// <summary>
        /// ガラスのような半透明の面について、光を通す割合と、いちばん光源側にあるガラスの深度を
        /// 影マップと同じ配置で書き込みます。受け手は、自分がそのガラスより奥にあるときだけ光を弱めます。
        /// ガラス越しの光はぼんやりしていてよいので、影マップの半分の解像度で持ちます。
        /// </summary>
        private void RenderGlass(Device device, IReadOnlyList<DrawRecord> draws)
        {
            LastGlassDraws = 0;
            if (GlassAtlas is null) return;

            bool any = false;
            if (Settings.GlassShadow > 0)
            {
                // 半透明パスの記録で 2 回目の面を持つ物は、フレームの初めに集めてあります (LateDraws)。
                for (int k = 0; k < LateDrawCount && !any; k++)
                {
                    DrawRecord draw = draws[LateDraws[k]];
                    if (draw.Model.CanCast && !draw.IsSignalGlare) any = true;
                }
            }
            if (!any && !GlassDirty) return;

            var full = new Viewport(0, 0, GlassResolution * CascadeCount, GlassResolution, 0, 1);
            if (!any)
            {
                // ガラスが無くなったら、一度だけ全体を消しておきます。
                SetTarget(device, GlassLightSurface, GlassZ, full);
                device.Clear(ClearFlags.Target, new Color4(1, 1, 1, 1), 1, 0);
                SetTarget(device, GlassDepthSurface, GlassZ, full);
                device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 1, 1, 1), 1, 0);
                GlassDirty = false;
                GlassShown = false;
                return;
            }
            GlassDirty = true;
            bool allCascades = !GlassShown;
            GlassShown = true;

            // 影マップと同じく、描き直すカスケードの範囲だけを消します。間引くカスケードは、前に描いたガラスをそのまま使います。
            // ガラスが現れたフレームだけは、全部のカスケードで描きます。
            for (int cascade = 0; cascade < CascadeCount; cascade++)
            {
                if (!RefreshCascade[cascade] && !allCascades) continue;
                var tile = new Viewport(cascade * GlassResolution, 0, GlassResolution, GlassResolution, 0, 1);
                SetTarget(device, GlassLightSurface, GlassZ, tile);
                device.Clear(ClearFlags.Target, new Color4(1, 1, 1, 1), 1, 0);
                SetTarget(device, GlassDepthSurface, GlassZ, tile);
                device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 1, 1, 1), 1, 0);
            }
            SetTarget(device, GlassDepthSurface, GlassZ, full);

            SetCommonStates(device, 1);
            device.SetRenderState(RenderState.CullMode, (int)Cull.None);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)ColorWriteEnable.Red);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            SetModelTextureSampler(device);
            float[] halfPixel = GlassHalfPixel;
            halfPixel[0] = 1f / GlassResolution;

            // 1 回目: いちばん光源側にあるガラスの深度です。
            GlassDrawCount = 0;
            device.SetRenderState(RenderState.ZWriteEnable, true);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            DrawGlass(device, draws, halfPixel, depthPass: true, allCascades);

            // 2 回目: 光を通す割合です。重なったガラスは掛け算になります。
            SetTarget(device, GlassLightSurface, GlassZ, full);
            device.SetRenderState(RenderState.ZEnable, false);
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.AlphaBlendEnable, true);
            device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
            device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
            device.SetRenderState(RenderState.SourceBlend, (int)Blend.Zero);
            device.SetRenderState(RenderState.DestinationBlend, (int)Blend.SourceColor);
            DrawGlass(device, draws, halfPixel, depthPass: false, allCascades);
            LastGlassDraws = GlassDrawCount;
        }

        /// <summary>ガラスの面に描くときの半画素の補正です (x = 1 / ガラスの解像度)。描くたびに配列を作らないよう使い回します。</summary>
        private readonly float[] GlassHalfPixel = new float[4];

        private void DrawGlass(Device device, IReadOnlyList<DrawRecord> draws, float[] halfPixel, bool depthPass, bool allCascades)
        {
            for (int cascade = 0; cascade < CascadeCount; cascade++)
            {
                if (!RefreshCascade[cascade] && !allCascades) continue;
                device.Viewport = new Viewport(cascade * GlassResolution, 0, GlassResolution, GlassResolution, 0, 1);
                CascadeFit fit = Fits[cascade];
                // 影マップと同じく、1 テクセルより小さいガラスは描いても形になりません。
                float minRadius = fit.TexelSize(GlassResolution) * 0.75f;
                device.SetVertexShaderConstant(4, halfPixel);

                // 2 回目の描画の記録だけを使います。1 回目でも描くと、同じガラスが 2 度掛かります (LateDraws は 2 回目の記録だけです)。
                // 深度はいちばん光源側が残り、光を通す割合は掛け算で重なるので、同じモデルをまとめて描いても結果は同じです (8 ビットの丸めの差を除きます)。
                // まとめられないモデルの記録だけを、あとで 1 つずつ描きます。
                if (DrawGlassGroups(device, draws, fit, minRadius, depthPass))
                {
                    if (PerDrawCount > 0) DrawGlassList(device, draws, fit, minRadius, depthPass, PerDrawRecords, PerDrawCount);
                }
                else
                {
                    DrawGlassList(device, draws, fit, minRadius, depthPass, LateDraws, LateDrawCount);
                }
            }
        }

        /// <summary>ガラスの記録 indices の先頭 count 件を、1 枚のカスケードへ 1 つずつ描きます。</summary>
        private void DrawGlassList(Device device, IReadOnlyList<DrawRecord> draws, CascadeFit fit, float minRadius, bool depthPass, int[] indices, int count)
        {
            ModelInfo bound = null;
            int currentVariant = -1;
            for (int k = 0; k < count; k++)
            {
                int drawIndex = indices[k];
                DrawRecord draw = draws[drawIndex];
                if (!PassesGlassRecord(in draw, drawIndex, fit, minRadius)) continue;

                ModelInfo model = draw.Model;
                if (model.Variant != currentVariant)
                {
                    (depthPass ? Caster : GlassCaster).Apply(device, model.Variant);
                    currentVariant = model.Variant;
                }
                device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * fit.CameraToClip));

                foreach (SubsetInfo subset in model.Subsets)
                {
                    if (!PassesGlassSubset(subset)) continue;

                    Texture texture = subset.UsableTexture;
                    device.SetTexture(0, texture);
                    if (depthPass) SetPixelConstant(device, 4, 0, subset.Alpha, 0, 0);
                    else SetPixelConstant(device, 4, Settings.GlassShadow, subset.Alpha, texture is null ? 0 : 1, 0);
                    model.Draw(device, subset, ref bound);
                    GlassDrawCount++;
                }
            }
        }

        /// <summary>ガラス (2 回目の記録) を、このカスケードに描くかどうかです。</summary>
        private bool PassesGlassRecord(in DrawRecord draw, int drawIndex, CascadeFit fit, float minRadius)
        {
            ModelInfo model = draw.Model;
            if (!model.CanCast || model.MeshDisposed || draw.IsSignalGlare) return false;
            // 動かない物の影を取っておくときは、ガラスも範囲を出たときにだけ描き直します。
            // 他の列車の窓は位置が変わり続けるので描きません (窓越しの光は、窓が無いものとして通ります)。
            if (StaticCacheActive && draw.IsDynamic) return false;

            BoundingSphere bounds = DrawBounds[drawIndex];
            if (bounds.Radius < minRadius) return false;
            return ShadowMath.IntersectsCascade(bounds, fit);
        }

        /// <summary>ガラスの面が、日光を弱めるかどうかです。</summary>
        private static bool PassesGlassSubset(SubsetInfo subset)
        {
            if (!subset.IsLate || subset.IsHidden) return false;
            // 影を落とさない指定の面と、光芒の板 (半透明の光る板) は、ガラスとして日光を弱めません。
            return subset.CanCast && !(subset.IsGlowSprite && !subset.ForceCast);
        }

        /// <summary>
        /// 自分の列車を箱として影マップに描きます。BVE は自車を描かないため、そのままでは足元に影が出ません。
        /// 箱はカメラ空間で作ります。運転台から見た車体のおおよその位置です。
        /// </summary>
        private void UpdateOwnTrainGeometry(SceneState scene)
        {
            HasOwnTrain = false;
            if (!Settings.OwnTrainShadow || Settings.OwnTrainLength <= 0) return;

            // 地面に固定した座標系が取れないフレームでは、箱を正しい高さに置けません。
            // 見当違いの場所に影を出すより、その間は描かないほうが目立ちません。
            if (!scene.HasStableSpace) return;

            // 線路に沿った軸 (車両の灯火と同じ VehicleSpace) で組みます。カメラ空間の軸をそのまま使うと、車窓を見ようと
            // 視点を振ったときに箱まで一緒に回り、自車の影が線路から外れてしまいます。
            // 前の端と車体の中心線は車両の原点 (車両の指定が無ければ ini の OwnTrainNose とカメラの中心)、幅と高さは Car (無ければ ini)、長さは ini の OwnTrainLength です。
            Core.Vehicles.VehicleOrigin origin = CurrentTrainOrigin;
            var space = Core.Vehicles.VehicleSpace.Create(true, scene.BlockFromCamera, scene.Projection.Forward, in origin);
            float x1 = origin.BoxWidth * 0.5f;
            float x0 = -x1;
            float y0 = 0.45f;
            float y1 = origin.BoxHeight;
            float z1 = 0f;
            float z0 = -origin.BoxLength;

            TrainCorners[0] = Corner(in space, x0, y0, z0);
            TrainCorners[1] = Corner(in space, x1, y0, z0);
            TrainCorners[2] = Corner(in space, x1, y1, z0);
            TrainCorners[3] = Corner(in space, x0, y1, z0);
            TrainCorners[4] = Corner(in space, x0, y0, z1);
            TrainCorners[5] = Corner(in space, x1, y0, z1);
            TrainCorners[6] = Corner(in space, x1, y1, z1);
            TrainCorners[7] = Corner(in space, x0, y1, z1);
            for (int i = 0; i < TrainFaces.Length; i++) TrainVertices[i] = TrainCorners[TrainFaces[i]];
            for (int i = 0; i < TrainCorners.Length; i++) TrainCornerPoints[i] = new NVector3(TrainCorners[i].X, TrainCorners[i].Y, TrainCorners[i].Z);

            HasOwnTrain = true;
        }

        /// <summary>線路に沿った軸で測った位置 (x は中心線から、y はレール面から、z は前の端の面から) を、カメラ空間の点に直します。</summary>
        private static Vector3 Corner(in Core.Vehicles.VehicleSpace space, float x, float y, float z)
        {
            NVector3 p = space.BoxCorner(x, y, z);
            return new Vector3(p.X, p.Y, p.Z);
        }

        /// <summary>このフレームで自車の箱を描けるかどうかです。</summary>
        private bool HasOwnTrain;

        /// <summary>影マップに描くときの半画素の補正です。x = 1 / 解像度。描画のたびに配列を作らないよう使い回します。</summary>
        private float[] HalfPixel => HalfPixelFor(Resolution);

        /// <summary>解像度 resolution の面に描くときの半画素の補正です。</summary>
        private float[] HalfPixelFor(int resolution)
        {
            HalfPixelConstant[0] = 1f / Math.Max(1, resolution);
            return HalfPixelConstant;
        }

        private readonly float[] HalfPixelConstant = new float[4];

        private void RenderOwnTrain(Device device, CascadeFit fit)
        {
            if (!HasOwnTrain) return;

            Caster.Apply(device, 0);
            device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(fit.CameraToClip));
            device.SetVertexShaderConstant(4, HalfPixel);
            SetPixelConstant(device, 4, 0, 1, 0, 0);
            device.SetTexture(0, null);
            device.VertexFormat = VertexFormat.Position;
            device.DrawUserPrimitives(PrimitiveType.TriangleList, TrainVertices.Length / 3, TrainVertices);
        }

        private void RenderReceivers(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene, int debugView, bool ignoreDepth = false)
        {
            // BVE が W バッファーを使っている場合、Z バッファーに切り替えると深度が一致せず、影がまったく出ません。
            SetCommonStates(device, ignoreDepth ? 0 : (scene.DepthMode == 2 ? 2 : 1));
            device.SetRenderState(RenderState.ZWriteEnable, false);
            // その画素を面がどれだけ覆っているかで、元のマスクに混ぜます。
            // まったく覆っていなければ元のまま、覆いきっていれば置き換えです。
            // 掛け算ではないので同じ面を何度描いても暗さは増えず、抜けた部分は背景の影が残ります。
            // 置き換えだけにすると、縁の半端な画素が背景の影を「日なた」で塗りつぶすので、
            // 柵や標識のまわりが 1 画素ぶん明るく浮きます。
            device.SetRenderState(RenderState.AlphaBlendEnable, true);
            device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
            device.SetRenderState(RenderState.SourceBlend, (int)Blend.SourceAlpha);
            device.SetRenderState(RenderState.DestinationBlend, (int)Blend.InverseSourceAlpha);
            device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue));
            // 深度を手前へ寄せる量は、Z バッファーでは頂点シェーダーが距離に応じて決めます (c11)。
            // W バッファーでは深度が距離に比例するので、今までどおり描画の設定の DepthBias で寄せます。
            bool wBuffer = scene.DepthMode == 2;
            device.SetRenderState(RenderState.DepthBias, wBuffer ? Settings.ReceiverDepthBias : 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, Settings.ReceiverSlopeBias);
            SetModelTextureSampler(device);
            SetSampler(device, 1, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(1, ShadowAtlas);
            SetSampler(device, 2, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(2, Probe.Texture ?? ShadowAtlas);
            SetSampler(device, 3, TextureFilter.Linear, TextureAddress.Clamp);
            device.SetTexture(3, GlassAtlas);
            SetSampler(device, 4, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(4, GlassDepthAtlas);
            // 遠景の影マップです。端からはみ出したタップは Clamp で端のテクセルを引きます (シェーダーは位置を抑えません)。
            SetSampler(device, 5, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(5, FarSampling ? FarStaticTexture : null);

            UploadReceiverFrameConstants(device, scene, debugView);
            float[] receiverBias = ReceiverBiasConstant;
            receiverBias[0] = wBuffer ? 0f : Math.Abs(Settings.ReceiverDepthBias);
            receiverBias[1] = 0.02f;
            receiverBias[2] = 0.001f;
            receiverBias[3] = scene.Projection.Near;
            device.SetVertexShaderConstant(11, receiverBias);

            // BVE のライトが光源へ向かう方向 (カメラ空間) です。固定機能ライティングと同じくビュー変換を掛けた値で、
            // 太陽の向きを上書きしていても BVE が実際に使った向きです。
            // 受け側の頂点シェーダーが、BVE が自分で付けた陰影 (直射光の割合) を頂点ごとに求め直すのに使います。
            NVector3 towardBveLight = scene.BveTowardLight;
            float[] bveLight = BveLightConstant;
            bveLight[0] = towardBveLight.X;
            bveLight[1] = towardBveLight.Y;
            bveLight[2] = towardBveLight.Z;
            bveLight[3] = 0f;
            device.SetVertexShaderConstant(8, bveLight);

            float lastNear = Settings.CascadeDistances[CascadeCount - 1];
            // 遠景の影マップを引くときは、描画距離 (Dfar) まで影を重ねます。半透明パスの記録 (ガラスなど) も同じ距離までです
            // (枠だけ暗くなってガラスが明るく残り、最後のカスケードをまたいだときにガラスにだけ急に影が付かないように)。
            // 遠景の影マップが描き上がるまでの間と地下の芯では、影は最後のカスケードの手前で消えるので、そこまでしか描きません。
            float maxDistance = FarSampling ? FarDistance : lastNear;
            var state = new ReceiverDrawState
            {
                Cull = (Cull)(-1),
                Variant = -1,
                VertexBase = new NVector3(float.NaN),
                VertexDirect = new NVector3(float.NaN),
                SizeWeight = float.NaN,
            };

            // 半径 r [m] の物が距離 d [m] で何画素になるかは r × pixelScale / d です (pixelScale は画面の幅の半分 × 投影の倍率)。
            // 省いた物は影の中でも日なたの明るさのまま映るので、近くでは省きません (2 枚目のカスケードより遠くだけ)。
            float minPixels = Settings.ReceiverMinPixels;
            float pixelScale = scene.Projection.XScale * Math.Max(1, ReceiverViewportWidth) * 0.5f;
            float minPixelsFrom = Settings.CascadeDistances[Math.Min(1, CascadeCount - 1)];

            // ReceiverBatchDistance より遠い不透明な物は、あとで同じモデルをまとめて描きます (ShadowRenderer.Instancing.cs)。
            // そのときは、半透明パスの記録をまとめた物のあとに描きます。off なら、今までどおりすべてを BVE の順に 1 つずつ描きます。
            float batchFrom = Settings.ReceiverBatchDistance;
            bool batching = !float.IsInfinity(batchFrom) && !ignoreDepth && BeginInstancing(device, Receiver);
            BeginReceiverBatching(draws.Count);
            DrawRecord[] records = FrameRecords;

            for (int drawIndex = 0; drawIndex < draws.Count; drawIndex++)
            {
                ref readonly DrawRecord draw = ref records[drawIndex];
                ModelInfo model = draw.Model;
                if (draw.TransparentPass)
                {
                    // まとめて描くときは、半透明パスの記録を最後に記録の順で描きます (LateDraws)。
                    if (batching || !model.HasLateSubset) continue;
                    if (model.MeshDisposed || draw.IsSignalGlare) continue;
                    DrawLateReceiver(device, in draw, drawIndex, scene, maxDistance, minPixels, pixelScale, minPixelsFrom, ref state);
                    continue;
                }
                if (model.MeshDisposed || !model.CanReceive || draw.IsSignalGlare) continue;

                BoundingSphere bounds = DrawBounds[drawIndex];
                if (!SceneView.Intersects(in bounds, maxDistance)) continue;

                // 画面の上で数画素にしかならない物は、影を重ねても見分けがつきません。描く回数を減らすために、大きさに応じて薄くし、0 なら省きます。
                float distance = bounds.Center.Z * scene.Projection.Forward - bounds.Radius;
                float weight = FarShadowMath.ReceiverSizeWeight(bounds.Radius, distance, pixelScale, minPixels, minPixelsFrom);
                if (!(weight > 0.001f)) continue;

                // 自列車の信号は、遠くても BVE の順に 1 つずつ描きます (外す割合を記録ごとに決めるためです)。
                if (batching && distance >= batchFrom && !draw.IsOwnSignal && Instances.Supports(device, model) && InstanceGrouping.IsAffine(in draw.ModelToCamera))
                {
                    DeferReceiver(drawIndex, weight);
                    continue;
                }
                DrawReceiverRecord(device, in draw, scene, weight, SignalKeepShare(in draw), ref state);
            }

            LastFarReceiverInstances = 0;
            LastFarReceiverDraws = 0;
            if (batching)
            {
                DrawReceiverGroups(device, scene, ref state);
                // 半透明パスの記録 (ガラスなど) は、まとめて描いた物のあとに、記録の順で描きます。
                for (int k = 0; k < LateDrawCount; k++)
                {
                    int drawIndex = LateDraws[k];
                    ref readonly DrawRecord draw = ref records[drawIndex];
                    if (draw.Model.MeshDisposed || draw.IsSignalGlare) continue;
                    DrawLateReceiver(device, in draw, drawIndex, scene, maxDistance, minPixels, pixelScale, minPixelsFrom, ref state);
                }
            }

            LastReceiverDraws = state.Draws;
        }

        /// <summary>半透明パスの記録 (2 回目の面を持つ物) を、影を重ねる距離 (maxDistance) まで 1 つずつ描きます。</summary>
        private void DrawLateReceiver(Device device, in DrawRecord draw, int drawIndex, in SceneState scene, float maxDistance,
            float minPixels, float pixelScale, float minPixelsFrom, ref ReceiverDrawState state)
        {
            BoundingSphere bounds = DrawBounds[drawIndex];
            if (!SceneView.Intersects(in bounds, maxDistance)) return;
            float distance = bounds.Center.Z * scene.Projection.Forward - bounds.Radius;
            float weight = FarShadowMath.ReceiverSizeWeight(bounds.Radius, distance, pixelScale, minPixels, minPixelsFrom);
            if (!(weight > 0.001f)) return;
            DrawReceiverRecord(device, in draw, scene, weight, SignalKeepShare(in draw), ref state);
        }

        /// <summary>重ね描きを 1 つずつ描くときの、いま装置に設定してある物です。同じ設定を送り直さないために覚えます。</summary>
        private struct ReceiverDrawState
        {
            public Cull Cull;
            public int Variant;
            public Texture Texture;
            public bool TextureSet;
            public ModelInfo Bound;
            public NVector3 VertexBase;
            public NVector3 VertexDirect;
            public float SizeWeight;
            public int Draws;
        }

        /// <summary>受け手の頂点シェーダーに渡す、深度を手前へ寄せる量の値 (c11) と重み (c12) です。描くたびに配列を作らないよう使い回します。</summary>
        private readonly float[] ReceiverBiasConstant = new float[4];
        private readonly float[] SizeWeightConstant = new float[4];

        /// <summary>
        /// 自列車の信号を影から外す割合です (0〜1)。現示を読み取れなくなると運転に差し支えるので、自列車の信号は前方のものを影から外します。
        /// 同じモデルを Structure[].Put で飾りに置いたもの (他線の信号) は、ふつうに影を受けます。
        /// SignalRange の手前 1 割で 0 へなめらかに減らし、影を出す範囲が SignalRange より遠くなっても、そこで急に影が付かないようにします。
        /// </summary>
        private float SignalKeepShare(in DrawRecord draw)
        {
            if (!draw.IsOwnSignal || Settings.SignalReceivesShadow || draw.Model.ForceReceive) return 0;
            float distance = (float)Math.Sqrt(draw.ModelToCamera.M41 * draw.ModelToCamera.M41 + draw.ModelToCamera.M42 * draw.ModelToCamera.M42 + draw.ModelToCamera.M43 * draw.ModelToCamera.M43);
            return FarShadowMath.SignalKeepShare(distance, Settings.SignalRange);
        }

        /// <summary>重ね描きを 1 つ描きます (BVE の順で描く物)。weight は画面での大きさによる重み、keepShare は自列車の信号を影から外す割合です。</summary>
        private void DrawReceiverRecord(Device device, in DrawRecord draw, in SceneState scene, float weight, float keepShare, ref ReceiverDrawState state)
        {
            ModelInfo model = draw.Model;
            if (draw.CullMode != state.Cull)
            {
                device.SetRenderState(RenderState.CullMode, (int)draw.CullMode);
                state.Cull = draw.CullMode;
            }
            if (model.Variant != state.Variant)
            {
                Receiver.Apply(device, model.Variant);
                state.Variant = model.Variant;
            }
            device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * scene.ProjectionMatrix));
            device.SetVertexShaderConstant(4, MatrixConvert.ToSlimDX(draw.ModelToCamera));
            if (weight != state.SizeWeight)
            {
                SizeWeightConstant[0] = weight;
                device.SetVertexShaderConstant(12, SizeWeightConstant);
                state.SizeWeight = weight;
            }
            DrawReceiverSubsets(device, model, in draw, scene, keepShare, false, ref state);
        }

        /// <summary>
        /// 重ね描きの記録の面を描きます。instanced なら、置き場所を設定した組の代表の記録で、面ごとに 1 回ずつインスタンスで描きます。
        /// 面ごとの条件と定数は、記録の光・アルファの基準値・描き方で決まります (まとめる組は、これが同じ記録だけです)。
        /// </summary>
        private void DrawReceiverSubsets(Device device, ModelInfo model, in DrawRecord draw, in SceneState scene, float keepShare, bool instanced, ref ReceiverDrawState state)
        {
            // BVE がこの物を描いたときの光です (路線の指定で、ブロックごとに違う光を当てています)。
            DrawLight(in draw, in scene, out NVector3 drawAmbient, out NVector3 drawDiffuse);

            foreach (SubsetInfo subset in model.Subsets)
            {
                // 2 回目に描かれる面 (ガラスなど) は、BVE が実際に描いた 2 回目の記録でだけ重ねます。
                // 1 回目の記録でも重ねると、薄い面が 2 度合成されて濃くなります。
                if (subset.IsLate != draw.TransparentPass) continue;
                // ChangeAlpha で隠している面 (昼の夜間灯など) は、BVE が描かないので重ねません。
                if (subset.IsHidden) continue;

                // 影を受けない指定の面は、BVE の絵のままにします。
                // 1 回目の面は奥行きで奥の物を隠すので、描かなければ済みます。2 回目の面 (Transparent で移した光芒の板や、
                // 影を受けない指定のガラス) は奥行きを書かないので、描かないと奥の物の影が板の上に乗ります。
                // 影を受けない面として描き、板のアルファの分だけ奥の物の影を薄めます。
                bool unlit = !subset.CanReceive;
                if (unlit && !draw.TransparentPass) continue;
                bool forceReceive = model.ForceReceive || subset.ForceReceive;
                // 自列車の信号の除外は、面ごとの AlwaysReceiveShadow でも打ち消せます。
                float subsetKeep = unlit ? 1 : subset.ForceReceive ? 0 : keepShare;
                bool subsetKeepLit = subsetKeep >= 1;

                // 半透明の面も影を受けます。薄くする割合はマテリアルとテクスチャのアルファから求めます。
                // 抜けのあるテクスチャの板は、設定によって影を受けません。
                if (!unlit && !forceReceive && IsCutoutDraw(subset, draw) && (Settings.CutoutShadow == CutoutShadowMode.None || Settings.CutoutShadow == CutoutShadowMode.CastOnly)) continue;

                NVector3 baseTerm = LightingModel.BaseTerm(subset.Emissive, subset.Ambient, scene.GlobalAmbient, drawAmbient);
                NVector3 directTerm = LightingModel.DirectTerm(subset.Diffuse, drawDiffuse);

                Texture texture = subset.UsableTexture;
                if (!state.TextureSet || !ReferenceEquals(texture, state.Texture))
                {
                    device.SetTexture(0, texture);
                    state.Texture = texture;
                    state.TextureSet = true;
                }

                // 環境光と直射光の和が 1 を超える面は、BVE が頂点ごとに頭打ちします。
                // そういう面だけ、頂点シェーダーにも同じ値を渡して、BVE と同じ順で明るさを求めます。
                NVector3 fullTerm = baseTerm + directTerm;
                bool clamps = fullTerm.X > 1 || fullTerm.Y > 1 || fullTerm.Z > 1;
                if (clamps && (baseTerm != state.VertexBase || directTerm != state.VertexDirect))
                {
                    float[] v = VertexLitConstants;
                    v[0] = baseTerm.X; v[1] = baseTerm.Y; v[2] = baseTerm.Z; v[3] = 0;
                    v[4] = directTerm.X; v[5] = directTerm.Y; v[6] = directTerm.Z; v[7] = 0;
                    device.SetVertexShaderConstant(9, v);
                    state.VertexBase = baseTerm;
                    state.VertexDirect = directTerm;
                }

                // 面ごとの値は c20〜c23 に並べてあるので、1 回の呼び出しで送ります。
                float[] k = SubsetConstants;
                k[0] = baseTerm.X; k[1] = baseTerm.Y; k[2] = baseTerm.Z; k[3] = subset.Alpha;
                k[4] = directTerm.X; k[5] = directTerm.Y; k[6] = directTerm.Z; k[7] = texture is null ? 0 : 1;
                k[8] = scene.FogEnabled ? 1 : 0; k[9] = scene.FogStart; k[10] = scene.FogEnd; k[11] = CutoutTerm(draw, subset, texture);
                // 自己発光物 (光源: 自己発光が最大の面か、LightSource と指定した面) は影を受けません。影は落とし、AO も周りに出します。
                // 自己発光が最大でない面 (写真の板の旅客など) は、普通の物として影を受けます。自列車の信号は全体を外します。
                // ルールで「必ず影を受ける」「光源ではない」と指定した物 (AlwaysReceiveShadow / NotLightSource) は、
                // 自己発光が最大でも普通の物として影を受けます。板ごと自己発光 1 にした信号機の支柱のように、
                // 光源ではない物を作者に代わって指定するためです。
                bool notLight = model.ForceReceive || subset.NotLightSource;
                bool lightSource = !model.ForceReceive && subset.IsLightSource;
                float glowShare = subsetKeepLit || lightSource && (subset.Rules & ShadowFlags.LightSource) != 0 ? 1
                    : LightingModel.GlowShare(subset.Emissive, baseTerm + directTerm, Settings.GlowThreshold) * Settings.GlowKeepsLight;
                bool partialGlow = !subsetKeepLit && glowShare > 0 && !lightSource;
                if (partialGlow)
                {
                    SetPixelConstant(device, 35, subset.Emissive.X, subset.Emissive.Y, subset.Emissive.Z, notLight ? 1 : 0);
                    glowShare = 0;
                }
                // SignalRange の手前 1 割では、影から外す割合を途中の値にします。
                if (subsetKeep > 0 && !subsetKeepLit) glowShare += (1 - glowShare) * subsetKeep;
                k[12] = glowShare;
                k[13] = subset.IsLate ? 0 : 1; k[14] = clamps ? 1 : 0; k[15] = partialGlow ? 1 : 0;
                device.SetPixelShaderConstant(20, k);
                if (instanced) model.DrawInstanced(device, subset);
                else model.Draw(device, subset, ref state.Bound);
                state.Draws++;
            }
        }

        /// <summary>受け側の頂点シェーダーに渡す、BVE のライトが光源へ向かう方向 (c8) です。描くたびに配列を作らないよう使い回します。</summary>
        private readonly float[] BveLightConstant = new float[4];

        /// <summary>
        /// 画面ぶんの影マスクへ、影の比率を描きます。
        /// 同じ面が何度も描かれても暗さが掛け算されないよう、重ね描きはここで 1 枚にまとめます。
        /// </summary>
        private void RenderMask(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene, int debugView, Surface depth, Viewport viewport, bool ignoreDepth)
        {
            device.SetTexture(0, null);
            SetTarget(device, MultisampleMaskSurface ?? MaskSurface, depth, viewport);
            device.Clear(ClearFlags.Target, new Color4(1, 1, 1, 1), 1, 0);

            // 芯で、地下と宣言した所 (K_U + C_U がほぼ 0) にいて、日の差さない場所に影を残さない (CoveredShadow = 0) なら、
            // 受け手はどれも影が付かない (マスクが白のまま) ので、描き直しを省いて床下の疑似影だけを描きます (仕様 6.8)。
            bool skipReceivers = InSunlessCore && debugView == 0 && !(Settings.CoveredShadow > 0) && Frame.SunlitK + Frame.SunlitC < 0.01f;
            // 夜 (太陽が沈んだ) で、日の差さない場所に影を残さない (CoveredShadow = 0) ときも、受け手はどれも影が付きません。
            // 受け側シェーダーの look は、太陽の高さによる効き (c31.w) が 0 なら c30.w (SunProbe があれば CoveredShadow) になり、
            // それが 0 なら、どの面も白 (マスクを変えない) を書くためです。床下の疑似影は描きます。影マップは SunProbe が使うので描いたままです。
            bool nightReceivers = debugView == 0 && !(Probe.Texture is null) && Settings.CoveredShadow == 0 && DaylightFactor(scene) <= 0;
            if (skipReceivers || nightReceivers) LastReceiverDraws = 0;
            else RenderReceivers(device, draws, scene, debugView, ignoreDepth);
            RenderFakeShadows(device, draws, scene, ignoreDepth);
            if (MultisampleMaskSurface != null)
            {
                device.StretchRectangle(MultisampleMaskSurface, MaskSurface, TextureFilter.None);
            }
        }

        /// <summary>逆光のまぶしさを重ね、画面全体の絵作りを掛けます。</summary>
        /// <summary>自列車の位置で影マップを引き、太陽が見えている割合を 1 画素に書き出します。</summary>
        private void RenderSunProbe(Device device, SceneState scene, Surface target, Viewport viewport, IReadOnlyList<NVector3> frameTrackPoints)
        {
            if (CascadeCount <= 0 || ShadowAtlas is null) return;

            // 寄せる速さ (CoveredFollow と運転台の日なたは 60 fps の 1 フレームあたりの割合) は、前に調べてからの時間で決めます。60 fps でも 90 fps でも同じ速さで寄ります。
            float probeSeconds = ProbeSeconds;
            ProbeSeconds = 0;
            ProbeCabFollow = LightFollow.Rate(CabProbeFollow, probeSeconds);
            GetCoverProbes(scene, frameTrackPoints);
            ProbeExtras extras = GetProbeExtras(scene, frameTrackPoints);
            // ジャンプの直後は、前の場所の値から少しずつ寄せず、跳んだ先で測った値をそのまま使います。
            float follow = JumpSettleFrames > 0 ? 1f : LightFollow.Rate(Settings.CoveredFollow, probeSeconds);
            Probe.Render(device, target, viewport, ShadowAtlas, CoverPoints, CoverSpreads, CoverBiases,
                follow, in extras);
        }

        /// <summary>前に SunProbe を描いてからの時間 [秒] と、このフレームの運転台の日なたを寄せる割合です。</summary>
        private float ProbeSeconds;
        private float ProbeCabFollow = CabProbeFollow;

        /// <summary>
        /// 1 フレームの長さ [秒] です。0 より大きければ、測らずにこの値を使います (調べる道具で、1 フレームを決まった長さとして描くため)。
        /// 0 なら、前のフレームの Render からの時間を測ります。
        /// </summary>
        public float FixedFrameSeconds { get; set; }

        /// <summary>このフレームの長さ [秒] です (<see cref="LightFollow.MaxFrameSeconds"/> まで)。最初のフレームは 60 fps の 1 フレームとします。</summary>
        private float FrameSeconds = LightFollow.ReferenceFrameSeconds;
        private long LastFrameTimestamp;

        /// <summary>
        /// 1 フレームを決まった長さとして描くとき (<see cref="FixedFrameSeconds"/> が 0 より大きい) の時計です (Stopwatch の刻み)。
        /// フレームごとに、その長さだけ進めます。
        /// </summary>
        private long FixedClockTicks;

        /// <summary>
        /// 描画の中で時間を測る時計 (Stopwatch の刻み) です。遠景の影を濃くしていく時間、まぶしさのちらつき、運転台の明暗のならしに使います。
        /// ふだんは実際の時計 (Stopwatch) そのものです。1 フレームを決まった長さとして描くとき (調べる道具) は、フレームの数で進む時計にします。
        /// 実際の時計のままだと、同じ場面を描いても、描くのにかかった時間で結果が変わるためです。
        /// </summary>
        private long RenderClockTicks() => FixedFrameSeconds > 0 ? FixedClockTicks : Stopwatch.GetTimestamp();

        private void MeasureFrameSeconds()
        {
            long now = Stopwatch.GetTimestamp();
            if (FixedFrameSeconds > 0) FixedClockTicks += (long)Math.Round(FixedFrameSeconds * (double)Stopwatch.Frequency);
            if (FixedFrameSeconds > 0) FrameSeconds = FixedFrameSeconds;
            else if (LastFrameTimestamp != 0) FrameSeconds = Math.Min((float)((now - LastFrameTimestamp) / (double)Stopwatch.Frequency), LightFollow.MaxFrameSeconds);
            LastFrameTimestamp = now;
            ProbeSeconds = Math.Min(ProbeSeconds + FrameSeconds, LightFollow.MaxFrameSeconds);
        }

        /// <summary>ジャンプの直後に、判定を前の値から寄せずに測り直すフレーム数の残りです。</summary>
        private int JumpSettleFrames;

        /// <summary>
        /// 駅ジャンプなどで自列車が大きく動いたことを知らせます。跳ぶ前の場所の「地上か地下か」の判定と運転台の明暗を持ち越さないよう、
        /// 上から見た覆いの判定を始めからにし、次の数フレームは SunProbe を跳んだ先で測った値にそのまま合わせます
        /// (地上の駅から地下の駅へ跳んだとき、地上の光のまま残るのを防ぎます)。
        /// </summary>
        public void NotifyJump()
        {
            JumpSettleFrames = 12;
            ResetCover();
            Probe.ForgetPoll();
        }

        /// <summary>
        /// 日の差さない場所の判定が、いまどうなっているかを文章にします。
        /// 判定を外したときに、どの点がどう見えていたのかが分からないと直せないためです。
        /// </summary>
        private string DescribeCoverProbe(Device device)
        {
            var text = new System.Text.StringBuilder();
            text.Append("日の差さない場所の判定: ");

            float value = -1, open = -1, cabSun = -1, covered = -1;
            try
            {
                Probe.ReadPixel(device, out value, out open, out cabSun, out covered);
            }
            catch (Exception exception)
            {
                text.Append($"(読めません: {exception.Message}) ");
            }

            text.Append(value < 0 ? "値なし" : $"地上らしさ {value:0.00}、近くの開け具合 {open:0.00}、運転台の日なた {cabSun:0.00}、上から見た覆い {covered:0.00}");
            for (int i = 0; i < SunProbe.PointCount; i++)
            {
                System.Numerics.Vector4 point = CoverPoints[i];
                text.Append($"、点{i} {(point.W > 0.5f ? "影マップ内" : "範囲外")}");
            }
            text.Append($"、運転台の明るさ {CabIlluminance:0.00}");
            return text.ToString();
        }

        /// <summary>太陽が見えているかを調べる点の、深度の許容差 [m] です。</summary>
        private const float ProbeBias = 0.5f;

        private readonly System.Numerics.Vector4[] CoverPoints = new System.Numerics.Vector4[SunProbe.PointCount];
        private readonly float[] CoverSpreads = new float[SunProbe.PointCount];
        private readonly float[] CoverBiases = new float[SunProbe.PointCount];

        /// <summary>
        /// 日の差さない場所にいるかを判定する点を、前方に並べて求めます。
        ///
        /// 運転台のすぐ前の 1 点だけで判定していたころは、線路脇の建物の影や駅の屋根の下に
        /// 入るたびに「トンネルに入った」と誤って判定し、画面全体の影を消していました。
        /// 東長崎の手前で影が薄くなったのはこれです。遠くまで点を並べ、どれか 1 点でも
        /// 日が当たっていれば屋外とみなします。トンネルの中なら遠くの点まで暗くなります。
        /// 点は車両の屋根より少し上に置きます。トンネルの天井より低く、ホームの屋根の
        /// 下でも遠くの点は屋根の外に出ます。
        /// </summary>
        /// <summary>
        /// 日の差さない場所かを調べる点の、前方の距離 [m] です。前の 4 点が近く、後ろの 4 点が遠くです。
        /// 線路に沿った点が取れれば、その距離に近いブロックの起点の上を使います。
        /// </summary>
        private static readonly float[] CoverDistances = { 0, 25f, 50f, 90f, 140f, 200f, 270f, 350f };

        private void GetCoverProbes(SceneState scene, IReadOnlyList<NVector3> trackPoints)
        {
            float forward = scene.Projection.Forward;
            NMatrix cameraFromBlock = NMatrix.Identity;
            bool hasTrack = scene.HasStableSpace && trackPoints.Count > 0
                && NMatrix.Invert(scene.BlockFromCamera, out cameraFromBlock);

            for (int i = 0; i < SunProbe.PointCount; i++)
            {
                float distance = i == 0 ? Settings.OwnTrainNose + 2f : CoverDistances[i];
                // 運転台の目の高さ (レールから 2.5 m ほど) より少し下です。地下駅の天井より上に出ないようにします。
                var point = new NVector3(0, -0.5f, distance * forward);

                // カーブしたトンネルでは、まっすぐ前の点がトンネルの外へはみ出します。
                // 線路に沿った点のうち、前方でいちばん近い距離のものを使います。
                if (hasTrack && i > 0)
                {
                    float best = float.MaxValue;
                    // IReadOnlyList を foreach で回すと数え上げの箱を作るので、番号で回します。
                    for (int t = 0; t < trackPoints.Count; t++)
                    {
                        NVector3 camera = NVector3.Transform(trackPoints[t], cameraFromBlock);
                        if (scene.Projection.Depth(camera) < Settings.OwnTrainNose) continue;
                        float error = Math.Abs(camera.Length() - distance);
                        if (error < best)
                        {
                            best = error;
                            point = camera;
                        }
                    }
                    // 路線の終わりなどで、その距離のブロックがなければまっすぐ前の点のままにします。
                    if (best > 30) point = new NVector3(0, -0.5f, distance * forward);
                }

                // その距離を受け持つ、いちばん細かいカスケードで引きます。
                int cascade = 0;
                while (cascade < CascadeCount - 1 && distance > Settings.CascadeDistances[cascade]) cascade++;

                CascadeFit fit = Fits[cascade];
                NMatrix toAtlas = fit.CameraToClip * ShadowMath.ClipToAtlas(cascade, CascadeCount);
                NVector3 at = NVector3.Transform(point, toAtlas);

                float tileLeft = (float)cascade / CascadeCount;
                float tileRight = (float)(cascade + 1) / CascadeCount;
                bool inside = at.X > tileLeft && at.X < tileRight && at.Y > 0 && at.Y < 1 && at.Z > 0 && at.Z < 1;

                CoverPoints[i] = new System.Numerics.Vector4(at.X, at.Y, at.Z, inside ? 1 : 0);
                // 光源空間で約 1.2 m ぶんを散らします。
                CoverSpreads[i] = 1.2f / Math.Max(fit.HalfExtent, 0.01f) * 0.5f / Math.Max(1, CascadeCount);
                // 宙に浮いた点を調べるだけなので、面の許容差とは別に、0.5 m の固定値で十分です。
                CoverBiases[i] = ProbeBias / Math.Max(fit.DepthRange, 0.01f);
            }
        }

        /// <summary>運転台の少し前の点を、いちばん手前のカスケードの影マップ座標へ移します。</summary>
        private void GetSunProbe(SceneState scene, out NVector3 cameraShadow, out float sampleStep, out float depthBias)
        {
            CascadeFit fit = Fits[0];
            NMatrix toAtlas = fit.CameraToClip * ShadowMath.ClipToAtlas(0, CascadeCount);

            // カメラそのものだと自車の箱の中に入ってしまうので、すぐ前の点を使います。
            var point = new NVector3(0, 0.5f, (Settings.OwnTrainNose + 2f) * scene.Projection.Forward);
            cameraShadow = NVector3.Transform(point, toAtlas);

            // 判定を散らす幅です。光源空間で約 1.2 m ぶんをアトラスの座標に直します。
            sampleStep = 1.2f / Math.Max(fit.HalfExtent, 0.01f) * 0.5f / Math.Max(1, CascadeCount);
            depthBias = ProbeBias / Math.Max(fit.DepthRange, 0.01f);
        }

        private void RenderGlare(Device device, SceneState scene, Viewport viewport)
        {
            long glareNow = RenderClockTicks();
            float elapsed = (float)((glareNow - GlareLastTicks) / (double)Stopwatch.Frequency);
            GlareLastTicks = glareNow;
            if (elapsed > 0.5f) elapsed = 0.5f;

            GetSunProbe(scene, out NVector3 cameraShadow, out float sampleStep, out float depthBias);

            // 時刻による変化では、日没後に太陽のまぶしさを消します。
            Glare.Dimming = DayCycleActive && !double.IsNaN(LastSunElevation) ? DayLight.SunPower(LastSunElevation) : 1f;
            // 雨や雪のマップ (路線が天候を選んでいる) で、天候を路線に任せているときは、太陽のまぶしさを出しません。
            if (RouteRainy && Settings.Weather == WeatherKind.Route) Glare.Dimming = 0;
            // 区間の GlareScale と、地下と宣言した所では出さない分 (min(1, K_U + C_U)) です。影マップを省く芯では 0 です。
            // 真っ黒な背景で地下とみなした所も、地下へ寄せた分だけ出しません (BackgroundGlareScale)。
            Glare.Dimming *= Frame.GlareScale * BackgroundGlareScale;
            using (SurfaceLease target = DeviceSurfaces.RenderTarget(0))
            {
                Glare.Render(device, target.Value, scene.TowardLight, scene.Projection, scene.ProjectionMatrix, viewport,
                    ShadowAtlas, cameraShadow, sampleStep, depthBias, elapsed);

                // 太陽や光るものを描いたあとの画面からにじみを作り、それを白みのもとにします。
                Bloom.Render(device, target.Value, viewport);
                Grade.Render(device, target.Value, viewport, Glare.LastGlareAmount, Bloom.Result, Glare.GlareMeter,
                    Glare.SunScreenX, Glare.SunScreenY, Glare.GlareMeter != null);
            }
        }

        /// <summary>影マスクを画面へ掛けます。調査用表示のときは、そのまま置き換えます。</summary>
        private void ReleaseAoResources(bool dispose)
        {
            if (dispose)
            {
                AoZSurface?.Dispose();
                AoDepthSurface?.Dispose();
                AoDepthTexture?.Dispose();
                AoNormalSurface?.Dispose();
                AoNormalTexture?.Dispose();
                AoSurface?.Dispose();
                AoTexture?.Dispose();
                AoBlurSurface?.Dispose();
                AoBlurTexture?.Dispose();
            }
            AoZSurface = null;
            AoDepthSurface = null;
            AoDepthTexture = null;
            AoNormalSurface = null;
            AoNormalTexture = null;
            AoDepthWidth = 0;
            AoDepthHeight = 0;
            AoSurface = null;
            AoTexture = null;
            AoBlurSurface = null;
            AoBlurTexture = null;
            HasAo = false;
        }

        /// <summary>AO の面を、画面と同じ大きさで用意します。マルチサンプルの画面では深度バッファを共有できないので使いません。</summary>
        private bool EnsureAoResources(Device device)
        {
            if (!(Settings.AmbientOcclusion > 0) || MaskTexture is null || MaskMultisample != MultisampleType.None)
            {
                if (AoTexture != null) ReleaseAoResources(true);
                return false;
            }
            if (AoShader is null)
            {
                // 描画先を 2 枚同時に使えれば、奥行き (R32F) と面の向き (32 ビット) を分けて書きます。
                // 2 枚の描画先のビット数をそろえるので、ビット数の違う組を許さない GPU でも使えます。
                AoPacked = DeviceCaps.SimultaneousRTCount < 2 || !SupportsRenderTargetFormat(device, Format.R32F);
                AoNormalFormat = SupportsRenderTargetFormat(device, Format.A2B10G10R10) ? Format.A2B10G10R10 : Format.A8R8G8B8;
                if (AoPacked)
                {
                    AoDepthShader = ShaderSet.Compile(device, "AoDepth.hlsl", "AO_PACKED");
                    AoShader = ShaderSet.CompilePixelShader(device, "AmbientOcclusion.hlsl", "ps_3_0", "AO_PACKED");
                    AoBlurShader = ShaderSet.CompilePixelShader(device, "AoBlur.hlsl", "ps_3_0", "AO_PACKED");
                }
                else
                {
                    AoDepthShader = ShaderSet.Compile(device, "AoDepth.hlsl");
                    AoShader = ShaderSet.CompilePixelShader(device, "AmbientOcclusion.hlsl", "ps_3_0");
                    AoBlurShader = ShaderSet.CompilePixelShader(device, "AoBlur.hlsl", "ps_3_0");
                }
                AoUnlitShader = ShaderSet.Compile(device, "AoUnlit.hlsl");
                BeginInstancing(device, AoDepthShader);
            }
            if (AoTexture != null) return true;

            try
            {
                AoTexture = new Texture(device, MaskWidth, MaskHeight, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
                AoSurface = AoTexture.GetSurfaceLevel(0);
                AoBlurTexture = new Texture(device, MaskWidth, MaskHeight, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
                AoBlurSurface = AoBlurTexture.GetSurfaceLevel(0);
                return true;
            }
            catch
            {
                ReleaseAoResources(true);
                throw;
            }
        }

        /// <summary>
        /// AO の奥行きの画像と、その深度バッファを用意します。画面の外まで写すので、画面より大きくなります。
        /// </summary>
        private bool EnsureAoDepth(Device device, int width, int height, Surface screenDepth)
        {
            if (AoDepthTexture != null && AoDepthWidth == width && AoDepthHeight == height) return true;

            ReleaseAoDepth();

            // 深度バッファの形式は BVE のものに合わせます。その形式なら、このグラフィックで使えることが分かっています。
            Format depthFormat = screenDepth?.Description.Format ?? Format.D24X8;
            try
            {
                if (AoPacked)
                {
                    // 面の向き (xyz) と奥行き (w) を持ちます。
                    AoDepthTexture = new Texture(device, width, height, 1, Usage.RenderTarget, Format.A32B32G32R32F, Pool.Default);
                    AoDepthSurface = AoDepthTexture.GetSurfaceLevel(0);
                }
                else
                {
                    // 奥行き (r) と、面の向き (rgb) を別の画像に持ちます。
                    AoDepthTexture = new Texture(device, width, height, 1, Usage.RenderTarget, Format.R32F, Pool.Default);
                    AoDepthSurface = AoDepthTexture.GetSurfaceLevel(0);
                    AoNormalTexture = new Texture(device, width, height, 1, Usage.RenderTarget, AoNormalFormat, Pool.Default);
                    AoNormalSurface = AoNormalTexture.GetSurfaceLevel(0);
                }
                AoZSurface = Surface.CreateDepthStencil(device, width, height, depthFormat, MultisampleType.None, 0, true);
            }
            catch
            {
                ReleaseAoDepth();
                throw;
            }
            AoDepthWidth = width;
            AoDepthHeight = height;
            return true;
        }

        /// <summary>AO の奥行きの画像と面の向きの画像と、その深度バッファを手放します。</summary>
        private void ReleaseAoDepth()
        {
            AoZSurface?.Dispose();
            AoDepthSurface?.Dispose();
            AoDepthTexture?.Dispose();
            AoNormalSurface?.Dispose();
            AoNormalTexture?.Dispose();
            AoZSurface = null;
            AoDepthSurface = null;
            AoDepthTexture = null;
            AoNormalSurface = null;
            AoNormalTexture = null;
            AoDepthWidth = 0;
            AoDepthHeight = 0;
        }

        /// <summary>その形式の画像へ描けるかどうかです。</summary>
        private static bool SupportsRenderTargetFormat(Device device, Format format)
        {
            try
            {
                CreationParameters creation = device.CreationParameters;
                DisplayMode mode = device.GetDisplayMode(0);
                return device.Direct3D.CheckDeviceFormat(creation.AdapterOrdinal, creation.DeviceType, mode.Format,
                    Usage.RenderTarget, ResourceType.Texture, format);
            }
            catch (SlimDXException)
            {
                return false;
            }
        }

        /// <summary>
        /// アンビエントオクルージョン (AO) を求めます。
        /// 影の重ね描きと同じく、BVE が描いたモデルをもう一度描いて画面の奥行きを書き出し、
        /// その奥行きから、まわりに面が迫っている割合を求めて、4×4 画素でならします。
        /// </summary>
        private void RenderAmbientOcclusion(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene, Surface depth, Viewport viewport)
        {
            HasAo = false;
            if (!EnsureAoResources(device)) return;

            // 1. 奥行きです。画面のすぐ外にある床や壁も AO の手がかりにするため、画面より上下左右に
            //    AoGuardBand の割合ずつ広い範囲を描きます。画面の画素と奥行きの画像の画素が 1 対 1 で
            //    重なるよう、広げる幅は画素単位にそろえます。
            //    範囲が画面と違うので BVE の深度バッファは使えず、専用の深度バッファで手前の面を残します。
            int marginX = (int)Math.Round(viewport.Width * Settings.AoGuardBand);
            int marginY = (int)Math.Round(viewport.Height * Settings.AoGuardBand);
            int guardWidth = viewport.Width + 2 * marginX;
            int guardHeight = viewport.Height + 2 * marginY;
            if (!EnsureAoDepth(device, guardWidth, guardHeight, depth)) return;
            float guardX = (float)guardWidth / viewport.Width;
            float guardY = (float)guardHeight / viewport.Height;
            NMatrix guardProjection = scene.ProjectionMatrix * NMatrix.CreateScale(1 / guardX, 1 / guardY, 1);
            var guardView = new ViewCull(new CameraProjection(scene.Projection.XScale / guardX, scene.Projection.YScale / guardY,
                scene.Projection.Near, scene.Projection.Far, scene.Projection.Forward));

            SetTarget(device, AoDepthSurface, AoZSurface, new Viewport(0, 0, guardWidth, guardHeight, 0, 1));
            // 面の向きは 2 枚目の描画先へ書きます。奥行きを描く間だけ置き、Clear で 2 枚とも消します。
            // BVE が 2 枚目以降に置いていた描画先は、フレームの初めに外してあります。
            bool split = AoNormalSurface != null;
            if (split) device.SetRenderTarget(1, AoNormalSurface);
            device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(0, 0, 0, 0), 1, 0);
            SetCommonStates(device, 1);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue | ColorWriteEnable.Alpha));
            if (split) device.SetRenderState(RenderState.ColorWriteEnable1, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue | ColorWriteEnable.Alpha));
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            SetModelTextureSampler(device);

            var state = new AoDrawState { Cull = (Cull)(-1), Variant = -1, ZWrite = -1 };

            // 重ね描きと同じく、画面の上で数画素にしかならない物は省きます。AO の半径 (1 m 前後) より十分小さく、見分けがつきません。
            float minPixels = Settings.ReceiverMinPixels;
            float pixelScale = scene.Projection.XScale * Math.Max(1, ReceiverViewportWidth) * 0.5f;
            AoForward[0] = scene.Projection.Forward;
            device.SetVertexShaderConstant(8, AoForward);

            // 深度を書く記録は、いちばん手前の面が残るので描く順によりません。同じモデルをまとめてインスタンスで描きます
            // (深度を書かない記録の前後では順を保ちます。ShadowRenderer.Instancing.cs)。インスタンスが使えなければ、記録の順に 1 つずつ描きます。
            if (!DrawAoDepthGroups(device, draws, scene, guardView, guardProjection, minPixels, pixelScale, ref state))
            {
                for (int drawIndex = 0; drawIndex < draws.Count; drawIndex++)
                {
                    DrawRecord draw = draws[drawIndex];
                    if (PassesAoRecord(in draw, drawIndex, scene, guardView, minPixels, pixelScale)) DrawAoRecord(device, in draw, scene, guardProjection, ref state);
                }
            }

            LastAoDraws = state.Draws;
            if (split) device.SetRenderTarget(1, null);

            // 2. 遮られている割合です。
            NMatrix p = scene.ProjectionMatrix;
            var full = new Viewport(0, 0, MaskWidth, MaskHeight, 0, 1);
            device.SetRenderState(RenderState.ZEnable, 0);
            device.SetRenderState(RenderState.CullMode, (int)Cull.None);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue | ColorWriteEnable.Alpha));
            device.VertexShader = null;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;
            SetQuad(0, 0, MaskWidth, MaskHeight, 0, 0, 1, 1);

            SetTarget(device, AoSurface, null, full);
            SetSampler(device, 0, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(0, AoDepthTexture);
            if (split)
            {
                SetSampler(device, 1, TextureFilter.Point, TextureAddress.Clamp);
                device.SetTexture(1, AoNormalTexture);
            }
            SetPixelConstant(device, 0, p.M11, p.M22, p.M31 * p.M34, p.M32 * p.M34);
            float radius = Settings.AoRadius;
            // AoFadeStartShare 倍から AoDistance まで、なめらかに薄めます (カメラからのまっすぐな距離で)。
            SetPixelConstant(device, 1, radius, radius * 0.05f, Settings.AoDistance * AoFadeStartShare, Settings.AoDistance);
            SetPixelConstant(device, 2, 1f / MaskWidth, 1f / MaskHeight, MaskWidth, MaskHeight);
            // 画面のテクスチャ座標から、奥行きの画像の座標への変換です。画面の画素 i が、奥行きの画像の画素
            // i - ビューポートの左端 + 広げた幅 に重なります。
            SetPixelConstant(device, 3, (float)MaskWidth / guardWidth, (float)MaskHeight / guardHeight,
                (float)(marginX - viewport.X) / guardWidth, (float)(marginY - viewport.Y) / guardHeight);
            SetPixelConstant(device, 4, AoDebugNormals ? 1 : 0, 0, 0, 0);
            SetPixelConstant(device, 5, scene.FogEnabled ? 1 : 0, scene.FogStart, scene.FogEnd, 0);
            SetPixelConstant(device, 6, guardX, guardY, 0, 0);
            device.PixelShader = AoShader;
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, QuadVertices);
            if (split) device.SetTexture(1, null);
            if (AoDebugNormals) return;

            // 3. 4×4 画素でならします。
            SetTarget(device, AoBlurSurface, null, full);
            SetSampler(device, 0, TextureFilter.Point, TextureAddress.Clamp);
            SetSampler(device, 1, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(0, AoTexture);
            device.SetTexture(1, AoDepthTexture);
            if (split)
            {
                SetSampler(device, 2, TextureFilter.Point, TextureAddress.Clamp);
                device.SetTexture(2, AoNormalTexture);
            }
            SetPixelConstant(device, 0, 1f / MaskWidth, 1f / MaskHeight, 0, 0);
            SetPixelConstant(device, 1, (float)MaskWidth / guardWidth, (float)MaskHeight / guardHeight,
                (float)(marginX - viewport.X) / guardWidth, (float)(marginY - viewport.Y) / guardHeight);
            device.PixelShader = AoBlurShader;
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, QuadVertices);
            device.SetTexture(0, null);
            device.SetTexture(1, null);
            if (split) device.SetTexture(2, null);

            ClearAoUnderUnlitLateFaces(device, draws, scene, depth, viewport);
            HasAo = true;
        }

        /// <summary>記録を AO の奥行きに描くかどうかです (広げた範囲に入り、画面で小さすぎない、深度を書く物)。</summary>
        private bool PassesAoRecord(in DrawRecord draw, int drawIndex, in SceneState scene, in ViewCull guardView, float minPixels, float pixelScale)
        {
            // 半透明の面と光芒の板は、BVE でも深度を書かないので、奥の面を隠しません。
            if (draw.TransparentPass || draw.IsSignalGlare || draw.Model.MeshDisposed) return false;
            return PassesAoBounds(drawIndex, in scene, in guardView, minPixels, pixelScale);
        }

        /// <summary>AO の奥行きで、小さい物 (ReceiverMinPixels より小さく映る物) も省かない距離の、AoDistance に対する割合です。</summary>
        private const float AoKeepSmallShare = 0.6f;

        /// <summary>
        /// AO を薄め始める距離の、AoDistance に対する割合です。そこから AoDistance まで smoothstep で薄めます。
        /// 0.6 倍から一様に薄めていた 37c3106 と比べて、0.6 倍の所で 9 割、0.75 倍の所で 5 割の濃さです (0.35 倍からにすると、中ほどの AO が 3〜7 割に弱まりました)。
        /// 帯の中のいちばん急な所の傾きは AoDistance あたり 3 で、37c3106 の一様な薄め方 (2.5、ただし両端で折れます) と同じくらいです。
        /// </summary>
        private const float AoFadeStartShare = 0.5f;

        /// <summary><see cref="PassesAoRecord"/> のうち、包み球の条件です。記録そのものは読まず、DrawBounds で見ます。</summary>
        private bool PassesAoBounds(int drawIndex, in SceneState scene, in ViewCull guardView, float minPixels, float pixelScale)
        {
            BoundingSphere bounds = DrawBounds[drawIndex];
            if (!guardView.Intersects(in bounds, Settings.AoDistance)) return false;
            if (minPixels > 0)
            {
                // AO が濃く出る近く (AoDistance の 0.6 倍まで) では、小さい物も省きません。省くと、近づいた小物のまわりの AO が急に現れます。
                float distance = bounds.Center.Z * scene.Projection.Forward - bounds.Radius;
                if (distance > Settings.AoDistance * AoKeepSmallShare && bounds.Radius * pixelScale < minPixels * distance) return false;
            }
            return true;
        }

        /// <summary>記録を 1 つ、AO の奥行きに描きます (インスタンスを使わない描き方です)。</summary>
        private void DrawAoRecord(Device device, in DrawRecord draw, in SceneState scene, NMatrix guardProjection, ref AoDrawState state)
        {
            ModelInfo model = draw.Model;
            // 影を受けない面 (自列車の信号、影を受けない指定) は AO も受けません。
            // 奥の面は隠すので描きますが、奥行きを 0 として書くので、AO の計算はそこを 1 (遮られていない) にします。
            bool signalExempt = IsSignalKeptLit(draw) && !model.ForceReceive;

            if (draw.CullMode != state.Cull)
            {
                device.SetRenderState(RenderState.CullMode, (int)draw.CullMode);
                state.Cull = draw.CullMode;
            }
            int zWrite = draw.ZWrite ? 1 : 0;
            if (zWrite != state.ZWrite)
            {
                device.SetRenderState(RenderState.ZWriteEnable, draw.ZWrite);
                state.ZWrite = zWrite;
            }

            if (model.Variant != state.Variant)
            {
                AoDepthShader.Apply(device, model.Variant);
                state.Variant = model.Variant;
            }
            device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * guardProjection));
            device.SetVertexShaderConstant(4, MatrixConvert.ToSlimDX(draw.ModelToCamera));
            DrawLight(in draw, in scene, out NVector3 drawAmbient, out NVector3 drawDiffuse);
            DrawAoSubsets(device, model, in draw, in scene, signalExempt, drawAmbient, drawDiffuse, false, ref state);
        }

        /// <summary>
        /// 記録 draw の面を、AO の奥行きに描きます。instanced なら、InstanceBuffer.Bind で設定した置き場所の数だけまとめて描きます
        /// (draw はその組の代表の記録で、面ごとの条件と定数は組のどの記録でも同じです)。
        /// </summary>
        private void DrawAoSubsets(Device device, ModelInfo model, in DrawRecord draw, in SceneState scene, bool signalExempt,
            NVector3 drawAmbient, NVector3 drawDiffuse, bool instanced, ref AoDrawState state)
        {
            bool exempt = !model.CanReceive;
            foreach (SubsetInfo subset in model.Subsets)
            {
                if (subset.IsLate || subset.IsHidden) continue;

                // 自己発光で光りきっている面 (蛍光灯や光る看板) にも、影と同じく AO を掛けません。
                // LightSource と指定した面は、自己発光の強さによらず掛けません。影を受けない指定の面も同じです。
                NVector3 baseTerm = LightingModel.BaseTerm(subset.Emissive, subset.Ambient, scene.GlobalAmbient, drawAmbient);
                NVector3 directTerm = LightingModel.DirectTerm(subset.Diffuse, drawDiffuse);
                bool glows = !model.ForceReceive && subset.IsLightSource
                    && ((subset.Rules & ShadowFlags.LightSource) != 0
                        || LightingModel.GlowShare(subset.Emissive, baseTerm + directTerm, Settings.GlowThreshold) * Settings.GlowKeepsLight > 0.5f);
                bool subsetExempt = exempt || signalExempt && !subset.ForceReceive || glows || !subset.CanReceive;

                Texture texture = subset.UsableTexture;
                if (!state.TextureSet || !ReferenceEquals(texture, state.Texture))
                {
                    device.SetTexture(0, texture);
                    state.Texture = texture;
                    state.TextureSet = true;
                }

                // c0 と c1 は並んでいるので、1 回の呼び出しで送ります。
                // 抜きのある面は、BVE が描いたのとおおよそ同じ所で抜きます。
                float[] k = AoSubsetConstants;
                k[0] = draw.AlphaRef > 0 || draw.AlphaBlend ? Math.Max(draw.AlphaRef, 0.5f) : 0;
                k[1] = subset.Alpha; k[2] = texture is null ? 0 : 1; k[3] = scene.Projection.Forward;
                k[4] = subsetExempt ? 1 : 0; k[5] = 0; k[6] = 0; k[7] = 0;
                device.SetPixelShaderConstant(0, k);
                if (instanced) model.DrawInstanced(device, subset);
                else model.Draw(device, subset, ref state.Bound);
                state.Draws++;
            }
        }

        /// <summary>
        /// AO を受けない半透明の面 (光芒の板、Transparent で 2 回目へ移した面、影を受けない指定のガラス、自列車の信号の光芒) の上で、
        /// ならした AO を消します。BVE はこれらの面を 2 回目に深度を書かずに描くので、AO の奥行きに載らず、
        /// 奥の物の AO が板の上に乗ってしまいます。重ね描きの影では、同じ面を「影を受けない面」として描いて消しています。
        /// BVE の深度バッファで奥行きを比べ、面が覆っている割合 (アルファ) で 1 を混ぜます。
        /// </summary>
        private void ClearAoUnderUnlitLateFaces(Device device, IReadOnlyList<DrawRecord> draws, SceneState scene, Surface depth, Viewport viewport)
        {
            if (AoUnlitShader is null || depth is null) return;

            bool started = false;
            Cull currentCull = (Cull)(-1);
            int currentVariant = -1;
            ModelInfo bound = null;
            // 半透明パスの記録で 2 回目の面を持つ物は、フレームの初めに集めてあります (LateDraws)。
            for (int k = 0; k < LateDrawCount; k++)
            {
                int drawIndex = LateDraws[k];
                DrawRecord draw = draws[drawIndex];
                ModelInfo model = draw.Model;
                if (model.MeshDisposed) continue;
                if (!SceneView.Intersects(in DrawBounds[drawIndex], Settings.AoDistance)) continue;
                bool signalLit = draw.IsSignalGlare || IsSignalKeptLit(draw) && !model.ForceReceive;
                DrawLight(in draw, in scene, out NVector3 drawAmbient, out NVector3 drawDiffuse);

                foreach (SubsetInfo subset in model.Subsets)
                {
                    if (!subset.IsLate || subset.IsHidden) continue;
                    NVector3 baseTerm = LightingModel.BaseTerm(subset.Emissive, subset.Ambient, scene.GlobalAmbient, drawAmbient);
                    NVector3 directTerm = LightingModel.DirectTerm(subset.Diffuse, drawDiffuse);
                    bool glows = !model.ForceReceive && subset.IsLightSource
                        && ((subset.Rules & ShadowFlags.LightSource) != 0
                            || LightingModel.GlowShare(subset.Emissive, baseTerm + directTerm, Settings.GlowThreshold) * Settings.GlowKeepsLight > 0.5f);
                    bool unlit = !model.CanReceive || !subset.CanReceive || glows || signalLit && !subset.ForceReceive;
                    if (!unlit) continue;

                    if (!started)
                    {
                        started = true;
                        SetTarget(device, AoBlurSurface, depth, viewport);
                        SetCommonStates(device, scene.DepthMode == 2 ? 2 : 1);
                        device.SetRenderState(RenderState.ZWriteEnable, false);
                        device.SetRenderState(RenderState.AlphaBlendEnable, true);
                        device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
                        device.SetRenderState(RenderState.SourceBlend, (int)Blend.SourceAlpha);
                        device.SetRenderState(RenderState.DestinationBlend, (int)Blend.InverseSourceAlpha);
                        device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
                        device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue));
                        device.SetRenderState(RenderState.DepthBias, 0f);
                        device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
                        SetModelTextureSampler(device);
                    }
                    if (draw.CullMode != currentCull)
                    {
                        device.SetRenderState(RenderState.CullMode, (int)draw.CullMode);
                        currentCull = draw.CullMode;
                    }
                    if (model.Variant != currentVariant)
                    {
                        AoUnlitShader.Apply(device, model.Variant);
                        currentVariant = model.Variant;
                    }
                    device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(draw.ModelToCamera * scene.ProjectionMatrix));
                    Texture texture = subset.UsableTexture;
                    device.SetTexture(0, texture);
                    SetPixelConstant(device, 0, subset.Alpha, texture is null ? 0 : 1, 0, 0);
                    model.Draw(device, subset, ref bound);
                }
            }
            if (started) device.SetTexture(0, null);
        }

        private void CompositeMask(Device device, Viewport viewport, bool replace)
        {
            // マスクはターゲット全体の大きさです。部分ビューポートでも同じ画素を参照します。
            float u0 = (float)viewport.X / MaskWidth;
            float v0 = (float)viewport.Y / MaskHeight;
            float u1 = (float)(viewport.X + viewport.Width) / MaskWidth;
            float v1 = (float)(viewport.Y + viewport.Height) / MaskHeight;
            SetQuad(viewport.X, viewport.Y, viewport.Width, viewport.Height, u0, v0, u1, v1);

            device.SetRenderState(RenderState.ZEnable, 0);
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.CullMode, (int)Cull.None);
            device.SetRenderState(RenderState.FogEnable, false);
            device.SetRenderState(RenderState.Lighting, false);
            device.SetRenderState(RenderState.StencilEnable, false);
            device.SetRenderState(RenderState.ScissorTestEnable, false);
            device.SetRenderState(RenderState.ClipPlaneEnable, 0);
            device.SetRenderState(RenderState.SrgbWriteEnable, false);
            device.SetRenderState(RenderState.FillMode, (int)FillMode.Solid);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue));
            device.SetRenderState(RenderState.AlphaTestEnable, false);
            device.SetRenderState(RenderState.AlphaBlendEnable, !replace);
            device.SetRenderState(RenderState.SeparateAlphaBlendEnable, false);
            // 影マスクが 1 を超える倍率を持てるときは、2 倍乗算 (元の色 × 出力 × 2) で合成し、出力は半分にして渡します。
            bool doubled = MaskCanBrighten && !replace;
            device.SetRenderState(RenderState.SourceBlend, (int)(doubled ? Blend.DestinationColor : Blend.Zero));
            device.SetRenderState(RenderState.DestinationBlend, (int)Blend.SourceColor);
            device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
            SetSampler(device, 0, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(0, MaskTexture);
            bool useAo = HasAo && !replace && AoBlurTexture != null;
            SetSampler(device, 1, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(1, useAo ? AoBlurTexture : MaskTexture);
            SetSampler(device, 2, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(2, Probe.Texture ?? MaskTexture);
            // AO の濃さは、区間の AmbientOcclusionScale と、地下で曇天の倍率を戻す分を掛けた値です (TrainFrame.AoStrength)。
            SetPixelConstant(device, 0, useAo ? Frame.AoStrength : 0, Settings.AoSunlit, doubled ? 0.5f : 1f, 0);
            SetPixelConstant(device, 1, Frame.SunlitK, Frame.SunlitC, 0, 0);
            device.VertexShader = null;
            device.PixelShader = Composite;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, QuadVertices);
        }

        /// <summary>
        /// 抜き判定の結果を書き出します。どのストラクチャーのどの面を硬く抜いたのか、
        /// そしてどの数値でそう決めたのかを、あとから突き合わせられるようにするためです。
        /// </summary>
        private static void WriteTextureList(string path)
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine("name,subset,format,width,height,clear,middle,inside,inside_of_middle,material_alpha,translucent,cutout,stencil,reason,emissive_max,light_source,glow_sprite,late,rules");
            foreach (string line in ModelInfoCache.ClassificationLog) text.AppendLine(line);
            File.WriteAllText(path, text.ToString(), new System.Text.UTF8Encoding(true));
        }

        private void UploadReceiverFrameConstants(Device device, SceneState scene, int debugView)
        {
            int count = CascadeCount;
            float[] far = CascadeFar;
            float[] depthBias = CascadeDepthBias;
            float[] normalOffset = CascadeNormalOffset;

            for (int i = 0; i < MaxCascades; i++)
            {
                int source = Math.Min(i, count - 1);
                CascadeFit fit = Fits[source];

                CascadeMatrices[i] = MatrixConvert.ToSlimDX(fit.CameraToClip * ShadowMath.ClipToAtlas(source, count));
                far[i] = i < count ? Settings.CascadeDistances[i] : 1e9f;
                // 許容差もずらしも、そのカスケードの 1 テクセルを単位にします。
                float texel = fit.TexelSize(Resolution);
                depthBias[i] = Settings.DepthBiasTexels * texel / fit.DepthRange;
                // ぼかしの半径ぶん離れた所も引くので、ずらしもそのぶん増やします。
                normalOffset[i] = Settings.NormalOffset * texel * (1 + FilterTexels);
            }

            // 配列で渡すと 1 枚分のレジスターしか書き込まれないため、1 枚ずつ送ります。
            for (int i = 0; i < MaxCascades; i++) device.SetPixelShaderConstant(i * 4, CascadeMatrices[i]);
            SetPixelConstant(device, 16, far[0], far[1], far[2], far[3]);
            SetPixelConstant(device, 17, depthBias[0], depthBias[1], depthBias[2], depthBias[3]);
            SetPixelConstant(device, 18, normalOffset[0], normalOffset[1], normalOffset[2], normalOffset[3]);
            SetPixelConstant(device, 19, scene.TowardLight.X, scene.TowardLight.Y, scene.TowardLight.Z, 0);

            // 遠景の影マップの値 (c38〜c43) と、影を薄めていく範囲です (遠景の影マップを使うときは描画距離の手前、使わないときは最後のカスケードの手前)。
            // 深度の許容差を、カスケードの中で距離とともに次のカスケード (最後は遠景の影マップ) の値へ寄せるのは、シェーダーが c17、c27、c42、c43 から求めます
            // (CascadeBands.NextBias と同じ式です)。境界で値が跳ばないので、朝夕の低い太陽でも、影の先や接地する所が境界で跳びません。
            UploadFarConstants(device, count, out float fadeStart, out float fadeEnd, out float fadeMode);
            // 駅のホームの範囲では、影を StationShadow の倍率まで薄くします (屋根の下の構内が暗くなりすぎないように)。
            // 区間の StrengthScale も掛けます。影マップを省く芯では 0 です (TrainFrame.ShadowStrength)。
            float strength = Frame.ShadowStrength;
            SetPixelConstant(device, 33, strength, fadeStart, fadeEnd, Settings.AlphaThreshold);
            SetPixelConstant(device, 24, AtlasWidth, AtlasHeight, count, FilterTexels);
            SetPixelConstant(device, 25, scene.Projection.Forward, NormalModeConstant(Settings.ShadowNormals), Settings.Relight && MaskCanBrighten ? 1 : 0, 0);
            NVector3 bveLight = scene.BveTowardLight.LengthSquared() > 1e-12f ? NVector3.Normalize(scene.BveTowardLight) : scene.TowardLight;
            SetPixelConstant(device, 34, bveLight.X, bveLight.Y, bveLight.Z, 0);
            SetPixelConstant(device, 26, debugView, 0, 0, 0);
            SetPixelConstant(device, 27, Fits[Math.Min(0, count - 1)].DepthRange, Fits[Math.Min(1, count - 1)].DepthRange, Fits[Math.Min(2, count - 1)].DepthRange, Fits[Math.Min(3, count - 1)].DepthRange);
            // 向きによる暗化は、モデルの法線で計算するときだけ重ねます。三角形の向きで計算するときは、
            // 太陽に背を向けた面を影として扱い、面の向きを使わないときは BVE の陰影に任せます。
            SetPixelConstant(device, 28, Settings.Darkness,
                Settings.ShadowNormals == ShadowNormalMode.Mesh ? Settings.AmbientDarkness : 0,
                Settings.MinBrightness, Settings.ShadowTint);

            // 太陽が低いほど、光は大気を長く通ってオレンジに寄ります。
            // 時刻による変化では、BVE の光そのものを太陽の色にするので、日なたの色は変えません。
            NVector3 sunColor = DayCycleActive ? NVector3.One : SunColor(scene);
            SetPixelConstant(device, 29, sunColor.X, sunColor.Y, sunColor.Z, Settings.SunWarmth);

            CutoutCoverage(out float coverageSlope, out float coverageIntercept);
            SetPixelConstant(device, 30, coverageSlope, coverageIntercept,
                SunShareScale(scene), Probe.Texture is null ? 1 : Settings.CoveredShadow);

            // 路線が「運転台が暗くなる」と書いている区間は、影マップの判定を待たずに暗い場所として扱います。
            // ただし橋や駅舎の下で少し落とすだけの使い方もあるので、はっきり暗いときだけ効かせます。
            float cab = Settings.UseCabIlluminance ? Math.Max(0, Math.Min(1, CabIlluminance)) : 1;
            float dark = Settings.CabIlluminanceDark;
            // 太陽が地平線に近づいたら影を弱め、沈んだら出しません。夜のシナリオ向けです。
            SetPixelConstant(device, 31, dark, dark * 0.2f, cab, DaylightFactor(scene));
            // y: 遠景の影マップを引くときは 1、その奥が描画距離かフォグの終わりなら 2 です (UploadFarConstants が決めます)。2 のときは、その奥に物は無いので、
            // 奥で薄めるのは落ちた影だけにします。太陽に背を向けた面の暗化と照らし直しは、重ね描きする所まで同じ強さです。
            SetPixelConstant(device, 32, Settings.CascadeBlend, fadeMode, 0, 0);
            // 地上らしさに重ねる区間の Underground (K_U、C_U) です。区間の外は 1 と 0 で、SunProbe の判定のままです。
            SetPixelConstant(device, 36, Frame.SunlitK, Frame.SunlitC, 0, 0);
            // カスケードごとの、影を引いてよいかどうかです。芯を出て作り直している間は、まだ作っていないカスケードで影を出しません。
            SetPixelConstant(device, 37, CascadeReady[0] ? 1 : 0, CascadeReady[1] ? 1 : 0, CascadeReady[2] ? 1 : 0, CascadeReady[3] ? 1 : 0);
        }

        /// <summary>
        /// 直射光の割合に掛ける補正です。平行光が弱く設定された路線でも、普通の面には
        /// ほかの路線と同じくらいの影が出るようにします。
        /// 自己発光する信号機などは、補正しても割合が小さいままなので暗くなりません。
        /// 平行光を切っている路線 (地下鉄など) では 0 を返し、影を出しません。
        /// </summary>
        private float SunShareScale(SceneState scene)
        {
            if (!(Settings.MinSunShare > 0)) return 1;

            // その路線で、普通の白い面が取りうる直射光の割合です。
            // 実際に当てた光で見ます (暗いトンネルの扱いや向きの無い光で直射光を弱めた所でも、今までと同じ割合で補正します)。
            NVector3 direct = scene.AppliedDiffuse;
            NVector3 full = scene.GlobalAmbient + scene.AppliedAmbient + direct;
            float directSum = direct.X + direct.Y + direct.Z;
            float fullSum = Math.Min(full.X, 1) + Math.Min(full.Y, 1) + Math.Min(full.Z, 1);
            if (!(fullSum > 1e-4f)) return 0;

            float typical = directSum / fullSum;
            if (typical < 0.01f) return 0;

            // 弱い路線だけ引き上げます。もともと強い路線は変えません。
            return Math.Max(1, Math.Min(Settings.MinSunShare / typical, 4));
        }

        /// <summary>
        /// 太陽の高さによる効きです。地平線より下なら 0 を返し、影を出しません。
        /// 夜のシナリオで、本来は日が当たらない時間に影が落ちるのを防ぎます。
        /// </summary>
        /// <remarks>
        /// 装置の光の向きはカメラの座標で渡されるので (BVE のビュー行列は単位行列)、そのまま高さを読むと、勾配やカメラの傾きのぶんずれます。
        /// 時刻による変化の夜は、地平線の少し上 (1.5 度) に留めた太陽を装置の光に書くので、カメラが 0.5 度傾くだけで MinSunElevation (2 度) を超え、
        /// 日没後なのに薄い影が出て、受け手の描画も省けなくなります。地面に固定した座標系が取れるフレームでは、その座標系に直してから高さを読みます。
        /// </remarks>
        private float DaylightFactor(SceneState scene)
        {
            NVector3 direction = scene.RawLightDirection;
            if (scene.HasStableSpace)
                direction = ShadowMath.TransformDirection(ShadowMath.TransformDirection(direction, scene.ViewMatrix), scene.StableFromCamera);
            return DaylightFactor(direction);
        }

        /// <summary>光の向き direction (装置の座標。光が進む向き) の高さによる効きです。</summary>
        private float DaylightFactor(NVector3 direction)
        {
            float length = direction.Length();
            if (!(length > 1e-4f)) return 1;

            // 光が下へ向かうほど太陽は高い位置にあります。
            double elevation = Math.Asin(Math.Max(-1, Math.Min(1, -direction.Y / length))) * 180 / Math.PI;
            double start = Settings.MinSunElevation;

            // 地平線に近づく数度のあいだでなめらかに消します。
            double t = (elevation - start) / 3.0;
            return (float)Math.Max(0, Math.Min(1, t));
        }

        /// <summary>日なたに掛ける色です。太陽の高さから決めます。</summary>
        private static NVector3 SunColor(SceneState scene)
        {
            NVector3 direction = scene.RawLightDirection;
            float length = direction.Length();
            if (!(length > 1e-4f)) return new NVector3(1, 1, 1);

            // 光が下へ向かうほど太陽は高い位置にあります。0 で地平線、1 で真上です。
            float elevation = Math.Max(0, Math.Min(1, -direction.Y / length));

            // 高度 30 度 (sin 0.5) より上では色を変えません。
            float low = Math.Max(0, Math.Min(1, 1 - elevation / 0.5f));
            low *= low;

            return new NVector3(1, 1 - 0.10f * low, 1 - 0.28f * low);
        }

        /// <summary>
        /// 抜きのある板として扱うかどうかです。
        /// テクスチャの形式だけで決めると、アルファが全部 255 の 32 ビット画像も抜きありと出ます。
        /// BVE の PNG はほぼすべてそうなるので、CutoutShadow の指定で普通の建物まで影が消えます。
        /// BVE がそのモデルを実際に抜きか半透明で描いたかどうかを、併せて見ます。
        /// </summary>
        /// <summary>
        /// BVE がこの面をどう描いたかを 1 つの数にまとめ、受け側シェーダーへ渡します。
        /// 0 は不透明、正の値はアルファテストの基準値、負の値は半透明合成 (-1 - 基準値) です。
        ///
        /// 抜いただけの面は、テストを通った画素が面そのものなので、画素を覆いきっているものとして扱います。
        /// 縁の半端なアルファをそのまま影の重みにすると、柵や標識のまわりで背景の影が薄まり、
        /// 1 画素ぶん明るい筋が出ます。
        /// </summary>
        /// <summary>
        /// BVE がこの物を描いたときの光 (空の光と直射光) です。記録した光を使い、分からなければ (最初の光の設定より前に描かれた物)
        /// 自列車の位置で実際に当てた光にします。路線の指定で光を変えていなければ、どの物も同じ光です。
        /// </summary>
        private static void DrawLight(in DrawRecord draw, in SceneState scene, out NVector3 ambient, out NVector3 diffuse)
        {
            bool known = !float.IsNaN(draw.LightAmbient.X) && !float.IsNaN(draw.LightDiffuse.X);
            ambient = known ? draw.LightAmbient : scene.AppliedAmbient;
            diffuse = known ? draw.LightDiffuse : scene.AppliedDiffuse;
        }

        private static float CutoutTerm(DrawRecord draw, SubsetInfo subset, Texture texture)
        {
            float alphaRef = texture is null ? 0 : draw.AlphaRef;
            bool blends = draw.BlendsByAlpha && (!(texture is null) || subset.Alpha < 0.999f);
            return blends ? -1 - alphaRef : alphaRef;
        }

        /// <summary>
        /// アルファから「その画素を面がどれだけ覆っているか」を出す一次式です。
        /// 影マスクはこの割合で元の値に混ざるので、縁が BVE の描いた縁とそろいます。
        /// </summary>
        private void CutoutCoverage(out float slope, out float intercept)
        {
            float knee = Math.Min(Math.Max(Settings.ReceiverAlpha, 0.001f), 0.99f);
            switch (Settings.CutoutEdge)
            {
                case CutoutEdgeMode.Hard:
                    // 傾きを大きく取ると、しきい値の前後で 0 と 1 に分かれます。縁がいちばん硬くなります。
                    slope = 4096;
                    intercept = -knee * 4096;
                    return;

                case CutoutEdgeMode.Legacy:
                    slope = 1 / (1 - knee);
                    intercept = -knee / (1 - knee);
                    return;

                default:
                    // 半透明合成の面は、その薄さがそのまま覆う割合です。
                    slope = 1;
                    intercept = 0;
                    return;
            }
        }

        /// <summary>自列車の信号で、前方 SignalRange m 以内にあって、影から外すものかどうかです。</summary>
        private bool IsSignalKeptLit(DrawRecord draw)
        {
            if (!draw.IsOwnSignal || Settings.SignalReceivesShadow) return false;
            NMatrix m = draw.ModelToCamera;
            float distance = (float)Math.Sqrt(m.M41 * m.M41 + m.M42 * m.M42 + m.M43 * m.M43);
            return distance <= Settings.SignalRange;
        }

        private static bool IsCutoutDraw(SubsetInfo subset, DrawRecord draw)
            => subset.IsCutout && (draw.AlphaRef > 0 || draw.AlphaBlend);

        /// <param name="zEnable">D3DRS_ZENABLE の値です。1 は Z バッファー、2 は W バッファーを使います。</param>
        /// <summary>受け側のシェーダーに渡す、面の向きの取り方です。0: モデルの法線、1: 三角形の向き、2: 使わない、3: 自動。</summary>
        private static float NormalModeConstant(ShadowNormalMode mode)
        {
            switch (mode)
            {
                case ShadowNormalMode.Mesh: return 0;
                case ShadowNormalMode.Geometry: return 1;
                case ShadowNormalMode.None: return 2;
                default: return 3;
            }
        }

        private static void SetCommonStates(Device device, int zEnable)
        {
            // 列挙の値は int で渡します。SlimDX の SetRenderState<T> は、呼ぶたびに値を箱に入れる (24 バイト) ためです。
            device.SetRenderState(RenderState.ZEnable, zEnable);
            device.SetRenderState(RenderState.ZFunc, (int)Compare.LessEqual);
            device.SetRenderState(RenderState.AlphaTestEnable, false);
            device.SetRenderState(RenderState.FogEnable, false);
            device.SetRenderState(RenderState.Lighting, false);
            device.SetRenderState(RenderState.StencilEnable, false);
            device.SetRenderState(RenderState.ScissorTestEnable, false);
            device.SetRenderState(RenderState.ClipPlaneEnable, 0);
            device.SetRenderState(RenderState.SrgbWriteEnable, false);
            device.SetRenderState(RenderState.FillMode, (int)FillMode.Solid);
        }

        /// <summary>
        /// BVE 本体がモデルのテクスチャを読むときのサンプラーの設定です。
        /// BVE6 は縮小も拡大も異方性フィルターで読み、ミップフィルターは設定しません (既定の NONE)。
        /// テクスチャはミップマップ付きで読み込まれますが、BVE が読むのは原寸だけです。
        /// </summary>
        private TextureFilter BveMinFilter = TextureFilter.Linear;
        private TextureFilter BveMagFilter = TextureFilter.Linear;
        private TextureFilter BveMipFilter = TextureFilter.None;
        private int BveMaxAnisotropy = 1;

        private void ReadBveSampler(Device device)
        {
            BveMinFilter = (TextureFilter)device.GetSamplerState(0, SamplerState.MinFilter);
            BveMagFilter = (TextureFilter)device.GetSamplerState(0, SamplerState.MagFilter);
            BveMipFilter = (TextureFilter)device.GetSamplerState(0, SamplerState.MipFilter);
            BveMaxAnisotropy = Math.Max(1, device.GetSamplerState(0, SamplerState.MaxAnisotropy));
        }

        /// <summary>
        /// モデルのテクスチャを、BVE 本体と同じ読み方で読ませます。
        /// どの画素が面で、どの画素が透けているかを、BVE の描いた絵とそろえるためです。
        ///
        /// ミップマップの縮小版は、抜けが原寸とずれていることがあります。新浜線の木の板 (DXT1) では、
        /// 透けているはずの部分が縮小版で埋まっていて、BVE が何も描いていない空に、板の形の影が出ていました。
        /// BVE は縮小版を読まないので、ここでも読みません。
        /// </summary>
        private void SetModelTextureSampler(Device device)
        {
            device.SetSamplerState(0, SamplerState.MinFilter, BveMinFilter);
            device.SetSamplerState(0, SamplerState.MagFilter, BveMagFilter);
            device.SetSamplerState(0, SamplerState.MipFilter, BveMipFilter);
            device.SetSamplerState(0, SamplerState.MaxAnisotropy, BveMaxAnisotropy);
            device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Wrap);
            device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Wrap);
            device.SetSamplerState(0, SamplerState.SrgbTexture, 0);
            device.SetSamplerState(0, SamplerState.MipMapLodBias, 0f);
            device.SetSamplerState(0, SamplerState.MaxMipLevel, 0);
        }

        private static void SetSampler(Device device, int sampler, TextureFilter filter, TextureAddress address)
        {
            device.SetSamplerState(sampler, SamplerState.MinFilter, filter);
            device.SetSamplerState(sampler, SamplerState.MagFilter, filter);
            device.SetSamplerState(sampler, SamplerState.MipFilter, filter == TextureFilter.Point ? TextureFilter.None : TextureFilter.Linear);
            device.SetSamplerState(sampler, SamplerState.AddressU, address);
            device.SetSamplerState(sampler, SamplerState.AddressV, address);
            device.SetSamplerState(sampler, SamplerState.SrgbTexture, 0);
            device.SetSamplerState(sampler, SamplerState.MipMapLodBias, 0f);
            device.SetSamplerState(sampler, SamplerState.MaxMipLevel, 0);
        }

        private void SetPixelConstant(Device device, int register, float x, float y, float z, float w)
        {
            Constant4[0] = x;
            Constant4[1] = y;
            Constant4[2] = z;
            Constant4[3] = w;
            device.SetPixelShaderConstant(register, Constant4);
        }

        private void EnsureResources(Device device)
        {
            if (!ReferenceEquals(device, OwnerDevice))
            {
                Dispose();
                OwnerDevice = device;
                DeviceCaps = device.Capabilities;
                DeviceSurfaces = new DeviceSurfaces(device);
                ExtraTargets = new SurfaceLease[Math.Max(0, DeviceCaps.SimultaneousRTCount - 1)];
            }

            // インスタンスで描く頂点シェーダーも、ここで作っておきます。ガラスは走っている途中で初めて描くことがあり、
            // そのフレームで作ると止まるからです (装置がインスタンスに対応していなければ、何もしません)。
            if (Caster is null)
            {
                Caster = ShaderSet.Compile(device, "ShadowCaster.hlsl");
                BeginInstancing(device, Caster);
            }
            if (GlassCaster is null)
            {
                GlassCaster = ShaderSet.Compile(device, "GlassCaster.hlsl");
                BeginInstancing(device, GlassCaster);
            }
            if (Receiver is null) Receiver = ShaderSet.Compile(device, "ShadowReceiver.hlsl");
            if (Overlay is null && Settings.ShowShadowMap) Overlay = ShaderSet.CompilePixelShader(device, "ShadowOverlay.hlsl");

            // GUIから解像度だけを変更した場合も、GPUの上限を考慮して影マップを作り直します。
            int desiredResolution = Math.Min(Settings.Resolution, Math.Min(DeviceCaps.MaxTextureWidth / CascadeCount, DeviceCaps.MaxTextureHeight));
            if (ShadowAtlas != null && (AtlasCascades != CascadeCount || Resolution != desiredResolution)) ReleaseAtlasResources(true);

            if (ShadowAtlas is null)
            {
                Capabilities caps = DeviceCaps;
                int limit = Math.Min(caps.MaxTextureWidth / CascadeCount, caps.MaxTextureHeight);
                Resolution = Math.Min(Settings.Resolution, limit);
                if (Resolution <= 0) throw new NotSupportedException("GPU のテクスチャ上限では影マップを作れません。");
                if (Resolution < Settings.Resolution)
                {
                    Log.Write($"GPU のテクスチャ上限 ({caps.MaxTextureWidth}×{caps.MaxTextureHeight}px) に合わせ、影マップの解像度を {Resolution}px にしました。");
                }

                Texture atlas = null;
                Surface surface = null;
                Surface depth = null;
                Texture glass = null;
                Surface glassSurface = null;
                Texture glassDepth = null;
                Surface glassDepthSurface = null;
                Surface glassZ = null;
                try
                {
                    atlas = new Texture(device, AtlasWidth, AtlasHeight, 1, Usage.RenderTarget, Format.R32F, Pool.Default);
                    surface = atlas.GetSurfaceLevel(0);
                    depth = Surface.CreateDepthStencil(device, AtlasWidth, AtlasHeight, Format.D24X8, MultisampleType.None, 0, true);
                    int glassWidth = GlassResolution * CascadeCount;
                    glass = new Texture(device, glassWidth, GlassResolution, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
                    glassSurface = glass.GetSurfaceLevel(0);
                    glassDepth = new Texture(device, glassWidth, GlassResolution, 1, Usage.RenderTarget, Format.R32F, Pool.Default);
                    glassDepthSurface = glassDepth.GetSurfaceLevel(0);
                    glassZ = Surface.CreateDepthStencil(device, glassWidth, GlassResolution, Format.D24X8, MultisampleType.None, 0, true);
                    ShadowAtlas = atlas;
                    ShadowSurface = surface;
                    ShadowDepth = depth;
                    AtlasCascades = CascadeCount;
                    InvalidateCascadeCache();
                    GlassAtlas = glass;
                    GlassLightSurface = glassSurface;
                    GlassDepthAtlas = glassDepth;
                    GlassDepthSurface = glassDepthSurface;
                    GlassZ = glassZ;
                    GlassDirty = true;
                    GlassShown = false;
                }
                catch
                {
                    glassZ?.Dispose();
                    glassDepthSurface?.Dispose();
                    glassDepth?.Dispose();
                    glassSurface?.Dispose();
                    glass?.Dispose();
                    depth?.Dispose();
                    surface?.Dispose();
                    atlas?.Dispose();
                    throw;
                }
            }

            if (SavedState is null) SavedState = new StateBlock(device, StateBlockType.All);

            if (Composite is null) Composite = ShaderSet.CompilePixelShader(device, "ShadowComposite.hlsl");

            using (SurfaceLease target = DeviceSurfaces.RenderTarget(0))
            {
                SurfaceDescription desc = target.Value.Description;
                if (MaskTexture is null || MaskWidth != desc.Width || MaskHeight != desc.Height
                    || MaskMultisample != desc.MultisampleType || MaskMultisampleQuality != desc.MultisampleQuality)
                {
                    Texture texture = null;
                    Surface surface = null;
                    Surface multisample = null;
                    // 明るくする倍率も持てるよう、まず 16 ビット浮動小数点で作ります。合成に対応しない GPU では 8 ビットに戻します。
                    bool brighten = SupportsBlendableFormat(device, Format.A16B16G16R16F);
                    Format maskFormat = brighten ? Format.A16B16G16R16F : Format.X8R8G8B8;
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            texture = new Texture(device, desc.Width, desc.Height, 1, Usage.RenderTarget, maskFormat, Pool.Default);
                            surface = texture.GetSurfaceLevel(0);
                            if (desc.MultisampleType != MultisampleType.None)
                            {
                                multisample = Surface.CreateRenderTarget(device, desc.Width, desc.Height, maskFormat, desc.MultisampleType, desc.MultisampleQuality, false);
                            }
                            break;
                        }
                        catch
                        {
                            multisample?.Dispose();
                            surface?.Dispose();
                            texture?.Dispose();
                            multisample = null;
                            surface = null;
                            texture = null;
                            if (!brighten || attempt > 0) throw;
                            brighten = false;
                            maskFormat = Format.X8R8G8B8;
                        }
                    }
                    ReleaseMaskResources();
                    MaskCanBrighten = brighten;
                    MaskTexture = texture;
                    MaskSurface = surface;
                    MultisampleMaskSurface = multisample;
                    MaskWidth = desc.Width;
                    MaskHeight = desc.Height;
                    MaskMultisample = desc.MultisampleType;
                    MaskMultisampleQuality = desc.MultisampleQuality;
                }
            }
        }

        /// <summary>影を重ねる前後の画面、調査用表示、影マップ、モデルの一覧を保存しながら描きます。</summary>
        private void RenderWithCapture(Device device, FrameRecorder frame, SceneState scene, Surface originalTarget, Surface originalDepth, Viewport viewport)
        {
            string directory;
            try
            {
                directory = Capture.CreateDirectory();
            }
            catch (Exception ex)
            {
                Log.Write("調査データのフォルダーを作れませんでした。", ex);
                RenderMask(device, frame.Draws, scene, Settings.DebugView, originalDepth, viewport, false);
                SetTarget(device, originalTarget, null, viewport);
                CompositeMask(device, viewport, Settings.DebugView >= 2);
                return;
            }

            bool composited = false;
            int receiverDraws = LastReceiverDraws;
            Surface copy = null;
            Surface noDepthCopy = null;
            var notes = new System.Text.StringBuilder();
            try
            {
                SurfaceDescription desc = originalTarget.Description;
                notes.AppendLine($"画面: {desc.Width}x{desc.Height}、形式 {desc.Format}、マルチサンプル {desc.MultisampleType}");
                notes.AppendLine($"テクスチャ: 判定 {ModelInfo.ScannedTextures} 件、抜き {ModelInfo.StencilTextures} 件、にじみ取り {ModelInfo.BledTextures} 件");
                notes.AppendLine($"硬く抜いた描画: 合成を切った {FrameRecorder.ClippedModels} 回、基準値だけ上げた {FrameRecorder.TestedModels} 回");
                notes.AppendLine(DescribeCoverProbe(device));
                foreach (KeyValuePair<string, int> format in ModelInfo.TextureFormats)
                {
                    notes.AppendLine($"  形式 {format.Key}: {format.Value} 件");
                }

                if (desc.MultisampleType == MultisampleType.None)
                {
                    copy = Surface.CreateRenderTarget(device, desc.Width, desc.Height, desc.Format, MultisampleType.None, 0, false);
                    device.StretchRectangle(originalTarget, copy, TextureFilter.None);
                    noDepthCopy = Surface.CreateRenderTarget(device, desc.Width, desc.Height, desc.Format, MultisampleType.None, 0, false);
                    device.StretchRectangle(originalTarget, noDepthCopy, TextureFilter.None);
                }

                DiagnosticsCapture.SaveColorSurface(device, originalTarget, Path.Combine(directory, "1_shadow_off.png"));

                RenderMask(device, frame.Draws, scene, Settings.DebugView, originalDepth, viewport, false);
                receiverDraws = LastReceiverDraws;
                RenderAmbientOcclusion(device, frame.Draws, scene, originalDepth, viewport);
                if (HasAo)
                {
                    DiagnosticsCapture.SaveColorSurface(device, AoBlurSurface, Path.Combine(directory, "7_ao.png"));
                    DiagnosticsCapture.SaveColorSurface(device, AoSurface, Path.Combine(directory, "8_ao_raw.png"));
                    // 面の向きを色で書き出してから、合成に使う AO を求め直します。
                    AoDebugNormals = true;
                    RenderAmbientOcclusion(device, frame.Draws, scene, originalDepth, viewport);
                    AoDebugNormals = false;
                    DiagnosticsCapture.SaveColorSurface(device, AoSurface, Path.Combine(directory, "9_ao_normal.png"));
                    RenderAmbientOcclusion(device, frame.Draws, scene, originalDepth, viewport);
                }
                SetTarget(device, originalTarget, null, viewport);
                CompositeMask(device, viewport, Settings.DebugView >= 2);
                composited = true;
                RenderLocalLights(device, frame.Draws, scene, originalTarget, originalDepth, viewport);
                RenderSky(device, scene, originalTarget, originalDepth, viewport);
                SetTarget(device, originalTarget, null, viewport);
                RenderGlare(device, scene, viewport);
                DiagnosticsCapture.SaveColorSurface(device, originalTarget, Path.Combine(directory, "2_shadow_on.png"));

                if (copy != null)
                {
                    // カスケードと影の判定を色で表した画面です。
                    RenderMask(device, frame.Draws, scene, 1, originalDepth, viewport, false);
                    SetTarget(device, copy, null, viewport);
                    CompositeMask(device, viewport, false);
                    DiagnosticsCapture.SaveColorSurface(device, copy, Path.Combine(directory, "3_debug_view.png"));

                    // 深度テストを行わずに描いたものです。2 で影が出ず 5 で出るなら、影は深度テストで落ちています。
                    RenderMask(device, frame.Draws, scene, Settings.DebugView, originalDepth, viewport, true);
                    SetTarget(device, noDepthCopy, null, viewport);
                    CompositeMask(device, viewport, Settings.DebugView >= 2);
                    DiagnosticsCapture.SaveColorSurface(device, noDepthCopy, Path.Combine(directory, "5_no_depth_test.png"));
                }
                else
                {
                    notes.AppendLine("マルチサンプルの画面なので、調査用表示 (3_debug_view.png) と深度テストなしの画面 (5_no_depth_test.png) は保存していません。");
                }

                // 光源から見えている割合だけを表した画面です。影マスクをそのまま保存します。
                RenderMask(device, frame.Draws, scene, 2, originalDepth, viewport, false);
                DiagnosticsCapture.SaveColorSurface(device, MaskSurface, Path.Combine(directory, "6_visibility.png"));

                DiagnosticsCapture.SaveDepthSurface(device, ShadowSurface, Path.Combine(directory, "4_shadow_map.png"), CascadeCount, out float minDepth, out int covered);
                notes.AppendLine($"影マップ: {AtlasWidth}x{AtlasHeight}、物体が写った画素 {covered} 個 ({100.0 * covered / ((double)AtlasWidth * AtlasHeight):0.##}%)、最小深度 {minDepth:0.#####}");
                if (CoverValid && CoverSurface != null)
                {
                    // 上から見た覆いの地図です (上が安定空間の +Z、明るいほど低い物、白は何も無い所)。
                    DiagnosticsCapture.SaveDepthSurface(device, CoverSurface, Path.Combine(directory, "10_cover_map.png"), 1, out float coverMin, out int coverPixels);
                    notes.AppendLine($"上から見た地図: {SkyCover.MapResolution}x{SkyCover.MapResolution}、物体が写った画素 {coverPixels} 個 ({100.0 * coverPixels / (SkyCover.MapResolution * SkyCover.MapResolution):0.##}%)、最小深度 {coverMin:0.#####}");
                }
            }
            catch (Exception ex)
            {
                notes.AppendLine("保存の途中で失敗しました: " + ex);
            }
            finally
            {
                try
                {
                    SetTarget(device, originalTarget, originalDepth, viewport);
                    LastReceiverDraws = receiverDraws;
                }
                finally
                {
                    copy?.Dispose();
                    noDepthCopy?.Dispose();
                }
            }

            if (!composited)
            {
                RenderMask(device, frame.Draws, scene, Settings.DebugView, originalDepth, viewport, false);
                SetTarget(device, originalTarget, null, viewport);
                CompositeMask(device, viewport, Settings.DebugView >= 2);
            }

            try
            {
                WriteSceneReport(Path.Combine(directory, "scene.txt"), frame, scene, notes.ToString());
                WriteDrawList(Path.Combine(directory, "draws.csv"), frame.Draws, scene);
                WriteTextureList(Path.Combine(directory, "textures.csv"));
                string summary = SafeReport(ProfileSummary);
                Log.Write($"調査データを保存しました: {directory}" + (string.IsNullOrEmpty(summary) ? string.Empty : $" ({summary})"));
            }
            catch (Exception ex)
            {
                Log.Write("調査データの書き出しに失敗しました。", ex);
            }
        }

        private void WriteSceneReport(string path, FrameRecorder frame, SceneState scene, string notes)
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine($"BveShadow 調査データ {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            text.AppendLine();
            text.AppendLine($"Model.Draw の呼び出し: 合計 {frame.TotalCalls}、記録 {frame.Draws.Count}、半透明パス {frame.TransparentPassCalls}、背景 {frame.SuppressedCalls}、未対応のモデル {frame.UnsupportedModelCalls}、PutBetween {frame.DeformedCalls} (形 {frame.DeformedShapes} 個)");
            text.AppendLine($"影マップの描画 {LastCasterDraws} 回、影の重ね描き {LastReceiverDraws} 回、高すぎて除いたモデル {LastSkippedHighCasters} 件 (上限 {Settings.CasterMaxHeight} m)");
            text.Append(notes);
            text.AppendLine();
            text.AppendLine($"投影: Near {scene.Projection.Near:0.####} m、Far {scene.Projection.Far:0.#} m、XScale {scene.Projection.XScale:0.####}、YScale {scene.Projection.YScale:0.####}、前方の符号 {scene.Projection.Forward}");
            text.AppendLine("投影行列:" + Environment.NewLine + Fmt(scene.ProjectionMatrix));
            text.AppendLine("D3D のビュー行列:" + Environment.NewLine + Fmt(scene.ViewMatrix));
            text.AppendLine("構造物のビュー行列:" + Environment.NewLine + (scene.StructureView.HasValue ? Fmt(scene.StructureView.Value) : "未取得"));
            text.AppendLine("安定空間 ← カメラ:" + Environment.NewLine + Fmt(scene.StableFromCamera));
            text.AppendLine($"ライト 0 の Direction (D3D の値): {Fmt(scene.RawLightDirection)}");
            text.AppendLine($"光源へ向かう方向 (カメラ空間): {Fmt(scene.TowardLight)}");
            text.AppendLine($"光の進む向き (安定空間): {Fmt(scene.TravelStable)}");
            text.AppendLine($"ライト Diffuse {Fmt(scene.LightDiffuse)}、Ambient {Fmt(scene.LightAmbient)}、環境光 {Fmt(scene.GlobalAmbient)}");
            text.AppendLine($"深度: {DepthModeName(scene.DepthMode)}、DEPTHBIAS {(scene.SupportsDepthBias ? "対応" : "非対応")}、SLOPESCALEDEPTHBIAS {(scene.SupportsSlopeBias ? "対応" : "非対応")}");
            text.AppendLine($"太陽のまぶしさ: {Glare.LastState}");
            text.AppendLine($"局所光 (試作): 夜の度合い {LastNightFactor:0.00}、トンネルの度合い {LastTunnelFactor:0.00} (地上らしさ {Probe.AboveGround:0.00})、光源 {LastLocalLightCount} 灯、描画 {LastLocalLightDraws} 回");
            text.AppendLine(DescribeSkyCover());
            text.AppendLine(DescribeBackgroundCue());
            if (!double.IsNaN(LastSunElevation))
            {
                text.AppendLine($"季節から求めた太陽: 高さ {LastSunElevation:0.#} 度、方位 {LastSunAzimuth:0.#} 度 (時刻 {SceneTimeHours:0.00} 時、季節 {Settings.SunSeason})");
            }
            string sun = SafeReport(SunReport);
            if (!string.IsNullOrEmpty(sun)) text.Append(sun);
            text.AppendLine($"フォグ: {(scene.FogEnabled ? $"{scene.FogStart:0.#}〜{scene.FogEnd:0.#} m" : "なし")}");
            text.AppendLine();
            string profile = SafeReport(ProfileReport);
            if (!string.IsNullOrEmpty(profile))
            {
                text.Append(profile);
                text.AppendLine();
            }
            for (int i = 0; i < CascadeCount; i++)
            {
                text.AppendLine($"カスケード {i}: 〜{Settings.CascadeDistances[i]} m、半幅 {Fits[i].HalfExtent:0.###} m、深度の長さ {Fits[i].DepthRange:0.###} m、1px {Fits[i].TexelSize(Resolution) * 100:0.###} cm");
                text.AppendLine("カメラ → 光源クリップ:" + Environment.NewLine + Fmt(Fits[i].CameraToClip));
            }
            File.WriteAllText(path, text.ToString(), System.Text.Encoding.UTF8);
        }

        /// <summary>調査の出力に添える文を求めます。失敗しても調査データの保存は続けます。</summary>
        private static string SafeReport(Func<string> report)
        {
            if (report is null) return null;
            try
            {
                return report();
            }
            catch (Exception ex)
            {
                return "路線の指定の様子を書けませんでした: " + ex.Message;
            }
        }

        private void WriteDrawList(string path, IReadOnlyList<DrawRecord> draws, SceneState scene)
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine("index,model_id,vertices,subsets,translucent_subsets,textured_subsets,min_alpha,has_normal,has_uv,cull,lighting,center_x,center_y,center_z,radius,in_view,cascades,emissive_max,zenable,zwrite,zfunc,min_y,alpha_ref,alpha_blend,cutout_subsets,own_signal,pass,name");
            float maxDistance = Settings.CascadeDistances[CascadeCount - 1];

            for (int i = 0; i < draws.Count; i++)
            {
                DrawRecord draw = draws[i];
                ModelInfo model = draw.Model;
                BoundingSphere bounds = model.LocalBounds.Transform(draw.ModelToCamera);

                int translucent = 0, textured = 0, cutout = 0;
                float minAlpha = 1, emissiveMax = 0;
                foreach (SubsetInfo subset in model.Subsets)
                {
                    if (subset.IsTranslucent) translucent++;
                    if (subset.Texture != null) textured++;
                    if (subset.IsCutout) cutout++;
                    minAlpha = Math.Min(minAlpha, subset.Alpha);
                    emissiveMax = Math.Max(emissiveMax, Math.Max(subset.Emissive.X, Math.Max(subset.Emissive.Y, subset.Emissive.Z)));
                }

                int cascades = 0;
                for (int c = 0; c < CascadeCount; c++)
                {
                    if (ShadowMath.IntersectsCascade(bounds, Fits[c])) cascades |= 1 << c;
                }

                string F(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                text.AppendLine(string.Join(",",
                    i, model.Id, model.Mesh.Disposed ? -1 : model.Mesh.VertexCount, model.Subsets.Length, translucent, textured, F(minAlpha),
                    model.HasNormal ? 1 : 0, model.HasUv ? 1 : 0, draw.CullMode, draw.Lighting ? 1 : 0,
                    F(bounds.Center.X), F(bounds.Center.Y), F(bounds.Center.Z), F(bounds.Radius),
                    ShadowMath.IntersectsView(bounds, scene.Projection, maxDistance) ? 1 : 0, cascades, F(emissiveMax),
                    draw.ZEnable, draw.ZWrite ? 1 : 0, draw.ZFunc, F(model.MinCameraHeight(draw.ModelToCamera)), F(draw.AlphaRef), draw.AlphaBlend ? 1 : 0, cutout,
                    draw.IsOwnSignal ? 1 : 0, draw.TransparentPass ? 2 : 1,
                    model.Name.Replace(',', ' ')));
            }
            File.WriteAllText(path, text.ToString(), System.Text.Encoding.UTF8);
        }

        /// <summary>D3DRS_ZENABLE の値を名前にします。</summary>
        private static string DepthModeName(int mode)
        {
            switch (mode)
            {
                case 0: return "無効";
                case 1: return "Z バッファー";
                case 2: return "W バッファー";
                default: return "不明 (" + mode + ")";
            }
        }

        private static string Fmt(NVector3 v) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.#####}, {1:0.#####}, {2:0.#####}", v.X, v.Y, v.Z);

        private static string Fmt(NMatrix m) => string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "  {0,12:0.######} {1,12:0.######} {2,12:0.######} {3,12:0.######}\n  {4,12:0.######} {5,12:0.######} {6,12:0.######} {7,12:0.######}\n  {8,12:0.######} {9,12:0.######} {10,12:0.######} {11,12:0.######}\n  {12,12:0.######} {13,12:0.######} {14,12:0.######} {15,12:0.######}",
            m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);

        private void LogFirstFrame(FrameRecorder frame, bool hasScene, SceneState scene, string reason)
        {
            if (HasLoggedFirstFrame) return;
            HasLoggedFirstFrame = true;

            string structureView = frame.StructureView.HasValue ? "取得済み" : "未取得 (カメラ空間で計算)";
            if (hasScene)
            {
                Log.Write($"最初のフレーム: 記録したモデル {frame.Draws.Count} 件、カメラの描画範囲 {scene.Projection.Near:0.###}〜{scene.Projection.Far:0.#} m、"
                    + $"光源へ向かう方向 (カメラ空間) {scene.TowardLight.X:0.###}, {scene.TowardLight.Y:0.###}, {scene.TowardLight.Z:0.###}、フォグ {(scene.FogEnabled ? $"{scene.FogStart:0.#}〜{scene.FogEnd:0.#} m" : "なし")}、構造物のビュー行列 {structureView}。");
                Log.Write($"最初のフレーム (詳細): 光の進む向き (地面に固定した座標系) {scene.TravelStable.X:0.###}, {scene.TravelStable.Y:0.###}, {scene.TravelStable.Z:0.###}、"
                    + $"D3D のビュー行列 {(scene.ViewIsIdentity ? "単位行列" : "単位行列以外")}、カメラの位置 (地面に固定した座標系) {scene.StableOffset.X:0.##}, {scene.StableOffset.Y:0.##}, {scene.StableOffset.Z:0.##}、"
                    + $"深度 {DepthModeName(scene.DepthMode)}、深度補正 {(scene.SupportsDepthBias ? "対応" : "非対応")}・傾き補正 {(scene.SupportsSlopeBias ? "対応" : "非対応")}。");
            }
            else
            {
                Log.Write($"最初のフレーム: 影を描けません。{reason} 記録したモデル {frame.Draws.Count} 件、構造物のビュー行列 {structureView}。");
            }
        }

        /// <summary>シナリオを開き直したときに、最初のフレームの記録をもう一度書き出します。</summary>
        public void ResetDiagnostics()
        {
            Glare.Reset();
            ResetCover();
            HasLoggedFirstFrame = false;
            LatchedTravel = null;
            Realigning = false;
            FrameCount = 0;
            StatsLogCount = 0;
        }

        /// <summary>約 10 秒ごとに 5 回まで、描画件数とカスケードの大きさを記録します。</summary>
        private void LogStats(FrameRecorder frame)
        {
            FrameCount++;
            if (StatsLogCount >= 5 || FrameCount % 600 != 1) return;
            StatsLogCount++;

            var extents = new string[CascadeCount];
            for (int i = 0; i < CascadeCount; i++)
            {
                extents[i] = $"半幅 {Fits[i].HalfExtent:0.#} m・1px {Fits[i].TexelSize(Resolution) * 100:0.##} cm";
            }
            Log.Write($"フレーム {FrameCount}: 記録 {frame.Draws.Count} 件、影マップの描画 {LastCasterDraws} 回、影の重ね描き {LastReceiverDraws} 回、カスケード [{string.Join(" / ", extents)}]。");
            Log.Write(DescribeFar());
        }

        private struct OverlayVertex
        {
            public Vector4 Position;
            public Vector2 TexCoord;

            public OverlayVertex(float x, float y, float u, float v)
            {
                Position = new Vector4(x - 0.5f, y - 0.5f, 0, 1);
                TexCoord = new Vector2(u, v);
            }
        }

        /// <summary>調査用: 影マップアトラスを画面の左上に表示します。</summary>
        private void RenderOverlay(Device device, Viewport viewport)
        {
            float height = Math.Min(256, viewport.Height / 3f);
            float width = Math.Min(height * CascadeCount, viewport.Width - 32f);
            float x0 = viewport.X + 16;
            float y0 = viewport.Y + 16;

            SetQuad(x0, y0, width, height, 0, 0, 1, 1);

            device.SetRenderState(RenderState.ZEnable, false);
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.CullMode, (int)Cull.None);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)(ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue));
            SetSampler(device, 0, TextureFilter.Point, TextureAddress.Clamp);
            device.SetTexture(0, ShadowAtlas);
            device.VertexShader = null;
            device.PixelShader = Overlay;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;
            device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, QuadVertices);
        }

        private void SetQuad(float x, float y, float width, float height, float u0, float v0, float u1, float v1)
        {
            QuadVertices[0] = new OverlayVertex(x, y, u0, v0);
            QuadVertices[1] = new OverlayVertex(x + width, y, u1, v0);
            QuadVertices[2] = new OverlayVertex(x, y + height, u0, v1);
            QuadVertices[3] = new OverlayVertex(x + width, y + height, u1, v1);
        }

        /// <summary>デバイスのリセット前に、D3DPOOL_DEFAULT のリソースとステートブロックを解放します。</summary>
        /// <summary>
        /// デバイスが作り直されたときに、前のデバイスで作った面を破棄せずに手放します。
        /// 失われたデバイスの面を Dispose すると、既に無い COM を解放しようとして落ちます。
        /// 解像度を変えたときなどに呼ばれます。
        /// </summary>
        public void AbandonDeviceResources() => ReleaseDeviceResources(false);

        public void ReleaseDeviceResources() => ReleaseDeviceResources(true);

        /// <summary>
        /// 前のフレームまでの、日の差さない場所の判定結果を、GPU を待たずに読める分だけ読みます。
        /// BVE がこのフレームの 3D を GPU へ積む前 (ObjectDrawer.Draw の入口) に呼びます。
        /// 読み出し (GetRenderTargetData) は、それまでに積んだ処理が終わるまで待つことがあるので、積む前に済ませます。
        /// </summary>
        /// <summary>
        /// 真なら、日の差さない場所の判定結果を、GPU を待って次のフレームで必ず読みます (調べる道具が、描くたびに同じ結果にするため)。
        /// ふだん (偽) は待たずに読める分だけ読むので、読めるフレームは GPU の進み具合で前後します。BVE では使いません。
        /// </summary>
        public bool BlockingProbeRead
        {
            get => Probe.BlockingRead;
            set => Probe.BlockingRead = value;
        }

        public void PollProbe(Device device)
        {
            Probe.Poll(device);
            // 新しい値が来たときだけ、上から見た覆いで地下とみなすかを決め直します。
            if (Probe.ReadCount == SeenProbeReads) return;
            SeenProbeReads = Probe.ReadCount;
            UpdateCoverJudge();
        }

        private void ReleaseDeviceResources(bool dispose)
        {
            Perf.Release(dispose);
            InvalidateCascadeCache();
            ReleaseSpotResources(dispose);
            if (dispose)
            {
                Glare.ReleaseDeviceResources();
                Probe.ReleaseDeviceResources();
                Bloom.ReleaseDeviceResources();
                Grade.ReleaseDeviceResources();
            }
            else
            {
                Glare.AbandonDeviceResources();
                Probe.AbandonDeviceResources();
                Bloom.AbandonDeviceResources();
                Grade.AbandonDeviceResources();
            }

            ReleaseMaskResources(dispose);
            ReleaseAtlasResources(dispose);
            ReleaseCoverResources(dispose);
            Instances.Release(dispose);
            // 装置を作り直したら、遠景の影マップを作れなかったことも、もう一度試します。
            FarUnavailable = false;
            if (dispose) SavedState?.Dispose();
            SavedState = null;
        }

        /// <summary>影マップ (いつもの・取っておく・ガラス) を手放します。次の描画で、今の設定の大きさで作り直します。</summary>
        private void ReleaseAtlasResources(bool dispose)
        {
            if (dispose)
            {
                StaticSurface?.Dispose();
                StaticAtlas?.Dispose();
                ShadowSurface?.Dispose();
                ShadowDepth?.Dispose();
                ShadowAtlas?.Dispose();
                GlassLightSurface?.Dispose();
                GlassAtlas?.Dispose();
                GlassDepthSurface?.Dispose();
                GlassDepthAtlas?.Dispose();
                GlassZ?.Dispose();
            }
            StaticSurface = null;
            StaticAtlas = null;
            StaticCacheActive = false;
            ShadowSurface = null;
            ShadowDepth = null;
            ShadowAtlas = null;
            GlassLightSurface = null;
            GlassAtlas = null;
            GlassDepthSurface = null;
            GlassDepthAtlas = null;
            GlassZ = null;
            // 遠景の影マップは、いつもの影マップの深度バッファーを借りていることがあるので、一緒に手放します。
            ReleaseFarResources(dispose);
            InvalidateCascadeCache();
            // 芯の中なら、作り直した影マップも「全部が影」に消し直します。
            CoreAtlasCleared = false;
        }

        private void ReleaseMaskResources(bool dispose = true)
        {
            ReleaseAoResources(dispose);
            if (dispose)
            {
                MultisampleMaskSurface?.Dispose();
                MaskSurface?.Dispose();
                MaskTexture?.Dispose();
            }
            MultisampleMaskSurface = null;
            MaskSurface = null;
            MaskTexture = null;
            MaskWidth = 0;
            MaskHeight = 0;
            MaskMultisample = MultisampleType.None;
            MaskMultisampleQuality = 0;
        }

        public void Dispose()
        {
            ReleaseDeviceResources();
            Caster?.Dispose();
            Caster = null;
            GlassCaster?.Dispose();
            GlassCaster = null;
            AoDepthShader?.Dispose();
            AoDepthShader = null;
            AoShader?.Dispose();
            AoShader = null;
            AoBlurShader?.Dispose();
            AoBlurShader = null;
            AoUnlitShader?.Dispose();
            AoUnlitShader = null;
            // 床下の疑似影のシェーダーも、装置を作り直したあとは前の装置のものなので作り直します。
            FakeShadowShader?.Dispose();
            FakeShadowShader = null;
            ReleaseLocalLightResources(true);
            SkyShader?.Dispose();
            SkyShader = null;
            Receiver?.Dispose();
            Receiver = null;
            Overlay?.Dispose();
            Overlay = null;
            Composite?.Dispose();
            Composite = null;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public int Int;
            [FieldOffset(0)] public float Float;
        }

        private static float IntBitsToFloat(int bits) => new FloatBits { Int = bits }.Float;

        private struct SceneState
        {
            public CameraProjection Projection;
            public NMatrix ProjectionMatrix;
            public NMatrix StableFromCamera;

            /// <summary>いまのブロックの座標系です。線路の向きとレールの高さが分かります。</summary>
            public NMatrix BlockFromCamera;
            public NMatrix LightRotation;
            public NVector3 TravelStable;
            public NMatrix ViewMatrix;
            public NMatrix? StructureView;
            public NVector3 RawLightDirection;
            public bool ViewIsIdentity;
            public NVector3 StableOffset;

            /// <summary>地面に固定した座標系が取れたかどうかです。</summary>
            public bool HasStableSpace;

            /// <summary>
            /// 距離程で変わる真北の向き (Sun{} の Fit = Local) を追って、このフレームの TravelStable に入れた北の向き [度] です。
            /// 北が距離程で変わらないとき、季節の太陽でないとき、地面に固定した座標系が無いときは NaN です (NorthDriftFree)。
            /// </summary>
            public double DriftNorth;
            public NVector3 TowardLight;

            /// <summary>BVE が自分の陰影に使った、光源へ向かう方向 (カメラ空間) です。太陽の向きの上書きや固定の前の値です。</summary>
            public NVector3 BveTowardLight;

            /// <summary>路線の光 (自列車のブロックの、暗いトンネルの扱いで弱める前の光) の空の光と直射光です。夜の度合いに使います。</summary>
            public NVector3 LightAmbient;
            public NVector3 LightDiffuse;

            /// <summary>
            /// 自列車の位置で実際に当てた光 (装置の光源 0 番) の空の光と直射光です。直射光の割合の補正、局所光の足し分の加減、
            /// 光の分からない描画の明るさの求め直しに使います。路線の指定で光を変えていなければ、路線の光と同じです。
            /// </summary>
            public NVector3 AppliedAmbient;
            public NVector3 AppliedDiffuse;
            public NVector3 GlobalAmbient;
            public int DepthMode;
            public bool SupportsDepthBias;
            public bool SupportsSlopeBias;
            public bool FogEnabled;
            public float FogStart;
            public float FogEnd;
        }
    }
}
