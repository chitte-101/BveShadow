using System;
using System.Collections.Generic;
using System.Diagnostics;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Rendering;

using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;

namespace ShadowBench
{
    /// <summary>1 フレームの計測値です。配列を持たないので、List に並べても毎フレームの割り当てがありません。</summary>
    internal struct FrameRow
    {
        public string Segment;
        public int Frame;
        public double S;
        public double WallMs, PollMs, RecordMs, BveCpuMs, RenderMs, PresentMs;
        public double Cpu0, Cpu1, Cpu2, Cpu3, Cpu4, Cpu5;

        /// <summary>PerfTimer の 7 番目より後の工程 (あとの版で工程が増えたとき) の合計です。37c3106 では 0 です。</summary>
        public double CpuOther;
        public bool GpuFresh;
        public double GpuBve, Gpu0, Gpu1, Gpu2, Gpu3, Gpu4, Gpu5, GpuOther;
        public int Records;

        /// <summary>描画の回数です。ShadowRenderer に同じ名前の数が無い版では NaN です。</summary>
        public double Casters, Receivers, Ao, Glass;
        public int Refresh0, Refresh1, Refresh2, Refresh3;
        public bool Measured;

        /// <summary>renderer.Render と renderer.PollProbe の中で割り当てたマネージドのメモリ [byte] です (AppDomain の集計の差)。</summary>
        public long AllocRender, AllocPoll;

        /// <summary>Present のあと、SunProbe の読み戻しの印が終わるのを待った時間 [ms] です (Driver.WaitForProbe)。待たなかったフレームは 0 です。</summary>
        public double ProbeWaitMs;

        /// <summary>このフレームで、地面に固定した座標系の原点を移したかどうかです (--reorigin)。</summary>
        public bool Reorigin;

        public double ShadowCpu => PollMs + Cpu0 + Cpu1 + Cpu2 + Cpu3 + Cpu4 + Cpu5 + CpuOther;
        public double ShadowGpu => Gpu0 + Gpu1 + Gpu2 + Gpu3 + Gpu4 + Gpu5 + GpuOther;
    }

    /// <summary>
    /// フレームごとの ShadowRenderer の数 (BenchAccess.RendererCounters) を、FrameRow と同じ順にためます。
    /// 先に大きさを決めた 1 本の配列にためるので、毎フレームの割り当てがありません。
    /// </summary>
    internal sealed class CounterLog
    {
        public readonly Counter[] Counters;
        private double[] Values;
        public int Rows { get; private set; }

        public CounterLog(Counter[] counters, int capacity)
        {
            Counters = counters;
            Values = new double[Math.Max(1, capacity) * Math.Max(1, counters.Length)];
        }

        public void Add(ShadowRenderer renderer)
        {
            int n = Counters.Length;
            if ((Rows + 1) * n > Values.Length) Array.Resize(ref Values, Values.Length * 2);
            for (int c = 0; c < n; c++) Values[Rows * n + c] = Counters[c].Read(renderer);
            Rows++;
        }

        public double Get(int row, int column) => row < Rows ? Values[row * Counters.Length + column] : double.NaN;
    }

    /// <summary>
    /// BVE の 1 フレームの代わりをします。BVE と同じ順に、SunProbe の読み戻し → 記録を始める → 景色を固定機能で描きながら記録する →
    /// ShadowRenderer.Render → Present と進めます。装置の状態 (光源 0、投影、ビューは単位行列、描画面と深度) も BVE に合わせます。
    /// </summary>
    internal sealed class Driver : IDisposable
    {
        public readonly Device Device;
        public readonly Scene Scene;
        public readonly Options Options;
        public Surface BackBuffer { get; private set; }
        public Surface DepthBuffer { get; private set; }
        public readonly FrameRecorder Recorder = new FrameRecorder(new ModelInfoCache());
        private readonly RecordSink Records;
        private readonly AppDomain Domain = AppDomain.CurrentDomain;
        private readonly Counter CasterDraws = BenchAccess.Counter("LastCasterDraws");
        private readonly Counter ReceiverDraws = BenchAccess.Counter("LastReceiverDraws");
        private readonly Counter AoDraws = BenchAccess.Counter("LastAoDraws");
        private readonly Counter GlassDraws = BenchAccess.Counter("LastGlassDraws");
        private readonly Counter FrameMeasured = BenchAccess.Counter("LastFrameMeasured");
        private readonly Func<ShadowRenderer, int[]> RefreshState = BenchAccess.IntArray("CascadeRefreshState");
        public readonly Matrix Projection;
        public NMatrix ProjectionNumerics;

