using System;
using System.Collections.Generic;

namespace BveShadow.Core.Profile
{
    /// <summary>BveShadow.ini のキーの区分です。作者のファイル (路線の指定) に書いたときに、理由を添えて知らせるのに使います (仕様 10 章)。</summary>
    public enum IniKeyKind
    {
        /// <summary>重さ・装置です。利用者の PC に合わせて利用者が決めます。</summary>
        Heavy,

        /// <summary>好みです。作者は Zone の倍率 (1 以下) と路線の見え方の値で寄与します。</summary>
        Taste,

        /// <summary>天候と太陽です。利用者が選びます。v1 では作者は書けません。</summary>
        Weather,

        /// <summary>太陽の向きを決める路線の事実です (緯度、経度、北の向き、標準時)。作者は Sun{ … } で書きます。</summary>
        RouteFactSun,

        /// <summary>ini の形の路線の色です。作者は Zone の WhiteBalance で書きます。</summary>
        RouteColor,

        /// <summary>操作と調査です。利用者と開発のためのものです。</summary>
        Control,

        /// <summary>Zone の中に同じ名前で書けるキーです (TunnelLighting と TunnelAmbient)。</summary>
        ZoneAllowed,
    }

    /// <summary>BveShadow.ini の 1 つのキーです。</summary>
    public sealed class IniKeyInfo
    {
        public IniKeyInfo(string name, IniKeyKind kind, string hint, string vehicleHint = null)
        {
            Name = name;
            Kind = kind;
            Hint = hint;
            VehicleHint = vehicleHint;
        }

        /// <summary>キーの名前です (BveShadow.ini に書く綴り)。</summary>
        public string Name { get; }

        public IniKeyKind Kind { get; }

        /// <summary>作者が代わりに使える書き方です。無ければ null です。</summary>
        public string Hint { get; }

        /// <summary>
        /// 車両の指定 (BveShadow.Vehicle.txt など) で代わりに使う語です (車両の仕様 11.3)。無ければ null です。
        /// 前照灯の形と自車の寸法は、路線の指定では利用者の好みですが、車両の指定では車両の事実として書けます。
        /// </summary>
        public string VehicleHint { get; }

        /// <summary>
        /// 車両の指定のファイルにこのキーを書いたときの知らせの文言です。
        /// 車両の指定に対応する語があればそれを知らせ (「『HeadlightHeight』は BveShadow.ini のキーです。車両の指定では Lamp の Position (と Mirror) で書きます。」)、
        /// 無ければ路線の指定と同じ区分の文言にします。路線の作者向けの添え書き (Zone の倍率など) は車両の指定では使えないので外します。
        /// </summary>
        public string VehicleMessage
        {
            get
            {
                if (VehicleHint != null) return $"『{Name}』は BveShadow.ini のキーです。{VehicleHint}";
                string message = AuthorMessage;
                if (Hint != null && message.EndsWith(Hint, StringComparison.Ordinal))
                {
                    message = message.Substring(0, message.Length - Hint.Length);
                    if (message.IndexOf("書けません", StringComparison.Ordinal) < 0) message += "車両の指定には書けません。";
                }
                return message;
            }
        }

        /// <summary>
        /// 作者のファイルにこのキーを書いたときの知らせの文言です。
        /// 例: 「『Strength』は利用者が BveShadow.ini で決める好みの項目です。作者は Zone の StrengthScale (0〜1) で弱められます。」
        /// </summary>
        public string AuthorMessage
        {
            get
            {
                string reason;
                switch (Kind)
                {
                    case IniKeyKind.Heavy:
                        reason = $"『{Name}』は重さと装置の項目です。利用者が PC に合わせて BveShadow.ini で決めるので、作者のファイルには書けません。";
                        break;
                    case IniKeyKind.Taste:
                        reason = $"『{Name}』は利用者が BveShadow.ini で決める好みの項目です。";
                        if (Hint is null) reason += "作者のファイルには書けません。";
                        break;
                    case IniKeyKind.Weather:
                        reason = $"『{Name}』は利用者が BveShadow.ini で選ぶ天候と太陽の項目です。v1 では作者は天候を書けません。";
                        break;
                    case IniKeyKind.RouteFactSun:
                        reason = $"『{Name}』は BveShadow.ini のキーです。";
                        break;
                    case IniKeyKind.RouteColor:
                        reason = $"『{Name}』は BveShadow.ini の形の路線の色です。作者は Zone の WhiteBalance で書きます。";
                        break;
                    case IniKeyKind.ZoneAllowed:
                        reason = $"『{Name}』は Zone の中に書きます。利用者が BveShadow.ini で auto にしているときだけ効きます。";
                        break;
                    default:
                        reason = $"『{Name}』は利用者と開発のための操作・調査の項目です。作者のファイルには書けません。";
                        break;
                }
                return Hint is null ? reason : reason + Hint;
            }
        }
    }

