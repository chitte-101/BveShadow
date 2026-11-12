using System;
using System.Collections.Generic;

using BveShadow.Core;

using NVector3 = System.Numerics.Vector3;

namespace BveShadow.Rendering
{
    // 取っておいた影マップ (動かない物の影) の描き直しを、フレームどうしで散らす所です。
    // 範囲をカメラの進む向きへずらして長く使い、遠いカスケードは余白が尽きる少し前の空いたフレームで先に描き直し、
    // 遅れて読み込まれたテクスチャや ChangeAlpha の変化では、その物が範囲にかかるカスケードだけを近い順に描き直します
    // (1 つの物が何枚ものカスケードにかかるときは、その組をいっしょに描き直します)。
    internal sealed partial class ShadowRenderer
    {
        // ---- 描き直しを散らす ----
        // 取っておいた影マップは、カメラが範囲の余白を使い切ると描き直します。余白を使い切るフレームがカスケードどうしで重なると、
        // そのフレームだけ重くなります。描き直すときは範囲をカメラの進む向きへずらして長く使えるようにし (FitLead)、
        // 遠いカスケードは余白が尽きる少し前の、ほかに描き直す物の無いフレームで先に描き直します。

        /// <summary>カスケードごとの、前のフレームの距離帯の球の中心 (地面に固定した座標系) と、それから求めた 1 フレームに動く量です。</summary>
        private readonly NVector3[] SliceCenterStable = new NVector3[MaxCascades];
        private readonly NVector3[] SliceVelocity = new NVector3[MaxCascades];

        /// <summary>SliceCenterStable に前のフレームの値が入っているかどうかです。座標系を作り直したときなどに偽にし、動く量を 0 から求め直します。</summary>
        private readonly bool[] SliceTracked = new bool[MaxCascades];

        /// <summary>
        /// 距離帯の球が 1 フレームにこれより大きく動いたら、ジャンプなどで跳んだものとして、動く量を 0 に戻します [m]。
        /// 時速 300 km、30 fps でも 1 フレームに 2.8 m です。
        /// </summary>
        private const float MaxSliceStep = 10f;

        /// <summary>
        /// 描き直すときに範囲をずらす長さを決める、先読みのフレーム数です。ずらす長さは「1 フレームに動く量 × これ」と、範囲の余りの 8 割の小さいほうです。
        /// 走っている間はほぼいつも余りの 8 割になり、ゆっくり動くときは短くなって、止まれば 0 (いままでと同じ範囲) です。
        /// </summary>
        private const float FitLeadFrames = 120f;

        /// <summary>遠いカスケードを、余白が尽きるこのフレーム数前から、ほかに描き直す物の無いフレームで先に描き直します。</summary>
        private const int ProactiveFrames = 8;

        /// <summary>カスケードごとの、このフレームの距離帯の球です (先に描き直すカスケードを選ぶときに使います)。</summary>
        private readonly BoundingSphere[] FrameSlices = new BoundingSphere[MaxCascades];

        /// <summary>カスケードごとの、このフレームで先に描き直してよい (ProactiveFrames 以内に余白が尽きる) かどうかと、そのときのいまの余り [m] です。</summary>
        private readonly bool[] ProactiveCandidate = new bool[MaxCascades];
        private readonly float[] ProactiveSlack = new float[MaxCascades];

        /// <summary>
        /// カスケードごとの、取っておいた影マップに古い形 (遅れて読み込まれたテクスチャの物や、ChangeAlpha で影を落とすかどうかが変わった物) が
        /// 残っていて、描き直しを待っているかどうかです。いちばん手前はすぐに、ほかは近い順に 1 フレームに 1 枚ずつ描き直します。
        /// 同じ物が範囲にかかるカスケード (StaleLinks) は、いっしょに描き直します。
        /// </summary>
        private readonly bool[] StaticStale = new bool[MaxCascades];

