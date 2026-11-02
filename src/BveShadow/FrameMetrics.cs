using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BveShadow
{
    /// <summary>1 フレーム分の計測値です。</summary>
    internal struct FrameSample
    {
        /// <summary>前のフレームの描き始めからの間隔 [ms] です。BVE 全体で 1 フレームにかかった時間を表します。</summary>
        public double IntervalMs;

        /// <summary>BveShadow が影を描いたフレームかどうかです。偽なら素の BVE の描画です。</summary>
        public bool Shadowed;

        /// <summary>BVE の描画に割り込んでモデルを記録した CPU 時間 [ms] です。下の 3 つ (前処理・読み戻し・フック) の和です。</summary>
        public double RecordMs;

        /// <summary>記録のうち、描き始めの準備 (区間の値、光、記録の初期化など。読み戻しを除く) の CPU 時間 [ms] です。</summary>
        public double RecordPreludeMs;

        /// <summary>記録のうち、描き始めに SunProbe の判定結果を読み戻した CPU 時間 [ms] です (GPU を待つとここが伸びます)。</summary>
        public double RecordPollMs;

        /// <summary>記録のうち、Model.Draw への割り込みでモデルを記録した CPU 時間 [ms] です。</summary>
        public double RecordHookMs;

        /// <summary>BVE が 3D を描いていた時間 [ms] です (ObjectDrawer.Draw の中から、BveShadow の記録を除いたもの)。</summary>
        public double BveDrawMs;

        /// <summary>
        /// 前のフレームで BveShadow が描き終えてから、このフレームで BVE が 3D を描き始めるまでの時間 [ms] です。
        /// 運転台の描画、画面への表示 (Present。GPU が追いつかないとここで待ちます)、BVE の計算などが入ります。
        /// </summary>
        public double OutsideMs;

        /// <summary>BVE が 3D を描くのに GPU がかかった時間 [ms] です。測れていなければ NaN です。</summary>
        public double GpuBveMs;

        /// <summary>工程ごとの CPU 時間 [ms] です (影マップ、ガラス、太陽、重ね描き、AO、仕上げの順)。Shadowed のときだけ使います。</summary>
        public double[] PhaseCpuMs;

        /// <summary>工程ごとの GPU 時間 [ms] です。このフレームに新しい結果が届かなかったときは null です。</summary>
        public double[] PhaseGpuMs;

        /// <summary>
        /// カスケードごとの描き直しの状態です (0: 使い回した、1: 間隔どおり描き直した、2: 光の向きが変わった、3: カメラが余白を出た、4: 使い回せる影マップが無かった、
        /// 5: 余白が尽きる前に、ほかに描き直す物の無いフレームで先に描き直した)。
        /// </summary>
        public int[] CascadeRefresh;

        public int Records;
        public int CasterDraws;
        public int ReceiverDraws;
        public int AoDraws;
        public int GlassDraws;
    }

    /// <summary>
    /// フレームの所要時間を、一定間隔で集計してログに書きます。
    /// フレームの間隔 (BVE 全体) の平均・95% 点・最大と 16.7 ms を超えた割合、BveShadow の工程ごとの
    /// CPU 時間と GPU 時間、描画回数を出します。調査データの保存や一時停止のような長い間隔は除きます。
    /// </summary>
    internal sealed class FrameMetrics
    {
        /// <summary>これより長い間隔は、一時停止や調査データの保存とみなして集計から外します [ms]。</summary>
        private const double PauseMs = 250;

        /// <summary>工程の名前です。並びは Rendering.PerfPhase と同じです。</summary>
        private static readonly string[] PhaseNames = { "影マップ", "ガラス", "太陽", "重ね描き", "AO", "仕上げ" };

        public static int PhaseCount => PhaseNames.Length;

        private readonly long IntervalTicks;
        private readonly double MillisecondsPerTick;
        private long StartedAt;
        private bool Started;

        private readonly List<double> Intervals = new List<double>(2048);
        private int ShadowedFrames;
        private int PlainFrames;
        private double RecordMs;
        private double RecordPreludeMs, RecordPollMs, RecordHookMs;
        private double BveDrawMs, OutsideMs;
        private double GpuBveMs;
        private int GpuBveFrames;
        private readonly double[] CpuMs = new double[PhaseNames.Length];
        private readonly double[] GpuMs = new double[PhaseNames.Length];
        private int GpuFrames;
        private long Records, CasterDraws, ReceiverDraws, AoDraws, GlassDraws;

        /// <summary>[カスケード, 状態] ごとのフレーム数です。</summary>
        private readonly int[,] Refresh = new int[4, 6];

        public FrameMetrics(int intervalSeconds, long timestampFrequency)
        {
            if (intervalSeconds < 0) throw new ArgumentOutOfRangeException(nameof(intervalSeconds));
            if (timestampFrequency <= 0) throw new ArgumentOutOfRangeException(nameof(timestampFrequency));
            IntervalTicks = checked(intervalSeconds * timestampFrequency);
            MillisecondsPerTick = 1000.0 / timestampFrequency;
        }

        public bool Enabled => IntervalTicks > 0;

        public double TicksToMilliseconds(long ticks) => ticks * MillisecondsPerTick;

        public void Reset()
        {
            Started = false;
            Intervals.Clear();
            ShadowedFrames = PlainFrames = GpuFrames = 0;
            RecordMs = 0;
            RecordPreludeMs = RecordPollMs = RecordHookMs = 0;
            BveDrawMs = OutsideMs = 0;
            GpuBveMs = 0;
            GpuBveFrames = 0;
            Array.Clear(CpuMs, 0, CpuMs.Length);
            Array.Clear(GpuMs, 0, GpuMs.Length);
            Records = CasterDraws = ReceiverDraws = AoDraws = GlassDraws = 0;
            Array.Clear(Refresh, 0, Refresh.Length);
        }

        /// <summary>1 フレーム分を足します。指定した間隔が経つと、集計結果の文を返します。</summary>
        public string AddFrame(long timestamp, FrameSample sample)
        {
            if (!Enabled) return null;
            if (!Started)
            {
                StartedAt = timestamp;
                Started = true;
            }

            if (sample.IntervalMs > 0 && sample.IntervalMs < PauseMs) Intervals.Add(sample.IntervalMs);

            if (sample.Shadowed)
            {
                ShadowedFrames++;
                RecordMs += sample.RecordMs;
                RecordPreludeMs += sample.RecordPreludeMs;
                RecordPollMs += sample.RecordPollMs;
                RecordHookMs += sample.RecordHookMs;
                BveDrawMs += sample.BveDrawMs;
                OutsideMs += sample.OutsideMs;
                if (sample.PhaseCpuMs != null)
                {
                    for (int i = 0; i < Math.Min(CpuMs.Length, sample.PhaseCpuMs.Length); i++) CpuMs[i] += sample.PhaseCpuMs[i];
                }
                if (sample.PhaseGpuMs != null && !double.IsNaN(sample.GpuBveMs))
                {
                    GpuBveMs += sample.GpuBveMs;
                    GpuBveFrames++;
                }
                if (sample.PhaseGpuMs != null)
                {
                    GpuFrames++;
                    for (int i = 0; i < Math.Min(GpuMs.Length, sample.PhaseGpuMs.Length); i++) GpuMs[i] += sample.PhaseGpuMs[i];
                }
                if (sample.CascadeRefresh != null)
                {
                    for (int i = 0; i < Math.Min(4, sample.CascadeRefresh.Length); i++)
                    {
                        int state = sample.CascadeRefresh[i];
                        if (state >= 0 && state < 6) Refresh[i, state]++;
                    }
                }
                Records += sample.Records;
                CasterDraws += sample.CasterDraws;
                ReceiverDraws += sample.ReceiverDraws;
                AoDraws += sample.AoDraws;
                GlassDraws += sample.GlassDraws;
            }
            else
            {
                PlainFrames++;
            }

            if (timestamp - StartedAt < IntervalTicks) return null;
            string result = Format(TicksToMilliseconds(timestamp - StartedAt) / 1000);
            Reset();
            return result;
        }

        private string Format(double seconds)
        {
            var text = new StringBuilder();
            text.AppendFormat(CultureInfo.InvariantCulture, "性能 ({0:F1} 秒、影あり {1} / 影なし {2} フレーム): ", seconds, ShadowedFrames, PlainFrames);

            if (Intervals.Count > 0)
            {
                Intervals.Sort();
                double sum = 0;
                int over = 0;
                foreach (double v in Intervals)
                {
                    sum += v;
                    if (v > 1000.0 / 60 + 0.5) over++;
                }
                double average = sum / Intervals.Count;
                double p95 = Intervals[Math.Min(Intervals.Count - 1, (int)Math.Ceiling(Intervals.Count * 0.95) - 1)];
                text.AppendFormat(CultureInfo.InvariantCulture,
                    "フレームの間隔 平均 {0:F1} ms ({1:F1} fps) / 95% 点 {2:F1} ms / 最大 {3:F1} ms / 16.7 ms 超え {4:F0}%。",
                    average, 1000 / average, p95, Intervals[Intervals.Count - 1], 100.0 * over / Intervals.Count);
            }

            if (ShadowedFrames > 0)
            {
                double total = RecordMs;
                foreach (double v in CpuMs) total += v;
                // 記録は、前処理 (描き始めの準備)、読み戻し (SunProbe の判定結果)、フック (Model.Draw への割り込み) の和です。
                text.AppendFormat(CultureInfo.InvariantCulture, " BveShadow の CPU 平均 {0:F2} ms (記録 {1:F2} = 前処理 {2:F2} + 読み戻し {3:F2} + フック {4:F2}",
                    total / ShadowedFrames, RecordMs / ShadowedFrames,
                    RecordPreludeMs / ShadowedFrames, RecordPollMs / ShadowedFrames, RecordHookMs / ShadowedFrames);
                for (int i = 0; i < PhaseNames.Length; i++)
                {
                    text.AppendFormat(CultureInfo.InvariantCulture, "、{0} {1:F2}", PhaseNames[i], CpuMs[i] / ShadowedFrames);
                }
                text.Append(")。");

                // どこで時間を使っているかの内訳です。BveShadow の CPU と GPU の時間の和よりフレームが長いときは、
                // 「それ以外」で GPU を待っている (Present) か、BVE 自身の処理が重いかを見分けます。
                text.AppendFormat(CultureInfo.InvariantCulture, " 1 フレームの内訳 平均: BVE の 3D 描画 {0:F1} ms、BveShadow {1:F1} ms、それ以外 (運転台・表示の待ちなど) {2:F1} ms。",
                    BveDrawMs / ShadowedFrames, total / ShadowedFrames, OutsideMs / ShadowedFrames);

                if (GpuFrames > 0)
                {
                    double gpu = 0;
                    foreach (double v in GpuMs) gpu += v;
                    text.AppendFormat(CultureInfo.InvariantCulture, " GPU 平均 {0:F2} ms (", gpu / GpuFrames);
                    if (GpuBveFrames > 0)
                    {
                        text.AppendFormat(CultureInfo.InvariantCulture, "BVE の 3D 描画 {0:F2} ms、", GpuBveMs / GpuBveFrames);
                    }
                    for (int i = 0; i < PhaseNames.Length; i++)
                    {
                        text.AppendFormat(CultureInfo.InvariantCulture, "{0}{1} {2:F2}", i == 0 ? "" : "、", PhaseNames[i], GpuMs[i] / GpuFrames);
                    }
                    text.Append(")。");
                }
                else
                {
                    text.Append(" GPU の時間は取れませんでした。");
                }

                text.AppendFormat(CultureInfo.InvariantCulture, " 描画回数 平均: 記録 {0:F0}、影マップ {1:F0}、ガラス {4:F0}、重ね描き {2:F0}、AO {3:F0}。",
                    (double)Records / ShadowedFrames, (double)CasterDraws / ShadowedFrames,
                    (double)ReceiverDraws / ShadowedFrames, (double)AoDraws / ShadowedFrames,
                    (double)GlassDraws / ShadowedFrames);

                // カスケードごとに、描き直したフレームの割合と、間隔以外で描き直した理由を出します。
                var refresh = new StringBuilder();
                for (int i = 0; i < 4; i++)
                {
                    int frames = Refresh[i, 0] + Refresh[i, 1] + Refresh[i, 2] + Refresh[i, 3] + Refresh[i, 4] + Refresh[i, 5];
                    if (frames == 0) continue;
                    refresh.AppendFormat(CultureInfo.InvariantCulture, "{0}{1}: {2:F0}%", refresh.Length == 0 ? "" : "、", i,
                        100.0 * (frames - Refresh[i, 0]) / frames);
                    if (Refresh[i, 2] + Refresh[i, 3] + Refresh[i, 4] + Refresh[i, 5] > 0)
                    {
                        refresh.AppendFormat(CultureInfo.InvariantCulture, " (光 {0}、余白 {1}、無し {2}", Refresh[i, 2], Refresh[i, 3], Refresh[i, 4]);
                        if (Refresh[i, 5] > 0) refresh.AppendFormat(CultureInfo.InvariantCulture, "、先に {0}", Refresh[i, 5]);
                        refresh.Append(')');
                    }
                }
                if (refresh.Length > 0) text.Append(" 影マップの描き直し: ").Append(refresh).Append('。');
            }
            return text.ToString();
        }
    }
}
