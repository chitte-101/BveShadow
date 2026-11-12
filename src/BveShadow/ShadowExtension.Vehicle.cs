using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;

using BveTypes.ClassWrappers;
using FastMember;
using ObjectiveHarmonyPatch;
using TypeWrapping;

using BveEx.PluginHost;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

namespace BveShadow
{
    /// <summary>
    /// 車両の灯火の指定 (docs/vehicle-syntax.md) を BveEx へつなぐ部分です (車両の仕様 3.6・7 章・8 章・9 章)。
    /// - 拡張機能を読み込んだとき: Vehicle.Load の前処理と、運転台の部品の描画への割り込み (PanelElementHooks) を入れます。
    /// - 車両の読み込み中 (Vehicle.Load の前処理): 実際に読む車両ファイル・パネル・入口の ATS のパスと、読み込みの画面を控えます。
    /// - シナリオを開いたとき (ScenarioCreated): 車両を識別し、指定のファイルを探して読み、計画と状態を作ります。パネルを読んで部品と突き合わせ、隠す集合を作ります。
    ///   キーで数える指定のある車両だけ BVE のキーの通知を、Reverser の条件のある車両だけレバーサーの通知を購読します。
    /// - 毎フレームの描き始め (BVE 自身の景色の描画だけ): 前照灯の状態を決め、Renderer.HighBeam と VehicleHeadlightOff、描く灯の値 (Renderer.Vehicle) と
    ///   車両の原点 (Renderer.TrainOrigin) を書き、隠す集合を差し替えます。確保しません。
    /// - シナリオを閉じたとき・Fail: 隠す集合と通知の購読を外し、セッションを捨てます。
    /// 指定もプリセットも当たらない車両では、今までと同じです (ini の前照灯 2 灯、BveShadow の切り替え、パネルに触らない)。
    /// </summary>
    internal sealed partial class ShadowExtension
    {
        /// <summary>1 つのシナリオで使う車両の灯火です。ScenarioCreated で作り、シナリオを閉じたら捨てます。状態は設定 (ShadowSettings) の外に持ちます。</summary>
        private sealed class VehicleSession
        {
            public VehicleIdentity Identity;
            public VehicleLightPlan Plan;

            /// <summary>
            /// 車両の原点 (前の端の面と車体の中心線、自車の影の箱の寸法) です。指定かプリセットが当たれば、灯と自車の影の箱をここから置きます。
            /// 当たらない車両でも、ini の VehicleOrigin = viewpoint なら ([ViewPoint] から決めたとき) ここから置きます。
            /// </summary>
            public VehicleOrigin Origin;

            public VehicleLightState State;

            /// <summary>描く値 (前照灯の 2 灯とにじみ) を毎フレーム詰める部品です。</summary>
            public VehicleLightOutputBuilder Output;

            /// <summary>
            /// ATS キーの押し始めです。キーで数える指定 (VehicleLightState.NeedsKeys) のある車両だけ、BVE のキーの通知を購読して数えます (KeyWatcher)。
            /// 購読できなければ押し始めが来ないので、キーで数える前照灯の状態とスイッチは Initial のままです (車両の仕様 7.5)。
            /// </summary>
            public readonly KeyEdgeTracker Keys = new KeyEdgeTracker();

            /// <summary>BVE のキーの通知の購読です。キーで数える指定が無いか、購読できなければ null です。シナリオを閉じたら外します。</summary>
            public AtsKeyWatcher KeyWatcher;

            /// <summary>レバーサーの位置の通知の購読です。Reverser の条件が無いか、購読できなければ null です (Reverser の条件は偽)。</summary>
            public ReverserWatcher Reverser;

            /// <summary>BVE のキーの割り当て (ATS キーごとの仮想キーコード) です。ログの「ATS L (0 キー)」に使います。読めなければ null です。</summary>
            public int[] AtsKeyCodes;

            /// <summary>キーとレバーサーの通知の購読を外します。何度呼んでも構いません。</summary>
            public void StopInputs()
            {
                KeyWatcher?.Dispose();
                KeyWatcher = null;
                Reverser?.Dispose();
                Reverser = null;
            }

            /// <summary>ATS プラグインです。読み込まれていなければ null です (前照灯の状態をパネルの値で決める指定は「分からない」になります)。</summary>
            public AtsPlugin Ats;

            /// <summary>隠す部品の表と、マスクごとの隠す部品です (0 と、部品の無いマスクは null)。</summary>
            public HidePanelTable Hides = HidePanelTable.Empty;
            public PanelHideSet[] HideSets = new PanelHideSet[1];

            /// <summary>前照灯の状態の出どころの短い名前です (ats45 など。ログに使います)。出どころが無ければ null です。</summary>
            public string HeadlightSource;

            /// <summary>シナリオで 1 回だけ書くログの印です。</summary>
            public bool LoggedHeadlightKey;
            public bool LoggedFault;
            public int LoggedUnknown;

            /// <summary>前照灯の状態の変化を最後にログに書いた時刻 (Stopwatch の値) です。1 秒に 1 回までにします。</summary>
            public long LastStateLog;

            /// <summary>運転台のパネルファイルと部品を読んだ結果です。HidePanel のある車両と VehicleDebug のときだけ作ります。無ければ null です。</summary>
            public VehiclePanelView Panel;

            /// <summary>最後のフレームで隠した組のマスクです (scene.txt に書くため)。</summary>
            public int LastHideMask;

            /// <summary>VehicleDebug の、押した ATS キーと変わったパネルの番号です。VehicleDebug でなければ null です。</summary>
            public PanelChangeLog ChangeLog;

            /// <summary>前のフレームの灯ごとの点灯のビット列です (VehicleDebug で、急行灯・標識灯・尾灯の点灯の変わり目を書くため)。</summary>
            public int PreviousLitMask;
        }

        /// <summary>Vehicle.Load の前処理で控えた値です。次の ScenarioCreated で 1 回だけ使います。</summary>
        private sealed class VehicleLoadCapture
        {
            public string VehiclePath;
            public string PanelPath;
            public string AtsPath;

            /// <summary>BVE の読み込みの画面 (LoadingProgressForm) の実体です。致命的なエラーを読み込みエラーの一覧に出すのに使います。</summary>
            public object Form;
        }

        /// <summary>
        /// BVE のレバーサーの位置を、変わったときの通知 (HandleSet.ReverserChanged) で控えます (車両の仕様 9.3 の KeyWhen と、5.7 の Reverser の条件)。
        /// 毎フレームラッパーから位置を取り出すと確保しうるので、通知で値を持っておき、毎フレームは int を読むだけにします。
        /// Reverser の条件がある車両だけ、シナリオを開いたときに作り、シナリオを閉じたら外します。
        /// 見るのは ATS プラグインに渡る運転士のハンドル (AtsPlugin.Handles) です。設計 9.3 は ATS の指示を当てたハンドル (AtsHandles) としていますが、
        /// ReverserChanged は「レバーサーが扱われたとき」の通知で、運転士のハンドルで確かに来るためです。プラグインが読み込まれていなくても、
        /// 運転士がレバーサーを動かせば変わります。
        /// </summary>
        private sealed class ReverserWatcher : IDisposable
        {
            private HandleSet handles;
            private readonly EventHandler<ValueEventArgs<int>> handler;
            private volatile int position;

            public ReverserWatcher(HandleSet handles)
            {
                this.handles = handles ?? throw new ArgumentNullException(nameof(handles));
                handler = OnChanged;
                position = (int)ToSet((int)handles.ReverserPosition);
                handles.ReverserChanged += handler;
            }

            /// <summary>今のレバーサーの位置です。</summary>
            public ReverserSet Position => (ReverserSet)position;

            private void OnChanged(object sender, ValueEventArgs<int> e)
            {
                try
                {
                    // 通知の値 (B = −1、N = 0、F = 1) を使います。通知の値が無いときだけ、ハンドルの今の位置を読みます。
                    HandleSet source = handles;
                    if (e != null) position = (int)ToSet(e.Value);
                    else if (source != null) position = (int)ToSet((int)source.ReverserPosition);
                }
                catch (Exception)
                {
                    // 読めなければ「分からない」にして、Reverser の条件を偽にします。
                    position = (int)ReverserSet.None;
                }
            }

