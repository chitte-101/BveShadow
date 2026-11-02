using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveTypes.ClassWrappers;

using BveShadow.Core;
using BveShadow.Core.Profile;

using BoundingSphere = BveShadow.Core.BoundingSphere;

using NVector3 = System.Numerics.Vector3;

namespace BveShadow.Rendering
{
    internal sealed class SubsetInfo
    {
        /// <summary>これより薄いマテリアルの面は、8 ビットの合成で 0 になり、画面に何も残しません。</summary>
        internal const float InvisibleAlpha = 0.5f / 255f;

        public int Index;
        public Texture Texture;

        /// <summary>
        /// いま描くのに使えるテクスチャです。テクスチャが無いか、破棄されていれば null です。
        /// SlimDX の Disposed はメモリを確保するので、ComObjects.IsDisposed で見ます (描画 1 回ごとに呼ぶため)。
        /// </summary>
        public Texture UsableTexture
        {
            get
            {
                Texture texture = Texture;
                return ComObjects.IsDisposed(texture) ? null : texture;
            }
        }

        /// <summary>
        /// .x の材質にテクスチャのファイル名が無い面です。BVE はこの面のテクスチャを読まないので、あとから読まれるのを待ちません
        /// (RefreshTextures で毎回 BVE の材質を見に行かないためです)。分からないときは偽です。
        /// </summary>
        public bool NeverTextured;
        public NVector3 Diffuse;
        public NVector3 Ambient;
        public NVector3 Emissive;

        private float StaticAlpha;

        /// <summary>
        /// マテリアルのアルファです。ChangeAlpha を当てた面は、MaterialOverrides が毎フレーム書くいまの値を読みます
        /// (昼夜やトンネルでアルファが変わっても、面の情報を作り直さずに済むように)。
        /// </summary>
        public float Alpha
        {
            get => AlphaSource != null ? AlphaSource.Value : StaticAlpha;
            set => StaticAlpha = value;
        }

        /// <summary>ChangeAlpha のいまのアルファです。ChangeAlpha を当てていない面は null です。</summary>
        public MaterialOverrides.DynamicAlpha AlphaSource;

        /// <summary>ChangeAlpha でアルファが運転中に変わる面かどうかです。半透明の面として扱います。</summary>
        public bool HasDynamicAlpha => AlphaSource != null;

        /// <summary>
        /// ChangeAlpha でいま隠している (アルファがほぼ 0 の) 面かどうかです。BVE は描かないので、影・AO・局所光の計算からも外します。
        /// 作るときにアルファ 0 だった面は最初から外していますが、ChangeAlpha の面は夜やトンネルで見えるようになるので、描くたびにこれで見ます。
        /// </summary>
        public bool IsHidden => AlphaSource != null && AlphaSource.Value < InvisibleAlpha;

        public bool IsTranslucent;

        /// <summary>テクスチャに抜け (透過) があるかどうかです。木や柵のような板を見分けます。</summary>
        public bool IsCutout;

        /// <summary>
        /// テクスチャのアルファが、透明と不透明のどちらかにはっきり寄っているかどうかです。
        /// 柵や木のような「抜き」の絵だけが真になります。
        /// 一様に薄い汚れの板や、ぼかしたグラデーションの板は偽です。
        /// </summary>
        public bool IsStencil;

        /// <summary>抜きかどうかを決めたときに測った数値です。調査データに出します。</summary>
        public TextureShape Shape;

        /// <summary>テクスチャを読み直すための、BVE 側のマテリアルです。</summary>
        public MaterialInfo Source;

        /// <summary>
        /// BVE が 2 回目 (半透明パス) に、深度を書かずに描く面かどうかです。
        /// マテリアルのアルファが 1 未満の面 (ガラスなど) がこれに当たります。
        /// 影は落とさず、受けるだけにします。
        /// </summary>
        public bool IsLate;

        /// <summary>BveShadow.rules.txt と路線の指定 (Structure) による、この面への指定です。モデル全体への指定も含みます。</summary>
        public ShadowFlags Rules;

        public bool CanCast => (Rules & ShadowFlags.NoCastShadow) == 0;
        public bool CanReceive => (Rules & ShadowFlags.NoReceiveShadow) == 0;
        public bool ForceCast => (Rules & ShadowFlags.AlwaysCastShadow) != 0;
        public bool ForceReceive => (Rules & ShadowFlags.AlwaysReceiveShadow) != 0;

        /// <summary>
        /// 光源ではない普通の物として影を受けるよう指定された面です (NotLightSource か AlwaysReceiveShadow)。
        /// 自己発光が最大でも、同じ場所にある普通の物と同じ明るさにします。
        /// </summary>
        public bool NotLightSource => (Rules & (ShadowFlags.NotLightSource | ShadowFlags.AlwaysReceiveShadow)) != 0;

        /// <summary>
        /// 光源 (自己発光物) かどうかです。自分は影も AO も受けず、影と AO は周りに落とします。
        /// 自己発光が最大 (0.95 以上) の面か、LightSource と指定した面です。NotLightSource の指定が勝ちます。
        /// </summary>
        public bool IsLightSource => !NotLightSource
            && ((Rules & ShadowFlags.LightSource) != 0 || LightingModel.IsFullGlow(Emissive));

        /// <summary>
        /// 光芒の板 (灯りのまわりに貼った、ぼかしたアルファの光る板) かどうかです。
        /// 光源で、マテリアルが半透明か、テクスチャのアルファがぼかしたグラデーションの面です。
        /// 光は物ではないので、影を落とさず、ガラスとして日光を弱めることもしません。
        /// 信号機の灯器のように、抜きがはっきりした光る面 (アルファが 0 か 1 に寄った絵) は含みません。
        /// </summary>
        public bool IsGlowSprite => IsLightSource && (IsTranslucent || IsCutout && Shape != null && Shape.IsSoft && !IsStencil);

        /// <summary>局所光の光源として使うときの、モデル座標での面の中心です。<see cref="ModelInfo.EnsureLightGeometry"/> で求めます。</summary>
        public NVector3 LightCenter;

        /// <summary>局所光の光源として使うときの、面のいちばん長い辺の長さ [m] です。</summary>
        public float LightSize;

        /// <summary>面のテクスチャの平均の色 (0〜1) です。光の色に使います。まだ求めていなければ X が NaN です。</summary>
        public NVector3 TextureColor = new NVector3(float.NaN);
    }

    /// <summary>影の描画に必要な、モデルごとの情報です。</summary>
    internal sealed class ModelInfo
    {
        private static int NextId;

        private ModelInfo(Mesh mesh, SubsetInfo[] subsets, SubsetInfo[] fakeShadows, BoundingSphere localBounds, NVector3 localMin, NVector3 localMax, bool hasNormal, bool hasUv, bool skipped)
        {
            HasSkippedSubset = skipped;
            Id = ++NextId;
            Mesh = mesh;
            Subsets = subsets;
            FakeShadows = fakeShadows;
            LocalBounds = localBounds;
            LocalMin = localMin;
            LocalMax = localMax;
            HasNormal = hasNormal;
            HasUv = hasUv;

            // 疑似影の板も、FakeShadows = keep のあいだは BVE が描くので、硬く抜けるかの判定には入れます。
            // 入れないと、板のぼかしたアルファを見落としてモデルごと硬く抜き、板が真っ黒な四角になります。
            var all = new List<SubsetInfo>(subsets);
            all.AddRange(fakeShadows);
            foreach (SubsetInfo subset in all)
            {
                subset.IsStencil = subset.Shape != null && subset.Shape.IsStencil;
                if (subset.Texture is null && !subset.NeverTextured) HasPendingTexture = true;

                // ここから下は、1 回目の描画を硬く抜けるかの判定です。2 回目の面は 1 回目に描かれません。
                if (subset.IsLate)
                {
                    HasLateSubset = true;
                    continue;
                }
                if (subset.IsCutout) HasCutout = true;
                if (subset.IsStencil) HasStencil = true;
                if (subset.IsTranslucent) HasSoftTranslucent = true;
                if (subset.IsCutout && subset.Shape != null && subset.Shape.IsSoft) HasSoftCutout = true;
            }

            // 抜きの面があり、わざと薄くしてある面もぼかした絵も無いモデルだけ、硬く抜けます。
            // 不透明な面が混ざっているだけなら、合成を切っても変わりません。
            //
            // BVE はモデルを 2 回に分けて描きます。1 回目はマテリアルが不透明な面だけを深度を書いて描き、
            // 2 回目はマテリアルのアルファが 1 未満の面 (Is2D) だけを深度を書かずに描きます。
            // ホームドアのガラスは 2 回目なので、1 回目の枠を硬く抜いてもガラスは巻き込みません。
            AllStencil = HasStencil && !HasSoftTranslucent && !HasSoftCutout;

        }

        /// <summary>調査用の通し番号です。</summary>
        public int Id { get; }

        /// <summary>
        /// 床下などの疑似影の板です。影を落とす物にも受ける面にも数えません。
        /// FakeShadows = merge のときだけ、影の比率へ掛けて描きます。
        /// </summary>
        public SubsetInfo[] FakeShadows { get; }

        /// <summary>アルファを持つテクスチャを使った面があるかどうかです。柵や木の板がこれに当たります。</summary>
        public bool HasCutout { get; private set; }

        /// <summary>アルファが透明と不透明にはっきり分かれたテクスチャを使った面があるかどうかです。</summary>
        public bool HasStencil { get; private set; }

        /// <summary>BVE が 2 回目 (半透明パス) に描く面があるかどうかです。ガラスがこれに当たります。</summary>
        public bool HasLateSubset { get; private set; }

