using System;
using System.Collections;
using System.Collections.Generic;

using SlimDX;
using SlimDX.Direct3D9;

using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;

namespace BveShadow.Rendering
{
    internal struct DrawRecord
    {
        public ModelInfo Model;

        /// <summary>モデル座標からカメラ空間への変換 (D3D の World × View) です。</summary>
        public NMatrix ModelToCamera;

        public Cull CullMode;

        /// <summary>BVE がこのモデルを描いたときに固定機能ライティングが有効だったかどうかです。</summary>
        public bool Lighting;

        /// <summary>BVE がこのモデルを描いたときの深度の扱いです。背景として描かれたものを見分けるために記録します。</summary>
        public int ZEnable;
        public bool ZWrite;
        public int ZFunc;

        /// <summary>BVE がこのモデルに使ったアルファテストの基準値 (0〜1) です。0 ならアルファテストなしです。</summary>
        public float AlphaRef;

        /// <summary>
        /// 合成の重みにアルファを使っているかどうかです。
        /// これが真のときだけ、アルファはその面が画素を覆う割合を表します。
        /// 合成を有効にしたまま One/Zero で塗っている面は、アルファが薄くても画素を覆いきっています。
        /// </summary>
        public bool BlendsByAlpha;

        /// <summary>BVE がこのモデルをアルファ合成で描いたかどうかです。</summary>
        public bool AlphaBlend;

        /// <summary>BVE が深度を書かずに描いた半透明パスのモデルかどうかです。影を落とすかは、面のアルファと設定で判定します。</summary>
        public bool TransparentPass;

        /// <summary>
        /// 路線が Signal[].Put で置いた信号として描かれたかどうかです。
        /// これは自列車の閉塞の現示を出す信号です。Structure[].Put で飾りとして置いた信号は、
        /// 同じモデルを使っていても偽になります。
        /// </summary>
        public bool IsOwnSignal;

        /// <summary>
        /// 信号の光芒 (グレア) の板として描かれたかどうかです。BVE が距離に応じて透明度と描く回を
        /// 描くたびに変えるので、影を落とす元にも受ける面にも数えません。
        /// </summary>
        public bool IsSignalGlare;

        /// <summary>
        /// 他の列車や信号のように、フレームごとに位置や形が変わりうる物かどうかです。
        /// 動かない物 (建物・線路・ホームなど) の影は取っておいて使い回すので、これが真の物だけを毎フレーム描き足します。
        /// </summary>
        public bool IsDynamic;

        /// <summary>
        /// BVE がこのモデルを描いたときに当たっていた光 (光源 0 番の空の光と直射光) です。路線の指定で光をブロックごとに変えるので、
        /// 影・AO の計算は、この光で BVE が描いた明るさを求め直します (仕様 6.7 の 16)。
        /// 分からないとき (最初の光の設定より前に描かれた物) は NaN で、描画側は画面全体の光を使います。
        /// </summary>
        public NVector3 LightAmbient, LightDiffuse;
    }

    /// <summary>
    /// ObjectDrawer.Draw の間に BVE が描いたモデルを記録します。
    /// 記録したものを、描画の最後に影マップと影の重ね描きでもう一度描きます。
    /// </summary>
    internal sealed class FrameRecorder
    {
        private readonly ModelInfoCache Cache;

        /// <summary>
        /// このフレームの記録です。先頭の RecordCount 件だけが使われています。足りなくなったら 2 倍に広げます。
        /// List ではなく配列で持つのは、影マップや AO で何千件も読むときに、1 件ずつ写さずに参照で読める (<see cref="RecordArray"/>) ようにするためです。
        /// フレームの初めに中身を消さず (使った件数を 0 に戻すだけ)、前のフレームより減った分だけをフレームの終わりに空けます。
        /// </summary>
        private DrawRecord[] Records = new DrawRecord[4096];
        private int RecordCount;

        /// <summary>前のフレームの終わりに使っていた件数です。減った分を空けるのに使います。</summary>
        private int UsedRecords;

        private readonly RecordView View;

