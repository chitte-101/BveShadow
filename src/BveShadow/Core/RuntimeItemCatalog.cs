using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;

namespace BveShadow.Core
{
    /// <summary>運転中に変える項目の種類です。BVE Visual Tool の hub の種類 (toggle・choice・number・action) に当たります。</summary>
    public enum RuntimeItemKind
    {
        Toggle,
        Choice,
        Number,
        Action,
    }

    /// <summary>項目の値と ini の値の対応です。</summary>
    public enum RuntimeValueRule
    {
        /// <summary>入切は true / false、段の選択は <see cref="RuntimeItem.Values"/>、数値はそのままの値です。</summary>
        Plain,

        /// <summary>数値のキーを <see cref="RuntimeItem.OffValue"/> にすると切れる入切です (AmbientOcclusion = 0 など)。</summary>
        OffValue,

        /// <summary>路線の指定です。切ると off、入れると ini の値 (off なら on) にします。</summary>
        RouteProfile,

        /// <summary>
        /// 前照灯です。Headlight と HeadlightBeam と、運転中だけのキー HeadlightFollow (車両に合わせる) の 3 つで決めます。
        /// HeadlightBeam のハイ・ローは、車両の状態が分かる車両ではそのシナリオの間の固定、それ以外は BveShadow の切り替えです (どちらにするかは RuntimeControls が決めます)。
        /// </summary>
        Headlight,

        /// <summary>運転台の明暗です。CabDayCycle と CabShadow の 2 つで決めます。</summary>
        Cab,

        /// <summary>車両の灯火の指定です。VehicleProfile と VehiclePanelHide の 2 つで決めます (設定の設計 6.7 の表)。</summary>
        VehicleProfile,

        /// <summary>急行灯・尾灯の光です。VehicleLamps と、運転中だけのキー VehicleLampChoice (点ける) の 2 つで決めます。</summary>
        VehicleLamps,
    }

    /// <summary>項目を変えられる条件です。どれも影と光 (Enabled) がオンであることを含みます。</summary>
    public enum RuntimeCondition
    {
        None,
        Enabled,

        /// <summary>季節が「路線のまま」以外です (DayCycle は季節を選んだときだけ効きます)。</summary>
        SeasonSelected,

        /// <summary>灯りと前照灯の光 (LocalLights) がオンです。</summary>
        LocalLights,

        /// <summary>影に使う面の向き (ShadowNormals) が mesh です (AmbientDarkness は mesh のときだけ効きます)。</summary>
        MeshNormals,

        /// <summary>このシナリオで路線の指定のファイルを読んだときだけ行を出します。出しているときの条件は Enabled と同じです。</summary>
        ProfileRead,

        /// <summary>この車両に車両の灯火の指定 (プリセットを含む) があるときだけ行を出します。出しているときの条件は Enabled と同じです。</summary>
        VehicleRead,

        /// <summary>車両の灯火の指定を使っていて、その指定に急行灯か尾灯があるときだけ行を出します。出しているときの条件は LocalLights と同じです。</summary>
        VehicleLampsRead,
    }

    /// <summary>運転中に変える項目 1 つです。表は <see cref="RuntimeItemCatalog.Items"/> です。</summary>
    public sealed class RuntimeItem
    {
        /// <summary>hub に登録する id です。頭はどれも bveshadow です (終わるときに Unregister でまとめて消します)。</summary>
        public string Id { get; internal set; }
        public string Label { get; internal set; }
        public RuntimeItemKind Kind { get; internal set; }
        public RuntimeValueRule Rule { get; internal set; }

        /// <summary>表示のまとまりです (bveshadow = 影と光、lights = 前照灯と灯り)。</summary>
        public string Group { get; internal set; }

        /// <summary>0 = 基本、1 = 細かい調整、2 = 数値で調整 です。</summary>
        public int Level { get; internal set; }
        public int Order { get; internal set; }

        /// <summary>ini のキーです。2 つのキーで決める項目は代表のキー、操作は null です。</summary>
        public string Key { get; internal set; }

        /// <summary>段の選択の段の名前です。</summary>
        public string[] Steps { get; internal set; }

        /// <summary>段の選択で、段ごとに書く ini の値です (Steps と同じ数)。2 つのキーで決める項目は null です。</summary>
        public string[] Values { get; internal set; }

        /// <summary>数値の範囲と刻みです。</summary>
        public double Min { get; internal set; }
        public double Max { get; internal set; }
        public double Step { get; internal set; }

        /// <summary>数値の表示の書式です (string.Format の {0})。</summary>
        public string Format { get; internal set; }

        /// <summary>OffValue の入切で、切ったときの値と、ini でも切れていたときに入れる値です。</summary>
        public float OffValue { get; internal set; }
        public float OnFallback { get; internal set; }

        /// <summary>既定です。段の選択は段の名前、入切は「オン」か「オフ」、数値は ini に書く形の数です。</summary>
        public string Default { get; internal set; }

        public RuntimeCondition Condition { get; internal set; }

        /// <summary>説明です。保存の文 (BVE を閉じると元に戻ります。) は hub が足します (操作の項目には足しません)。</summary>
        public string Help { get; internal set; }
    }

    /// <summary>hub の組 (細かい調整の中のページ) です。</summary>
    public sealed class RuntimeGroup
    {
        public RuntimeGroup(string id, string label, int order)
        {
            Id = id;
            Label = label;
            Order = order;
        }

        public string Id { get; }
        public string Label { get; }
        public int Order { get; }
    }

    /// <summary>
    /// BVE Visual Tool の一時停止の画面と TS HUD のメニューに出す、BveShadow の項目の表です。
    /// 表示名・段・ini の値・範囲・刻み・条件をここに置き、RuntimeControls はこの表から hub に登録します。
    /// 値の読み書きは、キー → 値 (小文字の ini の値) を返す関数を通すので、BVE が無くても試験できます。
    /// 変えた値は BVE を閉じるまで保ち、設定ファイルには書きません。
    /// </summary>
    public static class RuntimeItemCatalog
    {
        public const string Prefix = "bveshadow";
        public const string ShadowGroup = "bveshadow";
        public const string LightsGroup = "lights";
        public const string ShadowGroupLabel = "影と光";
        public const string LightsGroupLabel = "前照灯と灯り";
        public const int ShadowGroupOrder = 40;
        public const int LightsGroupOrder = 50;