        /// <summary>汚れやグラデーションのような、わざとぼかしたアルファのテクスチャを使った面があるかどうかです。</summary>
        public bool HasSoftCutout { get; private set; }

        /// <summary>
        /// 影の計算から外した面があるかどうかです。BVE はその面も描くので、
        /// 中身が分からないまま合成を切ると壊すおそれがあります。
        /// </summary>
        public bool HasSkippedSubset { get; }

        /// <summary>
        /// 絵のある面がすべて「抜き」かどうかです。これが真のモデルだけ、まるごと硬く抜けます。
        ///
        /// BVE はモデルを 1 回の呼び出しで描くので、合成を切るとそのモデルの全部の面に効きます。
        /// 抜きの面と、合成に頼った面 (ホームドアのガラスなど) が同居していると、
        /// ガラスまで消えてしまいます。
        /// </summary>
        public bool AllStencil { get; private set; }

        /// <summary>
        /// マテリアル自体が半透明な面があるかどうかです。窓ガラスのように、わざと透かしている面です。
        /// こういうモデルは硬く抜いてはいけません。
        /// </summary>
        public bool HasSoftTranslucent { get; private set; }

        /// <summary>BVE のストラクチャー名です (同じモデルを使い回すキーが複数あれば、最初のキー)。分からないときは空です。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>このモデルを指すストラクチャーのキーです (BVE が同じモデルを使い回すキーをすべて)。分からないときは空です。</summary>
        public IReadOnlyList<string> Keys { get; set; } = new string[0];

        /// <summary>ストラクチャーと材質の表 (IStructureRules) を引く番号です。マップのストラクチャーでなければ −1 です。</summary>
        public int ModelId { get; set; } = -1;

        /// <summary>BveShadow.rules.txt と路線の指定による指定です。</summary>
        public bool CanCast { get; set; } = true;
        public bool CanReceive { get; set; } = true;

        /// <summary>BVE 側のモデルです。どの信号かを見分けるのに使います。</summary>
        public object Source { get; set; }

        /// <summary>自動の除外を無視して、必ず影を落とす / 受けるかどうかです。</summary>
        public bool ForceCast { get; set; }

        /// <summary>光源 (自己発光物) の面があるかどうかです。局所光の光源を拾うときに、そうでないモデルを素早く飛ばします。</summary>
        public bool HasLightSource { get; set; }

        private bool LightGeometryReady;

        /// <summary>
        /// 光源の面ごとに、モデル座標での中心と大きさを求めます。最初に光源として使うときに 1 回だけ行います。
        /// 面の番号 (属性) ごとに三角形をたどるので、頂点を共有していても、その面の範囲だけを測れます。
        /// 読めないモデルは、モデル全体の箱を使います。
        /// </summary>
        public void EnsureLightGeometry()
        {
            if (LightGeometryReady) return;
            LightGeometryReady = true;

            NVector3 wholeCenter = (LocalMin + LocalMax) * 0.5f;
            NVector3 wholeSize = LocalMax - LocalMin;
            int count = 0;
            foreach (SubsetInfo subset in Subsets)
            {
                subset.LightCenter = wholeCenter;
                subset.LightSize = Math.Max(wholeSize.X, Math.Max(wholeSize.Y, wholeSize.Z));
                count = Math.Max(count, subset.Index + 1);
            }
            if (Mesh is null || Mesh.Disposed || count == 0) return;

            var wanted = new bool[count];
            bool any = false;
            foreach (SubsetInfo subset in Subsets)
            {
                if (!subset.IsLightSource) continue;
                wanted[subset.Index] = true;
                any = true;
            }
            if (!any) return;

            var min = new NVector3[count];
            var max = new NVector3[count];
            var seen = new bool[count];
            if (!MeasureSubsets(Mesh, wanted, min, max, seen)) return;

            foreach (SubsetInfo subset in Subsets)
            {
                if (!seen[subset.Index]) continue;
                NVector3 size = max[subset.Index] - min[subset.Index];
                subset.LightCenter = (min[subset.Index] + max[subset.Index]) * 0.5f;
                subset.LightSize = Math.Max(size.X, Math.Max(size.Y, size.Z));
            }
        }

        /// <summary>
        /// 指定した材質番号の面ごとに、モデル座標での範囲 (最小と最大の点) を求めます。
        /// 頂点の形式を読めないモデルや、バッファーを読めないときは偽を返します。
        /// </summary>
        private static bool MeasureSubsets(Mesh mesh, bool[] wanted, NVector3[] min, NVector3[] max, bool[] seen)
        {
            int count = wanted.Length;
            int positionOffset = -1;
            foreach (VertexElement element in mesh.GetDeclaration())
            {
                if (element.Stream == 0 && element.Usage == DeclarationUsage.Position && element.UsageIndex == 0
                    && (element.Type == DeclarationType.Float3 || element.Type == DeclarationType.Float4)) positionOffset = element.Offset;
            }
            if (positionOffset < 0) return false;

            try
            {
                int faceCount = mesh.FaceCount;
                int vertexCount = mesh.VertexCount;
                int stride = mesh.BytesPerVertex;
                bool use32 = (mesh.CreationOptions & MeshFlags.Use32Bit) != 0;

                var attributes = new int[faceCount];
                DataStream attributeStream = mesh.LockAttributeBuffer(LockFlags.ReadOnly);
                try { attributeStream.ReadRange(attributes, 0, faceCount); }
                finally { mesh.UnlockAttributeBuffer(); attributeStream.Dispose(); }

                var indices = new int[faceCount * 3];
                DataStream indexStream = mesh.LockIndexBuffer(LockFlags.ReadOnly);
                try
                {
                    if (use32)
                    {
                        indexStream.ReadRange(indices, 0, indices.Length);
                    }
                    else
                    {
                        var shorts = new ushort[indices.Length];
                        indexStream.ReadRange(shorts, 0, shorts.Length);
                        for (int i = 0; i < shorts.Length; i++) indices[i] = shorts[i];
                    }
                }
                finally { mesh.UnlockIndexBuffer(); indexStream.Dispose(); }

                var positions = new NVector3[vertexCount];
                DataStream vertexStream = mesh.LockVertexBuffer(LockFlags.ReadOnly);
                try
                {
                    for (int i = 0; i < vertexCount; i++)
                    {
                        vertexStream.Position = (long)i * stride + positionOffset;
                        Vector3 p = vertexStream.Read<Vector3>();
                        positions[i] = new NVector3(p.X, p.Y, p.Z);
                    }
                }
                finally { mesh.UnlockVertexBuffer(); vertexStream.Dispose(); }

                for (int face = 0; face < faceCount; face++)
                {
                    int attribute = attributes[face];
                    if (attribute < 0 || attribute >= count || !wanted[attribute]) continue;
                    for (int corner = 0; corner < 3; corner++)
                    {
                        int index = indices[face * 3 + corner];
                        if (index < 0 || index >= vertexCount) continue;
                        NVector3 p = positions[index];
                        if (!seen[attribute]) { min[attribute] = p; max[attribute] = p; seen[attribute] = true; }
                        else { min[attribute] = NVector3.Min(min[attribute], p); max[attribute] = NVector3.Max(max[attribute], p); }
                    }
                }

                return true;
            }
            catch (Exception)
            {
                // 読めないモデルは、呼び出し側でモデル全体の箱のままにします。
                return false;
            }
        }

        /// <summary>
        /// 床下などの疑似影の板を探します。真っ黒なマテリアル (拡散色も自己発光もほぼ 0) に、アルファのある絵か
        /// マテリアルの薄さで縁をぼかした、レールの高さ (モデル座標の高さ −1.5〜0.8 m) にある水平な板です。
        /// 車両の床下の機器のモデル (南海の VVVFUnderM1 の Shadow.png など) によく入っています。
        /// </summary>
        private static List<SubsetInfo> FindFakeShadows(Mesh mesh, List<SubsetInfo> subsets)
        {
            var found = new List<SubsetInfo>();
            int count = 0;
            var candidates = new List<SubsetInfo>();
            foreach (SubsetInfo subset in subsets)
            {
                // ChangeAlpha の面は、作者が昼夜で出し入れする面 (夜の窓の明かりなど) なので、疑似影の板とはみなしません。
                if (subset.HasDynamicAlpha) continue;
                if (Math.Max(subset.Diffuse.X, Math.Max(subset.Diffuse.Y, subset.Diffuse.Z)) > 0.1f) continue;
                if (Math.Max(subset.Emissive.X, Math.Max(subset.Emissive.Y, subset.Emissive.Z)) > 0.1f) continue;
                bool softTexture = subset.Texture != null && (subset.IsCutout || subset.Shape != null && subset.Shape.IsSoft);
                if (!subset.IsTranslucent && !softTexture) continue;
                candidates.Add(subset);
                count = Math.Max(count, subset.Index + 1);
            }
            if (candidates.Count == 0) return found;

            var wanted = new bool[count];
            foreach (SubsetInfo subset in candidates) wanted[subset.Index] = true;
            var min = new NVector3[count];
            var max = new NVector3[count];
            var seen = new bool[count];
            if (!MeasureSubsets(mesh, wanted, min, max, seen)) return found;

            foreach (SubsetInfo subset in candidates)
            {
                if (!seen[subset.Index]) continue;
                NVector3 size = max[subset.Index] - min[subset.Index];
                float longer = Math.Max(size.X, size.Z);
                float shorter = Math.Min(size.X, size.Z);
                if (size.Y > Math.Max(0.05f, longer * 0.03f)) continue;
                if (shorter < 0.5f || longer < 1.5f) continue;
                if (max[subset.Index].Y > 0.8f || min[subset.Index].Y < -1.5f) continue;
                found.Add(subset);
            }
            return found;
        }

