using System;
using System.Runtime.CompilerServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveTypes.ClassWrappers;
using FastMember;
using TypeWrapping;
using ObjectiveHarmonyPatch;

using BveShadow.Core;
using BveShadow.Core.Profile;

using NVector3 = System.Numerics.Vector3;

namespace BveShadow
{
    /// <summary>
    /// 路線の光をブロックごとに求めて当てる部分です (仕様 6.7)。
    /// - フレームの描き始め (UpdateFrameLight): 自列車の距離程で、地下と駅の度合い・暗さ・影と AO とまぶしさの濃さ・画面の色を決め (TrainFrame)、
    ///   ブロックの光を作るための値 (BlockLightParams) と、光の向きの決め方 (自列車の値) を詰めます。
    /// - ブロックごと (OnBlockLightApplied): BVE が MapLight.Apply で光源 0 番を設定した直後に、そのブロックの距離程で光の色を求め直して設定します。
    ///   描く物の記録には、実際に当てた光を残します。信号を描く間は「弱める前の光」に戻します。
    /// - ほかの列車 (OnTrainDrawing): その列車の距離程で光を求めて描かせます。
    /// - 描画の前 (OnObjectDrawerDrawn): 装置の光を自列車のブロックの光に戻し、その「弱める前の光」を路線の光として渡します。
    /// 路線の指定 (区間の表) が無いときは、どのブロックにも自列車の値で同じ光を作り、今までと同じ光になります
    /// (利用者が天候を選んでいるときに、地下で天候の分を外すことだけが変わります)。この経路は確保しません。
    /// </summary>
    internal sealed partial class ShadowExtension
    {
        /// <summary>ブロックの長さ [m] です。BVE のストラクチャーは 25 m ごとのブロックにまとめて置かれます。</summary>
        private const double BlockLength = 25;

        /// <summary>このフレームの、自列車の位置の値です。</summary>
        private TrainFrame FrameValues;

        /// <summary>このフレームの、ブロックの光を作るための値です。</summary>
        private BlockLightParams LightParams = BlockLightParams.Neutral;

        /// <summary>自列車の距離程の、光に使う区間の値です。ブロックごとに求めないときは、全部のブロックにこれを使います。</summary>
        private BlockLightSample TrainLightSample = BlockLightSample.Outside(0f);

        /// <summary>ブロックごとの光を求める作業用です。</summary>
        private BlockLightSample BlockSample = BlockLightSample.Outside(0f);

        /// <summary>このフレームの SunProbe の判定 smoothstep(0.1, 0.6, SunProbe) です。</summary>
        private float FrameProbeAbove = 1f;

        /// <summary>このフレームで、ブロックごとに光を求めるかどうかです (路線の指定の区間の表に、光を変える値があるとき)。</summary>
        private bool PerBlockLight;

        /// <summary>このフレームで、時刻による変化を使うかどうかと、光の向きを季節と時刻の太陽にそろえるかどうかです (自列車の値で決めます)。</summary>
        private bool CycleActive;
        private bool UseSunDirection;

        /// <summary>自列車の距離程 [m] と、自列車のいるブロックの番号と起点の距離程 [m] です。フレームの描き始めに読みます。</summary>
        private double TrainLocation = double.NaN;
        private int TrainBlockIndex = -1;
        private double TrainBlockOrigin = double.NaN;

        /// <summary>ブロックの長さが 25 m に合っているかどうかです。合わなければ、画面全体を自列車の値にします。</summary>
        private bool BlockLengthOk = true;
        private int CheckedBlockIndex = -1;
        private double CheckedBlockOrigin;

        /// <summary>いま描いているブロックの番号です。分からなければ −1 で、自列車の値で光を作ります。</summary>
        private int CurrentBlock = -1;

        /// <summary>BveShadow がブロックを描かせている最中 (DrawStructureBlocks) かどうかです。そのあいだは StructureBlock.Draw の割り込みで番号を探しません。</summary>
        private bool LoopingBlocks;

        /// <summary>このフレームで描く範囲のブロック (BVE のブロックの実体) です。StructureBlock.Draw の割り込みで、描いているブロックの番号を探します。</summary>
        private object[] FrameBlockSources = new object[128];
        private int FrameBlockMin;
        private int FrameBlockCount;
        private int FrameBlockHint;