        /// <summary>
        /// hub に登録する組です (RuntimeControls.RegisterVisualToolItems が、この順に RegisterGroup します)。
        /// 並びの順は、BVE Visual Tool の組のモーションブラー (30) と音量 (60) の間です。組の id は古い hub も知っている bveshadow と lights のままにします。
        /// </summary>
        public static readonly RuntimeGroup[] Groups =
        {
            new RuntimeGroup(ShadowGroup, ShadowGroupLabel, ShadowGroupOrder),
            new RuntimeGroup(LightsGroup, LightsGroupLabel, LightsGroupOrder),
        };

        /// <summary>
        /// 運転中に変えると、取っておいた影マップを描き直すキーです。影マップの範囲・解像度・描く物・ずらし方を変えるキーで、
        /// Quality と、Quality がまとめて決めるキー (ShadowSettings.QualityKeys) と、遠景の影マップのキー (Far で始まるもの) を含みます。
        /// 抜けのある絵の描かせ方 (CutoutRender・CutoutRenderAlpha) は、記録する AlphaRef (影を抜く境目) を変え、後ろの描画距離 (ShadowBackDistance) は、
        /// BVE が描く物 (影の元) を変えるので、これらも含みます。
        /// 色温度や前照灯の色のような、影マップに関わらないキーでは描き直しません (TS HUD で ←→ を押し続けても、遠くの影が描き直されないようにするため)。
        /// </summary>
        public static readonly string[] ShadowMapKeys =
        {
            "CutoutRender", "CutoutRenderAlpha", "ShadowBackDistance",
            "Quality", "Resolution", "Cascades", "CascadeUpdateInterval", "ReceiverMinPixels", "AoDistance", "StaticCacheMargin", "ReceiverBatchDistance",
            "Softness", "DepthBiasTexels", "NormalOffset", "CasterBackDistance", "CasterMaxHeight",
            "OwnTrainShadow", "OwnTrainLength", "OwnTrainWidth", "OwnTrainHeight", "OwnTrainNose",
            "AlphaThreshold", "CutoutShadow", "CastFromTranslucent", "StaticShadowCache",
            "FarShadow", "FarShadowMax", "FarResolution", "FarCacheMargin",
        };

        private static readonly HashSet<string> ShadowMapKeySet = new HashSet<string>(ShadowMapKeys, StringComparer.OrdinalIgnoreCase);

        /// <summary>影マップを描き直すキー (<see cref="ShadowMapKeys"/>) かどうかです。大文字と小文字は区別しません。</summary>
        public static bool TouchesShadowMap(string key) => key != null && ShadowMapKeySet.Contains(key);

        /// <summary>変えたキーのどれかが、影マップを描き直すキー (<see cref="ShadowMapKeys"/>) かどうかです。</summary>
        public static bool TouchesShadowMaps(IEnumerable<string> keys)
        {
            if (keys == null) return false;
            foreach (string key in keys)
                if (TouchesShadowMap(key)) return true;
            return false;
        }

        /// <summary>
        /// 運転中に変えると、影を落とす光の向きが跳ぶキーです (季節・時刻のずれ・太陽の位置を決めるキー、設定した向きの太陽、曇りで光を真上へ寄せる天候、
        /// 路線の光の扱い)。手前のカスケードは光が動いたフレームで描き直されますが、遠景の影マップは描き直しに数十フレームかかり、その間は前の向きの
        /// 影が出たままになって、描き終えたフレームで向きが跳びます。これらのキーを変えたときは遠景の影マップを捨て、描き上がってから少しずつ濃くします
        /// (ShadowRenderer.DropFarShadows)。取っておいた手前の影は捨てません。時刻による変化の入り切り (DayCycle) は向きを変えないので含みません。
        /// </summary>
        public static readonly string[] LightDirectionKeys =
        {
            "SunSeason", "SunClock", "SunTimeOffset", "SunLatitude", "SunLongitude", "TimeZoneMeridian", "SunNorth", "SunNorthMode", "SunNorthTrim",
            "LightOverride", "LightPitch", "LightYaw", "Weather", "RouteLightFollowsTrack", "FlatLightSun",
        };

        private static readonly HashSet<string> LightDirectionKeySet = new HashSet<string>(LightDirectionKeys, StringComparer.OrdinalIgnoreCase);

        /// <summary>影を落とす光の向きが跳ぶキー (<see cref="LightDirectionKeys"/>) かどうかです。大文字と小文字は区別しません。</summary>
        public static bool TouchesLightDirection(string key) => key != null && LightDirectionKeySet.Contains(key);

        /// <summary>変えたキーのどれかが、影を落とす光の向きが跳ぶキー (<see cref="LightDirectionKeys"/>) かどうかです。</summary>
        public static bool TouchesLightDirection(IEnumerable<string> keys)
        {
            if (keys == null) return false;
            foreach (string key in keys)
                if (TouchesLightDirection(key)) return true;
            return false;
        }

        /// <summary>値を持つ項目は、どれも BVE を閉じると ini の値に戻ります。</summary>
        public const string Persist = "session";

        /// <summary>
        /// hub に渡す保存の種類です。値を持つ項目は session (説明に「BVE を閉じると元に戻ります。」が付きます) です。
        /// 「設定ファイルの値に戻す」は ini の値に戻す操作で、BVE を閉じても取り消されないので、保存の文を付けません ("")。
        /// </summary>
        public static string PersistOf(RuntimeItem item)
            => item.Kind == RuntimeItemKind.Action ? "" : Persist;

        public const int LevelBasic = 0;
        public const int LevelDetail = 1;
        public const int LevelNumbers = 2;

        public const string EnabledId = Prefix;
        public const string ProfileId = Prefix + ".profile";
        public const string ResetId = Prefix + ".reset";
        public const string HeadlightId = Prefix + ".headlight";
        public const string MarkerId = Prefix + ".marker";
        public const string VehicleId = Prefix + ".vehicle";

        /// <summary>
        /// 「設定ファイルの値に戻す」の項目名です。BveShadow.ini が無いとき (BveShadow.dll だけを入れたとき) は、戻す先が初期値なので「初期値に戻す」にします。
        /// ini があるかどうかは BVE を起動している間は変わらないので、登録するときに 1 回だけ選びます。
        /// </summary>
        public static string ResetLabel(bool hasIni) => hasIni ? "設定ファイルの値に戻す" : "初期値に戻す";

