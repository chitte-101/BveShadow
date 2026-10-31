using System;
using System.Collections.Generic;
using System.Globalization;
using BveShadow.Core;

namespace BveShadow
{
    /// <summary>
    /// 運転中の切り替えです。TS HUD の一時停止メニュー (BVE Visual Tool 経由) と、天候のキーから使います。
    /// 変えた値は BVE を閉じるまで保ち、設定ファイルには書きません。
    /// </summary>
    internal sealed partial class ShadowExtension
    {
        private const string HubPrefix = "bveshadow";

        private static readonly string[] QualityNames = { "low", "medium", "high", "ultra" };
        private static readonly string[] WeatherNames = { "route", "clear", "overcast" };
        private static readonly string[] TunnelNames = { "auto", "route", "dark" };

        /// <summary>路線の色補正 (RouteWhiteBalance) と明るさ補正 (RouteLight) の段階です。</summary>
        private static readonly string[] RouteStrengthLabels = { "切", "半分", "そのまま" };
        private static readonly float[] RouteStrengths = { 0f, 0.5f, 1f };
        private static readonly string[] FakeShadowNames = { "keep", "merge", "hide" };
        private static readonly string[] HeadlightColorNames = { "halogen", "hid", "led" };
        private static readonly string[] CabShadowNames = { "route", "shadow", "routefirst" };

        /// <summary>設定ファイルの行です。運転中に変えた値は、いつもこの行に重ねて読み直します。</summary>
        private IReadOnlyList<string> FileLines;

        /// <summary>設定ファイルから読んだままの値です。OFF にした項目を ON に戻すときの値に使います。</summary>
        private ShadowSettings FileSettings;

        /// <summary>運転中に変えた値 (キー → 値) です。変えた順に並べます。</summary>
        private readonly List<KeyValuePair<string, string>> RuntimeOverrides = new List<KeyValuePair<string, string>>();

        /// <summary>
        /// 次の Tick で当てる変更です。TS HUD が描画の途中で呼んでも、1 フレームの描画の途中で設定が変わらないようにします。
        /// </summary>
        private readonly Dictionary<string, string> PendingOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool? PendingEnabled;
        private bool? PendingHighBeam;
        private bool VisualToolRegistered;

        private void InitializeRuntimeControls()
        {
            FileLines = Settings.SourceLines;
            FileSettings = ShadowSettings.Parse(FileLines, null);
        }

