using System;
using System.Diagnostics;

using SlimDX.Direct3D9;

namespace BveShadow.Rendering
{
    /// <summary>描画の工程です。所要時間を工程ごとに測るための区切りです。</summary>
    internal enum PerfPhase
    {
        /// <summary>影マップ (カスケード) を描く工程です。</summary>
        Casters,

        /// <summary>ガラス越しの光を影マップと同じ配置に描く工程です。</summary>
        Glass,

        /// <summary>自列車から太陽が見えているかを調べる工程です。</summary>
        Probe,

        /// <summary>画面のモデルを描き直して、影の比率を重ねる工程です。</summary>
        Mask,

        /// <summary>アンビエントオクルージョン (奥行きの画像、AO、ならし) です。</summary>
        Ao,

        /// <summary>合成、逆光のまぶしさ、ブルーム、色調です。</summary>
        Post,

        Count,
    }

    /// <summary>
    /// 1 フレームの工程ごとの所要時間を測ります。CPU は Stopwatch、GPU は D3D9 のタイムスタンプのクエリです。
    /// GPU の結果は数フレーム遅れて届くので、待たずに、届いたものだけを使います。
    /// タイムスタンプのクエリを使えない GPU やドライバーでは、CPU だけを測ります。
    /// </summary>
    internal sealed class PerfTimer : IDisposable
    {
        public const int PhaseCount = (int)PerfPhase.Count;

        /// <summary>GPU の結果を待つフレーム数です。これだけ前のフレームのクエリを読みます。</summary>
        private const int Ring = 4;

        private sealed class GpuFrame
        {
            public Query Disjoint;
            public Query Frequency;
            public readonly Query[] Stamps = new Query[PhaseCount + 1];

            /// <summary>BVE が 3D を描き始めた時刻です。</summary>
            public Query BveStart;
            public bool BveStartIssued;
            public bool Pending;

            /// <summary>このフレームで TimestampDisjoint を発行したかどうかです。</summary>
            public bool UsesDisjoint;

            /// <summary>調査データを保存したフレームのように、時間を集計に使わないフレームです。</summary>
            public bool Discard;
        }

        /// <summary>このフレームの工程ごとの CPU 時間 [tick] です。</summary>
        public readonly long[] CpuTicks = new long[PhaseCount];

        /// <summary>直近に届いた、あるフレームの工程ごとの GPU 時間 [ms] です。GpuFresh が真のときだけ新しい値です。</summary>
        public readonly double[] GpuMs = new double[PhaseCount];

        /// <summary>直近に届いた、BVE が 3D を描くのに GPU がかかった時間 [ms] です。測れていなければ NaN です。</summary>
        public double GpuBveMs { get; private set; } = double.NaN;

        /// <summary>このフレームで、GPU の新しい結果が届いたかどうかです。</summary>
        public bool GpuFresh { get; private set; }

        /// <summary>GPU の時間を測るかどうかです。</summary>
        public bool GpuEnabled { get; set; } = true;

        /// <summary>GPU の時間を測れなかった理由です。測れているときは null です。</summary>
        public string GpuError { get; private set; }

        private GpuFrame[] Frames;
        private GpuFrame Current;
        private int Next;
        private int Stamped;
        private bool GpuUnavailable;
        private long LapStart;

        /// <summary>
        /// TimestampDisjoint の値を読めない環境です (RTX 3060 の D3D9 では、状態は届くのに値の読み出しが D3DERR_INVALIDCALL になりました)。
        /// その場合は、測っている間にクロックが変わったかどうかを確かめずに使います。変わるのはまれで、外れたフレームは平均に埋もれます。
        /// </summary>
        private bool DisjointUnreadable;

        /// <summary>GPU の計測で、使わずに済ませたものがあればその説明です。</summary>
        public string GpuNote { get; private set; }

        /// <summary>
        /// BVE が 3D を描き始めたところで呼びます。BveShadow の描き始めまでを、BVE 自身の GPU の時間として測ります。
        /// </summary>
        public void MarkBveStart(Device device)
        {
            if (!GpuEnabled || GpuUnavailable || device is null) return;
            try
            {
                if (Frames is null) Create(device);
                GpuFrame frame = Frames[Next];
                if (frame.Pending) return;
                frame.BveStart.Issue(Issue.End);
                frame.BveStartIssued = true;
            }
            catch (Exception ex)
            {
                GpuUnavailable = true;
                GpuError = "BVE の描き始めの記録で " + ex.GetType().Name + ": " + ex.Message;
                Release(true);
            }
        }

        /// <param name="cpuStart">CPU の時間を数え始めた時刻です。描画の準備 (影マップの範囲の計算など) を最初の工程に含めます。</param>
        public void BeginFrame(Device device, long cpuStart)
        {
            Array.Clear(CpuTicks, 0, CpuTicks.Length);
            GpuFresh = false;
            Current = null;
            Stamped = 0;
            LapStart = cpuStart;

            if (!GpuEnabled || GpuUnavailable || device is null) return;
            string step = "クエリの作成";
            try
            {
                if (Frames is null) Create(device);
                step = "結果の読み出し";
                Collect(ref step);

                GpuFrame frame = Frames[Next];
                // 4 フレーム前の結果がまだ届いていなければ、このフレームは GPU を測りません。待つと描画が止まるためです。
                if (frame.Pending) return;
                step = "計測の開始";
                if (!DisjointUnreadable) frame.Disjoint.Issue(Issue.Begin);
                frame.Stamps[0].Issue(Issue.End);
                Current = frame;
                Stamped = 1;
            }
            catch (Exception ex)
            {
                // タイムスタンプのクエリに対応しない環境です。以後は CPU だけを測ります。
                GpuUnavailable = true;
                GpuError = step + "で " + ex.GetType().Name + ": " + ex.Message;
                Release(true);
            }
        }