            /// <summary>BVE のレバーサーの値 (ReverserPosition の B = −1、N = 0、F = 1) を、条件の位置にします。</summary>
            private static ReverserSet ToSet(int value)
                => value == (int)ReverserPosition.F ? ReverserSet.Forward : value == (int)ReverserPosition.B ? ReverserSet.Backward : ReverserSet.Neutral;

            public void Dispose()
            {
                HandleSet source = handles;
                handles = null;
                if (source is null) return;
                try { source.ReverserChanged -= handler; }
                catch (Exception) { }
            }
        }

        private VehicleSession CurrentVehicle;

        /// <summary>走行中に車両の灯火の処理で例外が起きたかどうかです。真ならそのシナリオでは車両の指定を止めます (影の描画は続けます)。</summary>
        private bool VehicleFailed;

        private VehicleLoadCapture LoadedVehicle;

        /// <summary>
        /// BveShadow の切り替えのビーム (HeadlightKey・一時停止の画面・ini の HeadlightBeam) です。車両の状態とは別に持ち、
        /// 車両の状態が分からないとき (と指定の無い車両) は、これを描きます。
        /// </summary>
        private bool BveShadowHighBeam = true;

        /// <summary>TS HUD の「急行灯・尾灯の光」の「車両に合わせる」と「点ける」です (「消す」は ini の VehicleLamps = false)。BVE を閉じるまで保ちます。</summary>
        private VehicleLampChoice LampChoice = VehicleLampChoice.Vehicle;

        // ---- 割り込み ---------------------------------------------------------------------

        /// <summary>車両の読み込み (Vehicle.Load) に割り込み、シナリオの読み終わりを受けます。拡張機能を読み込んだときに 1 回だけ呼びます。</summary>
        private void PatchVehicleLoading()
        {
            try
            {
                FastMethod load = BveHacker.BveTypes.GetClassInfoOf<Vehicle>().GetSourceMethodOf(nameof(Vehicle.Load));
                AddPatch(load, PatchType.Prefix, OnVehicleLoading);
            }
            catch (Exception ex)
            {
                Log.Write("車両の読み込み (Vehicle.Load) に割り込めません。車両ファイルのパスは、シナリオの車両の欄から求めます。", ex);
            }
            BveHacker.ScenarioCreated += OnVehicleScenarioCreated;
        }

        /// <summary>
        /// 運転台の部品の描画に割り込みます (車両の仕様 8.1・8.2)。部品の描画に割り込めなければ、運転台の描画の間だけ一覧から抜く予備の方法にし、
        /// それも駄目なら隠すのをやめます (灯とハイ・ローの追従はそのまま動きます)。拡張機能を読み込んだときに 1 回だけ呼びます。
        /// </summary>
        private void PatchPanelElements()
        {
            // ini の VehicleProfile = off では車両の指定を読まず、隠す部品もできないので、割り込みも入れません (今の版と同じ描き方にするため)。
            if (FileSettings.VehicleProfile == "off") return;

            ClassMemberSet element = null, panel = null;
            try { element = BveHacker.BveTypes.GetClassInfoOf<VehiclePanelElement>(); }
            catch (Exception) { }
            try { panel = BveHacker.BveTypes.GetClassInfoOf<VehiclePanel>(); }
            catch (Exception) { }

            bool forceList = FileSettings.VehiclePanelHideMethod == "list";
            PanelHideMethod method;
            string error;
            try
            {
                method = PanelElementHooks.TryInstall(element, panel, forceList, out error);
            }
            catch (Exception ex)
            {
                method = PanelHideMethod.None;
                error = ex.GetType().Name + ": " + ex.Message;
            }

            switch (method)
            {
                case PanelHideMethod.ElementDraw:
                    Log.Write($"運転台の部品の描画メソッド {PanelElementHooks.PatchedCount} 個に割り込みました (車両の指定の HidePanel で、運転台の光の絵を隠すのに使います)。"
                        + (error != null ? " " + error + "。" : string.Empty));
                    break;
                case PanelHideMethod.PanelList:
                    Log.Write(forceList
                        ? "VehiclePanelHideMethod = list なので、運転台の光の絵は、運転台を描く間だけ部品の一覧から抜いて隠します。"
                        : "運転台の部品の描画に割り込めないので、運転台の光の絵は、運転台を描く間だけ部品の一覧から抜いて隠します。" + (error != null ? " " + error + "。" : string.Empty));
                    break;
                default:
                    Log.Write("運転台の部品の描画に割り込めないので、車両の指定の HidePanel は使いません (運転台の光の絵は隠しません。灯とハイ・ローの追従は動きます)。"
                        + (error != null ? " " + error + "。" : string.Empty));
                    break;
            }
        }

        private PatchInvokationResult OnVehicleLoading(object sender, PatchInvokedEventArgs e)
        {
            try
            {
                var capture = new VehicleLoadCapture();
                if (e.Args.Length > 0) capture.Form = e.Args[0];
                if (e.Args.Length > 1 && e.Args[1] != null)
                {
                    VehicleFile file = VehicleFile.FromSource(e.Args[1]);
                    capture.VehiclePath = file.Path;
                    capture.PanelPath = file.PanelPath;
                    capture.AtsPath = file.AtsPluginPath;
                }
                LoadedVehicle = capture;
            }
            catch (Exception ex)
            {
                LoadedVehicle = null;
                if (Settings.VehicleDebug) Log.Write("車両の読み込み中に、車両ファイルのパスを控えられませんでした。", ex);
            }
            return PatchInvokationResult.DoNothing(e);
        }

        // ---- シナリオを開いたとき ---------------------------------------------------------

        private void OnVehicleScenarioCreated(ScenarioCreatedEventArgs e)
        {
            // 控えた値は、このシナリオで 1 回だけ使います (F5 の読み直しで Vehicle.Load が来なかったとき、前の車両を使わないため)。
            VehicleLoadCapture loaded = LoadedVehicle;
            LoadedVehicle = null;
            // BVE のシナリオを開く処理へ例外を出さないよう、全体を囲みます。
            try
            {
                DropVehicleSession();
                VehicleFailed = false;
                PanelElementHooks.ResetFault();

                // ファイルを読むかどうかは、ini に書いた VehicleProfile だけで決めます (運転中に切っても、次のシナリオでは読みます)。
                if (FileSettings.VehicleProfile == "off")
                {
                    Log.Write("BveShadow.ini の VehicleProfile = off なので、車両の灯火の指定を探しません (前照灯は今までどおり、ini の 2 灯と BveShadow の切り替えです)。");
                    return;
                }

                CurrentVehicle = BuildVehicleSession(e.Scenario, loaded);
            }
            catch (Exception ex)
            {
                try
                {
                    DropVehicleSession();
                }
                catch (Exception)
                {
                }
                Log.Write("車両の灯火の指定を読めませんでした。この車両では指定を使いません (前照灯は BveShadow の切り替えです)。", ex);
            }
        }