        private int SuppressDepth;

        // 1 つのモデルを描く間だけ状態を変えるので、戻すための値をここに持ちます。
        private bool Overridden;
        private int SavedAlphaBlend;
        private int SavedAlphaTest;
        private int SavedAlphaRef;
        private int SavedAlphaFunc;

        /// <summary>
        /// ApplyClip で実際に変えた状態です。BVE の値と同じだった状態は設定し直さず、戻すときも触りません
        /// (描くモデルごとに D3D を呼ぶので、要らない呼び出しを省きます)。
        /// </summary>
        private ClipStates Changed;

        [Flags]
        private enum ClipStates
        {
            None = 0,
            AlphaBlend = 1,
            AlphaTest = 2,
            AlphaFunc = 4,
            AlphaRef = 8,
        }

        /// <summary>
        /// 抜けのあるテクスチャを使った面を、BVE にアルファテストで硬く抜かせるかどうかです。
        /// BVE はすべての面をアルファ合成で描き、アルファテストの基準値も 1/255 しかないため、
        /// 柵や木の縁が必ずぼけます。ぼけた画素は背景と混ざるので、その裏に影があると縁が白く浮きます。
        /// </summary>
        public bool ClipCutouts { get; set; }

        /// <summary>
        /// アルファを持つ面をすべて硬く抜かせるかどうかです。
        /// 縁はいちばんはっきりしますが、一様に薄い板まで不透明になります。
        /// </summary>
        public bool ClipEverything { get; set; }

        /// <summary><see cref="ClipCutouts"/> のときに、どのアルファから先を描くかです。</summary>
        public float ClipAlpha { get; set; } = 0.5f;

        public FrameRecorder(ModelInfoCache cache)
        {
            Cache = cache;
            View = new RecordView(this);
        }

        public bool IsRecording { get; private set; }
        public IReadOnlyList<DrawRecord> Draws => View;

        /// <summary>
        /// 記録の入れ物そのものです。先頭の Draws.Count 件だけが、このフレームの記録です。
        /// 影マップや AO で何千件も読むときに、1 件ずつ写さずに参照で読む (ref readonly) ためのものです。書き換えないでください。
        /// </summary>
        public DrawRecord[] RecordArray => Records;

        /// <summary>記録の入れ物を、確保せずに IReadOnlyList として見せる物です。数と中身は、読むたびに FrameRecorder のものを見ます。</summary>
        private sealed class RecordView : IReadOnlyList<DrawRecord>
        {
            private readonly FrameRecorder Owner;

            public RecordView(FrameRecorder owner) => Owner = owner;

            public int Count => Owner.RecordCount;

            public DrawRecord this[int index]
            {
                get
                {
                    if ((uint)index >= (uint)Owner.RecordCount) throw new ArgumentOutOfRangeException(nameof(index));
                    return Owner.Records[index];
                }
            }