        /// <summary>面ごとに AlwaysCastShadow と指定された面があるかどうかです。高さによる除外を、その面だけ打ち消します。</summary>
        public bool AnySubsetForceCast { get; set; }

        /// <summary>ルールで「必ず硬く抜く」と指定されたかどうかです。</summary>
        public bool ForceHardCutout { get; set; }

        /// <summary>ルールで「BVE の描き方のまま」と指定されたかどうかです。</summary>
        public bool NeverHardCutout { get; set; }
        public bool ForceReceive { get; set; }

        public Mesh Mesh { get; }

        /// <summary>形 (Mesh) が無いか、破棄されているかどうかです。描画 1 回ごとに見るので、確保しない ComObjects.IsDisposed を使います。</summary>
        public bool MeshDisposed => ComObjects.IsDisposed(Mesh);

        public SubsetInfo[] Subsets { get; }
        public BoundingSphere LocalBounds { get; }

        /// <summary>モデル座標での、頂点を囲む直方体です。球より狭いので、空の板などを見分けるのに使います。</summary>
        public NVector3 LocalMin { get; }
        public NVector3 LocalMax { get; }
        public bool HasNormal { get; }
        public bool HasUv { get; }

        /// <summary>シェーダーの種類を選ぶ番号です。bit0 = 法線、bit1 = テクスチャ座標。</summary>
        public int Variant => (HasNormal ? 1 : 0) | (HasUv ? 2 : 0);

        /// <summary>まだテクスチャを読めていない面があるかどうかです。</summary>
        public bool HasPendingTexture { get; private set; }

        // ---- 面ごとに直接描くための準備 ----
        // D3DX の DrawSubset は、面を 1 つ描くたびに頂点の形式・頂点バッファー・インデックスバッファーを設定し直します。
        // 影マップ・重ね描き・AO では 1 フレームに数万回描くので、モデルが替わったときだけ設定し、面ごとは描く命令だけにします。

        /// <summary>Mesh から借りた頂点バッファーです。手放すときに Dispose で参照を返します。</summary>
        private VertexBuffer DirectVertices;
        private IndexBuffer DirectIndices;
        private VertexFormat DirectFormat;
        private int DirectStride;

        /// <summary>面の番号ごとの、描く範囲 (属性テーブルの行) です。その面が無ければ null です。</summary>
        private AttributeRange?[] DirectRanges;

        /// <summary>直接描けないモデルです。D3DX の DrawSubset に任せます。</summary>
        private bool DirectUnavailable;

        /// <summary>面を 1 つ描きます。</summary>
        /// <param name="bound">
        /// いま装置に頂点とインデックスを設定してあるモデルです。同じモデルが続くあいだは設定し直しません。
        /// 描画の並びの最初と、ほかの描き方 (DrawUserPrimitives など) を挟んだあとは null にしてください。
        /// </param>
        public void Draw(Device device, SubsetInfo subset, ref ModelInfo bound)
        {
            if (!ReferenceEquals(bound, this))
            {
                if (!Bind(device, bound))
                {
                    // D3DX は頂点とインデックスを設定し直すので、次のモデルは必ず設定します。
                    bound = null;
                    Mesh.DrawSubset(subset.Index);
                    return;
                }
                bound = this;
            }

            if (subset.Index >= DirectRanges.Length) return;
            AttributeRange? range = DirectRanges[subset.Index];
            if (range is null) return;
            AttributeRange r = range.Value;
            device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, r.VertexStart, r.VertexCount, r.FaceStart * 3, r.FaceCount);
        }

        // ---- 同じモデルの何か所もの置き場所を、まとめて描くための準備 (インスタンス) ----

        /// <summary>
        /// このフレームのモデルのまとまり (ShadowRenderer.ComputeDrawBounds) での番号と、それを付けたフレームの印です。
        /// 印がそのフレームの印と違えば、番号はまだ付いていません。
        /// </summary>
        internal int GroupSlot;
        internal int GroupStamp;

        private static int LastGroupStamp;

        /// <summary>モデルのまとまりを作り直すときに、新しい印を返します。どの ShadowRenderer とも重なりません。</summary>
        internal static int NextGroupStamp() => ++LastGroupStamp;

        /// <summary>
        /// 置き場所をまとめてインスタンスで描けるかどうかです。面ごとに直接描けるモデルなら真です (まだなら、ここで準備します)。
        /// D3DX の DrawSubset に任せるモデルは偽で、1 つずつ描きます。
        /// </summary>
        public bool CanInstance
        {
            get
            {
                if (DirectUnavailable) return false;
                if (ComObjects.IsDisposed(DirectVertices) || ComObjects.IsDisposed(DirectIndices)) return PrepareDirect();
                return true;
            }
        }

        /// <summary>直接描くときの頂点の形式 (FVF) です。<see cref="CanInstance"/> が真のときだけ意味があります。</summary>
        public VertexFormat DirectVertexFormat => DirectFormat;

        /// <summary>
        /// インスタンスで描くために、このモデルの頂点 (stream 0) とインデックスを設定します。頂点の宣言と stream 1 は InstanceBuffer.Bind が設定します。
        /// 設定できなければ偽です。
        /// </summary>
        public bool BindInstanced(Device device)
        {
            if (!CanInstance) return false;
            device.SetStreamSource(0, DirectVertices, 0, DirectStride);
            device.Indices = DirectIndices;
            return true;
        }