        private DMatrix AnchorToWorld;
        private bool AnchorSet;
        private readonly NVector3 TravelWorld;
        private long LastFrameStart;
        private readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

        /// <summary>他の列車の先頭の、線路の距離です。NaN なら出しません。</summary>
        public double OtherTrainHead = double.NaN;

        /// <summary>
        /// 真なら、Present のあと GPU が描き終えるまで待ちます。時間を測る前のならし (warmup) だけで使います。
        /// 37c3106 の SunProbe は、印 (イベントのクエリ) が終わった次のフレームで読み戻すので、GPU が遅れると読み戻しが 1 フレームずれ、
        /// 以後の読み戻しのフレーム (6 フレームおき) とカスケードの描き直しのフレームが重なるかどうかが、測るたびに変わっていました
        /// (ultra の CPU の 95% 点が 2.97 ms と 3.3 ms の 2 通りに分かれました)。ならしの間だけ GPU を待たせて、ずれを無くします。
        /// </summary>
        public bool FinishGpu;
        private Query FinishQuery;

        /// <summary>
        /// 真なら、Present のあと、SunProbe がこのフレームに出した読み戻しの印 (イベントのクエリ) が終わるまで待ちます。時間を測る区間で使います。
        /// ふつうは次のフレームの PollProbe のときには印が終わっていて、そこで読み戻します。GPU がたまたま遅れると読み戻しが 1 フレームずれ、
        /// 以後の読み戻しのフレームと、カスケードの描き直しや覆いの地図 (8 フレームおき) のフレームとの重なり方が変わって、
        /// CPU の 95% 点が測るたびに 2 通りに分かれます。印のところまでだけ待つので、読み戻しで待つ時間 (印のあとに残った GPU の仕事) はふだんと同じです。
        /// 印を待つのは、印がまだ終わっていないまれなフレームだけです。待った時間は FrameRow.ProbeWaitMs に記録し、BveShadow の CPU の時間には入れません。
        /// </summary>
        public bool WaitForProbe;
        private readonly Func<ShadowRenderer, Query> PendingProbeQuery = BenchAccess.PendingProbeQuery();

        public Driver(Device device, Scene scene, Options options)
        {
            Device = device;
            Scene = scene;
            Options = options;
            CameraPitch = options.CameraPitch * Math.PI / 180;
            AcquireSurfaces();
            Records = BenchAccess.Records(Recorder);

            // BVE の投影と同じ形です (調査データの例: XScale 2、YScale 2.7119、M31 0.139、M32 0.4545、Near 1、Far = 描画距離)。
            float n = 1, f = (float)options.DrawDistance;
            float xScale = (float)options.XScale;
            Projection = new Matrix
            {
                M11 = xScale,
                M22 = xScale * options.Width / options.Height,
                M31 = (float)options.ShiftX,
                M32 = (float)options.ShiftY,
                M33 = f / (f - n),
                M34 = 1,
                M43 = -n * f / (f - n),
            };
            ProjectionNumerics = MatrixConvert.ToNumerics(Projection);

            double pitch = options.SunPitch * Math.PI / 180, yaw = options.SunYaw * Math.PI / 180;
            TravelWorld = -new NVector3((float)(Math.Cos(pitch) * Math.Sin(yaw)), (float)Math.Sin(pitch), (float)(Math.Cos(pitch) * Math.Cos(yaw)));
        }

        /// <summary>画面と深度の面を借ります。装置を作り直した (Reset) あとにも呼びます。</summary>
        public void AcquireSurfaces()
        {
            BackBuffer = Device.GetBackBuffer(0, 0);
            DepthBuffer = Device.DepthStencilSurface;
        }

        /// <summary>借りた画面と深度の面を返します。装置を作り直す (Reset) 前に呼びます。持ったままだと Reset が失敗します。</summary>
        public void ReleaseSurfaces()
        {
            LoadSource?.Dispose();
            LoadTarget?.Dispose();
            LoadSource = null;
            LoadTarget = null;
            FinishQuery?.Dispose();
            FinishQuery = null;
            BackBuffer?.Dispose();
            DepthBuffer?.Dispose();
            BackBuffer = null;
            DepthBuffer = null;
        }

