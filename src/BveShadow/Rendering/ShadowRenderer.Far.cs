using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;

using BoundingSphere = BveShadow.Core.BoundingSphere;

using NVector3 = System.Numerics.Vector3;

namespace BveShadow.Rendering
{
    // ---- 遠景の影マップ ----
    // いちばん奥のカスケードより遠くを、BVE の描画距離まで 1 枚の影マップで覆います。動かない物の影だけを描き、地面に固定した座標系で取っておきます。
    // - 範囲は、最後のカスケードの帯の始まり (FarShadowMath.FarStart) から、描画距離・フォグの終わり・FarShadowMax の短いほう (Dfar) までです。
    //   Dfar は 5 % を超えて変わったときだけ変え、半径は 5 % の刻みにそろえて、テクセルの格子が動かないようにします。
    // - 描き直すときは、もう 1 枚 (FarBuild) へ 4 × 4 の小さな四角ずつ、1 フレームに FarBuildDraws 回の描画まで描き、描き終えたら入れ替えます。
    //   受け手はいつも描き上がった 1 枚 (FarStatic) を引くので、描きかけの影は見えません。
    // - 描き直しは、カメラが範囲の余白を使い切る少し前 (進む速さから見積もります)、光の向きが半テクセルぶん動いたとき、
    //   描画距離やズームで要る半径が刻みを超えたときに始めます。
    // - 遅れて読み込まれたテクスチャや、ChangeAlpha で影を落とすかどうかの境をまたいだ面を持つ物は、その物がかかる小さな四角だけを描き直します
    //   (カスケードの MarkStaleCascades と同じ見分け方です)。1 枚まるごとは描き直しません。
    // - BVE が遠くに新しいブロックを描き始めると、その物がかかる小さな四角の印 (物の数とモデルの和) が変わります。
    //   2 フレーム続けて違っていたら、その四角だけを FarStatic にその場で描き直し、新しい建物にもすぐ影が付くようにします。
    // - 地面に固定した座標系 (StableAnchor) と、ほかの列車を動く物として見分けられること (CanSeparateDynamic) が要ります。無ければ使わず、ログに 1 行書きます。地下の芯では描かず、芯を出て作り直し終えてから描きます。
    // - ジャンプのあとは、描き上がった影を 0.3 秒ほどかけて濃くします。
    internal sealed partial class ShadowRenderer
    {
        /// <summary>1 フレームに遠景の影マップへ描く回数の目安です。小さな四角 1 つは途中で止めないので、少し超えることがあります。</summary>
        private const int FarBuildDraws = 64;

        /// <summary>
        /// 遠景の影マップの深度の許容差と法線方向のずらし量に掛ける割合です (カスケードは許容差 1 テクセル、ずらし量 (1 + ぼかし半径) テクセル)。
        /// 遠景のテクセルは 0.5〜1 m と粗く、カスケードと同じ量にすると、レールや柵のような低い物の影が許容差に埋もれ、ずらした分だけ影の位置もずれます。
        /// 計測 (tools/ShadowBench) で、日なたを暗くしてしまう画素が増えない範囲で小さくした値です。
        /// </summary>
        private const float FarBiasScale = 0.75f;
        private const float FarOffsetScale = 0.5f;

        /// <summary>新しいブロックのために、1 フレームにその場で描き直す小さな四角の数の上限です。</summary>
        private const int FarPatchesPerFrame = 2;

        /// <summary>ジャンプのあと、遠景の影を濃くしていく時間 [s] です。</summary>
        private const double FarFadeSeconds = 0.3;

        /// <summary>描き直しを、余白が尽きるより何フレーム前に始めるかの余裕です (描き終えるまでのフレーム数に足します)。</summary>
        private const int FarLeadFrames = 10;

        /// <summary>
        /// BVE の前の描画距離 [m] です (DrawDistanceManager.FrontDrawDistance)。ShadowExtension がフレームごとに書きます。
        /// 分からなければ NaN で、そのときは投影の奥の距離を使います。ITV などが一時的に投影を変えても、こちらは変わりません。
        /// </summary>
        public float FrontDrawDistance { get; set; } = float.NaN;

        private const int FarTileCount = FarShadowMath.SubTiles * FarShadowMath.SubTiles;

        private Texture FarStaticTexture;
        private Surface FarStaticSurface;
        private Texture FarBuildTexture;
        private Surface FarBuildSurface;

        /// <summary>遠景の影マップを描くときの深度バッファーです。いつもの影マップの物が十分大きければそれを借り、そうでなければ自分で作ります (FarOwnsDepth)。</summary>
        private Surface FarDepth;
        private bool FarOwnsDepth;