    /// <summary>
    /// BveShadow.ini のすべてのキーの表です。路線の指定のファイルに ini のキーを書いたとき、「知らない指定」とはせず、
    /// 区分ごとの理由を添えて警告するのに使います (仕様 10 章)。車両の指定のファイルに書いたときは、対応する車両の語を添えます (VehicleMessage、車両の仕様 11.3)。
    /// ShadowSettings.Apply にキーを足したら、ここにも足してください (試験で確かめます)。
    /// </summary>
    public static class IniKeyCatalog
    {
        private const string Glare = "作者は Zone の GlareScale (0〜1) で弱められます。";
        private const string LocalLight = "作者は Zone の LocalLightScale (0〜1) で弱められます。";
        private const string Station = "駅のホームの範囲は、作者が Zone の Platform と Stations で書きます。";
        private const string Underground = "地下かどうかは、作者が Zone の Underground で書きます。";
        private const string Lamp = "照明器具は、作者が Structure の LightSource で書きます。";

        // 車両の指定に書いたときの、対応する車両の語です (車両の仕様 11.3)。
        private const string VehiclePosition = "車両の指定では Lamp の Position (と Mirror) で書きます。";
        private const string VehicleBeam = "車両の指定では HighBeam{} と LowBeam{} の Angle・Range で書きます。";
        private const string VehicleColor = "車両の指定では Lamp の Color で書きます。";
        private const string VehicleCar = "車両の指定では Car の EyeToFront・Width・Height・Length で書きます。";