        /// <summary>
        /// 車両を識別し (車両の仕様 3.7)、指定のファイルを探して読み、Target を判定して重ね、計画と状態を作ります。
        /// HidePanel があれば、パネルファイルを読んで部品と突き合わせ、隠す集合を作ります。ATS プラグインを控え、ログを書きます。
        /// </summary>
        private VehicleSession BuildVehicleSession(Scenario scenario, VehicleLoadCapture loaded)
        {
            // VehicleDebug は、シナリオを開いたときの値で決めます (部品の表と下書きを書き、キーの通知を購読するため)。
            bool debug = Settings.VehicleDebug;
            var notes = new List<string>();
            VehicleIdentity identity = IdentifyVehicle(loaded, notes);
            identity.Dimensions = ReadVehicleDimensions(scenario, notes);

            // V0 には BveShadow.dll に入れたプリセットも入れます (BveShadow.dll だけを置いても、C-ATS と keisei.dll の車両に当たります)。
            List<VehicleFileRef> found = VehicleCatalog.FindFiles(identity, ExtensionDirectory, FileSettings.VehicleProfile, notes, BuiltInPresets.Embedded);
            var diag = new ProfileDiagnostics();
            var files = new List<VehicleProfileFile>();
            var fileMessages = new Dictionary<VehicleProfileFile, IReadOnlyList<ProfileMessage>>();
            foreach (VehicleFileRef reference in found)
            {
                VehicleProfileFile file = VehicleCatalog.Load(reference, out IReadOnlyList<ProfileMessage> messages);
                if (file is null)
                {
                    // 致命的なエラー (と置き場所の誤り) は、Target を判定できないので、どの車両でも知らせます。
                    diag.AddRange(messages);
                    continue;
                }
                files.Add(file);
                fileMessages[file] = messages;
            }

            var planDiag = new ProfileDiagnostics();
            VehicleLightPlan plan = VehicleLightPlan.Build(files, identity, Settings, planDiag);
            // 当たらないファイルの警告は、ほかの車両のためのものなので出しません (当たらなかった理由は計画が情報に書きます)。
            foreach (VehicleFileMatch match in plan.Files)
                if (match.Matched && fileMessages.TryGetValue(match.File, out IReadOnlyList<ProfileMessage> messages)) diag.AddRange(messages);
            diag.AddRange(planDiag.Messages);

            var session = new VehicleSession
            {
                Identity = identity,
                Plan = plan,
                Origin = VehicleOrigin.Resolve(plan, identity.Dimensions, Settings),
                State = new VehicleLightState(plan),
                Output = new VehicleLightOutputBuilder(plan),
                // 物理キーの名前は、ATS キーを書いた車両と VehicleDebug のログにだけ使います。
                AtsKeyCodes = MentionsAtsKeys(plan) || debug ? ReadAtsKeyCodes() : null,
            };
            session.HeadlightSource = DescribeHeadlightSource(plan.HeadlightState, session.AtsKeyCodes);
            session.Ats = ReadAtsPlugin(scenario, notes);
            StartVehicleInputs(scenario, session, notes, debug);
            try
            {
                // パネルファイルと部品は、HidePanel のある車両と VehicleDebug のときだけ読みます (ほかの車両では何も読みません)。
                if (plan.HidePanels.Length > 0 || debug) session.Panel = ReadVehiclePanel(scenario, identity.PanelPath);
                if (plan.HidePanels.Length > 0) BuildPanelHides(session, diag);
                // Line・Element の HidePanel を、何枚ものパネルに当たりうるファイルに書いたときの情報です (車両の仕様 5.9)。
                foreach (KeyValuePair<HidePanelPlan, string> note in VehicleReport.LineElementNotes(plan)) diag.Info(note.Key.File, note.Key.Line, 0, note.Value);

                foreach (string note in notes) Log.Write("車両の指定: " + note);
                ReportVehicleSession(session);
                ReportVehicleDiagnostics(diag, loaded?.Form);
                if (debug) StartVehicleDebug(session);
            }
            catch (Exception)
            {
                // セッションはまだ CurrentVehicle に入っていないので、ここで購読を外します (外さないと BVE を閉じるまで通知を受け続けます)。
                session.StopInputs();
                throw;
            }
            return session;
        }

        /// <summary>
        /// 車両ファイル・パネル・入口の ATS を決めます。第一は Vehicle.Load で控えた値 (BVE が Ats32・Ats64 を選んだあとの値)、
        /// 予備はシナリオの車両の欄 (ScenarioInfo.VehicleFiles.SelectedFile) の車両ファイルを自分で読んだ値です。
        /// </summary>
        private VehicleIdentity IdentifyVehicle(VehicleLoadCapture loaded, List<string> notes)
        {
            string title = null, scenarioPath = null, selected = null;
            try
            {
                ScenarioInfo info = BveHacker.ScenarioInfo;
                title = info?.VehicleTitle;
                scenarioPath = info?.Path;
                selected = SelectedVehiclePath(info);
            }
            catch (Exception)
            {
            }

            if (loaded != null && !string.IsNullOrWhiteSpace(loaded.VehiclePath))
            {
                VehicleIdentity identity = VehicleIdentity.Create(loaded.VehiclePath, loaded.PanelPath, loaded.AtsPath, title, scenarioPath, notes);
                identity.Source = "Vehicle.Load から";
                if (selected != null && !string.Equals(PathPattern.Normalize(selected), identity.VehiclePath, StringComparison.OrdinalIgnoreCase))
                    notes.Add($"シナリオの車両の欄 ({PathPattern.Normalize(selected)}) と、実際に読み込んだ車両ファイルが違います。実際に読み込んだ方を使います。");
                return identity;
            }

            if (selected != null)
            {
                VehicleFileInfo file = VehicleFileInfo.Read(selected, out string reason);
                if (file != null) return VehicleIdentity.FromVehicleFile(file, Environment.Is64BitProcess, title, scenarioPath, notes);
                notes.Add($"車両ファイル {selected} を読めませんでした ({reason})。パネルと ATS の Target は当たりません。");
                return new VehicleIdentity(selected, null, null, null, title, scenarioPath) { Source = "シナリオの車両の欄から" };
            }

            notes.Add("車両ファイルのパスが分かりません。車両のフォルダーの BveShadow.Vehicle.txt と、Vehicle・Panel・AtsPlugin の Target は使えません。");
            return new VehicleIdentity(null, null, null, null, title, scenarioPath) { Source = "分かりません" };
        }

        /// <summary>シナリオの「Vehicle =」から選ばれた車両ファイルのパスです。相対ならシナリオのフォルダーと合わせます。分からなければ null です。</summary>
        private static string SelectedVehiclePath(ScenarioInfo info)
        {
            string selected = info?.VehicleFiles?.SelectedFile?.Path;
            if (string.IsNullOrWhiteSpace(selected)) return null;
            string text = selected.Trim();
            try
            {
                if (!Path.IsPathRooted(text) && !string.IsNullOrEmpty(info.DirectoryName)) text = Path.Combine(info.DirectoryName, text);
            }
            catch (ArgumentException)
            {
            }
            return text;
        }

        /// <summary>自列車の寸法 (1 両の長さ、両数、[ViewPoint]) を 1 回だけ読みます。読めなかった値は分からないままにします。</summary>
        private static VehicleDimensions ReadVehicleDimensions(Scenario scenario, List<string> notes)
        {
            VehicleDimensions dimensions = VehicleDimensions.Unknown;
            try
            {
                VehicleDynamics dynamics = scenario.Vehicle.Dynamics;
                dimensions.CarLength = dynamics.CarLength;
                double count = dynamics.MotorCar.Count + dynamics.TrailerCar.Count;
                dimensions.CarCount = count >= 1 && count < 1000 ? (int)Math.Round(count) : 0;
            }
            catch (Exception)
            {
                notes.Add("編成の長さを読めませんでした。ini の OwnTrainLength を使います。");
            }
            try
            {
                SixDof viewPoint = scenario.Vehicle.Vibration.ViewPoint;
                dimensions.ViewPointX = viewPoint.X;
                dimensions.ViewPointY = viewPoint.Y;
                dimensions.ViewPointZ = viewPoint.Z;
                dimensions.HasViewPoint = true;
            }
            catch (Exception)
            {
                notes.Add("運転士の視点 ([ViewPoint]) を読めませんでした。灯の原点は ini の OwnTrainNose から決めます。");
            }
            return dimensions;
        }

        /// <summary>ATS プラグインを 1 回だけ取ります (たどるたびにラッパーが作られるため)。読み込まれていなければ null です。</summary>
        private static AtsPlugin ReadAtsPlugin(Scenario scenario, List<string> notes)
        {
            try
            {
                AtsPlugin ats = scenario.Vehicle.Instruments.AtsPlugin;
                return ats != null && ats.IsPluginLoaded ? ats : null;
            }
            catch (Exception ex)
            {
                notes.Add("ATS プラグインを読めませんでした (" + ex.Message + ")。パネルの値で決める指定は使えません。");
                return null;
            }
        }

        // ---- キーとレバーサー (車両の仕様 9.3) ------------------------------------------------

