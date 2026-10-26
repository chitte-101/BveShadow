using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveTypes.ClassWrappers;

using BveShadow.Core;

using BoundingSphere = BveShadow.Core.BoundingSphere;

using NVector3 = System.Numerics.Vector3;

namespace BveShadow.Rendering
{
    internal sealed class SubsetInfo
    {
        public int Index;
        public Texture Texture;
        public NVector3 Diffuse;
        public NVector3 Ambient;
        public NVector3 Emissive;
        public float Alpha;
        public bool IsTranslucent;

        /// <summary>テクスチャに抜け (透過) があるかどうかです。木や柵のような板を見分けます。</summary>
        public bool IsCutout;
    }

    /// <summary>影の描画に必要な、モデルごとの情報です。</summary>
    internal sealed class ModelInfo
    {
        private static int NextId;

        private ModelInfo(Mesh mesh, SubsetInfo[] subsets, BoundingSphere localBounds, NVector3 localMin, NVector3 localMax, bool hasNormal, bool hasUv)
        {
            Id = ++NextId;
            Mesh = mesh;
            Subsets = subsets;
            LocalBounds = localBounds;
            LocalMin = localMin;
            LocalMax = localMax;
            HasNormal = hasNormal;
            HasUv = hasUv;
        }

        /// <summary>調査用の通し番号です。</summary>
        public int Id { get; }

        /// <summary>BVE のストラクチャー名です。分からないときは空です。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>BveShadow.rules.txt による指定です。</summary>
        public bool CanCast { get; set; } = true;
        public bool CanReceive { get; set; } = true;

        /// <summary>自動の除外を無視して、必ず影を落とす / 受けるかどうかです。</summary>
        public bool ForceCast { get; set; }
        public bool ForceReceive { get; set; }

        public Mesh Mesh { get; }
        public SubsetInfo[] Subsets { get; }
        public BoundingSphere LocalBounds { get; }

        /// <summary>モデル座標での、頂点を囲む直方体です。球より狭いので、空の板などを見分けるのに使います。</summary>
        public NVector3 LocalMin { get; }
        public NVector3 LocalMax { get; }
        public bool HasNormal { get; }
        public bool HasUv { get; }

        /// <summary>シェーダーの種類を選ぶ番号です。bit0 = 法線、bit1 = テクスチャ座標。</summary>
        public int Variant => (HasNormal ? 1 : 0) | (HasUv ? 2 : 0);

        public static ModelInfo Create(Model model)
        {
            if (model is null) return null;

            Mesh mesh = model.Mesh;
            if (mesh is null || mesh.Disposed) return null;

            MaterialInfo[] materials = model.Materials;
            if (materials is null || materials.Length == 0) return null;

            var subsets = new List<SubsetInfo>(materials.Length);
            for (int i = 0; i < materials.Length; i++)
            {
                MaterialInfo material = materials[i];
                if (material is null || material.Is2D) continue;

                Material m = material.Material;
                subsets.Add(new SubsetInfo
                {
                    Index = i,
                    Texture = material.Texture,
                    Diffuse = ToVector3(m.Diffuse),
                    Ambient = ToVector3(m.Ambient),
                    Emissive = ToVector3(m.Emissive),
                    Alpha = m.Diffuse.Alpha,
                    IsTranslucent = m.Diffuse.Alpha < 0.99f,
                    IsCutout = HasTransparentTexels(material.Texture),
                });
            }
            if (subsets.Count == 0) return null;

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
            return new ModelInfo(mesh, subsets.ToArray(), bounds, localMin, localMax, hasNormal, hasUv);
        }

        /// <summary>カメラ空間へ移したときの、モデルのいちばん低い点の高さ [m] を返します。</summary>
        public float MinCameraHeight(System.Numerics.Matrix4x4 modelToCamera)
        {
            // Y 成分が最小になる端点は、各軸の係数の符号で決まります。
            float x = modelToCamera.M12 >= 0 ? LocalMin.X : LocalMax.X;
            float y = modelToCamera.M22 >= 0 ? LocalMin.Y : LocalMax.Y;
            float z = modelToCamera.M32 >= 0 ? LocalMin.Z : LocalMax.Z;
            return x * modelToCamera.M12 + y * modelToCamera.M22 + z * modelToCamera.M32 + modelToCamera.M42;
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
        }

