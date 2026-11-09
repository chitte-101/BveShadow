using System;
using System.Numerics;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// 点いている前照灯の灯を、描く 2 灯にまとめた結果です (車両の仕様 10.1)。位置はどれも車両の座標 (前の端) で、カメラの座標へは VehicleSpace で直します。
    /// </summary>
    public struct BeamPack
    {
        /// <summary>点いている前照灯の灯の数 (まとめる前。明るさ 0 の灯は数えません) です。</summary>
        public int LampCount;

        /// <summary>描く灯の数 (0 = 消灯、1、2) です。</summary>
        public int Count;

        /// <summary>1 灯目と 2 灯目の位置です。2 灯目が無ければ 1 灯目と同じです。</summary>
        public Vector3 First;
        public Vector3 Second;

        /// <summary>2 灯目の重み (w₂ / (w₁ + w₂)、0〜1) です。左右対称の 2 灯は 0.5、1 灯なら 0 です。シェーダーの g_HeadPos2.w に送ります。</summary>
        public float SecondWeight;

        /// <summary>点いている灯の重み付きの重心です。円すいの頂点 (物が照らされるかの判定) と、AimAt の高さ (Center.Y) に使います。</summary>
        public Vector3 Center;

        /// <summary>Shadow = yes の灯があるかどうかと、その重み付きの重心です。前照灯の影マップは、ここから 1 枚描きます。</summary>
        public bool HasShadow;
        public Vector3 ShadowCenter;

        /// <summary>色を書いた灯が混じっているかどうかです。偽なら、色はいつも ini (HeadlightColor) の色です。</summary>
        public bool ColorWritten;

        /// <summary>色を書いた灯の、重み × 明るさ (#AARRGGBB の AA) × 色 の和です。</summary>
        public Vector3 WrittenColor;

        /// <summary>色を書いていない灯の重みの和と、点いている灯すべての重みの和です。</summary>
        public float UnwrittenWeight;
        public float TotalWeight;

        /// <summary>
        /// 前照灯の色です。色を書いていない灯は fallback (ini の HeadlightColor の色。auto ならハロゲン) とし、灯の重みで平均します。
        /// 色を書いた灯が無ければ、fallback をそのまま返します (今と同じ値)。
        /// </summary>
        public Vector3 ColorFor(Vector3 fallback)
        {
            if (!ColorWritten || TotalWeight <= 0) return fallback;
            return (WrittenColor + fallback * UnwrittenWeight) / TotalWeight;
        }
    }

    /// <summary>
    /// 前照灯の群を 2 灯にまとめます (車両の仕様 10.1)。灯は車両に付いていて動かないので、点いている灯の組み合わせ (ビット列) ごとに結果を覚え、
    /// 初めて出てきた組み合わせのときだけ計算します。前照灯は 8 灯までなので、覚える組み合わせは 256 通りまでです。作ったあとは確保しません。
    /// <list type="bullet">
    /// <item>0 灯は消灯、1 灯はその 1 灯 (2 灯目の重み 0)、2 灯はそのまま (2 灯目の重み = w₂/(w₁+w₂))。</item>
    /// <item>3 灯以上は、x と y のうち重み付きの散らばりの大きい軸で、重み付きの平均より小さい側と大きい側に分け、それぞれの重心を 2 灯にします。重みは足し合わせます。</item>
    /// <item>重みは灯の Intensity です。全体の明るさは灯の数によらず、HighBeam・LowBeam の Intensity と ini で決まります。</item>
    /// </list>
    /// 計算は double で行います。同じ高さ・同じ前後の灯をまとめても、その値が float のまま変わらないようにするためです
    /// (ini から作った左右 2 灯の重心が、今の前照灯の真ん中の位置とビットまで同じになります)。
    /// </summary>
    public sealed class BeamPacker
    {
        private readonly int count;
        private readonly int[] lampIndices;
        private readonly Vector3[] positions;
        private readonly double[] weights;
        private readonly bool[] shadows;
        private readonly bool[] written;
        private readonly Vector3[] colors;
        private readonly BeamPack[] cache;
        private readonly bool[] computed;

        /// <summary>計画の灯 lamps (VehicleLightPlan.Lamps) のうち、前照灯をまとめます。前照灯が 8 灯を超えていれば、頭の 8 灯だけを使います。</summary>
        public BeamPacker(LampPlan[] lamps)
        {
            lamps = lamps ?? new LampPlan[0];
            int n = 0;
            foreach (LampPlan lamp in lamps)
                if (lamp != null && lamp.Type == LampType.Headlight) n++;
            count = Math.Min(n, VehicleLightPlan.MaxHeadlights);
            lampIndices = new int[count];
            positions = new Vector3[count];
            weights = new double[count];
            shadows = new bool[count];
            written = new bool[count];
            colors = new Vector3[count];
            int k = 0;
            for (int i = 0; i < lamps.Length && k < count; i++)
            {
                LampPlan lamp = lamps[i];
                if (lamp is null || lamp.Type != LampType.Headlight) continue;
                lampIndices[k] = i;
                positions[k] = lamp.Position;
                weights[k] = Math.Max(0f, lamp.Intensity);
                shadows[k] = lamp.Shadow;
                written[k] = lamp.ColorWritten;
                colors[k] = lamp.Color * lamp.ColorGain;
                k++;
            }
            cache = new BeamPack[1 << count];
            computed = new bool[1 << count];
        }

        /// <summary>まとめる前照灯の灯の数です。</summary>
        public int HeadlightCount => count;

        /// <summary>i 番目の前照灯の、計画の Lamps の番号です。</summary>
        public int LampIndex(int i) => i >= 0 && i < count ? lampIndices[i] : -1;

        /// <summary>
        /// 点いている灯をまとめます。litMask は計画の Lamps の番号のビット列 (VehicleLightState.LitMask) で、前照灯でない灯のビットは見ません。確保しません。
        /// </summary>
        public BeamPack Pack(int litMask)
        {
            int local = 0;
            for (int i = 0; i < count; i++)
            {
                int index = lampIndices[i];
                if (index < 31 && (litMask & (1 << index)) != 0) local |= 1 << i;
            }
            if (!computed[local])
            {
                cache[local] = Compute(local);
                computed[local] = true;
            }
            return cache[local];
        }

        private BeamPack Compute(int local)
        {
            var pack = new BeamPack();
            double total = 0, sx = 0, sy = 0, sz = 0;
            double shadowTotal = 0, shx = 0, shy = 0, shz = 0;
            double unwritten = 0, cr = 0, cg = 0, cb = 0;
            int lit = 0, first = -1, second = -1;
            for (int i = 0; i < count; i++)
            {
                if ((local & (1 << i)) == 0) continue;
                double w = weights[i];
                if (w <= 0) continue;
                Vector3 p = positions[i];
                lit++;
                if (first < 0) first = i;
                else if (second < 0) second = i;
                total += w;
                sx += w * p.X;
                sy += w * p.Y;
                sz += w * p.Z;
                if (shadows[i])
                {
                    shadowTotal += w;
                    shx += w * p.X;
                    shy += w * p.Y;
                    shz += w * p.Z;
                }
                if (written[i])
                {
                    pack.ColorWritten = true;
                    cr += w * colors[i].X;
                    cg += w * colors[i].Y;
                    cb += w * colors[i].Z;
                }
                else
                {
                    unwritten += w;
                }
            }

            pack.LampCount = lit;
            if (lit == 0) return pack;

            pack.TotalWeight = (float)total;
            pack.UnwrittenWeight = (float)unwritten;
            pack.WrittenColor = new Vector3((float)cr, (float)cg, (float)cb);
            pack.Center = new Vector3((float)(sx / total), (float)(sy / total), (float)(sz / total));
            if (shadowTotal > 0)
            {
                pack.HasShadow = true;
                pack.ShadowCenter = new Vector3((float)(shx / shadowTotal), (float)(shy / shadowTotal), (float)(shz / shadowTotal));
            }

            if (lit == 1)
            {
                pack.Count = 1;
                pack.First = positions[first];
                pack.Second = positions[first];
                pack.SecondWeight = 0;
                return pack;
            }
            if (lit == 2)
            {
                pack.Count = 2;
                pack.First = positions[first];
                pack.Second = positions[second];
                pack.SecondWeight = (float)(weights[second] / (weights[first] + weights[second]));
                return pack;
            }

            // 3 灯以上: 散らばりの大きい軸 (x か y) で、重み付きの平均の左右 (上下) に分けます。
            double mx = sx / total, my = sy / total;
            double vx = 0, vy = 0;
            for (int i = 0; i < count; i++)
            {
                if ((local & (1 << i)) == 0 || weights[i] <= 0) continue;
                double dx = positions[i].X - mx, dy = positions[i].Y - my;
                vx += weights[i] * dx * dx;
                vy += weights[i] * dy * dy;
            }
            bool alongY = vy > vx;
            double mean = alongY ? my : mx;

            double wa = 0, ax = 0, ay = 0, az = 0;
            double wb = 0, bx = 0, by = 0, bz = 0;
            for (int i = 0; i < count; i++)
            {
                if ((local & (1 << i)) == 0) continue;
                double w = weights[i];
                if (w <= 0) continue;
                Vector3 p = positions[i];
                double c = alongY ? p.Y : p.X;
                if (c < mean)
                {
                    wa += w;
                    ax += w * p.X;
                    ay += w * p.Y;
                    az += w * p.Z;
                }
                else
                {
                    wb += w;
                    bx += w * p.X;
                    by += w * p.Y;
                    bz += w * p.Z;
                }
            }
            if (wa <= 0 || wb <= 0)
            {
                // どの灯も同じ x と y にある (前後にだけ並ぶ) ときは、重心の 1 灯にします。
                pack.Count = 1;
                pack.First = pack.Center;
                pack.Second = pack.Center;
                pack.SecondWeight = 0;
                return pack;
            }
            pack.Count = 2;
            pack.First = new Vector3((float)(ax / wa), (float)(ay / wa), (float)(az / wa));
            pack.Second = new Vector3((float)(bx / wb), (float)(by / wb), (float)(bz / wb));
            pack.SecondWeight = (float)(wb / (wa + wb));
            return pack;
        }
    }
}