        /// <summary>
        /// キーで数える指定 (キーだけの HeadlightState か、AtsKey のスイッチ) のある車両だけ、BVE のキーの通知を購読します。
        /// Reverser の条件のある車両だけ、レバーサーの位置の通知を購読します。どちらも購読できなければ、その値は初めのまま (キー) か
        /// 「分からない」(レバーサー。条件は偽) で、車両の灯火のほかの処理はそのまま動きます (7.5)。シナリオを閉じたら外します (StopInputs)。
        /// </summary>
        private void StartVehicleInputs(Scenario scenario, VehicleSession session, List<string> notes, bool debug)
        {
            VehicleLightState state = session.State;
            // VehicleDebug では、キーで数える指定が無くても購読します (押した ATS キーと変わったパネルの番号をログに書くため)。
            if (state.NeedsKeys || debug)
            {
                session.KeyWatcher = AtsKeyWatcher.Start(ReadInputManager(), session.Keys, out string error);
                if (session.KeyWatcher is null && state.NeedsKeys)
                    notes.Add($"BVE のキーの通知を受けられません ({error})。キーで数える前照灯の状態とスイッチは、初めの値 (Initial) のままです。");
                else if (session.KeyWatcher is null)
                    notes.Add($"BVE のキーの通知を受けられません ({error})。");
            }

            if (state.UsesReverser)
            {
                try
                {
                    session.Reverser = new ReverserWatcher(scenario.Vehicle.Instruments.AtsPlugin.Handles);
                }
                catch (Exception ex)
                {
                    session.Reverser = null;
                    notes.Add("レバーサーの位置の通知を受けられません (" + ex.Message + ")。Reverser の条件はいつも偽です。");
                }
            }
        }

        /// <summary>
        /// BVE のキーの受け口 (BveTypes の InputManager) です。IBveHacker.InputManager、取れなければ MainForm.InputManager を使います。
        /// どちらの型も BVE 同梱の Mackoy.IInputDevice.dll の型を持つので、名前で参照せず反射で読みます。取れなければ null です。
        /// </summary>
        private object ReadInputManager()
        {
            object manager = ReadProperty(BveHacker, typeof(IBveHacker), "InputManager");
            if (manager != null) return manager;
            return ReadProperty(ReadProperty(BveHacker, typeof(IBveHacker), "MainForm"), null, "InputManager");
        }

        /// <summary>
        /// BVE の設定 (IBveHacker.Preferences) から、ATS キーの割り当て (仮想キーコード) を読みます。ログの「ATS L (0 キー)」に使います。
        /// Preferences の型は BVE 同梱の Mackoy.XmlInterfaces.dll にあるので、反射で読みます。読めなければ null です。
        /// </summary>
        private int[] ReadAtsKeyCodes() => AtsKeyWatcher.ReadAtsKeyCodes(ReadProperty(BveHacker, typeof(IBveHacker), "Preferences"));

        /// <summary>target の公開のプロパティ name を読みます。declaringType を渡せば、その型 (インターフェース) のプロパティとして読みます。読めなければ null です。</summary>
        private static object ReadProperty(object target, Type declaringType, string name)
        {
            if (target is null) return null;
            try
            {
                PropertyInfo property = (declaringType ?? target.GetType()).GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
                return property != null && property.GetIndexParameters().Length == 0 ? property.GetValue(target, null) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>計画に ATS キー (HeadlightState の PowerKey・BeamKey、DefineSwitch の AtsKey) を書いたものがあるかどうかです。</summary>
        private static bool MentionsAtsKeys(VehicleLightPlan plan)
        {
            if (plan.HeadlightState != null && plan.HeadlightState.HasKeys) return true;
            foreach (SwitchPlan sw in plan.Switches ?? new SwitchPlan[0])
                if (sw.AtsKey >= 0) return true;
            return false;
        }

        /// <summary>
        /// 読んだパネルファイルと運転台の部品に HidePanel を当てて、マスクごとの隠す部品を作ります (車両の仕様 8.3〜8.6)。
        /// パネルファイルを読めなければ Element・Line だけを使わず、部品の値を読めなければそのシナリオでは隠しません (8.2 の 3)。
        /// </summary>
        private void BuildPanelHides(VehicleSession session, ProfileDiagnostics diag)
        {
            string panelPath = session.Identity.PanelPath;
            VehiclePanelView view = session.Panel;
            if (view.File is null) Log.Write($"車両の指定: パネルファイル {panelPath ?? "(分かりません)"} を読めませんでした ({view.Reason})。HidePanel の Element と Line は使いません。");
            if (view.Elements is null)
            {
                Log.Write("車両の指定: 運転台の部品を読めませんでした。このシナリオでは運転台の光の絵を隠しません。"
                    + (view.ElementsError != null ? Environment.NewLine + view.ElementsError : string.Empty));
                return;
            }

            HidePanelTable table = HidePanelResolver.Resolve(session.Plan.HidePanels, session.Plan.Lamps, panelPath, view.File, view.Elements, view.Match, view.Sizes, diag);
            session.Hides = table;
            session.HideSets = BuildHideSets(table, view.Elements);
            PanelElementHooks.SetPanel(view.Source, view.List);
        }

        /// <summary>
        /// 運転台の部品を、BveEx の型を持たない記述 (PanelElementInfo) にします。番号は部品の一覧 (VehiclePanel.Elements) の番号と同じです
        /// (一覧の getter は呼ぶたびに包み直すので、1 回だけ取ります)。
        /// </summary>
        private List<PanelElementInfo> ReadPanelElements(Scenario scenario, out object panelSource, out IList list)
        {
            VehiclePanel panel = scenario.Vehicle.Panel;
            panelSource = panel.Src;
            list = panel.Elements.Src as IList;
            if (list is null) throw new InvalidOperationException("運転台の部品の一覧を読めません。");
            VehicleStateStore store = panel.StateStore;
            double[] ats = store.PanelArray;
            double[] speed = store.Speed;
            double[] current = store.Current;
            double[] bc = store.BcPressure;
            double[] mr = store.MrPressure;
            double[] sap = store.SapPressure;
            double[] bp = store.BpPressure;
            double[] er = store.ErPressure;

            var elements = new List<PanelElementInfo>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                object source = list[i];
                if (source is null)
                {
                    elements.Add(null);
                    continue;
                }
                VehiclePanelElement element = VehiclePanelElement.FromSource(source);
                double[] subject = element.Subject;
                PanelSubjectArray array = PanelSubjectArray.Other;
                if (subject != null)
                {
                    if (ReferenceEquals(subject, ats)) array = PanelSubjectArray.Ats;
                    else if (ReferenceEquals(subject, speed)) array = PanelSubjectArray.Speed;
                    else if (ReferenceEquals(subject, current)) array = PanelSubjectArray.Current;
                    else if (ReferenceEquals(subject, bc)) array = PanelSubjectArray.BcPressure;
                    else if (ReferenceEquals(subject, mr)) array = PanelSubjectArray.MrPressure;
                    else if (ReferenceEquals(subject, sap)) array = PanelSubjectArray.SapPressure;
                    else if (ReferenceEquals(subject, bp)) array = PanelSubjectArray.BpPressure;
                    else if (ReferenceEquals(subject, er)) array = PanelSubjectArray.ErPressure;
                }
                System.Drawing.Rectangle rectangle = element.ImageRectangle;
                elements.Add(new PanelElementInfo
                {
                    Kind = ElementKindOf(source),
                    SubjectArray = array,
                    SubjectIndex = element.SubjectIndex,
                    DaytimeImagePath = NormalizeImagePath(element.DaytimeImagePath),
                    NighttimeImagePath = NormalizeImagePath(element.NighttimeImagePath),
                    HasLocation = true,
                    X = rectangle.X,
                    Y = rectangle.Y,
                    Width = rectangle.Width,
                    Height = rectangle.Height,
                    Layer = element.Layer,
                    Source = source,
                });
            }
            return elements;
        }

        /// <summary>部品の種類です。BveTypes のラッパーの型で見分けます。分からなければ null です (突き合わせでは、どの種類とも結びます)。</summary>
        private PanelElementKind? ElementKindOf(object source)
        {
            if (!BveHacker.BveTypes.TryGetWrapperTypeOf(source.GetType(), out Type wrapper) || wrapper is null) return null;
            if (wrapper == typeof(PilotLamp)) return PanelElementKind.PilotLamp;
            if (wrapper == typeof(Needle)) return PanelElementKind.Needle;
            if (wrapper == typeof(DigitalNumber)) return PanelElementKind.DigitalNumber;
            if (wrapper == typeof(DigitalGauge)) return PanelElementKind.DigitalGauge;
            return null;
        }

