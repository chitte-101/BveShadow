using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using SlimDX.Direct3D9;

using BveShadow.Core;

using NMatrix = System.Numerics.Matrix4x4;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 同じモデルを何か所にも置いた物を、1 回の描画でまとめて描く (ハードウェアのインスタンス) ための、置き場所ごとの値の頂点バッファーです。
    /// 1 か所は 64 バイトで、モデル座標からカメラ空間への変換の 1〜3 列目と、予備の float4 です (シェーダーの TEXCOORD4〜7、stream 1)。
    /// 変換の 4 列目は (0, 0, 0, 1) なので送りません (BVE の置き場所の変換は回転・拡大と平行移動だけです)。
    /// 既定のプールの動的なバッファーなので、装置を失ったときと作り直すときに手放します (<see cref="Release"/>)。
    /// フレームで初めて書くときは Discard で開き、そのあとは NoOverwrite で後ろへ足します。足りなくなったら 2 倍に広げます。
    /// 頂点の宣言 (FVF の頂点 + stream 1 の TEXCOORD4〜7) も、頂点の形式ごとにここで作って持ちます。
    /// 毎フレームの経路では確保しません (書き込みの作業用の配列とバッファーは、足りなくなったときだけ作り直します)。
    /// </summary>
    internal sealed class InstanceBuffer
    {
        /// <summary>1 か所ぶんの大きさ [byte] です。</summary>
        public const int Stride = 64;

        private const int FloatsPerInstance = InstanceGrouping.FloatsPerInstance;
        private const int InitialCapacity = 4096;

        // バッファーを SlimDX の Lock を使わずに開きます。Lock は開くたびに DataStream を作るためです。
        // IDirect3DVertexBuffer9 の公開 COM インターフェースのスロット (11: Lock、12: Unlock) を直接呼びます (SunProbe の LockRect と同じ考えです)。
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int LockDelegate(IntPtr buffer, int offset, int size, out IntPtr data, int flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int UnlockDelegate(IntPtr buffer);

        private const int LockNoOverwrite = 0x1000;
        private const int LockDiscard = 0x2000;

        private VertexBuffer Buffer;
        private IntPtr BufferPointer;
        private LockDelegate LockBuffer;
        private UnlockDelegate UnlockBuffer;

        /// <summary>バッファーに入る置き場所の数です。</summary>
        private int Capacity;

        /// <summary>前に Discard で開いてから書いた置き場所の数です。次はこの後ろへ足します。</summary>
        private int Used;

        /// <summary>このフレームでもう書いたかどうかです。偽なら、次は Discard で開きます。</summary>
        private bool WrittenThisFrame;

        /// <summary>このフレームで入りきらずに先頭へ戻ったかどうかです。次のフレームの初めに 2 倍に広げます。</summary>
        private bool GrowPending;

        /// <summary>まだバッファーへ送っていない置き場所の値です。<see cref="Upload"/> でまとめて送ります。</summary>
        private float[] Staging = new float[InitialCapacity * FloatsPerInstance];

        /// <summary>まだ送っていない置き場所の数です。</summary>
        public int Count { get; private set; }

        /// <summary>このフレームで送った置き場所の数です (調査用)。</summary>
        public int FrameInstances { get; private set; }

        /// <summary>インスタンスで描けないことが分かったかどうかです。装置を作り直したら、もう一度試します。</summary>
        public bool Unavailable { get; private set; }

        /// <summary>インスタンスで描けない理由を、1 回だけログに書いたかどうかです。装置を作り直しても書き直しません。</summary>
        private bool Logged;

        /// <summary>装置がインスタンスに対応するかを調べたかどうかです (<see cref="CheckDevice"/>)。装置を作り直したら調べ直します。</summary>
        private bool DeviceChecked;

        // 頂点の形式 (FVF) ごとの宣言です。作れなかった形式は null を持ちます。形式は数種類なので、並べて順に探します。
        private VertexFormat[] DeclarationFormats = new VertexFormat[4];
        private VertexDeclaration[] Declarations = new VertexDeclaration[4];
        private int DeclarationCount;

        /// <summary>インスタンスで描けないことをログに書いた頂点の形式です。装置を作り直しても、同じことは書き直しません。</summary>
        private readonly List<VertexFormat> LoggedFormats = new List<VertexFormat>();

        // いま装置に設定してある物です。同じものを設定し直さないために覚えます。End で忘れます。
        private VertexDeclaration BoundDeclaration;
        private ModelInfo BoundModel;
        private bool Active;

        /// <summary>フレームの初めに呼びます。まだ送っていない値を捨て、次に書くときは Discard で開きます。</summary>
        public void BeginFrame(Device device)
        {
            Count = 0;
            FrameInstances = 0;
            WrittenThisFrame = false;
            if (GrowPending && Buffer != null)
            {
                GrowPending = false;
                // 前のフレームで入りきらなかったので、広げて作り直します。前のフレームの描画が使っている間は、装置が手放さずに持っています。
                try
                {
                    CreateBuffer(device, Capacity * 2);
                }
                catch (Exception ex)
                {
                    Fail("置き場所のバッファーを広げられない", ex);
                }
            }
        }

        /// <summary>置き場所を 1 つ足します (モデル座標からカメラ空間への変換)。<see cref="Upload"/> で送ります。</summary>
        public void Add(in NMatrix m)
        {
            int at = Count * FloatsPerInstance;
            if (at + FloatsPerInstance > Staging.Length) Array.Resize(ref Staging, Staging.Length * 2);
            // 列ごとに並べます。シェーダーは dot(位置, 列) でカメラ空間の x、y、z を求めます。
            InstanceGrouping.Pack(in m, Staging, at);
            Count++;
        }

        /// <summary>置き場所を 1 つ足し、予備の値の 1 つ目 (シェーダーの TEXCOORD7.x) に extra を入れます (重ね描きの重みなど)。</summary>
        public void Add(in NMatrix m, float extra)
        {
            int at = Count * FloatsPerInstance;
            Add(in m);
            Staging[at + 12] = extra;
        }

        /// <summary>まだ送っていない置き場所を捨てます。</summary>
        public void ClearStaged() => Count = 0;

        /// <summary>
        /// 足した置き場所をバッファーへ送り、送った先頭の置き場所の番号を返します (足した順の 0 番目が、その番号になります)。
        /// 送れなければ −1 を返し、それ以後はインスタンスで描きません (<see cref="Unavailable"/>)。
        /// </summary>
        public int Upload(Device device)
        {
            int count = Count;
            if (count == 0) return Used;
            try
            {
                if (Buffer is null || count > Capacity)
                {
                    int capacity = Math.Max(InitialCapacity, Capacity);
                    while (capacity < count) capacity *= 2;
                    CreateBuffer(device, capacity);
                }

                int flags = LockNoOverwrite;
                if (!WrittenThisFrame || Used + count > Capacity)
                {
                    // このフレームで初めて書くか、後ろに入りきらないときは、新しい場所を貰って先頭から書きます。
                    // 前に書いた所を GPU がまだ読んでいても、Discard ならその中身は残ります。
                    if (WrittenThisFrame) GrowPending = true;
                    flags = LockDiscard;
                    Used = 0;
                    WrittenThisFrame = true;
                }

                int result = LockBuffer(BufferPointer, Used * Stride, count * Stride, out IntPtr data, flags);
                if (result < 0) Marshal.ThrowExceptionForHR(result);
                try
                {
                    Marshal.Copy(Staging, 0, data, count * FloatsPerInstance);
                }
                finally
                {
                    UnlockBuffer(BufferPointer);
                }
                int first = Used;
                Used += count;
                FrameInstances += count;
                Count = 0;
                return first;
            }
            catch (Exception ex)
            {
                Count = 0;
                Fail("置き場所の値を送れない", ex);
                return -1;
            }
        }

        /// <summary>
        /// 装置がインスタンスで描けるかどうかを、装置ごとに 1 回だけ調べます。描けなければ、ログに 1 行書いて偽を返します (それ以後は 1 つずつ描きます)。
        /// Direct3D 9 のインスタンス (SetStreamSourceFrequency) は、頂点をハードウェアで処理する装置だけが対応します。
        /// 置き場所は 1 本のバッファーの途中から読む (SetStreamSource の offset) ので、その機能 (D3DDEVCAPS2_STREAMOFFSET) と、頂点の流れが 2 本以上あることも見ます。
        /// </summary>
        public bool CheckDevice(Device device)
        {
            if (Unavailable) return false;
            if (DeviceChecked) return true;
            DeviceChecked = true;
            try
            {
                CreateFlags flags = device.CreationParameters.BehaviorFlags;
                bool software = (flags & CreateFlags.SoftwareVertexProcessing) != 0
                    || (flags & CreateFlags.MixedVertexProcessing) != 0 && device.SoftwareVertexProcessing;
                if (software)
                {
                    Fail("頂点をソフトウェアで処理する装置");
                    return false;
                }
                Capabilities caps = device.Capabilities;
                if ((caps.DeviceCaps2 & DeviceCaps2.StreamOffset) == 0 || caps.MaxStreams < 2)
                {
                    Fail("頂点のバッファーを途中から読めないか、頂点の流れが 1 本しかない装置");
                    return false;
                }
                return true;
            }
            catch (SlimDX.SlimDXException ex)
            {
                Fail("装置の作り方を読めない", ex);
                return false;
            }
        }

        /// <summary>
        /// このモデルをインスタンスで描けるかどうかです。面ごとに直接描けるモデルで、頂点の形式の宣言を作れるときに真です。
        /// 頂点の形式ごとの宣言は、初めて見た形式のときにここで作ります。
        /// </summary>
        public bool Supports(Device device, ModelInfo model)
            => !Unavailable && model.CanInstance && Declaration(device, model.DirectVertexFormat) != null;

        /// <summary>
        /// モデルの頂点とインデックス (stream 0) と、送った置き場所の first から count か所 (stream 1) を装置に設定し、
        /// stream 0 を count 回、stream 1 を 1 か所に 1 つずつ読むようにします。設定できなければ偽です (呼ぶ側は、その組の記録を 1 つずつ描きます)。
        /// 装置が設定を受け付けなければ、ログに 1 行書いて、それ以後はインスタンスで描きません。
        /// </summary>
        public bool Bind(Device device, ModelInfo model, int first, int count)
        {
            if (Unavailable || Buffer is null) return false;
            VertexDeclaration declaration = Declaration(device, model.DirectVertexFormat);
            if (declaration is null) return false;
            if (!ReferenceEquals(model, BoundModel))
            {
                if (!model.BindInstanced(device)) return false;
                BoundModel = model;
            }
            // 途中で失敗しても End で 1 に戻すよう、先に印を付けます。
            Active = true;
            try
            {
                if (!ReferenceEquals(declaration, BoundDeclaration))
                {
                    device.VertexDeclaration = declaration;
                    BoundDeclaration = declaration;
                }
                device.SetStreamSource(1, Buffer, first * Stride, Stride);
                device.SetStreamSourceFrequency(0, count, StreamSource.IndexedData);
                device.SetStreamSourceFrequency(1, 1, StreamSource.InstanceData);
                return true;
            }
            catch (SlimDX.SlimDXException ex)
            {
                Fail("置き場所の読み方を装置に設定できない", ex);
                End(device);
                return false;
            }
        }

        /// <summary>
        /// インスタンスの設定を元に戻します (stream 0 と 1 の頻度を 1 に、stream 1 を空に)。まとめて描く工程の終わりと、
        /// 同じ工程で 1 つずつ描く物を挟む前に、必ず呼びます。頂点の宣言は、次に描く物が自分の形式を設定し直します。
        /// </summary>
        public void End(Device device)
        {
            BoundModel = null;
            BoundDeclaration = null;
            if (!Active) return;
            Active = false;
            device.ResetStreamSourceFrequency(0);
            device.ResetStreamSourceFrequency(1);
            device.SetStreamSource(1, null, 0, 0);
        }

        /// <summary>頂点の形式 (FVF) の宣言に、stream 1 の置き場所の値 (TEXCOORD4〜7、float4) を足した宣言を返します。作れなければ null です。</summary>
        private VertexDeclaration Declaration(Device device, VertexFormat format)
        {
            for (int i = 0; i < DeclarationCount; i++)
            {
                if (DeclarationFormats[i] == format) return Declarations[i];
            }

            // 形式ごとに 1 回だけ作ります (ここは毎フレームの経路ではありません)。
            VertexDeclaration created = null;
            try
            {
                var elements = new List<VertexElement>();
                foreach (VertexElement element in D3DX.DeclaratorFromFVF(format))
                {
                    if (element.Stream == 0xFF || element.Type == DeclarationType.Unused) break;
                    // TEXCOORD4 から先を自分で使うモデルは、置き場所の値と重なるので 1 つずつ描きます。
                    if (element.Usage == DeclarationUsage.TextureCoordinate && element.UsageIndex >= 4)
                    {
                        elements = null;
                        break;
                    }
                    elements.Add(element);
                }
                if (elements != null && elements.Count > 0)
                {
                    for (int row = 0; row < 4; row++)
                    {
                        elements.Add(new VertexElement(1, (short)(row * 16), DeclarationType.Float4, DeclarationMethod.Default, DeclarationUsage.TextureCoordinate, (byte)(4 + row)));
                    }
                    elements.Add(VertexElement.VertexDeclarationEnd);
                    created = new VertexDeclaration(device, elements.ToArray());
                }
                else if (!LoggedFormats.Contains(format))
                {
                    LoggedFormats.Add(format);
                    Log.Write($"頂点の形式 {format} のモデルは、インスタンスで描かずに 1 つずつ描きます (テクスチャ座標が多すぎるか、形式が分かりません)。");
                }
            }
            catch (Exception ex)
            {
                created?.Dispose();
                created = null;
                if (!LoggedFormats.Contains(format))
                {
                    LoggedFormats.Add(format);
                    Log.Write($"頂点の形式 {format} のインスタンスの宣言を作れないので、そのモデルは 1 つずつ描きます。", ex);
                }
            }

            if (DeclarationCount >= DeclarationFormats.Length)
            {
                Array.Resize(ref DeclarationFormats, DeclarationFormats.Length * 2);
                Array.Resize(ref Declarations, Declarations.Length * 2);
            }
            DeclarationFormats[DeclarationCount] = format;
            Declarations[DeclarationCount] = created;
            DeclarationCount++;
            return created;
        }

        private void CreateBuffer(Device device, int capacity)
        {
            ReleaseBuffer(true);
            var buffer = new VertexBuffer(device, capacity * Stride, Usage.Dynamic | Usage.WriteOnly, VertexFormat.None, Pool.Default);
            try
            {
                IntPtr pointer = buffer.ComPointer;
                IntPtr vtable = Marshal.ReadIntPtr(pointer);
                LockBuffer = Marshal.GetDelegateForFunctionPointer<LockDelegate>(Marshal.ReadIntPtr(vtable, 11 * IntPtr.Size));
                UnlockBuffer = Marshal.GetDelegateForFunctionPointer<UnlockDelegate>(Marshal.ReadIntPtr(vtable, 12 * IntPtr.Size));
                BufferPointer = pointer;
                Buffer = buffer;
                Capacity = capacity;
                Used = 0;
                WrittenThisFrame = false;
            }
            catch
            {
                buffer.Dispose();
                LockBuffer = null;
                UnlockBuffer = null;
                BufferPointer = IntPtr.Zero;
                throw;
            }
        }

        private void ReleaseBuffer(bool dispose)
        {
            if (dispose) Buffer?.Dispose();
            Buffer = null;
            BufferPointer = IntPtr.Zero;
            LockBuffer = null;
            UnlockBuffer = null;
            Capacity = 0;
            Used = 0;
            WrittenThisFrame = false;
        }

        /// <summary>インスタンスで描けないことを、1 回だけログに書きます。それ以後は 1 つずつ描きます。</summary>
        public void Fail(string what, Exception ex = null)
        {
            Unavailable = true;
            if (Logged) return;
            Logged = true;
            string message = $"同じモデルをまとめて描く (インスタンス) ことができない ({what}) ため、影マップ・ガラス・AO の奥行きは 1 つずつ描きます。";
            if (ex is null) Log.Write(message);
            else Log.Write(message, ex);
        }

        /// <summary>
        /// バッファーと頂点の宣言を手放します。装置を失ったときと作り直すときに呼びます。
        /// 作り直したあとは、前の装置の物を解放すると落ちるので、dispose を偽にして手放すだけにします。
        /// </summary>
        public void Release(bool dispose)
        {
            ReleaseBuffer(dispose);
            for (int i = 0; i < DeclarationCount; i++)
            {
                if (dispose) Declarations[i]?.Dispose();
                Declarations[i] = null;
            }
            DeclarationCount = 0;
            BoundDeclaration = null;
            BoundModel = null;
            Active = false;
            Count = 0;
            GrowPending = false;
            // 装置を作り直したら、できなかったことをもう一度試します。
            Unavailable = false;
            DeviceChecked = false;
        }
    }
}