        /// <summary>遠景の影マップの解像度 [px] (4 の倍数) です。作っていなければ 0 です。</summary>
        private int FarSize;

        /// <summary>遠景の影マップを作れなかったかどうかです。装置を作り直すまで使いません。</summary>
        private bool FarUnavailable;
        private bool FarLoggedNoAnchor;
        private bool FarLoggedNoSeparation;

        /// <summary>このフレームで、受け手を Dfar まで描き、影の奥の薄め方を Dfar に合わせるかどうかです。</summary>
        private bool FarActive;

        /// <summary>このフレームの遠景の影マップの奥の距離 (Dfar) [m] と、混ぜ始める距離 [m] です。</summary>
        private float FarDistance;
        private float FarBandStart;

        /// <summary>Dfar を 5 % の幅で保った値です (FarShadowMath.KeepDistance)。</summary>
        private float FarKeptDistance;

        /// <summary>Dfar が BVE の描画距離かフォグの終わりで決まったかどうかです (FarShadowMax や FarShadow の距離ではなく)。</summary>
        private bool FarSceneEdge;

        // 描き上がった遠景の影マップの位置合わせ (地面に固定した座標系) と、いまのカメラから見た物です。
        private CascadeFit FarFit;
        private CascadeFit FarFitNow;
        private bool FarValid;
        private float FarRadius;
        private NVector3 FarTravel;

        /// <summary>遠景の影マップを描いたときの北の向き [度] (SceneState.DriftNorth) です。</summary>
        private double FarNorth = double.NaN;

        // 描きかけの物です。
        private bool FarBuilding;
        private CascadeFit FarBuildFit;
        private float FarBuildRadius;
        private NVector3 FarBuildTravel;
        private double FarBuildNorth = double.NaN;
        private int FarBuildNext;
        private int FarBuildFrames;

        /// <summary>前に 1 枚を描き上げるのにかかったフレーム数です。描き直しを始める時機の見積もりに使います。</summary>
        private int LastFarBuildFrames = FarTileCount;

        // 範囲の中心の動き (地面に固定した座標系、1 フレームあたり) です。
        private NVector3 FarCenterStable;
        private NVector3 FarVelocity;
        private bool FarTracked;

        // 前に見た、遅れて読み込まれたテクスチャの数と、ChangeAlpha で境をまたいだ数です。増えたら、変わった物がかかる小さな四角だけに印を付けます。
        private int SeenFarTextures = -1;
        private int SeenFarAlphas = -1;

        /// <summary>描き上がった 1 枚 (FarStatic) で、テクスチャやアルファが変わった物がかかるので描き直す小さな四角です。</summary>
        private readonly bool[] FarTileStale = new bool[FarTileCount];

        /// <summary>描きかけの 1 枚で、描いたあとに変わった物がかかる小さな四角です。入れ替えるときに FarTileStale へ移します。</summary>
        private readonly bool[] FarBuildStale = new bool[FarTileCount];

        // 小さな四角ごとの印です。描いたときの印 (Drawn)、前のフレームの印 (Previous)、このフレームの印 (count と sum) です。
        private readonly int[] FarDrawnCount = new int[FarTileCount];
        private readonly int[] FarDrawnSum = new int[FarTileCount];
        private readonly int[] FarPreviousCount = new int[FarTileCount];
        private readonly int[] FarPreviousSum = new int[FarTileCount];
        private readonly int[] FarSignatureCount = new int[FarTileCount];
        private readonly int[] FarSignatureSum = new int[FarTileCount];
        private readonly int[] FarBuildDrawnCount = new int[FarTileCount];
        private readonly int[] FarBuildDrawnSum = new int[FarTileCount];
        private int FarCheckFrame;

        // ジャンプのあとに濃くしていく所です。
        private bool FarFading;
        private long FarFadeStart;
        private float FarFade = 1;

        // 調査用の数です (LogStats が 1 行にまとめ、書いたら 0 に戻します)。
        private int FarRebuildsSinceLog;
        private int FarPatchesSinceLog;
        private int FarDrawsSinceLog;

        /// <summary>直前のフレームで遠景の影マップへ描いた回数です (描き直しの四角と、その場で描き直した四角の合計)。</summary>
        public int LastFarDraws { get; private set; }

        /// <summary>直前のフレームで、まとめて描いた受け手の置き場所の数と描画の回数です。</summary>
        public int LastFarReceiverInstances { get; private set; }
        public int LastFarReceiverDraws { get; private set; }

