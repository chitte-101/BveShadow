using System;
using System.Globalization;

namespace BveShadow
{
    /// <summary>影の記録と描画に費やした時間を、一定間隔で集計します。</summary>
    internal sealed class FrameMetrics
    {
        private readonly long IntervalTicks;
        private readonly double MillisecondsPerTick;
        private long StartedAt;
        private bool Started;
        private long TotalTicks;
        private long MaxTicks;
        private long TotalModels;
        private int MaxModels;
        private int Frames;

        public FrameMetrics(int intervalSeconds, long timestampFrequency)
        {
            if (intervalSeconds < 0) throw new ArgumentOutOfRangeException(nameof(intervalSeconds));
            if (timestampFrequency <= 0) throw new ArgumentOutOfRangeException(nameof(timestampFrequency));
            IntervalTicks = checked(intervalSeconds * timestampFrequency);
            MillisecondsPerTick = 1000.0 / timestampFrequency;
        }

        public bool Enabled => IntervalTicks > 0;

        public void Reset()
        {
            Started = false;
            TotalTicks = MaxTicks = TotalModels = 0;
            MaxModels = Frames = 0;
        }

        /// <summary>初回フレームから指定時間が経つと、集計結果を返します。FPSやGPU時間の測定ではありません。</summary>
        public string AddFrame(long timestamp, long elapsedTicks, int models)
        {
            if (!Enabled) return null;
            if (!Started)
            {
                StartedAt = timestamp;
                Started = true;
            }

            elapsedTicks = Math.Max(0, elapsedTicks);
            models = Math.Max(0, models);
            TotalTicks += elapsedTicks;
            MaxTicks = Math.Max(MaxTicks, elapsedTicks);
            TotalModels += models;
            MaxModels = Math.Max(MaxModels, models);
            Frames++;
            if (timestamp - StartedAt < IntervalTicks) return null;

            string result = string.Format(CultureInfo.InvariantCulture,
                "処理時間: {0} フレーム、影の記録・描画 平均 {1:F3} ms / 最大 {2:F3} ms、記録モデル 平均 {3:F1} 件 / 最大 {4} 件。GPU待ちと調査データの保存時間を含みます。",
                Frames, TotalTicks * MillisecondsPerTick / Frames, MaxTicks * MillisecondsPerTick,
                (double)TotalModels / Frames, MaxModels);
            Reset();
            return result;
        }
    }
}