        private static string NormalizeImagePath(string path) => string.IsNullOrWhiteSpace(path) ? null : PathPattern.Normalize(path);

        /// <summary>
        /// マスクごとの隠す部品を、シナリオを開いたときに全部作ります (多くて 256 個)。毎フレームはマスクで 1 つを選んで差し替えるだけです。
        /// 部品の番号は部品の一覧の番号と同じなので、予備の方法 (一覧から抜く) にもそのまま使えます。
        /// </summary>
        private static PanelHideSet[] BuildHideSets(HidePanelTable table, List<PanelElementInfo> elements)
        {
            var sets = new PanelHideSet[table.AllMask + 1];
            for (int mask = 1; mask <= table.AllMask; mask++)
            {
                int[] indices = table.IndicesFor(mask);
                if (indices.Length == 0) continue;
                var hidden = new HashSet<object>(new ReferenceComparer());
                var listIndices = new int[indices.Length];
                var items = new object[indices.Length];
                for (int k = 0; k < indices.Length; k++)
                {
                    object source = elements[indices[k]].Source;
                    hidden.Add(source);
                    listIndices[k] = indices[k];
                    items[k] = source;
                }
                sets[mask] = new PanelHideSet(hidden, listIndices, items);
            }
            return sets;
        }

        /// <summary>
        /// 前照灯の状態の出どころの短い名前です (Subject = ats45 なら ats45、条件なら番号を並べ、キーだけなら「ATS L (0 キー)」のような ATS キーの名前)。
        /// codes は BVE のキーの割り当て (読めなければ null で、物理キーの名前を添えません)。出どころが無ければ null です。
        /// </summary>
        private static string DescribeHeadlightSource(HeadlightStatePlan state, int[] codes)
        {
            if (state is null) return null;
            if (state.Subject >= 0) return "ats" + state.Subject.ToString(CultureInfo.InvariantCulture);
            var indices = new SortedSet<int>();
            foreach (ConditionSpec[] list in new[] { state.On, state.Off, state.Low, state.High })
                foreach (ConditionSpec condition in list)
                    if (condition.Kind == ConditionKind.Panel && condition.PanelIndex >= 0) indices.Add(condition.PanelIndex);
            var parts = new List<string>();
            foreach (int index in indices) parts.Add("ats" + index.ToString(CultureInfo.InvariantCulture));
            if (parts.Count > 0) return string.Join("・", parts);
            if (state.PowerKey >= 0) parts.Add(AtsKeyWatcher.Describe(state.PowerKey, codes));
            if (state.BeamKey >= 0 && state.BeamKey != state.PowerKey) parts.Add(AtsKeyWatcher.Describe(state.BeamKey, codes));
            return parts.Count > 0 ? string.Join("・", parts) : "車両の条件";
        }

        /// <summary>キーで数える物 (前照灯の PowerKey・BeamKey と、スイッチの AtsKey) を「点灯と消灯 ATS L (0 キー)」のように並べます (ログに使います)。</summary>
        private static string DescribeWatchedKeys(VehicleSession session)
        {
            var parts = new List<string>();
            HeadlightStatePlan state = session.Plan.HeadlightState;
            if (state != null && session.State.HasVehicleSource && !session.State.UsesPanelConditions)
            {
                if (state.PowerKey >= 0) parts.Add("点灯と消灯 " + AtsKeyWatcher.Describe(state.PowerKey, session.AtsKeyCodes));
                if (state.BeamKey >= 0 && state.BeamKey != state.PowerKey) parts.Add("ハイとロー " + AtsKeyWatcher.Describe(state.BeamKey, session.AtsKeyCodes));
            }
            foreach (SwitchPlan sw in session.Plan.Switches ?? new SwitchPlan[0])
                if (sw.Source == SwitchSource.Key && sw.AtsKey >= 0) parts.Add($"スイッチ「{sw.Name}」 " + AtsKeyWatcher.Describe(sw.AtsKey, session.AtsKeyCodes));
            return parts.Count > 0 ? string.Join("、", parts) : "なし";
        }

        // ---- ログ -------------------------------------------------------------------------

        /// <summary>シナリオを開いたときに、識別・寸法・当たったファイル・前照灯の状態の出どころ・灯・隠す部品をログに書きます (車両の仕様 12.1 の要点)。</summary>
        private void ReportVehicleSession(VehicleSession session)
        {
            VehicleIdentity identity = session.Identity;
            VehicleLightPlan plan = session.Plan;
            Log.Write($"車両の指定: 車両 {identity.VehiclePath ?? "(分かりません)"} ({identity.Source ?? "?"})");

            string ats;
            if (identity.AtsPath is null) ats = "ATS プラグインの指定はありません";
            else ats = $"ATS {identity.AtsPath} (モジュール: {identity.DescribeModules()})";
            string panelArray;
            try
            {
                // 【未確認 U8】DetailManager の車両で、プラグインの配列 (int[]) と運転台の配列 (double[]) のどちらが長いかを見るため、両方の長さを書きます。
                int[] values = session.Ats?.PanelArray;
                double[] shown = session.Ats?.StateStore?.PanelArray;
                panelArray = session.Ats is null ? "ATS プラグインは読み込まれていません"
                    : $"パネルの値の配列の長さ {values?.Length ?? 0} (運転台の配列 {shown?.Length ?? 0})";
            }
            catch (Exception)
            {
                panelArray = "パネルの値の配列を読めません";
            }
            // パネルファイルを読んだ車両 (HidePanel のある車両と VehicleDebug) では、見出し・文字コード・節の数と、部品と結び付いた数も書きます。
            VehiclePanelView view = session.Panel;
            string panel = view?.File != null ? VehicleReport.DescribePanel(view.File, view.Match) : identity.PanelPath ?? "(分かりません)";
            Log.Write($"車両の指定: パネル {panel}、{ats}。{panelArray}。");

            VehicleDimensions d = identity.Dimensions;
            string train = d.CarCount > 0 && d.CarLength > 0
                ? $"編成 {Fmt(d.CarLength)} m × {d.CarCount} 両 = {Fmt(d.TrainLength)} m"
                : "編成の長さは分かりません";
            string viewPoint = d.HasViewPoint ? $"視点 X {Fmt(d.ViewPointX)} Y {Fmt(d.ViewPointY)} Z {Fmt(d.ViewPointZ)}" : "視点は分かりません";
            Log.Write($"車両の指定: {train}。{viewPoint} → {session.Origin.Describe(Settings.VehicleOrigin)}");

            int used = 0;
            foreach (VehicleFileMatch match in plan.Files)
            {
                if (!match.Matched) continue;
                used++;
                Log.Write($"車両の指定: ファイル [{VehicleProfileCompiler.LayerName(match.File.Layer)}] {match.File.Path} ({match.Reason}){(match.File.BuiltIn ? " (BveShadow.dll に同梱)" : "")}");
            }
            if (used == 0) Log.Write("車両の指定: この車両に当たる指定もプリセットもありません。今までどおり、ini の前照灯 2 灯と BveShadow の切り替えを使います。");
            // AtsModule は当たったのに、確かめていない版のプラグインだったプリセットです (keisei.dll の別のビルドなど)。
            foreach (PresetNearMiss miss in VehicleReport.PresetNearMisses(plan, identity)) Log.Write("車両の指定: " + VehicleReport.DescribeNearMiss(miss));

            VehicleLightState state = session.State;
            if (!state.HasVehicleSource)
                Log.Write("車両の指定: 前照灯の状態の指定が無いので、ハイとローは BveShadow の切り替え (HeadlightKey と一時停止の画面) で決めます。");
            else if (Settings.HeadlightControlByBveShadow)
                Log.Write($"車両の指定: 前照灯の状態は車両 ({session.HeadlightSource}) から分かりますが、HeadlightControl = bveshadow なので BveShadow の切り替えで決めます。");
            else
                Log.Write($"車両の指定: 前照灯の状態は車両 ({session.HeadlightSource}) に従います。HeadlightKey ({Settings.HeadlightKey}) はこの車両では使いません。");
            if (state.HasVehicleSource) Log.Write("車両の指定: 前照灯の状態: " + VehicleReport.DescribeHeadlightState(plan.HeadlightState, session.AtsKeyCodes));
            if (state.NeedsKeys && session.KeyWatcher != null)
                Log.Write($"車両の指定: BVE のキーの通知で、ATS キーの押し始めを数えます ({DescribeWatchedKeys(session)})。"
                    + "キーの割り当てと入力機器のボタンにもそのまま従います。シナリオを開いたときと駅ジャンプのあとは、初めの値 (Initial) から数えます。");
            if (state.UsesReverser)
                Log.Write(session.Reverser != null
                    ? $"車両の指定: Reverser の条件のために、レバーサーの位置の通知を受けます (今は {ReverserName(session.Reverser.Position)})。"
                    : "車両の指定: Reverser の条件がありますが、レバーサーの位置が分からないので、その条件はいつも偽です。");
            if (state.PanelIndices.Length > 0 && session.Ats != null) WarnPanelIndices(session);

            if (!plan.HasAnyProfile)
                Log.Write(session.Origin.Source == VehicleOriginSource.ViewPoint
                    ? "車両の指定: 前照灯は今までどおり ini の 2 灯 (HeadlightHeight・HeadlightSpacing) に描きます。前の端と中心線は、VehicleOrigin = viewpoint なので [ViewPoint] から決めます (自車の影の箱も)。"
                    : "車両の指定: 前照灯は今までどおり ini の 2 灯 (HeadlightHeight・HeadlightSpacing・OwnTrainNose) に描きます。");
            else
            {
                VehicleLightOutputBuilder output = session.Output;
                int rear = plan.GlowCount - output.DrawableGlowCount;
                Log.Write($"車両の指定: 前照灯 {plan.HeadlightCount} 灯{(plan.ImplicitHeadlight ? " (ini から作った暗黙の前照灯)" : string.Empty)} を、2 灯にまとめたビームで描きます。"
                    + $"急行灯・標識灯・尾灯 {plan.GlowCount} 灯は、灯の近くだけを照らすにじみで、見えるものを 1 フレームに 4 灯まで描きます"
                    + (rear > 0
                        ? $" (後ろの端の {rear} 灯は、編成が {VehicleLightOutputBuilder.MaxRearTrainLength.ToString("0", CultureInfo.InvariantCulture)} m より長いか、長さが分からないので描きません。"
                            + "その灯の光の絵も隠しません)"
                        : string.Empty) + "。");
                // 灯ごとの位置・色・点く条件と、正面から見た並びです (左右の取り違えを見つけるため)。
                foreach (string line in VehicleReport.DescribeLamps(plan, null)) Log.Write("車両の指定: " + line);
                foreach (string line in VehicleReport.FrontView(plan)) Log.Write("車両の指定: " + line);
                // 古い ini (HeadlightColor = halogen など) のままの利用者に、車両の色の使い方を 1 回だけ知らせます (車両の仕様 7.4)。
                string colorHint = VehicleReport.HeadlightColorHint(plan, Settings);
                if (colorHint != null && !LoggedHeadlightColorHint)
                {
                    LoggedHeadlightColorHint = true;
                    Log.Write("車両の指定: " + colorHint);
                }
            }

            HidePanelTable table = session.Hides;
            foreach (string line in VehicleReport.DescribeHidePanels(table, view?.File, view?.Match, view?.Sizes)) Log.Write("車両の指定: " + line);
            if (!table.IsEmpty)
            {
                int all = table.IndicesFor(table.AllMask).Length;
                Log.Write($"車両の指定: 運転台の光の絵 {all} 個を、BveShadow がその灯を描いている間だけ隠します ({PanelHideMethodName(PanelElementHooks.Method)}。VehiclePanelHide = {Settings.VehiclePanelHide})。");
            }
            // BVE の部品が見つからない節です (画像が無いなど)。その節を指す HidePanel には、別に警告が出ています。
            foreach (string line in VehicleReport.DescribeUnmatched(view?.Match)) Log.Write("車両の指定: " + line);
        }