        /// <summary>遠景の影マップを捨て、次に使うときに描き直します。</summary>
        private void InvalidateFar()
        {
            FarValid = false;
            FarBuilding = false;
            FarRedrawPending = false;
            FarTracked = false;
            FarRadius = 0;
            Array.Clear(FarTileStale, 0, FarTileCount);
            Array.Clear(FarBuildStale, 0, FarTileCount);
        }

        /// <summary>設定を変えたので、描き上がった 1 枚 (FarStatic) を出したまま、次に描けるフレームで描き直しを始めるかどうかです。</summary>
        private bool FarRedrawPending;

        /// <summary>
        /// 遠景の影マップを、今の 1 枚 (FarStatic) を出したまま描き直します (もう 1 枚へ描き、描き終えたら入れ替えます)。
        /// 描き上がった 1 枚が無ければ、捨てて描き直すのと同じです。
        /// </summary>
        private void RequestFarRedraw()
        {
            if (FarValid) FarRedrawPending = true;
            else InvalidateFar();
        }

        /// <summary>
        /// このフレームで受け手が遠景の影マップを引くかどうかです。描き上がるまでの間と地下の芯では偽で、そのときは今までどおり、
        /// 受け手を最後のカスケードまで描き、影を最後のカスケードの手前で薄めます。
        /// </summary>
        private bool FarSampling => FarActive && FarValid && !InSunlessCore;

        /// <summary>
        /// このフレームの遠景の影マップの範囲を決め、描き直しを始めるかどうかを決めます。カスケードの位置合わせのあとに呼びます。
        /// 装置への書き込みはしません (描くのは <see cref="RenderFar"/> です)。
        /// </summary>
        private void UpdateFar(Device device, in SceneState scene, bool core, bool resuming, bool anchored)
        {
            FarActive = false;
            LastFarDraws = 0;
            if (!Settings.FarShadowEnabled || FarUnavailable)
            {
                if (FarValid || FarBuilding) InvalidateFar();
                return;
            }
            if (!anchored)
            {
                if (!FarLoggedNoAnchor)
                {
                    FarLoggedNoAnchor = true;
                    Log.Write("地面に固定した座標系が取れない (StableAnchor = false か、原点から遠すぎる) ので、遠景の影マップ (FarShadow) を使いません。影は最後のカスケードまでです。");
                }
                if (FarValid || FarBuilding) InvalidateFar();
                return;
            }
            if (!CanSeparateDynamic)
            {
                // ほかの列車を見分けられないと、走る列車が動かない物として焼き付き、通り過ぎたあとも影が残ります (取っておくカスケードと同じ条件です)。
                if (!FarLoggedNoSeparation)
                {
                    FarLoggedNoSeparation = true;
                    Log.Write("ほかの列車を動く物として見分けられないので、遠景の影マップ (FarShadow) を使いません。影は最後のカスケードまでです。");
                }
                if (FarValid || FarBuilding) InvalidateFar();
                return;
            }

            IReadOnlyList<float> cascades = Settings.CascadeDistances;
            float lastNear = cascades[cascades.Count - 1];
            float front = FrontDrawDistance > 0 && !float.IsInfinity(FrontDrawDistance) ? FrontDrawDistance : scene.Projection.Far;
            float sceneLimit = front;
            if (scene.FogEnabled && scene.FogEnd > 0) sceneLimit = Math.Min(sceneLimit, scene.FogEnd);
            float settingLimit = Settings.FarShadowMax;
            if (Settings.FarShadowDistance > 0) settingLimit = Math.Min(settingLimit, Settings.FarShadowDistance);
            float wanted = Math.Min(sceneLimit, settingLimit);
            // 奥が描画距離かフォグの終わりで決まるときは、奥で薄める長さを短くします (FarShadowMath.FadeLength)。
            FarSceneEdge = sceneLimit <= settingLimit;
            FarKeptDistance = FarShadowMath.KeepDistance(FarKeptDistance, wanted);
            float distance = FarKeptDistance;
            // 最後のカスケードより少ししか遠くないなら、遠景の影マップは要りません。
            if (!(distance > lastNear * 1.05f)) return;
            if (!EnsureFarResources(device)) return;

            FarActive = true;
            FarDistance = distance;
            FarBandStart = FarShadowMath.FarStart(cascades, Settings.CascadeBlend);

            // 地下の芯では描きません。芯を出て、近いカスケードを作り直し終えてから描きます。
            if (core)
            {
                if (FarValid || FarBuilding) InvalidateFar();
                return;
            }
            if (resuming) return;

            // 遠景の影マップへ混ぜる帯は、カメラからのまっすぐな距離で始まるので、画面の隅のその距離の画素 (視線の向きにはもっと手前) も入るようにします。
            float farNear = FarBandStart * CascadeBands.MinForwardRatio(scene.Projection);
            BoundingSphere sphere = FarShadowMath.FarSphere(scene.Projection, Math.Max(farNear, scene.Projection.Near), distance);
            NVector3 center = NVector3.Transform(sphere.Center, scene.StableFromCamera);
            if (FarTracked)
            {
                NVector3 step = center - FarCenterStable;
                FarVelocity = step.LengthSquared() > MaxSliceStep * MaxSliceStep || !IsFiniteVector(step) ? NVector3.Zero : (FarVelocity + step) * 0.5f;
            }
            else
            {
                FarVelocity = NVector3.Zero;
            }
            FarCenterStable = center;
            FarTracked = true;

            float required = sphere.Radius * Settings.FarCacheMargin;
            float radius = FarShadowMath.KeepRadius(FarBuilding ? FarBuildRadius : FarRadius, required);
            bool start = false;
            if (FarBuilding)
            {
                // 描いている間にズームや描画距離で要る半径が変わったら、描き直しをやり直します。
                if (radius != FarBuildRadius || FarRedrawPending) start = true;
            }
            else if (!FarValid || radius != FarRadius || FarRedrawPending)
            {
                start = true;
            }
            else if (LightMovedBeyond(FarTravel, NorthDriftFree(scene, FarNorth), FarLightTolerance(scene)))
            {
                start = true;
            }
            else
            {
                // 余白が、描き終えるまでのフレーム数 + 余裕のぶん進む量より少なくなったら、先に描き始めます。
                float slack = ShadowMath.CoverSlack(FarFit, center, sphere.Radius, FarSize, 2, Settings.CasterBackDistance);
                float speed = FarVelocity.Length();
                if (slack < speed * (LastFarBuildFrames + FarLeadFrames)) start = true;
            }

            if (start)
            {
                var fitSphere = new BoundingSphere(sphere.Center, radius);
                NVector3 lead = ShadowMath.FitLead(FarVelocity, scene.LightRotation, sphere.Radius, radius, FitLeadFrames * 4);
                FarBuildFit = ShadowMath.FitCascade(fitSphere, lead, scene.StableFromCamera, scene.LightRotation, FarSize, Settings.CasterBackDistance, 1, SeenOrigin);
                FarBuildRadius = radius;
                FarBuildTravel = scene.TravelStable;
                FarBuildNorth = scene.DriftNorth;
                FarBuildNext = 0;
                FarBuildFrames = 0;
                Array.Clear(FarBuildStale, 0, FarTileCount);
                FarBuilding = true;
                FarRedrawPending = false;
                FarRebuildsSinceLog++;
            }

            if (FarValid) FarFitNow = FarFit.Rebase(scene.StableFromCamera);
        }