        /// <summary>
        /// カスケードごとの、古い形の残る同じ物が範囲にかかる、ほかのカスケードの bit です (StaleCascades.Link で足します)。
        /// 片方だけ描き直すと、その物の影がカスケードの境で数フレーム新しい形と古い形に分かれるので、つながったカスケードは同じフレームで描き直します。
        /// </summary>
        private readonly int[] StaleLinks = new int[MaxCascades];

        /// <summary>取っておいた影マップの範囲を、このフレームのカメラから見た判定です (MarkStaleCascades で使います)。</summary>
        private readonly CascadeCull[] StaleCulls = new CascadeCull[MaxCascades];

        /// <summary>前のフレームまでに見た、ChangeAlpha が境をまたいだ回数 (MaterialOverrides.AlphaCrossings) です。</summary>
        private int SeenAlphaCrossings;

        /// <summary>
        /// ChangeAlpha で、影を落とすかどうかの境をまたいだ材質があったときに呼びます。
        /// 取っておいた影マップは、その材質の面を持つ物が範囲にかかるカスケードだけを、近い順に描き直します
        /// (<see cref="MarkStaleCascades"/> が MaterialOverrides.AlphaCrossings の変化で見つけます)。
        /// 間引くための影マップ (取り置きを使わないとき) は、いままでどおりすべて描き直します。
        /// </summary>
        public void InvalidateForAlphaChange()
        {
            Array.Clear(CachedFitValid, 0, CachedFitValid.Length);
        }

        /// <summary>
        /// 取っておいた影マップを描き直す範囲を決めます。カメラが動いても長く使えるよう、いま要る範囲より広く描き、
        /// 範囲の中心を、距離帯がこれから動く向きへ、その向きに測った余りの 8 割までずらします (止まっていればずらしません)。
        /// 半幅とテクセルの格子はずらしても変わらないので、同じ物は同じテクセルに描かれ、影の見え方は変わりません。
        /// </summary>
        private void RebuildStaticCascade(int i, BoundingSphere slice, in SceneState scene, int state)
        {
            float fitRadius = slice.Radius * StaticMargin(i);
            var fitSphere = new BoundingSphere(slice.Center, fitRadius);
            NVector3 lead = ShadowMath.FitLead(SliceVelocity[i], scene.LightRotation, slice.Radius, fitRadius, FitLeadFrames);
            Fits[i] = ShadowMath.FitCascade(fitSphere, lead, scene.StableFromCamera, scene.LightRotation, Resolution, Settings.CasterBackDistance, FilterTexels, SeenOrigin);
            StaticFits[i] = Fits[i];
            StaticSliceRadius[i] = slice.Radius;
            // 年齢による描き直しが全カスケードで同じフレームにそろわないよう、最初はずらしておきます。
            StaticAge[i] = state == 4 ? -i * StaticMaxAge / MaxCascades : 0;
            StaticValid[i] = true;
            StaticStale[i] = false;
            StaleLinks[i] = 0;
            StaticTravel[i] = scene.TravelStable;
            StaticNorth[i] = scene.DriftNorth;
        }

        /// <summary>
        /// 距離帯の球の中心を地面に固定した座標系で求め、前のフレームからの動きで、1 フレームに動く量 (SliceVelocity) を更新します。
        /// 動く量は、前の値と半々にならして、フレームごとのばらつきを抑えます。跳んだとき (MaxSliceStep より大きい動き) は 0 に戻します。
        /// </summary>
        private NVector3 TrackSlice(int i, BoundingSphere slice, in SceneState scene)
        {
            NVector3 center = NVector3.Transform(slice.Center, scene.StableFromCamera);
            if (SliceTracked[i])
            {
                NVector3 step = center - SliceCenterStable[i];
                SliceVelocity[i] = step.LengthSquared() > MaxSliceStep * MaxSliceStep || !IsFiniteVector(step)
                    ? NVector3.Zero
                    : (SliceVelocity[i] + step) * 0.5f;
            }
            else
            {
                SliceVelocity[i] = NVector3.Zero;
            }
            SliceCenterStable[i] = center;
            SliceTracked[i] = true;
            return center;
        }

