using System;
using System.Collections.Generic;
using BveShadow.Core;

namespace BveShadow
{
    /// <summary>
    /// 運転中の切り替えです。BVE Visual Tool の一時停止の画面と TS HUD の一時停止メニュー (どちらも VisualToolHub 経由) と、
    /// 天候などのキーから使います。項目の表は Core の RuntimeItemCatalog です。
    /// 変えた値は BVE を閉じるまで保ち、設定ファイルには書きません。
    /// </summary>
    internal sealed partial class ShadowExtension
    {
        private const string HubPrefix = RuntimeItemCatalog.Prefix;

        /// <summary>設定ファイルの行です。運転中に変えた値は、いつもこの行に重ねて読み直します。</summary>
        private IReadOnlyList<string> FileLines;

        /// <summary>設定ファイルから読んだままの値です。設定ファイルの値に戻すときに使います。</summary>
        private ShadowSettings FileSettings;

        /// <summary>
        /// 設定ファイルの値を、天候を掛けずに読んだものです。切った項目を入れ直すときの値に使います。
        /// 天候 (曇りなど) は Bloom や AmbientOcclusion にも倍率を掛けるので、掛けたあとの値を書き戻すと倍率が二重に掛かるためです。
        /// </summary>
        private ShadowSettings FileBase;

        /// <summary>今の値 (設定ファイルに運転中の値を重ねたもの) を、天候を掛けずに読んだものです。数値の表示に使います。</summary>
        private ShadowSettings RuntimeBase;

        /// <summary>運転中に変えた値 (キー → 値) です。変えた順に並べます。</summary>
        private readonly List<KeyValuePair<string, string>> RuntimeOverrides = new List<KeyValuePair<string, string>>();

        /// <summary>
        /// 次の Tick で当てる変更です。TS HUD が描画の途中で呼んでも、1 フレームの描画の途中で設定が変わらないようにします。
        /// </summary>
        private readonly Dictionary<string, string> PendingOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool? PendingEnabled;
        private bool? PendingHighBeam;

        /// <summary>設定ファイルの値に戻すことを頼まれたかどうかです。当てるのは次の Tick か描画の始まりです。</summary>
        private bool PendingReset;

        private bool VisualToolRegistered;

        /// <summary>hub が版 2 (段・説明・条件を渡せる) かどうかです。</summary>
        private bool VisualToolV2;

        /// <summary>路線の指定の行を出しているかどうかです (版 2 の hub だけ)。まだ条件を渡していなければ null です。</summary>
        private bool? ProfileRowShown;

        /// <summary>キー → 今の値 (小文字) と、キー → 設定ファイルの値 です。RuntimeItemCatalog に渡します。</summary>
        private Func<string, string> CurrentReader;
        private Func<string, string> FileReader;

        private void InitializeRuntimeControls()
        {
            FileLines = Settings.SourceLines;
            FileSettings = ShadowSettings.Parse(FileLines, null);
            FileBase = ShadowSettings.Parse(FileLines, null, "route");
            RuntimeBase = FileBase;
            CurrentReader = CurrentRaw;
            FileReader = key => RuntimeItemCatalog.ReadValue(FileBase, key);
        }

        /// <summary>BVE Visual Tool が読み込まれていれば、一度だけ項目を登録します。そのあとは、行を隠す条件の変わり目を渡します。</summary>
        private void UpdateVisualToolRegistration()
        {
            if (!VisualToolRegistered)
            {
                if (!VisualToolBridge.TryFind()) return;
                VisualToolRegistered = true;
                RegisterVisualToolItems();
            }
            if (VisualToolV2) UpdateProfileRow();
        }