        /// <summary>BVE Visual Tool が読み込まれていれば、一度だけ切り替えを登録します。</summary>
        private void UpdateVisualToolRegistration()
        {
            if (VisualToolRegistered || !VisualToolBridge.TryFind()) return;
            VisualToolRegistered = true;

            VisualToolBridge.RegisterToggle(HubPrefix, "BveShadow（影と光）",
                () => PendingEnabled ?? IsEnabled, value => PendingEnabled = value);
            // 天候と季節は、路線準拠 (路線のまま) が既定です。利用者が選んだときだけ効きます。メニューの先頭に並べます。
            VisualToolBridge.RegisterChoice(HubPrefix + ".weather", "天候", new[] { "路線のまま", "晴天", "曇天" },
                () => Math.Max(0, Array.IndexOf(WeatherNames, Current("Weather", ShadowSettings.WeatherName(Settings.Weather)))),
                index => Override("Weather", WeatherNames[index]));
            // 季節は路線に書かれていないので、利用者が選びます。時刻はシナリオの時刻 (SunClock) のままです。
            VisualToolBridge.RegisterChoice(HubPrefix + ".season", "季節", new[] { "路線の光のまま", "春", "夏", "秋", "冬" },
                () => Math.Max(0, Array.IndexOf(SeasonNames, Current("SunSeason", Settings.SunSeason))),
                index => Override("SunSeason", SeasonNames[index]));
            VisualToolBridge.RegisterChoice(HubPrefix + ".quality", "影の画質", new[] { "低", "中", "高", "最高" },
                () => Math.Max(0, Array.IndexOf(QualityNames, Current("Quality", Settings.Quality))),
                index => Override("Quality", QualityNames[index]));
            VisualToolBridge.RegisterToggle(HubPrefix + ".ao", "SSAO（物陰を暗く）",
                () => CurrentFloat("AmbientOcclusion", Settings.AmbientOcclusion) > 0,
                value => Override("AmbientOcclusion", value ? Restored(FileSettings.AmbientOcclusion, 2f) : 0f));
            VisualToolBridge.RegisterToggle(HubPrefix + ".lights", "夜の灯り・前照灯の光",
                () => CurrentBool("LocalLights", Settings.LocalLights), value => Override("LocalLights", value));
            VisualToolBridge.RegisterChoice(HubPrefix + ".headlight", "前照灯", new[] { "ハイビーム", "ロービーム", "消す" },
                HeadlightChoice, SelectHeadlight);
            VisualToolBridge.RegisterChoice(HubPrefix + ".headcolor", "前照灯の色", new[] { "ハロゲン", "HID", "LED" },
                () => Math.Max(0, Array.IndexOf(HeadlightColorNames, Current("HeadlightColor", Settings.HeadlightColor))),
                index => Override("HeadlightColor", HeadlightColorNames[index]));
            VisualToolBridge.RegisterToggle(HubPrefix + ".daycycle", "時刻で光と影を変える",
                () => CurrentBool("DayCycle", Settings.DayCycle), value => Override("DayCycle", value));
            VisualToolBridge.RegisterToggle(HubPrefix + ".cab", "運転台の明暗を時刻に合わせる",
                () => CurrentBool("CabDayCycle", Settings.CabDayCycle), value => Override("CabDayCycle", value));
            // 運転台がビルの陰や木漏れ日の陰に入ったときに、昼の絵を少し薄くするかです。影に連動 (shadow) が既定です。
            // 路線を優先 (routefirst) では、路線が CabIlluminance で明るさを書いた所は路線の値のままにします。
            VisualToolBridge.RegisterChoice(HubPrefix + ".cabshadow", "運転台の明暗", new[] { "路線のまま", "影に連動", "路線を優先" },
                () => Math.Max(0, Array.IndexOf(CabShadowNames, Current("CabShadow", Settings.CabShadow))),
                index => Override("CabShadow", CabShadowNames[index]));
            // auto (既定) は路線の指定 (Zone の TunnelLighting) に従い、指定が無ければ路線のままです。
            // 古いひな形の TunnelLighting = route を auto と読み替えたときも、ここは「路線の指定に従う」と表示します。
            VisualToolBridge.RegisterChoice(HubPrefix + ".tunnel", "トンネルの中の光", new[] { "路線の指定に従う", "路線のまま", "暗く（照明と前照灯）" },
                () => Math.Max(0, Array.IndexOf(TunnelNames, Current("TunnelLighting", Settings.TunnelLighting))),
                index => Override("TunnelLighting", TunnelNames[index]));
            // 路線の指定 (docs/author-syntax.md) の入り切りです。ファイルを読むかどうかは ini の RouteProfile だけで決めます。
            VisualToolBridge.RegisterToggle(HubPrefix + ".profile", "路線の指定",
                () => Current("RouteProfile", Settings.RouteProfile) != "off",
                value => Override("RouteProfile", value ? RestoredRouteProfile() : "off"));
            VisualToolBridge.RegisterChoice(HubPrefix + ".routewb", "路線の色補正", RouteStrengthLabels,
                () => RouteStrengthChoice(CurrentFloat("RouteWhiteBalance", Settings.RouteWhiteBalance)),
                index => Override("RouteWhiteBalance", RouteStrengths[index]));
            VisualToolBridge.RegisterChoice(HubPrefix + ".routelight", "路線の明るさ補正", RouteStrengthLabels,
                () => RouteStrengthChoice(CurrentFloat("RouteLight", Settings.RouteLight)),
                index => Override("RouteLight", RouteStrengths[index]));
            VisualToolBridge.RegisterToggle(HubPrefix + ".behind", "後ろの建物の影も出す",
                () => CurrentFloat("ShadowBackDistance", Settings.ShadowBackDistance) > 0,
                value => Override("ShadowBackDistance", value ? Restored(FileSettings.ShadowBackDistance, 150f) : 0f));
            VisualToolBridge.RegisterToggle(HubPrefix + ".station", "駅では影を薄く",
                () => CurrentFloat("StationShadow", Settings.StationShadow) < 0.999f,
                value => Override("StationShadow", value ? (FileSettings.StationShadow < 0.999f ? FileSettings.StationShadow : 0.5f) : 1f));
            VisualToolBridge.RegisterChoice(HubPrefix + ".fake", "床下の疑似影", new[] { "路線のまま", "影に溶かす", "消す" },
                () => Math.Max(0, Array.IndexOf(FakeShadowNames, Current("FakeShadows", Settings.FakeShadows))),
                index => Override("FakeShadows", FakeShadowNames[index]));
            VisualToolBridge.RegisterToggle(HubPrefix + ".bloom", "光のにじみ",
                () => CurrentFloat("Bloom", Settings.Bloom) > 0,
                value => Override("Bloom", value ? Restored(FileSettings.Bloom, 0.3f) : 0f));
            VisualToolBridge.RegisterToggle(HubPrefix + ".glare", "太陽のまぶしさ",
                () => CurrentBool("SunGlare", Settings.SunGlare), value => Override("SunGlare", value));

            Log.Write("BVE Visual Tool (TS HUD の一時停止メニュー) に、BveShadow の切り替えを登録しました。");
        }

        /// <summary>
        /// 季節の候補です。off は路線の光の向きのまま、ほかは季節とシナリオの時刻から太陽の位置を求めます
        /// (天候と組み合わせると、空の色・影・光の色温度がそろって変わります)。
        /// </summary>
        private static readonly string[] SeasonNames = { "off", "spring", "summer", "autumn", "winter" };

        /// <summary>路線の指定を入れ直すときの RouteProfile です。ini で off なら on、そうでなければ ini の値 (on か user) です。</summary>
        private string RestoredRouteProfile() => FileSettings.RouteProfile == "off" ? "on" : FileSettings.RouteProfile;