        /// <summary>
        /// 面を 1 つ、InstanceBuffer.Bind で設定した置き場所の数だけまとめて描きます。stream 0 を何回読むか (count) と stream 1 の読み方は、
        /// InstanceBuffer.Bind が設定します (工程の終わりの InstanceBuffer.End で 1 に戻します)。
        /// </summary>
        public void DrawInstanced(Device device, SubsetInfo subset)
        {
            if (DirectRanges is null || subset.Index >= DirectRanges.Length) return;
            AttributeRange? range = DirectRanges[subset.Index];
            if (range is null) return;
            AttributeRange r = range.Value;
            device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, r.VertexStart, r.VertexCount, r.FaceStart * 3, r.FaceCount);
        }

        private bool Bind(Device device, ModelInfo previous)
        {
            if (DirectUnavailable) return false;
            // 同じ Mesh を別の情報も使っていると、SlimDX は同じ包みを返すので、向こうが Dispose していることがあります。
            if (ComObjects.IsDisposed(DirectVertices) || ComObjects.IsDisposed(DirectIndices))
            {
                if (!PrepareDirect()) return false;
            }
            device.SetStreamSource(0, DirectVertices, 0, DirectStride);
            device.Indices = DirectIndices;
            if (previous is null || previous.DirectFormat != DirectFormat) device.VertexFormat = DirectFormat;
            return true;
        }

        private bool PrepareDirect()
        {
            ReleaseDirect(true);
            try
            {
                VertexFormat format = Mesh.VertexFormat;
                AttributeRange[] table = Mesh.GetAttributeTable();
                // FVF で表せない頂点の形式と、属性テーブルの無いモデルは D3DX に任せます。
                if (format == VertexFormat.None || table is null || table.Length == 0)
                {
                    DirectUnavailable = true;
                    return false;
                }

                int count = 0;
                foreach (SubsetInfo subset in Subsets) count = Math.Max(count, subset.Index + 1);
                foreach (SubsetInfo subset in FakeShadows) count = Math.Max(count, subset.Index + 1);
                var ranges = new AttributeRange?[count];
                foreach (AttributeRange range in table)
                {
                    if (range.AttribId < 0 || range.AttribId >= count) continue;
                    // 同じ面が何行にも分かれている (並べ替えていない) モデルは、D3DX と同じ描き方になるとは限らないので任せます。
                    if (ranges[range.AttribId] != null)
                    {
                        DirectUnavailable = true;
                        return false;
                    }
                    ranges[range.AttribId] = range;
                }

                DirectVertices = Mesh.VertexBuffer;
                DirectIndices = Mesh.IndexBuffer;
                DirectFormat = format;
                DirectStride = Mesh.BytesPerVertex;
                DirectRanges = ranges;
                if (DirectVertices is null || DirectIndices is null)
                {
                    ReleaseDirect(true);
                    DirectUnavailable = true;
                    return false;
                }
                return true;
            }
            catch (SlimDXException)
            {
                ReleaseDirect(true);
                DirectUnavailable = true;
                return false;
            }
        }

        /// <summary>
        /// 直接描くために Mesh から借りたバッファーを返します。
        /// デバイスを作り直したあとは、前のデバイスの物を解放すると落ちるので、dispose を偽にして手放すだけにします。
        /// </summary>
        public void ReleaseDirect(bool dispose)
        {
            if (dispose)
            {
                if (DirectVertices != null && !DirectVertices.Disposed) DirectVertices.Dispose();
                if (DirectIndices != null && !DirectIndices.Disposed) DirectIndices.Dispose();
            }
            DirectVertices = null;
            DirectIndices = null;
            DirectRanges = null;
        }

        /// <summary>
        /// テクスチャを取れなかった面を読み直します。
        /// BVE はテクスチャを遅れて読み込むことがあり、初めて見たときの状態だけを覚えると、
        /// 架線や架線金具のような抜けのある板を「テクスチャなし = 不透明」として扱ってしまいます。
        /// そうなると板全体が影を落とし、空に四角い影が出ます。
        /// </summary>
        /// <summary>
        /// 遅れて読み込まれたテクスチャを見つけた回数です。変わったら、抜きの無い四角で描いた影が取り置きに残っているかもしれません。
        /// </summary>
        public static int TexturesResolved { get; private set; }

        /// <summary>
        /// このモデルで最後に遅れて読み込まれたテクスチャを見つけたときの <see cref="TexturesResolved"/> の値です。まだ無ければ 0 です。
        /// 取っておいた影マップのうち、このモデルが範囲にかかるカスケードだけを描き直すのに使います。
        /// </summary>
        public int ResolvedStamp { get; private set; }

        /// <summary>
        /// このモデルの面のどれかの ChangeAlpha が、MaterialOverrides.AlphaCrossings が since だったあとで、影を落とすかどうかの境をまたいだかどうかです。
        /// </summary>
        public bool AlphaCrossedSince(int since)
        {
            foreach (SubsetInfo subset in Subsets)
            {
                MaterialOverrides.DynamicAlpha alpha = subset.AlphaSource;
                if (alpha != null && alpha.CrossStamp > since) return true;
            }
            return false;
        }

        /// <summary>
        /// BVE の材質 (MaterialInfo の実体) のテクスチャを、確保せずに読む口です。ShadowExtension が作って渡します。
        /// null なら BveTypes の口 (MaterialInfo.Texture) で読みます。
        /// </summary>
        public static Func<object, Texture> TextureGetter { get; set; }

        public void RefreshTextures()
        {
            if (!HasPendingTexture) return;

            bool pending = false;
            Func<object, Texture> getter = TextureGetter;
            foreach (SubsetInfo subset in Subsets)
            {
                if (!(subset.Texture is null) || subset.NeverTextured) continue;

                Texture texture = null;
                try
                {
                    MaterialInfo source = subset.Source;
                    if (source != null) texture = getter != null ? getter(source.Src) : source.Texture;
                }
                catch (Exception)
                {
                }

                if (ComObjects.IsDisposed(texture))
                {
                    pending = true;
                    continue;
                }

                subset.Texture = texture;
                TexturesResolved++;
                ResolvedStamp = TexturesResolved;
                subset.IsCutout = HasTransparentTexels(texture);
                subset.Shape = MeasureTexture(texture);
                subset.IsStencil = subset.Shape != null && subset.Shape.IsStencil;
                if (subset.IsCutout) HasCutout = true;
                if (subset.IsStencil) HasStencil = true;
            }

            HasPendingTexture = pending;
        }

        /// <summary>これより薄いマテリアルの面は、8 ビットの合成で 0 になり、画面に何も残しません。</summary>
        private const float InvisibleAlpha = SubsetInfo.InvisibleAlpha;

        /// <param name="meshOverride">
        /// モデルの Mesh の代わりに使う形です。PutBetween で置いたストラクチャーのように、
        /// BVE が頂点を動かして描くものに使います。
        /// </param>
        public static ModelInfo Create(Model model, Mesh meshOverride = null)
        {
            if (model is null) return null;

            Mesh mesh = meshOverride ?? model.Mesh;
            if (mesh is null || mesh.Disposed) return null;

            MaterialInfo[] materials = model.Materials;
            if (materials is null || materials.Length == 0) return null;
            // .x から読んだ材質 (テクスチャのファイル名) です。PutBetween の形 (meshOverride) も、元のモデルの材質を見ます。
            ExtendedMaterial[] fileMaterials = FileMaterials(model.Mesh, materials.Length);

            bool skipped = false;
            var subsets = new List<SubsetInfo>(materials.Length);
            for (int i = 0; i < materials.Length; i++)
            {
                MaterialInfo material = materials[i];
                if (material is null)
                {
                    skipped = true;
                    continue;
                }

                // 疑似影の板は、BVE に描かせないようアルファを 0 にしていることがあるので、書き換える前の値で調べます。
                // ChangeMaterial は当てた値 (路線の指定を使っているとき)、ChangeAlpha は毎フレーム変わるので、いまの値を別に読みます。
                Material m = FakeShadowMaterials.Original(material);
                MaterialOverrides.DynamicAlpha dynamicAlpha = MaterialOverrides.AlphaOf(material);

                // マテリアルのアルファが 0 の面は、BVE が描いても何も映りません。路線の作者が面を隠すのに使います。
                // 影・ガラス・重ね描きで描いても結果は変わらないので、最初から外します。
                // 中央西線の勝川駅付近では、線路や壁のモデルに 1 つあたり 15 面ほどあり、1 フレームに 5 万回以上の無駄な描画になっていました。
                // ChangeAlpha の面は、いま 0 でも夜やトンネルで見えるようになるので外しません。
                if (dynamicAlpha is null && m.Diffuse.Alpha < InvisibleAlpha)
                {
                    skipped = true;
                    continue;
                }

                subsets.Add(new SubsetInfo
                {
                    Index = i,
                    Texture = material.Texture,
                    NeverTextured = material.Texture is null && fileMaterials != null && string.IsNullOrEmpty(fileMaterials[i].TextureFileName),
                    Diffuse = ToVector3(m.Diffuse),
                    Ambient = ToVector3(m.Ambient),
                    Emissive = ToVector3(m.Emissive),
                    Alpha = m.Diffuse.Alpha,
                    AlphaSource = dynamicAlpha,
                    // アルファが運転中に変わる面は、硬く抜く判定で不透明とみなさないよう、いつも半透明として扱います。
                    IsTranslucent = dynamicAlpha != null || m.Diffuse.Alpha < 0.99f,
                    IsCutout = HasTransparentTexels(material.Texture),
                    Shape = MeasureTexture(material.Texture),
                    Source = material,
                    // 西武池袋線のホームドアでは、緑のガラスがこれでした。
                    IsLate = material.Is2D,
                });
                if (material.Is2D) skipped = true;
            }

            // 床下などの疑似影の板は、影を落とす物にも受ける面にも数えず、別に持ちます (FakeShadows の設定で扱いを決めます)。
            List<SubsetInfo> fakes = FindFakeShadows(mesh, subsets);
            foreach (SubsetInfo fake in fakes)
            {
                subsets.Remove(fake);
                skipped = true;
            }
            if (subsets.Count == 0 && fakes.Count == 0) return null;

            VertexElement[] declaration = mesh.GetDeclaration();
            int positionOffset = -1;
            bool hasNormal = false;
            bool hasUv = false;
            foreach (VertexElement element in declaration)
            {
                if (element.Stream != 0) continue;

                if (element.Usage == DeclarationUsage.Position && element.UsageIndex == 0 && (element.Type == DeclarationType.Float3 || element.Type == DeclarationType.Float4)) positionOffset = element.Offset;
                if (element.Usage == DeclarationUsage.Normal && element.UsageIndex == 0 && element.Type == DeclarationType.Float3) hasNormal = true;
                if (element.Usage == DeclarationUsage.TextureCoordinate && element.UsageIndex == 0 && element.Type == DeclarationType.Float2) hasUv = true;
            }
            BoundingSphere bounds;
            NVector3 localMin, localMax;
            if (positionOffset < 0)
            {
                // 頂点の形式を読み取れないモデルです。範囲が分からないので、常に描く大きさとして扱います。
                bounds = new BoundingSphere(NVector3.Zero, 1e6f);
                localMin = new NVector3(-1e6f);
                localMax = new NVector3(1e6f);
            }
            else
            {
                bounds = ComputeBounds(mesh, positionOffset, out localMin, out localMax);
            }
            return new ModelInfo(mesh, subsets.ToArray(), fakes.ToArray(), bounds, localMin, localMax, hasNormal, hasUv, skipped);
        }

        /// <summary>
        /// .x から読んだときの材質 (テクスチャのファイル名を持ちます) です。BVE は Mesh.FromFile で読んだ材質から、同じ順に面の材質を作り、
        /// ファイル名があるときだけテクスチャを読みます。法線の無いモデルは、BVE が形を複製し直すので材質が残らず、そのときは null です。
        /// 数が面の材質と合わないときも null です (順番が合っているか分からないため)。
        /// </summary>
        private static ExtendedMaterial[] FileMaterials(Mesh mesh, int count)
        {
            try
            {
                if (ComObjects.IsDisposed(mesh)) return null;
                ExtendedMaterial[] materials = mesh.GetMaterials();
                return materials != null && materials.Length == count ? materials : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 面ごとに写しておいた材質の値 (拡散色・環境光・自己発光・アルファ) を、いまの材質 (MaterialOverrides.Base) から取り直します。
        /// 路線の指定を入り切りして ChangeMaterial を当てたり戻したりしたときに呼びます。光源かどうか (IsLightSource) は写した値から決まるので、
        /// HasLightSource も決め直します。作ったときに外した面 (アルファ 0 の面) と、硬く抜けるかの判定は作り直しません。
        /// </summary>
        public void RefreshMaterialCopies()
        {
            Refresh(Subsets);
            Refresh(FakeShadows);
            UpdateLightSourceFlag();
        }

        private static void Refresh(SubsetInfo[] subsets)
        {
            foreach (SubsetInfo subset in subsets)
            {
                if (subset.Source is null) continue;
                Material m = FakeShadowMaterials.Original(subset.Source);
                subset.Diffuse = ToVector3(m.Diffuse);
                subset.Ambient = ToVector3(m.Ambient);
                subset.Emissive = ToVector3(m.Emissive);
                subset.Alpha = m.Diffuse.Alpha;
                subset.AlphaSource = MaterialOverrides.AlphaOf(subset.Source);
                subset.IsTranslucent = subset.AlphaSource != null || m.Diffuse.Alpha < 0.99f;
                // 光の色はテクスチャ × 拡散色で決まるので、次に光源として使うときに求め直します。
                subset.TextureColor = new NVector3(float.NaN);
            }
        }

        /// <summary>光源の面があるかどうか (HasLightSource) を、面の指定と材質の値から決め直します。</summary>
        public void UpdateLightSourceFlag()
        {
            bool any = false;
            foreach (SubsetInfo subset in Subsets) if (subset.IsLightSource) any = true;
            HasLightSource = any;
        }

        /// <summary>カメラ空間へ移したときの、モデルのいちばん低い点の高さ [m] を返します。</summary>
        public float MinCameraHeight(System.Numerics.Matrix4x4 modelToCamera)
            => MinCameraHeight(new System.Numerics.Vector4(modelToCamera.M12, modelToCamera.M22, modelToCamera.M32, modelToCamera.M42));

        /// <summary>カメラ空間へ移したときの、モデルのいちばん低い点の高さ [m] を、変換の 2 列目 (M12、M22、M32、M42) から返します。</summary>
        public float MinCameraHeight(System.Numerics.Vector4 column)
        {
            // Y 成分が最小になる端点は、各軸の係数の符号で決まります。
            float x = column.X >= 0 ? LocalMin.X : LocalMax.X;
            float y = column.Y >= 0 ? LocalMin.Y : LocalMax.Y;
            float z = column.Z >= 0 ? LocalMin.Z : LocalMax.Z;
            return x * column.X + y * column.Y + z * column.Z + column.W;
        }

        private static BoundingSphere ComputeBounds(Mesh mesh, int positionOffset, out NVector3 boxMin, out NVector3 boxMax)
        {
            int count = mesh.VertexCount;
            int stride = mesh.BytesPerVertex;

            DataStream stream = null;
            try
            {
                stream = mesh.LockVertexBuffer(LockFlags.ReadOnly);

                NVector3 min = new NVector3(float.MaxValue);
                NVector3 max = new NVector3(float.MinValue);
                var positions = new NVector3[count];
                for (int i = 0; i < count; i++)
                {
                    stream.Position = (long)i * stride + positionOffset;
                    Vector3 p = stream.Read<Vector3>();
                    positions[i] = new NVector3(p.X, p.Y, p.Z);
                    min = NVector3.Min(min, positions[i]);
                    max = NVector3.Max(max, positions[i]);
                }
                if (count == 0)
                {
                    boxMin = NVector3.Zero;
                    boxMax = NVector3.Zero;
                    return new BoundingSphere(NVector3.Zero, 0);
                }

                boxMin = min;
                boxMax = max;
                NVector3 center = (min + max) * 0.5f;
                float radiusSquared = 0;
                foreach (NVector3 p in positions) radiusSquared = Math.Max(radiusSquared, NVector3.DistanceSquared(center, p));

                return new BoundingSphere(center, (float)Math.Sqrt(radiusSquared));
            }
            catch (Direct3D9Exception)
            {
                // 読み取れない頂点バッファは、常に描く大きさとして扱います。
                boxMin = new NVector3(-1e6f);
                boxMax = new NVector3(1e6f);
                return new BoundingSphere(NVector3.Zero, 1e6f);
            }
            finally
            {
                if (stream != null)
                {
                    try { mesh.UnlockVertexBuffer(); }
                    finally { stream.Dispose(); }
                }
            }
        }

        private sealed class TextureClassification
        {
            public bool IsCutout;
            public TextureShape Shape;
        }

        // この表だけを理由に、使い終わったテクスチャを保持しないようにします。
        private static ConditionalWeakTable<Texture, TextureClassification> CutoutCache = new ConditionalWeakTable<Texture, TextureClassification>();

        private static ConditionalWeakTable<Texture, TextureClassification> StencilCache = new ConditionalWeakTable<Texture, TextureClassification>();

        /// <summary>
        /// テクスチャのアルファが、透明と不透明のどちらかに寄っているかどうかを調べます。
        /// 柵や木のような「抜き」の絵と、一様に薄い汚れや影の板とを見分けるためのものです。
        /// 抜きの絵はアルファテストで硬く抜いても見た目が変わりませんが、薄い板を硬く抜くと
        /// 真っ黒な四角になってしまいます。結果はテクスチャごとに覚えます。
        /// </summary>
        private static TextureShape MeasureTexture(Texture texture)
        {
            if (texture is null || texture.Disposed) return null;
            if (StencilCache.TryGetValue(texture, out TextureClassification cached)) return cached.Shape;

            TextureShape shape = null;
            ScannedTextures++;
            CountFormat(texture);
            try
            {
                shape = ScanStencil(texture);
                if (shape != null && shape.IsStencil) StencilTextures++;

                // 抜きのテクスチャは、透明な画素の色が使われないまま残っていることがあります。
                // 多くは下絵の青や黒で、拡大すると縁に混ざって見えてしまいます。
                if (shape != null && shape.IsStencil && BleedCutoutColor) BleedTransparentColor(texture);
            }
            catch (Exception)
            {
                shape = null;
            }

            StencilCache.Add(texture, new TextureClassification { IsCutout = shape != null && shape.IsStencil, Shape = shape });
            return shape;
        }

        /// <summary>
        /// 抜きのテクスチャで、透明な画素の色を隣の不透明な色で埋め、縮小版を作り直します。
        ///
        /// 透過 PNG や BMP は、抜いた部分に下絵の色 (多くは真っ青) がそのまま残っています。
        /// 絵として見えなくても、拡大のときに隣の画素と混ぜられ、縁に青い筋として出ます。
        /// さらに悪いのが縮小版 (ミップマップ) で、BVE は透明な画素も同じ重みで平均するため、
        /// 遠くの架線柱では斜材そのものが青くなります。
        ///
        /// そこで、原寸の透明部分を隣の色で埋めたうえで、縮小版をアルファで重みづけして作り直します。
        /// 透明な画素の色は重み 0 になるので、どれだけ小さくしても青は混ざりません。
        /// アルファには触らないので、形は変わりません。
        /// </summary>
        private static void BleedTransparentColor(Texture texture)
        {
            if (texture.GetLevelDescription(0).Format != Format.A8R8G8B8) return;

            SurfaceDescription top = texture.GetLevelDescription(0);
            if (top.Pool != Pool.Managed && top.Pool != Pool.SystemMemory) return;

            byte[] previous;
            int previousWidth;
            int previousHeight;
            try
            {
                previous = BleedLevel0(texture, out previousWidth, out previousHeight);
            }
            catch (Exception)
            {
                return;
            }

            if (previous is null) return;
            BledTextures++;

            for (int level = 1; level < texture.LevelCount; level++)
            {
                SurfaceDescription description = texture.GetLevelDescription(level);
                int width = Math.Max(1, description.Width);
                int height = Math.Max(1, description.Height);

                // 標準どおり半分ずつ小さくなっていないときは、触らずにやめます。
                if (width != Math.Max(1, previousWidth / 2) || height != Math.Max(1, previousHeight / 2)) return;

                byte[] level_ = Downsample(previous, previousWidth, previousHeight, width, height);
                try
                {
                    WriteLevel(texture, level, level_, width, height);
                }
                catch (Exception)
                {
                    return;
                }

                previous = level_;
                previousWidth = width;
                previousHeight = height;
            }
        }

        /// <summary>原寸の透明な画素に、隣の不透明な色を広げます。戻り値は詰めて並べた BGRA です。</summary>
        private static byte[] BleedLevel0(Texture texture, out int width, out int height)
        {
            SurfaceDescription description = texture.GetLevelDescription(0);
            width = description.Width;
            height = description.Height;
            if (width < 2 || height < 2 || (long)width * height > 4 * 1024 * 1024) return null;

            byte[] pixels = ReadLevel(texture, 0, width, height);

            // アルファには触りません。形は描くときのアルファテストで決まります。
            // ここで書き換えると、合成のまま描かれるモデル (信号の裏板など) が使う絵まで
            // 恒久的に変わり、拡張を切っても元に戻りません。

            // 透明な画素は、遠い所まで全部埋めます。拡大で混ざるのは隣どうしだけですが、BVE はミップマップを使わずに
            // 異方性フィルターで縮小するので、遠くの物では縁から何画素も離れた透明な画素の色まで拾います。
            // 縁の 1〜2 画素だけを埋めていたころは、西武池袋線の信号機の頭の角に、透明な部分のベージュがにじんでいました。
            BleedAll(pixels, width, height);

            WriteLevel(texture, 0, pixels, width, height);
            return pixels;
        }

        private static byte[] ReadLevel(Texture texture, int level, int width, int height)
        {
            var pixels = new byte[width * height * 4];
            DataRectangle locked = texture.LockRectangle(level, LockFlags.ReadOnly);
            try
            {
                for (int y = 0; y < height; y++)
                {
                    locked.Data.Position = (long)y * locked.Pitch;
                    locked.Data.Read(pixels, y * width * 4, width * 4);
                }
            }
            finally
            {
                texture.UnlockRectangle(level);
            }
            return pixels;
        }

        private static void WriteLevel(Texture texture, int level, byte[] pixels, int width, int height)
        {
            DataRectangle locked = texture.LockRectangle(level, LockFlags.None);
            try
            {
                for (int y = 0; y < height; y++)
                {
                    locked.Data.Position = (long)y * locked.Pitch;
                    locked.Data.Write(pixels, y * width * 4, width * 4);
                }
            }
            finally
            {
                texture.UnlockRectangle(level);
            }
        }

        /// <summary>
        /// 透明な画素すべてに、近い不透明な画素の色を広げます。不透明な画素から 1 周ずつ外へ広げ、
        /// 各周では、すでに色の決まった周りの画素 (8 近傍) の平均を入れます。アルファは変えません。
        /// </summary>
        private static void BleedAll(byte[] pixels, int width, int height)
        {
            int count = width * height;
            var known = new bool[count];
            var queued = new bool[count];
            int opaque = 0;
            for (int i = 0; i < count; i++)
            {
                if (pixels[i * 4 + 3] >= 8)
                {
                    known[i] = true;
                    opaque++;
                }
            }
            // 全部が不透明か、全部が透明なら、埋めるものも元にする色もありません。
            if (opaque == 0 || opaque == count) return;

            // 最初の周は、不透明な画素に隣り合う透明な画素です。
            var frontier = new List<int>();
            for (int i = 0; i < count; i++)
            {
                if (known[i]) continue;
                if (HasKnownNeighbor(known, i, width, height))
                {
                    frontier.Add(i);
                    queued[i] = true;
                }
            }

            var colors = new List<int>();
            while (frontier.Count > 0)
            {
                // この周の色は、前の周までに決まった画素だけから求めます (この周の中で流れないように)。
                colors.Clear();
                foreach (int i in frontier)
                {
                    int x = i % width, y = i / width;
                    int b = 0, g = 0, r = 0, n = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= height) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx;
                            if (nx < 0 || nx >= width || (dx == 0 && dy == 0)) continue;
                            int j = ny * width + nx;
                            if (!known[j]) continue;
                            b += pixels[j * 4];
                            g += pixels[j * 4 + 1];
                            r += pixels[j * 4 + 2];
                            n++;
                        }
                    }
                    colors.Add(n == 0 ? -1 : ((b / n) | ((g / n) << 8) | ((r / n) << 16)));
                }

                var next = new List<int>();
                for (int k = 0; k < frontier.Count; k++)
                {
                    int i = frontier[k];
                    int color = colors[k];
                    if (color >= 0)
                    {
                        pixels[i * 4] = (byte)(color & 0xFF);
                        pixels[i * 4 + 1] = (byte)((color >> 8) & 0xFF);
                        pixels[i * 4 + 2] = (byte)((color >> 16) & 0xFF);
                        // アルファはそのままです。形は変えません。
                    }
                    known[i] = true;
                }
                foreach (int i in frontier)
                {
                    int x = i % width, y = i / width;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= height) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx;
                            if (nx < 0 || nx >= width) continue;
                            int j = ny * width + nx;
                            if (known[j] || queued[j]) continue;
                            queued[j] = true;
                            next.Add(j);
                        }
                    }
                }
                frontier = next;
            }
        }

        private static bool HasKnownNeighbor(bool[] known, int i, int width, int height)
        {
            int x = i % width, y = i / width;
            for (int dy = -1; dy <= 1; dy++)
            {
                int ny = y + dy;
                if (ny < 0 || ny >= height) continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx;
                    if (nx < 0 || nx >= width || (dx == 0 && dy == 0)) continue;
                    if (known[ny * width + nx]) return true;
                }
            }
            return false;
        }

        /// <summary>アルファを重みにして半分の大きさへ縮めます。透明な画素の色は混ざりません。</summary>
        private static byte[] Downsample(byte[] source, int sourceWidth, int sourceHeight, int width, int height)
        {
            var result = new byte[width * height * 4];

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int b = 0, g = 0, r = 0, weight = 0, alpha = 0, plainB = 0, plainG = 0, plainR = 0, count = 0;

                    for (int dy = 0; dy < 2; dy++)
                    {
                        int sy = Math.Min(y * 2 + dy, sourceHeight - 1);
                        for (int dx = 0; dx < 2; dx++)
                        {
                            int sx = Math.Min(x * 2 + dx, sourceWidth - 1);
                            int n = (sy * sourceWidth + sx) * 4;
                            int a = source[n + 3];

                            b += source[n] * a;
                            g += source[n + 1] * a;
                            r += source[n + 2] * a;
                            weight += a;
                            alpha += a;

                            plainB += source[n];
                            plainG += source[n + 1];
                            plainR += source[n + 2];
                            count++;
                        }
                    }

                    int offset = (y * width + x) * 4;
                    if (weight > 0)
                    {
                        result[offset] = (byte)(b / weight);
                        result[offset + 1] = (byte)(g / weight);
                        result[offset + 2] = (byte)(r / weight);
                    }
                    else
                    {
                        // 四隅とも透明なときは、色の平均をそのまま置きます。
                        result[offset] = (byte)(plainB / count);
                        result[offset + 1] = (byte)(plainG / count);
                        result[offset + 2] = (byte)(plainR / count);
                    }

                    result[offset + 3] = (byte)(alpha / count);
                }
            }

            return result;
        }

        /// <summary>にじみを取ったテクスチャの数です。調査データに出します。</summary>
        public static int BledTextures { get; private set; }

        /// <summary>抜きかどうかを調べたテクスチャの数です。</summary>
        public static int ScannedTextures { get; private set; }

        /// <summary>抜きと判定したテクスチャの数です。</summary>
        public static int StencilTextures { get; private set; }

        /// <summary>見かけたテクスチャの形式と数です。にじみ取りが効く形式かを調べるために残します。</summary>
        public static readonly Dictionary<string, int> TextureFormats = new Dictionary<string, int>();

        private static void CountFormat(Texture texture)
        {
            try
            {
                SurfaceDescription description = texture.GetLevelDescription(0);
                string key = description.Format + "/" + description.Pool;
                TextureFormats.TryGetValue(key, out int count);
                TextureFormats[key] = count + 1;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// 抜きのテクスチャの透明な部分を、隣の色で埋めるかどうかです。
        /// 設定から毎フレーム入れ直します。
        /// </summary>
        public static bool BleedCutoutColor { get; set; }

        private static TextureShape ScanStencil(Texture texture)
        {
            SurfaceDescription description = texture.GetLevelDescription(0);
            var shape = new TextureShape
            {
                Format = description.Format,
                Width = description.Width,
                Height = description.Height,
            };

            // 1 ビットしかアルファを持てない形式は、中間の値を持てないので必ず抜きです。
            if (description.Format == Format.A1R5G5B5)
            {
                shape.IsStencil = true;
                shape.Reason = "1bit";
                return shape;
            }

            // 中身を見られるのは、取り出してよい置き場にあるものだけです。
            if (description.Pool != Pool.Managed && description.Pool != Pool.SystemMemory)
            {
                shape.Reason = "pool";
                return shape;
            }

            if (shape.Width < 4 || shape.Height < 4 || (long)shape.Width * shape.Height > 4096L * 4096L)
            {
                shape.Reason = "size";
                return shape;
            }

            byte[] alpha = ReadAlphaMap(texture, description.Format, shape.Width, shape.Height);
            if (alpha is null)
            {
                shape.Reason = "format";
                return shape;
            }

            shape.Scan(alpha);
            return shape;
        }

        /// <summary>
        /// テクスチャのアルファだけを 1 画素 1 バイトで取り出します。
        /// BVE が読み込むテクスチャはほとんど DXT 圧縮なので、そこを解かないと
        /// 柵も木も「抜きではない」と判定してしまいます。色には触りません。
        /// </summary>
        private static byte[] ReadAlphaMap(Texture texture, Format format, int width, int height)
        {
            if (format == Format.A8R8G8B8) return ReadAlphaRaw(texture, width, height);
            if (format == Format.Dxt1 || format == Format.Dxt3 || format == Format.Dxt5)
            {
                return ReadAlphaCompressed(texture, format, width, height);
            }
            return null;
        }

        private static byte[] ReadAlphaRaw(Texture texture, int width, int height)
        {
            var alpha = new byte[width * height];
            DataRectangle locked = texture.LockRectangle(0, LockFlags.ReadOnly);
            try
            {
                var row = new byte[locked.Pitch];
                for (int y = 0; y < height; y++)
                {
                    locked.Data.Position = (long)y * locked.Pitch;
                    locked.Data.Read(row, 0, locked.Pitch);

                    int target = y * width;
                    for (int x = 0; x < width; x++) alpha[target + x] = row[x * 4 + 3];
                }
            }
            finally
            {
                texture.UnlockRectangle(0);
            }
            return alpha;
        }

        private static byte[] ReadAlphaCompressed(Texture texture, Format format, int width, int height)
        {
            int blocksX = (width + 3) / 4;
            int blocksY = (height + 3) / 4;
            int blockSize = format == Format.Dxt1 ? 8 : 16;

            var alpha = new byte[width * height];
            var levels = new int[8];

            DataRectangle locked = texture.LockRectangle(0, LockFlags.ReadOnly);
            try
            {
                var row = new byte[locked.Pitch];
                for (int by = 0; by < blocksY; by++)
                {
                    locked.Data.Position = (long)by * locked.Pitch;
                    locked.Data.Read(row, 0, locked.Pitch);

                    for (int bx = 0; bx < blocksX; bx++)
                    {
                        int offset = bx * blockSize;
                        if (offset + blockSize > row.Length) break;
                        FillBlock(alpha, width, height, bx, by, row, offset, format, levels);
                    }
                }
            }
            finally
            {
                texture.UnlockRectangle(0);
            }
            return alpha;
        }

        private static void FillBlock(byte[] alpha, int width, int height, int bx, int by,
            byte[] row, int offset, Format format, int[] levels)
        {
            for (int i = 0; i < 16; i++)
            {
                int x = bx * 4 + (i & 3);
                int y = by * 4 + (i >> 2);
                if (x >= width || y >= height) continue;
                alpha[y * width + x] = (byte)BlockAlpha(row, offset, format, levels, i);
            }
        }

        private static int BlockAlpha(byte[] row, int offset, Format format, int[] levels, int index)
        {
            if (format == Format.Dxt3)
            {
                // 1 画素 4 ビットのアルファが 16 個並んでいます。
                byte pair = row[offset + (index >> 1)];
                return ((index & 1) == 0 ? pair & 0x0F : pair >> 4) * 17;
            }

            if (format == Format.Dxt1)
            {
                // 色の両端の大小で、4 番目の色が「透明」か「色の混ぜ合わせ」かが決まります。
                int color0 = row[offset] | (row[offset + 1] << 8);
                int color1 = row[offset + 2] | (row[offset + 3] << 8);
                if (color0 > color1) return 255;

                int bits = row[offset + 4 + (index >> 2)];
                int code = (bits >> (2 * (index & 3))) & 3;
                return code == 3 ? 0 : 255;
            }

            // DXT5 は、両端の値と 3 ビットの番号で表します。
            if (index == 0)
            {
                levels[0] = row[offset];
                levels[1] = row[offset + 1];
                if (levels[0] > levels[1])
                {
                    for (int i = 1; i < 7; i++) levels[i + 1] = ((7 - i) * levels[0] + i * levels[1]) / 7;
                }
                else
                {
                    for (int i = 1; i < 5; i++) levels[i + 1] = ((5 - i) * levels[0] + i * levels[1]) / 5;
                    levels[6] = 0;
                    levels[7] = 255;
                }
            }

            long indices = 0;
            for (int i = 0; i < 6; i++) indices |= (long)row[offset + 2 + i] << (8 * i);
            return levels[(int)((indices >> (3 * index)) & 7)];
        }




        /// <summary>
        /// テクスチャに抜け (アルファの小さい画素) があるかどうかを調べます。
        /// 木や柵のような板を見分けるために使います。結果はテクスチャごとに覚えます。
        /// </summary>
        private static bool HasTransparentTexels(Texture texture)
        {
            if (texture is null || texture.Disposed) return false;
            if (CutoutCache.TryGetValue(texture, out TextureClassification cached)) return cached.IsCutout;

            bool result = Scan(texture);
            CutoutCache.Add(texture, new TextureClassification { IsCutout = result });
            return result;
        }

        /// <summary>
        /// テクスチャの形式だけで判定します。描画の最中にテクスチャをロックすると BVE の描画と競合するため、
        /// アルファを持つ形式かどうかで判定します。抜けのない 32 ビット画像も抜きありと出ますが、
        /// 影の濃さは画素のアルファに比例させるので、見た目には影響しません。
        /// CutoutShadow による除外では、BVE が実際に抜きで描いたかどうかも併せて見ます。
        /// 実際に影を薄くするのは画素ごとのアルファなので、見た目には影響しません。
        /// </summary>
        private static bool Scan(Texture texture)
        {
            try
            {
                switch (texture.GetLevelDescription(0).Format)
                {
                    case Format.A8R8G8B8:
                    case Format.A1R5G5B5:
                    case Format.A4R4G4B4:
                    case Format.Dxt1:
                    case Format.Dxt3:
                    case Format.Dxt5:
                        return true;

                    default:
                        return false;
                }
            }
            catch (Direct3D9Exception)
            {
                return false;
            }
        }

        public static void ClearTextureCache() => CutoutCache = new ConditionalWeakTable<Texture, TextureClassification>();

        private static NVector3 ToVector3(Color4 c) => new NVector3(c.Red, c.Green, c.Blue);
    }

    /// <summary>
    /// マップのストラクチャーの 1 つのモデルです (BVE 側の Model の実体ごと)。BVE が同じモデルを使い回すキーをまとめ、
    /// ストラクチャーと材質の表 (IStructureRules) を引く番号を持ちます。
    /// </summary>
    internal sealed class StructureModelNames
    {
        public StructureModelNames(object source, Model model, int modelId)
        {
            Source = source;
            Model = model;
            ModelId = modelId;
        }

        /// <summary>BVE 側の Model の実体です。</summary>
        public object Source { get; }

        public Model Model { get; }

        /// <summary>表を引く番号です (Model.Src の参照ごとの通し番号)。</summary>
        public int ModelId { get; }

        /// <summary>このモデルを指すキーです (マップの StructureModels の順)。</summary>
        public List<string> Keys { get; } = new List<string>();
    }

    /// <summary>BVE のモデルオブジェクトから <see cref="ModelInfo"/> を引くキャッシュです。</summary>
    internal sealed class ModelInfoCache
    {
        private struct CacheEntry
        {
            public Mesh Mesh;
            public ModelInfo Info;
        }

        private readonly Dictionary<object, CacheEntry> Items = new Dictionary<object, CacheEntry>(new ReferenceComparer());
        private Dictionary<object, StructureModelNames> Names = new Dictionary<object, StructureModelNames>(new ReferenceComparer());
        private IStructureRules Rules = StructureRuleTable.Empty;

        /// <summary>
        /// ストラクチャーのモデルの一覧と、モデルごとの指定の表を設定します。モデルの名前は先頭のキー、info.Keys には全部のキーを入れます。
        /// 作り済みの面の情報は捨てて、次に描くときに作り直します (ChangeMaterial は、これより前に当てておきます)。
        /// </summary>
        public void SetNames(IEnumerable<StructureModelNames> models, IStructureRules rules)
        {
            var map = new Dictionary<object, StructureModelNames>(new ReferenceComparer());
            if (models != null)
            {
                foreach (StructureModelNames model in models)
                {
                    if (model?.Source != null && !map.ContainsKey(model.Source)) map.Add(model.Source, model);
                }
            }
            Names = map;
            Rules = rules ?? StructureRuleTable.Empty;
            ClearItems(true);
            ClearDeformed(true);
            ModelInfo.ClearTextureCache();
        }

        /// <summary>
        /// 作り済みの面の情報 (Items と PutBetween の複製) に、別の表の指定を当て直します。面の情報は作り直しません。
        /// 路線の指定を運転中に入り切りしたときに使います。
        /// </summary>
        public void Reconfigure(IStructureRules rules)
        {
            Rules = rules ?? StructureRuleTable.Empty;
            foreach (CacheEntry entry in Items.Values)
                if (entry.Info != null) ApplyRules(entry.Info);
            foreach (DeformedEntry entry in Deformed.Values)
                if (entry.Info != null) ApplyRules(entry.Info);
        }

        /// <summary>
        /// 作り済みの面の情報が写した材質の値を取り直します (ChangeMaterial を当てたり戻したりしたあと)。
        /// </summary>
        public void RefreshMaterialCopies()
        {
            foreach (CacheEntry entry in Items.Values) entry.Info?.RefreshMaterialCopies();
            foreach (DeformedEntry entry in Deformed.Values) entry.Info?.RefreshMaterialCopies();
        }

        /// <summary>
        /// BVE の Model の実体から Mesh を、BveTypes の包みを作らずに読む口です。ShadowExtension が作って渡します。
        /// null なら BveTypes の口 (Model.FromSource(...).Mesh) で読みます (描くたびに包みを作ります)。
        /// </summary>
        public Func<object, Mesh> MeshGetter { get; set; }

        /// <summary>モデルの Mesh を読みます。BveTypes の包みを作ったときは model に返し、作らなかったときは null です。</summary>
        private Mesh ReadMesh(object modelSource, out Model model)
        {
            Func<object, Mesh> getter = MeshGetter;
            if (getter != null)
            {
                model = null;
                return getter(modelSource);
            }
            model = Model.FromSource(modelSource);
            return model.Mesh;
        }

        public ModelInfo Get(object modelSource)
        {
            Mesh mesh = ReadMesh(modelSource, out Model model);
            if (Items.TryGetValue(modelSource, out CacheEntry entry))
            {
                // BVE が同じオブジェクトを別の形状で使い回すことがあります。
                // 覚えている Mesh と今の Mesh が同じで、まだ破棄されていないときだけ使い回します。
                if (ReferenceEquals(entry.Mesh, mesh) && (mesh is null || !ComObjects.IsDisposed(mesh)))
                {
                    entry.Info?.RefreshTextures();
                    return entry.Info;
                }
            }

            // 形が替わったモデルの、前の情報が借りていたバッファーを返します。
            entry.Info?.ReleaseDirect(true);

            ModelInfo info = ModelInfo.Create(model ?? Model.FromSource(modelSource));
            if (info != null)
            {
                Configure(info, modelSource);
                RecordClassification(info);
            }
            Items[modelSource] = new CacheEntry { Mesh = mesh, Info = info };
            return info;
        }

        private void ClearItems(bool dispose)
        {
            foreach (CacheEntry entry in Items.Values) entry.Info?.ReleaseDirect(dispose);
            Items.Clear();
        }

        /// <summary>名前と、BveShadow.rules.txt と路線の指定の表を当てはめます。</summary>
        private void Configure(ModelInfo info, object modelSource)
        {
            if (Names.TryGetValue(modelSource, out StructureModelNames names) && names.Keys.Count > 0)
            {
                info.Name = names.Keys[0];
                info.Keys = names.Keys.ToArray();
                info.ModelId = names.ModelId;
            }
            info.Source = modelSource;
            ApplyRules(info);

            // 疑似影の板のマテリアルを覚えます。BVE に描かせるかどうかは、FakeShadows の設定で毎フレーム決めます。
            if (info.FakeShadows.Length > 0)
            {
                bool removed = false;
                foreach (SubsetInfo fake in info.FakeShadows) removed |= FakeShadowMaterials.Add(fake.Source);
                if (removed)
                {
                    // 疑似影の板と分かった材質には、ChangeMaterial と ChangeAlpha を当てません (隠す処理と書き合わないように)。
                    Log.Write($"「{info.Name}」の疑似影の板の材質に当てていた ChangeMaterial・ChangeAlpha を外しました (疑似影の板は FakeShadows の設定で扱います)。");
                    info.RefreshMaterialCopies();
                }
                string label = info.Name ?? "(名前のないモデル)";
                if (LoggedFakeShadows.Count < 30 && LoggedFakeShadows.Add(label))
                {
                    Log.Write($"疑似影の板として扱います: {label} [{string.Join(", ", Array.ConvertAll(info.FakeShadows, s => s.Index.ToString()))}]");
                }
            }
        }

        /// <summary>モデルの番号で表を引き、モデル全体と面ごとの旗を当てます。マップのストラクチャーでないモデル (他の列車など) には何も当てません。</summary>
        private void ApplyRules(ModelInfo info)
        {
            ModelRules rules = info.ModelId >= 0 ? Rules.Get(info.ModelId) : ModelRules.Empty;
            ShadowFlags flags = rules.ToModelFlags();
            info.CanCast = (flags & ShadowFlags.NoCastShadow) == 0;
            info.CanReceive = (flags & ShadowFlags.NoReceiveShadow) == 0;
            info.ForceCast = (flags & ShadowFlags.AlwaysCastShadow) != 0;
            info.ForceReceive = (flags & ShadowFlags.AlwaysReceiveShadow) != 0;
            info.ForceHardCutout = (flags & ShadowFlags.HardCutout) != 0;
            info.NeverHardCutout = (flags & ShadowFlags.NoHardCutout) != 0;
            info.AnySubsetForceCast = false;
            foreach (SubsetInfo subset in info.Subsets)
            {
                subset.Rules = rules.ToFlags(subset.Index);
                if (subset.ForceCast) info.AnySubsetForceCast = true;
            }
            info.UpdateLightSourceFlag();
        }

        /// <summary>ログに書いた、疑似影の板を持つモデルの名前です。同じ名前を何度も書かないためです。</summary>
        private readonly HashSet<string> LoggedFakeShadows = new HashSet<string>();

        private sealed class DeformedEntry
        {
            public object ModelSource;
            public Mesh SourceMesh;
            public Mesh Clone;
            public ModelInfo Info;
            public int LastUsedFrame;
        }

        /// <summary>PutBetween の置き場所ごとの形です。BVE が渡す頂点の配列をキーにします。</summary>
        private readonly Dictionary<object, DeformedEntry> Deformed = new Dictionary<object, DeformedEntry>(new ReferenceComparer());

        /// <summary>
        /// Structure[].PutBetween で置いたストラクチャーの形を返します。
        ///
        /// PutBetween のストラクチャーは、2 本の線路の間隔に合わせて頂点を動かしてから描かれます。
        /// BVE は置き場所ごとに動かした頂点の配列を持ち、描くたびにモデルの頂点へ書き写して、
        /// Mesh を使わずに描きます。影や AO の計算は Mesh を描くので、置き場所ごとに Mesh を複製し、
        /// 頂点の位置だけを書き換えたものを使います。面の向きは BVE と同じく元のままです。
        /// </summary>
        public ModelInfo GetDeformed(object modelSource, Vector3[] positions, Device device, int frame)
        {
            Mesh mesh = ReadMesh(modelSource, out Model model);
            if (ComObjects.IsDisposed(mesh)) return null;

            if (Deformed.TryGetValue(positions, out DeformedEntry entry))
            {
                if (ReferenceEquals(entry.ModelSource, modelSource) && ReferenceEquals(entry.SourceMesh, mesh)
                    && (entry.Clone is null || !ComObjects.IsDisposed(entry.Clone)))
                {
                    entry.LastUsedFrame = frame;
                    entry.Info?.RefreshTextures();
                    return entry.Info;
                }
                Release(entry, true);
                Deformed.Remove(positions);
            }

            Mesh clone = CloneWithPositions(device, mesh, positions);
            ModelInfo info = null;
            if (clone != null)
            {
                info = ModelInfo.Create(model ?? Model.FromSource(modelSource), clone);
                if (info is null)
                {
                    clone.Dispose();
                    clone = null;
                }
                else
                {
                    Configure(info, modelSource);
                }
            }
            Deformed[positions] = new DeformedEntry { ModelSource = modelSource, SourceMesh = mesh, Clone = clone, Info = info, LastUsedFrame = frame };
            return info;
        }

        /// <summary>
        /// しばらく描かれていない PutBetween の形を捨てます。
        /// BVE は列車が進むたびに前方のブロックを作り、そのたびに新しい頂点の配列を作るので、
        /// 捨てないと複製した Mesh が増え続けます。
        /// </summary>
        public void SweepDeformed(int frame, int maxAge)
        {
            if (Deformed.Count == 0) return;

            List<object> stale = null;
            foreach (KeyValuePair<object, DeformedEntry> pair in Deformed)
            {
                if (frame - pair.Value.LastUsedFrame <= maxAge) continue;
                if (stale is null) stale = new List<object>();
                stale.Add(pair.Key);
            }
            if (stale is null) return;

            foreach (object key in stale)
            {
                Release(Deformed[key], true);
                Deformed.Remove(key);
            }
        }

        /// <summary>PutBetween の置き場所ごとに複製している形の数です。</summary>
        public int DeformedCount => Deformed.Count;

        private static Mesh CloneWithPositions(Device device, Mesh source, Vector3[] positions)
        {
            VertexElement[] declaration = source.GetDeclaration();
            int positionOffset = -1;
            foreach (VertexElement element in declaration)
            {
                if (element.Stream == 0 && element.Usage == DeclarationUsage.Position && element.UsageIndex == 0
                    && (element.Type == DeclarationType.Float3 || element.Type == DeclarationType.Float4)) positionOffset = element.Offset;
            }
            if (positionOffset < 0) return null;

            // 管理プールに置くと、画面の大きさを変えたときの Reset でも作り直さずに済みます。
            Mesh clone = source.Clone(device, MeshFlags.Managed | (source.CreationOptions & MeshFlags.Use32Bit), declaration);
            try
            {
                int stride = clone.BytesPerVertex;
                int count = Math.Min(clone.VertexCount, positions.Length);
                DataStream stream = clone.LockVertexBuffer(LockFlags.None);
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        stream.Position = (long)i * stride + positionOffset;
                        stream.Write(positions[i]);
                    }
                }
                finally
                {
                    clone.UnlockVertexBuffer();
                    stream.Dispose();
                }
            }
            catch
            {
                clone.Dispose();
                throw;
            }
            return clone;
        }

        private static void Release(DeformedEntry entry, bool dispose)
        {
            entry.Info?.ReleaseDirect(dispose);
            if (dispose && entry.Clone != null && !entry.Clone.Disposed) entry.Clone.Dispose();
            entry.Clone = null;
            entry.Info = null;
        }

        private void ClearDeformed(bool dispose)
        {
            foreach (DeformedEntry entry in Deformed.Values) Release(entry, dispose);
            Deformed.Clear();
        }

        /// <summary>
        /// 抜き判定の結果を 1 行ずつ残します。判定を外したときに、どの数値で外したのかが
        /// 分からないと直しようがないので、調査データ (textures.csv) に出します。
        /// </summary>
        private static void RecordClassification(ModelInfo info)
        {
            if (ClassificationLog.Count > 20000) return;

            foreach (SubsetInfo subset in info.Subsets)
            {
                TextureShape shape = subset.Shape;
                ClassificationLog.Add(string.Join(",",
                    Escape(info.Name),
                    subset.Index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    shape is null ? "-" : shape.Format.ToString(),
                    shape is null ? "0" : shape.Width.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    shape is null ? "0" : shape.Height.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Ratio(shape is null ? 0 : shape.ClearRatio),
                    Ratio(shape is null ? 0 : shape.MiddleRatio),
                    Ratio(shape is null ? 0 : shape.InsideRatio),
                    Ratio(shape is null ? 0 : shape.InsideOfMiddle),
                    subset.Alpha.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                    subset.IsTranslucent ? "1" : "0",
                    subset.IsCutout ? "1" : "0",
                    subset.IsStencil ? "1" : "0",
                    shape is null ? "none" : shape.Reason,
                    System.Math.Max(subset.Emissive.X, System.Math.Max(subset.Emissive.Y, subset.Emissive.Z)).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                    subset.IsLightSource ? "1" : "0",
                    subset.IsGlowSprite ? "1" : "0",
                    subset.IsLate ? "1" : "0",
                    subset.Rules == ShadowFlags.None ? "" : subset.Rules.ToString().Replace(",", " ")));
            }
        }

        private static string Ratio(float value)
            => value.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture);

        private static string Escape(string value)
            => string.IsNullOrEmpty(value) ? "" : value.Replace(",", " ");

        /// <summary>抜き判定の記録です。調査データに書き出します。</summary>
        public static readonly List<string> ClassificationLog = new List<string>();

        /// <param name="disposeMeshes">
        /// 複製した Mesh を破棄するかどうかです。デバイスが作り直されたあとは、前のデバイスの Mesh を
        /// 破棄できない (既に無い COM を解放しようとして落ちる) ので、偽にして手放すだけにします。
        /// </param>
        public void Clear(bool disposeMeshes = true)
        {
            ClearItems(disposeMeshes);
            ClearDeformed(disposeMeshes);
            ModelInfo.ClearTextureCache();
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