        /// <summary>例外で途中になったフレームを閉じます。次のフレームの BeginScene が失敗しないようにするためです。</summary>
        public void AbortFrame()
        {
            try { Device.EndScene(); }
            catch (Exception) { }
            try { Device.Present(); }
            catch (Exception) { }
        }

        /// <summary>カメラ (運転台の目の位置) の、地面に固定した座標から見た姿勢です。</summary>
        public static DMatrix CameraToWorld(double s) => DMatrix.RotationX(CameraPitch) * DMatrix.Translation(-0.9, 2.4, 0) * Track.Pose(s);

        /// <summary>--camera-pitch: カメラを見上げる向きに傾ける角度 [ラジアン] です (上り勾配や、見上げた運転台の代わり)。0 なら水平です。</summary>
        public static double CameraPitch;

        /// <summary>ジャンプや最初のフレームで、地面に固定した座標系を作り直します (ShadowExtension.TrackAnchor が数え直すのと同じです)。</summary>
        public void ResetAnchor()
        {
            AnchorSet = false;
            Recorder.AnchorEpoch++;
            Recorder.AnchorOrientationEpoch++;
        }

        /// <summary>
        /// 1 フレームを描きます。capture が null でなければ、影を重ねる前の画面を写し取ります (見た目の検査用。時間の計測には使いません)。
        /// </summary>
        /// <summary>直前のフレームで原点を移したかどうかと、移した回数です (--reorigin)。</summary>
        public bool LastReorigin;
        public int ReoriginCount;