        /// <summary>条件とスイッチが読むパネルの番号のうち、ATS プラグインの配列の外の番号を 1 回だけ警告します (その条件はいつも偽です)。</summary>
        private static void WarnPanelIndices(VehicleSession session)
        {
            int[] values;
            try
            {
                values = session.Ats.PanelArray;
            }
            catch (Exception)
            {
                return;
            }
            int length = values?.Length ?? 0;
            var outside = new List<string>();
            foreach (int index in session.State.PanelIndices)
                if (index >= length) outside.Add("ats" + index.ToString(CultureInfo.InvariantCulture));
            if (outside.Count > 0)
                Log.Write($"車両の指定: {string.Join("、", outside)} は ATS プラグインのパネルの値の配列 (長さ {length}) の外です。その番号を読む条件は、いつも偽です。");
        }

        /// <summary>
        /// 知らせをログに書きます。致命的なもの (VehicleDebug なら警告も) は、BVE の読み込みエラーの一覧にも出します (路線の指定と同じ。車両の仕様 12.1)。
        /// BveShadow.user.txt の致命的なエラーは、路線の指定の段が一覧に出すので、ここではログにだけ書きます (同じ誤りが一覧に 2 回並ばないように)。
        /// </summary>
        private void ReportVehicleDiagnostics(ProfileDiagnostics diag, object formSource)
        {
            foreach (ProfileMessage message in diag.Messages)
            {
                Log.Write("車両の指定 " + message);
                bool listed = message.Severity == ProfileSeverity.Fatal || message.Severity == ProfileSeverity.Warning && Settings.VehicleDebug;
                if (!listed) continue;
                if (message.Severity == ProfileSeverity.Fatal && FileSettings.RouteProfile != "off" && IsUserFile(message.File)) continue;
                ThrowVehicleLoadError(message, formSource);
            }
        }

