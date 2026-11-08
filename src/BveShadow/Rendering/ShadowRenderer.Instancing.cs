using System;
using System.Collections.Generic;

using SlimDX.Direct3D9;

using BveShadow.Core;

using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 描く順で結果が変わらない工程 (動かない物の影マップの描き直し、上から見た覆いの地図、ガラスの影、AO の奥行き) で、
    /// 同じモデルの記録をまとめ、1 回の描画で何か所も描く (ハードウェアのインスタンス) 部分です。
    /// - フレームの初め (ComputeDrawBounds) に、記録の番号をモデルごとに並べ直します (モデルは最初に出てきた順、同じモデルの中は記録の順)。
    /// - 工程ごとに、記録ごとの条件 (今までと同じ) を通った物を、面ごとの条件と定数を決める値 (アルファの基準値など) が同じ物どうしで組にし、
    ///   置き場所 (モデル座標からカメラ空間への変換) を InstanceBuffer に書いてから、面ごとにテクスチャと定数を 1 回だけ設定して描きます。
    /// - 影マップ・地図・ガラスの深度と AO の奥行きは、深度テストでいちばん手前の面が残るので、描く順を変えても同じ絵になります
    ///   (同じ深さの面どうしと、行列を 2 回に分けて掛ける丸めの差を除きます)。ガラスの光は掛け算で重ねるので、順によりません (8 ビットの丸めの差を除きます)。
    ///   AO の奥行きで深度を書かない記録は順に意味があるので、それより前の組を描いてから、その記録をその場で 1 つずつ描きます。
    /// - 重ね描き (受け手) は BVE の深度と混ぜて最後に描いた物が勝つので、近く (ReceiverBatchDistance より手前) は BVE の順に 1 つずつ描きます。
    ///   それより遠い不透明な物だけをまとめます。遠くで順が効くのは、違うモデルが同じ面に重なって BVE と違う順で描かれた所だけで、そこは数画素です。
    ///   取っておいた影に描き足す動く物も 1 つずつ描きます。
    /// - インスタンスで描けないモデル (D3DX に任せるモデル、頂点の形式が合わないモデル) と、インスタンスが使えない装置では、今までどおり 1 つずつ描きます。
    ///   置き場所が 1 つだけの組も、まとめても描画の回数が減らないので 1 つずつ描きます。
    /// 毎フレームの経路では確保しません (配列は足りなくなったときだけ広げます)。
    /// </summary>
    internal sealed partial class ShadowRenderer
    {
        private readonly InstanceBuffer Instances = new InstanceBuffer();

        /// <summary>直前のフレームで、インスタンスで描いた置き場所の数です (調査用)。</summary>
        public int LastInstances => Instances.FrameInstances;

        // ---- フレームごとのモデルのまとまり ----

        /// <summary>このフレームの記録に出てきたモデルの数と、出てきた順のモデルです。</summary>
        private int GroupCount;
        private ModelInfo[] GroupModels = new ModelInfo[64];

        /// <summary>まとまり g の記録は GroupRecords[GroupStarts[g]] から GroupRecords[GroupStarts[g + 1] − 1] までです (記録の順)。</summary>
        private int[] GroupStarts = new int[65];
        private int[] GroupRecords = new int[256];

        /// <summary>記録ごとの、まとまりの番号です。</summary>
        private int[] RecordGroups = new int[256];

        /// <summary>まとまりごとの数え上げに使う作業用の配列です。</summary>
        private int[] GroupCursor = new int[64];
        private int GroupStampValue;

        /// <summary>
        /// AO の奥行きで描く順に意味がある記録 (1 回目の記録で、BVE が深度を書かずに描いた物) です。記録の順に並びます。
        /// AO の奥行きは、この記録の前後でまとまりを分けます。
        /// </summary>
        private int[] AoOrderedDraws = new int[16];
        private int AoOrderedDrawCount;

        /// <summary>LateDraws を、同じモデルが続くように並べ直したものです (ガラスの影に使います)。</summary>
        private int[] LateGroupedDraws = new int[64];

        /// <summary>AO の奥行きで、深度を書かない記録で分けた範囲を、同じモデルが続くように並べ直す作業用の配列です。</summary>
        private int[] AoSegmentDraws = new int[256];

        /// <summary>まとまりを作り直す前に呼びます。count は記録の数です。</summary>
        private void BeginModelGroups(int count)
        {
            GroupStampValue = ModelInfo.NextGroupStamp();
            GroupCount = 0;
            AoOrderedDrawCount = 0;
            if (RecordGroups.Length < count) RecordGroups = new int[Math.Max(count, RecordGroups.Length * 2)];
            if (GroupRecords.Length < count) GroupRecords = new int[Math.Max(count, GroupRecords.Length * 2)];
        }

        /// <summary>記録 index を、そのモデルのまとまりに数えます。記録の順に呼びます。</summary>
        private void AddToModelGroup(int index, ModelInfo model)
        {
            if (model.GroupStamp != GroupStampValue)
            {
                model.GroupStamp = GroupStampValue;
                model.GroupSlot = GroupCount;
                if (GroupCount >= GroupModels.Length)
                {
                    Array.Resize(ref GroupModels, GroupModels.Length * 2);
                    Array.Resize(ref GroupCursor, GroupCursor.Length * 2);
                    Array.Resize(ref GroupStarts, GroupModels.Length + 1);
                }
                GroupModels[GroupCount] = model;
                GroupCursor[GroupCount] = 0;
                GroupCount++;
            }
            int slot = model.GroupSlot;
            RecordGroups[index] = slot;
            GroupCursor[slot]++;
        }

        /// <summary>数えた記録を、まとまりごとに並べます (数え上げの並べ替えで、同じまとまりの中は記録の順のままです)。</summary>
        private void FinishModelGroups(int count)
        {
            InstanceGrouping.SortAll(RecordGroups, count, GroupCount, GroupStarts, GroupCursor, GroupRecords);
            // 前のフレームのモデルを持ち続けないよう、使わない所は空けておきます。
            for (int g = GroupCount; g < GroupModels.Length && GroupModels[g] != null; g++) GroupModels[g] = null;
        }

        /// <summary>source の記録の番号 (記録の順) を、同じモデルが続くように並べ直して target に書きます。モデルの並びはまとまりの順です。</summary>
        private void SortByGroup(int[] source, int count, ref int[] target)
        {
            if (target.Length < count) target = new int[Math.Max(count, target.Length * 2)];
            InstanceGrouping.SortList(source, count, RecordGroups, GroupCount, GroupCursor, target);
        }

        /// <summary>記録 start から end − 1 までを、同じモデルが続くように並べ直して target に書きます。</summary>
        private void SortRangeByGroup(int start, int end, ref int[] target)
        {
            int count = end - start;
            if (target.Length < count) target = new int[Math.Max(count, target.Length * 2)];
            InstanceGrouping.SortRange(start, end, RecordGroups, GroupCount, GroupCursor, target);
        }

        // ---- まとめて描く組 ----

        /// <summary>記録の、面ごとの条件と定数を決める値です。モデルが同じで、これも同じ記録どうしだけを 1 組にします。</summary>
        private struct DrawKey
        {
            public int Flags;
            public float AlphaRef;
            public NVector3 Ambient;
            public NVector3 Diffuse;

            public bool SameAs(in DrawKey other)
                => Flags == other.Flags && AlphaRef == other.AlphaRef && Ambient == other.Ambient && Diffuse == other.Diffuse;
        }

        /// <summary>まとめて描く 1 組 (同じモデル、同じ鍵の記録) です。置き場所は、組を描く前に送った並びの First から Count か所です。</summary>
        private struct InstanceBatch
        {
            public ModelInfo Model;

            /// <summary>組の代表の記録です。面ごとの条件と定数は、この記録で決めます (組のどの記録でも同じになります)。</summary>
            public int Record;
            public int First;
            public int Count;
            public DrawKey Key;
        }

        private InstanceBatch[] Batches = new InstanceBatch[64];
        private int BatchCount;

        /// <summary>組に入れた記録の番号です。置き場所と同じ順に並びます (送れなかったときに 1 つずつ描き直すのに使います)。</summary>
        private int[] BatchRecords = new int[256];
        private int BatchRecordCount;

        /// <summary>1 つのモデルについて、条件を通った記録 (組にする前) です。CandidateMixed は、最初の記録と鍵の違う記録があったかどうかです。</summary>
        private int[] CandidateRecords = new int[64];
        private DrawKey[] CandidateKeys = new DrawKey[64];
        private bool[] CandidateTaken = new bool[64];
        private int CandidateCount;
        private bool CandidateMixed;

        /// <summary>インスタンスで描けない記録です。組を描いたあとに 1 つずつ描きます。</summary>
        private int[] PerDrawRecords = new int[64];
        private int PerDrawCount;

        /// <summary>
        /// この工程をインスタンスで描けるかどうかです。初めてのときに、インスタンスの頂点シェーダーをコンパイルします。
        /// 描けなければ (ログは 1 回だけ書きます)、呼ぶ側は今までどおり 1 つずつ描きます。
        /// </summary>
        private bool BeginInstancing(Device device, ShaderSet shaders)
        {
            if (shaders is null || !Instances.CheckDevice(device)) return false;
            if (!shaders.EnsureInstanced(device, out Exception error))
            {
                if (error != null) Instances.Fail("頂点シェーダーをコンパイルできない", error);
                return false;
            }
            return true;
        }

        private void BeginBatches()
        {
            // 送らずに残った置き場所があれば捨てます。組の First は、置き場所と BatchRecords の両方の番号なので、どちらも 0 から数えます。
            Instances.ClearStaged();
            BatchCount = 0;
            BatchRecordCount = 0;
            CandidateCount = 0;
            CandidateMixed = false;
            PerDrawCount = 0;
        }

        private void AddPerDraw(int record)
        {
            if (PerDrawCount >= PerDrawRecords.Length) Array.Resize(ref PerDrawRecords, PerDrawRecords.Length * 2);
            PerDrawRecords[PerDrawCount++] = record;
        }

        /// <summary>条件を通った記録を、組にする前の候補に足します。置き場所 (変換) は、組にするときに記録から参照で読みます。</summary>
        private void AddCandidate(int record, in DrawKey key)
        {
            if (CandidateCount >= CandidateRecords.Length)
            {
                int size = CandidateRecords.Length * 2;
                Array.Resize(ref CandidateRecords, size);
                Array.Resize(ref CandidateKeys, size);
                Array.Resize(ref CandidateTaken, size);
            }
            if (CandidateCount > 0 && !key.SameAs(in CandidateKeys[0])) CandidateMixed = true;
            CandidateRecords[CandidateCount] = record;
            CandidateKeys[CandidateCount] = key;
            CandidateTaken[CandidateCount] = false;
            CandidateCount++;
        }

        /// <summary>1 つのモデルの候補を、鍵の同じ物ごとに組にし、置き場所を InstanceBuffer に足します。組は、鍵が最初に出てきた順です。</summary>
        private void CloseCandidates(ModelInfo model)
        {
            if (CandidateCount == 0) return;
            if (!CandidateMixed)
            {
                // ふつうは、同じモデルの記録はどれも同じ鍵です。そのときは 1 組にまとめるだけです。
                AddBatch(model, 0, CandidateCount);
            }
            else
            {
                for (int i = 0; i < CandidateCount; i++)
                {
                    if (CandidateTaken[i]) continue;
                    int first = Instances.Count;
                    for (int j = i; j < CandidateCount; j++)
                    {
                        if (CandidateTaken[j] || !CandidateKeys[j].SameAs(in CandidateKeys[i])) continue;
                        CandidateTaken[j] = true;
                        AddInstance(CandidateRecords[j]);
                    }
                    PushBatch(model, i, first);
                }
            }
            CandidateCount = 0;
            CandidateMixed = false;
        }

        /// <summary>候補 from から count 件 (どれも同じ鍵) を、1 組にします。</summary>
        private void AddBatch(ModelInfo model, int from, int count)
        {
            int first = Instances.Count;
            for (int j = from; j < from + count; j++) AddInstance(CandidateRecords[j]);
            PushBatch(model, from, first);
        }

        private void AddInstance(int record)
        {
            // 重ね描きをまとめるときは、置き場所の予備の値に、画面での大きさによる重みを入れます。
            if (BatchWithWeights) Instances.Add(in FrameRecords[record].ModelToCamera, ReceiverWeights[record]);
            else Instances.Add(in FrameRecords[record].ModelToCamera);
            if (BatchRecordCount >= BatchRecords.Length) Array.Resize(ref BatchRecords, BatchRecords.Length * 2);
            BatchRecords[BatchRecordCount++] = record;
        }

        /// <summary>候補 representative を代表にして、置き場所 first から (いままでに足した所まで) の組を足します。</summary>
        private void PushBatch(ModelInfo model, int representative, int first)
        {
            if (BatchCount >= Batches.Length) Array.Resize(ref Batches, Batches.Length * 2);
            Batches[BatchCount++] = new InstanceBatch
            {
                Model = model,
                Record = CandidateRecords[representative],
                First = first,
                Count = Instances.Count - first,
                Key = CandidateKeys[representative],
            };
        }

        /// <summary>
        /// 置き場所が 1 つだけの組を、1 つずつ描く側 (PerDrawRecords) へ移します。まとめても描画の回数は減らないので、今までと同じ描き方にします。
        /// 組の並びは詰めますが、送る値はそのままです (使わない所が残るだけです)。
        /// </summary>
        private void SinglesToPerDraw()
        {
            int kept = 0;
            for (int b = 0; b < BatchCount; b++)
            {
                if (Batches[b].Count == 1)
                {
                    AddPerDraw(BatchRecords[Batches[b].First]);
                    continue;
                }
                Batches[kept++] = Batches[b];
            }
            BatchCount = kept;
        }

        /// <summary>
        /// 組 b の記録を、1 つずつ描く側 (PerDrawRecords) へ移します。組を装置に設定できなかったときに使います (呼ぶ側が、組のあとに 1 つずつ描きます)。
        /// </summary>
        private void BatchToPerDraw(int b)
        {
            int end = Batches[b].First + Batches[b].Count;
            for (int k = Batches[b].First; k < end; k++) AddPerDraw(BatchRecords[k]);
        }

        /// <summary>
        /// 組の置き場所を送り、送った先頭の番号を返します。送れなければ、組に入れた記録を 1 つずつ描く側 (PerDrawRecords) へ移して −1 を返します。
        /// </summary>
        private int UploadBatches(Device device)
        {
            if (BatchCount == 0)
            {
                Instances.ClearStaged();
                return 0;
            }
            int first = Instances.Upload(device);
            if (first >= 0) return first;
            for (int b = 0; b < BatchCount; b++) BatchToPerDraw(b);
            BatchCount = 0;
            BatchRecordCount = 0;
            return -1;
        }

        // ---- 影マップと上から見た地図 (動かない物、または全部) ----

        private const int KeyAboveLimit = 1;
        private const int KeyAlphaBlend = 2;

        /// <summary>
        /// 1 枚のカスケード (または上から見た地図) へ、動かない物 (set が All なら全部) の影を、同じモデルをまとめて描きます。
        /// 記録と面の選び方は、1 つずつ描くとき (DrawCasterList) と同じです。インスタンスで描けないモデルの記録は、最後に 1 つずつ描きます。
        /// インスタンスが使えなければ何も描かずに偽を返します (呼ぶ側が 1 つずつ描きます)。
        /// </summary>
        private bool DrawCasterGroups(Device device, IReadOnlyList<DrawRecord> draws, CascadeFit fit, CasterSet set, float minRadius, float maxRadius,
            ref int drawCount, ref int skipped)
        {
            if (!BeginInstancing(device, Caster)) return false;

            BeginBatches();
            var cull = new CascadeCull(in fit);
            // 半透明パスと光芒の記録は描きません (PassesCasterRecord と同じです)。動かない物だけを描くときは、動く物も除きます。
            int excluded = RecordTransparent | RecordSignalGlare | (set == CasterSet.Static ? RecordDynamic : 0);
            for (int g = 0; g < GroupCount; g++)
            {
                ModelInfo model = GroupModels[g];
                // モデルで決まる条件は、まとまりごとに 1 回だけ見ます (PassesCasterRecord と同じ条件で、高すぎる物を数える前に落ちる物です)。
                if (model.MeshDisposed || !model.CanCast) continue;
                bool instanced = Instances.Supports(device, model);
                int end = GroupStarts[g + 1];
                for (int k = GroupStarts[g]; k < end; k++)
                {
                    int drawIndex = GroupRecords[k];
                    // 記録そのもの (1 件ずつの写し) は、条件を通った物だけ読みます。カスケードごとに何千件も見るためです。
                    if ((RecordBits[drawIndex] & excluded) != 0) continue;
                    if (!PassesCasterBounds(drawIndex, model, in cull, minRadius, maxRadius, ref skipped, out bool aboveLimit)) continue;
                    ref readonly DrawRecord draw = ref FrameRecords[drawIndex];
                    if (!instanced || !InstanceGrouping.IsAffine(in draw.ModelToCamera))
                    {
                        AddPerDraw(drawIndex);
                        continue;
                    }
                    // 面の選び方 (PassesCasterSubset) と定数は、この 3 つの値で決まります。
                    var key = new DrawKey
                    {
                        Flags = (aboveLimit ? KeyAboveLimit : 0) | (draw.AlphaBlend ? KeyAlphaBlend : 0),
                        AlphaRef = draw.AlphaRef,
                    };
                    AddCandidate(drawIndex, in key);
                }
                CloseCandidates(model);
            }

            SinglesToPerDraw();
            int baseIndex = UploadBatches(device);
            if (BatchCount > 0) DrawCasterBatches(device, draws, fit, baseIndex, ref drawCount);
            return true;
        }

        private void DrawCasterBatches(Device device, IReadOnlyList<DrawRecord> draws, CascadeFit fit, int baseIndex, ref int drawCount)
        {
            // c0〜c3 は、カメラ空間から光源のクリップ空間への変換です。モデルからカメラ空間への変換は置き場所ごとに送ってあります。
            device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(fit.CameraToClip));
            int currentVariant = -1;
            Texture currentTexture = null;
            bool textureSet = false;
            float currentAlphaRef = float.NaN;
            float currentAlpha = float.NaN;
            try
            {
                for (int b = 0; b < BatchCount; b++)
                {
                    InstanceBatch batch = Batches[b];
                    ModelInfo model = batch.Model;
                    if (!Instances.Bind(device, model, baseIndex + batch.First, batch.Count))
                    {
                        // 設定できなかった組は、あとで 1 つずつ描きます。
                        BatchToPerDraw(b);
                        continue;
                    }
                    int variant = model.Variant | ShaderSet.Instanced;
                    if (variant != currentVariant)
                    {
                        Caster.Apply(device, variant);
                        currentVariant = variant;
                    }

                    ref readonly DrawRecord draw = ref FrameRecords[batch.Record];
                    bool aboveLimit = (batch.Key.Flags & KeyAboveLimit) != 0;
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
                        model.DrawInstanced(device, subset);
                        drawCount++;
                    }
                }
            }
            finally
            {
                Instances.End(device);
            }
        }

        // ---- ガラス ----

        /// <summary>
        /// 1 枚のカスケードへ、ガラスの深度 (depthPass) か光を通す割合を、同じモデルをまとめて描きます。記録と面の選び方は DrawGlassList と同じです。
        /// インスタンスが使えなければ何も描かずに偽を返します。
        /// </summary>
        private bool DrawGlassGroups(Device device, IReadOnlyList<DrawRecord> draws, CascadeFit fit, float minRadius, bool depthPass)
        {
            ShaderSet shaders = depthPass ? Caster : GlassCaster;
            if (!BeginInstancing(device, shaders)) return false;

            BeginBatches();
            int i = 0;
            while (i < LateDrawCount)
            {
                int slot = RecordGroups[LateGroupedDraws[i]];
                int end = i + 1;
                while (end < LateDrawCount && RecordGroups[LateGroupedDraws[end]] == slot) end++;
                ModelInfo model = GroupModels[slot];
                if (model.CanCast && !model.MeshDisposed)
                {
                    bool instanced = Instances.Supports(device, model);
                    for (int k = i; k < end; k++)
                    {
                        int drawIndex = LateGroupedDraws[k];
                        ref readonly DrawRecord draw = ref FrameRecords[drawIndex];
                        if (!PassesGlassRecord(in draw, drawIndex, fit, minRadius)) continue;
                        if (!instanced || !InstanceGrouping.IsAffine(in draw.ModelToCamera))
                        {
                            AddPerDraw(drawIndex);
                            continue;
                        }
                        // ガラスの面の選び方と定数は、面と設定だけで決まります。
                        var key = new DrawKey();
                        AddCandidate(drawIndex, in key);
                    }
                    CloseCandidates(model);
                }
                i = end;
            }

            SinglesToPerDraw();
            int baseIndex = UploadBatches(device);
            if (BatchCount == 0) return true;

            device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(fit.CameraToClip));
            int currentVariant = -1;
            try
            {
                for (int b = 0; b < BatchCount; b++)
                {
                    InstanceBatch batch = Batches[b];
                    ModelInfo model = batch.Model;
                    if (!Instances.Bind(device, model, baseIndex + batch.First, batch.Count))
                    {
                        // 設定できなかった組は、あとで 1 つずつ描きます。
                        BatchToPerDraw(b);
                        continue;
                    }
                    int variant = model.Variant | ShaderSet.Instanced;
                    if (variant != currentVariant)
                    {
                        shaders.Apply(device, variant);
                        currentVariant = variant;
                    }
                    foreach (SubsetInfo subset in model.Subsets)
                    {
                        if (!PassesGlassSubset(subset)) continue;
                        Texture texture = subset.UsableTexture;
                        device.SetTexture(0, texture);
                        if (depthPass) SetPixelConstant(device, 4, 0, subset.Alpha, 0, 0);
                        else SetPixelConstant(device, 4, Settings.GlassShadow, subset.Alpha, texture is null ? 0 : 1, 0);
                        model.DrawInstanced(device, subset);
                        GlassDrawCount++;
                    }
                }
            }
            finally
            {
                Instances.End(device);
            }
            return true;
        }

        // ---- AO の奥行き ----

        private const int KeyCullMask = 7;
        private const int KeyAoAlphaBlend = 8;
        private const int KeySignalExempt = 16;

        /// <summary>AO の奥行きを 1 つずつ描くときの、いま装置に設定してある物です。同じ設定を送り直さないために覚えます。</summary>
        private struct AoDrawState
        {
            public Cull Cull;
            public int Variant;
            public int ZWrite;
            public Texture Texture;
            public bool TextureSet;
            public ModelInfo Bound;
            public int Draws;
        }

        /// <summary>
        /// AO の奥行きを、同じモデルをまとめて描きます。深度を書かない記録 (AoOrderedDraws) は順に意味があるので、
        /// それより前の記録の組を描いてから、その記録をその場で 1 つずつ描きます。インスタンスが使えなければ何も描かずに偽を返します。
        /// </summary>
        private bool DrawAoDepthGroups(Device device, IReadOnlyList<DrawRecord> draws, in SceneState scene, in ViewCull guardView, NMatrix guardProjection,
            float minPixels, float pixelScale, ref AoDrawState state)
        {
            if (!BeginInstancing(device, AoDepthShader)) return false;

            int start = 0;
            for (int b = 0; b <= AoOrderedDrawCount; b++)
            {
                int end = b < AoOrderedDrawCount ? AoOrderedDraws[b] : draws.Count;
                if (end > start) DrawAoSegment(device, draws, scene, in guardView, guardProjection, start, end, minPixels, pixelScale, ref state);
                if (b < AoOrderedDrawCount)
                {
                    ref readonly DrawRecord draw = ref FrameRecords[end];
                    if (PassesAoRecord(in draw, end, scene, in guardView, minPixels, pixelScale)) DrawAoRecord(device, in draw, scene, guardProjection, ref state);
                    start = end + 1;
                }
            }
            return true;
        }

        /// <summary>記録 start から end − 1 まで (深度を書く記録だけの範囲) の AO の奥行きを、同じモデルをまとめて描きます。</summary>
        private void DrawAoSegment(Device device, IReadOnlyList<DrawRecord> draws, in SceneState scene, in ViewCull guardView, NMatrix guardProjection,
            int start, int end, float minPixels, float pixelScale, ref AoDrawState state)
        {
            int[] list;
            if (start == 0 && end == draws.Count)
            {
                list = GroupRecords;
            }
            else
            {
                SortRangeByGroup(start, end, ref AoSegmentDraws);
                list = AoSegmentDraws;
            }
            int count = end - start;

            BeginBatches();
            bool instancing = !Instances.Unavailable;
            int i = 0;
            while (i < count)
            {
                int slot = RecordGroups[list[i]];
                int runEnd = i + 1;
                while (runEnd < count && RecordGroups[list[runEnd]] == slot) runEnd++;
                ModelInfo model = GroupModels[slot];
                if (!model.MeshDisposed)
                {
                    bool instanced = instancing && Instances.Supports(device, model);
                    bool lightMatters = AoLightMatters(model);
                    for (int k = i; k < runEnd; k++)
                    {
                        int drawIndex = list[k];
                        // PassesAoRecord と同じ条件を、記録そのものを読まずに見ます。読むのは通った物だけです。
                        if ((RecordBits[drawIndex] & (RecordTransparent | RecordSignalGlare)) != 0) continue;
                        if (!PassesAoBounds(drawIndex, scene, in guardView, minPixels, pixelScale)) continue;
                        ref readonly DrawRecord draw = ref FrameRecords[drawIndex];
                        if (!instanced || !InstanceGrouping.IsAffine(in draw.ModelToCamera))
                        {
                            AddPerDraw(drawIndex);
                            continue;
                        }
                        // 面ごとの条件と定数は、裏表の向き、抜きの基準値、自列車の信号として外すか、(光る面があるモデルでは) 当たっていた光で決まります。
                        var key = new DrawKey
                        {
                            Flags = ((int)draw.CullMode & KeyCullMask) | (draw.AlphaBlend ? KeyAoAlphaBlend : 0)
                                | (IsSignalKeptLit(draw) && !model.ForceReceive ? KeySignalExempt : 0),
                            AlphaRef = draw.AlphaRef,
                        };
                        if (lightMatters) DrawLight(in draw, in scene, out key.Ambient, out key.Diffuse);
                        AddCandidate(drawIndex, in key);
                    }
                    CloseCandidates(model);
                }
                i = runEnd;
            }

            SinglesToPerDraw();
            int baseIndex = UploadBatches(device);
            if (BatchCount > 0) DrawAoBatches(device, draws, scene, guardProjection, baseIndex, ref state);

            // インスタンスで描けない記録です。同じ範囲の中なので、順は変えてもかまいません。
            for (int p = 0; p < PerDrawCount; p++)
            {
                ref readonly DrawRecord draw = ref FrameRecords[PerDrawRecords[p]];
                DrawAoRecord(device, in draw, scene, guardProjection, ref state);
            }
        }

        private void DrawAoBatches(Device device, IReadOnlyList<DrawRecord> draws, in SceneState scene, NMatrix guardProjection, int baseIndex, ref AoDrawState state)
        {
            // c0〜c3 は、カメラ空間から (広げた範囲の) クリップ空間への変換です。1 つずつ描いた物が書き換えるので、組を描くたびに送ります。
            device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(guardProjection));
            if (state.ZWrite != 1)
            {
                device.SetRenderState(RenderState.ZWriteEnable, true);
                state.ZWrite = 1;
            }
            try
            {
                for (int b = 0; b < BatchCount; b++)
                {
                    InstanceBatch batch = Batches[b];
                    ModelInfo model = batch.Model;
                    if (!Instances.Bind(device, model, baseIndex + batch.First, batch.Count))
                    {
                        // 設定できなかった組は、あとで 1 つずつ描きます。
                        BatchToPerDraw(b);
                        continue;
                    }
                    var cull = (Cull)(batch.Key.Flags & KeyCullMask);
                    if (cull != state.Cull)
                    {
                        device.SetRenderState(RenderState.CullMode, (int)cull);
                        state.Cull = cull;
                    }
                    int variant = model.Variant | ShaderSet.Instanced;
                    if (variant != state.Variant)
                    {
                        AoDepthShader.Apply(device, variant);
                        state.Variant = variant;
                    }

                    ref readonly DrawRecord draw = ref FrameRecords[batch.Record];
                    bool signalExempt = (batch.Key.Flags & KeySignalExempt) != 0;
                    DrawLight(in draw, in scene, out NVector3 drawAmbient, out NVector3 drawDiffuse);
                    DrawAoSubsets(device, model, in draw, scene, signalExempt, drawAmbient, drawDiffuse, true, ref state);
                }
            }
            finally
            {
                Instances.End(device);
                // 1 つずつ描く物は、頂点とインデックスと頂点の形式を設定し直します。
                state.Bound = null;
            }
        }

        // ---- 重ね描き (受け手) の遠い物 ----

        private const int KeyBlendsByAlpha = 16;

        /// <summary>組の置き場所に、重ね描きの重み (ReceiverWeights) を入れるかどうかです。重ね描きの組を作る間だけ真です。</summary>
        private bool BatchWithWeights;

        /// <summary>記録ごとの、あとでまとめて描く印 (ReceiverStampValue と同じなら、このフレームでまとめる記録) と、画面での大きさによる重みです。</summary>
        private int[] ReceiverDeferred = new int[256];
        private float[] ReceiverWeights = new float[256];
        private int ReceiverStampValue;
        private int ReceiverDeferredCount;

        /// <summary>重ね描きの記録を見る前に呼びます。count は記録の数です。</summary>
        private void BeginReceiverBatching(int count)
        {
            if (ReceiverDeferred.Length < count)
            {
                int size = Math.Max(count, ReceiverDeferred.Length * 2);
                ReceiverDeferred = new int[size];
                ReceiverWeights = new float[size];
            }
            // 印は前のフレームの値と重ならないよう進めます (配列を消さずに済みます)。
            ReceiverStampValue++;
            if (ReceiverStampValue == 0) ReceiverStampValue = 1;
            ReceiverDeferredCount = 0;
        }

        /// <summary>記録 drawIndex を、あとでまとめて描く物に入れます。</summary>
        private void DeferReceiver(int drawIndex, float weight)
        {
            ReceiverDeferred[drawIndex] = ReceiverStampValue;
            ReceiverWeights[drawIndex] = weight;
            ReceiverDeferredCount++;
        }

        /// <summary>
        /// あとでまとめて描く物 (ReceiverBatchDistance より遠い不透明な物) を、同じモデルで、面ごとの条件と定数が同じ物ごとに組にして描きます。
        /// 組は、モデルが記録に最初に出てきた順です。鍵は、裏表の向き、アルファの描き方と基準値、記録の光 (完全に同じ値) です。
        /// 置き場所が 1 つだけの組と、設定できなかった組は、最後に 1 つずつ描きます。
        /// </summary>
        private void DrawReceiverGroups(Device device, in SceneState scene, ref ReceiverDrawState state)
        {
            if (ReceiverDeferredCount == 0) return;

            BeginBatches();
            BatchWithWeights = true;
            try
            {
                for (int g = 0; g < GroupCount; g++)
                {
                    ModelInfo model = GroupModels[g];
                    int end = GroupStarts[g + 1];
                    for (int k = GroupStarts[g]; k < end; k++)
                    {
                        int drawIndex = GroupRecords[k];
                        if (ReceiverDeferred[drawIndex] != ReceiverStampValue) continue;
                        ref readonly DrawRecord draw = ref FrameRecords[drawIndex];
                        var key = new DrawKey
                        {
                            Flags = ((int)draw.CullMode & KeyCullMask) | (draw.AlphaBlend ? KeyAoAlphaBlend : 0) | (draw.BlendsByAlpha ? KeyBlendsByAlpha : 0),
                            AlphaRef = draw.AlphaRef,
                        };
                        DrawLight(in draw, in scene, out key.Ambient, out key.Diffuse);
                        AddCandidate(drawIndex, in key);
                    }
                    CloseCandidates(model);
                }
                SinglesToPerDraw();
                int baseIndex = UploadBatches(device);
                if (BatchCount > 0) DrawReceiverBatches(device, scene, baseIndex, ref state);
            }
            finally
            {
                BatchWithWeights = false;
            }

            // まとめられなかった記録です。遠くの物どうしなので、順は気にしません。
            for (int p = 0; p < PerDrawCount; p++)
            {
                int drawIndex = PerDrawRecords[p];
                ref readonly DrawRecord draw = ref FrameRecords[drawIndex];
                DrawReceiverRecord(device, in draw, scene, ReceiverWeights[drawIndex], 0, ref state);
            }
        }

        private void DrawReceiverBatches(Device device, in SceneState scene, int baseIndex, ref ReceiverDrawState state)
        {
            // c0〜c3 は、カメラ空間からクリップ空間への変換 (投影) です。1 つずつ描く物が書き換えるので、組を描く前に送ります。
            device.SetVertexShaderConstant(0, MatrixConvert.ToSlimDX(scene.ProjectionMatrix));
            int draws = state.Draws;
            try
            {
                for (int b = 0; b < BatchCount; b++)
                {
                    InstanceBatch batch = Batches[b];
                    ModelInfo model = batch.Model;
                    if (!Instances.Bind(device, model, baseIndex + batch.First, batch.Count))
                    {
                        // 設定できなかった組は、あとで 1 つずつ描きます。
                        BatchToPerDraw(b);
                        continue;
                    }
                    var cull = (Cull)(batch.Key.Flags & KeyCullMask);
                    if (cull != state.Cull)
                    {
                        device.SetRenderState(RenderState.CullMode, (int)cull);
                        state.Cull = cull;
                    }
                    int variant = model.Variant | ShaderSet.Instanced;
                    if (variant != state.Variant)
                    {
                        Receiver.Apply(device, variant);
                        state.Variant = variant;
                    }
                    ref readonly DrawRecord draw = ref FrameRecords[batch.Record];
                    DrawReceiverSubsets(device, model, in draw, scene, 0, true, ref state);
                    LastFarReceiverInstances += batch.Count;
                }
            }
            finally
            {
                Instances.End(device);
                // 1 つずつ描く物は、頂点とインデックスと頂点の形式を設定し直します。
                state.Bound = null;
                LastFarReceiverDraws += state.Draws - draws;
            }
        }

        /// <summary>
        /// 当たっていた光で、AO を掛けない面 (光る面) かどうかが変わるモデルかどうかです。
        /// 自己発光で光りきっている面 (LightSource の指定ではなく、明るさの割合で決める面) があるモデルだけです。
        /// </summary>
        private static bool AoLightMatters(ModelInfo model)
        {
            if (model.ForceReceive) return false;
            foreach (SubsetInfo subset in model.Subsets)
            {
                if (subset.IsLightSource && (subset.Rules & ShadowFlags.LightSource) == 0) return true;
            }
            return false;
        }
    }
}