        // この表だけを理由に、使い終わったテクスチャを保持しないようにします。
        private static ConditionalWeakTable<Texture, TextureClassification> CutoutCache = new ConditionalWeakTable<Texture, TextureClassification>();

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
        /// 画素は読みません。抜けのない 32 ビット画像も「抜けあり」と出ますが、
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

    /// <summary>BVE のモデルオブジェクトから <see cref="ModelInfo"/> を引くキャッシュです。</summary>
    internal sealed class ModelInfoCache
    {
        private struct CacheEntry
        {
            public Mesh Mesh;
            public ModelInfo Info;
        }

        private readonly Dictionary<object, CacheEntry> Items = new Dictionary<object, CacheEntry>(new ReferenceComparer());
        private Dictionary<object, string> Names = new Dictionary<object, string>(new ReferenceComparer());
        private HashSet<object> SignalModels = new HashSet<object>(new ReferenceComparer());
        private bool SignalsReceive = true;
        private BveShadow.Core.ShadowRules Rules = BveShadow.Core.ShadowRules.Empty;

        /// <summary>ストラクチャー名の一覧と、名前ごとの指定を設定します。</summary>
        public void SetNames(IEnumerable<KeyValuePair<object, string>> names, BveShadow.Core.ShadowRules rules, IEnumerable<object> signalModels, bool signalsReceive)
        {
            var signals = new HashSet<object>(new ReferenceComparer());
            if (signalModels != null)
            {
                foreach (object model in signalModels)
                {
                    if (model != null) signals.Add(model);
                }
            }
            SignalModels = signals;
            SignalsReceive = signalsReceive;
            var map = new Dictionary<object, string>(new ReferenceComparer());
            if (names != null)
            {
                foreach (KeyValuePair<object, string> pair in names)
                {
                    if (pair.Key != null) map[pair.Key] = pair.Value;
                }
            }
            Names = map;
            Rules = rules ?? BveShadow.Core.ShadowRules.Empty;
            Items.Clear();
            ModelInfo.ClearTextureCache();
        }

        public ModelInfo Get(object modelSource)
        {
            Model model = Model.FromSource(modelSource);

            Mesh mesh = model.Mesh;
            if (Items.TryGetValue(modelSource, out CacheEntry entry))
            {
                // BVE が同じオブジェクトを別の形状で使い回すことがあります。
                // 覚えている Mesh と今の Mesh が同じで、まだ破棄されていないときだけ使い回します。
                if (ReferenceEquals(entry.Mesh, mesh) && (mesh is null || !mesh.Disposed)) return entry.Info;
            }

            ModelInfo info = ModelInfo.Create(model);
            if (info != null)
            {
                if (Names.TryGetValue(modelSource, out string name)) info.Name = name;
                BveShadow.Core.ShadowFlags flags = Rules.GetFlags(info.Name);
                info.CanCast = (flags & BveShadow.Core.ShadowFlags.NoCastShadow) == 0;
                info.CanReceive = (flags & BveShadow.Core.ShadowFlags.NoReceiveShadow) == 0;
                info.ForceCast = (flags & BveShadow.Core.ShadowFlags.AlwaysCastShadow) != 0;
                info.ForceReceive = (flags & BveShadow.Core.ShadowFlags.AlwaysReceiveShadow) != 0;
                if (!SignalsReceive && SignalModels.Contains(modelSource) && !info.ForceReceive) info.CanReceive = false;
            }
            Items[modelSource] = new CacheEntry { Mesh = mesh, Info = info };
            return info;
        }

        public void Clear()
        {
            Items.Clear();
            ModelInfo.ClearTextureCache();
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