        private static bool IsUserFile(string path)
        {
            try
            {
                return path != null && string.Equals(Path.GetFileName(path), ProfileCatalog.UserFileName, StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>BVE の読み込みエラーの一覧に書きます。Vehicle.Load で控えた読み込みの画面を先に使います。書けなければ、以後はログだけにします。</summary>
        private void ThrowVehicleLoadError(ProfileMessage message, object formSource)
        {
            if (ErrorListClosed) return;
            try
            {
                LoadingProgressForm form = null;
                try
                {
                    if (formSource != null) form = LoadingProgressForm.FromSource(formSource);
                }
                catch (Exception)
                {
                    form = null;
                }
                if (form is null) form = BveHacker.LoadingProgressForm;
                if (form is null) throw new InvalidOperationException("読み込みの画面がありません。");
                form.ThrowError(new LoadError("BveShadow: " + message.Text, message.File ?? string.Empty, Math.Max(0, message.Line), Math.Max(0, message.Column)));
            }
            catch (Exception ex)
            {
                ErrorListClosed = true;
                Log.Write("BVE の読み込みエラーの一覧に書けなかったので、以後は BveShadow.log にだけ書きます。", ex);
            }
        }

        private static string Fmt(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);

        private static string ReverserName(ReverserSet position)
            => position == ReverserSet.Forward ? "前 (F)" : position == ReverserSet.Backward ? "後 (B)" : position == ReverserSet.Neutral ? "中立 (N)" : "分かりません";

        // ---- 毎フレーム -----------------------------------------------------------------------

        /// <summary>
        /// 描き始めに、車両の灯火の状態を決めます (車両の仕様 7.1)。BVE 自身の景色の描画 (メインの描画) だけで呼び、BveShadow を切ったフレームでも呼びます
        /// (隠す集合を外すため)。一時停止中も来ます。確保しません。
        /// <list type="bullet">
        /// <item>前照灯の状態 (スイッチ → HeadlightState → 灯ごとの点灯) を決め、Renderer.HighBeam と Renderer.VehicleHeadlightOff を書きます。
        /// 状態の出どころが無い車両・分からない車両では、BveShadow の切り替えのビームです。</item>
        /// <item>指定かプリセットが当たった車両では、描く灯の値 (前照灯の 2 灯とビーム・色、急行灯・標識灯・尾灯のにじみ) を Renderer.Vehicle に、
        /// 車両の原点を Renderer.TrainOrigin に書きます。当たらない車両では書かず、局所光は今までどおり ini の 2 灯です
        /// (ini の VehicleOrigin = viewpoint のときだけ、原点は [ViewPoint] から決めたものを書きます)。</item>
        /// <item>隠す集合は、BveShadow が効いていて VehiclePanelHide が off でなく、BveShadow がその灯を描く設定の間だけ差し替えます
        /// (その瞬間に光っているかでは決めません。決めたこと D3)。</item>
        /// </list>
        /// 例外が起きたら、そのシナリオでは車両の指定を止めます (影の描画は続けます)。
        /// </summary>
        private void UpdateVehicleFrame()
        {
            VehicleSession session = CurrentVehicle;
            if (session != null)
            {
                // 駅ジャンプと、BVE の画面が手前に無い間のキーは、BveShadow や車両の指定を切っているフレームでも見ます
                // (キーで数える値は切っている間も数えるので、入れ直したときに食い違わないため)。戻すときの例外で止めたら、セッションは無くなります。
                WatchVehicleInputs(session);
                session = CurrentVehicle;
            }
            if (session is null || Settings.VehicleProfile == "off")
            {
                PanelElementHooks.SetHidden(null);
                Renderer.HighBeam = BveShadowHighBeam;
                Renderer.VehicleHeadlightOff = false;
                Renderer.Vehicle = VehicleLightOutput.None;
                Renderer.TrainOrigin = null;
                Renderer.VehicleMarkerLamps = null;
                return;
            }

            try
            {
                var input = new VehicleStateInput
                {
                    Panel = session.Ats?.PanelArray,
                    // レバーサーは通知で控えた値です (Reverser の条件が無いか、通知を受けられなければ「分からない」で、Reverser の条件は偽です)。
                    Reverser = session.Reverser?.Position ?? ReverserSet.None,
                    BveShadowHigh = BveShadowHighBeam,
                    BveShadowControl = Settings.HeadlightControlByBveShadow,
                    HeadlightsEnabled = Settings.LocalLights && Settings.Headlight != "off" && Settings.HeadlightIntensity > 0,
                    // 急行灯・標識灯・尾灯は局所光の点光源として描くので、光源の数 (LocalLightCount) が 0 か明るさが 0 なら描きません。
                    LampsEnabled = Settings.LocalLights && Settings.VehicleLamps && Settings.LocalLightCount > 0 && Settings.LocalLightIntensity > 0,
                    Lamps = Settings.VehicleLamps ? LampChoice : VehicleLampChoice.Off,
                };
                VehicleLightState state = session.State;
                state.Update(in input, session.Keys);

                HeadlightMode mode = state.Headlight;
                // 消灯の間は、点け直したときのためにビームを前のままにします。
                if (mode != HeadlightMode.Off) Renderer.HighBeam = mode == HeadlightMode.High;
                Renderer.VehicleHeadlightOff = mode == HeadlightMode.Off;

                // 描く値 (前照灯の 2 灯とビーム・色、にじみ) です。指定もプリセットも当たらない車両では、今までどおり ini の 2 灯で描きます
                // (Renderer.Vehicle を使わず、原点も ini のまま)。ただし ini の VehicleOrigin = viewpoint は、どの車両でも [ViewPoint] から置く指定なので、
                // その原点 (前の端と中心線。寸法は ini のまま) だけは渡します (車両の仕様 6.2)。
                if (session.Plan.HasAnyProfile)
                {
                    session.Output.Update(state, Settings);
                    Renderer.Vehicle = session.Output.Output;
                    Renderer.TrainOrigin = session.Origin;
                }
                else
                {
                    Renderer.Vehicle = VehicleLightOutput.None;
                    if (session.Origin.Source == VehicleOriginSource.ViewPoint) Renderer.TrainOrigin = session.Origin;
                    else Renderer.TrainOrigin = null;
                }

                // BveShadow を切っている間 (Ctrl+S・Bypass・BveEx の入り切り・失敗) と VehiclePanelHide = off では、次のフレームで元の絵に戻します。
                int mask = 0;
                if (IsActive && Settings.VehiclePanelHide != "off" && !session.Hides.IsEmpty)
                    mask = state.HideMask(session.Hides, Settings.VehiclePanelHide == "auto");
                PanelElementHooks.SetHidden(mask > 0 && mask < session.HideSets.Length ? session.HideSets[mask] : null);
                session.LastHideMask = mask;

                // VehicleDebug: 押した ATS キーと変わったパネルの番号、急行灯・尾灯の点灯の変わり目をログに書き、灯の目印を描かせます。
                if (session.ChangeLog != null)
                {
                    Renderer.VehicleMarkerLamps = session.Plan.Lamps;
                    NoteVehicleDebugFrame(session, input.Panel, state);
                }

                if (state.HeadlightChanged || state.UnknownChanged || PanelElementHooks.Faulted && !session.LoggedFault) NoteVehicleChanges(session, state);
            }
            catch (Exception ex)
            {
                StopVehicle("車両の灯火の処理で例外が起きました。", ex);
            }
        }

        /// <summary>
        /// キーで数える指定と VehicleDebug の記録のある車両で、毎フレーム (BveShadow を切ったフレームも) 次の 2 つを見ます。ほかの車両では何もしません。確保しません。
        /// <list type="bullet">
        /// <item>自列車の距離程を状態に渡し (VehicleLightState.NoteLocation)、駅ジャンプなら NotifyVehicleJump を呼びます。</item>
        /// <item>BVE の画面が手前に無ければ、押しているキーの印を外します (KeyEdgeTracker.ReleaseAll)。離したことの通知は手前の窓へ行き、
        /// BVE には届かないので、押したままの印が残ると、戻って次に押したときを数えず、プラグインと食い違うためです。</item>
        /// </list>
        /// </summary>
        private void WatchVehicleInputs(VehicleSession session)
        {
            if (!session.State.NeedsKeys && session.ChangeLog is null) return;
            if (session.KeyWatcher != null && !IsMainWindowForeground()) session.Keys.ReleaseAll();

            double location;
            try { location = BveHacker.IsScenarioCreated ? BveHacker.Scenario.VehicleLocation.Location : double.NaN; }
            catch (Exception) { location = double.NaN; }
            if (session.State.NoteLocation(location)) NotifyVehicleJump();
        }

        /// <summary>前照灯の状態の変わり目と、「分からない」の理由と、隠す処理の例外をログに書きます。変わったときだけ呼ぶので、毎フレームは確保しません。</summary>
        private void NoteVehicleChanges(VehicleSession session, VehicleLightState state)
        {
            if (PanelElementHooks.Faulted && !session.LoggedFault)
            {
                session.LoggedFault = true;
                Log.Write("運転台の部品を隠す処理で例外が起きたので、このシナリオでは運転台の光の絵を隠しません (部品は元のまま描きます)。");
            }

            // 「分からない」の理由は、理由ごとにシナリオで 1 回だけ書きます (指定の無い車両の「出どころが無い」はふつうのことなので書きません)。
            if (state.UnknownChanged && state.Unknown != HeadlightUnknown.None && state.Unknown != HeadlightUnknown.NoSource)
            {
                int bit = 1 << (int)state.Unknown;
                if ((session.LoggedUnknown & bit) == 0)
                {
                    session.LoggedUnknown |= bit;
                    Log.Write(state.Unknown == HeadlightUnknown.NoPanel
                        ? $"車両の指定: 前照灯の状態は ATS プラグインのパネルの値 ({session.HeadlightSource}) で決める指定ですが、プラグインが読み込まれていないか、値の配列がありません。BveShadow の切り替えで決めます。"
                        : $"車両の指定: 前照灯の状態 ({session.HeadlightSource}) は、消灯以外の値を一度読むまで BveShadow の切り替えで決めます (ConfirmFirst)。");
                }
            }

            // 前照灯の状態の出どころが無い車両では、ハイとローは HeadlightKey と一時停止の画面でしか変わらないので、ここでは書きません
            // (今までどおり、HeadlightKey で変えたときだけ OnHeadlightKeyPressed が書きます)。
            if (state.HeadlightChanged && state.HasVehicleSource)
            {
                long now = Stopwatch.GetTimestamp();
                if (now - session.LastStateLog < Stopwatch.Frequency) return;
                session.LastStateLog = now;
                Log.Write($"{VehicleLocationText()}前照灯 {ModeName(state.PreviousHeadlight)} → {ModeName(state.Headlight)} ({DeciderName(state.Decider, session)})");
            }
        }

        private static string ModeName(HeadlightMode mode)
            => mode == HeadlightMode.High ? "ハイ" : mode == HeadlightMode.Low ? "ロー" : "消灯";

        private static string DeciderName(HeadlightDecider decider, VehicleSession session)
        {
            switch (decider)
            {
                case HeadlightDecider.VehiclePanel: return "車両の " + (session.HeadlightSource ?? "条件");
                case HeadlightDecider.VehicleKeys: return "車両のキー " + (session.HeadlightSource ?? string.Empty);
                case HeadlightDecider.Pinned: return "一時停止の画面で固定";
                default: return "BveShadow の切り替え";
            }
        }

        // ---- 前照灯の切り替え ---------------------------------------------------------------

        /// <summary>車両の状態を使っている (このシナリオの指定があり、VehicleProfile が off でない) ときの状態です。使っていなければ null です。</summary>
        private VehicleLightState VehicleStateInUse
        {
            get
            {
                VehicleSession session = CurrentVehicle;
                return session != null && Settings.VehicleProfile != "off" ? session.State : null;
            }
        }

        /// <summary>BveShadow の切り替えのビームを変えます。いま BveShadow の切り替えで描いていれば、描くビームもすぐに変えます。</summary>
        private void SetBveShadowHighBeam(bool high)
        {
            BveShadowHighBeam = high;
            VehicleLightState state = VehicleStateInUse;
            if (state is null || state.Decider == HeadlightDecider.BveShadow) Renderer.HighBeam = high;
        }

        /// <summary>
        /// 前照灯の項目で選んだ段を当てます (車両の仕様 9.4)。車両に合わせるなら固定をやめます。ハイとローは、車両に状態の出どころがあり
        /// HeadlightControl = bveshadow でなければ、そのシナリオの間の固定にし、それ以外は BveShadow の切り替えを変えます (今までどおり)。
        /// </summary>
        private void ApplyHeadlightRequest(HeadlightRequest request)
        {
            if (request == HeadlightRequest.Vehicle)
            {
                VehicleLightState pinned = CurrentVehicle?.State;
                if (pinned != null && pinned.Pinned.HasValue)
                {
                    pinned.FollowVehicle();
                    Log.Write("前照灯の固定をやめ、車両に合わせます。");
                }
                return;
            }

            bool high = request == HeadlightRequest.High;
            VehicleLightState state = VehicleStateInUse;
            if (state != null && state.HasVehicleSource && !Settings.HeadlightControlByBveShadow)
            {
                state.PinHeadlight(high);
                Log.Write($"前照灯を、このシナリオの間は{(high ? "ハイビーム" : "ロービーム")}にします (一時停止の画面の「車両に合わせる」で戻ります)。");
                return;
            }
            SetBveShadowHighBeam(high);
        }

        /// <summary>前照灯の項目に出すビームです。まだ当てていない選択、固定、描いているビームの順です。</summary>
        private bool ShownHighBeam()
        {
            if (PendingHeadlight == HeadlightRequest.High) return true;
            if (PendingHeadlight == HeadlightRequest.Low) return false;
            if (PendingHighBeam.HasValue) return PendingHighBeam.Value;
            VehicleLightState state = VehicleStateInUse;
            if (state != null && state.Pinned.HasValue && !Settings.HeadlightControlByBveShadow) return state.Pinned.Value == HeadlightMode.High;
            return Renderer.HighBeam;
        }

        /// <summary>前照灯の項目に「車両に合わせる」を出すかどうかです。車両の状態が分かっていて、固定もしていないときだけ真です。</summary>
        private bool ShownHeadlightFollow()
        {
            VehicleLightState state = VehicleStateInUse;
            bool canFollow = state != null && state.VehicleKnown && !Settings.HeadlightControlByBveShadow;
            if (PendingHeadlight.HasValue) return PendingHeadlight.Value == HeadlightRequest.Vehicle && canFollow;
            return canFollow && !state.Pinned.HasValue;
        }

        /// <summary>
        /// HeadlightKey (Ctrl+H) を押したときです。車両の状態に従っている車両では切り替えず、シナリオで 1 回だけログに書きます (決めたこと D4)。
        /// 車両の状態が分からないのに一時停止の画面で固定しているときは、固定のハイとローを入れ替えます。それ以外は BveShadow の切り替えです。
        /// </summary>
        private void OnHeadlightKeyPressed()
        {
            VehicleLightState state = VehicleStateInUse;
            if (state != null && state.IgnoresHeadlightKey)
            {
                VehicleSession session = CurrentVehicle;
                if (session is null || session.LoggedHeadlightKey) return;
                session.LoggedHeadlightKey = true;
                Log.Write($"前照灯は車両 ({session.HeadlightSource ?? "車両の指定"}) に従うので、HeadlightKey ({Settings.HeadlightKey}) では切り替えません。"
                    + "BveShadow で切り替えるには、一時停止の画面の「前照灯」でハイビームかロービームを選ぶか、BveShadow.ini を HeadlightControl = bveshadow にします。");
                return;
            }
            if (state != null && state.Pinned.HasValue && !Settings.HeadlightControlByBveShadow)
            {
                bool pinHigh = state.Pinned.Value != HeadlightMode.High;
                state.PinHeadlight(pinHigh);
                Log.Write(pinHigh ? "前照灯をハイビームにしました (このシナリオの間の固定)。" : "前照灯をロービーム (減光) にしました (このシナリオの間の固定)。");
                return;
            }
            SetBveShadowHighBeam(!BveShadowHighBeam);
            Log.Write(BveShadowHighBeam ? "前照灯をハイビームにしました。" : "前照灯をロービーム (減光) にしました。");
        }

        // ---- ジャンプ・後始末 -------------------------------------------------------------------

        /// <summary>駅ジャンプのときに、キーで数える前照灯の状態とスイッチを Initial に戻します (車両の仕様 9.3)。TS HUD の固定は残します。</summary>
        private void NotifyVehicleJump()
        {
            VehicleSession session = CurrentVehicle;
            if (session is null) return;
            try
            {
                session.ChangeLog?.Cancel();
                if (session.State.NotifyJump(session.Keys))
                    Log.Write("車両の指定: 駅ジャンプしたので、キーで数える前照灯の状態とスイッチを初めの値 (Initial) に戻しました。");
            }
            catch (Exception ex)
            {
                StopVehicle("駅ジャンプのときに、車両の灯火の状態を戻せませんでした。", ex);
            }
        }

        /// <summary>隠す集合とキー・レバーサーの通知の購読を外してセッションを捨て、前照灯を BveShadow の切り替えと ini の 2 灯に戻します。</summary>
        private void DropVehicleSession()
        {
            PanelElementHooks.SetHidden(null);
            PanelElementHooks.SetPanel(null, null);
            VehicleSession session = CurrentVehicle;
            CurrentVehicle = null;
            session?.StopInputs();
            Renderer.HighBeam = BveShadowHighBeam;
            Renderer.VehicleHeadlightOff = false;
            Renderer.Vehicle = VehicleLightOutput.None;
            Renderer.TrainOrigin = null;
            Renderer.VehicleMarkerLamps = null;
        }

        /// <summary>拡張機能を閉じるときに、キーとレバーサーの通知の購読を外します。</summary>
        private void StopVehicleInputs()
        {
            try
            {
                CurrentVehicle?.StopInputs();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>シナリオを閉じたときに、車両の灯火の状態を捨てます。次のシナリオへ持ち越しません。</summary>
        private void ResetVehicleSession()
        {
            DropVehicleSession();
            VehicleFailed = false;
            PanelElementHooks.ResetFault();
        }

        /// <summary>走行中の例外で、そのシナリオでは車両の指定を止めます (隠す集合を外し、前照灯は BveShadow の切り替えに戻します。影の描画は続けます)。</summary>
        private void StopVehicle(string message, Exception ex)
        {
            VehicleFailed = true;
            try
            {
                DropVehicleSession();
            }
            catch (Exception)
            {
            }
            Log.Write(message + " このシナリオでは車両の灯火の指定を止めます (影の描画は続けます)。", ex);
        }
    }
}