        /// <summary>このフレームで、光を 1 回でも設定したかどうかです (最初の設定では、自列車のブロックでなくても路線の光の向きを書きます)。</summary>
        private bool LightAppliedThisFrame;

        /// <summary>
        /// このフレームで自列車のブロックに当てた光 (向きも含む)、その「弱める前の光」、BVE が設定したままの光です。
        /// 描画の前に装置の光を戻すのと、ほかの列車の光を作るのに使います。
        /// </summary>
        private Light TrainAppliedLight, TrainUndimmedLight, TrainBaseLight;
        private bool TrainLightValid;

        /// <summary>路線の光が地面に固定されているかどうか (IsFixedToGround) の、直前に読んだ値です。</summary>
        private bool LastRouteLightFixed;

        /// <summary>ほかの列車を描いている間の、その列車の距離程 [m] です。描いていなければ NaN です。</summary>
        private double OtherTrainX = double.NaN;

        /// <summary>ほかの列車の光に替える前の、装置の光と記録の光です。</summary>
        private Light LightBeforeTrain;
        private NVector3 RecordedDiffuseBeforeTrain, RecordedAmbientBeforeTrain;
        private bool TrainRelit;

        /// <summary>ほかの列車の実体 → BveTypes の包みです。毎回包み直して確保しないよう、弱い参照で持ちます。</summary>
        private readonly ConditionalWeakTable<object, Train> TrainWrappers = new ConditionalWeakTable<object, Train>();

        /// <summary>
        /// 路線の光の指定 (MapLight.Transform、IsFixedToGround) と、ほかの列車の距離程 (Train.Location) を、確保せずに読む口です。
        /// BveTypes の口は値を object で返して読むたびに箱を作るので、作れたらこちらを使います (作れなければ null で、BveTypes の口を使います)。
        /// </summary>
        private Func<object, Matrix> MapLightTransformGetter;
        private Func<object, bool> MapLightFixedGetter;
        private Func<object, double> TrainLocationGetter;

        /// <summary>自動の駅の範囲の値です (ini の StationLength・StationFade)。路線の指定の区間の表が無いときに使います。Tick で求めます。</summary>
        private float AutoStationValue;

        /// <summary>このフレームで自列車が 100 m を超えて動いたかどうかです。</summary>
        private bool ZoneJumped;

        private bool LoggedWeakDark;
        private bool LoggedBlockLength;

        // ---- 割り込み ---------------------------------------------------------------------

        /// <summary>
        /// BVE が路線の光を装置に設定した直後に割り込みます。BVE はブロックごとに MapLight.Apply で光源 0 番を設定し直すので、そのたびに、
        /// そのブロックの距離程で光の色を求め直します。変えるのは装置に渡した値だけで、路線データも BVE の持つ光の値も変えません。影を切ると路線の光に戻ります。
        /// まず Harmony の静的メソッドで直接受け (確保しません)、入れられなければ BveEx の汎用の割り込みにします。
        /// </summary>
        private void PatchMapLight()
        {
            try
            {
                FastMethod apply = BveHacker.BveTypes.GetClassInfoOf<MapLight>().GetSourceMethodOf(nameof(MapLight.Apply));
                if (!LightHooks.TryInstallApply(this, apply.Source, out string error))
                {
                    Log.Write("路線の光の設定に軽い割り込みを入れられなかったので、BveEx の割り込みを使います: " + error);
                    AddPatch(apply, PatchType.Postfix, OnMapLightApplied);
                }
            }
            catch (Exception ex)
            {
                Log.Write("路線の光を設定するメソッドに割り込めないので、天候で光の配分を変えません。", ex);
            }

            try
            {
                ClassMemberSet light = BveHacker.BveTypes.GetClassInfoOf<MapLight>();
                MapLightTransformGetter = LightHooks.CreateGetter<Matrix>(light.GetSourcePropertyGetterOf(nameof(MapLight.Transform)).Source as System.Reflection.MethodInfo);
                MapLightFixedGetter = LightHooks.CreateGetter<bool>(light.GetSourcePropertyGetterOf(nameof(MapLight.IsFixedToGround)).Source as System.Reflection.MethodInfo);
                TrainLocationGetter = LightHooks.CreateGetter<double>(BveHacker.BveTypes.GetClassInfoOf<Train>()
                    .GetSourcePropertyGetterOf(nameof(Train.Location)).Source as System.Reflection.MethodInfo);
            }
            catch (Exception)
            {
                // 作れなければ BveTypes の口で読みます (読むたびに少しメモリを確保します)。
            }
            if (MapLightTransformGetter is null || MapLightFixedGetter is null) MapLightTransformGetter = null;

            // BVE がブロックを描くときにも割り込み、描いているブロックを知ります (BveShadow がブロックを描かせないときのため)。
            try
            {
                FastMethod blockDraw = BveHacker.BveTypes.GetClassInfoOf<StructureBlock>().GetSourceMethodOf(nameof(StructureBlock.Draw));
                if (!LightHooks.TryInstallBlockDraw(this, blockDraw.Source, out string error))
                    Log.Write("ブロックの描画に割り込めませんでした。TransparentOrder = bve では、路線の指定の光を画面全体で自列車の値にします: " + error);
            }
            catch (Exception ex)
            {
                Log.Write("ブロックの描画に割り込めませんでした。TransparentOrder = bve では、路線の指定の光を画面全体で自列車の値にします。", ex);
            }
        }

