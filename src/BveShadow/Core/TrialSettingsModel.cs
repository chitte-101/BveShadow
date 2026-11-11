using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace BveShadow.Core
{
    // 試験用画面で扱う項目だけを公開します。位置変更・自動運転・調査保存は含めません。
    public sealed class TrialSetting
    {
        public readonly string Key, Label, Group, Help;
        public readonly string[] Values, Labels;
        public TrialSetting(string key, string label, string group, string help, string[] values = null, string[] labels = null)
        { Key = key; Label = label; Group = group; Help = help; Values = values; Labels = labels ?? values; }

        public string Read(ShadowSettings settings)
        {
            object value = typeof(ShadowSettings).GetProperty(Key).GetValue(settings);
            if (value is bool) return (bool)value ? "true" : "false";
            if (value is WeatherKind) return ShadowSettings.WeatherName((WeatherKind)value);
            if (Key == "CutoutShadow")
                return value.ToString() == "ReceiveOnly" ? "receive" : value.ToString() == "CastOnly" ? "cast" : value.ToString().ToLowerInvariant();
            if (value is float && float.IsNaN((float)value)) return "auto";
            return Convert.ToString(value, CultureInfo.InvariantCulture).ToLowerInvariant();
        }
        public string Display(string raw)
        {
            int index = Values == null ? -1 : Array.IndexOf(Values, raw);
            return index < 0 ? raw : Labels[index];
        }
        public string Raw(string display)
        {
            int index = Labels == null ? -1 : Array.IndexOf(Labels, display);
            return index < 0 ? display : Values[index];
        }
    }

    public static class TrialSettingsCatalog
    {
        private static TrialSetting N(string key, string label, string group, string help)
            => new TrialSetting(key, label, group, help + " iniのキー: " + key);
        private static TrialSetting C(string key, string label, string group, string[] values, string[] labels)
            => new TrialSetting(key, label, group, "候補から選んでください。iniのキー: " + key, values, labels);
        private static TrialSetting B(string key, string label, string group)
            => C(key, label, group, new[] {"false", "true"}, new[] {"無効", "有効"});

        public static readonly TrialSetting[] Items = {
            C("Quality", "影の画質", "影・画質", new[]{"low","medium","high","ultra"}, new[]{"低","中","高","最高"}),
            C("Resolution", "影マップの解像度", "影・画質", new[]{"512","1024","2048","4096"}, new[]{"512 px","1024 px","2048 px","4096 px"}),
            N("Strength", "影の濃さ", "影・画質", "0〜1で指定します。"),
            N("Darkness", "日陰の暗さ", "影・画質", "0〜1で指定します。"),
            N("AmbientDarkness", "環境光の暗さ", "影・画質", "0〜1で指定します。"),
            N("MinBrightness", "明るさの下限", "影・画質", "0〜1で指定します。"),
            N("Softness", "影のぼかし幅", "影・画質", "影の縁のぼかし幅を指定します。"),
            N("ShadowTint", "影の青み", "影・画質", "0〜1で指定します。"),
            N("AmbientOcclusion", "物陰の暗さ（AO）", "影・画質", "0〜3で指定します。0で無効になります。"),
            N("AoRadius", "AOの半径（m）", "影・画質", "AOを調べる半径です。"),
            N("AoDistance", "AOの距離（m）", "影・画質", "遠くでは徐々に薄くなります。"),
            N("ShadowBackDistance", "後方の描画距離（m）", "影・画質", "影を出す間の後方描画距離です。0 で BVE のまま (後ろは約 50 m) です。"),
            N("StationShadow", "駅での影の倍率", "影・画質", "0〜1で指定します。1で駅による低減を止めます。"),
            B("OwnTrainShadow", "自列車の影", "影・画質"),
            B("StaticShadowCache", "影マップの再利用", "影・画質"),
            C("Weather", "天候", "天候・色", new[]{"route","clear","overcast"}, new[]{"路線のまま","晴れ","曇り"}),
            C("SunSeason", "季節", "天候・色", new[]{"off","spring","summer","autumn","winter"}, new[]{"路線の光のまま","春","夏","秋","冬"}),
            B("DayCycle", "時刻による光の変化", "天候・色"),
            N("SunTimeOffset", "時刻のずれ（時間）", "天候・色", "シナリオ時刻に対するずれです。"),
            N("SunNorthTrim", "北の向きの補正（度）", "天候・色", "決まった北の向きに足します (−180〜180)。"),
            B("LightOverride", "太陽の向きを直接指定", "天候・色"),
            N("LightPitch", "太陽の高さ（度）", "天候・色", "太陽の向きを直接指定するときの値です。"),
            N("LightYaw", "太陽の方位（度）", "天候・色", "太陽の向きを直接指定するときの値です。"),
            N("Temperature", "色温度（K）", "天候・色", "2000〜20000です。6500で補正しません。"),
            N("Tint", "緑・マゼンタの補正", "天候・色", "−1〜1で指定します。"),
            N("Brightness", "明るさ", "天候・色", "1で補正しません。"),
            N("Contrast", "コントラスト", "天候・色", "1で補正しません。"),
            N("Saturation", "彩度", "天候・色", "1で補正しません。"),
            N("Bloom", "光のにじみ", "天候・色", "0で無効になります。"),
            B("SunGlare", "太陽のまぶしさ", "天候・色"),
            N("Whiteout", "逆光時の白み", "天候・色", "0で無効になります。"),
            N("LensFlare", "レンズフレア", "天候・色", "0で無効になります。"),
            B("LocalLights", "夜間照明・前照灯の光", "照明・トンネル"),
            C("Headlight", "前照灯の点灯", "照明・トンネル", new[]{"auto","on","off"}, new[]{"自動","点灯","消灯"}),
            C("HeadlightBeam", "前照灯の向き", "照明・トンネル", new[]{"high","low"}, new[]{"ハイビーム","ロービーム"}),
            C("HeadlightColor", "前照灯の色", "照明・トンネル", new[]{"auto","halogen","hid","led"}, new[]{"車両に合わせる","ハロゲン","HID","LED"}),
            N("HeadlightIntensity", "前照灯の強さ", "照明・トンネル", "光の強さの倍率です。"),
            N("HeadlightRange", "前照灯の距離（m）", "照明・トンネル", "照らす距離です。"),
            N("HeadlightAngle", "前照灯の広がり（度）", "照明・トンネル", "光の広がりの角度です。"),
            N("HeadlightHeight", "前照灯の高さ（m）", "照明・トンネル", "線路からの取り付け高さです。"),
            N("HeadlightSpacing", "前照灯の間隔（m）", "照明・トンネル", "左右の灯具の間隔です。"),
            B("HeadlightShadow", "前照灯による影", "照明・トンネル"),
            N("LocalLightIntensity", "周囲の照明の強さ", "照明・トンネル", "周囲の照明の強さの倍率です。"),
            N("LocalLightRange", "周囲の照明の範囲（m）", "照明・トンネル", "各照明が照らす範囲です。"),
            N("LocalLightCount", "周囲の照明の上限数", "照明・トンネル", "同時に扱う照明の数です。"),
            C("TunnelLighting", "トンネル内の光", "照明・トンネル", new[]{"auto","route","dark"}, new[]{"路線の指定に従う","路線のまま","暗くする"}),
            N("TunnelAmbient", "トンネル内の環境光", "照明・トンネル", "auto、または0〜1で指定します。"),
            B("TunnelStations", "駅では路線の明るさを使う", "照明・トンネル"),
            C("RouteProfile", "路線ごとの指定", "路線・描画", new[]{"on","user","off"}, new[]{"すべて使う","利用者の指定のみ","使わない"}),
            N("RouteWhiteBalance", "路線の色補正の倍率", "路線・描画", "0〜1で指定します。"),
            N("RouteLight", "路線の明るさ補正の倍率", "路線・描画", "0〜1で指定します。"),
            C("CabShadow", "運転台の明暗", "路線・描画", new[]{"route","shadow","routefirst"}, new[]{"路線のまま","影に連動","路線を優先"}),
            B("CabDayCycle", "時刻による運転台の明暗", "路線・描画"),
            C("FakeShadows", "床下などの疑似影", "路線・描画", new[]{"keep","merge","hide"}, new[]{"路線のまま","影とまとめる","非表示"}),
            C("ShadowNormals", "影に使う面の向き", "路線・描画", new[]{"auto","geometry","mesh","none"}, new[]{"自動","三角形の向き","モデルの法線","使わない"}),
            B("Relight", "面の向きによる明るさ補正", "路線・描画"),
            C("CutoutShadow", "透過物の影", "路線・描画", new[]{"both","receive","cast","none"}, new[]{"落とす・受ける","受けるのみ","落とすのみ","どちらもしない"}),
            C("CutoutRender", "透過物の縁の描き方", "路線・描画", new[]{"clip","all","bve"}, new[]{"抜きの面を硬く描く","すべて硬く描く","BVEのまま"}),
            N("CutoutRenderAlpha", "透過の境界値", "路線・描画", "0.02〜0.98で指定します。"),
            C("TransparentOrder", "半透明物の描画順", "路線・描画", new[]{"late","bve"}, new[]{"列車のあと","BVEのまま"})
        };
    }

    public sealed class TrialSettingsModel : CustomTypeDescriptor
    {
        private readonly string[] baseline;
        private readonly List<KeyValuePair<string, string>> changes = new List<KeyValuePair<string, string>>();
        private readonly Action<string, string> changed;
        public ShadowSettings Settings { get; private set; }
        private ShadowSettings unweathered;
        public TrialSettingsModel(IEnumerable<string> lines, Action<string, string> changed)
        { baseline = lines.ToArray(); Settings = ShadowSettings.Parse(baseline, null); unweathered = ShadowSettings.Parse(baseline, null, "route"); this.changed = changed; }
        public string Get(TrialSetting setting) => setting.Display(setting.Read(setting.Key == "Weather" ? Settings : unweathered));
        public void Set(TrialSetting setting, string text)
        {
            string raw = setting.Raw(text.Trim());
            if (setting.Values != null && !setting.Values.Contains(raw)) throw new ArgumentException("候補から選んでください。");
            if (setting.Values == null && !(setting.Key == "TunnelAmbient" && raw == "auto")) {
                double number;
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out number) || double.IsNaN(number) || double.IsInfinity(number))
                    throw new ArgumentException("有限の数値を入力してください。小数点には「.」を使います。");
            }
            var candidateChanges = changes.Where(x => !x.Key.Equals(setting.Key, StringComparison.OrdinalIgnoreCase)).ToList();
            candidateChanges.Add(new KeyValuePair<string, string>(setting.Key, raw));
            var oldWarnings = new List<string>();
            ShadowSettings.Parse(baseline, oldWarnings);
            var warnings = new List<string>();
            ShadowSettings candidate = ShadowSettings.Parse(ShadowSettings.Overlay(baseline, candidateChanges), warnings);
            // Overlay は変えたキーの行を外して末尾に足すので、その行より後ろの警告は行番号がずれます。
            // 行番号を外してから比べ、ini に前からある警告を、変更で増えた警告と取り違えないようにします。
            string[] errors = warnings.Select(WithoutLineNumber).Except(oldWarnings.Select(WithoutLineNumber)).ToArray();
            if (errors.Length > 0) throw new ArgumentException(string.Join(Environment.NewLine, errors));
            // 選択項目にない数値が保存されるのを防ぎます（解像度など）。
            ShadowSettings baseCandidate = ShadowSettings.Parse(ShadowSettings.Overlay(baseline, candidateChanges), null, "route");
            string normalized = setting.Read(setting.Key == "Weather" ? candidate : baseCandidate);
            Settings = candidate;
            unweathered = baseCandidate;
            changes.Clear(); changes.AddRange(candidateChanges);
            changed(setting.Key, normalized);
        }
        // 設定の警告の頭の「N 行目: 」です (ShadowSettings.Parse)。
        private static readonly Regex LineNumber = new Regex(@"^\d+ 行目: ", RegexOptions.CultureInvariant);
        private static string WithoutLineNumber(string warning) => LineNumber.Replace(warning, "");
        public override PropertyDescriptorCollection GetProperties() => GetProperties(null);
        public override PropertyDescriptorCollection GetProperties(Attribute[] attributes)
            => new PropertyDescriptorCollection(TrialSettingsCatalog.Items.Select(x => new TrialProperty(x)).ToArray());
        private sealed class TrialProperty : PropertyDescriptor
        {
            private readonly TrialSetting spec;
            public TrialProperty(TrialSetting spec) : base(spec.Key, new Attribute[]{new DisplayNameAttribute(spec.Label), new CategoryAttribute(spec.Group), new DescriptionAttribute(spec.Help)}) { this.spec = spec; }
            public override Type ComponentType => typeof(TrialSettingsModel);
            public override Type PropertyType => typeof(string);
            public override bool IsReadOnly => false;
            public override TypeConverter Converter => spec.Labels == null ? base.Converter : new ChoiceConverter(spec.Labels);
            public override object GetValue(object component) => ((TrialSettingsModel)component).Get(spec);
            public override void SetValue(object component, object value) { ((TrialSettingsModel)component).Set(spec, Convert.ToString(value)); OnValueChanged(component, EventArgs.Empty); }
            public override bool CanResetValue(object component) => false;
            public override void ResetValue(object component) { }
            public override bool ShouldSerializeValue(object component) => false;
        }
        private sealed class ChoiceConverter : StringConverter
        {
            private readonly string[] labels;
            public ChoiceConverter(string[] labels) { this.labels = labels; }
            public override bool GetStandardValuesSupported(ITypeDescriptorContext context) => true;
            public override bool GetStandardValuesExclusive(ITypeDescriptorContext context) => true;
            public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext context) => new StandardValuesCollection(labels);
        }
    }
}