        public FrameRow RenderFrame(ShadowRenderer renderer, double s, bool jumped, Grabber capture)
        {
            var row = new FrameRow { S = s };
            LastReorigin = false;
            BenchAccess.FixFrameSeconds(renderer, (float)Options.FrameSeconds);
            long frameStart = Stopwatch.GetTimestamp();
            if (LastFrameStart != 0) row.WallMs = (frameStart - LastFrameStart) * MsPerTick;
            LastFrameStart = frameStart;

            // BVE の描画の基準は自列車のいるブロックです。ブロックの行列 (基準 → 地面) と、基準 → カメラ (StructureDrawer.Draw に渡るビュー行列) を求めます。
            double trainBlockStart = Math.Floor(s / Track.BlockLength) * Track.BlockLength;
            DMatrix baseToWorld = Track.Pose(trainBlockStart);
            DMatrix worldToBase = baseToWorld.InverseRigid();
            DMatrix worldToCamera = CameraToWorld(s).InverseRigid();
            DMatrix baseToCamera = baseToWorld * worldToCamera;
            if (!AnchorSet)
            {
                AnchorToWorld = baseToWorld;
                AnchorSet = true;
            }
            else if (Options.Reorigin > 0)
            {
                // ShadowExtension.TrackAnchor と同じく、原点から Reorigin [m] より離れたら、向きはそのままで原点だけを今のブロックの基準へ移します。
                double dx = baseToWorld.M41 - AnchorToWorld.M41, dy = baseToWorld.M42 - AnchorToWorld.M42, dz = baseToWorld.M43 - AnchorToWorld.M43;
                if (dx * dx + dy * dy + dz * dz > Options.Reorigin * Options.Reorigin)
                {
                    // 移す前の座標 = 移したあとの座標 + shift です (shift は、新しい原点を古い座標系で表した物)。
                    DMatrix a = AnchorToWorld;
                    var shift = new NVector3(
                        (float)(dx * a.M11 + dy * a.M12 + dz * a.M13),
                        (float)(dx * a.M21 + dy * a.M22 + dz * a.M23),
                        (float)(dx * a.M31 + dy * a.M32 + dz * a.M33));
                    a.M41 = baseToWorld.M41;
                    a.M42 = baseToWorld.M42;
                    a.M43 = baseToWorld.M43;
                    AnchorToWorld = a;
                    if (!BenchAccess.Reorigin(Recorder, shift)) Recorder.AnchorEpoch++;
                    row.Reorigin = true;
                    LastReorigin = true;
                    ReoriginCount++;
                }
            }

            Device.BeginScene();
            PrepareDevice(worldToCamera, renderer);

            long allocated = Domain.MonitoringTotalAllocatedMemorySize;
            long t = Stopwatch.GetTimestamp();
            renderer.PollProbe(Device);
            row.PollMs = (Stopwatch.GetTimestamp() - t) * MsPerTick;
            row.AllocPoll = Domain.MonitoringTotalAllocatedMemorySize - allocated;

            Recorder.BeginFrame();
            Records.BeginFrame();
            Recorder.SetStructureView(MatrixConvert.ToSlimDX(baseToCamera.ToNumerics()));
            Recorder.AnchorToBase = (AnchorToWorld * worldToBase).ToNumerics();
            // --north-drift: 距離程に沿って真北の向きが変わる路線をまねます (自列車の距離程を描画側へ渡します)。
            if (Options.NorthDrift != 0) BenchAccess.NorthDrift(renderer, Recorder, s, Options.NorthDrift);
            Recorder.TrackPoints.Clear();
            int firstBlock = Math.Max(0, (int)Math.Floor((s - Options.BackDistance) / Track.BlockLength));
            int lastBlock = Math.Min(Scene.Blocks.Length - 1, (int)Math.Floor((s + Options.DrawDistance) / Track.BlockLength));
            for (int k = firstBlock; k <= lastBlock; k++)
            {
                DMatrix block = Track.Pose(k * Track.BlockLength) * worldToBase;
                Recorder.TrackPoints.Add(new NVector3((float)(block.M41 + block.M21 * 2), (float)(block.M42 + block.M22 * 2), (float)(block.M43 + block.M23 * 2)));
            }
            renderer.Perf.MarkBveStart(Device);

            Device.Clear(ClearFlags.Target | ClearFlags.ZBuffer, new Color4(1, 0.55f, 0.7f, 0.9f), 1, 0);
            long recordTicks = 0;
            long bveStart = Stopwatch.GetTimestamp();
            // 1 回目: 動かない物、他の列車。2 回目: 半透明の面 (TransparentOrder = late と同じく、列車のあと)。
            for (int k = firstBlock; k <= lastBlock; k++)
            {
                List<Instance> list = Scene.Blocks[k];
                for (int i = 0; i < list.Count; i++) DrawInstance(list[i], worldToCamera, false, false, ref recordTicks);
            }
            if (!double.IsNaN(OtherTrainHead))
            {
                for (int car = 0; car < 6; car++)
                {
                    double at = OtherTrainHead + car * 20.0;
                    if (at < s - Options.BackDistance || at > s + Options.DrawDistance || at < 0 || at > Track.Length - 25) continue;
                    var instance = new Instance { Model = Scene.TrainCar, ModelToWorld = DMatrix.Translation(4.2, 0, 0) * Track.Pose(at), Dynamic = true };
                    DrawInstance(instance, worldToCamera, false, true, ref recordTicks);
                }
            }
            for (int k = firstBlock; k <= lastBlock; k++)
            {
                List<Instance> list = Scene.Blocks[k];
                for (int i = 0; i < list.Count; i++)
                    if (list[i].Model.HasLate) DrawInstance(list[i], worldToCamera, true, false, ref recordTicks);
            }
            Records.EndFrame();
            Recorder.EndFrame();
            row.RecordMs = recordTicks * MsPerTick;
            row.BveCpuMs = (Stopwatch.GetTimestamp() - bveStart - recordTicks) * MsPerTick;

            // BVE は ObjectDrawer.Draw のあと、装置の光と状態を自列車のブロックのものにして BveShadow を呼びます。
            Device.SetTransform(TransformState.View, Matrix.Identity);
            capture?.CopyPlain(this);

            // --gpu-load: BveShadow の描画の前に GPU の仕事を積み、BveShadow の描画をすべて積み終えるまで GPU を先へ進ませません。
            if (Options.GpuLoad > 0 && capture is null) IssueGpuLoad();

            renderer.MeasurePerformance = true;
            renderer.LocationJumped = jumped;
            // 本体は毎フレーム自列車の距離程を書きます。上から見た覆いの判定 (全部覆われたまま 40 m 進んだら地下) が、進んだ距離を測るのに使います。
            renderer.TraceLocation = s;
            allocated = Domain.MonitoringTotalAllocatedMemorySize;
            t = Stopwatch.GetTimestamp();
            renderer.Render(Device, Recorder);
            row.RenderMs = (Stopwatch.GetTimestamp() - t) * MsPerTick;
            row.AllocRender = Domain.MonitoringTotalAllocatedMemorySize - allocated;
            renderer.LocationJumped = false;

            capture?.CaptureAfter(this);

            Device.EndScene();
            t = Stopwatch.GetTimestamp();
            Device.Present();
            row.PresentMs = (Stopwatch.GetTimestamp() - t) * MsPerTick;
            if (WaitForProbe) row.ProbeWaitMs = WaitForProbeQuery(renderer);
            if (FinishGpu) WaitForGpu();

            PerfTimer perf = renderer.Perf;
            row.Measured = FrameMeasured.Read(renderer) > 0;
            long[] cpu = perf.CpuTicks;
            row.Cpu0 = Phase(cpu, 0); row.Cpu1 = Phase(cpu, 1); row.Cpu2 = Phase(cpu, 2);
            row.Cpu3 = Phase(cpu, 3); row.Cpu4 = Phase(cpu, 4); row.Cpu5 = Phase(cpu, 5);
            for (int i = 6; i < cpu.Length; i++) row.CpuOther += cpu[i] * MsPerTick;
            row.GpuFresh = perf.GpuFresh;
            if (perf.GpuFresh)
            {
                double[] gpu = perf.GpuMs;
                row.GpuBve = perf.GpuBveMs;
                row.Gpu0 = Phase(gpu, 0); row.Gpu1 = Phase(gpu, 1); row.Gpu2 = Phase(gpu, 2);
                row.Gpu3 = Phase(gpu, 3); row.Gpu4 = Phase(gpu, 4); row.Gpu5 = Phase(gpu, 5);
                for (int i = 6; i < gpu.Length; i++) row.GpuOther += gpu[i];
            }
            row.Records = Recorder.Draws.Count;
            row.Casters = CasterDraws.Read(renderer);
            row.Receivers = ReceiverDraws.Read(renderer);
            row.Ao = AoDraws.Read(renderer);
            row.Glass = GlassDraws.Read(renderer);
            int[] refresh = RefreshState(renderer);
            row.Refresh0 = Refresh(refresh, 0); row.Refresh1 = Refresh(refresh, 1); row.Refresh2 = Refresh(refresh, 2); row.Refresh3 = Refresh(refresh, 3);
            return row;
        }

