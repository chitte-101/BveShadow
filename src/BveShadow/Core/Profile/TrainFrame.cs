using System;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 自列車の位置で画面全体に 1 つ決まる、フレームごとの値です (仕様 6.7 の 3〜11)。フレームの描き始めに 1 回だけ <see cref="Compute"/> で作り、
    /// 描画 (ShadowRenderer) へ渡します。D3D に依存しない純粋な計算で、確保しません。
    ///
    /// 路線の指定が無いとき (区間の外の値) は、今までの値と同じになります。ただし利用者が天候を選んでいるとき (Weather が route でないとき) は、
    /// 画面の天候の倍率 (コントラスト・彩度・にじみ・AO・色温度のずれ) を地下の度合い U の分だけ 1 へ戻します (仕様 6.7 の 11)。
    /// 地下には天候が届かないので、路線の指定の有無によらず戻します (半蔵門線のトンネルが晴天のときだけ暗くなっていたため)。
    /// </summary>
    public struct TrainFrame
    {
        /// <summary>地上らしさの K と C です (シェーダーで saturate(smoothstep(0.1, 0.6, SunProbe) × K + C) にします)。区間の外は 1 と 0 です。</summary>
        public float SunlitK, SunlitC;

        /// <summary>地下の度合い U です (1 − 地上らしさ)。</summary>
        public float Underground;

        /// <summary>駅らしさ S です。</summary>
        public float Station;

        /// <summary>暗さ D です (ini の TunnelLighting が dark なら 1、route なら 0、auto なら区間で混ぜた値)。</summary>
        public float Dark;

        /// <summary>暗さ D が路線の指定から来たかどうかです (ini の TunnelLighting が auto のとき)。</summary>
        public bool RouteDark;

        /// <summary>局所光のトンネルの度合いです: U × max(TunnelLights, D) (今の RenderLocalLights と同じ形)。</summary>
        public float TunnelLight;

        /// <summary>局所光 (前照灯とトンネル灯) の強さと、灯具の光り方に掛ける倍率 (区間の LocalLightScale) です。</summary>
        public float LocalLightScale;

        /// <summary>太陽の影の濃さです: Strength × (1 − S × (1 − StationShadow)) × StrengthScale。影マップを省く芯では 0 です (仕様 6.7 の 6)。</summary>
        public float ShadowStrength;

        /// <summary>AO の濃さです: AmbientOcclusion × AmbientOcclusionScale × (曇天の AO の倍率を U の分だけ戻す倍率) (仕様 6.7 の 7、11)。</summary>
        public float AoStrength;

        /// <summary>まぶしさに掛ける倍率です: GlareScale × min(1, K_U + C_U)。芯では 0 です (仕様 6.7 の 8)。</summary>
        public float GlareScale;

        /// <summary>太陽の影マップを省く「芯」に自列車がいるかどうかです (仕様 6.8)。</summary>
        public bool SunlessCore;

        /// <summary>画面全体の絵作りに渡す値です (仕様 6.7 の 10、11)。</summary>
        public ColorGradeInputs Grade;

        /// <summary>
        /// フレームごとの値を求めます。zone は自列車の距離程で重ねた区間の値 (区間の表が無いときは ZoneState.Outside(ini の RouteTemperature のミレッド, RouteTint))、
        /// probeAbove は SunProbe の判定 smoothstep(0.1, 0.6, SunProbe)、autoStation は ini の StationLength・StationFade による自動の駅の範囲の値です。
        /// </summary>
        public static TrainFrame Compute(ShadowSettings settings, in ZoneState zone, float probeAbove, float autoStation)
        {
            WeatherEffect weather = settings.WeatherEffect ?? WeatherEffect.None;
            var frame = new TrainFrame
            {
                SunlitK = zone.SunlitK,
                SunlitC = zone.SunlitC,
                SunlessCore = zone.SunlessCore,
            };

            // 3. 地下の度合い U = 1 − saturate(判定 × K_U + C_U)。4. 駅らしさ S = saturate(自動の駅の範囲 × K_S + C_S)。
            float above = zone.Above(Saturate(probeAbove));
            float underground = 1 - above;
            frame.Underground = underground;
            frame.Station = zone.Station(autoStation);

            // 5. 暗さ D: ini の TunnelLighting が dark なら 1、route なら 0、auto なら区間で混ぜた値です。
            float iniDark = BlockLightParams.IniDarkness(settings.TunnelLighting);
            frame.RouteDark = float.IsNaN(iniDark);
            frame.Dark = frame.RouteDark ? Saturate(zone.Dark) : iniDark;

            // 9. 局所光: トンネルの度合いは U × max(TunnelLights, D)、強さ全体に LocalLightScale を掛けます (掛けるのは描画側)。
            frame.TunnelLight = Math.Max(settings.TunnelLights, frame.Dark) * underground;
            frame.LocalLightScale = Saturate(zone.LocalLightScale);

            // 6. 太陽の影の濃さです。駅のホームでは StationShadow の倍率まで薄くします。芯では影マップを描かないので 0 です。
            frame.ShadowStrength = zone.SunlessCore ? 0f
                : settings.Strength * (1 - frame.Station * (1 - settings.StationShadow)) * Saturate(zone.StrengthScale);

            // 7. AO の濃さです。曇天で濃くした分は、地下の度合いの分だけ戻します (11)。
            frame.AoStrength = settings.AmbientOcclusion * Saturate(zone.AoScale) * WeatherEffect.Undo(weather.AoGain, underground);

            // 8. まぶしさです。地下と宣言した所 (K_U + C_U が 0) では出しません。
            frame.GlareScale = zone.SunlessCore ? 0f : Saturate(zone.GlareScale) * Math.Min(1f, Math.Max(0f, zone.SunlitK + zone.SunlitC));

            frame.Grade = GradeInputs(settings, in zone, weather, underground);
            return frame;
        }

        /// <summary>
        /// 画面の色と明るさです (仕様 6.7 の 10、11)。
        /// 最終の K = 1 000 000 ÷ (m(Temperature) + 天候のずれ × (1 − U) + Δ)、Δ = (m(RouteTemperature) − m(6500)) + RouteWhiteBalance × (区間のミレッド − m(RouteTemperature))。
        /// 設定の Temperature には天候のずれが入っているので、ずれ × U を引いて U の分だけ戻します。
        /// 区間が無く、天候も地上 (U = 0) なら、ColorGradeInputs.FromSettings と同じ値になります。
        /// </summary>
        private static ColorGradeInputs GradeInputs(ShadowSettings settings, in ZoneState zone, WeatherEffect weather, float underground)
        {
            float routeWhiteBalance = Saturate(settings.RouteWhiteBalance);
            float routeLight = Saturate(settings.RouteLight);
            float routeMired = ColorTemperature.ToMired(settings.RouteTemperature);

            // ColorTemperature.Combine と同じ順に足し、区間と天候の分をそのあとに足します (どちらも 0 なら 1 ビットも変わりません)。
            float mired = ColorTemperature.ToMired(settings.Temperature) + routeMired - ColorTemperature.ToMired(ColorTemperature.Neutral)
                - weather.MiredShift * underground
                + routeWhiteBalance * (zone.ScreenMired - routeMired);
            float kelvin = Math.Max(ColorTemperature.MinKelvin, Math.Min(ColorTemperature.MaxKelvin, ColorTemperature.FromMired(mired)));

            float tint = settings.Tint + settings.RouteTint + routeWhiteBalance * (zone.ScreenTint - settings.RouteTint);
            tint = Math.Max(-1f, Math.Min(1f, tint));

            float exposure = (float)Math.Pow(2.0, zone.Exposure * routeLight);
            float saturation = (1 - routeWhiteBalance * (1 - zone.Saturation)) * WeatherEffect.Undo(weather.SaturationGain, underground);
            return new ColorGradeInputs(kelvin, tint, exposure, saturation,
                WeatherEffect.Undo(weather.ContrastGain, underground),
                WeatherEffect.Undo(weather.BloomGain, underground));
        }

        private static float Saturate(float x) => x < 0 ? 0 : x > 1 ? 1 : x;
    }
}