        // ---- 原点の移し替え ----

        /// <summary>地面に固定した座標系の原点を移した分の合計のうち、描き手が反映した物です (FrameRecorder.AnchorOrigin)。テクセルの格子をそろえるのにも使います。</summary>
        private StableOrigin SeenOrigin;

        private static bool SameOrigin(StableOrigin a, StableOrigin b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;

        /// <summary>
        /// 地面に固定した座標系の原点を shift だけ移した (移す前の座標 = 移したあとの座標 + shift) ので、地面に固定した座標系で覚えている位置合わせと位置を、
        /// 移したあとの座標系の物に直します。取っておいた影マップ、遠景の影マップ、上から見た地図は、描いたままの中身で同じ地点を指します。
        /// 向き (光の向きや進む向き) は変わらないので、そのままです。
        /// </summary>
        private void CarryReorigin(NVector3 shift)
        {
            for (int i = 0; i < MaxCascades; i++)
            {
                Fits[i] = Fits[i].Reorigin(shift);
                CachedFits[i] = CachedFits[i].Reorigin(shift);
                StaticFits[i] = StaticFits[i].Reorigin(shift);
                SliceCenterStable[i] -= shift;
            }
            FarFit = FarFit.Reorigin(shift);
            FarFitNow = FarFitNow.Reorigin(shift);
            FarBuildFit = FarBuildFit.Reorigin(shift);
            FarCenterStable -= shift;
            CoverFit = CoverFit.Reorigin(shift);
            CoverCenter -= shift;
            ReoriginCount++;
        }

        /// <summary>
        /// 原点を移すのは数 km に 1 回なので、そのとき初めて CarryReorigin をコンパイル (JIT) すると、そのフレームだけ 1 ms ほど重くなります。
        /// レンダラーを作るときに先にコンパイルしておきます。
        /// </summary>
        private static void PrepareReorigin()
        {
            try
            {
                System.Reflection.MethodInfo carry = typeof(ShadowRenderer).GetMethod(nameof(CarryReorigin), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (carry != null) System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(carry.MethodHandle);
                System.Reflection.MethodInfo fit = typeof(CascadeFit).GetMethod(nameof(CascadeFit.Reorigin));
                if (fit != null) System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(fit.MethodHandle);
            }
            catch (Exception)
            {
                // 先にコンパイルできなくても、使うときにコンパイルされるだけです。
            }
        }

        /// <summary>原点を移した回数です (調査用)。</summary>
        public int ReoriginCount { get; private set; }

        private static bool IsFiniteVector(NVector3 v)
            => !float.IsNaN(v.X) && !float.IsInfinity(v.X) && !float.IsNaN(v.Y) && !float.IsInfinity(v.Y) && !float.IsNaN(v.Z) && !float.IsInfinity(v.Z);

        /// <summary>
        /// このフレームでどのカスケードも描き直さないなら、ProactiveFrames 以内に余白が尽きる遠いカスケードを 1 枚だけ先に描き直します。
        /// 余白が尽きるフレームが、いちばん手前の描き直しや、ほかの遠いカスケードと重なって、1 フレームだけ重くなるのを避けます。
        /// 余りのいちばん少ない物を選びます。
        /// </summary>
        private void RebuildAhead(in SceneState scene)
        {
            int pick = -1;
            for (int i = 0; i < CascadeCount; i++)
            {
                if (RefreshCascade[i]) return;
                if (ProactiveCandidate[i] && (pick < 0 || ProactiveSlack[i] < ProactiveSlack[pick])) pick = i;
            }
            if (pick < 0) return;
            RebuildStaticCascade(pick, FrameSlices[pick], scene, 5);
            CascadeRefreshState[pick] = 5;
            RefreshCascade[pick] = true;
        }

        /// <summary>
        /// 前のフレームのあとで遅れて読み込まれたテクスチャを持つモデル (ModelInfo.ResolvedStamp が SeenTexturesResolved より新しい物) や、
        /// ChangeAlpha で影を落とすかどうかの境をまたいだ面を持つモデルの記録を探し、その包み球が、取っておいた影マップの範囲にかかるカスケードに
        /// 印 (StaticStale) を付けます。影マップに描く物の選び方 (PassesCasterBounds) と同じ包み球と判定を使います (高さの上限などは見ないので、多めに印を付けます)。
        /// 1 つの物が 2 枚以上のカスケードにかかるときは、その組を StaleLinks に覚え、あとでいっしょに描き直します。
        /// テクスチャもアルファも変わっていないフレームでは、何もしません。
        /// テクスチャは BVE がそのモデルを描くときに読み直す (ModelInfo.RefreshTextures) ので、変わったモデルはこのフレームの記録にあります。
        /// </summary>
        private void MarkStaleCascades(IReadOnlyList<DrawRecord> draws, in SceneState scene, bool textures, bool alphas)
        {
            if (!textures && !alphas) return;

            int texturesSince = SeenTexturesResolved;
            int alphaSince = SeenAlphaCrossings;
            // すでに古い印の付いたカスケードも判定します。新しく印を付けるカスケードとのつながりを覚えるためです。
            int candidates = 0;
            for (int c = 0; c < CascadeCount; c++)
            {
                if (!StaticValid[c]) continue;
                StaleCulls[c] = new CascadeCull(StaticFits[c].Rebase(scene.StableFromCamera));
                candidates++;
            }
            if (candidates == 0) return;

            DrawRecord[] records = FrameRecords;
            int count = draws.Count;
            for (int i = 0; i < count; i++)
            {
                if ((RecordBits[i] & (RecordTransparent | RecordSignalGlare | RecordDynamic)) != 0) continue;
                ModelInfo model = records[i].Model;
                bool changed = textures && model.ResolvedStamp > texturesSince || alphas && model.AlphaCrossedSince(alphaSince);
                if (!changed) continue;

                BoundingSphere bounds = DrawBounds[i];
                int mask = 0;
                for (int c = 0; c < CascadeCount; c++)
                {
                    if (!StaticValid[c]) continue;
                    if (!StaleCulls[c].Intersects(in bounds)) continue;
                    StaticStale[c] = true;
                    mask |= 1 << c;
                }
                if ((mask & (mask - 1)) != 0) StaleCascades.Link(StaleLinks, mask);
            }
        }

        /// <summary>
        /// 古い形が残っているカスケード (StaticStale) を描き直す番にします。いちばん手前 (描く物が少ない) はすぐに、
        /// ほかは近い順に 1 フレームに 1 枚までにし、遅れて読み込まれたテクスチャで全部のカスケードを 1 フレームで描き直さないようにします。
        /// ただし、同じ物がかかるカスケード (StaleLinks) は同じフレームでいっしょに描き直し、その物の影がカスケードの境で
        /// 新しい形と古い形に分かれて見えないようにします (StaleCascades.Pick)。
        /// </summary>
        private void ApplyStaleCascades()
        {
            int stale = 0;
            for (int c = 0; c < CascadeCount; c++)
            {
                if (StaticStale[c]) stale |= 1 << c;
            }
            if (stale == 0) return;

            int pick = StaleCascades.Pick(stale, StaleLinks, CascadeCount);
            for (int c = 0; c < CascadeCount; c++)
            {
                StaleLinks[c] &= ~pick;
                if ((pick & (1 << c)) == 0) continue;
                StaticStale[c] = false;
                StaticValid[c] = false;
                StaleLinks[c] = 0;
            }
        }
    }
}