        /// <summary>BveEx の汎用の割り込みで受けたときの入口です (軽い割り込みを入れられなかったとき)。</summary>
        private PatchInvokationResult OnMapLightApplied(object sender, PatchInvokedEventArgs e)
        {
            Device device = e.Args.Length > 0 ? e.Args[0] as Device : null;
            bool hasMatrix = e.Args.Length > 1 && e.Args[1] is Matrix;
            OnBlockLightApplied(e.Instance, device, hasMatrix, hasMatrix ? (Matrix)e.Args[1] : Matrix.Identity);
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>BVE がブロックを描き始めるときに呼ばれます (LightHooks)。BveShadow が描かせていないときだけ、ブロックの番号を探します。</summary>
        internal void OnBlockDrawing(object block)
        {
            if (LoopingBlocks || block is null) return;
            CurrentBlock = FindFrameBlock(block);
        }

        /// <summary>BVE がブロックを描き終えたときに呼ばれます (LightHooks)。</summary>
        internal void OnBlockDrawn()
        {
            if (!LoopingBlocks) CurrentBlock = -1;
        }

        /// <summary>このフレームで描く範囲のブロックから、番号を探します。BVE は奥から手前へ順に描くので、前に見つけた所の隣から探します。</summary>
        private int FindFrameBlock(object block)
        {
            int count = FrameBlockCount;
            if (count <= 0) return -1;
            int start = FrameBlockHint < 0 || FrameBlockHint >= count ? count - 1 : FrameBlockHint;
            for (int step = 0; step < count; step++)
            {
                int k = start - step;
                if (k < 0) k += count;
                if (!ReferenceEquals(FrameBlockSources[k], block)) continue;
                FrameBlockHint = k - 1;
                return FrameBlockMin + k;
            }
            return -1;
        }

        /// <summary>このフレームで描く範囲のブロックを覚えます (TrackAnchor から、ブロックを 1 つずつ読むついでに呼びます)。</summary>
        private void BeginFrameBlocks(int min, int count)
        {
            // 前のフレームのブロックを持ち続けないよう、使った所だけ消します。
            for (int i = 0; i < FrameBlockCount; i++) FrameBlockSources[i] = null;
            FrameBlockMin = min;
            FrameBlockCount = 0;
            FrameBlockHint = -1;
            if (count > FrameBlockSources.Length) FrameBlockSources = new object[Math.Max(count, FrameBlockSources.Length * 2)];
        }

        private void AddFrameBlock(object source)
        {
            if (FrameBlockCount < FrameBlockSources.Length) FrameBlockSources[FrameBlockCount++] = source;
        }

        // ---- フレームの描き始め ---------------------------------------------------------------

        /// <summary>
        /// UpdateFrameLight を呼びます。例外が起きたら、路線の指定を使っていればそのシナリオでは路線の指定だけを止め (影の描画は続けます)、
        /// 使っていなければ影の描画を止めます。
        /// </summary>
        private void UpdateFrameLightSafely()
        {
            try
            {
                UpdateFrameLight();
            }
            catch (Exception ex)
            {
                if (ProfileInUse && Session?.Overlay != null && !ProfileFailed)
                {
                    StopProfile("路線の指定の光の処理で例外が起きました。", ex);
                    try { UpdateFrameLight(); }
                    catch (Exception again) { Fail("フレームの光を決められませんでした。", again); }
                }
                else
                {
                    Fail("フレームの光を決められませんでした。", ex);
                }
            }
        }

        /// <summary>シナリオを閉じたときに、光の状態を捨てます (ブロックの長さの確かめも、次のシナリオでやり直します)。</summary>
        private void ResetLightSession()
        {
            BlockLengthOk = true;
            CheckedBlockIndex = -1;
            LoggedBlockLength = false;
            LoggedWeakDark = false;
            TrainLocation = double.NaN;
            TrainBlockIndex = -1;
            TrainBlockOrigin = double.NaN;
            TrainLightValid = false;
            PerBlockLight = false;
            ZoneJumped = false;
            BeginFrameBlocks(0, 0);
            Renderer.SceneLightOverride = null;
            Renderer.RouteBaseLight = null;
        }

        /// <summary>
        /// フレームの描き始めに、自列車の位置の値と、ブロックの光を作るための値を決めます (仕様 6.7 の 1〜11、15)。確保しません。
        /// 区間の表が無いときは、区間の外の値 (今までの値) です。
        /// </summary>
        private void UpdateFrameLight()
        {
            ZoneOverlay overlay = Session?.Overlay;
            bool zoneValid = TrainZoneValid && overlay != null && ProfileInUse;
            float routeMired = ColorTemperature.ToMired(Settings.RouteTemperature);
            ZoneState zone = zoneValid ? TrainZone : ZoneState.Outside(routeMired, Settings.RouteTint);
            FrameProbeAbove = Renderer.ProbeAbove;

            // 駅らしさの自動の値は、区間の表があれば自列車の距離程で、無ければ Tick で求めた値 (今の StationFactor) です。
            float autoStation = zoneValid && !double.IsNaN(TrainLocation)
                ? overlay.AutoStationFactor(TrainLocation, Settings.StationLength, Settings.StationFade)
                : AutoStationValue;
            FrameValues = TrainFrame.Compute(Settings, in zone, FrameProbeAbove, autoStation);
            Renderer.Zone = zone;
            Renderer.Frame = FrameValues;
            Renderer.StationFactor = FrameValues.Station;
            Renderer.GradeInputs = FrameValues.Grade;
            Renderer.LocationJumped = zoneValid && ZoneJumped;

            // ブロックの光を作るための値です。時刻による変化の倍率は、前のフレームで求めた太陽の高さで決めます。
            BlockLightParams p = BlockLightParams.FromSettings(Settings, Renderer.RouteRainy);
            CycleActive = Renderer.DayCycleActive && !double.IsNaN(Renderer.LastSunElevation);
            if (CycleActive)
            {
                double elevation = Renderer.LastSunElevation;
                p.TimeDiffuseGain = DayLight.SunGain(elevation);
                p.TimeAmbientGain = DayLight.AmbientGain(elevation);
            }
            p.LocalLightsUnavailable = Renderer.LocalLightsUnavailable;
            if (zoneValid)
            {
                p.BaseMired = overlay.BaseMired;
                p.BaseTint = overlay.BaseTint;
            }
            LightParams = p;

            // 光の向きは、ブロックごとには変えず、自列車の値で決めます (仕様 6.7 の 15)。地下では季節と時刻の太陽の向きを使いません。
            UseSunDirection = CycleActive && 1 - FrameValues.Underground > 0.5f;

            // 区間の表に光を変える値があり、ブロックの長さが確かめられたときだけ、ブロックごとに光を求めます。
            PerBlockLight = zoneValid && overlay.HasBlockLight && BlockLengthOk && TrainBlockIndex >= 0 && !double.IsNaN(TrainBlockOrigin);
            if (zoneValid && !double.IsNaN(TrainLocation)) overlay.EvaluateLight(TrainLocation, ref TrainLightSample);
            else TrainLightSample.Reset(p.BaseMired, p.BaseTint, FrameValues.Station);

            if (zoneValid && !LoggedWeakDark && FrameValues.RouteDark && p.LocalLightsUnavailable && overlay.HasDarkZone && zone.Dark > 0.001f)
            {
                LoggedWeakDark = true;
                Log.Write("局所光が描けないので、路線の暗いトンネルの指定を弱めました (空の光を 5 割以上残します)。");
            }

            LightAppliedThisFrame = false;
            TrainLightValid = false;
            BlockLightRecordCount = 0;
            CurrentBlock = -1;
            OtherTrainX = double.NaN;
            TrainRelit = false;
        }

        /// <summary>
        /// 自列車のいるブロックの番号と起点を読み、ブロックの長さが 25 m に合っているかを確かめます (計画の 0 番 (f) の確かめを、走りながら行います)。
        /// 合わなければログに 1 回書き、そのシナリオでは画面全体を自列車の値の光にします。
        /// </summary>
        private void ReadTrainBlock(VehicleLocation vehicle, double location)
        {
            TrainBlockIndex = -1;
            TrainBlockOrigin = double.NaN;
            if (!BlockLengthOk) return;
            int index = vehicle.BlockIndex;
            double inBlock = vehicle.LocationInBlock;
            double origin = location - inBlock;
            bool ok = inBlock > -0.5 && inBlock < BlockLength + 0.5;
            if (ok && CheckedBlockIndex >= 0 && index != CheckedBlockIndex && Math.Abs(index - CheckedBlockIndex) < 1000)
                ok = Math.Abs(origin - CheckedBlockOrigin - (index - CheckedBlockIndex) * BlockLength) < 0.5;
            if (!ok)
            {
                BlockLengthOk = false;
                if (!LoggedBlockLength)
                {
                    LoggedBlockLength = true;
                    Log.Write($"路線の指定: ブロックの長さが 25 m に合いません (ブロック {index}、ブロックの中の位置 {inBlock:0.0} m、距離程 {location:0.0} m)。"
                        + "このシナリオでは、光を画面全体で自列車の値にします。");
                }
                return;
            }
            CheckedBlockIndex = index;
            CheckedBlockOrigin = origin;
            TrainBlockIndex = index;
            TrainBlockOrigin = origin;
        }

        // ---- ブロックごと -----------------------------------------------------------------------

        /// <summary>
        /// BVE がブロックの光を装置に設定した直後に呼ばれます (LightHooks か、BveEx の割り込みから)。
        /// そのブロックの距離程で光の色を求め直し (仕様 6.7 の 12〜14)、向きは自列車の値で決めた方法でそろえて (15)、装置に設定します。
        /// 描く物の記録に、実際に当てた光を残します (16)。確保しません。
        /// </summary>
        internal void OnBlockLightApplied(object mapLight, Device device, bool hasMatrix, Matrix blockToCamera)
        {
            UndimmedLight = null;
            DimmedLight = null;
            if (!IsActive)
            {
                Renderer.RouteLightDirection = null;
                Renderer.RawRouteLightDirection = null;
                return;
            }
            if (device is null) return;

            try
            {
                // 路線の光の向きと指定は、自列車のブロック (分からなければ、そのフレームで最初に設定したブロック) の値を描画側へ渡します。
                // ブロックごとに求めないとき (路線の指定が無いとき) は、今までどおり設定のたびに書きます。
                // ITV や MultiView が別の画面へ描いている間は、装置の光だけを同じように変え、描画側へは渡しません。
                bool otherTrain = !double.IsNaN(OtherTrainX);
                bool mainPass = InMainPass;
                bool writeRoute = mainPass && !otherTrain && (!PerBlockLight || !LightAppliedThisFrame || CurrentBlock == TrainBlockIndex);
                if (mainPass) LightAppliedThisFrame = true;

                System.Numerics.Vector3? pinned = Renderer.PinnedTowardCamera;
                bool fixedToGround = LastRouteLightFixed;
                if (writeRoute)
                {
                    // 路線の光の指定 (Light.Direction) と、線路に合わせて回る光かどうかを渡します。
                    // 描画側は、指定が変わらないあいだ光の向きを地面に対して固定します (RouteLightFollowsTrack = false)。
                    try
                    {
                        Matrix transform;
                        if (MapLightTransformGetter != null)
                        {
                            transform = MapLightTransformGetter(mapLight);
                            fixedToGround = MapLightFixedGetter(mapLight);
                        }
                        else
                        {
                            MapLight light = MapLight.FromSource(mapLight);
                            transform = light.Transform;
                            fixedToGround = light.IsFixedToGround;
                        }
                        Renderer.RouteLightTransform = transform;
                        Renderer.RouteLightFixed = fixedToGround;
                        LastRouteLightFixed = fixedToGround;
                    }
                    catch (Exception)
                    {
                        Renderer.RouteLightTransform = null;
                    }
                }

                // BVE が付けたままの光です。直射光の無い路線かどうか (FlatLightSun) も、これで調べます。
                Light raw = device.GetLight(0);
                var bve = new LightColors(Rgb(raw.Diffuse), Rgb(raw.Ambient));
                bool flat = LightParams.FlatSun && BlockLight.IsFlatRoute(in bve);
                if (writeRoute) Renderer.FlatRoute = flat;

                // そのブロック (ほかの列車ならその列車) の距離程の区間の値です。
                ZoneOverlay overlay = PerBlockLight ? Session?.Overlay : null;
                bool nearTrain = true;
                bool fromBlock = false;
                double x = double.NaN;
                if (overlay != null)
                {
                    if (otherTrain) x = OtherTrainX;
                    else if (CurrentBlock >= 0) x = TrainBlockOrigin + (CurrentBlock - TrainBlockIndex) * BlockLength + BlockLength / 2;
                    if (!double.IsNaN(x))
                    {
                        overlay.EvaluateLight(x, ref BlockSample);
                        nearTrain = Math.Abs(x - TrainLocation) <= BlockLight.NearTrainDistance;
                        fromBlock = true;
                    }
                }
                bool anyUnderground = overlay != null && overlay.AnyUndergroundZone;
                LightColors undimmed, applied;
                float dim, flatShare;
                if (fromBlock)
                    BlockLight.Compute(in bve, in BlockSample, FrameProbeAbove, nearTrain, anyUnderground, in LightParams, out undimmed, out applied, out dim, out flatShare);
                else
                    BlockLight.Compute(in bve, in TrainLightSample, FrameProbeAbove, true, anyUnderground, in LightParams, out undimmed, out applied, out dim, out flatShare);
                // 調査データを保存するフレームだけ、ブロックごとの光を控えます (仕様 13.4)。
                if (mainPass && Recorder.RecordDetailedStates) RecordBlockLight(otherTrain ? -2 : CurrentBlock, fromBlock ? x : TrainLocation, dim, flatShare, in applied, fromBlock);
                // 自列車のブロックに当てた光は、描画の前に装置へ戻すのと、ほかの列車の光を作るのに覚えます。
                ApplyBlockLight(device, raw, in bve, in undimmed, in applied, flat, pinned, fixedToGround, hasMatrix, blockToCamera, writeRoute);
            }
            catch (Exception ex)
            {
                Fail("天候に合わせて光を変えられませんでした。", ex);
            }
        }

        /// <summary>
        /// 求めた光の色に、自列車の値で決めた向きを付けて装置に設定します (今の OnMapLightApplied の向きの決め方と同じです)。
        /// writeRoute が真なら、路線の光の向きを描画側へ渡し、自列車のブロックの光として覚えます。
        /// </summary>
        private void ApplyBlockLight(Device device, Light light, in LightColors bve, in LightColors undimmed, in LightColors applied,
            bool flat, System.Numerics.Vector3? pinned, bool fixedToGround, bool hasMatrix, Matrix blockToCamera, bool writeRoute)
        {
            Light raw = light;
            // 路線のもとの光の向きです。下で時刻による変化や天候が向きを置き換える前に控えます (北の推定の記録を待っているあいだだけ)。
            if (writeRoute && SunWantsRawLight)
                Renderer.RawRouteLightDirection = new System.Numerics.Vector3(raw.Direction.X, raw.Direction.Y, raw.Direction.Z);
            bool weather = Settings.Weather != WeatherKind.Route;
            if (!weather && !CycleActive && !pinned.HasValue && !flat && !Differs(in applied, in bve))
            {
                // 何も変えないときは、BVE の光のままにします。
                if (writeRoute) Renderer.RouteLightDirection = null;
                Recorder.SetCurrentLight(bve.Diffuse, bve.Ambient);
                if (writeRoute) RecordTrainLight(raw, raw, raw);
                return;
            }

            bool directionSet = false;
            System.Numerics.Vector3? sunToward = Renderer.SunTowardCamera;
            bool hasSun = sunToward.HasValue && sunToward.Value.LengthSquared() > 1e-8f;
            if (flat && hasSun)
            {
                // 直射光の無い路線では、回した直射光の向きを、設定した向き (LightPitch・LightYaw) か季節と時刻の太陽にそろえます (影の向きと同じです)。
                System.Numerics.Vector3 sun = sunToward.Value;
                light.Direction = new Vector3(-sun.X, -sun.Y, -sun.Z);
                directionSet = true;
            }
            if (UseSunDirection && hasSun)
            {
                // 時刻による変化です。向きは、前のフレームで季節と時刻から求めた太陽にそろえます (影の向きと同じです)。
                // 地下 (自列車が日の差さない所) では太陽の向きを使わず、路線の光の向きのままにします。地下の駅に横から日が差したような明暗が付くのを防ぎます (浅草線 押上)。
                System.Numerics.Vector3 sun = sunToward.Value;
                light.Direction = new Vector3(-sun.X, -sun.Y, -sun.Z);
                directionSet = true;
            }

            // 季節と時刻から求めた太陽は、描画側で既に曇天の分だけ真上へ寄せてあります。
            if (Settings.WeatherLightTilt > 0 && !directionSet)
            {
                // 曇りの日は光を真上へ寄せます。BVE の陰影も影の向きも、この向きにそろいます。
                // 光の向きはカメラ空間なので、「真上」も同じ空間で求めます。地面に固定した光 (IsFixedToGround) では、
                // BVE が向きに掛けたブロックの行列で、ブロックの上向きを移します。視点を上下に振っても真上がずれません。
                var up = System.Numerics.Vector3.UnitY;
                if (hasMatrix && fixedToGround)
                {
                    Vector3 blockUp = Vector3.TransformNormal(Vector3.UnitY, blockToCamera);
                    up = new System.Numerics.Vector3(blockUp.X, blockUp.Y, blockUp.Z);
                }
                var toward = new System.Numerics.Vector3(-light.Direction.X, -light.Direction.Y, -light.Direction.Z);
                toward = ShadowMath.TiltTowardZenith(toward, Settings.WeatherLightTilt, up, Settings.MinSunElevation);
                light.Direction = new Vector3(-toward.X, -toward.Y, -toward.Z);
            }
            // 路線の光が線路に合わせて回る向きです。描画側は、地面に固定し直すときにこの向きを使います。
            if (writeRoute) Renderer.RouteLightDirection = new System.Numerics.Vector3(light.Direction.X, light.Direction.Y, light.Direction.Z);
            if (pinned.HasValue && !directionSet)
            {
                // 地面に対して固定した向き (前のフレームで求めたもの) にそろえ、BVE の陰影と影の向きを合わせます。
                System.Numerics.Vector3 sun = pinned.Value;
                light.Direction = new Vector3(-sun.X, -sun.Y, -sun.Z);
            }

            // 弱める前の光 (信号を描く間に戻す光) です。向きは当てる光にそろえます。
            Light undimmedLight = light;
            undimmedLight.Diffuse = WithRgb(raw.Diffuse, undimmed.Diffuse);
            undimmedLight.Ambient = WithRgb(raw.Ambient, undimmed.Ambient);
            light.Diffuse = WithRgb(raw.Diffuse, applied.Diffuse);
            light.Ambient = WithRgb(raw.Ambient, applied.Ambient);
            if (Differs(in applied, in undimmed))
            {
                // 暗いトンネルの扱いや向きの無い光で弱めていても、信号の灯は暗くしません。描いている間だけ弱める前の光に戻します。
                UndimmedLight = undimmedLight;
                DimmedLight = light;
            }
            device.SetLight(0, light);
            Recorder.SetCurrentLight(applied.Diffuse, applied.Ambient);
            if (writeRoute) RecordTrainLight(light, undimmedLight, raw);
        }

        private void RecordTrainLight(Light applied, Light undimmed, Light raw)
        {
            TrainAppliedLight = applied;
            TrainUndimmedLight = undimmed;
            TrainBaseLight = raw;
            TrainLightValid = true;
        }

        private static NVector3 Rgb(Color4 color) => new NVector3(color.Red, color.Green, color.Blue);

        private static Color4 WithRgb(Color4 original, NVector3 rgb) => new Color4(original.Alpha, rgb.X, rgb.Y, rgb.Z);

        private static bool Differs(in LightColors a, in LightColors b) => a.Diffuse != b.Diffuse || a.Ambient != b.Ambient;

        // ---- ほかの列車 ---------------------------------------------------------------------------

        /// <summary>
        /// ほかの列車を描く前に、その列車の距離程 (Train.Location) で光を求めて装置に設定します (仕様 6.7 の 17)。
        /// 明るいホームに停まっている列車は、トンネルの中から見ても明るく見えます。ブロックごとに光を求めるときだけ行います。
        /// </summary>
        private void RelightOtherTrain(object trainSource)
        {
            if (!PerBlockLight || !IsActive || TrainRelit || !TrainLightValid || CurrentDevice is null || trainSource is null) return;
            ZoneOverlay overlay = Session?.Overlay;
            if (overlay is null) return;
            try
            {
                double x;
                if (TrainLocationGetter != null)
                {
                    x = TrainLocationGetter(trainSource);
                }
                else
                {
                    if (!TrainWrappers.TryGetValue(trainSource, out Train train))
                    {
                        train = Train.FromSource(trainSource);
                        TrainWrappers.Add(trainSource, train);
                    }
                    x = train.Location;
                }
                if (double.IsNaN(x) || double.IsInfinity(x)) return;

                overlay.EvaluateLight(x, ref BlockSample);
                var bve = new LightColors(Rgb(TrainBaseLight.Diffuse), Rgb(TrainBaseLight.Ambient));
                bool near = Math.Abs(x - TrainLocation) <= BlockLight.NearTrainDistance;
                BlockLight.Compute(in bve, in BlockSample, FrameProbeAbove, near, overlay.AnyUndergroundZone, in LightParams, out LightColors undimmed, out LightColors applied);

                // 向きは自列車のブロックに当てた光のままです。
                Light light = TrainAppliedLight;
                light.Diffuse = WithRgb(TrainBaseLight.Diffuse, applied.Diffuse);
                light.Ambient = WithRgb(TrainBaseLight.Ambient, applied.Ambient);
                LightBeforeTrain = CurrentDevice.GetLight(0);
                RecordedDiffuseBeforeTrain = Recorder.CurrentLightDiffuse;
                RecordedAmbientBeforeTrain = Recorder.CurrentLightAmbient;
                CurrentDevice.SetLight(0, light);
                Recorder.SetCurrentLight(applied.Diffuse, applied.Ambient);
                OtherTrainX = x;
                TrainRelit = true;
            }
            catch (Exception)
            {
                // 列車の距離程が読めなければ、BVE の光のまま描かせます。
                OtherTrainX = double.NaN;
            }
        }

        /// <summary>ほかの列車を描き終えたら、装置の光と記録の光を元に戻します。</summary>
        private void RestoreAfterOtherTrain()
        {
            if (!TrainRelit) return;
            TrainRelit = false;
            OtherTrainX = double.NaN;
            try
            {
                CurrentDevice?.SetLight(0, LightBeforeTrain);
            }
            catch (Exception)
            {
            }
            Recorder.SetCurrentLight(RecordedDiffuseBeforeTrain, RecordedAmbientBeforeTrain);
        }

        // ---- 描画の前 -----------------------------------------------------------------------------

        /// <summary>
        /// BveShadow の描画の前に、装置の光を自列車のブロックに当てた光に戻し、その「弱める前の光」を路線の光として描画側へ渡します (仕様 6.7 の 18)。
        /// ブロックごとに光を求めないときは装置の光はそのまま (どのブロックも同じ色) で、「弱める前の光」だけを渡します。
        /// </summary>
        private void PrepareSceneLight(Device device)
        {
            if (!TrainLightValid)
            {
                Renderer.SceneLightOverride = null;
                Renderer.RouteBaseLight = null;
                return;
            }
            if (PerBlockLight)
            {
                try
                {
                    device.SetLight(0, TrainAppliedLight);
                }
                catch (Exception)
                {
                }
            }
            Renderer.SceneLightOverride = TrainUndimmedLight;
            Renderer.RouteBaseLight = TrainBaseLight;
        }
    }
}