            public IEnumerator<DrawRecord> GetEnumerator()
            {
                for (int i = 0; i < Owner.RecordCount; i++) yield return Owner.Records[i];
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private void AddRecord(in DrawRecord record)
        {
            if (RecordCount >= Records.Length) Array.Resize(ref Records, Records.Length * 2);
            Records[RecordCount++] = record;
        }

        /// <summary>このフレームで呼ばれた Model.Draw の内訳です。調査用です。</summary>
        public int TotalCalls { get; private set; }
        public int TransparentPassCalls { get; private set; }
        public int SuppressedCalls { get; private set; }
        public int UnsupportedModelCalls { get; private set; }

        /// <summary>2 回目 (半透明パス) の描画のうち、描く面が残っていないので記録しなかった回数です。</summary>
        public int EmptyLateCalls { get; private set; }

        /// <summary>PutBetween で置いたストラクチャーの描画の回数です。</summary>
        public int DeformedCalls { get; private set; }

        /// <summary>PutBetween の置き場所ごとに複製している形の数です。</summary>
        public int DeformedShapes => Cache.DeformedCount;

        private int FrameIndex;

        /// <summary>
        /// Signal[].Put の信号を描いている最中なら 1 以上です。
        /// 信号の描画メソッドの前後で増減させ、その間の Model.Draw に印を付けます。
        /// </summary>
        public int SignalDepth { get; set; }

        /// <summary>信号の光芒の板を描いている最中なら 1 以上です。</summary>
        public int GlareDepth { get; set; }

        /// <summary>
        /// 地面に固定した座標系を作り直した回数です (ジャンプ、原点の移し替え、シナリオの読み直し)。
        /// 変わったら、その座標系で描いて取っておいた影マップは別の場所のものなので、使い回せません。
        /// </summary>
        public int AnchorEpoch { get; set; }

        /// <summary>
        /// 地面に固定した座標系の向きまで作り直した回数です (ジャンプ、シナリオの読み直し)。
        /// 原点だけを移したときは増えません。地面に対して固定した光の向きは、これが変わるまで使い続けます。
        /// </summary>
        public int AnchorOrientationEpoch { get; set; }

        /// <summary>
        /// 地面に固定した座標系の +Z の、BVE の向き [度] (路線の初めの直線から時計回り) です。線路の形が分からなければ NaN です。
        /// AnchorOrientationEpoch が変わったときにだけ求め直します。
        /// </summary>
        public double AnchorHeading { get; set; } = double.NaN;

        /// <summary>自列車の所の線路の、BVE の向き [度] です。分からなければ NaN です。</summary>
        public double TrainHeading { get; set; } = double.NaN;

        /// <summary>
        /// BVE の描画の基準 (列車のいるブロックの座標) の +Z の、BVE の向き [度] です。分からなければ NaN です。
        /// 地面に固定した座標系が使えないフレームで、太陽の向きを列車のいるブロックの座標で決めるのに使います。
        /// </summary>
        public double BaseHeading { get; set; } = double.NaN;

        /// <summary>他の列車 (Train.DrawCars) を描いている最中かどうかです。入れ子に備えて数で持ちます。</summary>
        public int TrainDepth { get; set; }

        /// <summary>StructureDrawer.Draw に渡されたビュー行列です。ブロック座標系からカメラへの変換です。</summary>
        public NMatrix? StructureView { get; private set; }

        /// <summary>
        /// 地面に固定した座標系から、いまのストラクチャーの基準の座標系への変換です。
        /// BVE はブロック (25 m) ごとに描画の基準を付け替えるので、その付け替えを打ち消すのに使います。
        /// </summary>
        public NMatrix AnchorToBase { get; set; } = NMatrix.Identity;

        /// <summary>
        /// 地面に固定した座標系の原点を、数 km ごとに今の場所へ移した分の合計です (移す前の座標 = 移したあとの座標 + この値)。
        /// 原点だけを移したとき (向きは同じ) は AnchorEpoch を進めず、ここへ足します。影マップの描き手は、取っておいた影と光の向きを捨てずに、
        /// 位置合わせだけを移した分だけずらして使い続けます。
        /// </summary>
        public Core.StableOrigin AnchorOrigin { get; private set; }

        /// <summary>地面に固定した座標系の原点を shift だけ移したことを知らせます (移す前の座標 = 移したあとの座標 + shift)。</summary>
        public void Reorigin(NVector3 shift)
        {
            AnchorOrigin = AnchorOrigin.Add(shift);
        }

        /// <summary>
        /// 線路に沿った点です。ストラクチャーの基準の座標系で、描画範囲の各ブロックの起点の少し上を指します。
        /// 日の差さない場所かを、カーブしたトンネルでも線路の上で調べるのに使います。
        /// </summary>
        public List<System.Numerics.Vector3> TrackPoints { get; } = new List<System.Numerics.Vector3>(64);

        /// <summary>
        /// いま装置に当てている光 (BveShadow がブロックごとに設定した光源 0 番の空の光と直射光) です。記録する描画に写します。
        /// フレームの初めは NaN (分からない) です。
        /// </summary>
        public NVector3 CurrentLightAmbient { get; private set; } = new NVector3(float.NaN);
        public NVector3 CurrentLightDiffuse { get; private set; } = new NVector3(float.NaN);

        /// <summary>いま装置に当てている光を覚えます。このあとに記録する描画は、この光で描かれたものとします。</summary>
        public void SetCurrentLight(NVector3 diffuse, NVector3 ambient)
        {
            CurrentLightDiffuse = diffuse;
            CurrentLightAmbient = ambient;
        }

        /// <summary>いま当てている光を「分からない」にします。</summary>
        public void ClearCurrentLight()
        {
            CurrentLightDiffuse = new NVector3(float.NaN);
            CurrentLightAmbient = new NVector3(float.NaN);
        }

        public void BeginFrame()
        {
            RecordCount = 0;
            FrameIndex++;
            // 10 秒ほど描かれなかった PutBetween の形を、1 秒に 1 回ほど捨てます。
            if (FrameIndex % 60 == 0) Cache.SweepDeformed(FrameIndex, 600);
            DeformedCalls = 0;
            StructureView = null;
            SuppressDepth = 0;
            SignalDepth = 0;
            GlareDepth = 0;
            TrainDepth = 0;
            ClearCurrentLight();
            TotalCalls = 0;
            TransparentPassCalls = 0;
            SuppressedCalls = 0;
            UnsupportedModelCalls = 0;
            EmptyLateCalls = 0;
            IsRecording = true;
        }

        public void EndFrame()
        {
            IsRecording = false;
            // 前のフレームより記録が減ったときだけ、使わなくなった所のモデルへの参照を空けます (毎フレーム全部を消すと、何百 KB も書くためです)。
            if (UsedRecords > RecordCount) Array.Clear(Records, RecordCount, Math.Min(UsedRecords, Records.Length) - RecordCount);
            UsedRecords = RecordCount;
        }

        /// <summary>背景 (空) の描画中は記録しません。</summary>
        public void PushSuppress() => SuppressDepth++;

        public void PopSuppress() => SuppressDepth = Math.Max(0, SuppressDepth - 1);

        /// <summary>
        /// このモデルを、アルファ合成ではなくアルファテストで描かせます。
        /// マテリアル自体が半透明な面を含むモデル (窓ガラスなど) は、わざと透かしているので触りません。
        /// </summary>
        /// <summary>
        /// このモデルを、BVE のアルファ合成ではなくアルファテストで描かせます。
        ///
        /// BVE はすべての面をアルファ合成で描き、アルファテストの基準値も 1/255 しかないため、
        /// 柵や木の縁が必ずぼけます。ぼけた画素は背景と混ざるので、その裏に影があると縁が浮きます。
        ///
        /// 手の入れ方は 2 段階です。
        /// 絵のある面がすべて抜きのモデルは、合成そのものを切ります。縁がいちばん硬くなります。
        /// 抜きの面と、合成に頼った面が同居するモデル (ホームドアの枠とガラスなど) は、
        /// 合成を残したまま基準値だけ上げます。BVE はモデルを 1 回で描くので、合成を切ると
        /// 同居している面まで巻き込むためです。基準値を上げるだけなら、薄い面はそのまま残り、
        /// 拡大や縮小でできた半端な画素だけが落ちます。
        /// </summary>
        private void ApplyClip(Device device, ModelInfo info, bool transparentPass)
        {
            // ルールでの指定がいちばん強く、次に設定です。
            if (info.NeverHardCutout) return;

            // 2 回目 (半透明パス) で描かれるのは、マテリアルのアルファが 1 未満の面だけです。
            // ガラスのようにわざと薄くした面なので、合成を切ると消えたり不透明になったりします。
            if (transparentPass && !info.ForceHardCutout) return;

            bool dropBlend;
            if (info.ForceHardCutout)
            {
                dropBlend = true;
            }
            else if (!ClipCutouts)
            {
                return;
            }
            else if (ClipEverything)
            {
                if (!info.HasCutout) return;
                dropBlend = true;
            }
            else if (info.AllStencil && !info.HasSoftTranslucent)
            {
                dropBlend = true;
            }
            else
            {
                // ぼかした絵の面が同居するモデルは、合成を切るとその面がまだらになるので触りません。
                return;
            }

            SavedAlphaBlend = device.GetRenderState(RenderState.AlphaBlendEnable);
            SavedAlphaTest = device.GetRenderState(RenderState.AlphaTestEnable);
            SavedAlphaRef = device.GetRenderState(RenderState.AlphaRef);
            SavedAlphaFunc = device.GetRenderState(RenderState.AlphaFunc);
            Overridden = true;
            Changed = ClipStates.None;

            if (dropBlend)
            {
                if (SavedAlphaBlend != 0)
                {
                    device.SetRenderState(RenderState.AlphaBlendEnable, false);
                    Changed |= ClipStates.AlphaBlend;
                }
                ClippedModels++;
            }
            else
            {
                TestedModels++;
            }

            // BVE がもう同じ値にしている状態は設定し直しません (D3D の TRUE は 1 です)。列挙の値は int で渡します (箱を作らないため)。
            if (SavedAlphaTest != 1)
            {
                device.SetRenderState(RenderState.AlphaTestEnable, true);
                Changed |= ClipStates.AlphaTest;
            }
            if (SavedAlphaFunc != (int)Compare.GreaterEqual)
            {
                device.SetRenderState(RenderState.AlphaFunc, (int)Compare.GreaterEqual);
                Changed |= ClipStates.AlphaFunc;
            }
            int alphaRef = ClipAlphaRef;
            if (SavedAlphaRef != alphaRef)
            {
                device.SetRenderState(RenderState.AlphaRef, alphaRef);
                Changed |= ClipStates.AlphaRef;
            }
        }

        /// <summary>合成を切って描かせたモデルの数です。調査データに出します。</summary>
        public static int ClippedModels { get; private set; }

        /// <summary>合成は残し、基準値だけ上げて描かせたモデルの数です。</summary>
        public static int TestedModels { get; private set; }

        /// <summary>アルファテストで描かせた基準値です。影マスクも同じ値で抜きます。</summary>
        private int ClipAlphaRef => Math.Max(1, Math.Min(254, (int)Math.Round(ClipAlpha * 255)));

        /// <summary>
        /// モデルを描き終えたあとに、変えた状態を元へ戻します。
        /// 戻さないと、次に描かれる面まで硬く抜かれてしまいます。
        /// </summary>
        public void RestoreAfterModelDraw(Device device)
        {
            if (!Overridden || device is null) return;
            Overridden = false;

            // 変えた状態だけを戻します。変えなかった状態は、もとから BVE の値のままです。
            if ((Changed & ClipStates.AlphaBlend) != 0) device.SetRenderState(RenderState.AlphaBlendEnable, SavedAlphaBlend);
            if ((Changed & ClipStates.AlphaTest) != 0) device.SetRenderState(RenderState.AlphaTestEnable, SavedAlphaTest);
            if ((Changed & ClipStates.AlphaFunc) != 0) device.SetRenderState(RenderState.AlphaFunc, SavedAlphaFunc);
            if ((Changed & ClipStates.AlphaRef) != 0) device.SetRenderState(RenderState.AlphaRef, SavedAlphaRef);
            Changed = ClipStates.None;
        }

        public void SetStructureView(Matrix view)
        {
            if (IsRecording && StructureView is null) StructureView = MatrixConvert.ToNumerics(view);
        }

        /// <param name="deformedPositions">
        /// PutBetween で置いたストラクチャーのときに、BVE が動かした頂点の位置です。ふつうのモデルは null です。
        /// </param>
        /// <summary>
        /// 調査データにだけ使う状態 (ライティング、深度テストとその比べ方) も読むかどうかです。
        /// 読み出しは描画 1 回ごとに D3D を呼ぶので、調査データを保存するフレームだけにします。
        /// </summary>
        public bool RecordDetailedStates { get; set; }

        public void OnModelDraw(object modelSource, Device device, bool skipZWrite, Vector3[] deformedPositions = null)
        {
            if (!IsRecording || modelSource is null) return;

            TotalCalls++;
            if (SuppressDepth > 0)
            {
                SuppressedCalls++;
                return;
            }
            if (skipZWrite) TransparentPassCalls++;
            if (deformedPositions != null) DeformedCalls++;

            ModelInfo info = deformedPositions is null
                ? Cache.Get(modelSource)
                : Cache.GetDeformed(modelSource, deformedPositions, device, FrameIndex);
            if (info is null)
            {
                UnsupportedModelCalls++;
                return;
            }

            ApplyClip(device, info, skipZWrite);

            // BVE は半透明の面があるモデルを 2 回描きます (1 回目は不透明な面、2 回目は半透明の面)。
            // 見えない面を外した結果、2 回目に描く面が残っていないモデルは、2 回目を記録しても使い道がありません。
            if (skipZWrite && !info.HasLateSubset)
            {
                EmptyLateCalls++;
                return;
            }

            Matrix world = device.GetTransform(TransformState.World);
            Matrix view = device.GetTransform(TransformState.View);

            // 状態の読み出しは描画 1 回ごとに D3D を呼ぶので、同じものを 2 度読まないようにします。
            bool alphaBlend = device.GetRenderState(RenderState.AlphaBlendEnable) != 0;
            bool blendsByAlpha = false;
            if (alphaBlend && (Blend)device.GetRenderState(RenderState.DestinationBlend) == Blend.InverseSourceAlpha)
            {
                var source = (Blend)device.GetRenderState(RenderState.SourceBlend);
                blendsByAlpha = source == Blend.SourceAlpha || source == Blend.One;
            }
            bool detailed = RecordDetailedStates;

            AddRecord(new DrawRecord
            {
                Model = info,
                ModelToCamera = MatrixConvert.ToNumerics(view.IsIdentity ? world : world * view),
                CullMode = (Cull)device.GetRenderState(RenderState.CullMode),
                Lighting = !detailed || device.GetRenderState(RenderState.Lighting) != 0,
                TransparentPass = skipZWrite,
                IsOwnSignal = SignalDepth > 0,
                IsSignalGlare = GlareDepth > 0,
                // 信号は現示によって別のモデルに替わることがある (腕木式など) ので、動く物として扱います。数は少ないです。
                IsDynamic = TrainDepth > 0 || SignalDepth > 0,
                ZEnable = detailed ? device.GetRenderState(RenderState.ZEnable) : 1,
                // Model.Draw は描き始めに ZWriteEnable を「1 回目なら書く、2 回目なら書かない」に設定します。
                // ここ (描く前) で読むと、直前に描いたモデルの値になり、他の列車の 1 回目が「書かない」と記録されて、
                // AO の奥行きに残らず、奥の物に上書きされていました。BVE が実際に使う値を記録します。
                ZWrite = !skipZWrite,
                ZFunc = detailed ? device.GetRenderState(RenderState.ZFunc) : (int)Compare.LessEqual,
                AlphaRef = device.GetRenderState(RenderState.AlphaTestEnable) != 0
                    ? Math.Max(1, device.GetRenderState(RenderState.AlphaRef) & 0xFF) / 255f
                    : 0f,
                AlphaBlend = alphaBlend,
                BlendsByAlpha = blendsByAlpha,
                LightAmbient = CurrentLightAmbient,
                LightDiffuse = CurrentLightDiffuse,
            });
        }
    }

    internal static class MatrixConvert
    {
        public static NMatrix ToNumerics(Matrix m) => new NMatrix(
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44);

        public static Matrix ToSlimDX(NMatrix m) => new Matrix
        {
            M11 = m.M11, M12 = m.M12, M13 = m.M13, M14 = m.M14,
            M21 = m.M21, M22 = m.M22, M23 = m.M23, M24 = m.M24,
            M31 = m.M31, M32 = m.M32, M33 = m.M33, M34 = m.M34,
            M41 = m.M41, M42 = m.M42, M43 = m.M43, M44 = m.M44,
        };
    }
}