        /// <summary>SunProbe の読み戻しの印が出ていて、まだ終わっていなければ、終わるまで (長くても 100 ms) 待ち、待った時間 [ms] を返します。</summary>
        private double WaitForProbeQuery(ShadowRenderer renderer)
        {
            try
            {
                Query query = PendingProbeQuery(renderer);
                if (query is null || query.CheckStatus(false)) return 0;
                long start = Stopwatch.GetTimestamp();
                long limit = start + Stopwatch.Frequency / 10;
                while (!query.CheckStatus(false) && Stopwatch.GetTimestamp() < limit) { }
                return Math.Max(1e-6, (Stopwatch.GetTimestamp() - start) * MsPerTick);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>それまでに出した描画を GPU が終えるまで待ちます。イベントのクエリを使えない装置では待ちません。</summary>
        private void WaitForGpu()
        {
            try
            {
                if (FinishQuery is null) FinishQuery = new Query(Device, QueryType.Event);
                FinishQuery.Issue(Issue.End);
                while (!FinishQuery.CheckStatus(true)) { }
            }
            catch (Exception)
            {
                FinishGpu = false;
            }
        }

        private double Phase(long[] ticks, int i) => i < ticks.Length ? ticks[i] * MsPerTick : 0;

        private static double Phase(double[] ms, int i) => i < ms.Length ? ms[i] : 0;

        /// <summary>カスケードの描き直しの状態です (0 = 描き直さない、1〜4 = 理由)。配列の無い版と、カスケードの無い番号は −1 です。</summary>
        private static int Refresh(int[] state, int i) => state != null && i < state.Length ? state[i] : -1;

        /// <summary>BVE が描き始める前の装置の状態です。光源 0 は地面に固定した向きの太陽を、カメラの座標で渡します (ビュー行列が単位行列なので)。</summary>
        private void PrepareDevice(DMatrix worldToCamera, ShadowRenderer renderer)
        {
            Device.SetRenderTarget(0, BackBuffer);
            Device.DepthStencilSurface = DepthBuffer;
            Device.Viewport = new Viewport(0, 0, Options.Width, Options.Height, 0, 1);
            Device.SetTransform(TransformState.View, Matrix.Identity);
            Device.SetTransform(TransformState.Projection, Projection);
            NVector3 travel = NVector3.Normalize(worldToCamera.TransformDirection(TravelWorld));
            // --follow-sun: 時刻による変化で地上にいるときは、本体と同じく、前のフレームで描画側が求めた太陽の向きにします。
            if (Options.FollowSun)
            {
                NVector3? sun = BenchAccess.SunTowardCamera(renderer);
                if (sun.HasValue) travel = -NVector3.Normalize(sun.Value);
            }
            Device.SetLight(0, new Light
            {
                Type = LightType.Directional,
                Direction = new Vector3(travel.X, travel.Y, travel.Z),
                Diffuse = new Color4(1, (float)Options.LightDiffuse, (float)Options.LightDiffuse, (float)Options.LightDiffuse),
                Ambient = new Color4(1, (float)Options.LightAmbient, (float)Options.LightAmbient, (float)Options.LightAmbient),
            });
            Device.EnableLight(0, true);
            Device.SetRenderState(RenderState.Ambient, 0);
            Device.SetRenderState(RenderState.Lighting, true);
            Device.SetRenderState(RenderState.NormalizeNormals, true);
            Device.SetRenderState(RenderState.ZEnable, ZBufferType.UseZBuffer);
            Device.SetRenderState(RenderState.ZWriteEnable, true);
            Device.SetRenderState(RenderState.ZFunc, Compare.LessEqual);
            Device.SetRenderState(RenderState.CullMode, Cull.Counterclockwise);
            Device.SetRenderState(RenderState.FogEnable, false);
            Device.SetRenderState(RenderState.AlphaBlendEnable, true);
            Device.SetRenderState(RenderState.SourceBlend, Blend.SourceAlpha);
            Device.SetRenderState(RenderState.DestinationBlend, Blend.InverseSourceAlpha);
            Device.SetRenderState(RenderState.AlphaTestEnable, true);
            Device.SetRenderState(RenderState.AlphaFunc, Compare.GreaterEqual);
            Device.SetRenderState(RenderState.AlphaRef, 1);
            Device.SetRenderState(RenderState.SrgbWriteEnable, false);
            Device.SetRenderState(RenderState.ColorWriteEnable, ColorWriteEnable.All);
            Device.VertexShader = null;
            Device.PixelShader = null;
            Device.SetSamplerState(0, SamplerState.MinFilter, TextureFilter.Linear);
            Device.SetSamplerState(0, SamplerState.MagFilter, TextureFilter.Linear);
            Device.SetSamplerState(0, SamplerState.MipFilter, TextureFilter.None);
            Device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Wrap);
            Device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Wrap);
        }

