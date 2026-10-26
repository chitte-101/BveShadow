using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace BveShadow.Core
{
    /// <summary>抜けのあるテクスチャを使った面の影の扱いです。</summary>
    public enum CutoutShadowMode
    {
        /// <summary>影を受けますが、影を落としません。板が落とす不自然な影を防ぎます。</summary>
        ReceiveOnly,

        /// <summary>影を落としますが、影を受けません。板の縞を防ぎます。</summary>
        CastOnly,

        /// <summary>影を落とし、影も受けます。</summary>
        Both,

        /// <summary>影に加わりません。</summary>
        None,
    }

    /// <summary>BveShadow.ini の設定値です。</summary>
    public sealed class ShadowSettings
    {
        public bool Enabled { get; private set; } = true;

        /// <summary>カスケード 1 枚あたりの影マップの解像度 [px] です。</summary>
        public int Resolution { get; private set; } = 2048;

        /// <summary>各カスケードが受け持つ距離の上限 [m] です。手前から順に並びます。</summary>
        public IReadOnlyList<float> CascadeDistances { get; private set; } = Array.AsReadOnly(new[] { 20f, 60f, 180f, 450f });

        public float Strength { get; private set; } = 0.9f;

        /// <summary>影の部分を、BVE の陰影よりさらに暗くする割合です。0〜1。</summary>
        public float Darkness { get; private set; } = 0.7f;

        /// <summary>光源に背を向けた面を、さらに暗くする割合です。0〜1。</summary>
        public float AmbientDarkness { get; private set; } = 0.5f;

        /// <summary>影の色味です。0 で灰色、1 に近づくほど青みがかった影になります。</summary>
        public float ShadowTint { get; private set; } = 0.25f;

        /// <summary>路線の Light 構文を無視して、太陽の向きを自分で決めるかどうかです。</summary>
        public bool LightOverride { get; private set; } = false;

        /// <summary>上書きする太陽の高さ [度] です。0 が地平線、90 が真上です。</summary>
        public float LightPitch { get; private set; } = 35f;

        /// <summary>上書きする太陽の方位 [度] です。路線の Light.Direction と同じ決めかたです。</summary>
        public float LightYaw { get; private set; } = 215f;

        /// <summary>暗くしたあとの明るさの下限です。トンネルの中などで暗くなりすぎるのを防ぎます。0〜1。</summary>
        public float MinBrightness { get; private set; } = 0.4f;
        public float Softness { get; private set; } = 1.3f;

        /// <summary>光の方向に沿った深度の許容差 [m] です。</summary>
        public float DepthBias { get; private set; } = 0.12f;

        /// <summary>受け側の点を法線方向へずらす量 [テクセル] です。</summary>
        public float NormalOffset { get; private set; } = 3f;

        /// <summary>信号機に影を受けさせるかどうかです。false にすると、現示が日陰で見づらくなるのを防げます。</summary>
        public bool SignalReceivesShadow { get; private set; } = false;

        /// <summary>自分の列車の影を、箱として影マップに描くかどうかです。BVE は自車を描かないため、そのままでは足元に影が出ません。</summary>
        public bool OwnTrainShadow { get; private set; } = true;

        /// <summary>自分の列車の箱の大きさ [m] です。</summary>
        public float OwnTrainLength { get; private set; } = 20f;
        public float OwnTrainWidth { get; private set; } = 2.9f;
        public float OwnTrainHeight { get; private set; } = 3.7f;

        /// <summary>運転台の目の位置から、車体の前端までの距離 [m] です。</summary>
        public float OwnTrainNose { get; private set; } = 1.5f;

        /// <summary>いちばん手前のカスケードを、カメラより後ろへ広げる距離 [m] です。</summary>
        public float NearExtension { get; private set; } = 12f;

        /// <summary>カスケードの範囲より光源側に含める距離 [m] です。</summary>
        public float CasterBackDistance { get; private set; } = 150f;

        /// <summary>
        /// 影を落とす物体として扱う高さの上限 [m] です。カメラより上の高さで測ります。
        /// この高さより上にしかない物体は、空や雲の板とみなして影を落とさせません。0 で制限なしです。
        /// </summary>
        public float CasterMaxHeight { get; private set; } = 0f;

        /// <summary>最後のカスケードのうち、影を薄くして消す区間の割合です。</summary>
        public float FadeRange { get; private set; } = 0.2f;

        /// <summary>影を重ねる描画で使う D3D の DEPTHBIAS 値です。</summary>
        public float ReceiverDepthBias { get; private set; } = -0.00002f;

        /// <summary>影を重ねる描画で使う D3D の SLOPESCALEDEPTHBIAS 値です。</summary>
        public float ReceiverSlopeBias { get; private set; } = -1.0f;

        public float AlphaThreshold { get; private set; } = 0.5f;

        /// <summary>抜けのあるテクスチャ (透過 PNG) を使った面の影の扱いです。</summary>
        public CutoutShadowMode CutoutShadow { get; private set; } = CutoutShadowMode.Both;
        public bool CastFromTranslucent { get; private set; } = false;

        /// <summary>調査用表示です。0 は通常、1 はカスケードと影の判定を色で、2 は光源から見えている割合だけを白黒で表示します。</summary>
        public int DebugView { get; private set; } = 0;

        /// <summary>調査用に、影マップを画面の左上に表示するかどうかです。</summary>
        public bool ShowShadowMap { get; private set; } = false;

        /// <summary>影を 180 フレーム描画したあと、調査データを diagnostics フォルダーへ 1 回保存するかどうかです。</summary>
        public bool AutoCapture { get; private set; } = true;

        /// <summary>描画処理の所要時間と件数をログへ記録する間隔 [秒] です。0 で記録しません。</summary>
        public int MetricsIntervalSeconds { get; private set; } = 10;

        public static ShadowSettings Default => new ShadowSettings();

        public static ShadowSettings Load(string path, ICollection<string> warnings)
        {
            if (!File.Exists(path)) return Default;
            try
            {
                return Parse(File.ReadAllLines(path), warnings);
            }
            catch (IOException ex)
            {
                warnings?.Add($"設定ファイルを読めないため、初期値を使います。{ex.Message}");
                return Default;
            }
            catch (UnauthorizedAccessException ex)
            {
                warnings?.Add($"設定ファイルへのアクセスが拒否されたため、初期値を使います。{ex.Message}");
                return Default;
            }
        }

        public static ShadowSettings Parse(IEnumerable<string> lines, ICollection<string> warnings)
        {
            var settings = new ShadowSettings();
            int lineNumber = 0;

            foreach (string rawLine in lines)
            {
                lineNumber++;
                string line = StripComment(rawLine).Trim();
                if (line.Length == 0 || line.StartsWith("[")) continue;

                int separator = line.IndexOf('=');
                if (separator <= 0)
                {
                    warnings?.Add($"{lineNumber} 行目: 「キー = 値」の形式ではありません。");
                    continue;
                }

                string key = line.Substring(0, separator).Trim();
                string value = line.Substring(separator + 1).Trim();

                try
                {
                    if (!settings.Apply(key, value)) warnings?.Add($"{lineNumber} 行目: 不明なキー「{key}」を無視しました。");
                }
                catch (FormatException ex)
                {
                    warnings?.Add($"{lineNumber} 行目: {key} の値「{value}」を読めません。{ex.Message}");
                }
            }

            return settings;
        }

        private bool Apply(string key, string value)
        {
            switch (key.ToLowerInvariant())
            {
                case "enabled": Enabled = ParseBool(value); return true;
                case "resolution": Resolution = Clamp(ParseInt(value), 512, 4096); return true;
                case "cascades": CascadeDistances = ParseCascades(value); return true;
                case "strength": Strength = Clamp(ParseFloat(value), 0, 1); return true;
                case "darkness": Darkness = Clamp(ParseFloat(value), 0, 1); return true;
                case "ambientdarkness": AmbientDarkness = Clamp(ParseFloat(value), 0, 1); return true;
                case "shadowtint": ShadowTint = Clamp(ParseFloat(value), 0, 1); return true;
                case "lightoverride": LightOverride = ParseBool(value); return true;
                case "lightpitch": LightPitch = Clamp(ParseFloat(value), -89, 89); return true;
                case "lightyaw": LightYaw = ParseFloat(value); return true;
                case "minbrightness": MinBrightness = Clamp(ParseFloat(value), 0, 1); return true;
                case "softness": Softness = Clamp(ParseFloat(value), 0.25f, 4); return true;
                case "depthbias": DepthBias = Clamp(ParseFloat(value), 0, 5); return true;
                case "normaloffset": NormalOffset = Clamp(ParseFloat(value), 0, 8); return true;
                case "signalreceivesshadow": SignalReceivesShadow = ParseBool(value); return true;
                case "owntrainshadow": OwnTrainShadow = ParseBool(value); return true;
                case "owntrainlength": OwnTrainLength = Clamp(ParseFloat(value), 0, 500); return true;
                case "owntrainwidth": OwnTrainWidth = Clamp(ParseFloat(value), 0, 10); return true;
                case "owntrainheight": OwnTrainHeight = Clamp(ParseFloat(value), 0, 10); return true;
                case "owntrainnose": OwnTrainNose = Clamp(ParseFloat(value), -20, 20); return true;
                case "nearextension": NearExtension = Clamp(ParseFloat(value), 0, 100); return true;
                case "casterbackdistance": CasterBackDistance = Clamp(ParseFloat(value), 0, 2000); return true;
                case "castermaxheight": CasterMaxHeight = Clamp(ParseFloat(value), 0, 1000); return true;
                case "faderange": FadeRange = Clamp(ParseFloat(value), 0, 1); return true;
                case "receiverdepthbias": ReceiverDepthBias = Clamp(ParseFloat(value), -0.01f, 0.01f); return true;
                case "receiverslopebias": ReceiverSlopeBias = Clamp(ParseFloat(value), -16, 16); return true;
                case "alphathreshold": AlphaThreshold = Clamp(ParseFloat(value), 0, 1); return true;
                case "cutoutshadow": CutoutShadow = ParseCutout(value); return true;
                case "castfromtranslucent": CastFromTranslucent = ParseBool(value); return true;
                case "debugview": DebugView = Clamp(ParseInt(value), 0, 2); return true;
                case "showshadowmap": ShowShadowMap = ParseBool(value); return true;
                case "autocapture": AutoCapture = ParseBool(value); return true;
                case "metricsintervalseconds": MetricsIntervalSeconds = Clamp(ParseInt(value), 0, 3600); return true;
                default: return false;
            }
        }

        private static IReadOnlyList<float> ParseCascades(string value)
        {
            float[] distances = value.Split(',').Select(ParseFloat).ToArray();

            if (distances.Length < 1 || distances.Length > 4) throw new FormatException("距離は 1〜4 個で指定してください。");
            if (distances[0] <= 0) throw new FormatException("距離は 0 より大きくしてください。");
            for (int i = 1; i < distances.Length; i++)
            {
                if (distances[i] <= distances[i - 1]) throw new FormatException("距離は手前から順に大きくしてください。");
            }

            return Array.AsReadOnly(distances);
        }

        private static string StripComment(string line)
        {
            int index = line.IndexOfAny(new[] { ';', '#' });
            return index < 0 ? line : line.Substring(0, index);
        }

        private static CutoutShadowMode ParseCutout(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "receive": return CutoutShadowMode.ReceiveOnly;
                case "cast": return CutoutShadowMode.CastOnly;
                case "both": return CutoutShadowMode.Both;
                case "none": return CutoutShadowMode.None;
                default: throw new FormatException("receive、cast、both、none のいずれかで指定してください。");
            }
        }

        private static bool ParseBool(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "true": case "1": case "yes": case "on": return true;
                case "false": case "0": case "no": case "off": return false;
                default: throw new FormatException("true または false で指定してください。");
            }
        }

        private static int ParseInt(string value)
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)) return result;
            throw new FormatException("整数で指定してください。");
        }

        private static float ParseFloat(string value)
        {
            if (float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float result) && !float.IsNaN(result) && !float.IsInfinity(result)) return result;
            throw new FormatException("数値で指定してください。");
        }

        private static int Clamp(int x, int min, int max) => x < min ? min : x > max ? max : x;

        private static float Clamp(float x, float min, float max) => x < min ? min : x > max ? max : x;
    }
}
