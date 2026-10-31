namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 自列車の距離程で重ねた区間の値です (仕様 6.5〜6.7)。フレームの描き始めに ZoneOverlay.Evaluate が埋めます。
    /// 確保しないよう構造体にしてあり、毎フレーム同じものを ref で渡して使います。
    ///
    /// Underground と Platform は、自動の判定の値 p に対して「p × K + C」の形で持ちます (地上らしさ above = 判定 × SunlitK + SunlitC、
    /// 駅らしさ S = 自動の駅の範囲 × PlatformK + PlatformC)。区間の外は K = 1、C = 0 (自動の判定のまま) です。
    /// </summary>
    public struct ZoneState
    {
        /// <summary>地上らしさの K と C です。above = saturate(smoothstep(0.1, 0.6, SunProbe) × SunlitK + SunlitC)。地下の度合いは 1 − above です。</summary>
        public float SunlitK, SunlitC;

        /// <summary>駅らしさの K と C です。S = saturate(自動の駅の範囲 × PlatformK + PlatformC)。</summary>
        public float PlatformK, PlatformC;

        /// <summary>区間の TunnelLighting で混ぜた暗さ (route 0 〜 dark 1) です。区間の外は 0 です。ini が auto のときだけ使います。</summary>
        public float Dark;

        /// <summary>区間の TunnelAmbient で混ぜた値です。TunnelAmbient を書いた Zone の重みがどこにも無ければ NaN (区間なし) です。</summary>
        public float TunnelAmbient;

        /// <summary>画面全体の色の補正 (WhiteBalance の Screen) で混ぜた色温度のミレッドと Tint です。区間の外は ini の RouteTemperature・RouteTint です。</summary>
        public float ScreenMired, ScreenTint;

        /// <summary>BVE の光の色 (WhiteBalance の Light) で混ぜた色温度のミレッドと Tint です。区間の外は ScreenMired と同じ始まりの値です。</summary>
        public float LightMired, LightTint;

        /// <summary>彩度の倍率 (SaturationScale) です (0〜1)。</summary>
        public float Saturation;

        /// <summary>画面の明るさ [EV] (Exposure) です。</summary>
        public float Exposure;

        /// <summary>BVE の光の向きを無くす割合 (FlatLight) です (0〜1)。</summary>
        public float FlatLight;

        /// <summary>好みを弱める倍率 (StrengthScale、AmbientOcclusionScale、GlareScale、LocalLightScale) です (0〜1)。</summary>
        public float StrengthScale, AoScale, GlareScale, LocalLightScale;

        /// <summary>Screen の WhiteBalance を書いた Zone の重みがあるかどうかです。</summary>
        public bool HasScreenWb;

        /// <summary>Light の WhiteBalance を書いた Zone の重みがあるかどうかです。</summary>
        public bool HasLightWb;

        /// <summary>
        /// 太陽の影マップを省く「芯」に自列車がいるかどうかです (仕様 6.8)。Underground = yes の Zone の、重みが 1 の範囲を
        /// 両端から L = max(50 m, 速さ × 1.5 秒) ずつ縮めた中にいて、それより後に書いた Zone のうち Underground を書いたものの重みが 0 のときです。
        /// </summary>
        public bool SunlessCore;

        /// <summary>路線の指定に Underground = yes の Zone が 1 つでもあるかどうかです (仕様 6.7 の 13)。</summary>
        public bool AnyUndergroundZone;

        /// <summary>区間の外の値にします。</summary>
        public void Reset(float baseMired, float baseTint, bool anyUndergroundZone)
        {
            SunlitK = 1;
            SunlitC = 0;
            PlatformK = 1;
            PlatformC = 0;
            Dark = 0;
            TunnelAmbient = float.NaN;
            ScreenMired = baseMired;
            ScreenTint = baseTint;
            LightMired = baseMired;
            LightTint = baseTint;
            Saturation = 1;
            Exposure = 0;
            FlatLight = 0;
            StrengthScale = 1;
            AoScale = 1;
            GlareScale = 1;
            LocalLightScale = 1;
            HasScreenWb = false;
            HasLightWb = false;
            SunlessCore = false;
            AnyUndergroundZone = anyUndergroundZone;
        }

        /// <summary>区間の外の値です (路線の指定が無いときにも使います)。</summary>
        public static ZoneState Outside(float baseMired, float baseTint)
        {
            var state = new ZoneState();
            state.Reset(baseMired, baseTint, false);
            return state;
        }

        /// <summary>地上らしさです。probeAbove は自動の判定 smoothstep(0.1, 0.6, SunProbe) の値です。</summary>
        public float Above(float probeAbove) => Saturate(probeAbove * SunlitK + SunlitC);

        /// <summary>駅らしさです。autoStation は ini の StationLength・StationFade による自動の駅の範囲の値です。</summary>
        public float Station(float autoStation) => Saturate(autoStation * PlatformK + PlatformC);

        internal static float Saturate(float x) => x < 0 ? 0 : x > 1 ? 1 : x;
    }

    /// <summary>
    /// 1 つのブロックの距離程で重ねた、BVE の光に使う区間の値です (仕様 6.7 の 12〜14)。光のぼかし (100 m 以上) で重ねます。
    /// BVE がブロックごとに光を設定するたびに、ZoneOverlay.EvaluateLight が埋めます。確保しないよう構造体にしてあります。
    /// </summary>
    public struct BlockLightSample
    {
        /// <summary>地上らしさの K と C です (ZoneState と同じ形)。</summary>
        public float SunlitK, SunlitC;

        /// <summary>駅らしさの K と C です。</summary>
        public float PlatformK, PlatformC;

        /// <summary>自動の駅の範囲の値です。路線の指定があればそのブロックの距離程で、無ければ自列車の値を入れます (今と同じ)。</summary>
        public float AutoStation;

        /// <summary>区間の TunnelLighting で混ぜた暗さです (ini が auto のときだけ使います)。</summary>
        public float Dark;

        /// <summary>区間の TunnelAmbient で混ぜた値です。区間なしは NaN です。</summary>
        public float TunnelAmbient;

        /// <summary>BVE の光の向きを無くす割合です。</summary>
        public float FlatLight;

        /// <summary>Light の WhiteBalance で混ぜた色温度のミレッドと Tint です。区間の外は ini の RouteTemperature・RouteTint です。</summary>
        public float LightMired, LightTint;

        /// <summary>Light の WhiteBalance を書いた Zone の重みがあるかどうかです。</summary>
        public bool HasLightWb;

        /// <summary>Underground を書いた Zone の重みがこのブロックにあるかどうかです (調査の出力に使います)。</summary>
        public bool DeclaredZone;

        /// <summary>区間の外の値にします。</summary>
        public void Reset(float baseMired, float baseTint, float autoStation)
        {
            SunlitK = 1;
            SunlitC = 0;
            PlatformK = 1;
            PlatformC = 0;
            AutoStation = autoStation;
            Dark = 0;
            TunnelAmbient = float.NaN;
            FlatLight = 0;
            LightMired = baseMired;
            LightTint = baseTint;
            HasLightWb = false;
            DeclaredZone = false;
        }

        /// <summary>
        /// 区間の外の値です。路線の指定が無いときは、autoStation に自列車の駅の度合い (今の StationFactor) を入れると、
        /// BlockLight.Compute が今の OnMapLightApplied と同じ光を作ります。
        /// </summary>
        public static BlockLightSample Outside(float autoStation, float baseMired = 0, float baseTint = 0)
        {
            var sample = new BlockLightSample();
            sample.Reset(baseMired, baseTint, autoStation);
            return sample;
        }

        /// <summary>地上らしさです。</summary>
        public float Above(float probeAbove) => ZoneState.Saturate(probeAbove * SunlitK + SunlitC);

        /// <summary>駅らしさです。</summary>
        public float Station() => ZoneState.Saturate(AutoStation * PlatformK + PlatformC);
    }
}