        /// <summary>
        /// 1 か所のモデルを、BVE の Model.Draw と同じく固定機能で描きます。描く直前に、FrameRecorder.OnModelDraw と同じ装置の読み出しをして記録を足します
        /// (OnModelDraw そのものは BveTypes の Model を要るので呼べません。読み出しの回数と順を合わせた近似です)。
        /// </summary>
        private void DrawInstance(Instance instance, DMatrix worldToCamera, bool transparentPass, bool dynamic, ref long recordTicks)
        {
            BenchModel model = instance.Model;
            NMatrix modelToCamera = (instance.ModelToWorld * worldToCamera).ToNumerics();
            // 描画範囲の外は BVE も描きません (BVE はブロック単位で選ぶので、ここでは視錐台で間引きません)。
            Device.SetTransform(TransformState.World, MatrixConvert.ToSlimDX(modelToCamera));
            Device.SetRenderState(RenderState.ZWriteEnable, !transparentPass);

            long t = Stopwatch.GetTimestamp();
            Matrix world = Device.GetTransform(TransformState.World);
            Matrix view = Device.GetTransform(TransformState.View);
            bool alphaBlend = Device.GetRenderState(RenderState.AlphaBlendEnable) != 0;
            bool blendsByAlpha = false;
            if (alphaBlend && (Blend)Device.GetRenderState(RenderState.DestinationBlend) == Blend.InverseSourceAlpha)
            {
                var source = (Blend)Device.GetRenderState(RenderState.SourceBlend);
                blendsByAlpha = source == Blend.SourceAlpha || source == Blend.One;
            }
            var record = new DrawRecord
            {
                Model = model.Info,
                ModelToCamera = MatrixConvert.ToNumerics(view.IsIdentity ? world : world * view),
                CullMode = (Cull)Device.GetRenderState(RenderState.CullMode),
                Lighting = true,
                TransparentPass = transparentPass,
                IsDynamic = dynamic,
                ZEnable = 1,
                ZWrite = !transparentPass,
                ZFunc = (int)Compare.LessEqual,
                AlphaRef = Device.GetRenderState(RenderState.AlphaTestEnable) != 0
                    ? Math.Max(1, Device.GetRenderState(RenderState.AlphaRef) & 0xFF) / 255f
                    : 0f,
                AlphaBlend = alphaBlend,
                BlendsByAlpha = blendsByAlpha,
                LightAmbient = new NVector3(float.NaN),
                LightDiffuse = new NVector3(float.NaN),
            };
            Records.Add(ref record);
            recordTicks += Stopwatch.GetTimestamp() - t;

            for (int i = 0; i < model.Materials.Length; i++)
            {
                BenchMaterial m = model.Materials[i];
                if (m.Late != transparentPass) continue;
                NVector3 c = m.Tint * m.Diffuse;
                Device.Material = new Material
                {
                    Diffuse = new Color4(m.Alpha, c.X, c.Y, c.Z),
                    Ambient = new Color4(m.Alpha, c.X, c.Y, c.Z),
                };
                Device.SetTexture(0, m.Texture);
                if (m.Texture is null)
                {
                    Device.SetTextureStageState(0, TextureStage.ColorOperation, TextureOperation.SelectArg2);
                    Device.SetTextureStageState(0, TextureStage.AlphaOperation, TextureOperation.SelectArg2);
                }
                else
                {
                    Device.SetTextureStageState(0, TextureStage.ColorOperation, TextureOperation.Modulate);
                    Device.SetTextureStageState(0, TextureStage.AlphaOperation, TextureOperation.Modulate);
                }
                Device.SetTextureStageState(0, TextureStage.ColorArg1, TextureArgument.Texture);
                Device.SetTextureStageState(0, TextureStage.ColorArg2, TextureArgument.Diffuse);
                Device.SetTextureStageState(0, TextureStage.AlphaArg1, TextureArgument.Texture);
                Device.SetTextureStageState(0, TextureStage.AlphaArg2, TextureArgument.Diffuse);
                model.Mesh.DrawSubset(i);
            }
        }

