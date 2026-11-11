using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Rendering;

using BoundingSphere = BveShadow.Core.BoundingSphere;
using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;

namespace ShadowBench
{
    /// <summary>倍精度の剛体変換です (D3D と同じ行ベクトルの規約: v × M)。行は右・上・前・位置です。</summary>
    internal struct DMatrix
    {
        public double M11, M12, M13, M21, M22, M23, M31, M32, M33, M41, M42, M43;

        public static DMatrix Identity => new DMatrix { M11 = 1, M22 = 1, M33 = 1 };

        public static DMatrix Translation(double x, double y, double z)
        {
            DMatrix m = Identity;
            m.M41 = x; m.M42 = y; m.M43 = z;
            return m;
        }

        /// <summary>Y 軸まわりの回転です。正で右 (+X) へ向きます。</summary>
        public static DMatrix RotationY(double yaw)
        {
            double c = Math.Cos(yaw), s = Math.Sin(yaw);
            return new DMatrix { M11 = c, M13 = -s, M22 = 1, M31 = s, M33 = c };
        }

        /// <summary>X 軸まわりの回転です。正で前 (+Z) が上 (+Y) へ向きます。</summary>
        public static DMatrix RotationX(double pitch)
        {
            double c = Math.Cos(pitch), s = Math.Sin(pitch);
            return new DMatrix { M11 = 1, M22 = c, M23 = -s, M32 = s, M33 = c };
        }

        public static DMatrix operator *(DMatrix a, DMatrix b) => new DMatrix
        {
            M11 = a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31,
            M12 = a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32,
            M13 = a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33,
            M21 = a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31,
            M22 = a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32,
            M23 = a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33,
            M31 = a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31,
            M32 = a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32,
            M33 = a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33,
            M41 = a.M41 * b.M11 + a.M42 * b.M21 + a.M43 * b.M31 + b.M41,
            M42 = a.M41 * b.M12 + a.M42 * b.M22 + a.M43 * b.M32 + b.M42,
            M43 = a.M41 * b.M13 + a.M42 * b.M23 + a.M43 * b.M33 + b.M43,
        };

        /// <summary>回転と平行移動だけの行列の逆です。</summary>
        public DMatrix InverseRigid()
        {
            var r = new DMatrix
            {
                M11 = M11, M12 = M21, M13 = M31,
                M21 = M12, M22 = M22, M23 = M32,
                M31 = M13, M32 = M23, M33 = M33,
            };
            r.M41 = -(M41 * r.M11 + M42 * r.M21 + M43 * r.M31);
            r.M42 = -(M41 * r.M12 + M42 * r.M22 + M43 * r.M32);
            r.M43 = -(M41 * r.M13 + M42 * r.M23 + M43 * r.M33);
            return r;
        }

        public void TransformPoint(double x, double y, double z, out double ox, out double oy, out double oz)
        {
            ox = x * M11 + y * M21 + z * M31 + M41;
            oy = x * M12 + y * M22 + z * M32 + M42;
            oz = x * M13 + y * M23 + z * M33 + M43;
        }

        public NVector3 TransformDirection(NVector3 v) => new NVector3(
            (float)(v.X * M11 + v.Y * M21 + v.Z * M31),
            (float)(v.X * M12 + v.Y * M22 + v.Z * M32),
            (float)(v.X * M13 + v.Y * M23 + v.Z * M33));

        public NMatrix ToNumerics() => new NMatrix(
            (float)M11, (float)M12, (float)M13, 0,
            (float)M21, (float)M22, (float)M23, 0,
            (float)M31, (float)M32, (float)M33, 0,
            (float)M41, (float)M42, (float)M43, 1);
    }

    /// <summary>
    /// 人工の路線の中心線です。0〜1200 m は直線、1200〜1800 m は半径 800 m の右カーブ、その先は直線です。
    /// BVE と同じく 25 m ごとのブロックに分けて描きます。
    /// </summary>
    internal static class Track
    {
        public const double BlockLength = 25;
        public const double CurveStart = 1200;
        public const double CurveLength = 600;
        public const double Radius = 800;
        public const double Length = 4000;