        /// <summary>「設定ファイルの値に戻す」の説明です。BveShadow.ini が無いときは、初期値に戻すことを書きます。</summary>
        public static string ResetHelp(bool hasIni)
            => hasIni ? "BveShadow.ini の値に戻します。前照灯と灯りの項目も戻ります。"
                      : "BveShadow.ini が無いので、初期値に戻します。前照灯と灯りの項目も戻ります。";

        /// <summary>
        /// 「ログを保存」の id です。BveShadow.ini が無いときは BveShadow.log を書かずに持つので (dropin-and-merge A4)、不具合を知らせるときに
        /// この操作で書きます。RuntimeControls は、ログをファイルに書いている間はこの行を隠します (SetCondition)。
        /// </summary>
        public const string SaveLogId = Prefix + ".savelog";

        /// <summary>BveShadow.ini が無いときに、読み込みのログに書く文です。</summary>
        public const string MissingIniLine = "設定ファイル (BveShadow.ini) が無いので、初期値で動きます。";

        public const string On = "オン";
        public const string Off = "オフ";

        /// <summary>路線の指定の行を隠すときの理由です。行は出ませんが、hub に渡す文として持ちます。</summary>
        public const string ProfileUnreadReason = "このシナリオでは路線の指定を読んでいません。";

        /// <summary>車両の灯火の指定の行を隠すときの理由です。</summary>
        public const string VehicleUnreadReason = "この車両には車両の灯火の指定がありません。";

        /// <summary>急行灯・尾灯の光の行を隠すときの理由です。</summary>
        public const string VehicleLampsUnreadReason = "この車両の指定には急行灯と尾灯がありません。";

        /// <summary>
        /// 前照灯の「車両に合わせる」を表す、運転中だけのキーです (ini には書きません)。true なら車両の状態に従い、false ならハイかローを選んでいます。
        /// 設定ファイルの値としては、HeadlightControl が bveshadow でなければ true です。
        /// </summary>
        public const string HeadlightFollowKey = "HeadlightFollow";

        /// <summary>急行灯・尾灯の光の「点ける」(on) と「車両に合わせる」(vehicle) を表す、運転中だけのキーです (ini には書きません)。設定ファイルの値としては vehicle です。</summary>
        public const string VehicleLampChoiceKey = "VehicleLampChoice";

        /// <summary>ini のキーではなく、運転中にだけ持つ値のキーかどうかです。RuntimeControls が受け持ち、設定の行には重ねません。</summary>
        public static bool IsRuntimeKey(string key) => key == HeadlightFollowKey || key == VehicleLampChoiceKey;

        /// <summary>シナリオ (車両) ごとに、行を出すか隠すかが変わる条件かどうかです。RuntimeControls がシナリオごとに条件を渡し直します。</summary>
        public static bool IsSessionRow(RuntimeCondition condition)
            => condition == RuntimeCondition.ProfileRead || condition == RuntimeCondition.VehicleRead || condition == RuntimeCondition.VehicleLampsRead;

        public const string SunNorthTrimKey = "SunNorthTrim";
        public const string SunNorthTrimId = Prefix + ".num.sunnorthtrim";

        /// <summary>北の向きの補正の説明です (北の決め方がまだ分からないとき)。</summary>
        public const string SunNorthTrimBaseHelp = "北の向きを回して直します (−180〜180 度、ini の SunNorthTrim)。";

        /// <summary>
        /// 北の向きの補正の説明に、今の北の決め方 (路線の指定、推定、ini、従来) を入れたものです。決め方はシナリオごとに決まります。
        /// source が null なら決め方を書きません。legacy が真 (今までの式で描いている) なら、補正が効かないことを書きます。
        /// </summary>
        public static string SunNorthTrimHelp(string source, bool legacy)
        {
            if (legacy) return "今は北を従来の決め方で決めているので、効きません。";
            if (string.IsNullOrEmpty(source)) return SunNorthTrimBaseHelp;
            return "北の向きを回して直します。今の北: " + source + " (ini の SunNorthTrim)。";
        }

        private static readonly string[] RouteStrengthSteps = { "使わない", "半分", "使う" };
        private static readonly string[] RouteStrengthValues = { "0", "0.5", "1" };
        private static readonly string[] SeasonValues = { "off", "spring", "summer", "autumn", "winter" };