        /// <summary>路線の色補正・明るさ補正の値に近い段階 (切 / 半分 / そのまま) です。</summary>
        private static int RouteStrengthChoice(float value)
        {
            int best = 0;
            for (int i = 1; i < RouteStrengths.Length; i++)
                if (Math.Abs(RouteStrengths[i] - value) < Math.Abs(RouteStrengths[best] - value)) best = i;
            return best;
        }

        private bool RouteProfileKeyWasDown;

        /// <summary>
        /// 設定したキー (RouteProfileKey) で、路線の指定を入り切りします。見比べ用です。BVE の画面が手前にあるときだけ効きます。
        /// 当てるのは同じ Tick の ApplyRuntimeChanges です。
        /// </summary>
        private void UpdateRouteProfileKey()
        {
            if (Settings.RouteProfileKeyCode == 0) return;
            if (System.Windows.Forms.Form.ActiveForm is null) return;

            bool down = IsKeyDown(Settings.RouteProfileKeyCode)
                && (!Settings.RouteProfileKeyCtrl || IsKeyDown(0x11))
                && (!Settings.RouteProfileKeyShift || IsKeyDown(0x10))
                && (!Settings.RouteProfileKeyAlt || IsKeyDown(0x12));

            if (down && !RouteProfileKeyWasDown)
            {
                bool on = Current("RouteProfile", Settings.RouteProfile) == "off";
                Override("RouteProfile", on ? RestoredRouteProfile() : "off");
                Log.Write(on ? "路線の指定を入れます (RouteProfileKey)。" : "路線の指定を切ります (RouteProfileKey)。");
            }

            RouteProfileKeyWasDown = down;
        }

        private int HeadlightChoice()
        {
            if (Current("Headlight", Settings.Headlight) == "off") return 2;
            return (PendingHighBeam ?? Renderer.HighBeam) ? 0 : 1;
        }

        private void SelectHeadlight(int index)
        {
            if (index == 2)
            {
                Override("Headlight", "off");
                return;
            }
            Override("Headlight", FileSettings.Headlight == "off" ? "auto" : FileSettings.Headlight);
            PendingHighBeam = index == 0;
        }

        /// <summary>前の Tick 以降に頼まれた変更を当てます。</summary>
        private void ApplyRuntimeChanges()
        {
            DrainTrialSettings();
            if (PendingEnabled.HasValue)
            {
                if (IsEnabled != PendingEnabled.Value) Log.Write(PendingEnabled.Value ? "影を有効にしました。" : "影を無効にしました。");
                IsEnabled = PendingEnabled.Value;
                PendingEnabled = null;
            }
            if (PendingHighBeam.HasValue)
            {
                Renderer.HighBeam = PendingHighBeam.Value;
                PendingHighBeam = null;
            }
            if (PendingOverrides.Count == 0) { PublishTrialSettings(); return; }

            var changes = new List<string>();
            foreach (KeyValuePair<string, string> pair in PendingOverrides)
            {
                RuntimeOverrides.RemoveAll(e => e.Key.Equals(pair.Key, StringComparison.OrdinalIgnoreCase));
                RuntimeOverrides.Add(pair);
                changes.Add(pair.Key + " = " + pair.Value);
            }
            PendingOverrides.Clear();

            var warnings = new List<string>();
            ShadowSettings changed = ShadowSettings.Parse(ShadowSettings.Overlay(FileLines, RuntimeOverrides), warnings);
            foreach (string warning in warnings) Log.Write("運転中の切り替え: " + warning);
            Settings.CopyFrom(changed);
            // カスケードの数やぼかしの幅が変わると影マップの範囲も変わるので、取っておいた影を描き直します。
            Renderer.InvalidateCascadeCache();
            Log.Write("運転中に切り替えました: " + string.Join("、", changes));
            // 路線の指定 (RouteProfile) の入り切りです。区間の状態は設定とは別に持つので、ほかの切り替えでは消えません。
            UpdateProfileActivation();
            PublishTrialSettings();
        }

        private void Override(string key, string value) => PendingOverrides[key] = value;
        private void Override(string key, bool value) => Override(key, value ? "true" : "false");
        private void Override(string key, float value) => Override(key, value.ToString("0.###", CultureInfo.InvariantCulture));

        /// <summary>まだ当てていない変更があればその値、なければ今の値です。メニューの表示をすぐに変えるためです。</summary>
        private string Current(string key, string value)
            => PendingOverrides.TryGetValue(key, out string pending) ? pending.ToLowerInvariant() : value;

        private bool CurrentBool(string key, bool value)
            => PendingOverrides.TryGetValue(key, out string pending) ? pending == "true" : value;

        private float CurrentFloat(string key, float value)
            => PendingOverrides.TryGetValue(key, out string pending) ? float.Parse(pending, CultureInfo.InvariantCulture) : value;

        /// <summary>OFF にした項目を ON に戻すときの値です。設定ファイルで 0 なら、代わりの値にします。</summary>
        private static float Restored(float fileValue, float fallback) => fileValue > 0 ? fileValue : fallback;
    }
}
