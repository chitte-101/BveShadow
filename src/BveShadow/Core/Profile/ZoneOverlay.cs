using System;
using System.Collections.Generic;
using System.Globalization;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 区間の表です (仕様 6.4〜6.8)。ZoneResolver で決まった Zone の範囲から、境を整列した表を読み込み時に 1 回だけ作り、
    /// 毎フレームは距離程から区間の重みを求めて値を混ぜます。Evaluate と EvaluateLight は確保しません (配列は Build でだけ作ります)。
    ///
    /// 重みは範囲 [a, b] ごとに w(x) = s(立ち上がり) × (1 − s(立ち下がり)) です (s は smoothstep、開いた側の項は 1)。
    /// 1 つの Zone の範囲が重なった所では、重みの大きい方を使います。項目ごとに、区間の外の値から始めて、
    /// その項目を書いた Zone を重ねる順に v ← v + w × (Zone の値 − v) で重ねます。Underground と Platform は K と C で持ちます。
    /// 色温度はミレッドで混ぜます。
    /// </summary>
    public sealed class ZoneOverlay
    {
        /// <summary>これより大きく動いたら、手元の添字をたどらずに二分探索します [m]。</summary>
        public const double JumpDistance = 100;

        /// <summary>芯を縮める長さの最小 [m] です (仕様 6.8)。</summary>
        public const double MinCoreMargin = 50;

        /// <summary>芯を縮める長さに使う時間 [s] です (L = max(50 m, 速さ × 1.5 秒))。</summary>
        public const double CoreSeconds = 1.5;

        /// <summary>自動の駅の範囲で、停止位置の先に含める長さ [m] です (今の UpdateStationFactor と同じ)。</summary>
        public const double StationAfter = 30;

        private struct ZoneData
        {
            public string Name;

            /// <summary>Underground: 0 = 書いていない、1 = 値、2 = auto。値は地上らしさ (yes 0、no 1) です。</summary>
            public byte UndergroundMode;
            public float UndergroundValue;
            public bool UndergroundYes;

            /// <summary>Platform: 0 = 書いていない、1 = 値、2 = auto。値は駅らしさ (yes 1、no 0) です。</summary>
            public byte PlatformMode;
            public float PlatformValue;

            public bool HasDark;
            public float DarkValue;
            public bool HasTunnelAmbient;
            public float TunnelAmbient;

            /// <summary>WhiteBalance: 0 = 書いていない、1 = Screen、2 = Light。</summary>
            public byte WbMode;
            public float WbMired;
            public bool WbHasTint;
            public float WbTint;

            public bool HasSaturation;
            public float Saturation;
            public bool HasExposure;
            public float Exposure;
            public bool HasFlat;
            public float Flat;
            public bool HasStrength;
            public float Strength;
            public bool HasAo;
            public float Ao;
            public bool HasGlare;
            public float Glare;
            public bool HasLocalLight;
            public float LocalLight;
        }

        /// <summary>1 つの範囲のぼかしの両端です。開いた側は無限大です。</summary>
        private struct Ramp
        {
            public double Rise0, Rise1, Fall0, Fall1;
        }

        private struct RangeData
        {
            public int Zone;
            public Ramp Visual;
            public Ramp Light;
        }

        /// <summary>区間ごとに効く範囲の表です。境 Bounds で分けた区間 k は [Bounds[k − 1], Bounds[k]) で、効く範囲の番号は Items[Start[k]..Start[k + 1]) です。</summary>
        private sealed class SegmentTable
        {
            public double[] Bounds;
            public int[] Start;
            public int[] Items;
        }

        private readonly ZoneData[] Zones;
        private readonly RangeData[] Ranges;
        private readonly SegmentTable VisualTable;
        private readonly SegmentTable LightTable;
        private readonly double[] Stops;

        // 毎フレームの作業用 (Build で確保します)
        private int Cursor;
        private double LastX;
        private bool HasLast;
        private int Frame;
        private readonly int[] Stamp;
        private readonly bool[] ActiveNow;
        private readonly bool[] ActiveBefore;
        private readonly float[] Weights;
        private int CoreBefore = -1;

        // 出入りの知らせ (RouteDebug)。Evaluate は番号だけを積み、文字列は TryGetTransition で作ります。
        private struct Transition
        {
            public int Zone;
            public bool Enter;
            public bool Core;
            public double X;
        }

        private readonly Transition[] Pending;
        private int PendingHead, PendingCount;

        private ZoneOverlay(ZoneData[] zones, RangeData[] ranges, double[] stops, float stationLength, float stationFade, float baseMired, float baseTint)
        {
            Zones = zones;
            Ranges = ranges;
            Stops = stops;
            StationLength = stationLength;
            StationFade = stationFade;
            BaseMired = baseMired;
            BaseTint = baseTint;
            VisualTable = BuildTable(ranges, false);
            LightTable = BuildTable(ranges, true);

            Stamp = new int[zones.Length];
            ActiveNow = new bool[zones.Length];
            ActiveBefore = new bool[zones.Length];
            Weights = new float[zones.Length];
            Pending = new Transition[zones.Length * 2 + 4];

            foreach (ZoneData zone in zones)
            {
                if (zone.UndergroundYes) AnyUndergroundZone = true;
                if (zone.WbMode == 1 || zone.HasSaturation || zone.HasExposure) HasScreenGrade = true;
                if (zone.HasDark && zone.DarkValue > 0) HasDarkZone = true;
                if (zone.UndergroundMode != 0 || zone.PlatformMode != 0 || zone.HasDark || zone.HasTunnelAmbient || zone.HasFlat || zone.WbMode == 2)
                    HasBlockLight = true;
            }
        }

        /// <summary>
        /// 区間の表を作ります。zones は ZoneResolver.Resolve の結果、autoStops は自動の駅の範囲に使う停止位置 [m] (マップの全部の駅) です。
        /// stationLength・stationFade は ini の StationLength・StationFade、baseMired・baseTint は区間の外の色 (ini の RouteTemperature のミレッドと RouteTint) です。
        /// </summary>
        public static ZoneOverlay Build(List<ResolvedZone> zones, double[] autoStops, float stationLength, float stationFade, double baseMired, float baseTint)
        {
            var ordered = new List<ResolvedZone>();
            if (zones != null)
                foreach (ResolvedZone zone in zones)
                    if (zone != null && zone.Ranges.Count > 0) ordered.Add(zone);
            // 重ねる順に並べます (同じ順なら渡された順のまま)。
            var keyed = new List<KeyValuePair<int, ResolvedZone>>();
            for (int i = 0; i < ordered.Count; i++) keyed.Add(new KeyValuePair<int, ResolvedZone>(i, ordered[i]));
            keyed.Sort((a, b) =>
            {
                int c = a.Value.Order.CompareTo(b.Value.Order);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });

            var data = new ZoneData[keyed.Count];
            var ranges = new List<RangeData>();
            for (int i = 0; i < keyed.Count; i++)
            {
                ResolvedZone zone = keyed[i].Value;
                data[i] = ToData(zone);
                foreach (ResolvedRange range in zone.Ranges)
                {
                    ranges.Add(new RangeData
                    {
                        Zone = i,
                        Visual = MakeRamp(range, range.VisualFade, zone.VisualFade.Position),
                        Light = MakeRamp(range, range.LightFade, zone.LightFade.Position),
                    });
                }
            }

            var stops = new List<double>();
            if (autoStops != null)
                foreach (double stop in autoStops)
                    if (!double.IsNaN(stop) && !double.IsInfinity(stop)) stops.Add(stop);
            stops.Sort();

            return new ZoneOverlay(data, ranges.ToArray(), stops.ToArray(), stationLength, stationFade, (float)baseMired, baseTint);
        }

        /// <summary>Zone の数です。</summary>
        public int ZoneCount => Zones.Length;

        /// <summary>重ねる順で i 番目の Zone の名前です。</summary>
        public string ZoneName(int index) => Zones[index].Name;

        /// <summary>直前の Evaluate で求めた、重ねる順で i 番目の Zone の重みです (調査の出力に使います)。</summary>
        public float LastWeight(int index) => Stamp[index] == Frame && Frame > 0 ? Weights[index] : 0f;

        /// <summary>Underground = yes の Zone が 1 つでもあるかどうかです。</summary>
        public bool AnyUndergroundZone { get; }

        /// <summary>画面全体の補正 (Screen の WhiteBalance、SaturationScale、Exposure) を書いた Zone があるかどうかです (面とシェーダーを先に用意するため)。</summary>
        public bool HasScreenGrade { get; }

        /// <summary>TunnelLighting = dark を書いた Zone があるかどうかです。</summary>
        public bool HasDarkZone { get; }

        /// <summary>BVE の光をブロックごとに変える値 (Underground、Platform、TunnelLighting、TunnelAmbient、FlatLight、Light の WhiteBalance) を書いた Zone があるかどうかです。</summary>
        public bool HasBlockLight { get; }

        /// <summary>区間の外の色温度のミレッドと Tint です (ini の RouteTemperature と RouteTint)。</summary>
        public float BaseMired { get; }
        public float BaseTint { get; }

        /// <summary>自動の駅の範囲に使う、停止位置から手前の長さとぼかし [m] です (ini の StationLength・StationFade)。</summary>
        public float StationLength { get; }
        public float StationFade { get; }

        // ---- 毎フレーム ---------------------------------------------------------

        /// <summary>
        /// 自列車の距離程 x [m] と速さ speed [m/s] で、区間の値を s に埋めます (仕様 6.7 の 2)。確保しません。
        /// 前の呼び出しから 100 m 以内なら手元の添字をたどり、それより大きく動いたら二分探索します (どちらでも同じ値になります)。
        /// 速さは芯 (仕様 6.8) を縮める長さにだけ使います。
        /// </summary>
        public void Evaluate(double x, double speed, ref ZoneState s)
        {
            s.Reset(BaseMired, BaseTint, AnyUndergroundZone);
            Frame++;
            if (Frame == int.MaxValue) Frame = 1;

            int core = -1;
            if (!double.IsNaN(x))
            {
                int segment = FindVisualSegment(x);
                double margin = Math.Max(MinCoreMargin, (double.IsNaN(speed) ? 0 : Math.Abs(speed)) * CoreSeconds);
                int[] items = VisualTable.Items;
                int k = VisualTable.Start[segment], end = VisualTable.Start[segment + 1];
                bool taStarted = false;
                while (k < end)
                {
                    int zi = Ranges[items[k]].Zone;
                    double w = 0;
                    bool inCore = false;
                    do
                    {
                        RangeData range = Ranges[items[k]];
                        double rangeWeight = Weight(range.Visual, x);
                        if (rangeWeight > w) w = rangeWeight;
                        if (Zones[zi].UndergroundYes && x >= range.Visual.Rise1 + margin && x <= range.Visual.Fall0 - margin) inCore = true;
                        k++;
                    }
                    while (k < end && Ranges[items[k]].Zone == zi);

                    float weight = (float)w;
                    Stamp[zi] = Frame;
                    Weights[zi] = weight;
                    ActiveNow[zi] = weight > 0;
                    if (weight <= 0) continue;

                    MixVisual(ref s, ref Zones[zi], weight, ref taStarted);
                    // 後に書いた Zone のうち Underground を書いたものに重みがあれば、前の Zone の芯は使いません。
                    if (Zones[zi].UndergroundMode != 0) core = Zones[zi].UndergroundYes && inCore ? zi : -1;
                }
            }
            s.SunlessCore = core >= 0;
            TrackTransitions(x, core);
        }

        /// <summary>
        /// ブロックの距離程 x [m] で、BVE の光に使う区間の値を b に埋めます (仕様 6.7 の 12、13)。光のぼかしを使い、毎回二分探索します。確保しません。
        /// AutoStation には、そのブロックの距離程での自動の駅の範囲の値を入れます。
        /// </summary>
        public void EvaluateLight(double x, ref BlockLightSample b)
        {
            b.Reset(BaseMired, BaseTint, AutoStationFactor(x));
            if (double.IsNaN(x)) return;

            int segment = UpperBound(LightTable.Bounds, x);
            int[] items = LightTable.Items;
            int k = LightTable.Start[segment], end = LightTable.Start[segment + 1];
            bool taStarted = false;
            while (k < end)
            {
                int zi = Ranges[items[k]].Zone;
                double w = 0;
                do
                {
                    double rangeWeight = Weight(Ranges[items[k]].Light, x);
                    if (rangeWeight > w) w = rangeWeight;
                    k++;
                }
                while (k < end && Ranges[items[k]].Zone == zi);
                if (w <= 0) continue;
                MixLight(ref b, ref Zones[zi], (float)w, ref taStarted);
            }
        }

        /// <summary>
        /// 自動の駅の範囲の値です (0〜1)。今の UpdateStationFactor と同じ式で、停止位置から StationLength 手前から 30 m 先までを駅とし、
        /// 前後 StationFade でなめらかに切り替えます。停止位置の並びを二分探索するので、確保しません。
        /// </summary>
        public float AutoStationFactor(double x) => AutoStationFactor(x, StationLength, StationFade);

        /// <summary>自動の駅の範囲の値です。ini の値を運転中に変えたときのために、長さとぼかしを渡せます。</summary>
        public float AutoStationFactor(double x, float stationLength, float stationFade)
        {
            if (Stops.Length == 0 || double.IsNaN(x)) return 0;
            // 範囲 [停止位置 − StationLength, 停止位置 + 30] への距離は、停止位置が x − 30 以上の駅では最初の 1 つ、
            // それより手前の駅では最後の 1 つがいちばん近くなります。
            int j = LowerBound(Stops, x - StationAfter);
            double best = 0;
            if (j < Stops.Length) best = Math.Max(best, StationInside(Stops[j], x, stationLength, stationFade));
            if (j > 0) best = Math.Max(best, StationInside(Stops[j - 1], x, stationLength, stationFade));
            return (float)(best * best * (3 - 2 * best));
        }

        private static double StationInside(double stop, double x, float stationLength, float stationFade)
        {
            double start = stop - stationLength;
            double end = stop + StationAfter;
            double outside = x < start ? start - x : x > end ? x - end : 0;
            return 1 - Math.Min(1, outside / Math.Max(1, stationFade));
        }

        /// <summary>
        /// 区間の出入り (重みが 0 から増えた・0 に戻った、芯に入った・出た) を 1 つずつ取り出します (RouteDebug のログ)。
        /// 文字列はここで作るので、毎フレームの Evaluate は確保しません。
        /// </summary>
        public bool TryGetTransition(out string text)
        {
            if (PendingCount == 0)
            {
                text = null;
                return false;
            }
            Transition t = Pending[PendingHead];
            PendingHead = (PendingHead + 1) % Pending.Length;
            PendingCount--;

            string where = t.X.ToString("0", CultureInfo.InvariantCulture) + " m: Zone『" + Zones[t.Zone].Name + "』";
            if (t.Core)
                text = where + (t.Enter ? "の芯に入りました。影マップを省きます。" : "の芯を出ました。影マップを再開します。");
            else
                text = where + (t.Enter ? "に入りました。" : "を出ました。");
            return true;
        }

        /// <summary>
        /// 次の Evaluate で、手元の添字をたどらずに二分探索し直させます。出入りの記録も消します
        /// (シナリオの開き直しや、区間の表の入り切りのとき)。
        /// </summary>
        public void ResetTracking()
        {
            HasLast = false;
            CoreBefore = -1;
            for (int i = 0; i < ActiveBefore.Length; i++) ActiveBefore[i] = false;
            PendingHead = 0;
            PendingCount = 0;
        }

        // ---- 内部 ---------------------------------------------------------------

        private int FindVisualSegment(double x)
        {
            double[] bounds = VisualTable.Bounds;
            if (!HasLast || Math.Abs(x - LastX) > JumpDistance)
            {
                Cursor = UpperBound(bounds, x);
            }
            else
            {
                while (Cursor > 0 && x < bounds[Cursor - 1]) Cursor--;
                while (Cursor < bounds.Length && x >= bounds[Cursor]) Cursor++;
            }
            LastX = x;
            HasLast = true;
            return Cursor;
        }

        private void TrackTransitions(double x, int core)
        {
            for (int i = 0; i < Zones.Length; i++)
            {
                bool now = Stamp[i] == Frame && ActiveNow[i];
                if (now != ActiveBefore[i])
                {
                    Push(i, now, false, x);
                    ActiveBefore[i] = now;
                }
            }
            if (core != CoreBefore)
            {
                if (CoreBefore >= 0) Push(CoreBefore, false, true, x);
                if (core >= 0) Push(core, true, true, x);
                CoreBefore = core;
            }
        }

        private void Push(int zone, bool enter, bool isCore, double x)
        {
            // あふれたら古いものから捨てます (ログだけの用途なので)。
            if (PendingCount == Pending.Length)
            {
                PendingHead = (PendingHead + 1) % Pending.Length;
                PendingCount--;
            }
            int index = (PendingHead + PendingCount) % Pending.Length;
            Pending[index].Zone = zone;
            Pending[index].Enter = enter;
            Pending[index].Core = isCore;
            Pending[index].X = x;
            PendingCount++;
        }

        private static void MixVisual(ref ZoneState s, ref ZoneData z, float w, ref bool taStarted)
        {
            MixSwitch(ref s.SunlitK, ref s.SunlitC, z.UndergroundMode, z.UndergroundValue, w);
            MixSwitch(ref s.PlatformK, ref s.PlatformC, z.PlatformMode, z.PlatformValue, w);
            if (z.HasDark) s.Dark += w * (z.DarkValue - s.Dark);
            if (z.HasTunnelAmbient) MixTunnelAmbient(ref s.TunnelAmbient, z.TunnelAmbient, w, ref taStarted);
            if (z.WbMode == 1)
            {
                s.ScreenMired += w * (z.WbMired - s.ScreenMired);
                if (z.WbHasTint) s.ScreenTint += w * (z.WbTint - s.ScreenTint);
                s.HasScreenWb = true;
            }
            else if (z.WbMode == 2)
            {
                s.LightMired += w * (z.WbMired - s.LightMired);
                if (z.WbHasTint) s.LightTint += w * (z.WbTint - s.LightTint);
                s.HasLightWb = true;
            }
            if (z.HasSaturation) s.Saturation += w * (z.Saturation - s.Saturation);
            if (z.HasExposure) s.Exposure += w * (z.Exposure - s.Exposure);
            if (z.HasFlat) s.FlatLight += w * (z.Flat - s.FlatLight);
            if (z.HasStrength) s.StrengthScale += w * (z.Strength - s.StrengthScale);
            if (z.HasAo) s.AoScale += w * (z.Ao - s.AoScale);
            if (z.HasGlare) s.GlareScale += w * (z.Glare - s.GlareScale);
            if (z.HasLocalLight) s.LocalLightScale += w * (z.LocalLight - s.LocalLightScale);
        }

        private static void MixLight(ref BlockLightSample b, ref ZoneData z, float w, ref bool taStarted)
        {
            MixSwitch(ref b.SunlitK, ref b.SunlitC, z.UndergroundMode, z.UndergroundValue, w);
            MixSwitch(ref b.PlatformK, ref b.PlatformC, z.PlatformMode, z.PlatformValue, w);
            if (z.UndergroundMode != 0) b.DeclaredZone = true;
            if (z.HasDark) b.Dark += w * (z.DarkValue - b.Dark);
            if (z.HasTunnelAmbient) MixTunnelAmbient(ref b.TunnelAmbient, z.TunnelAmbient, w, ref taStarted);
            if (z.HasFlat) b.FlatLight += w * (z.Flat - b.FlatLight);
            if (z.WbMode == 2)
            {
                b.LightMired += w * (z.WbMired - b.LightMired);
                if (z.WbHasTint) b.LightTint += w * (z.WbTint - b.LightTint);
                b.HasLightWb = true;
            }
        }

        /// <summary>
        /// 自動の判定に K と C で重ねます (仕様 6.6)。値 z を重み w で混ぜる: K ← (1 − w) K、C ← (1 − w) C + w z。
        /// auto を混ぜる: K ← (1 − w) K + w、C ← (1 − w) C。
        /// </summary>
        private static void MixSwitch(ref float k, ref float c, byte mode, float value, float w)
        {
            if (mode == 1)
            {
                k = (1 - w) * k;
                c = (1 - w) * c + w * value;
            }
            else if (mode == 2)
            {
                k = (1 - w) * k + w;
                c = (1 - w) * c;
            }
        }

        /// <summary>
        /// TunnelAmbient は、書いた Zone の重みがどこにも無ければ NaN (区間なし) のままにし、あれば ini の auto の値 (0.35) から重ねます。
        /// 利用者が ini に値を書いたときは、使う側がその値を使います (区間の値は使いません)。
        /// </summary>
        private static void MixTunnelAmbient(ref float v, float value, float w, ref bool started)
        {
            if (!started)
            {
                v = ShadowSettings.DefaultTunnelAmbient;
                started = true;
            }
            v += w * (value - v);
        }

        /// <summary>範囲の重みです。w = s(立ち上がり) × (1 − s(立ち下がり))、開いた側の項は 1 です。</summary>
        private static double Weight(Ramp ramp, double x)
        {
            double rise = Step(ramp.Rise0, ramp.Rise1, x);
            if (rise <= 0) return 0;
            double fall = double.IsPositiveInfinity(ramp.Fall0) ? 0 : Step(ramp.Fall0, ramp.Fall1, x);
            return rise * (1 - fall);
        }

        /// <summary>smoothstep です。幅が 0 なら段 (x ≥ edge0 で 1) です。edge0 が −∞ なら 1 です。</summary>
        private static double Step(double edge0, double edge1, double x)
        {
            if (double.IsNegativeInfinity(edge1)) return 1;
            if (x < edge0) return 0;
            if (x >= edge1) return 1;
            double t = (x - edge0) / (edge1 - edge0);
            return t * t * (3 - 2 * t);
        }

        /// <summary>ぼかしの両端を求めます (仕様 6.4 の表)。開いた側は無限大にします。</summary>
        private static Ramp MakeRamp(ResolvedRange range, double fade, FadePosition position)
        {
            double f = double.IsNaN(fade) || fade < 0 ? 0 : fade;
            double before, after;
            switch (position)
            {
                case FadePosition.Center:
                    before = f / 2;
                    after = f / 2;
                    break;
                case FadePosition.Outside:
                    before = f;
                    after = 0;
                    break;
                default:
                    before = 0;
                    after = f;
                    break;
            }
            var ramp = new Ramp();
            if (range.OpenA)
            {
                ramp.Rise0 = double.NegativeInfinity;
                ramp.Rise1 = double.NegativeInfinity;
            }
            else
            {
                ramp.Rise0 = range.A - before;
                ramp.Rise1 = range.A + after;
            }
            if (range.OpenB)
            {
                ramp.Fall0 = double.PositiveInfinity;
                ramp.Fall1 = double.PositiveInfinity;
            }
            else
            {
                ramp.Fall0 = range.B - after;
                ramp.Fall1 = range.B + before;
            }
            return ramp;
        }

        /// <summary>
        /// 境 (各範囲の重みが 0 でなくなる所と 0 に戻る所) を整列し、境で分けた区間ごとに効く範囲の番号を並べます。
        /// 範囲の番号は重ねる順 (Zone の順、その中は範囲の順) に並びます。
        /// </summary>
        private static SegmentTable BuildTable(RangeData[] ranges, bool light)
        {
            var bounds = new List<double>();
            foreach (RangeData range in ranges)
            {
                Ramp ramp = light ? range.Light : range.Visual;
                if (!double.IsInfinity(ramp.Rise0)) bounds.Add(ramp.Rise0);
                if (!double.IsInfinity(ramp.Fall1)) bounds.Add(ramp.Fall1);
            }
            bounds.Sort();
            var unique = new List<double>();
            foreach (double value in bounds)
                if (unique.Count == 0 || value > unique[unique.Count - 1]) unique.Add(value);

            int segments = unique.Count + 1;
            var start = new int[segments + 1];
            var items = new List<int>();
            for (int k = 0; k < segments; k++)
            {
                start[k] = items.Count;
                double lower = k == 0 ? double.NegativeInfinity : unique[k - 1];
                double upper = k == unique.Count ? double.PositiveInfinity : unique[k];
                for (int r = 0; r < ranges.Length; r++)
                {
                    Ramp ramp = light ? ranges[r].Light : ranges[r].Visual;
                    if (ramp.Rise0 <= lower && ramp.Fall1 >= upper) items.Add(r);
                }
            }
            start[segments] = items.Count;
            return new SegmentTable { Bounds = unique.ToArray(), Start = start, Items = items.ToArray() };
        }

        /// <summary>x 以下の境の数です (x の入る区間の番号)。</summary>
        private static int UpperBound(double[] bounds, double x)
        {
            int lo = 0, hi = bounds.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (bounds[mid] <= x) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        /// <summary>value 以上の最初の位置です。</summary>
        private static int LowerBound(double[] values, double value)
        {
            int lo = 0, hi = values.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (values[mid] < value) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private static ZoneData ToData(ResolvedZone zone)
        {
            ZoneValues v = zone.Values ?? new ZoneValues();
            var data = new ZoneData { Name = zone.Name };

            if (v.Underground.Set)
            {
                data.UndergroundMode = v.Underground.Value == ZoneSwitch.Auto ? (byte)2 : (byte)1;
                data.UndergroundValue = v.Underground.Value == ZoneSwitch.No ? 1f : 0f;
                data.UndergroundYes = v.Underground.Value == ZoneSwitch.Yes;
            }
            if (v.Platform.Set)
            {
                data.PlatformMode = v.Platform.Value == ZoneSwitch.Auto ? (byte)2 : (byte)1;
                data.PlatformValue = v.Platform.Value == ZoneSwitch.Yes ? 1f : 0f;
            }
            if (v.TunnelLighting.Set)
            {
                data.HasDark = true;
                data.DarkValue = v.TunnelLighting.Value == ZoneTunnelLighting.Dark ? 1f : 0f;
            }
            if (v.TunnelAmbient.Set)
            {
                data.HasTunnelAmbient = true;
                data.TunnelAmbient = v.TunnelAmbient.Value;
            }
            if (v.WhiteBalance.Set)
            {
                WhiteBalanceValue wb = v.WhiteBalance.Value;
                data.WbMode = wb.Mode == WhiteBalanceMode.Light ? (byte)2 : (byte)1;
                data.WbMired = ColorTemperature.ToMired(wb.Kelvin);
                // Tint を書かなかったときは、区間の外の値 (ini の RouteTint) のままにします (書かなかった項目には何もしない、と同じ扱い)。
                data.WbHasTint = wb.HasTint;
                data.WbTint = wb.Tint;
            }
            if (v.SaturationScale.Set)
            {
                data.HasSaturation = true;
                data.Saturation = v.SaturationScale.Value;
            }
            if (v.Exposure.Set)
            {
                data.HasExposure = true;
                data.Exposure = v.Exposure.Value;
            }
            if (v.FlatLight.Set)
            {
                data.HasFlat = true;
                data.Flat = v.FlatLight.Value;
            }
            if (v.StrengthScale.Set)
            {
                data.HasStrength = true;
                data.Strength = v.StrengthScale.Value;
            }
            if (v.AmbientOcclusionScale.Set)
            {
                data.HasAo = true;
                data.Ao = v.AmbientOcclusionScale.Value;
            }
            if (v.GlareScale.Set)
            {
                data.HasGlare = true;
                data.Glare = v.GlareScale.Value;
            }
            if (v.LocalLightScale.Set)
            {
                data.HasLocalLight = true;
                data.LocalLight = v.LocalLightScale.Value;
            }
            return data;
        }
    }
}