        private void RegisterVisualToolItems()
        {
            VisualToolV2 = VisualToolBridge.IsV2;
            if (VisualToolV2)
            {
                VisualToolBridge.RegisterGroup(RuntimeItemCatalog.ShadowGroup, RuntimeItemCatalog.ShadowGroupLabel, RuntimeItemCatalog.ShadowGroupOrder);
                VisualToolBridge.RegisterGroup(RuntimeItemCatalog.LightsGroup, RuntimeItemCatalog.LightsGroupLabel, RuntimeItemCatalog.LightsGroupOrder);
            }

            int count = 0;
            foreach (RuntimeItem item in RuntimeItemCatalog.Items)
            {
                // 版 1 の hub では、項目が 1 列に並びます。数値で調整の項目と操作は渡さず、今までの 20 項目と同じ範囲にします。
                if (!VisualToolV2 && (item.Level > RuntimeItemCatalog.LevelDetail
                    || item.Kind == RuntimeItemKind.Number || item.Kind == RuntimeItemKind.Action)) continue;
                if (!RegisterVisualToolItem(item)) continue;
                count++;
                if (!VisualToolV2) continue;

                VisualToolBridge.Describe(item.Id, item.Group, item.Level, item.Order, RuntimeItemCatalog.Persist, item.Help);
                // 路線の指定の行は、シナリオごとに出すか隠すかが変わるので、UpdateProfileRow で渡します。
                if (item.Condition != RuntimeCondition.None && item.Condition != RuntimeCondition.ProfileRead)
                {
                    VisualToolBridge.SetCondition(item.Id, () => RuntimeItemCatalog.Available(item, CurrentReader),
                        RuntimeItemCatalog.Reason(item.Condition), false);
                }
            }

            Log.Write(VisualToolV2
                ? $"BVE Visual Tool に、BveShadow の項目を {count} 個登録しました (一時停止の画面と TS HUD のメニューに出ます)。"
                : $"BVE Visual Tool (版 1) に、BveShadow の切り替えを {count} 個登録しました。数値で調整の項目は、新しい BVE Visual Tool で使えます。");
        }

        private bool RegisterVisualToolItem(RuntimeItem item)
        {
            switch (item.Kind)
            {
                case RuntimeItemKind.Toggle:
                    VisualToolBridge.RegisterToggle(item.Id, item.Label,
                        () => RuntimeItemCatalog.ToggleState(item, CurrentReader),
                        on => Request(RuntimeItemCatalog.ToggleChanges(item, on, FileReader)));
                    return true;
                case RuntimeItemKind.Choice:
                    VisualToolBridge.RegisterChoice(item.Id, item.Label, item.Steps,
                        () => RuntimeItemCatalog.ChoiceIndex(item, CurrentReader),
                        index => Request(RuntimeItemCatalog.ChoiceChanges(item, index, FileReader)));
                    return true;
                case RuntimeItemKind.Number:
                    return VisualToolBridge.RegisterNumber(item.Id, item.Label, item.Min, item.Max, item.Step, item.Format,
                        () => RuntimeItemCatalog.NumberValue(item, CurrentReader),
                        value => Request(RuntimeItemCatalog.NumberChanges(item, value)));
                case RuntimeItemKind.Action:
                    return item.Id == RuntimeItemCatalog.ResetId && VisualToolBridge.RegisterAction(item.Id, item.Label, ResetToFileSettings);
                default:
                    return false;
            }
        }

        /// <summary>
        /// 路線の指定の行は、このシナリオで路線の指定のファイルを読んだときだけ出します。ini の RouteProfile が off のときと、
        /// 当たるファイルが無いときは、入れても何も変わらないためです。出しているときは、影と光がオフなら変えられなくします。
        /// </summary>
        private void UpdateProfileRow()
        {
            bool shown = FileSettings.RouteProfile != "off" && Session != null && Session.Files.Count > 0;
            if (ProfileRowShown == shown) return;
            ProfileRowShown = shown;

            RuntimeItem item = RuntimeItemCatalog.Find(RuntimeItemCatalog.ProfileId);
            if (shown)
                VisualToolBridge.SetCondition(item.Id, () => RuntimeItemCatalog.Available(item, CurrentReader), RuntimeItemCatalog.Reason(item.Condition), false);
            else
                VisualToolBridge.SetCondition(item.Id, () => false, RuntimeItemCatalog.ProfileUnreadReason, true);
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
                RuntimeItem profile = RuntimeItemCatalog.Find(RuntimeItemCatalog.ProfileId);
                bool on = !RuntimeItemCatalog.ToggleState(profile, CurrentReader);
                Request(RuntimeItemCatalog.ToggleChanges(profile, on, FileReader));
                Log.Write(on ? "路線の指定を入れます (RouteProfileKey)。" : "路線の指定を切ります (RouteProfileKey)。");
            }

