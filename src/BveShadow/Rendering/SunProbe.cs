using System;
using System.Runtime.InteropServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;

using NVector3 = System.Numerics.Vector3;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 自列車の位置から太陽が見えているかどうかを、1 画素の絵に書き出します。
    ///
    /// BVE は屋内と屋外を区別しないので、トンネルの中でも平行光が当たっている扱いになります。
    /// そのままだと、見た目のために足している暗化が画面全体に掛かり、地下区間が一様に暗くなります。
    /// 影マップを引いて太陽が遮られていると分かれば、その暗化を控えられます。
    ///
    /// 同じ 1 画素の b に運転台の日なたの割合 (運転台の明暗に使います)、a に上から見た覆いの割合 (SkyCover) も書き、
    /// 6 フレームに 1 回の読み戻しでまとめて受け取ります。読み戻しを増やさないためです。
    /// </summary>
    internal sealed class SunProbe : IDisposable
    {
        private readonly float[] Constant4 = new float[4];

        /// <summary>1 画素を埋める四角形の頂点です。毎フレーム確保しないように使い回します。</summary>
        private static readonly ProbeVertex[] Vertices =
        {
            new ProbeVertex(0, 0, 0, 0),
            new ProbeVertex(1, 0, 1, 0),
            new ProbeVertex(0, 1, 0, 1),
            new ProbeVertex(1, 1, 1, 1),
        };

        private PixelShader Shader;
        private readonly Texture[] Probes = new Texture[2];
        private readonly Surface[] ProbeSurfaces = new Surface[2];
        private int Current;
        private bool Cleared;
        private bool Unsupported;

        /// <summary>直前に書き出した判定結果です。受け側シェーダーが読みます。</summary>
        public Texture Texture { get; private set; }

        /// <summary>
        /// CPU から見た「地上らしさ」(判定結果の r、0〜1) です。数フレーム遅れます。
        /// 局所光を昼の屋外では描かないようにするのに使います。まだ読めていなければ 1 (地上) です。
        /// </summary>
        public float AboveGround { get; private set; } = 1f;

        /// <summary>CPU から見た、近くの開け具合 (判定結果の g、0〜1) です。数フレーム遅れます。調査用です。</summary>
        public float Open { get; private set; } = 1f;

        /// <summary>
        /// CPU から見た、運転台の日なたの割合 (判定結果の b、0〜1) です。運転台の目の少し上の点で影マップを 9 か所引いた割合を、
        /// 時間方向に軽くならした値です。数フレーム遅れます。運転台の明暗 (CabShadow) に使います。まだ読めていなければ 1 (日なた) です。
        /// </summary>
        public float CabSun { get; private set; } = 1f;

        /// <summary>
        /// CPU から見た、上から見た覆いの割合 (判定結果の a、0〜1) です。ならしていない値で、数フレーム遅れます。
        /// 地図が無いか点が足りないときは 0 です。地下とみなすかの判定 (SkyCoverJudge) に使います。
        /// </summary>
        public float CoveredAbove { get; private set; }

        /// <summary>判定結果を読み戻せた回数です。新しい値が来たかを見分けるのに使います。</summary>
        public int ReadCount { get; private set; }

        // GPU を待たずに読むため、書き出した直後に、結果を読み戻し用の 1 画素の面へ写す処理を積み、そのすぐあとに印 (イベントのクエリ) を置きます。
        // 印が終わっていれば写しも終わっているので、そのときだけ面を開いて読みます。
        // 4a8441b は印を先に置いて、写しは次のフレームの初めに積んでいました。それだと写しが、そのフレームまでに積んだ GPU の処理を
        // すべて待つので、6 フレームに 1 回 1 ms ほど CPU が止まっていました。
        // 写しは、開ける描画先 (lockable の render target) への StretchRect で、GPU の中だけで済みます。システムメモリの面への
        // GetRenderTargetData は、写しのところで GPU の描画を止めました (計測では 6 フレームに 1 回 0.3〜1 ms)。
        // 開ける描画先を作れない装置や、StretchRect が通らない装置では、GetRenderTargetData に戻します (PollViaTarget)。
        private Query PollQuery;
        private bool PollIssued;

        /// <summary>
        /// 読み出しの印を置いてからのフレーム数です。読み戻しは数フレームに 1 回だけにします。判定はゆっくり変われば足ります。
        /// </summary>
        private int FramesSincePoll;
        private const int PollInterval = 6;
        private Surface PollSurface;
        private bool PollUnsupported;

        // 読み戻し用の面を、SlimDX の LockRectangle を使わずに開きます。LockRectangle は開くたびに DataRectangle と DataStream を作るためです。
        // IDirect3DSurface9 の公開 COM インターフェースのスロット (13: LockRect、14: UnlockRect) を直接呼びます。
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int LockRectDelegate(IntPtr surface, out LockedRect locked, IntPtr rect, int flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int UnlockRectDelegate(IntPtr surface);

        [StructLayout(LayoutKind.Sequential)]
        private struct LockedRect
        {
            public int Pitch;
            public IntPtr Bits;
        }

        private const int LockReadOnly = 0x10;
        private const int LockDoNotWait = 0x4000;
        private const int WasStillDrawing = unchecked((int)0x8876021C);

        /// <summary>読み戻し用の面が、開ける描画先 (StretchRect で写す) かどうかです。偽ならシステムメモリの面 (GetRenderTargetData で写す) です。</summary>
        private bool PollViaTarget = true;

        /// <summary>印が終わったのに、開ける描画先がまだ使用中 (D3DERR_WASSTILLDRAWING) と言われ続けたフレーム数です。</summary>
        private int PollBusyFrames;

        /// <summary>この数のフレームのあいだ使用中と言われ続けたら、待って開きます (判定が止まったままにならないように)。</summary>
        private const int PollBusyLimit = 30;
        private LockRectDelegate PollLock;
        private UnlockRectDelegate PollUnlock;
        private IntPtr PollSurfacePointer;

        /// <summary>
        /// 真なら、積んだ写しを GPU が終えるまで待って読みます (調べる道具用)。読み戻しは、積んだ次のフレームに必ず届きます。
        /// ふだん (偽) は待たないので、届くフレームは GPU の進み具合で前後し、同じ場面を描いても判定の遅れが 1〜数フレーム変わります。
        /// </summary>
        public bool BlockingRead { get; set; }

        /// <summary>
        /// デバイスが作り直されたときに、前のデバイスで作った面を破棄せずに手放します。
        /// 失われたデバイスの面を Dispose すると、既に無い COM を解放しようとして落ちます。
        /// </summary>
        public void AbandonDeviceResources() => ReleaseDeviceResources(false);

        public void ReleaseDeviceResources() => ReleaseDeviceResources(true);

        private void ReleaseDeviceResources(bool dispose)
        {
            // デバイスを作り直したら、できなかった処理をもう一度試します。
            Unsupported = false;
            Texture = null;
            Cleared = false;
            for (int i = 0; i < 2; i++)
            {
                if (dispose)
                {
                    ProbeSurfaces[i]?.Dispose();
                    Probes[i]?.Dispose();
                }
                ProbeSurfaces[i] = null;
                Probes[i] = null;
            }
            if (dispose)
            {
                PollQuery?.Dispose();
                PollSurface?.Dispose();
            }
            PollQuery = null;
            PollSurface = null;
            PollSurfacePointer = IntPtr.Zero;
            PollLock = null;
            PollUnlock = null;
            // 積んだ写しは、前の装置の物なので捨てます。
            PollIssued = false;
            PollUnsupported = false;
            PollViaTarget = true;
            PollBusyFrames = 0;
            if (dispose) Shader?.Dispose();
            Shader = null;
        }

        public void Dispose() => ReleaseDeviceResources();

        /// <summary>
        /// 前に積んだ写しを GPU が終えていれば、そのときの判定結果を読んで <see cref="AboveGround"/> にします。
        /// 終えていなければ何もしません (待ちません)。毎フレーム、書き出しの前に呼びます。
        /// </summary>
        public void Poll(Device device)
        {
            if (!PollIssued || PollQuery is null || PollUnsupported) return;
            try
            {
                if (BlockingRead)
                {
                    // 積んだ処理を GPU へ流し、印が終わるまで待ちます。
                    while (!PollQuery.CheckStatus(true)) { }
                }
                else if (!PollQuery.CheckStatus(false)) return;
                if (PollSurfacePointer == IntPtr.Zero || PollLock is null)
                {
                    PollIssued = false;
                    return;
                }
                // 開ける描画先は、印が終わっていても装置が使用中と言うことがあります。そのときは待たずに次のフレームでもう一度開きます。
                bool wait = BlockingRead || !PollViaTarget || PollBusyFrames >= PollBusyLimit;
                int result = PollLock(PollSurfacePointer, out LockedRect locked, IntPtr.Zero, wait ? LockReadOnly : LockReadOnly | LockDoNotWait);
                if (result == WasStillDrawing)
                {
                    PollBusyFrames++;
                    return;
                }
                PollBusyFrames = 0;
                PollIssued = false;
                if (result < 0) Marshal.ThrowExceptionForHR(result);
                try
                {
                    // A8R8G8B8 は、メモリの上では B、G、R、A の順です。配列を作らないよう、4 バイトを 1 つの整数で読みます。
                    int packed = Marshal.ReadInt32(locked.Bits);
                    CabSun = (packed & 0xFF) / 255f;
                    Open = ((packed >> 8) & 0xFF) / 255f;
                    AboveGround = ((packed >> 16) & 0xFF) / 255f;
                    CoveredAbove = ((packed >> 24) & 0xFF) / 255f;
                    ReadCount++;
                }
                finally
                {
                    PollUnlock(PollSurfacePointer);
                }
            }
            catch (Exception)
            {
                GiveUpPoll();
            }
        }

        /// <summary>
        /// 読み戻しができないときに、以後は読み戻さず、地上として扱い続けます (局所光は夜だけ点きます)。運転台は日なた、覆いは無しとみなします。
        /// 写しを積むとき (IssuePoll) と読むとき (Poll) のどちらで失敗しても同じにします。最後に読んだ値 (トンネルの中なら地下) のまま残さないためです。
        /// </summary>
        private void GiveUpPoll()
        {
            PollUnsupported = true;
            PollIssued = false;
            AboveGround = 1f;
            Open = 1f;
            CabSun = 1f;
            CoveredAbove = 0f;
            // 覆いの判定にも「覆い無し」を 1 回渡し、地下とみなしたまま残らないようにします。
            ReadCount++;
        }

        /// <summary>
        /// 読み戻しの番なら、いま書き出した判定結果 (ProbeSurfaces[Current]) を読み戻し用の面へ写す処理を積み、そのあとに印を置きます。
        /// 書き出しの直後 (描画先を戻したあと) に呼びます。写しは GPU がそこまでの描画を終えてから行われ、CPU は待ちません。
        /// 読むのは印が終わってから (Poll) です。
        /// </summary>
        private void IssuePoll(Device device)
        {
            if (PollIssued || PollUnsupported) return;
            if (++FramesSincePoll < PollInterval) return;
            FramesSincePoll = 0;
            try
            {
                Surface source = ProbeSurfaces[Current];
                if (source is null) return;
                if (PollViaTarget)
                {
                    try
                    {
                        if (PollSurface is null) CreatePollSurface(device);
                        device.StretchRectangle(source, PollSurface, TextureFilter.None);
                    }
                    catch (SlimDXException)
                    {
                        // 開ける描画先を作れないか、StretchRect が通らない装置です。システムメモリの面と GetRenderTargetData に戻します。
                        ReleasePollSurface();
                        PollViaTarget = false;
                    }
                }
                if (!PollViaTarget)
                {
                    if (PollSurface is null) CreatePollSurface(device);
                    device.GetRenderTargetData(source, PollSurface);
                }
                PollBusyFrames = 0;
                if (PollQuery is null) PollQuery = new Query(device, QueryType.Event);
                PollQuery.Issue(Issue.End);
                PollIssued = true;
            }
            catch (Exception)
            {
                GiveUpPoll();
            }
        }

        /// <summary>読み戻し用の面を手放します (開ける描画先からシステムメモリの面へ切り替えるとき)。</summary>
        private void ReleasePollSurface()
        {
            PollSurface?.Dispose();
            PollSurface = null;
            PollSurfacePointer = IntPtr.Zero;
            PollLock = null;
            PollUnlock = null;
        }

        /// <summary>
        /// 読み戻し用の 1 画素の面と、それを開く口を用意します。最初の読み戻しの前に 1 回だけ作ります。
        /// PollViaTarget なら開ける描画先 (既定のプールなので、装置を失ったときに手放します)、そうでなければシステムメモリの面です。
        /// </summary>
        private void CreatePollSurface(Device device)
        {
            Surface surface = PollViaTarget
                ? Surface.CreateRenderTarget(device, 1, 1, Format.A8R8G8B8, MultisampleType.None, 0, true)
                : Surface.CreateOffscreenPlain(device, 1, 1, Format.A8R8G8B8, Pool.SystemMemory);
            try
            {
                IntPtr pointer = surface.ComPointer;
                IntPtr vtable = Marshal.ReadIntPtr(pointer);
                PollLock = Marshal.GetDelegateForFunctionPointer<LockRectDelegate>(Marshal.ReadIntPtr(vtable, 13 * IntPtr.Size));
                PollUnlock = Marshal.GetDelegateForFunctionPointer<UnlockRectDelegate>(Marshal.ReadIntPtr(vtable, 14 * IntPtr.Size));
                PollSurfacePointer = pointer;
                PollSurface = surface;
            }
            catch
            {
                surface.Dispose();
                PollLock = null;
                PollUnlock = null;
                PollSurfacePointer = IntPtr.Zero;
                throw;
            }
        }

        /// <summary>
        /// 直前に書き出した値を読み出します。調査用です。
        /// 自分の面をそのまま使い、取り直した面を Dispose することはしません。
        /// SlimDX は同じ COM ポインターに同じラッパーを返すので、取り直した面を Dispose すると
        /// 手元の面まで壊れ、以後の描画が D3DERR_INVALIDCALL で止まります。
        /// </summary>
        public float ReadValue(Device device) => ReadPixel(device, out float above, out _, out _, out _) ? above : -1;

        /// <summary>
        /// 直前に書き出した 4 つの値 (地上らしさ、近くの開け具合、運転台の日なた、上から見た覆い) を読み出します。調査用です。
        /// まだ書き出していなければ偽です。自分の面をそのまま使う点は <see cref="ReadValue"/> と同じです。
        /// </summary>
        public bool ReadPixel(Device device, out float above, out float open, out float cabSun, out float covered)
        {
            above = open = cabSun = covered = -1;
            Surface surface = ProbeSurfaces[Current];
            if (surface is null || Texture is null) return false;

            using (Surface readback = Surface.CreateOffscreenPlain(device, 1, 1, Format.A8R8G8B8, Pool.SystemMemory))
            {
                device.GetRenderTargetData(surface, readback);
                DataRectangle locked = readback.LockRectangle(LockFlags.ReadOnly);
                try
                {
                    int packed = locked.Data.Read<int>();
                    cabSun = (packed & 0xFF) / 255f;
                    open = ((packed >> 8) & 0xFF) / 255f;
                    above = ((packed >> 16) & 0xFF) / 255f;
                    covered = ((packed >> 24) & 0xFF) / 255f;
                    return true;
                }
                finally
                {
                    readback.UnlockRectangle();
                }
            }
        }

/// <summary>判定に使う点の数です。シェーダーの定数と合わせます。</summary>
        public const int PointCount = 8;

        /// <summary>
        /// 積んである写しと読み出しの印を捨て、次の判定ですぐに積み直します。ジャンプの直後に、跳ぶ前の場所の値を読まないためです。
        /// </summary>
        public void ForgetPoll()
        {
            PollIssued = false;
            FramesSincePoll = int.MaxValue / 2;
        }

        /// <summary>
        /// 判定の値を、指定した地上らしさ (0〜1) で埋めます。前の値として読む面も同じ値にするので、次の判定はこの値から寄せていきます。
        /// CPU から見た値 (<see cref="AboveGround"/>) も合わせます。地下で判定を止めていたあと (路線の指定の芯を出たとき) に、
        /// 6 フレームに 1 回の読み戻しを待たずに、その場所の区間の値から始めるために使います (仕様 6.8)。
        /// </summary>
        /// <param name="target">いま描いている面です。書き終えたら戻します。</param>
        /// <param name="viewport">呼び出し元の表示範囲です。書き終えたら戻します。</param>
        public void Seed(Device device, Surface target, Viewport viewport, float above)
        {
            if (Unsupported || target is null) return;
            float value = Math.Max(0f, Math.Min(1f, above));
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    if (!(Probes[i] is null)) continue;
                    Probes[i] = new Texture(device, 1, 1, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
                    ProbeSurfaces[i] = Probes[i].GetSurfaceLevel(0);
                }
                try
                {
                    // r: 地上らしさ、g: 近くの開け具合 (地下なら閉じている、地上なら開けているとみなします)、
                    // b: 運転台の日なた (地上らしさと同じ値から寄せます)、a: 上から見た覆い (次の判定で求め直すので 0)。
                    for (int i = 0; i < 2; i++)
                    {
                        device.SetRenderTarget(0, ProbeSurfaces[i]);
                        device.Clear(ClearFlags.Target, new Color4(0, value, value, value), 1, 0);
                    }
                }
                finally
                {
                    device.SetRenderTarget(0, target);
                    device.Viewport = viewport;
                }
                Cleared = true;
                Texture = Probes[Current];
                AboveGround = value;
                Open = value;
                CabSun = value;
                CoveredAbove = 0;
                // 積んだ写しと読み出しの印は、初期化する前の値を読むことがあるので捨てます。
                PollIssued = false;
                FramesSincePoll = 0;
            }
            catch (Exception exception)
            {
                Unsupported = true;
                Texture = null;
                Log.Write($"太陽が見えているかを判定できないため、以後は行いません。{exception.Message}");
            }
        }

        /// <summary>
        /// 日の差さない場所にいるかを書き出します。前方に並べた点のうち、
        /// いちばん日が当たっている点の値を使います。
        /// </summary>
        /// <param name="target">いま描いている面です。書き終えたら戻します。</param>
        /// <param name="viewport">呼び出し元の表示範囲です。書き終えたら戻します。</param>
        /// <param name="shadowAtlas">影マップです。</param>
        /// <param name="points">各点の影マップ上の座標と深度、w は影マップの中なら 1 です。</param>
        /// <param name="spreads">各点の、判定を散らす幅です。</param>
        /// <param name="biases">各点の、深度の許容差です。</param>
        /// <param name="follow">前の値から寄せる速さです。小さいほど一瞬の遮蔽に動じません。</param>
        /// <param name="extras">運転台の点と、上から見た覆いの点です。</param>
        public void Render(Device device, Surface target, Viewport viewport, Texture shadowAtlas,
            System.Numerics.Vector4[] points, float[] spreads, float[] biases, float follow, in ProbeExtras extras)
        {
            if (Unsupported || target is null || shadowAtlas is null) return;

            try
            {
                for (int i = 0; i < 2; i++)
                {
                    if (!(Probes[i] is null)) continue;
                    Probes[i] = new Texture(device, 1, 1, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
                    ProbeSurfaces[i] = Probes[i].GetSurfaceLevel(0);
                }

                if (Shader is null) Shader = ShaderSet.CompilePixelShader(device, "SunProbe.hlsl", "ps_3_0");

                int previous = Current;
                int next = 1 - Current;

                if (!Cleared)
                {
                    // 最初は日なたから始めます。読み込み直後に影が消えないようにするためです。上から見た覆い (a) は無しから始めます。
                    for (int i = 0; i < 2; i++)
                    {
                        device.SetRenderTarget(0, ProbeSurfaces[i]);
                        device.Clear(ClearFlags.Target, new Color4(0, 1, 1, 1), 1, 0);
                    }
                    device.SetRenderTarget(0, target);
                    device.Viewport = viewport;
                    Cleared = true;
                }

                SetStates(device, shadowAtlas, Probes[previous], points, spreads, biases, follow, in extras);
                device.SetRenderTarget(0, ProbeSurfaces[next]);
                device.Viewport = new Viewport(0, 0, 1, 1);

                try
                {
                    device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, Vertices);
                }
                finally
                {
                    device.SetRenderTarget(0, target);
                    device.Viewport = viewport;
                }

                Current = next;
                Texture = Probes[next];
                // 描画先を戻したので、読み戻しの番なら、いま書いた結果の写しと印をここで積みます。
                IssuePoll(device);
            }
            catch (Exception exception)
            {
                Unsupported = true;
                Texture = null;
                Log.Write($"太陽が見えているかを判定できないため、以後は行いません。{exception.Message}");
            }
        }

        private void SetStates(Device device, Texture shadowAtlas, Texture previous,
            System.Numerics.Vector4[] points, float[] spreads, float[] biases, float follow, in ProbeExtras extras)
        {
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
            device.SetRenderState(RenderState.AlphaTestEnable, false);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            // a に上から見た覆いの割合を書くので、アルファも書きます。
            device.SetRenderState(RenderState.ColorWriteEnable, (int)ColorWriteEnable.All);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);

            device.SetSamplerState(0, SamplerState.MinFilter, TextureFilter.Point);
            device.SetSamplerState(0, SamplerState.MagFilter, TextureFilter.Point);
            device.SetSamplerState(0, SamplerState.MipFilter, TextureFilter.None);
            device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Clamp);
            device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Clamp);
            device.SetTexture(0, shadowAtlas);

            device.SetSamplerState(1, SamplerState.MinFilter, TextureFilter.Point);
            device.SetSamplerState(1, SamplerState.MagFilter, TextureFilter.Point);
            device.SetSamplerState(1, SamplerState.MipFilter, TextureFilter.None);
            device.SetSamplerState(1, SamplerState.AddressU, TextureAddress.Clamp);
            device.SetSamplerState(1, SamplerState.AddressV, TextureAddress.Clamp);
            device.SetTexture(1, previous);

            // 上から見た地図です。無ければ影マップを代わりに結び (読んだ値は使いません)、覆いは 0 にします。
            bool hasCover = !(extras.CoverMap is null) && !(extras.CoverTaps is null);
            device.SetSamplerState(2, SamplerState.MinFilter, TextureFilter.Point);
            device.SetSamplerState(2, SamplerState.MagFilter, TextureFilter.Point);
            device.SetSamplerState(2, SamplerState.MipFilter, TextureFilter.None);
            device.SetSamplerState(2, SamplerState.AddressU, TextureAddress.Clamp);
            device.SetSamplerState(2, SamplerState.AddressV, TextureAddress.Clamp);
            device.SetTexture(2, hasCover ? extras.CoverMap : shadowAtlas);

            device.VertexShader = null;
            device.PixelShader = Shader;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;

            for (int i = 0; i < PointCount; i++)
            {
                System.Numerics.Vector4 point = i < points.Length ? points[i] : default;
                SetConstant(device, i, point.X, point.Y, point.Z, point.W);
            }
            SetConstant(device, 8, Pick(spreads, 0), Pick(spreads, 1), Pick(spreads, 2), Pick(spreads, 3));
            SetConstant(device, 9, Pick(spreads, 4), Pick(spreads, 5), Pick(spreads, 6), Pick(spreads, 7));
            SetConstant(device, 10, Pick(biases, 0), Pick(biases, 1), Pick(biases, 2), Pick(biases, 3));
            SetConstant(device, 11, Pick(biases, 4), Pick(biases, 5), Pick(biases, 6), Pick(biases, 7));
            SetConstant(device, 12, follow, extras.CabFollow, extras.ForceUnderground ? 1 : 0, hasCover ? 1 : 0);
            System.Numerics.Vector4 cab = extras.CabPoint;
            SetConstant(device, 13, cab.X, cab.Y, cab.Z, cab.W);
            SetConstant(device, 14, extras.CabSpread, extras.CabBias, SkyCover.MinTaps, extras.SunTestOff ? 1 : extras.SunTestCover);
            for (int i = 0; i < SkyCover.TapCount; i++)
            {
                System.Numerics.Vector4 tap = hasCover && i < extras.CoverTaps.Length ? extras.CoverTaps[i] : SkyCover.Unused;
                SetConstant(device, 15 + i, tap.X, tap.Y, tap.Z, tap.W);
            }
        }

        private static float Pick(float[] values, int index) => index < values.Length ? values[index] : 0;

        private void SetConstant(Device device, int register, float x, float y, float z, float w)
        {
            Constant4[0] = x;
            Constant4[1] = y;
            Constant4[2] = z;
            Constant4[3] = w;
            device.SetPixelShaderConstant(register, Constant4);
        }

        private struct ProbeVertex
        {
            public Vector4 Position;
            public Vector2 TexCoord;

            public ProbeVertex(float x, float y, float u, float v)
            {
                Position = new Vector4(x - 0.5f, y - 0.5f, 0, 1);
                TexCoord = new Vector2(u, v);
            }
        }
    }

    /// <summary>SunProbe の 1 回分の、運転台の点と上から見た覆いの入力です。配列は呼び出し元が使い回します。</summary>
    internal struct ProbeExtras
    {
        /// <summary>運転台の目の少し上の点の、影マップ座標 (xy)、深度 (z)、影マップの中なら w = 1 です。</summary>
        public System.Numerics.Vector4 CabPoint;

        /// <summary>運転台の点のまわり 9 か所を散らす幅 (影マップ座標) です。</summary>
        public float CabSpread;

        /// <summary>運転台の点の、深度の許容差です。</summary>
        public float CabBias;

        /// <summary>運転台の日なたを、前の値から寄せる速さ (0〜1) です。</summary>
        public float CabFollow;

        /// <summary>上から見た地図です。null なら覆いを数えません (覆いは 0)。</summary>
        public Texture CoverMap;

        /// <summary>覆いを調べる点です (SkyCover.TapCount 個。SkyCover.BuildTaps が書きます)。</summary>
        public System.Numerics.Vector4[] CoverTaps;

        /// <summary>上から見て全部覆われたまま進んだ所 (SkyCoverJudge) か、昼なのに背景が真っ黒な所 (BackgroundCue) で、太陽の向きによらず地下とみなすかどうかです。</summary>
        public bool ForceUnderground;

        /// <summary>影マップによる太陽の判定を使わず、地上とみなすかどうかです (時刻による変化で、太陽が地平線の近くか下にあるとき)。</summary>
        public bool SunTestOff;

        /// <summary>
        /// 影マップによる太陽の判定を使うのに要る、上から見た覆いの割合 (0〜1 未満) です。0 なら覆いを見ません (今までどおり)。
        /// 太陽が低いとき (DayLight.SunProbeCoverNeeded) に、覆いがこの割合に届かない所を地上とみなすために使います。
        /// </summary>
        public float SunTestCover;
    }
}