        /// <summary>遠景の影マップを使い続けてよい光の向きのずれ [rad] です。カスケードと同じ考え (影の先のずれが半テクセル) で、遠景のテクセルで決めます。</summary>
        private float FarLightTolerance(in SceneState scene)
        {
            const float CasterHeight = 15f;
            float sinElevation = Math.Max(0.1f, -scene.TravelStable.Y);
            float lengthScale = CasterHeight / (sinElevation * sinElevation);
            float texel = FarFit.TexelSize(FarSize);
            return Math.Min(0.5f * texel / lengthScale, 0.5f * (float)Math.PI / 180);
        }

        /// <summary>
        /// 遠景の影マップを描きます (描き直しの続きと、新しいブロックのための小さな四角の描き直し)。影マップの工程の最後に呼びます。
        /// </summary>
        private void RenderFar(Device device, IReadOnlyList<DrawRecord> draws, in SceneState scene)
        {
            if (!FarActive || !(FarValid || FarBuilding)) return;

            // 描く先にする面を、受け手のサンプラーから外しておきます。
            device.SetTexture(5, null);
            device.SetRenderState(RenderState.ZEnable, 1);
            device.SetRenderState(RenderState.ZWriteEnable, true);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.BlendOperation, (int)BlendOperation.Add);
            device.SetRenderState(RenderState.CullMode, (int)Cull.None);
            device.SetRenderState(RenderState.ColorWriteEnable, (int)ColorWriteEnable.Red);