        public static readonly RuntimeItem[] Items =
        {
            // ---- 基本 (影と光) ----
            Toggle(ShadowGroup, LevelBasic, 10, EnabledId, "影と光", "Enabled", On, RuntimeCondition.None,
                "BveShadow の影と光を使います。"),
            Choice(ShadowGroup, LevelBasic, 20, Prefix + ".weather", "天候", "Weather",
                new[] { "路線のまま", "晴れ", "曇り" }, new[] { "route", "clear", "overcast" }, "路線のまま", RuntimeCondition.Enabled,
                "晴れと曇りでは、影の濃さと光の色を天候に合わせます。"),
            Choice(ShadowGroup, LevelBasic, 30, Prefix + ".season", "季節", "SunSeason",
                new[] { "路線のまま", "春", "夏", "秋", "冬" }, SeasonValues, "路線のまま", RuntimeCondition.Enabled,
                "季節とシナリオの時刻から、太陽の高さと向きを決めます。"),
            Choice(ShadowGroup, LevelBasic, 40, Prefix + ".quality", "影の画質", "Quality",
                new[] { "低", "中", "高", "最高" }, new[] { "low", "medium", "high", "ultra" }, "中", RuntimeCondition.Enabled,
                "高いほど近くの影が細かく、小さな物まで影が付き、重くなります。どの段も描画距離まで影を出します。"),

            // ---- 基本 (前照灯と灯り) ----
            // 「車両に合わせる」は車両の状態 (ATS のパネルの値など) に従います。状態の分からない車両では、今のビームのままです (車両の仕様 9.4)。
            // ハイビームとロービームは、車両に従う車両ではそのシナリオの間の固定、それ以外の車両では BveShadow の切り替えです。
            Special(RuntimeItemKind.Choice, RuntimeValueRule.Headlight, LightsGroup, LevelBasic, 10, HeadlightId, "前照灯", "Headlight",
                new[] { "車両に合わせる", "ハイビーム", "ロービーム", "消す" }, "車両に合わせる", RuntimeCondition.LocalLights,
                "車両に合わせると車両の ATS の切り替えに従い、その間は Ctrl+H が効きません。"),

            // ---- 細かい調整 > 影と光 ----
            Switch(ShadowGroup, 110, Prefix + ".ao", "物陰を暗くする", "AmbientOcclusion", 0f, 2f,
                "物の隅や根元、軒下をやわらかく暗くします (AO)。"),
            Switch(ShadowGroup, 120, Prefix + ".behind", "後ろの建物の影も出す", "ShadowBackDistance", 0f, 150f,
                "少し重くなります。"),
            Choice(ShadowGroup, LevelDetail, 125, Prefix + ".far", "遠くの影", "FarShadow",
                new[] { "描画距離まで", "出さない" }, new[] { "auto", "off" }, "描画距離まで", RuntimeCondition.Enabled,
                "近くの影の先も、描画距離まで影を出します。出さないと少し軽くなります。"),
            Switch(ShadowGroup, 130, Prefix + ".station", "駅では影を薄くする", "StationShadow", 1f, 0.5f,
                "屋根のある駅が暗くなりすぎないよう、ホームでは影を薄くします。"),
            Choice(ShadowGroup, LevelDetail, 140, Prefix + ".fake", "床下の疑似影", "FakeShadows",
                new[] { "路線のまま", "影とまとめる", "消す" }, new[] { "keep", "merge", "hide" }, "影とまとめる", RuntimeCondition.Enabled,
                "床下などに置かれた黒い板の影を、どう描くかです。"),
            Toggle(ShadowGroup, LevelDetail, 150, Prefix + ".daycycle", "時刻で光と影を変える", "DayCycle", On, RuntimeCondition.SeasonSelected,
                "太陽の高さに合わせて、光の向き・色・強さと空の色を変えます。"),
            Switch(ShadowGroup, 160, Prefix + ".bloom", "光のにじみ", "Bloom", 0f, 0.3f,
                "明るい所や灯りの光を、周りへにじませます。"),
            Toggle(ShadowGroup, LevelDetail, 170, Prefix + ".glare", "太陽のまぶしさ", "SunGlare", On, RuntimeCondition.Enabled,
                "太陽の方を向いたときのまぶしさを出します。"),
            Choice(ShadowGroup, LevelDetail, 180, Prefix + ".tunnel", "トンネルの中", "TunnelLighting",
                new[] { "自動", "路線のまま", "暗くする" }, new[] { "auto", "route", "dark" }, "自動", RuntimeCondition.Enabled,
                "自動は、路線の指定があれば従い、無ければ路線のままにします。"),
            Special(RuntimeItemKind.Choice, RuntimeValueRule.Cab, ShadowGroup, LevelDetail, 190, Prefix + ".cab", "運転台の明暗", "CabShadow",
                new[] { "路線のまま", "時刻に合わせる", "日陰に合わせる", "時刻と日陰に合わせる" }, "時刻と日陰に合わせる", RuntimeCondition.Enabled,
                "運転台の絵の明暗を、時刻と日陰に合わせて変えるかです。"),
            Special(RuntimeItemKind.Toggle, RuntimeValueRule.RouteProfile, ShadowGroup, LevelDetail, 200, ProfileId, "路線の指定", "RouteProfile",
                null, On, RuntimeCondition.ProfileRead,
                "路線ごとの影と光の指定 (地下・駅・トンネル灯など) を使います。"),
            Choice(ShadowGroup, LevelDetail, 210, Prefix + ".routewb", "路線の色補正", "RouteWhiteBalance",
                RouteStrengthSteps, RouteStrengthValues, "使う", RuntimeCondition.Enabled,
                "路線の指定にある色の補正を、どれだけ効かせるかです。"),
            Choice(ShadowGroup, LevelDetail, 220, Prefix + ".routelight", "路線の明るさ補正", "RouteLight",
                RouteStrengthSteps, RouteStrengthValues, "使う", RuntimeCondition.Enabled,
                "路線の指定にある明るさの補正を、どれだけ効かせるかです。"),
            Special(RuntimeItemKind.Action, RuntimeValueRule.Plain, ShadowGroup, LevelDetail, 900, ResetId, ResetLabel(true), null,
                null, null, RuntimeCondition.None,
                ResetHelp(true)),
            // ログを書かずに持っているとき (BveShadow.ini が無いとき) だけ出します。出すか隠すかは RuntimeControls が決めます。
            Special(RuntimeItemKind.Action, RuntimeValueRule.Plain, ShadowGroup, LevelDetail, 910, SaveLogId, "ログを保存", null,
                null, null, RuntimeCondition.None,
                "BveShadow.dll と同じ所に BveShadow.log を書き、このあとも書き足します。"),

            // ---- 細かい調整 > 前照灯と灯り ----
            Toggle(LightsGroup, LevelDetail, 110, Prefix + ".lights", "灯りと前照灯の光", "LocalLights", On, RuntimeCondition.Enabled,
                "切ると前照灯と急行灯も光りません。昼のトンネルでも使います。"),
            // 「車両に合わせる」は HeadlightColor = auto です (車両の指定の色、無ければハロゲン。設定の設計 6.7)。
            Choice(LightsGroup, LevelDetail, 120, Prefix + ".headcolor", "前照灯の色", "HeadlightColor",
                new[] { "車両に合わせる", "ハロゲン", "HID", "LED" }, new[] { "auto", "halogen", "hid", "led" }, "車両に合わせる", RuntimeCondition.LocalLights,
                "車両に合わせるは、車両の指定の色 (無ければハロゲン) です。HID と LED は白い光です。"),
            // 「消す」は VehicleLamps = false です。「点ける」は Lit を見ずに点けます (運転中だけの値)。
            Special(RuntimeItemKind.Choice, RuntimeValueRule.VehicleLamps, LightsGroup, LevelDetail, 130, MarkerId, "急行灯・尾灯の光", "VehicleLamps",
                new[] { "車両に合わせる", "点ける", "消す" }, "車両に合わせる", RuntimeCondition.VehicleLampsRead,
                "車両に合わせるは、車両の指定のとおりに点けます。消すと運転台の絵も元に戻ります。"),
            // 1 つの項目で VehicleProfile と VehiclePanelHide を決めます (設定の設計 6.7)。VehicleProfile の user は選べません
            // (読むファイルは ini の値だけで決まり、運転中に選んでも効かないため)。
            Special(RuntimeItemKind.Choice, RuntimeValueRule.VehicleProfile, LightsGroup, LevelDetail, 140, VehicleId, "車両の灯火の指定", "VehicleProfile",
                new[] { "使う", "光の絵を隠さずに使う", "使わない" }, "使う", RuntimeCondition.VehicleRead,
                "車両ごとの指定で、前照灯を ATS に合わせ、運転台の光の絵を隠します。"),

            // ---- 細かい調整 > 影と光 > 数値で調整 ----
            Number(ShadowGroup, 10, "Strength", "影の濃さ", 0, 1, 0.05, "{0:0.00}", "0.9",
                "1 で直射光をすべて遮ります (0〜1、ini の Strength)。"),
            Number(ShadowGroup, 20, "Darkness", "日陰の暗さ", 0, 1, 0.05, "{0:0.00}", "0.7",
                "日の当たらない所をさらに暗くします (0〜1、ini の Darkness)。"),
            Number(ShadowGroup, 30, "MinBrightness", "明るさの下限", 0, 1, 0.05, "{0:0.00}", "0.25",
                "暗くなりすぎないための下限です (0〜1、ini の MinBrightness)。"),
            Number(ShadowGroup, 40, "Softness", "影の縁のぼかし", 0, 4, 0.25, "{0:0.00}", "1",
                "0 で縁がはっきりし、大きいほどぼけます (0〜4、ini の Softness)。"),
            Number(ShadowGroup, 50, "ShadowTint", "影の青み", 0, 1, 0.02, "{0:0.00}", "0.08",
                "大きいほど影が青みがかります (0〜1、ini の ShadowTint)。"),
            NumberChoice(ShadowGroup, 60, "Resolution", "影の解像度",
                new[] { "512 px", "1024 px", "2048 px", "4096 px" }, new[] { "512", "1024", "2048", "4096" }, "2048 px",
                "大きいほど影の輪郭が細かくなり、重くなります (ini の Resolution)。"),
            NumberToggle(ShadowGroup, 70, "OwnTrainShadow", "自分の列車の影", On,
                "自分の列車の影を、箱の形で足元に落とします (ini の OwnTrainShadow)。"),
            Number(ShadowGroup, 80, "AoRadius", "物陰を調べる半径", 0.25, 5, 0.25, "{0:0.00} m", "1",
                "大きいほど広く、ぼんやり暗くなります (0.25〜5 m、ini の AoRadius)。"),
            Number(ShadowGroup, 90, "AoDistance", "物陰を出す距離", 10, 500, 10, "{0:0} m", "60",
                "これより遠くでは物陰を出しません (10〜500 m、ini の AoDistance)。"),
            Number(ShadowGroup, 110, "Temperature", "色温度", 2000, 20000, 100, "{0:0} K", "6500",
                "低いと青く、高いと黄色くなります (2000〜20000 K、ini の Temperature)。"),
            Number(ShadowGroup, 120, "Tint", "緑とマゼンタ", -1, 1, 0.05, "{0:0.00}", "0",
                "マイナスで緑、プラスでマゼンタに寄せます (−1〜1、ini の Tint)。"),
            Number(ShadowGroup, 130, "Brightness", "明るさ", 0.2, 3, 0.05, "{0:0.00}", "1",
                "画面全体の明るさです。1 で変えません (0.2〜3、ini の Brightness)。"),
            Number(ShadowGroup, 140, "Contrast", "コントラスト", 0.2, 3, 0.05, "{0:0.00}", "1",
                "画面全体のコントラストです。1 で変えません (0.2〜3、ini の Contrast)。"),
            Number(ShadowGroup, 150, "Saturation", "彩度", 0, 3, 0.05, "{0:0.00}", "1",
                "画面全体の彩度です。1 で変えません (0〜3、ini の Saturation)。"),
            Number(ShadowGroup, 160, "Whiteout", "逆光の白み", 0, 1, 0.05, "{0:0.00}", "0.05",
                "太陽の方を向いたときに白む強さです (0〜1、ini の Whiteout)。"),
            Number(ShadowGroup, 170, "LensFlare", "レンズフレア", 0, 2, 0.05, "{0:0.00}", "0.35",
                "レンズのゴーストの強さです。0 で出しません (0〜2、ini の LensFlare)。"),
            Number(ShadowGroup, 180, "SunTimeOffset", "時刻のずれ", -24, 24, 0.5, "{0:0.0} 時間", "0",
                "太陽の位置を決める時刻をずらします (−24〜24 時間、ini の SunTimeOffset)。"),
            Number(ShadowGroup, 190, SunNorthTrimKey, "北の向きの補正", -180, 180, 1, "{0:0} 度", "0", SunNorthTrimBaseHelp),
            NumberChoice(ShadowGroup, 210, "TunnelAmbient", "トンネルの中の明るさ",
                new[] { "自動", "0", "0.1", "0.2", "0.3", "0.4", "0.5", "0.6", "0.7", "0.8", "0.9", "1.0" },
                new[] { "auto", "0", "0.1", "0.2", "0.3", "0.4", "0.5", "0.6", "0.7", "0.8", "0.9", "1" }, "自動",
                "暗くしたトンネルに残す光で、自動は路線の指定に従います (ini の TunnelAmbient)。"),
            NumberToggle(ShadowGroup, 220, "TunnelStations", "駅では路線の明るさを使う", On,
                "トンネルを暗くしても、駅は路線の光のままにします (ini の TunnelStations)。"),
            NumberChoice(ShadowGroup, 310, "ShadowNormals", "影に使う面の向き",
                new[] { "自動", "三角形の向き", "モデルの法線", "使わない" }, new[] { "auto", "geometry", "mesh", "none" }, "自動",
                "日なたか日陰かを決めるのに使う面の向きです (ini の ShadowNormals)。"),
            Number(ShadowGroup, 320, "AmbientDarkness", "環境光の暗さ", 0, 1, 0.05, "{0:0.00}", "0.65",
                "光に背を向けた面を暗くする割合です (0〜1、ini の AmbientDarkness)。", RuntimeCondition.MeshNormals),
            NumberToggle(ShadowGroup, 330, "Relight", "面の向きで明るさを直す", On,
                "日なたも面の向きで照らし直し、扇形の明暗を消します (ini の Relight)。"),
            NumberChoice(ShadowGroup, 340, "CutoutShadow", "透過物の影",
                new[] { "落とす・受ける", "受けるだけ", "落とすだけ", "どちらもしない" }, new[] { "both", "receive", "cast", "none" }, "落とす・受ける",
                "柵や木など、抜けのある絵の面の影の扱いです (ini の CutoutShadow)。"),
            NumberChoice(ShadowGroup, 350, "CutoutRender", "透過物の縁",
                new[] { "抜きの面を硬く描く", "すべて硬く描く", "BVE のまま" }, new[] { "clip", "all", "bve" }, "抜きの面を硬く描く",
                "抜けのある絵の縁を、BVE にどう描かせるかです (ini の CutoutRender)。"),
            Number(ShadowGroup, 360, "CutoutRenderAlpha", "透過の境目", 0.02, 0.98, 0.02, "{0:0.00}", "0.5",
                "上げると細い物が痩せます (0.02〜0.98、ini の CutoutRenderAlpha)。"),
            NumberChoice(ShadowGroup, 370, "TransparentOrder", "半透明物を描く順",
                new[] { "列車のあと", "BVE のまま" }, new[] { "late", "bve" }, "列車のあと",
                "ガラスなど半透明の面を描く順番です (ini の TransparentOrder)。"),
            NumberToggle(ShadowGroup, 380, "StaticShadowCache", "影マップを使い回す", On,
                "動かない物の影を取っておき、軽くします (ini の StaticShadowCache)。"),

            // ---- 細かい調整 > 前照灯と灯り > 数値で調整 ----
            Number(LightsGroup, 10, "HeadlightIntensity", "前照灯の強さ", 0, 4, 0.1, "{0:0.0}", "1.2",
                "前照灯の光の強さです (0〜4、ini の HeadlightIntensity)。"),
            NumberToggle(LightsGroup, 20, "HeadlightShadow", "前照灯で影を出す", On,
                "前照灯の光で、物の影を落とします (ini の HeadlightShadow)。"),
            Number(LightsGroup, 30, "LocalLightIntensity", "周りの灯りの強さ", 0, 4, 0.1, "{0:0.0}", "1",
                "灯りの光の強さです (0〜4、ini の LocalLightIntensity)。"),
            Number(LightsGroup, 40, "LocalLightRange", "周りの灯りの届く範囲", 2, 40, 1, "{0:0} m", "10",
                "灯り 1 つが届く距離の目安です (2〜40 m、ini の LocalLightRange)。"),
            Number(LightsGroup, 50, "LocalLightCount", "周りの灯りの数", 0, 16, 1, "{0:0}", "16",
                "一度に照らす灯りの数です (0〜16、ini の LocalLightCount)。"),
        };

