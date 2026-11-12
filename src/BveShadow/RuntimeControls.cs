using System;
using System.Collections.Generic;
using BveShadow.Core;
using BveShadow.Core.Vehicles;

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

        /// <summary>BveShadow の切り替えのビームです (設定ファイルの値に戻すとき)。車両の状態とは別に持ちます。</summary>
        private bool? PendingHighBeam;

        /// <summary>
        /// 前照灯の項目 (と試験用画面の前照灯の向き) で選んだ段です。車両に従う車両ではそのシナリオの間の固定、それ以外の車両では BveShadow の切り替えにします。
        /// どちらにするかは、当てるとき (ApplyHeadlightRequest) に車両の様子で決めます。
        /// </summary>
        private HeadlightRequest? PendingHeadlight;

        /// <summary>急行灯・尾灯の光で選んだ「点ける」(On) か「車両に合わせる」(Vehicle) です。「消す」は ini の VehicleLamps = false で表します。</summary>
        private VehicleLampChoice? PendingLampChoice;

        /// <summary>前照灯の項目で選んだ段です (消すは Headlight = off で表すので、ここには入れません)。</summary>
        private enum HeadlightRequest
        {
            /// <summary>車両に合わせる: TS HUD の固定をやめます。</summary>
            Vehicle,
            High,
            Low,
        }

        /// <summary>設定ファイルの値に戻すことを頼まれたかどうかです。当てるのは次の Tick か描画の始まりです。</summary>
        private bool PendingReset;

        private bool VisualToolRegistered;

        /// <summary>起動したときに BveShadow.ini があったかどうかです。無ければ「設定ファイルの値に戻す」を「初期値に戻す」として登録します。</summary>
        private bool HasIniFile;

        /// <summary>hub が版 2 (段・説明・条件を渡せる) かどうかです。</summary>
        private bool VisualToolV2;

        /// <summary>路線の指定の行を出しているかどうかです (版 2 の hub だけ)。まだ条件を渡していなければ null です。</summary>
        private bool? ProfileRowShown;

        /// <summary>車両の灯火の指定の行と、急行灯・尾灯の光の行を出しているかどうかです (版 2 の hub だけ)。まだ条件を渡していなければ null です。</summary>
        private bool? VehicleRowShown;
        private bool? VehicleLampsRowShown;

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
            if (!VisualToolV2) return;
            if (!SpecRowDone) UpdateSpecRow();
            UpdateProfileRow();
            UpdateVehicleRows();
            UpdateSunTrimRow();
        }

        private void RegisterVisualToolItems()
        {
            VisualToolV2 = VisualToolBridge.IsV2;
            if (VisualToolV2)
            {
                // 組は項目より先に登録します。登録しないと、新しい hub では組のページの題が id のままになり、並びも変わります。
                foreach (RuntimeGroup group in RuntimeItemCatalog.Groups)
                    VisualToolBridge.RegisterGroup(group.Id, group.Label, group.Order);
            }

            // 戻す操作の名前と説明は、ini があるかどうかで 1 回だけ選びます (ini の有無は起動している間変わりません)。
            string resetLabel = RuntimeItemCatalog.ResetLabel(HasIniFile);
            string resetHelp = RuntimeItemCatalog.ResetHelp(HasIniFile);

            int count = 0;
            foreach (RuntimeItem item in RuntimeItemCatalog.Items)
            {
                // 版 1 の hub では、項目が 1 列に並びます。数値で調整の項目と操作は渡さず、今までの 20 項目と同じ範囲にします。
                // 車両の指定があるときだけの行 (車両の灯火の指定、急行灯・尾灯の光) も渡しません。版 1 の hub は行を隠せず、どの車両でも出てしまうためです。
                if (!VisualToolV2 && (item.Level > RuntimeItemCatalog.LevelDetail
                    || item.Kind == RuntimeItemKind.Number || item.Kind == RuntimeItemKind.Action
                    || item.Condition == RuntimeCondition.VehicleRead || item.Condition == RuntimeCondition.VehicleLampsRead)) continue;
                bool isReset = item.Id == RuntimeItemCatalog.ResetId;
                if (!RegisterVisualToolItem(item, isReset ? resetLabel : item.Label)) continue;
                count++;
                if (!VisualToolV2) continue;

                VisualToolBridge.Describe(item.Id, item.Group, item.Level, item.Order, RuntimeItemCatalog.PersistOf(item), isReset ? resetHelp : item.Help);
                // 「ログを保存」は、ログをファイルに書かずに持っている間だけ出します。保存したあとは隠れます。
                if (item.Id == RuntimeItemCatalog.SaveLogId)
                    VisualToolBridge.SetCondition(item.Id, () => Log.InMemory, "", true);
                // 路線の指定と車両の灯火の行は、シナリオごとに出すか隠すかが変わるので、UpdateProfileRow と UpdateVehicleRows で渡します。
                else if (item.Condition != RuntimeCondition.None && !RuntimeItemCatalog.IsSessionRow(item.Condition))
                {
                    VisualToolBridge.SetCondition(item.Id, () => RuntimeItemCatalog.Available(item, CurrentReader),
                        RuntimeItemCatalog.Reason(item.Condition), false);
                }
            }

            Log.Write(VisualToolV2
                ? $"BVE Visual Tool に、BveShadow の項目を {count} 個登録しました (一時停止の画面と TS HUD のメニューに出ます)。"
                : $"BVE Visual Tool (版 1) に、BveShadow の切り替えを {count} 個登録しました。数値で調整の項目は、新しい BVE Visual Tool で使えます。");
        }

        private bool RegisterVisualToolItem(RuntimeItem item, string label)
        {
            switch (item.Kind)
            {
                case RuntimeItemKind.Toggle:
                    VisualToolBridge.RegisterToggle(item.Id, label,
                        () => RuntimeItemCatalog.ToggleState(item, CurrentReader),
                        on => Request(RuntimeItemCatalog.ToggleChanges(item, on, FileReader)));
                    return true;
                case RuntimeItemKind.Choice:
                    VisualToolBridge.RegisterChoice(item.Id, label, item.Steps,
                        () => RuntimeItemCatalog.ChoiceIndex(item, CurrentReader),
                        index => Request(RuntimeItemCatalog.ChoiceChanges(item, index, FileReader)));
                    return true;
                case RuntimeItemKind.Number:
                    return VisualToolBridge.RegisterNumber(item.Id, label, item.Min, item.Max, item.Step, item.Format,
                        () => RuntimeItemCatalog.NumberValue(item, CurrentReader),
                        value => Request(RuntimeItemCatalog.NumberChanges(item, value)));
                case RuntimeItemKind.Action:
                    Action run = ActionOf(item.Id);
                    return run != null && VisualToolBridge.RegisterAction(item.Id, label, run);
                default:
                    return false;
            }
        }

        /// <summary>操作の項目の id から、押されたときにすることを返します。知らない id は null です (登録しません)。</summary>
        private Action ActionOf(string id)
        {
            switch (id)
            {
                case RuntimeItemCatalog.ResetId: return ResetToFileSettings;
                case RuntimeItemCatalog.SaveLogId: return SaveLog;
                default: return null;
            }
        }

        /// <summary>
        /// 「ログを保存」です。持っているログを BveShadow.log に書き、このあとはファイルに書き足します (一時停止の画面・TS HUD・試験用画面)。
        /// 書けなかったときは、手元に持ったままにします。
        /// </summary>
        private void SaveLog()
        {
            if (!Log.InMemory) return;
            if (!Log.SaveToFile()) Log.Write("BveShadow.log を書けませんでした。フォルダーに書き込めるか確かめてください。");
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

        /// <summary>
        /// 車両の灯火の指定の行は、この車両に指定 (プリセットを含む) を読んだときだけ出します (ini の VehicleProfile が off なら読まないので出しません)。
        /// 急行灯・尾灯の光の行は、さらに車両の指定を使っていて、BveShadow が描く急行灯か尾灯があるときだけ出します。
        /// 出しているときは、影と光 (と灯り) がオフなら変えられなくします。条件を渡すのは、出すか隠すかが変わったときだけです。
        /// </summary>
        private void UpdateVehicleRows()
        {
            VehicleSession session = CurrentVehicle;
            bool vehicle = FileSettings.VehicleProfile != "off" && session != null && !VehicleFailed && session.Plan.HasAnyProfile;
            bool lamps = vehicle && Settings.VehicleProfile != "off" && session.Output != null && session.Output.DrawableGlowCount > 0;
            UpdateSessionRow(RuntimeItemCatalog.VehicleId, vehicle, ref VehicleRowShown, RuntimeItemCatalog.VehicleUnreadReason);
            UpdateSessionRow(RuntimeItemCatalog.MarkerId, lamps, ref VehicleLampsRowShown, RuntimeItemCatalog.VehicleLampsUnreadReason);
        }

        private void UpdateSessionRow(string id, bool shown, ref bool? last, string hiddenReason)
        {
            if (last == shown) return;
            last = shown;
            RuntimeItem item = RuntimeItemCatalog.Find(id);
            if (shown)
                VisualToolBridge.SetCondition(item.Id, () => RuntimeItemCatalog.Available(item, CurrentReader), RuntimeItemCatalog.Reason(item.Condition), false);
            else
                VisualToolBridge.SetCondition(item.Id, () => false, hiddenReason, true);
        }

        private bool RouteProfileKeyWasDown;

        /// <summary>
        /// 設定したキー (RouteProfileKey) で、路線の指定を入り切りします。見比べ用です。BVE の画面が手前にあるときだけ効きます。
        /// 当てるのは同じ Tick の ApplyRuntimeChanges です。
        /// </summary>
        private void UpdateRouteProfileKey()
        {
            if (Settings.RouteProfileKeyCode == 0) return;
            if (!IsMainWindowForeground()) return;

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

        private bool VehicleProfileKeyWasDown;

        /// <summary>
        /// 設定したキー (VehicleProfileKey) で、車両の灯火の指定を入り切りします (車両の仕様 11.1。見比べ用)。BVE の画面が手前にあるときだけ効きます。
        /// 一時停止の画面の「車両の灯火の指定」の「使う」(ini の VehiclePanelHide が off なら「光の絵を隠さずに使う」) と「使わない」を選ぶのと同じです。
        /// 当てるのは同じ Tick の ApplyRuntimeChanges です。
        /// 読むファイルは ini の VehicleProfile だけで決まるので、ini が off なら、入れても何も変わりません。
        /// </summary>
        private void UpdateVehicleProfileKey()
        {
            if (Settings.VehicleProfileKeyCode == 0) return;
            if (!IsMainWindowForeground()) return;

            bool down = IsKeyDown(Settings.VehicleProfileKeyCode)
                && (!Settings.VehicleProfileKeyCtrl || IsKeyDown(0x11))
                && (!Settings.VehicleProfileKeyShift || IsKeyDown(0x10))
                && (!Settings.VehicleProfileKeyAlt || IsKeyDown(0x12));

            if (down && !VehicleProfileKeyWasDown)
            {
                RuntimeItem vehicle = RuntimeItemCatalog.Find(RuntimeItemCatalog.VehicleId);
                bool on = Settings.VehicleProfile == "off";
                // 入れるときは、ini の VehiclePanelHide = off なら「光の絵を隠さずに使う」にします (キーで入り切りするのは指定だけで、隠すかどうかは ini のままにするため)。
                int step = !on ? 2 : FileSettings.VehiclePanelHide == "off" ? 1 : 0;
                Request(RuntimeItemCatalog.ChoiceChanges(vehicle, step, FileReader));
                Log.Write(on ? "車両の灯火の指定を入れます (VehicleProfileKey)。" : "車両の灯火の指定を切ります (VehicleProfileKey)。");
            }

            VehicleProfileKeyWasDown = down;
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
            // 前照灯の固定をやめて車両に合わせ、急行灯・尾灯の光も車両に合わせます (どちらも設定ファイルには無い、運転中だけの値です)。
            PendingHeadlight = HeadlightRequest.Vehicle;
            PendingLampChoice = VehicleLampChoice.Vehicle;
        }

        /// <summary>前の Tick 以降に頼まれた変更を当てます。</summary>
        private void ApplyRuntimeChanges()
        {
            DrainTrialSettings();
            if (PendingReset)
            {
                PendingReset = false;
                // 戻すのは運転中に変えたキーだけなので、その中に影マップに関わるキーがあるときだけ影マップを描き直します。
                bool redraw = false;
                bool light = false;
                foreach (KeyValuePair<string, string> pair in RuntimeOverrides)
                {
                    if (RuntimeItemCatalog.TouchesShadowMap(pair.Key)) redraw = true;
                    if (RuntimeItemCatalog.TouchesLightDirection(pair.Key)) light = true;
                }
                RuntimeOverrides.Clear();
                Settings.CopyFrom(FileSettings);
                RuntimeBase = FileBase;
                if (redraw) Renderer.RedrawShadowMaps();
                // 光の向きが跳ぶキー (季節など) を戻したときは、遠景の影マップを捨てます (下の切り替えと同じです)。
                if (light) Renderer.DropFarShadows();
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
                SetBveShadowHighBeam(PendingHighBeam.Value);
                PendingHighBeam = null;
            }
            if (PendingHeadlight.HasValue)
            {
                HeadlightRequest request = PendingHeadlight.Value;
                PendingHeadlight = null;
                ApplyHeadlightRequest(request);
            }
            if (PendingLampChoice.HasValue)
            {
                LampChoice = PendingLampChoice.Value;
                PendingLampChoice = null;
            }
            if (PendingOverrides.Count == 0) { PublishTrialSettings(); return; }

            var changes = new List<string>();
            bool redrawMaps = RuntimeItemCatalog.TouchesShadowMaps(PendingOverrides.Keys);
            bool lightJumps = RuntimeItemCatalog.TouchesLightDirection(PendingOverrides.Keys);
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
            // カスケードの数やぼかしの幅など、影マップに関わるキー (RuntimeItemCatalog.ShadowMapKeys) を変えたときだけ、取っておいた影を描き直します。
            // 色温度や前照灯の色のようなキーでは描き直しません。遠景の影マップは、描き直す間も今の 1 枚を出したままにします。
            if (redrawMaps) Renderer.RedrawShadowMaps();
            // 季節や時刻のずれのように光の向きが跳ぶキーでは、遠景の影マップを捨てます。前の向きの影を出したまま描き直すと、描き終えたフレームで
            // 遠くの影の向きが跳ぶためです。描き上がるまでは最後のカスケードの手前で薄め、描き上がったら少しずつ濃くします。
            if (lightJumps) Renderer.DropFarShadows();
            Log.Write("運転中に切り替えました: " + string.Join("、", changes));
            // 路線の指定 (RouteProfile) の入り切りです。区間の状態は設定とは別に持つので、ほかの切り替えでは消えません。
            UpdateProfileActivation();
            PublishTrialSettings();
        }

        /// <summary>
        /// 項目の表 (RuntimeItemCatalog) が作った「キー = 値」を頼みます。Enabled と HeadlightBeam は設定の行ではなく、
        /// 影の入り切りと前照灯の向き (キーでも変わる今の状態) に当てます。前照灯の「車両に合わせる」(HeadlightFollow) と
        /// 急行灯・尾灯の「点ける」(VehicleLampChoice) は、運転中だけの値なので、設定の行には重ねません。
        /// </summary>
        private void Request(IEnumerable<KeyValuePair<string, string>> changes)
        {
            string beam = null;
            string follow = null;
            foreach (KeyValuePair<string, string> change in changes)
            {
                if (change.Key == "Enabled") PendingEnabled = change.Value == "true";
                else if (change.Key == "HeadlightBeam") beam = change.Value;
                else if (change.Key == RuntimeItemCatalog.HeadlightFollowKey) follow = change.Value;
                else if (change.Key == RuntimeItemCatalog.VehicleLampChoiceKey)
                    PendingLampChoice = change.Value == "on" ? VehicleLampChoice.On : VehicleLampChoice.Vehicle;
                else Override(change.Key, change.Value);
            }
            if (follow == "true") PendingHeadlight = HeadlightRequest.Vehicle;
            else if (beam != null) PendingHeadlight = beam == "high" ? HeadlightRequest.High : HeadlightRequest.Low;
        }

        private void Override(string key, string value) => PendingOverrides[key] = value;

        /// <summary>
        /// キーの今の値を、ini に書く形 (小文字) で返します。まだ当てていない変更があればその値です (メニューの表示をすぐに変えるためです)。
        /// Enabled と HeadlightBeam は、キーでも変わる今の状態です (HeadlightBeam は、固定していればその値、それ以外は描いているビーム)。
        /// HeadlightFollow は前照灯が車両の状態に従っているか、VehicleLampChoice は急行灯・尾灯の「点ける」を選んでいるかです。
        /// 天候のほかは、天候を掛ける前の値です。
        /// </summary>
        private string CurrentRaw(string key)
        {
            if (key == "Enabled") return (PendingEnabled ?? IsEnabled) ? "true" : "false";
            if (key == "HeadlightBeam") return ShownHighBeam() ? "high" : "low";
            if (key == RuntimeItemCatalog.HeadlightFollowKey) return ShownHeadlightFollow() ? "true" : "false";
            if (key == RuntimeItemCatalog.VehicleLampChoiceKey) return (PendingLampChoice ?? LampChoice) == VehicleLampChoice.On ? "on" : "vehicle";
            if (PendingOverrides.TryGetValue(key, out string pending)) return pending.Trim().ToLowerInvariant();

            bool weather = key == "Weather";
            ShadowSettings source = PendingReset ? (weather ? FileSettings : FileBase) : (weather ? Settings : RuntimeBase);
            return RuntimeItemCatalog.ReadValue(source, key);
        }
    }
}
