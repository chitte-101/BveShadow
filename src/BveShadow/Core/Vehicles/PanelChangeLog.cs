using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// VehicleDebug の「押した ATS キーと変わったパネルの番号」です (車両の仕様 12.2)。ATS キーを押したら、そのあと 1 秒の間に変わった
    /// パネルの番号を集め、1 行の文にします。例:「ATS E (3 キー) を押しました → 1 秒以内に ats213 1 → 0、ats214 0 → 1」。
    /// 作者が実際にキーを押して、前照灯の状態の番号を調べるためのものです。
    /// <list type="bullet">
    /// <item>毎フレーム、パネルの全部の番号を前のフレームと比べるだけで、確保しません。文を作るのは 1 秒たって知らせるときだけです。</item>
    /// <item>押す前の 1 秒の間にも変わっていた番号 (時計や速度など、いつも動く番号) は、変わった番号に数えず、省いたことだけを添えます。</item>
    /// <item>前照灯の状態をパネルの値で決める指定で、そのキー (PowerKey・BeamKey) を押したのに、状態の番号が 1 秒たっても変わらなければ、
    /// 番号かキーが合っていないかもしれないと添えます。</item>
    /// </list>
    /// 描き始めに 1 回呼びます (VehicleLightState.Update でキーの押し始めを取り出したあと)。
    /// </summary>
    public sealed class PanelChangeLog
    {
        private readonly long windowTicks;
        private readonly int[] watched;
        private readonly int watchedKeys;
        private readonly int[] keyCodes;

        private int[] previous;
        private long[] changedAt;
        private int[] baseline;
        private int[] lastDifferent;
        private bool[] changed;
        private bool[] noisy;

        private bool open;
        private long start;
        private int keys;

        /// <summary>
        /// ticksPerSecond は now の 1 秒の数 (Stopwatch.Frequency)、watchedIndices は前照灯の状態を決めるパネルの番号、
        /// watchedKeyMask はその状態のキー (PowerKey・BeamKey) のビット、keyCodes は BVE のキーの割り当て (読めなければ null) です。
        /// </summary>
        public PanelChangeLog(long ticksPerSecond, int[] watchedIndices, int watchedKeyMask, int[] keyCodes)
        {
            windowTicks = Math.Max(1, ticksPerSecond);
            watched = watchedIndices ?? new int[0];
            watchedKeys = watchedKeyMask;
            this.keyCodes = keyCodes;
        }

        /// <summary>キーを押したあとの 1 秒を数えている途中かどうかです。</summary>
        public bool IsWatching => open;

        /// <summary>
        /// 1 フレーム分を見ます。panel は ATS プラグインのパネルの値 (無ければ null)、pressedMask はこのフレームで押し始めた ATS キーのビット、
        /// now は今の時刻 (Stopwatch の値) です。知らせる文ができたら真を返し、report に入れます。文を作るとき以外は確保しません。
        /// </summary>
        public bool Update(int[] panel, int pressedMask, long now, out string report)
        {
            report = null;
            if (panel is null)
            {
                open = false;
                if (pressedMask == 0) return false;
                report = $"{KeyList(pressedMask)} を押しました (ATS プラグインのパネルの値が無いので、変わった番号は分かりません)。";
                return true;
            }

            if (previous is null || previous.Length != panel.Length) Reset(panel);

            // 1 秒たったら、それまでに集めた変わり目を知らせます。同じフレームで次のキーを押していても、先に知らせます。
            if (open && now - start >= windowTicks)
            {
                report = Build();
                open = false;
            }

            if (pressedMask != 0)
            {
                if (!open)
                {
                    open = true;
                    start = now;
                    keys = pressedMask;
                    // 押す前の値は、前のフレームの値です (プラグインがこのフレームでもうキーに応えていることがあるため)。
                    for (int i = 0; i < panel.Length; i++)
                    {
                        baseline[i] = previous[i];
                        changed[i] = false;
                        noisy[i] = now - changedAt[i] < windowTicks;
                    }
                }
                else
                {
                    keys |= pressedMask;
                }
            }

            for (int i = 0; i < panel.Length; i++)
            {
                int value = panel[i];
                if (value != previous[i])
                {
                    previous[i] = value;
                    changedAt[i] = now;
                }
                if (open && value != baseline[i])
                {
                    changed[i] = true;
                    lastDifferent[i] = value;
                }
            }
            return report != null;
        }

        /// <summary>数えている途中のキーを捨てます (駅ジャンプやシナリオを閉じたとき)。</summary>
        public void Cancel() => open = false;

        private void Reset(int[] panel)
        {
            int n = panel.Length;
            previous = (int[])panel.Clone();
            changedAt = new long[n];
            for (int i = 0; i < n; i++) changedAt[i] = long.MinValue / 2;
            baseline = new int[n];
            lastDifferent = new int[n];
            changed = new bool[n];
            noisy = new bool[n];
            open = false;
        }

        private string KeyList(int mask)
        {
            var names = new List<string>();
            for (int key = 0; key < KeyEdgeTracker.KeyCount; key++)
                if ((mask & (1 << key)) != 0) names.Add(AtsKeyWatcher.Describe(key, keyCodes));
            return string.Join("・", names);
        }

        private string Build()
        {
            var parts = new List<string>();
            var skipped = new List<string>();
            int more = 0;
            bool watchedChanged = false;
            for (int i = 0; i < previous.Length; i++)
            {
                if (!changed[i]) continue;
                string name = "ats" + i.ToString(CultureInfo.InvariantCulture);
                if (Array.IndexOf(watched, i) >= 0) watchedChanged = true;
                if (noisy[i])
                {
                    if (skipped.Count < 8) skipped.Add(name);
                    continue;
                }
                if (parts.Count >= VehicleReport.MaxListed)
                {
                    more++;
                    continue;
                }
                parts.Add(previous[i] == baseline[i]
                    ? $"{name} {baseline[i]} → {lastDifferent[i]} → {previous[i]}"
                    : $"{name} {baseline[i]} → {previous[i]}");
            }

            var text = new StringBuilder();
            text.Append(KeyList(keys)).Append(" を押しました → ");
            text.Append(parts.Count == 0 ? "1 秒以内に変わったパネルの番号はありません" : "1 秒以内に " + string.Join("、", parts));
            if (more > 0) text.Append($"、ほか {more} 個");
            text.Append('。');
            if (skipped.Count > 0) text.Append($" (押す前から変わり続けていた {string.Join("・", skipped)} などは省きました。)");
            if ((keys & watchedKeys) != 0 && watched.Length > 0 && !watchedChanged)
            {
                var names = new List<string>();
                foreach (int index in watched) names.Add("ats" + index.ToString(CultureInfo.InvariantCulture));
                text.Append($" 前照灯の状態の番号 ({string.Join("・", names)}) は変わりませんでした。HeadlightState の番号かキーが、この車両のプラグインと合っていないかもしれません。");
            }
            return text.ToString();
        }
    }
}