        /// <summary>id の項目です。無ければ null です。</summary>
        public static RuntimeItem Find(string id)
        {
            foreach (RuntimeItem item in Items)
                if (item.Id == id) return item;
            return null;
        }

        // ---- 値を読む ------------------------------------------------------------------------

        private static readonly ConcurrentDictionary<string, TrialSetting> Readers = new ConcurrentDictionary<string, TrialSetting>();

        /// <summary>
        /// 設定の値を、ini に書く形 (小文字) で読みます。試験用画面と同じ読み方 (TrialSetting.Read) です。
        /// 運転中だけのキー (<see cref="IsRuntimeKey"/>) は、設定ファイルのときの値です (前照灯は HeadlightControl が bveshadow でなければ車両に合わせる、急行灯・尾灯の光は vehicle)。
        /// </summary>
        public static string ReadValue(ShadowSettings settings, string key)
        {
            if (key == HeadlightFollowKey) return settings.HeadlightControlByBveShadow ? "false" : "true";
            if (key == VehicleLampChoiceKey) return "vehicle";
            // FarShadow は 2 つの値 (使うかどうかと奥の距離) で持つので、ini に書く形 (auto、off、距離) に戻します。
            if (key == "FarShadow")
                return !settings.FarShadowEnabled ? "off" : settings.FarShadowDistance > 0 ? Text(settings.FarShadowDistance) : "auto";
            return Readers.GetOrAdd(key, k => new TrialSetting(k, k, null, null)).Read(settings);
        }