        public static DMatrix Pose(double s)
        {
            double x, z, yaw;
            if (s <= CurveStart)
            {
                x = 0; z = s; yaw = 0;
            }
            else if (s <= CurveStart + CurveLength)
            {
                double theta = (s - CurveStart) / Radius;
                x = Radius - Radius * Math.Cos(theta);
                z = CurveStart + Radius * Math.Sin(theta);
                yaw = theta;
            }
            else
            {
                double end = CurveLength / Radius;
                double ex = Radius - Radius * Math.Cos(end);
                double ez = CurveStart + Radius * Math.Sin(end);
                double rest = s - CurveStart - CurveLength;
                x = ex + rest * Math.Sin(end);
                z = ez + rest * Math.Cos(end);
                yaw = end;
            }
            DMatrix m = DMatrix.RotationY(yaw);
            m.M41 = x; m.M42 = 0; m.M43 = z;
            return m;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MeshVertex
    {
        public float X, Y, Z, NX, NY, NZ, U, V;
    }

    /// <summary>面ごとに三角形をためて、属性テーブル付きの Mesh を作ります (BVE が読み込んだ X ファイルと同じく、面の番号で並べます)。</summary>
    internal sealed class MeshBuilder
    {
        private readonly List<MeshVertex>[] Vertices;
        private readonly List<int>[] Indices;

        public MeshBuilder(int subsets)
        {
            Vertices = new List<MeshVertex>[subsets];
            Indices = new List<int>[subsets];
            for (int i = 0; i < subsets; i++)
            {
                Vertices[i] = new List<MeshVertex>();
                Indices[i] = new List<int>();
            }
        }

        /// <summary>四角形を 1 枚足します。表 (法線 n の側) から見て時計回りになるよう、三角形の向きを決めます (BVE の CullMode は反時計回りを捨てます)。</summary>
        public void Quad(int subset, NVector3 p0, NVector3 p1, NVector3 p2, NVector3 p3, NVector3 n, float uScale, float vScale)
        {
            List<MeshVertex> v = Vertices[subset];
            int b = v.Count;
            n = NVector3.Normalize(n);
            v.Add(new MeshVertex { X = p0.X, Y = p0.Y, Z = p0.Z, NX = n.X, NY = n.Y, NZ = n.Z, U = 0, V = 0 });
            v.Add(new MeshVertex { X = p1.X, Y = p1.Y, Z = p1.Z, NX = n.X, NY = n.Y, NZ = n.Z, U = uScale, V = 0 });
            v.Add(new MeshVertex { X = p2.X, Y = p2.Y, Z = p2.Z, NX = n.X, NY = n.Y, NZ = n.Z, U = uScale, V = vScale });
            v.Add(new MeshVertex { X = p3.X, Y = p3.Y, Z = p3.Z, NX = n.X, NY = n.Y, NZ = n.Z, U = 0, V = vScale });
            bool front = NVector3.Dot(NVector3.Cross(p1 - p0, p2 - p0), n) > 0;
            List<int> i = Indices[subset];
            if (front) { i.Add(b); i.Add(b + 1); i.Add(b + 2); i.Add(b); i.Add(b + 2); i.Add(b + 3); }
            else { i.Add(b); i.Add(b + 2); i.Add(b + 1); i.Add(b); i.Add(b + 3); i.Add(b + 2); }
        }

        /// <summary>両面の板です (柵や木のように、裏からも見える板)。</summary>
        public void TwoSided(int subset, NVector3 p0, NVector3 p1, NVector3 p2, NVector3 p3, NVector3 n, float uScale, float vScale)
        {
            Quad(subset, p0, p1, p2, p3, n, uScale, vScale);
            Quad(subset, p0, p1, p2, p3, -n, uScale, vScale);
        }

        /// <summary>軸にそろった箱です。底を除いた 5 面を作ります。屋根だけ別の面にできます。</summary>
        public void Box(int sideSubset, int topSubset, NVector3 min, NVector3 max, float texelsPerMeter)
        {
            float w = max.X - min.X, h = max.Y - min.Y, d = max.Z - min.Z;
            float t = texelsPerMeter;
            // 前 (−Z)、後ろ (+Z)、左 (−X)、右 (+X)、上 (+Y)
            Quad(sideSubset, new NVector3(min.X, max.Y, min.Z), new NVector3(max.X, max.Y, min.Z), new NVector3(max.X, min.Y, min.Z), new NVector3(min.X, min.Y, min.Z), -NVector3.UnitZ, w * t, h * t);
            Quad(sideSubset, new NVector3(max.X, max.Y, max.Z), new NVector3(min.X, max.Y, max.Z), new NVector3(min.X, min.Y, max.Z), new NVector3(max.X, min.Y, max.Z), NVector3.UnitZ, w * t, h * t);
            Quad(sideSubset, new NVector3(min.X, max.Y, max.Z), new NVector3(min.X, max.Y, min.Z), new NVector3(min.X, min.Y, min.Z), new NVector3(min.X, min.Y, max.Z), -NVector3.UnitX, d * t, h * t);
            Quad(sideSubset, new NVector3(max.X, max.Y, min.Z), new NVector3(max.X, max.Y, max.Z), new NVector3(max.X, min.Y, max.Z), new NVector3(max.X, min.Y, min.Z), NVector3.UnitX, d * t, h * t);
            Quad(topSubset, new NVector3(min.X, max.Y, max.Z), new NVector3(max.X, max.Y, max.Z), new NVector3(max.X, max.Y, min.Z), new NVector3(min.X, max.Y, min.Z), NVector3.UnitY, w * t, d * t);
        }

        public Mesh Build(Device device, out NVector3 min, out NVector3 max)
        {
            int vertexCount = 0, faceCount = 0;
            for (int s = 0; s < Vertices.Length; s++)
            {
                vertexCount += Vertices[s].Count;
                faceCount += Indices[s].Count / 3;
            }
            var vertices = new MeshVertex[vertexCount];
            var indices = new short[faceCount * 3];
            var attributes = new int[faceCount];
            var table = new List<AttributeRange>();
            int vBase = 0, fBase = 0;
            min = new NVector3(float.MaxValue);
            max = new NVector3(float.MinValue);
            for (int s = 0; s < Vertices.Length; s++)
            {
                List<MeshVertex> sv = Vertices[s];
                List<int> si = Indices[s];
                for (int k = 0; k < sv.Count; k++)
                {
                    vertices[vBase + k] = sv[k];
                    var p = new NVector3(sv[k].X, sv[k].Y, sv[k].Z);
                    min = NVector3.Min(min, p);
                    max = NVector3.Max(max, p);
                }
                for (int k = 0; k < si.Count; k++) indices[fBase * 3 + k] = checked((short)(si[k] + vBase));
                int faces = si.Count / 3;
                for (int k = 0; k < faces; k++) attributes[fBase + k] = s;
                if (faces > 0)
                    table.Add(new AttributeRange { AttribId = s, FaceStart = fBase, FaceCount = faces, VertexStart = vBase, VertexCount = sv.Count });
                vBase += sv.Count;
                fBase += faces;
            }
            var mesh = new Mesh(device, faceCount, vertexCount, MeshFlags.Managed, VertexFormat.Position | VertexFormat.Normal | VertexFormat.Texture1);
            using (DataStream data = mesh.LockVertexBuffer(LockFlags.None)) data.WriteRange(vertices);
            mesh.UnlockVertexBuffer();
            using (DataStream data = mesh.LockIndexBuffer(LockFlags.None)) data.WriteRange(indices);
            mesh.UnlockIndexBuffer();
            using (DataStream data = mesh.LockAttributeBuffer(LockFlags.None)) data.WriteRange(attributes);
            mesh.UnlockAttributeBuffer();
            mesh.SetAttributeTable(table.ToArray());
            return mesh;
        }
    }

    /// <summary>面ごとの材質です。BVE の X ファイルの Material に当たります。</summary>
    internal sealed class BenchMaterial
    {
        public Texture Texture;
        public float Diffuse = 0.8f;
        public NVector3 Tint = NVector3.One;
        public float Alpha = 1;
        public bool Late => Alpha < 0.99f;
    }

    /// <summary>1 つのモデル (使い回す形) です。</summary>
    internal sealed class BenchModel
    {
        public string Name;
        public Mesh Mesh;
        public BenchMaterial[] Materials;
        public ModelInfo Info;
        public bool HasLate;
    }

    /// <summary>モデルを置いた 1 か所です。</summary>
    internal struct Instance
    {
        public BenchModel Model;
        public DMatrix ModelToWorld;
        public bool Dynamic;
    }

    /// <summary>
    /// 人工の路線です。線路 4 本、バラスト、まくらぎ、架線と電柱、柵、道路、地面、建物、木、ガラス屋根の駅を 25 m のブロックごとに置きます。
    /// 実際の路線 (京成の調査データ: 1 フレームに 1600 件ほど、小さな物が多い) に近い描画の数と大きさにしてあります。
    /// 乱数の種を固定するので、毎回同じ場面になります。
    /// </summary>
    internal sealed class Scene : IDisposable
    {
        private readonly List<IDisposable> Owned = new List<IDisposable>();
        public readonly List<Instance>[] Blocks;
        public readonly List<BenchModel> Models = new List<BenchModel>();
        public BenchModel TrainCar;

        /// <summary>道路橋の位置 [m] です。1 つ目は直線の終わり (カーブの手前)、2 つ目はカーブのあとの直線です。</summary>
        public const double OverpassAt = 1180, OverpassAt2 = 2900;
        public int StaticInstances;

        /// <param name="tunnelStart">トンネルの始まり [m] です (--tunnel)。NaN なら置きません (ふだんの場面は変わりません)。</param>
        /// <param name="tunnelEnd">トンネルの終わり [m] です。</param>
        public Scene(Device device, int seed, double density, double tunnelStart = double.NaN, double tunnelEnd = double.NaN)
        {
            var random = new Random(seed);
            Texture gravel = Noise(device, random, 0x8A8378, 40, false);
            Texture grass = Noise(device, random, 0x5E7F3A, 30, false);
            Texture concrete = Noise(device, random, 0xA8A8A0, 18, false);
            Texture asphalt = Noise(device, random, 0x4A4A4E, 10, false);
            Texture wood = Noise(device, random, 0x6B5038, 25, false);
            Texture facade = Facade(device, random);
            Texture fence = Lattice(device);
            Texture leaves = Leaves(device, random);

            BenchModel rail = Add(device, "rail", b => b.Box(0, 0, new NVector3(-0.035f, 0, 0), new NVector3(0.035f, 0.17f, 25), 0), M(null, 0.45f));
            BenchModel ballast = Add(device, "ballast", b =>
            {
                b.Quad(0, new NVector3(-1.6f, -0.02f, 0), new NVector3(-1.6f, -0.02f, 25), new NVector3(1.6f, -0.02f, 25), new NVector3(1.6f, -0.02f, 0), NVector3.UnitY, 1, 8);
                b.Quad(0, new NVector3(-2.3f, -0.4f, 0), new NVector3(-2.3f, -0.4f, 25), new NVector3(-1.6f, -0.02f, 25), new NVector3(-1.6f, -0.02f, 0), new NVector3(-0.5f, 1, 0), 1, 8);
                b.Quad(0, new NVector3(1.6f, -0.02f, 0), new NVector3(1.6f, -0.02f, 25), new NVector3(2.3f, -0.4f, 25), new NVector3(2.3f, -0.4f, 0), new NVector3(0.5f, 1, 0), 1, 8);
            }, M(gravel, 0.8f));
            BenchModel sleepers = Add(device, "sleepers", b =>
            {
                for (int k = 0; k < 40; k++)
                {
                    float z = k * 0.625f;
                    b.Box(0, 0, new NVector3(-1.05f, -0.02f, z), new NVector3(1.05f, 0.05f, z + 0.2f), 1);
                }
            }, M(wood, 0.7f));
            BenchModel ground = Add(device, "ground", b =>
            {
                b.Quad(0, new NVector3(-120, -0.4f, 0), new NVector3(-120, -0.4f, 25), new NVector3(-4, -0.4f, 25), new NVector3(-4, -0.4f, 0), NVector3.UnitY, 20, 4);
                b.Quad(0, new NVector3(20, -0.4f, 0), new NVector3(20, -0.4f, 25), new NVector3(134, -0.4f, 25), new NVector3(134, -0.4f, 0), NVector3.UnitY, 20, 4);
                b.Quad(1, new NVector3(-4, -0.41f, 0), new NVector3(-4, -0.41f, 25), new NVector3(20, -0.41f, 25), new NVector3(20, -0.41f, 0), NVector3.UnitY, 4, 4);
            }, M(grass, 0.75f), M(gravel, 0.6f));
            // 線路脇のケーブルトラフと、小さな標識です。近くの小物の数 (重ね描きと AO の描画回数) を実際の路線に近づけます。
            BenchModel trough = Add(device, "trough", b =>
            {
                b.Box(0, 0, new NVector3(-0.25f, -0.4f, 0), new NVector3(0.25f, -0.1f, 25), 1);
                b.Quad(1, new NVector3(-0.25f, -0.09f, 0), new NVector3(-0.25f, -0.09f, 25), new NVector3(0.25f, -0.09f, 25), new NVector3(0.25f, -0.09f, 0), NVector3.UnitY, 1, 10);
            }, M(concrete, 0.75f), M(wood, 0.6f));
            BenchModel sign = Add(device, "sign", b =>
            {
                b.Box(0, 0, new NVector3(-0.04f, -0.4f, -0.04f), new NVector3(0.04f, 1.6f, 0.04f), 1);
                b.Box(1, 1, new NVector3(-0.3f, 1.2f, -0.03f), new NVector3(0.3f, 1.6f, 0.03f), 1);
            }, M(null, 0.5f), M(concrete, 0.95f));
            BenchModel fenceModel = Add(device, "fence", b => b.TwoSided(0, new NVector3(0, 1.8f, 0), new NVector3(0, 1.8f, 25), new NVector3(0, -0.4f, 25), new NVector3(0, -0.4f, 0), -NVector3.UnitX, 12, 1), M(fence, 0.8f));
            BenchModel wall = Add(device, "wall", b => b.Box(0, 0, new NVector3(-0.15f, -0.4f, 0), new NVector3(0.15f, 1.2f, 25), 0.5f), M(concrete, 0.8f));
            BenchModel pole = Add(device, "pole", b =>
            {
                b.Box(0, 0, new NVector3(-0.18f, -0.4f, -0.18f), new NVector3(0.18f, 8.5f, 0.18f), 1);
                b.Box(1, 1, new NVector3(0, 7.7f, -0.1f), new NVector3(19, 7.9f, 0.1f), 1);
            }, M(concrete, 0.7f), M(null, 0.4f));
            BenchModel wire = Add(device, "wire", b => b.Box(0, 0, new NVector3(-0.015f, 5.5f, 0), new NVector3(0.015f, 5.53f, 25), 0), M(null, 0.3f));
            BenchModel road = Add(device, "road", b => b.Quad(0, new NVector3(-3, -0.35f, 0), new NVector3(-3, -0.35f, 25), new NVector3(3, -0.35f, 25), new NVector3(3, -0.35f, 0), NVector3.UnitY, 1, 4), M(asphalt, 0.8f));
            BenchModel platform = Add(device, "platform", b => b.Box(0, 0, new NVector3(-1.75f, -0.4f, 0), new NVector3(1.75f, 1.1f, 25), 0.5f), M(concrete, 0.85f));
            // 駅の屋根です。縁と柱は不透明、中ほどはガラス (2 回目に描く、影は落とさずガラス越しの光を弱める面) です。
            BenchModel canopy = Add(device, "canopy", b =>
            {
                b.Box(0, 0, new NVector3(-0.15f, 1.1f, 2), new NVector3(0.15f, 4.4f, 2.3f), 1);
                b.Box(0, 0, new NVector3(-0.15f, 1.1f, 14.5f), new NVector3(0.15f, 4.4f, 14.8f), 1);
                b.Box(0, 0, new NVector3(-3, 4.4f, 0), new NVector3(-1.2f, 4.6f, 25), 0.5f);
                b.Box(0, 0, new NVector3(1.2f, 4.4f, 0), new NVector3(3, 4.6f, 25), 0.5f);
                b.Quad(1, new NVector3(-1.2f, 4.55f, 0), new NVector3(-1.2f, 4.55f, 25), new NVector3(1.2f, 4.55f, 25), new NVector3(1.2f, 4.55f, 0), NVector3.UnitY, 1, 1);
                b.Quad(1, new NVector3(-1.2f, 4.55f, 0), new NVector3(-1.2f, 4.55f, 25), new NVector3(1.2f, 4.55f, 25), new NVector3(1.2f, 4.55f, 0), -NVector3.UnitY, 1, 1);
            }, M(concrete, 0.6f), new BenchMaterial { Diffuse = 0.7f, Tint = new NVector3(0.8f, 0.9f, 1f), Alpha = 0.35f });
            // 線路をまたぐ道路橋です。遠くから近づくと、橋の影が線路に落ちる (描画距離の先から影が現れる様子を見る) 目印です。
            BenchModel overpass = Add(device, "overpass", b =>
            {
                b.Box(0, 0, new NVector3(-45, 6.5f, -6), new NVector3(65, 7.6f, 6), 0.25f);
                b.Box(1, 1, new NVector3(-45, 7.6f, -6), new NVector3(65, 8.7f, -5.6f), 0.5f);
                b.Box(1, 1, new NVector3(-45, 7.6f, 5.6f), new NVector3(65, 8.7f, 6), 0.5f);
                b.Box(0, 0, new NVector3(-7.5f, -0.4f, -3), new NVector3(-5.5f, 6.5f, 3), 0.5f);
                b.Box(0, 0, new NVector3(21.5f, -0.4f, -3), new NVector3(23.5f, 6.5f, 3), 0.5f);
            }, M(concrete, 0.8f), M(concrete, 0.65f));
            BenchModel tree = Add(device, "tree", b =>
            {
                b.TwoSided(0, new NVector3(-2.5f, 7, 0), new NVector3(2.5f, 7, 0), new NVector3(2.5f, -0.4f, 0), new NVector3(-2.5f, -0.4f, 0), -NVector3.UnitZ, 1, 1);
                b.TwoSided(0, new NVector3(0, 7, -2.5f), new NVector3(0, 7, 2.5f), new NVector3(0, -0.4f, 2.5f), new NVector3(0, -0.4f, -2.5f), -NVector3.UnitX, 1, 1);
            }, M(leaves, 0.75f));
            var buildings = new BenchModel[14];
            for (int i = 0; i < buildings.Length; i++)
            {
                float w = 6 + (float)random.NextDouble() * 24, d = 6 + (float)random.NextDouble() * 18;
                float h = i < 3 ? 25 + (float)random.NextDouble() * 25 : 4 + (float)random.NextDouble() * 14;
                buildings[i] = Add(device, "building" + i, b =>
                {
                    b.Box(0, 1, new NVector3(-w / 2, -0.4f, -d / 2), new NVector3(w / 2, h, d / 2), 0.25f);
                    // 屋上の設備です (面の数を実際の建物に近づけます)。
                    b.Box(2, 2, new NVector3(-w / 6, h, -d / 6), new NVector3(w / 6, h + 2.5f, d / 6), 0.5f);
                }, M(facade, 0.85f), M(null, 0.55f), M(concrete, 0.7f));
            }
            TrainCar = Add(device, "train", b => b.Box(0, 1, new NVector3(-1.45f, 0.2f, 0), new NVector3(1.45f, 3.9f, 20), 0.5f), M(concrete, 0.9f), M(null, 0.5f));

            // トンネルです (--tunnel)。5 本の線路をまとめて覆う天井と両側の壁を、25 m ずつ置きます。
            // 太陽が低いときにも、トンネルの中は地下、外は地上と判定するかを見るための物です。乱数は使わないので、ほかの物の置き方は変わりません。
            BenchModel tunnel = tunnelEnd > tunnelStart
                ? Add(device, "tunnel", b =>
                {
                    b.Box(0, 0, new NVector3(-4.6f, 6.2f, 0), new NVector3(21.4f, 6.8f, 25), 0.25f);
                    b.Box(0, 0, new NVector3(-4.6f, -0.4f, 0), new NVector3(-4.0f, 6.2f, 25), 0.25f);
                    b.Box(0, 0, new NVector3(20.8f, -0.4f, 0), new NVector3(21.4f, 6.2f, 25), 0.25f);
                }, M(concrete, 0.6f))
                : null;

            // 線路は左から順に 0、4.2、8.4、12.6、16.8 m です。自列車は 0 m の線路を走ります。
            float[] tracks = { 0, 4.2f, 8.4f, 12.6f, 16.8f };
            const double rightEdge = 16.8;
            int blockCount = (int)(Track.Length / Track.BlockLength);
            Blocks = new List<Instance>[blockCount];
            for (int k = 0; k < blockCount; k++)
            {
                var list = new List<Instance>(48);
                Blocks[k] = list;
                double s0 = k * Track.BlockLength;
                var blockRandom = new Random(seed * 7919 + k);
                bool station = s0 >= 1000 && s0 < 1150 || s0 >= 2500 && s0 < 2650;
                foreach (float t in tracks)
                {
                    Put(list, rail, s0, t - 0.7535, 0, 0);
                    Put(list, rail, s0, t + 0.7535, 0, 0);
                    Put(list, ballast, s0, t, 0, 0);
                    Put(list, sleepers, s0, t, 0, 0);
                }
                Put(list, wire, s0, 0, 0, 0);
                Put(list, wire, s0, 4.2, 0, 0);
                Put(list, wire, s0, 8.4, 0, 0);
                Put(list, ground, s0, 0, 0, 0);
                Put(list, trough, s0, -3.2, 0, 0);
                Put(list, trough, s0, rightEdge + 3.2, 0, 0);
                Put(list, fenceModel, s0, -8, 0, 0);
                Put(list, fenceModel, s0, rightEdge + 4, 0, 0);
                Put(list, wall, s0, -9.5, 0, 0);
                Put(list, wall, s0, rightEdge + 5.5, 0, 0);
                Put(list, pole, s0 + (k % 2) * 12.5, -6.5, 0, 0);
                Put(list, sign, s0 + 7, -2.8, 0, 0);
                Put(list, road, s0, -26, 0, 0);
                Put(list, road, s0, rightEdge + 26, 0, 0);
                if (k == (int)(OverpassAt / Track.BlockLength) || k == (int)(OverpassAt2 / Track.BlockLength))
                    Put(list, overpass, k == (int)(OverpassAt / Track.BlockLength) ? OverpassAt : OverpassAt2, 0, 0, 0);
                if (tunnel != null && s0 >= tunnelStart && s0 < tunnelEnd) Put(list, tunnel, s0, 0, 0, 0);
                if (station)
                {
                    Put(list, platform, s0, -3.6, 0, 0);
                    Put(list, canopy, s0, -3.6, 0, 0);
                }
                // 建物は線路の近く (15〜60 m) に多く、遠く (60〜220 m) に少なく置きます。
                int near = Poisson(blockRandom, 2.2 * density), far = Poisson(blockRandom, 1.6 * density);
                for (int b = 0; b < near + far; b++)
                {
                    bool right = blockRandom.NextDouble() < 0.5;
                    double lateral = b < near ? 15 + blockRandom.NextDouble() * 45 : 60 + blockRandom.NextDouble() * 160;
                    if (right) lateral += rightEdge;
                    BenchModel model = buildings[blockRandom.Next(b < near ? 3 : 0, buildings.Length)];
                    double along = blockRandom.NextDouble() * Track.BlockLength;
                    double yaw = (blockRandom.NextDouble() - 0.5) * 0.35;
                    Put(list, model, s0 + along, right ? lateral : -lateral, yaw, 0);
                }
                int trees = Poisson(blockRandom, 2.0 * density);
                for (int b = 0; b < trees; b++)
                {
                    bool right = blockRandom.NextDouble() < 0.5;
                    double lateral = 11 + blockRandom.NextDouble() * 70;
                    Put(list, tree, s0 + blockRandom.NextDouble() * Track.BlockLength, right ? lateral + rightEdge : -lateral, blockRandom.NextDouble() * 3, 0);
                }
                StaticInstances += list.Count;
            }

            ModelInfo.ClearTextureCache();
            foreach (BenchModel model in Models) model.Info = CreateInfo(model);
        }

        private static BenchMaterial M(Texture texture, float diffuse) => new BenchMaterial { Texture = texture, Diffuse = diffuse };

        private static int Poisson(Random random, double mean)
        {
            double limit = Math.Exp(-mean), p = 1;
            int k = 0;
            do { k++; p *= random.NextDouble(); } while (p > limit);
            return k - 1;
        }

        /// <summary>線路の距離 s に沿った、横 lateral [m]・高さ height [m] の位置へ置きます。模型の前は線路の前を向きます。</summary>
        private static void Put(List<Instance> list, BenchModel model, double s, double lateral, double yaw, double height)
        {
            DMatrix local = DMatrix.RotationY(yaw) * DMatrix.Translation(lateral, height, 0);
            list.Add(new Instance { Model = model, ModelToWorld = local * Track.Pose(s) });
        }

        private BenchModel Add(Device device, string name, Action<MeshBuilder> build, params BenchMaterial[] materials)
        {
            var builder = new MeshBuilder(materials.Length);
            build(builder);
            Mesh mesh = builder.Build(device, out NVector3 min, out NVector3 max);
            Owned.Add(mesh);
            var model = new BenchModel { Name = name, Mesh = mesh, Materials = materials };
            foreach (BenchMaterial m in materials) if (m.Late) model.HasLate = true;
            Models.Add(model);
            BoundsMin[model] = min;
            BoundsMax[model] = max;
            return model;
        }

        private readonly Dictionary<BenchModel, NVector3> BoundsMin = new Dictionary<BenchModel, NVector3>();
        private readonly Dictionary<BenchModel, NVector3> BoundsMax = new Dictionary<BenchModel, NVector3>();

        /// <summary>
        /// 自分で作った Mesh から ModelInfo を作ります。抜きと形の判定は本体の物 (ModelInfo の private なメソッド) を使うので、
        /// 柵や木の抜き (ステンシル) を本体と同じように分けます。private な物には BenchAccess を通して触ります。
        /// </summary>
        private ModelInfo CreateInfo(BenchModel model)
        {
            var subsets = new List<SubsetInfo>();
            for (int i = 0; i < model.Materials.Length; i++)
            {
                BenchMaterial m = model.Materials[i];
                var color = m.Tint * m.Diffuse;
                var subset = new SubsetInfo
                {
                    Index = i,
                    Texture = m.Texture,
                    Diffuse = color,
                    Ambient = color,
                    Emissive = NVector3.Zero,
                    Alpha = m.Alpha,
                    IsTranslucent = m.Alpha < 0.99f,
                    IsLate = m.Late,
                };
                if (m.Texture != null)
                {
                    subset.IsCutout = BenchAccess.HasTransparentTexels(m.Texture);
                    subset.Shape = BenchAccess.MeasureTexture(m.Texture);
                }
                subsets.Add(subset);
            }
            NVector3 min = BoundsMin[model], max = BoundsMax[model];
            NVector3 center = (min + max) * 0.5f;
            var bounds = new BoundingSphere(center, NVector3.Distance(center, max));
            ModelInfo info = BenchAccess.CreateModelInfo(model.Mesh, subsets.ToArray(), bounds, min, max, true, true, model.HasLate);
            info.Name = model.Name;
            info.UpdateLightSourceFlag();
            return info;
        }

        // ---- 手続きで作るテクスチャ ----

        private Texture Create(Device device, int size, Func<int, int, int> pixel)
        {
            var texture = new Texture(device, size, size, 1, Usage.None, Format.A8R8G8B8, Pool.Managed);
            DataRectangle bits = texture.LockRectangle(0, LockFlags.None);
            var row = new int[size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++) row[x] = pixel(x, y);
                bits.Data.Position = (long)y * bits.Pitch;
                bits.Data.WriteRange(row);
            }
            texture.UnlockRectangle(0);
            Owned.Add(texture);
            return texture;
        }

        private static int Rgb(int a, int r, int g, int b)
            => (Clamp(a) << 24) | (Clamp(r) << 16) | (Clamp(g) << 8) | Clamp(b);

        private static int Clamp(int v) => v < 0 ? 0 : v > 255 ? 255 : v;

        private Texture Noise(Device device, Random random, int color, int amount, bool alpha)
        {
            var offsets = new int[64 * 64];
            for (int i = 0; i < offsets.Length; i++) offsets[i] = random.Next(-amount, amount + 1);
            return Create(device, 64, (x, y) =>
            {
                int o = offsets[y * 64 + x];
                return Rgb(255, ((color >> 16) & 0xFF) + o, ((color >> 8) & 0xFF) + o, (color & 0xFF) + o);
            });
        }

        private Texture Facade(Device device, Random random)
        {
            var lit = new bool[16];
            for (int i = 0; i < lit.Length; i++) lit[i] = random.NextDouble() < 0.3;
            return Create(device, 64, (x, y) =>
            {
                bool window = x % 16 >= 4 && x % 16 < 13 && y % 16 >= 5 && y % 16 < 13;
                if (!window) return Rgb(255, 196, 190, 178);
                return lit[(x / 16) + (y / 16) * 4] ? Rgb(255, 120, 140, 160) : Rgb(255, 70, 85, 100);
            });
        }

        /// <summary>穴の開いた柵の絵です。アルファは 0 か 255 だけなので「抜き」(ステンシル) として扱われます。</summary>
        private Texture Lattice(Device device)
            => Create(device, 64, (x, y) => (x % 16 < 3 || y % 32 < 3 || y > 58) ? Rgb(255, 170, 170, 165) : Rgb(0, 170, 170, 165));

        private Texture Leaves(Device device, Random random)
        {
            var holes = new bool[64 * 64];
            for (int i = 0; i < holes.Length; i++) holes[i] = random.NextDouble() < 0.25;
            return Create(device, 64, (x, y) =>
            {
                double dx = (x - 32) / 30.0, dy = (y - 26) / 26.0;
                bool trunk = y > 44 && Math.Abs(x - 32) < 3;
                bool inside = dx * dx + dy * dy < 1 && !holes[y * 64 + x];
                if (trunk) return Rgb(255, 90, 70, 50);
                return inside ? Rgb(255, 60, 100 + (x * 7 + y * 3) % 40, 45) : Rgb(0, 60, 100, 45);
            });
        }

        public void Dispose()
        {
            foreach (BenchModel model in Models) model.Info?.ReleaseDirect(true);
            for (int i = Owned.Count - 1; i >= 0; i--) Owned[i].Dispose();
            Owned.Clear();
        }
    }
}