        private static readonly IniKeyInfo[] Keys =
        {
            // 重さ・装置
            Heavy("Quality"),
            Heavy("Resolution"),
            Heavy("Cascades"),
            Heavy("CascadeUpdateInterval"),
            Heavy("ReceiverMinPixels"),
            Heavy("StaticShadowCache"),
            Heavy("StaticCacheMargin"),
            Heavy("FarShadow"),
            Heavy("FarShadowMax"),
            Heavy("FarResolution"),
            Heavy("FarCacheMargin"),
            Heavy("ReceiverBatchDistance"),
            Heavy("Softness"),
            Heavy("DepthBiasTexels"),
            Heavy("DepthBias"),
            Heavy("NormalOffset"),
            Heavy("NearExtension"),
            Heavy("CasterBackDistance"),
            Heavy("CasterMaxHeight"),
            Heavy("FadeRange"),
            Heavy("ReceiverDepthBias"),
            Heavy("ReceiverSlopeBias"),
            Heavy("AlphaThreshold"),
            Heavy("ReceiverAlpha"),
            Heavy("CascadeBlend"),
            Heavy("CutoutShadow"),
            Heavy("CutoutEdge"),
            Heavy("TransparentOrder"),
            Heavy("ShadowNormals"),
            Heavy("CutoutRender", "抜き方をストラクチャーごとに決めるなら、作者は Structure の HardCutout で書きます。"),
            Heavy("CutoutRenderAlpha"),
            Heavy("CutoutBleed"),
            Heavy("CastFromTranslucent"),
            Heavy("AoRadius"),
            Heavy("AoDistance"),
            Heavy("AoGuardBand"),
            Heavy("LocalLights"),
            Heavy("LocalLightCount"),
            Heavy("LocalLightDistance"),
            Heavy("LocalLightRange"),
            Heavy("Bloom"),
            Heavy("BloomSize"),
            Heavy("ShadowBackDistance"),

            // 好み
            Taste("Preset"),
            Taste("GlarePreset"),
            Taste("Intensity"),
            Taste("Strength", "作者は Zone の StrengthScale (0〜1) で弱められます。"),
            Taste("Darkness"),
            Taste("AmbientDarkness"),
            Taste("MinBrightness"),
            Taste("ShadowTint"),
            Taste("Relight"),
            Taste("MinSunShare"),
            Taste("MinSunElevation"),
            Taste("SignalReceivesShadow"),
            Taste("SignalRange"),
            Taste("OwnTrainShadow"),
            VehicleFact("OwnTrainLength", VehicleCar),
            VehicleFact("OwnTrainWidth", VehicleCar),
            VehicleFact("OwnTrainHeight", VehicleCar),
            VehicleFact("OwnTrainNose", VehicleCar),
            Taste("CabIlluminanceDark", Underground),
            Taste("UseCabIlluminance", Underground),
            Taste("CoveredFollow", Underground),
            Taste("CoveredShadow", Underground),
            Taste("SkyCover", Underground),
            Taste("CabShadow", "暗い区間の運転台は、作者がマップの CabIlluminance で書きます (CabShadow = routefirst ならその値が勝ちます)。"),
            Taste("CabShadowDim"),
            Taste("GlowKeepsLight", Lamp),
            Taste("GlowThreshold", Lamp),
            Taste("GlassShadow"),
            Taste("AmbientOcclusion", "作者は Zone の AmbientOcclusionScale (0〜1) で弱められます。"),
            Taste("AoSunlit"),
            Taste("Contrast"),
            Taste("Temperature", "路線の色は、作者が Zone の WhiteBalance で書きます。"),
            Taste("Tint", "路線の色は、作者が Zone の WhiteBalance で書きます。"),
            Taste("WhitePreserve"),
            Taste("Brightness", "画面の明るさは、作者が Zone の Exposure で書きます。"),
            Taste("Saturation", "作者は Zone の SaturationScale (0〜1) で弱められます。"),
            Taste("Lift"),
            Taste("WarmCool", "路線の色は、作者が Zone の WhiteBalance で書きます。"),
            Taste("Vignette"),
            Taste("BloomThreshold"),
            Taste("ShadowCrush"),
            Taste("GlareCrush"),
            Taste("GlareContrast"),
            Taste("SunWarmth"),
            Taste("WhiteoutSpread", Glare),
            Taste("HighlightKnee"),
            Taste("SunGlare", Glare),
            Taste("SunDisc", Glare),
            Taste("SunDiscSize", Glare),
            Taste("SunHalo", Glare),
            Taste("SunHaloSize", Glare),
            Taste("Whiteout", Glare),
            Taste("WhiteoutAngle", Glare),
            Taste("WhiteoutColor", Glare),
            Taste("LensFlare", Glare),
            Taste("LensFlareAngle", Glare),
            Taste("Twinkle", Glare),
            Taste("StarRays", Glare),
            Taste("StarIntensity", Glare),
            Taste("StarLength", Glare),
            Taste("StarSharpness", Glare),
            Taste("StarAspect", Glare),
            Taste("NightThreshold", "BveShadow.ini の NightThreshold は BVE の光の明るさ (0〜2) で、RailSim の NightThreshold (太陽の高さ) とは意味が違います。"),
            Taste("TunnelLights", LocalLight),
            Taste("LocalLightIntensity", LocalLight),
            Taste("Headlight", LocalLight),
            Taste("HeadlightIntensity", LocalLight),
            VehicleFact("HeadlightRange", VehicleBeam),
            VehicleFact("HeadlightAngle", VehicleBeam),
            VehicleFact("HeadlightHeight", VehiclePosition),
            VehicleFact("HeadlightSpacing", VehiclePosition),
            Taste("HeadlightShadow"),
            VehicleFact("HeadlightBeam", VehicleBeam),
            VehicleFact("HeadlightColor", VehicleColor),
            Taste("FakeShadows"),
            Taste("RouteLightFollowsTrack"),
            Taste("FlatLightSun"),
            Taste("ClearSky"),
            Taste("FlatLightSunShare"),
            Taste("StationShadow", Station),
            Taste("TunnelStations", Station),
            Taste("StationLength", Station),
            Taste("StationFade", Station),

            // 天候と太陽
            Weather("Weather"),
            Weather("SunSeason"),
            Weather("DayCycle"),
            Weather("CabDayCycle"),
            Weather("SunClock"),
            Weather("SunTimeOffset"),
            Weather("LightOverride"),
            Weather("LightPitch"),
            Weather("LightYaw"),
            Weather("SunNorthMode"),
            Weather("SunNorthTrim"),

            // 太陽の向きを決める路線の事実 (作者は Sun{ … } で書く)
            new IniKeyInfo("SunLatitude", IniKeyKind.RouteFactSun, "路線の指定では Sun{ Latitude = …; } か Sun{ Point = …; } で書きます。"),
            new IniKeyInfo("SunNorth", IniKeyKind.RouteFactSun, "路線の指定では Sun{ Point = …; } (2 点以上) か Sun{ North = …; } で書きます。"),
            new IniKeyInfo("SunLongitude", IniKeyKind.RouteFactSun, "路線の指定では Sun{ Longitude = …; } か Sun{ Point = …; } で書きます。"),
            new IniKeyInfo("TimeZoneMeridian", IniKeyKind.RouteFactSun, "路線の指定では Sun{ TimeZone = …; } で書きます。"),

            // ini の形の路線の色
            new IniKeyInfo("RouteTemperature", IniKeyKind.RouteColor, null),
            new IniKeyInfo("RouteTint", IniKeyKind.RouteColor, null),

            // Zone の中に書ける
            new IniKeyInfo("TunnelLighting", IniKeyKind.ZoneAllowed, null),
            new IniKeyInfo("TunnelAmbient", IniKeyKind.ZoneAllowed, null),

            // 操作・調査
            Control("Enabled"),
            Control("Bypass"),
            Control("ToggleKey"),
            Control("WeatherKey"),
            Control("HeadlightKey"),
            Control("IniVersion"),
            Control("RouteProfile"),
            Control("RouteWhiteBalance"),
            Control("RouteLight"),
            Control("RouteProfileKey"),
            Control("RouteDebug"),
            Control("VehicleProfile"),
            Control("VehiclePanelHide"),
            Control("HeadlightControl"),
            Control("VehicleLamps"),
            Control("VehicleOrigin"),
            Control("VehicleProfileKey"),
            Control("VehicleDebug"),
            Control("VehiclePanelHideMethod"),
            Control("DebugView"),
            Control("ShowShadowMap"),
            Control("JumpTo"),
            Control("AutoRunSpeed"),
            Control("TraceFrames"),
            Control("SequenceFrames"),
            Control("SequenceFrom"),
            Control("StableAnchor"),
            Control("AutoCapture"),
            Control("MetricsIntervalSeconds"),
            Control("SpecCheck"),
        };