            RouteProfileKeyWasDown = down;
        }

        /// <summary>
        /// 運転中に変えた値を、すべて設定ファイル (BveShadow.ini) の値に戻します。キーや TS HUD で変えた値も戻ります。
        /// 試験用画面の「起動時の値に戻す」と、BVE Visual Tool の「設定ファイルの値に戻す」から使います。
        /// 描画の部品へ当てるのは次の Tick か描画の始まり (ApplyRuntimeChanges) で、メニューの表示はすぐに設定ファイルの値になります。
        /// </summary>
        private void ResetToFileSettings()
        {
            PendingOverrides.Clear();
            PendingReset = true;
            PendingEnabled = FileSettings.Enabled;
            PendingHighBeam = FileSettings.HeadlightBeam != "low";
        }

        /// <summary>前の Tick 以降に頼まれた変更を当てます。</summary>
        private void ApplyRuntimeChanges()
        {
            DrainTrialSettings();
            if (PendingReset)
            {
                PendingReset = false;
                RuntimeOverrides.Clear();
                Settings.CopyFrom(FileSettings);
                RuntimeBase = FileBase;
                Renderer.InvalidateCascadeCache();
                UpdateProfileActivation();
                Log.Write("運転中に変えた値を、設定ファイルの値に戻しました。");
            }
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
            List<string> lines = ShadowSettings.Overlay(FileLines, RuntimeOverrides);
            ShadowSettings changed = ShadowSettings.Parse(lines, warnings);
            foreach (string warning in warnings) Log.Write("運転中の切り替え: " + warning);
            Settings.CopyFrom(changed);
            RuntimeBase = ShadowSettings.Parse(lines, null, "route");
            // カスケードの数やぼかしの幅が変わると影マップの範囲も変わるので、取っておいた影を描き直します。
            Renderer.InvalidateCascadeCache();
            Log.Write("運転中に切り替えました: " + string.Join("、", changes));
            // 路線の指定 (RouteProfile) の入り切りです。区間の状態は設定とは別に持つので、ほかの切り替えでは消えません。
            UpdateProfileActivation();
            PublishTrialSettings();
        }

        /// <summary>
        /// 項目の表 (RuntimeItemCatalog) が作った「キー = 値」を頼みます。Enabled と HeadlightBeam は設定の行ではなく、
        /// 影の入り切りと前照灯の向き (キーでも変わる今の状態) に当てます。
        /// </summary>
        private void Request(IEnumerable<KeyValuePair<string, string>> changes)
        {
            foreach (KeyValuePair<string, string> change in changes)
            {
                if (change.Key == "Enabled") PendingEnabled = change.Value == "true";
                else if (change.Key == "HeadlightBeam") PendingHighBeam = change.Value == "high";
                else Override(change.Key, change.Value);
            }
        }

        private void Override(string key, string value) => PendingOverrides[key] = value;

        /// <summary>
        /// キーの今の値を、ini に書く形 (小文字) で返します。まだ当てていない変更があればその値です (メニューの表示をすぐに変えるためです)。
        /// Enabled と HeadlightBeam は、キーでも変わる今の状態です。天候のほかは、天候を掛ける前の値です。
        /// </summary>
        private string CurrentRaw(string key)
        {
            if (key == "Enabled") return (PendingEnabled ?? IsEnabled) ? "true" : "false";
            if (key == "HeadlightBeam") return (PendingHighBeam ?? Renderer.HighBeam) ? "high" : "low";
            if (PendingOverrides.TryGetValue(key, out string pending)) return pending.Trim().ToLowerInvariant();

            bool weather = key == "Weather";
            ShadowSettings source = PendingReset ? (weather ? FileSettings : FileBase) : (weather ? Settings : RuntimeBase);
            return RuntimeItemCatalog.ReadValue(source, key);
        }
    }
}
