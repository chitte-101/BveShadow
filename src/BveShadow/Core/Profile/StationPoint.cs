namespace BveShadow.Core.Profile
{
    /// <summary>
    /// マップに置いた 1 つの駅です。停車場リストの 2 列目 (駅名) と、Station[…].Put を書いた所の距離程 (停止位置) を持ちます。
    /// 範囲の端と Stations の駅を決めるのに使います (仕様 6.2、6.3)。読み込み時にだけ使います。
    /// </summary>
    public struct StationPoint
    {
        public StationPoint(string name, double location, bool pass)
        {
            Name = name;
            Location = location;
            Pass = pass;
        }

        /// <summary>停車場リストの 2 列目の駅名です (「押上(A20)」など)。</summary>
        public string Name;

        /// <summary>停止位置の距離程 [m] です。</summary>
        public double Location;

        /// <summary>通過駅かどうかです。通過駅も駅として数えます (仕様 2.4)。</summary>
        public bool Pass;

        public override string ToString() => $"{Name} {ProfileText.FormatNumber(Location)} m{(Pass ? " (通過)" : string.Empty)}";
    }
}