        /// <summary>入切の今の状態です。raw はキー → 値 (小文字) です。</summary>
        public static bool ToggleState(RuntimeItem item, Func<string, string> raw)
        {
            switch (item.Rule)
            {
                case RuntimeValueRule.OffValue:
                    return TryNumber(raw(item.Key), out double value) && Math.Abs(value - item.OffValue) > 0.001;
                case RuntimeValueRule.RouteProfile:
                    return raw(item.Key) != "off";
                default:
                    return raw(item.Key) == "true";
            }
        }

        /// <summary>段の選択の今の段 (0 から) です。どの段にも当たらなければ -1 です (hub は「—」と出します)。</summary>
        public static int ChoiceIndex(RuntimeItem item, Func<string, string> raw)
        {
            switch (item.Rule)
            {
                case RuntimeValueRule.Headlight:
                    // 消すなら「消す」、車両に従っていれば「車両に合わせる」、それ以外は今のビーム (固定していればその値) です (車両の仕様 11.2)。
                    if (raw("Headlight") == "off") return 3;
                    if (raw(HeadlightFollowKey) == "true") return 0;
                    return raw("HeadlightBeam") == "low" ? 2 : 1;
                case RuntimeValueRule.Cab:
                    return CabChoice(raw("CabDayCycle") == "true", raw("CabShadow"));
                case RuntimeValueRule.VehicleProfile:
                    if (raw("VehicleProfile") == "off") return 2;
                    return raw("VehiclePanelHide") == "off" ? 1 : 0;
                case RuntimeValueRule.VehicleLamps:
                    if (raw("VehicleLamps") == "false") return 2;
                    return raw(VehicleLampChoiceKey) == "on" ? 1 : 0;
                default:
                    return MatchValue(item.Values, raw(item.Key));
            }
        }

        /// <summary>数値の今の値です。読めなければ NaN です。</summary>
        public static double NumberValue(RuntimeItem item, Func<string, string> raw)
            => TryNumber(raw(item.Key), out double value) ? value : double.NaN;

        /// <summary>
        /// 値の一覧から、raw に当たる段を探します。同じ文字が無く、数で書いた段なら、いちばん近い段にします
        /// (ini に段の間の値 (RouteLight = 0.7 など) が書いてあっても、近い段を出します)。
        /// </summary>
        private static int MatchValue(string[] values, string raw)
        {
            if (values is null || raw is null) return -1;
            for (int i = 0; i < values.Length; i++)
                if (string.Equals(values[i], raw, StringComparison.OrdinalIgnoreCase)) return i;
            if (!TryNumber(raw, out double value)) return -1;

            int best = -1;
            double bestDistance = double.MaxValue;
            for (int i = 0; i < values.Length; i++)
            {
                if (!TryNumber(values[i], out double step)) continue;
                double distance = Math.Abs(step - value);
                if (distance < bestDistance)
                {
                    best = i;
                    bestDistance = distance;
                }
            }
            return best;
        }