        private static readonly Dictionary<string, IniKeyInfo> ByName = CreateIndex();

        /// <summary>すべてのキーです。</summary>
        public static IReadOnlyList<IniKeyInfo> All => Keys;

        /// <summary>ini のキーなら真を返します。大文字と小文字は区別しません。</summary>
        public static bool TryGet(string key, out IniKeyInfo info)
        {
            if (key is null)
            {
                info = null;
                return false;
            }
            return ByName.TryGetValue(key, out info);
        }

        public static bool Contains(string key) => TryGet(key, out _);

        private static Dictionary<string, IniKeyInfo> CreateIndex()
        {
            var index = new Dictionary<string, IniKeyInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (IniKeyInfo info in Keys) index.Add(info.Name, info);
            return index;
        }

        private static IniKeyInfo Heavy(string name, string hint = null) => new IniKeyInfo(name, IniKeyKind.Heavy, hint);
        private static IniKeyInfo Taste(string name, string hint = null) => new IniKeyInfo(name, IniKeyKind.Taste, hint);
        private static IniKeyInfo Weather(string name) => new IniKeyInfo(name, IniKeyKind.Weather, null);
        private static IniKeyInfo Control(string name) => new IniKeyInfo(name, IniKeyKind.Control, null);

        /// <summary>路線の指定では好みの項目で、車両の指定では対応する車両の語で書く項目です (車両の仕様 11.3)。</summary>
        private static IniKeyInfo VehicleFact(string name, string vehicleHint) => new IniKeyInfo(name, IniKeyKind.Taste, null, vehicleHint);
    }
}