            int drawCount = 0;
            CascadeFit build = FarBuilding ? FarBuildFit.Rebase(scene.StableFromCamera) : default(CascadeFit);
            MarkStaleFarTiles(draws, in build);

            // 1. 新しく描かれ始めたブロック (や、描かれなくなったブロック) のある小さな四角を、描き上がった 1 枚にその場で描き直します。
            // 印は 4 フレームに 1 回だけ求めます (記録を全部見るので)。2 回続けて同じ違いが出た四角を描き直すので、新しいブロックには 4〜8 フレームで影が付きます。
            // テクスチャやアルファが変わった物のかかる四角 (FarTileStale) は、印を求めないフレームでも描き直します。
            if (FarValid)
            {
                bool check = (++FarCheckFrame & 3) == 0;
                if (check) ComputeFarSignatures(draws, in FarFitNow);
                int patches = 0;
                bool targetSet = false;
                for (int k = 0; k < FarTileCount; k++)
                {
                    bool redraw = FarTileStale[k];
                    if (check)
                    {
                        bool changed = FarSignatureCount[k] != FarDrawnCount[k] || FarSignatureSum[k] != FarDrawnSum[k];
                        bool steady = FarSignatureCount[k] == FarPreviousCount[k] && FarSignatureSum[k] == FarPreviousSum[k];
                        FarPreviousCount[k] = FarSignatureCount[k];
                        FarPreviousSum[k] = FarSignatureSum[k];
                        redraw |= changed && steady;
                    }
                    if (!redraw || patches >= FarPatchesPerFrame) continue;
                    if (!targetSet)
                    {
                        SetTarget(device, FarStaticSurface, FarDepth, new Viewport(0, 0, FarSize, FarSize, 0, 1));
                        targetSet = true;
                    }
                    DrawFarTile(device, draws, in FarFitNow, k, ref drawCount);
                    FarTileStale[k] = false;
                    if (check)
                    {
                        FarDrawnCount[k] = FarSignatureCount[k];
                        FarDrawnSum[k] = FarSignatureSum[k];
                    }
                    patches++;
                    FarPatchesSinceLog++;
                }
            }

            // 2. 描き直しの続きを、もう 1 枚へ描きます。描き終えたら入れ替えます。
            if (FarBuilding)
            {
                if (FarBuildNext == 0)
                {
                    // 描き始めのフレームの印を、描いた印として持ちます。描いている間に変わった四角は、入れ替えたあとにその場で描き直します。
                    ComputeFarSignatures(draws, in build);
                    Array.Copy(FarSignatureCount, FarBuildDrawnCount, FarTileCount);
                    Array.Copy(FarSignatureSum, FarBuildDrawnSum, FarTileCount);
                }
                SetTarget(device, FarBuildSurface, FarDepth, new Viewport(0, 0, FarSize, FarSize, 0, 1));
                int budgetStart = drawCount;
                do
                {
                    int k = FarBuildNext;
                    DrawFarTile(device, draws, in build, k, ref drawCount);
                    FarBuildNext++;
                }
                while (FarBuildNext < FarTileCount && drawCount - budgetStart < FarBuildDraws);
                FarBuildFrames++;

                if (FarBuildNext >= FarTileCount) FinishFarBuild(in scene);
            }

            LastFarDraws = drawCount;
            FarDrawsSinceLog += drawCount;
        }

        /// <summary>描き終えた 1 枚を、受け手が引く側と入れ替えます。</summary>
        private void FinishFarBuild(in SceneState scene)
        {
            Texture texture = FarStaticTexture;
            Surface surface = FarStaticSurface;
            FarStaticTexture = FarBuildTexture;
            FarStaticSurface = FarBuildSurface;
            FarBuildTexture = texture;
            FarBuildSurface = surface;

            bool fresh = !FarValid;
            FarFit = FarBuildFit;
            FarRadius = FarBuildRadius;
            FarTravel = FarBuildTravel;
            FarNorth = FarBuildNorth;
            FarValid = true;
            FarBuilding = false;
            FarFitNow = FarFit.Rebase(scene.StableFromCamera);
            LastFarBuildFrames = Math.Max(1, FarBuildFrames);
            Array.Copy(FarBuildDrawnCount, FarDrawnCount, FarTileCount);
            Array.Copy(FarBuildDrawnSum, FarDrawnSum, FarTileCount);
            Array.Copy(FarBuildDrawnCount, FarPreviousCount, FarTileCount);
            Array.Copy(FarBuildDrawnSum, FarPreviousSum, FarTileCount);
            // 描いたあとに変わった物がかかる四角を、入れ替えた 1 枚でその場で描き直します。
            Array.Copy(FarBuildStale, FarTileStale, FarTileCount);
            Array.Clear(FarBuildStale, 0, FarTileCount);

            // 遠景の影が無かった所 (ジャンプのあとなど) へ出すときは、少しずつ濃くします。
            if (fresh)
            {
                FarFading = true;
                FarFadeStart = RenderClockTicks();
                FarFade = 0;
            }
        }