        // ---- 値を書く ------------------------------------------------------------------------

        /// <summary>
        /// 入切を変えるときに書く「キー = 値」です。fileRaw は設定ファイルの値 (キー → 値) です。
        /// 切った項目を入れ直すときは、設定ファイルの値に戻します。設定ファイルでも切れていれば OnFallback にします。
        /// </summary>
        public static List<KeyValuePair<string, string>> ToggleChanges(RuntimeItem item, bool on, Func<string, string> fileRaw)
        {
            var changes = new List<KeyValuePair<string, string>>();
            switch (item.Rule)
            {
                case RuntimeValueRule.OffValue:
                    string restored = TryNumber(fileRaw(item.Key), out double file) && Math.Abs(file - item.OffValue) > 0.001
                        ? fileRaw(item.Key)
                        : Text(item.OnFallback);
                    changes.Add(Pair(item.Key, on ? restored : Text(item.OffValue)));
                    break;
                case RuntimeValueRule.RouteProfile:
                    // ファイルを読むかどうかは ini の RouteProfile だけで決まるので、入れるときは ini の値 (on か user) に戻します。
                    string profile = fileRaw(item.Key);
                    changes.Add(Pair(item.Key, on ? (profile == "off" ? "on" : profile) : "off"));
                    break;
                default:
                    changes.Add(Pair(item.Key, on ? "true" : "false"));
                    break;
            }
            return changes;
        }

        /// <summary>段の選択を変えるときに書く「キー = 値」です。範囲の外の段なら何も書きません。</summary>
        public static List<KeyValuePair<string, string>> ChoiceChanges(RuntimeItem item, int index, Func<string, string> fileRaw)
        {
            var changes = new List<KeyValuePair<string, string>>();
            if (item.Steps is null || index < 0 || index >= item.Steps.Length) return changes;
            switch (item.Rule)
            {
                case RuntimeValueRule.Headlight:
                    if (index == 3)
                    {
                        // 消すときは向きも固定も変えません (点け直したときに、元の向きに戻ります)。
                        changes.Add(Pair("Headlight", "off"));
                        break;
                    }
                    // 点けるときは ini の点け方 (auto か on) に戻します。ini で off なら auto (夜とトンネルで点ける) にします。
                    string headlight = fileRaw("Headlight");
                    changes.Add(Pair("Headlight", headlight == "off" ? "auto" : headlight));
                    if (index == 0)
                    {
                        changes.Add(Pair(HeadlightFollowKey, "true"));
                        break;
                    }
                    changes.Add(Pair(HeadlightFollowKey, "false"));
                    changes.Add(Pair("HeadlightBeam", index == 1 ? "high" : "low"));
                    break;
                case RuntimeValueRule.Cab:
                    CabValues(index, fileRaw("CabShadow"), out bool dayCycle, out string cabShadow);
                    changes.Add(Pair("CabDayCycle", dayCycle ? "true" : "false"));
                    changes.Add(Pair("CabShadow", cabShadow));
                    break;
                case RuntimeValueRule.VehicleProfile:
                    VehicleValues(index, fileRaw("VehicleProfile"), fileRaw("VehiclePanelHide"), out string profile, out string panelHide);
                    changes.Add(Pair("VehicleProfile", profile));
                    changes.Add(Pair("VehiclePanelHide", panelHide));
                    break;
                case RuntimeValueRule.VehicleLamps:
                    if (index == 2)
                    {
                        changes.Add(Pair("VehicleLamps", "false"));
                        break;
                    }
                    changes.Add(Pair("VehicleLamps", "true"));
                    changes.Add(Pair(VehicleLampChoiceKey, index == 1 ? "on" : "vehicle"));
                    break;
                default:
                    if (item.Values != null && index < item.Values.Length) changes.Add(Pair(item.Key, item.Values[index]));
                    break;
            }
            return changes;
        }

        /// <summary>数値を変えるときに書く「キー = 値」です。範囲に収め、刻みに乗せます。</summary>
        public static List<KeyValuePair<string, string>> NumberChanges(RuntimeItem item, double value)
        {
            var changes = new List<KeyValuePair<string, string>>();
            string text = NumberText(item, value);
            if (text != null) changes.Add(Pair(item.Key, text));
            return changes;
        }

        /// <summary>
        /// 数値を ini に書く形にします。範囲に収め、刻みに乗せ、刻みの小数の桁で丸めます (0.1 を 10 回足した誤差を消すためです)。
        /// 整数の刻みは小数点を付けません (LocalLightCount などは整数でしか読めません)。数でなければ null です。
        /// </summary>
        public static string NumberText(RuntimeItem item, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return null;
            double clamped = Math.Max(item.Min, Math.Min(item.Max, value));
            double count = Math.Round((clamped - item.Min) / item.Step, MidpointRounding.AwayFromZero);
            int digits = Math.Max(Decimals(item.Step), Decimals(item.Min));
            double snapped = Math.Round(item.Min + count * item.Step, digits, MidpointRounding.AwayFromZero);
            snapped = Math.Max(item.Min, Math.Min(item.Max, snapped));
            // -0 を「-0」と書かないようにします。
            if (snapped == 0) snapped = 0;
            return snapped.ToString("0.######", CultureInfo.InvariantCulture);
        }

        // ---- 運転台の明暗 --------------------------------------------------------------------

        /// <summary>
        /// 運転台の明暗の段です。0 = 路線のまま、1 = 時刻に合わせる、2 = 日陰に合わせる、3 = 時刻と日陰に合わせる。
        /// CabShadow が route なら 0 か 1、shadow か routefirst なら 2 か 3 です。
        /// </summary>
        public static int CabChoice(bool dayCycle, string cabShadow)
            => (cabShadow == "route" ? 0 : 2) + (dayCycle ? 1 : 0);

        /// <summary>
        /// <see cref="CabChoice"/> の逆です。日陰に合わせる段では、ini の CabShadow が routefirst ならそのまま使います
        /// (routefirst は選べませんが、ini の値を壊さないためです)。
        /// </summary>
        public static void CabValues(int index, string fileCabShadow, out bool dayCycle, out string cabShadow)
        {
            dayCycle = index == 1 || index == 3;
            cabShadow = index < 2 ? "route" : fileCabShadow == "routefirst" ? "routefirst" : "shadow";
        }