        /// <summary>前の区切りからここまでを、指定した工程の時間として足します。</summary>
        public void Lap(PerfPhase phase)
        {
            long now = Stopwatch.GetTimestamp();
            CpuTicks[(int)phase] += now - LapStart;
            LapStart = now;

            int index = (int)phase + 1;
            if (Current is null || index < Stamped) return;
            // 飛ばした工程は 0 になるよう、ここまでの区切りをまとめて打ちます。
            while (Stamped <= index) Current.Stamps[Stamped++].Issue(Issue.End);
        }

        /// <param name="discard">真なら、このフレームの GPU の結果を集計に使いません (調査データを保存したフレームなど)。</param>
        public void EndFrame(bool discard = false)
        {
            if (Current is null) return;
            while (Stamped <= PhaseCount) Current.Stamps[Stamped++].Issue(Issue.End);
            if (!DisjointUnreadable) Current.Disjoint.Issue(Issue.End);
            Current.UsesDisjoint = !DisjointUnreadable;
            Current.Frequency.Issue(Issue.End);
            Current.Pending = true;
            Current.Discard = discard;
            Current = null;
            Next = (Next + 1) % Ring;
        }

        /// <summary>届いている GPU の結果を読みます。待たないので、届いていないものは次のフレームに回します。</summary>
        /// <param name="step">失敗したときに理由へ書く、いまの操作の名前です。</param>
        private void Collect(ref string step)
        {
            for (int k = 0; k < Ring; k++)
            {
                // 古いものから順に見ます。
                GpuFrame frame = Frames[(Next + k) % Ring];
                if (!frame.Pending) continue;
                step = "結果の読み出し (TimestampDisjoint の状態)";
                if (frame.UsesDisjoint && !frame.Disjoint.CheckStatus(false)) continue;
                step = "結果の読み出し (TimestampFreq の状態)";
                if (!frame.Frequency.CheckStatus(false)) continue;
                step = "結果の読み出し (Timestamp の状態)";
                bool ready = true;
                foreach (Query stamp in frame.Stamps)
                {
                    if (!stamp.CheckStatus(false)) { ready = false; break; }
                }
                if (!ready) continue;

                frame.Pending = false;
                if (frame.Discard) continue;
                // D3D9 の BOOL は 4 バイトなので int で受けます。
                step = "結果の読み出し (TimestampDisjoint の値)";
                bool disjoint = false;
                if (frame.UsesDisjoint)
                {
                    try
                    {
                        disjoint = frame.Disjoint.GetData<int>(false) != 0;
                    }
                    catch (SlimDX.SlimDXException ex)
                    {
                        // この値だけ読めない環境があります。以後は使わずに測ります。
                        DisjointUnreadable = true;
                        GpuNote = "TimestampDisjoint の値を読めない (" + ex.Message + ") ので、クロックの変化は確かめずに測ります。";
                    }
                }
                step = "結果の読み出し (TimestampFreq の値)";
                long frequency = frame.Frequency.GetData<long>(false);
                // 測っている間に GPU のクロックが変わったフレームは、時間が当てにならないので捨てます。
                if (disjoint || frequency <= 0) continue;

                step = "結果の読み出し (Timestamp の値)";
                long previous = frame.Stamps[0].GetData<long>(false);
                if (frame.BveStartIssued && frame.BveStart.CheckStatus(false))
                {
                    long bveStart = frame.BveStart.GetData<long>(false);
                    GpuBveMs = Math.Max(0, previous - bveStart) * 1000.0 / frequency;
                }
                else
                {
                    GpuBveMs = double.NaN;
                }
                frame.BveStartIssued = false;
                for (int i = 0; i < PhaseCount; i++)
                {
                    long stamp = frame.Stamps[i + 1].GetData<long>(false);
                    GpuMs[i] = Math.Max(0, stamp - previous) * 1000.0 / frequency;
                    previous = stamp;
                }
                GpuFresh = true;
            }
        }

        private void Create(Device device)
        {
            var frames = new GpuFrame[Ring];
            try
            {
                for (int k = 0; k < Ring; k++)
                {
                    var frame = new GpuFrame();
                    frames[k] = frame;
                    frame.Disjoint = new Query(device, QueryType.TimestampDisjoint);
                    frame.Frequency = new Query(device, QueryType.TimestampFreq);
                    frame.BveStart = new Query(device, QueryType.Timestamp);
                    for (int i = 0; i < frame.Stamps.Length; i++) frame.Stamps[i] = new Query(device, QueryType.Timestamp);
                }
            }
            catch
            {
                Frames = frames;
                Release(true);
                throw;
            }
            Frames = frames;
            Next = 0;
        }

        /// <summary>クエリを手放します。デバイスを作り直したあとは破棄できないので、dispose を偽にします。</summary>
        public void Release(bool dispose)
        {
            if (Frames != null && dispose)
            {
                foreach (GpuFrame frame in Frames)
                {
                    if (frame is null) continue;
                    frame.Disjoint?.Dispose();
                    frame.Frequency?.Dispose();
                    frame.BveStart?.Dispose();
                    foreach (Query stamp in frame.Stamps) stamp?.Dispose();
                }
            }
            Frames = null;
            Current = null;
        }

        public void Dispose() => Release(true);
    }
}