        /// <summary>受け手に渡す、遠景の影の効き (0〜1) を求めます。ジャンプのあとは 0.3 秒ほどで 1 になります。</summary>
        private float UpdateFarFade()
        {
            if (!FarFading) return FarFade = 1;
            double seconds = (RenderClockTicks() - FarFadeStart) / (double)Stopwatch.Frequency;
            float t = (float)Math.Min(1, Math.Max(0, seconds / FarFadeSeconds));
            if (t >= 1) FarFading = false;
            return FarFade = t;
        }

        /// <summary>小さな四角 k (横 k % 4、縦 k / 4) へ、動かない物の影を描きます。いま設定してある描画先へ描きます。</summary>
        private void DrawFarTile(Device device, IReadOnlyList<DrawRecord> draws, in CascadeFit fit, int k, ref int drawCount)
        {
            int tiles = FarShadowMath.SubTiles;
            int size = FarSize / tiles;
            int i = k % tiles;
            int j = k / tiles;
            CascadeFit tile = FarShadowMath.SubTileFit(in fit, i, j, tiles);
            device.Viewport = new Viewport(i * size, j * size, size, size, 0, 1);
            device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 1, 1, 1), 1, 0);
            int skipped = 0;
            DrawCasterRecords(device, draws, tile, CasterSet.Static, ref drawCount, ref skipped, size);
        }

        /// <summary>
        /// 前のフレームのあとで遅れて読み込まれたテクスチャを持つモデル (ModelInfo.ResolvedStamp) や、ChangeAlpha で影を落とすかどうかの境を
        /// またいだ面を持つモデルの記録を探し、その包み球がかかる小さな四角に印を付けます (カスケードの MarkStaleCascades と同じ見分け方です)。
        /// 描き上がった 1 枚には FarTileStale を、描きかけの 1 枚には、もう描いた四角だけに FarBuildStale を付けます (まだ描いていない四角は新しい形で描きます)。
        /// テクスチャもアルファも変わっていないフレームでは、記録を見ません。
        /// </summary>
        private void MarkStaleFarTiles(IReadOnlyList<DrawRecord> draws, in CascadeFit build)
        {
            int textures = ModelInfo.TexturesResolved;
            int alphas = MaterialOverrides.AlphaCrossings;
            bool texturesChanged = textures != SeenFarTextures;
            bool alphasChanged = alphas != SeenFarAlphas;
            int texturesSince = SeenFarTextures;
            int alphaSince = SeenFarAlphas;
            SeenFarTextures = textures;
            SeenFarAlphas = alphas;
            if (!texturesChanged && !alphasChanged) return;
            bool markStatic = FarValid;
            bool markBuild = FarBuilding && FarBuildNext > 0;
            if (!markStatic && !markBuild) return;

            int tiles = FarShadowMath.SubTiles;
            var staticCull = markStatic ? new SubTileCull(in FarFitNow, tiles) : default(SubTileCull);
            var buildCull = markBuild ? new SubTileCull(in build, tiles) : default(SubTileCull);
            DrawRecord[] records = FrameRecords;
            int count = draws.Count;
            for (int r = 0; r < count; r++)
            {
                if ((RecordBits[r] & (RecordTransparent | RecordSignalGlare | RecordDynamic)) != 0) continue;
                ModelInfo model = records[r].Model;
                bool changed = texturesChanged && model.ResolvedStamp > texturesSince || alphasChanged && model.AlphaCrossedSince(alphaSince);
                if (!changed) continue;
                BoundingSphere bounds = DrawBounds[r];
                int x0, y0, x1, y1;
                if (markStatic && staticCull.Range(in bounds, out x0, out y0, out x1, out y1)) MarkFarTiles(FarTileStale, x0, y0, x1, y1, FarTileCount);
                if (markBuild && buildCull.Range(in bounds, out x0, out y0, out x1, out y1)) MarkFarTiles(FarBuildStale, x0, y0, x1, y1, FarBuildNext);
            }
        }

        /// <summary>横 x0〜x1、縦 y0〜y1 の小さな四角のうち、番号が limit より小さい物に印を付けます。</summary>
        private static void MarkFarTiles(bool[] stale, int x0, int y0, int x1, int y1, int limit)
        {
            int tiles = FarShadowMath.SubTiles;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int k = y * tiles + x;
                    if (k < limit) stale[k] = true;
                }
            }
        }

        /// <summary>
        /// 小さな四角ごとの印 (かかる物の数と、モデルの番号の和) を求めます。遠景の影マップに描く物 (動かない物で、1 テクセルより大きい物) だけを数えます。
        /// 物の包み球がかかる四角すべてに数えます。モデルの番号は、モデルの物ごとに決まる値 (RuntimeHelpers.GetHashCode) です。
        /// </summary>
        private void ComputeFarSignatures(IReadOnlyList<DrawRecord> draws, in CascadeFit fit)
        {
            Array.Clear(FarSignatureCount, 0, FarTileCount);
            Array.Clear(FarSignatureSum, 0, FarTileCount);
            float minRadius = fit.TexelSize(FarSize) * 0.75f;
            int tiles = FarShadowMath.SubTiles;
            var cull = new SubTileCull(in fit, tiles);
            DrawRecord[] records = FrameRecords;
            int count = draws.Count;
            for (int r = 0; r < count; r++)
            {
                if ((RecordBits[r] & (RecordTransparent | RecordSignalGlare | RecordDynamic)) != 0) continue;
                BoundingSphere bounds = DrawBounds[r];
                if (bounds.Radius < minRadius) continue;
                ModelInfo model = records[r].Model;
                if (!model.CanCast) continue;
                if (!cull.Range(in bounds, out int x0, out int y0, out int x1, out int y1)) continue;
                int id = RuntimeHelpers.GetHashCode(model);
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        int k = y * tiles + x;
                        FarSignatureCount[k]++;
                        FarSignatureSum[k] = unchecked(FarSignatureSum[k] + id);
                    }
                }
            }
        }

        /// <summary>
        /// 受け手のシェーダーへ、遠景の影マップの値 (c38〜c43) を送り、影の奥を薄める範囲と、奥で薄める方式 (c32.y) を返します。
        /// 遠景の影マップを引かないとき (描き上がるまでの間や地下の芯) は、引かない値を送り、今までどおり最後のカスケードの奥で薄めます。
        /// 描き上がって引き始めるときは、薄める範囲を、遠景の影を濃くしていくのと同じだけ (FarFade) 最後のカスケードの奥から Dfar へ寄せます。
        /// 範囲だけを先に Dfar へ移すと、最後のカスケードの奥で影が線で切れ、その奥が明るく抜けます。
        /// </summary>
        private void UploadFarConstants(Device device, int count, out float fadeStart, out float fadeEnd, out float fadeMode)
        {
            float lastNear = Settings.CascadeDistances[count - 1];
            bool sample = FarSampling;
            fadeEnd = lastNear;
            fadeStart = fadeEnd * (1 - Settings.FadeRange);
            fadeMode = 0;

            float fade = UpdateFarFade();
            if (sample)
            {
                // 遠景の影マップの範囲 (最後のカスケードの奥から Dfar まで) のうち、奥の FadeRange の割合で薄めます。
                // Dfar が描画距離かフォグの終わりなら、その奥に物は無いので 50 m までにします。
                float farEnd = FarDistance;
                float farStart = FarDistance - FarShadowMath.FadeLength(FarDistance, lastNear, Settings.FadeRange, FarSceneEdge);
                fadeEnd += (farEnd - fadeEnd) * fade;
                fadeStart += (farStart - fadeStart) * fade;
                // 奥で落ちた影だけを薄める方式 (2) へは、濃くし終えてから切り替えます。そのときは薄める範囲がもう Dfar の手前にあるので、
                // 切り替わるのは奥の数十 m だけです。シェーダーは c32.y の値で作り分けられることがあるので、途中の値は送りません。
                fadeMode = fade >= 1 && FarSceneEdge ? 2 : 1;
            }

            if (sample)
            {
                CascadeFit fit = FarFitNow;
                device.SetPixelShaderConstant(38, MatrixConvert.ToSlimDX(fit.CameraToClip * ShadowMath.ClipToAtlas(0, 1)));
                float texel = fit.TexelSize(FarSize);
                SetPixelConstant(device, 42, FarBandStart, lastNear, FarSize, fade);
                // 深度の許容差は、最後のカスケードの中でこの値 (x × z [m]) まで少しずつ寄せます (シェーダーが求めます)。
                SetPixelConstant(device, 43, Settings.DepthBiasTexels * texel * FarBiasScale / fit.DepthRange, Settings.NormalOffset * texel * FarOffsetScale, fit.DepthRange, 1);
            }
            else
            {
                SetPixelConstant(device, 42, 1e9f, 1e9f, 1, 0);
                SetPixelConstant(device, 43, 0, 0, 1, 0);
            }
        }

        /// <summary>遠景の影マップの面を用意します。用意できなければ偽を返し (ログは 1 回)、遠景の影マップを使いません。</summary>
        private bool EnsureFarResources(Device device)
        {
            if (FarUnavailable) return false;
            if (ShadowDepth is null) return false;
            int size = Math.Min(Settings.FarResolution, Math.Min(DeviceCaps.MaxTextureWidth, DeviceCaps.MaxTextureHeight));
            size -= size % FarShadowMath.SubTiles;
            if (FarStaticTexture != null && FarSize == size) return true;
            ReleaseFarResources(true);

            Texture staticTexture = null, buildTexture = null;
            Surface staticSurface = null, buildSurface = null, depth = null;
            try
            {
                staticTexture = new Texture(device, size, size, 1, Usage.RenderTarget, Format.R32F, Pool.Default);
                staticSurface = staticTexture.GetSurfaceLevel(0);
                buildTexture = new Texture(device, size, size, 1, Usage.RenderTarget, Format.R32F, Pool.Default);
                buildSurface = buildTexture.GetSurfaceLevel(0);
                // いつもの影マップの深度バッファーが十分大きければ借ります。影マップの工程の最後に描くので、カスケードの描画とは重なりません。
                bool borrow = AtlasWidth >= size && AtlasHeight >= size;
                if (!borrow) depth = Surface.CreateDepthStencil(device, size, size, Format.D24X8, MultisampleType.None, 0, true);
                FarStaticTexture = staticTexture;
                FarStaticSurface = staticSurface;
                FarBuildTexture = buildTexture;
                FarBuildSurface = buildSurface;
                FarDepth = borrow ? ShadowDepth : depth;
                FarOwnsDepth = !borrow;
                FarSize = size;
                InvalidateFar();
                return true;
            }
            catch (SlimDXException ex)
            {
                depth?.Dispose();
                buildSurface?.Dispose();
                buildTexture?.Dispose();
                staticSurface?.Dispose();
                staticTexture?.Dispose();
                FarUnavailable = true;
                Log.Write($"遠景の影マップ ({size}×{size}px) を作れないので、影は最後のカスケードまでにします: " + ex.Message);
                return false;
            }
        }

        /// <summary>遠景の影マップの面を手放します。影マップと一緒に、装置を失ったときと作り直すときに呼びます。</summary>
        private void ReleaseFarResources(bool dispose)
        {
            if (dispose)
            {
                FarStaticSurface?.Dispose();
                FarStaticTexture?.Dispose();
                FarBuildSurface?.Dispose();
                FarBuildTexture?.Dispose();
                if (FarOwnsDepth) FarDepth?.Dispose();
            }
            FarStaticSurface = null;
            FarStaticTexture = null;
            FarBuildSurface = null;
            FarBuildTexture = null;
            FarDepth = null;
            FarOwnsDepth = false;
            FarSize = 0;
            InvalidateFar();
        }

        /// <summary>LogStats に添える、遠景の影マップの 1 行です。数えた値は 0 に戻します。</summary>
        private string DescribeFar()
        {
            string text;
            if (!Settings.FarShadowEnabled) text = "遠景の影マップ: 使いません (FarShadow = off)。";
            else if (!FarActive) text = "遠景の影マップ: このフレームは使っていません。";
            else
            {
                text = $"遠景の影マップ: 奥 {FarDistance:0} m (混ぜ始め {FarBandStart:0} m)、"
                    + (FarValid ? $"半幅 {FarFit.HalfExtent:0} m・1px {FarFit.TexelSize(FarSize) * 100:0} cm" : "まだ描いていません")
                    + $"、この間の描き直し {FarRebuildsSinceLog} 回・新しいブロックの四角 {FarPatchesSinceLog} 回・描画 {FarDrawsSinceLog} 回"
                    + $"、まとめた受け手 {LastFarReceiverInstances} か所を {LastFarReceiverDraws} 回で描画。";
            }
            FarRebuildsSinceLog = 0;
            FarPatchesSinceLog = 0;
            FarDrawsSinceLog = 0;
            return text;
        }
    }
}