        // ---- 車両の灯火の指定 ----------------------------------------------------------------

        /// <summary>
        /// 車両の灯火の指定の段 (0 = 使う、1 = 光の絵を隠さずに使う、2 = 使わない) に書く VehicleProfile と VehiclePanelHide です (設定の設計 6.7 の表)。
        /// 使うときの VehicleProfile は ini の値 (off なら on)、VehiclePanelHide は使うなら ini の値 (off なら auto)、使わないなら ini の値のままです。
        /// </summary>
        public static void VehicleValues(int index, string fileProfile, string filePanelHide, out string profile, out string panelHide)
        {
            string use = fileProfile == "off" || string.IsNullOrEmpty(fileProfile) ? "on" : fileProfile;
            string hide = string.IsNullOrEmpty(filePanelHide) ? "auto" : filePanelHide;
            switch (index)
            {
                case 1:
                    profile = use;
                    panelHide = "off";
                    break;
                case 2:
                    profile = "off";
                    panelHide = hide;
                    break;
                default:
                    profile = use;
                    panelHide = hide == "off" ? "auto" : hide;
                    break;
            }
        }

        // ---- 条件 ----------------------------------------------------------------------------

        /// <summary>項目を変えられるかどうかです。偽なら hub は値を出したまま変えられなくします。</summary>
        public static bool Available(RuntimeItem item, Func<string, string> raw)
        {
            if (item.Condition == RuntimeCondition.None) return true;
            if (raw("Enabled") != "true") return false;
            switch (item.Condition)
            {
                case RuntimeCondition.SeasonSelected:
                    return MatchValue(SeasonValues, raw("SunSeason")) > 0;
                case RuntimeCondition.LocalLights:
                case RuntimeCondition.VehicleLampsRead:
                    return raw("LocalLights") == "true";
                case RuntimeCondition.MeshNormals:
                    return raw("ShadowNormals") == "mesh";
                default:
                    return true;
            }
        }

        /// <summary>変えられないときに説明の代わりに出す理由です。</summary>
        public static string Reason(RuntimeCondition condition)
        {
            switch (condition)
            {
                case RuntimeCondition.None: return null;
                case RuntimeCondition.SeasonSelected: return "季節が「路線のまま」のときと、影と光がオフのときは変えられません。";
                case RuntimeCondition.LocalLights:
                case RuntimeCondition.VehicleLampsRead: return "灯りと前照灯の光か、影と光がオフのときは変えられません。";
                case RuntimeCondition.MeshNormals: return "面の向きが「モデルの法線」で、影と光がオンのときだけ変えられます。";
                default: return "影と光がオフのときは変えられません。";
            }
        }

        // ---- 表を作る ------------------------------------------------------------------------

        private static RuntimeItem Toggle(string group, int level, int order, string id, string label, string key,
            string defaultValue, RuntimeCondition condition, string help)
            => Special(RuntimeItemKind.Toggle, RuntimeValueRule.Plain, group, level, order, id, label, key, null, defaultValue, condition, help);

        /// <summary>数値のキーを offValue にすると切れる入切です。細かい調整に置き、既定はオンです。</summary>
        private static RuntimeItem Switch(string group, int order, string id, string label, string key, float offValue, float onFallback, string help)
        {
            RuntimeItem item = Special(RuntimeItemKind.Toggle, RuntimeValueRule.OffValue, group, LevelDetail, order, id, label, key,
                null, On, RuntimeCondition.Enabled, help);
            item.OffValue = offValue;
            item.OnFallback = onFallback;
            return item;
        }

        private static RuntimeItem Choice(string group, int level, int order, string id, string label, string key,
            string[] steps, string[] values, string defaultValue, RuntimeCondition condition, string help)
        {
            RuntimeItem item = Special(RuntimeItemKind.Choice, RuntimeValueRule.Plain, group, level, order, id, label, key, steps, defaultValue, condition, help);
            item.Values = values;
            return item;
        }

        private static RuntimeItem Special(RuntimeItemKind kind, RuntimeValueRule rule, string group, int level, int order, string id, string label,
            string key, string[] steps, string defaultValue, RuntimeCondition condition, string help)
            => new RuntimeItem
            {
                Kind = kind,
                Rule = rule,
                Group = group,
                Level = level,
                Order = order,
                Id = id,
                Label = label,
                Key = key,
                Steps = steps,
                Default = defaultValue,
                Condition = condition,
                Help = help,
            };

        /// <summary>数値で調整のページの id です (bveshadow.num.strength など)。</summary>
        private static string NumberId(string key) => Prefix + ".num." + key.ToLowerInvariant();

        private static RuntimeItem Number(string group, int order, string key, string label, double min, double max, double step,
            string format, string defaultValue, string help, RuntimeCondition condition = RuntimeCondition.Enabled)
        {
            RuntimeItem item = Special(RuntimeItemKind.Number, RuntimeValueRule.Plain, group, LevelNumbers, order, NumberId(key), label, key,
                null, defaultValue, condition, help);
            item.Min = min;
            item.Max = max;
            item.Step = step;
            item.Format = format;
            return item;
        }

        private static RuntimeItem NumberChoice(string group, int order, string key, string label, string[] steps, string[] values,
            string defaultValue, string help)
            => Choice(group, LevelNumbers, order, NumberId(key), label, key, steps, values, defaultValue, RuntimeCondition.Enabled, help);

        private static RuntimeItem NumberToggle(string group, int order, string key, string label, string defaultValue, string help)
            => Toggle(group, LevelNumbers, order, NumberId(key), label, key, defaultValue, RuntimeCondition.Enabled, help);

        // ---- 小さな道具 ----------------------------------------------------------------------

        private static KeyValuePair<string, string> Pair(string key, string value) => new KeyValuePair<string, string>(key, value);

        private static string Text(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        private static bool TryNumber(string text, out double value)
            => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value);

        /// <summary>数の小数の桁数です (0.05 なら 2)。</summary>
        private static int Decimals(double value)
        {
            for (int digits = 0; digits < 6; digits++)
            {
                double scaled = value * Math.Pow(10, digits);
                if (Math.Abs(scaled - Math.Round(scaled)) < 1e-9) return digits;
            }
            return 6;
        }
    }
}