        /// <summary>--gpu-load の写しに使う面です (4096×2048 の R32F、32 MB ずつ)。装置を作り直す前に手放します。</summary>
        private Surface LoadSource, LoadTarget;

        /// <summary>
        /// BveShadow の描画の直前に、GPU の仕事 (大きな面どうしの写し) を積みます (Options.GpuLoad)。
        /// GPU がこの写しをしているあいだに CPU が BveShadow の描画をすべて積み終えるので、BveShadow の工程の GPU の時間は、
        /// CPU が描画を積むのを GPU が待つ時間を含まない、GPU の仕事の量そのものになります。GPU を休ませないので、クロックも上がったままです。
        /// 写しの時間は景色 (bveScene) の時間に入ります。BveShadow の工程の時間には入りません。作れなければ、それ以後は積みません。
        /// </summary>
        private void IssueGpuLoad()
        {
            try
            {
                if (LoadSource is null)
                {
                    LoadSource = Surface.CreateRenderTarget(Device, 4096, 2048, Format.R32F, MultisampleType.None, 0, false);
                    LoadTarget = Surface.CreateRenderTarget(Device, 4096, 2048, Format.R32F, MultisampleType.None, 0, false);
                }
                for (int i = 0; i < Options.GpuLoad; i++)
                {
                    if ((i & 1) == 0) Device.StretchRectangle(LoadSource, LoadTarget, TextureFilter.None);
                    else Device.StretchRectangle(LoadTarget, LoadSource, TextureFilter.None);
                }
            }
            catch (Exception)
            {
                Options.GpuLoad = 0;
            }
        }

        public void Dispose()
        {
            LoadSource?.Dispose();
            LoadTarget?.Dispose();
            FinishQuery?.Dispose();
            BackBuffer?.Dispose();
            DepthBuffer?.Dispose();
        }
    }
}
