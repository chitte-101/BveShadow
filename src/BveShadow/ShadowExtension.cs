using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

using SlimDX;
using SlimDX.Direct3D9;

using BveTypes.ClassWrappers;
using FastMember;
using ObjectiveHarmonyPatch;
using TypeWrapping;

using BveEx.PluginHost.Plugins;
using BveEx.PluginHost.Plugins.Extensions;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Rendering;

namespace BveShadow
{
    /// <summary>
    /// BVE の 3D 描画に、太陽光の影 (カスケードシャドウマップ) を加える BveEX 拡張機能です。
    /// </summary>
    [Plugin(PluginType.Extension)]
    [Togglable]
    internal sealed partial class ShadowExtension : AssemblyPluginBase, ITogglableExtension
    {
        private readonly ShadowSettings Settings;
        private readonly ModelInfoCache Cache = new ModelInfoCache();
        private readonly FrameRecorder Recorder;
        private readonly ShadowRenderer Renderer;
        private readonly DiagnosticsCapture Capture;
        private readonly List<HarmonyPatch> Patches = new List<HarmonyPatch>();
        private readonly ShadowRules Rules;
        private readonly FrameMetrics Metrics;

        private long FrameProcessingTicks;

        /// <summary>
        /// FrameProcessingTicks (記録) の内訳です。読み戻しは描き始めの SunProbe の読み戻し (PollProbe)、フックは Model.Draw への割り込みで記録した時間です。
        /// 残り (記録 − 読み戻し − フック) が、描き始めのそのほかの処理 (前処理) です。
        /// </summary>
        private long FramePollTicks;
        private long FrameHookTicks;
        private bool Jumped;

        /// <summary>
        /// 調査用に、自列車を一定の速さで前へ動かします。走行中の影の出方を、人が運転しなくても確かめられます。
        /// 位置をそのつど指定するので、BVE の加速や停車の処理は通りません。
        /// </summary>
        private double AutoRunSeconds;

        private void AutoRun(TimeSpan elapsed)
        {
            try
            {
                if (!BveHacker.IsScenarioCreated) return;
                VehicleLocation location = BveHacker.Scenario.VehicleLocation;
                Renderer.TraceLocation = location.Location;
                if (!(Settings.AutoRunSpeed > 0) || !Jumped && Settings.JumpTo > 0) return;

                // 走り出して少し経ってから、画面の連続保存を始めます。
                AutoRunSeconds += elapsed.TotalSeconds;
                if (Settings.SequenceFrames > 0 && Renderer.SequenceDirectory is null && AutoRunSeconds > 3)
                {
                    Renderer.SequenceDirectory = Path.Combine(Capture.FolderPath, "seq-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                }

                double seconds = Math.Min(elapsed.TotalSeconds, 0.1);
                location.SetLocation(location.Location + Settings.AutoRunSpeed / 3.6 * seconds, false);
            }
            catch (Exception)
            {
            }
        }
        private bool ToggleKeyWasDown;

        private Device CurrentDevice;
        private IntPtr CurrentDevicePointer;
        private bool HasFailed;
        private bool NamesReady;

        public ShadowExtension(PluginBuilder builder) : base(builder)
        {
            string directory = Path.GetDirectoryName(Location);
            ExtensionDirectory = directory;

            // BveShadow.dll だけを入れたときは ini がありません。そのときは初期値 (同梱の ini と同じ値) で動き、ログもファイルに書かずに持ちます。
            // 頼まれたとき (「ログを保存」か調査データの保存) だけ BveShadow.log を書きます (dropin-and-merge A4)。
            string iniPath = Path.Combine(directory, "BveShadow.ini");
            HasIniFile = File.Exists(iniPath);
            Log.Initialize(directory, HasIniFile);
            if (!HasIniFile) Log.Write(RuntimeItemCatalog.MissingIniLine);

            var warnings = new List<string>();
            Settings = ShadowSettings.Load(iniPath, warnings);
            foreach (string warning in warnings) Log.Write("設定: " + warning);
            // 古いひな形の値を読み替えたことは、読み込み時に 1 回だけ知らせます (運転中に読み直しても書きません)。
            foreach (string note in Settings.LegacyTemplateNotes) Log.Write("設定: " + note);
            InitializeRuntimeControls();

            var ruleWarnings = new List<string>();
            Rules = ShadowRules.Load(Path.Combine(directory, "BveShadow.rules.txt"), ruleWarnings);
            foreach (string warning in ruleWarnings) Log.Write("BveShadow.rules.txt: " + warning);

            IsEnabled = Settings.Enabled;
            // PC の様子は別のスレッドで調べ、結果は最初のシナリオまでに使います (BVE の起動は待たせません)。
            StartSpecCheck();
            ProfileInUse = Settings.RouteProfile != "off";
            Recorder = new FrameRecorder(Cache);
            Capture = new DiagnosticsCapture(directory, Settings.AutoCapture);
            Renderer = new ShadowRenderer(Settings, Capture);
            // 重いシェーダーは、シナリオを読み込んでいる間に裏でコンパイルしておきます。
            if (IsEnabled) ShadowRenderer.PrepareShaders();
            // 調査データ (scene.txt と保存のログ) に、路線の指定と車両の灯火の様子を添えます (仕様 13.4、車両の仕様 12.2)。
            Renderer.ProfileReport = DescribeCaptureReport;
            Renderer.ProfileSummary = DescribeProfileSummary;
            Renderer.SunReport = DescribeSunForCapture;
            // BveShadow の切り替えのビームです。車両の状態に従う車両では、描き始めに車両の状態で描くビームを書きます (UpdateVehicleFrame)。
            BveShadowHighBeam = Settings.HeadlightBeam != "low";
            Renderer.HighBeam = BveShadowHighBeam;
            if (Settings.TraceFrames > 0) Renderer.TracePath = Path.Combine(directory, "BveShadow.trace.csv");
            Metrics = new FrameMetrics(Settings.MetricsIntervalSeconds, Stopwatch.Frequency);

            try
            {
                ClassMemberSet objectDrawer = BveHacker.BveTypes.GetClassInfoOf<ObjectDrawer>();
                ClassMemberSet model = BveHacker.BveTypes.GetClassInfoOf<Model>();
                ClassMemberSet background = BveHacker.BveTypes.GetClassInfoOf<Background>();
                ClassMemberSet structureDrawer = BveHacker.BveTypes.GetClassInfoOf<StructureDrawer>();

                FastMethod objectDrawerDraw = objectDrawer.GetSourceMethodOf(nameof(ObjectDrawer.Draw));
                AddPatch(objectDrawerDraw, PatchType.Prefix, OnObjectDrawerDrawing);
                AddPatch(objectDrawerDraw, PatchType.Postfix, OnObjectDrawerDrawn);
                PatchMainPass();
                PatchDrawDistance();

                FastMethod backgroundDraw = background.GetSourceMethodOf(nameof(Background.Draw));
                AddPatch(backgroundDraw, PatchType.Prefix, OnBackgroundDrawing);
                AddPatch(backgroundDraw, PatchType.Postfix, OnBackgroundDrawn);

                AddPatch(structureDrawer.GetSourceMethodOf(nameof(StructureDrawer.Draw)), PatchType.Prefix, OnStructureDrawing);
                PatchModelDraw(model);
                InstallFastGetters(model);
                AddPatch(objectDrawer.GetSourceMethodOf(nameof(ObjectDrawer.OnDeviceLost)), PatchType.Prefix, OnDeviceLost);
                PatchSignalDraw();
                PatchTrainDraw();
                PatchMapLight();
                PatchPanelBrightness();
                PatchDeviceReset();
                PatchProfileLoading();
                // 車両の灯火の指定です (車両の仕様 3.6): Vehicle.Load で車両ファイルを控え、運転台の部品の描画に割り込みます。
                PatchVehicleLoading();
                PatchPanelElements();

                // デバイスが失われたあとで BVE が Device.Reset を呼ぶ直前には、MainForm.OnDeviceLost が呼ばれます。
                // ObjectDrawer.OnDeviceLost は BVE6 では呼ばれないので、こちらでも面を手放します。
                AddPatch(BveHacker.BveTypes.GetClassInfoOf<MainForm>().GetSourceMethodOf(nameof(MainForm.OnDeviceLost)), PatchType.Prefix, OnDeviceLost);
                BveHacker.ScenarioClosed += OnScenarioClosed;
            }
            catch
            {
                Dispose();
                throw;
            }

            Log.Write($"BveShadow {Version} を読み込みました。解像度 {Settings.Resolution}px、カスケード {string.Join(" / ", Settings.CascadeDistances)} m、影の濃さ {Settings.Strength}。");
            // 試験用画面を作るかどうかは、ほかの拡張機能の用意が済んだあと、最初のシナリオで決めます (UpdateTrialSettingsDecision)。
        }

        public override string Title => "BveShadow";
        public override string Description => "太陽光による影を BVE の 3D 表示に加えます。";

        public bool IsEnabled { get; set; }

        private void AddPatch(FastMethod method, PatchType type, PatchInvokedEventHandler handler)
            => AddPatch(method.Source, type, handler);

        private void AddPatch(System.Reflection.MethodBase method, PatchType type, PatchInvokedEventHandler handler)
        {
            HarmonyPatch patch = HarmonyPatch.Patch(nameof(BveShadow), method, type);
            Patches.Add(patch);
            patch.Invoked += handler;
        }

        private bool IsActive => IsEnabled && !HasFailed && !SpecBlocked && !Settings.Bypass;

        /// <summary>
        /// Structure[].PutBetween で置いたストラクチャー (ホームの床など) の描画にも割り込みます。
        ///
        /// PutBetween のストラクチャーは、2 本の線路に合わせて頂点を動かした形で描かれます。
        /// BVE はこのとき Model.Draw ではなく、動かした頂点の配列を受け取る別の描画メソッドを使います。
        /// ここに割り込まないと、その面は影を受けず、影を落とさず、AO の計算にも入りません。
        /// </summary>
        /// <summary>
        /// Model.Draw と PutBetween の描画に割り込みます。1 フレームに 1 万回ほど呼ばれるので、まず Harmony の静的メソッドで
        /// 直接受ける軽い割り込みを試し、使えなければ BveEx の汎用の割り込みにします。
        /// </summary>
        private void PatchModelDraw(ClassMemberSet model)
        {
            var draw = (System.Reflection.MethodInfo)model.GetSourceMethodOf(nameof(Model.Draw)).Source;
            System.Reflection.MethodInfo deformed = FindPutBetweenDraw(model, draw);
            if (FastDrawHooks.TryInstall(this, draw, deformed, out string error))
            {
                UsesFastDrawHooks = true;
                return;
            }

            Log.Write("軽い割り込みを入れられなかったので、BveEx の割り込みを使います: " + error);
            AddPatch(draw, PatchType.Prefix, OnModelDrawing);
            AddPatch(draw, PatchType.Postfix, OnModelDrawn);
            if (deformed != null)
            {
                AddPatch(deformed, PatchType.Prefix, OnPutBetweenDrawing);
                AddPatch(deformed, PatchType.Postfix, OnModelDrawn);
            }
        }

        /// <summary>Harmony の静的メソッドで直接割り込んでいるかどうかです。</summary>
        private bool UsesFastDrawHooks;

        /// <summary>ストラクチャーのブロックを、BveTypes の包みを作らずに読む口です。作れなければ null で、BveTypes の口を使います。</summary>
        private StructureBlockAccess BlockAccess;

        /// <summary>ブロックを描くメソッド (BlockDraw) を、引数の配列を作らずに呼ぶ口です。作れなければ null で、MethodInfo.Invoke で呼びます。</summary>
        private Action<object, object, Matrix, bool> BlockDrawCall;

        /// <summary>
        /// 記録の経路で、BVE のモデルの形 (Model.Mesh)、材質のテクスチャ (MaterialInfo.Texture)、ストラクチャーのブロックを、
        /// BveTypes の包みを作らずに読む口を作ります。Model.Draw は 1 フレームに数千回呼ばれ、そのたびに包みを作っていたためです。
        /// 作れなかった物は BveTypes の口のままにし、ログに 1 行だけ書きます。
        /// </summary>
        private void InstallFastGetters(ClassMemberSet model)
        {
            var missing = new List<string>();
            try
            {
                Cache.MeshGetter = LightHooks.CreateGetter<Mesh>(model.GetSourcePropertyGetterOf(nameof(Model.Mesh)).Source);
            }
            catch (Exception)
            {
                Cache.MeshGetter = null;
            }
            if (Cache.MeshGetter is null) missing.Add("モデルの形 (Model.Mesh)");

            try
            {
                ModelInfo.TextureGetter = LightHooks.CreateGetter<Texture>(BveHacker.BveTypes.GetClassInfoOf<MaterialInfo>()
                    .GetSourcePropertyGetterOf(nameof(MaterialInfo.Texture)).Source);
            }
            catch (Exception)
            {
                ModelInfo.TextureGetter = null;
            }
            if (ModelInfo.TextureGetter is null) missing.Add("材質のテクスチャ (MaterialInfo.Texture)");

            string blockError = null;
            try
            {
                BlockAccess = StructureBlockAccess.TryCreate(BveHacker.BveTypes.GetClassInfoOf<StructureDrawer>(),
                    BveHacker.BveTypes.GetClassInfoOf<StructureBlock>(), out blockError);
            }
            catch (Exception ex)
            {
                BlockAccess = null;
                blockError = ex.Message;
            }
            if (BlockAccess is null) missing.Add("ストラクチャーのブロック (" + blockError + ")");

            if (missing.Count > 0)
                Log.Write("記録の経路で次の物を直に読む口を作れなかったので、BveTypes の口で読みます (読むたびに少しメモリを確保します): " + string.Join("、", missing));
        }

        /// <summary>
        /// ObjectDrawer.Draw のうち、BVE 自身の景色の描画 (メインの画面) を見分けます。ITV や MultiView が別の画面へ描く分は、影を付けず、BveShadow の状態も進めません。
        /// </summary>
        private readonly MainPassTracker Passes = new MainPassTracker();

        /// <summary>BVE 自身の景色を描いている最中かどうかです。ITV や MultiView が別の画面へ描いている間は偽です。</summary>
        private bool InMainPass => Passes.InMainPass;

        private bool LoggedOtherPass;

        /// <summary>
        /// BVE 自身の景色の描画を見分けるために、Scenario.Draw の前後へ割り込みます。
        /// ITV (CCTV) のプラグインや MultiView は、Scenario.Draw の前処理で ObjectDrawer.Draw を呼んで自分の面へ景色を描きます。
        /// それも 1 フレームとして扱うと、影マップや SunProbe、運転台の明暗などが別のカメラの値で上書きされ、メインの画面がちらつきます。
        /// </summary>
        private void PatchMainPass()
        {
            try
            {
                var draw = (System.Reflection.MethodInfo)BveHacker.BveTypes.GetClassInfoOf<Scenario>().GetSourceMethodOf(nameof(Scenario.Draw)).Source;
                if (MainPassHooks.TryInstall(this, draw, out string error))
                {
                    Passes.Enabled = true;
                    return;
                }
                Log.Write("景色の描画 (Scenario.Draw) に割り込めないので、ObjectDrawer.Draw のたびに影を描きます。ITV や MultiView の画面を出すと、影がちらつくことがあります: " + error);
            }
            catch (Exception ex)
            {
                Log.Write("景色の描画 (Scenario.Draw) に割り込めないので、ObjectDrawer.Draw のたびに影を描きます。ITV や MultiView の画面を出すと、影がちらつくことがあります。", ex);
            }
        }

        /// <summary>Scenario.Draw の前処理の最後に呼ばれます (MainPassHooks)。ほかの拡張が別の画面へ描く分は、もう済んでいます。</summary>
        internal void OnSceneDrawStarting() => Passes.SceneStarting();

        /// <summary>Scenario.Draw の後処理の最初に呼ばれます (MainPassHooks)。</summary>
        internal void OnSceneDrawFinished() => Passes.SceneFinished();

        /// <summary>ObjectDrawer.Draw の前処理で呼びます。BVE 自身の景色の描画なら真です。</summary>
        private bool BeginObjectDraw()
        {
            bool main = Passes.Begin();
            if (Passes.GaveUp)
            {
                Passes.GaveUp = false;
                Log.Write($"BVE 自身の景色の描画を Scenario.Draw の中に見つけられないので、ObjectDrawer.Draw のたびに影を描きます ({MainPassTracker.GiveUpAfter} 回続けて見つかりませんでした)。");
            }
            else if (!main && !LoggedOtherPass)
            {
                LoggedOtherPass = true;
                Log.Write("ほかの拡張 (ITV のプラグインや MultiView など) が、別の画面へ景色を描いています。影はメインの画面にだけ付け、その描画では BveShadow の状態を変えません。");
            }
            return main;
        }

        /// <summary>ObjectDrawer.Draw の後処理で呼びます。BVE 自身の景色の描画を描き終えたときに真です。</summary>
        private bool EndObjectDraw() => Passes.End();

        private System.Reflection.MethodInfo FindPutBetweenDraw(ClassMemberSet model, System.Reflection.MethodInfo draw)
        {
            System.Reflection.ParameterInfo[] drawParameters = draw.GetParameters();
            if (drawParameters.Length < 2)
            {
                Log.Write("PutBetween の描画メソッドを探せませんでした。PutBetween のストラクチャーには影が付きません。");
                return null;
            }
            Type provider = drawParameters[0].ParameterType;

            System.Reflection.MethodInfo deformed = null;
            foreach (System.Reflection.MethodInfo method in model.OriginalType.GetMethods(System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
            {
                System.Reflection.ParameterInfo[] p = method.GetParameters();
                if (method.ReturnType == typeof(void) && p.Length == 3 && p[0].ParameterType == provider
                    && p[1].ParameterType == typeof(bool) && p[2].ParameterType == typeof(Vector3[]))
                {
                    deformed = method;
                    break;
                }
            }
            if (deformed is null)
            {
                Log.Write("PutBetween の描画メソッドが見つかりませんでした。PutBetween のストラクチャーには影が付きません。");
            }
            return deformed;
        }

        /// <summary>
        /// Signal[].Put で置かれた信号の描画に印を付けるため、その描画メソッドの前後に割り込みます。
        ///
        /// BVE は Signal[].Put ごとに LocatableModel の派生型を 1 つ作り、描くときに
        /// 閉塞の現示に応じたモデルを選んでから、基底の描画 (Model.Draw) を呼びます。
        /// この派生型を作るのは Signal[].Put だけなので、この中で描かれたものは自列車の信号です。
        /// 同じモデルを Structure[].Put で飾りに置いた信号は、基底の描画だけを通るので区別できます。
        /// </summary>
        private void PatchSignalDraw()
        {
            try
            {
                const System.Reflection.BindingFlags Own = System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.DeclaredOnly;

                ClassMemberSet locatable = BveHacker.BveTypes.GetClassInfoOf<LocatableModel>();
                Type baseType = locatable.OriginalType;
                var baseDraw = (System.Reflection.MethodInfo)locatable.GetSourceMethodOf(nameof(LocatableModel.Draw)).Source;

                Type[] types;
                try { types = baseType.Assembly.GetTypes(); }
                catch (System.Reflection.ReflectionTypeLoadException ex) { types = ex.Types; }

                Type[] parameters = Array.ConvertAll(baseDraw.GetParameters(), x => x.ParameterType);
                int patched = 0;
                bool placementPatched = false;
                foreach (Type type in types)
                {
                    if (type is null || type.BaseType != baseType) continue;
                    System.Reflection.MethodInfo draw = type.GetMethod(baseDraw.Name, Own, null, parameters, null);
                    if (draw is null) continue;

                    AddPatch(draw, PatchType.Prefix, OnSignalDrawing);
                    AddPatch(draw, PatchType.Postfix, OnSignalDrawn);
                    patched++;

                    // 信号を作るときに、どの線路に置かれたかを覚えます。他線の信号は自列車の現示ではないので、影を受けます。
                    if (!placementPatched) placementPatched = PatchSignalPlacement(types);
                    foreach (System.Reflection.ConstructorInfo constructor in type.GetConstructors(Own))
                    {
                        AddPatch(constructor, PatchType.Postfix, OnSignalCreated);
                    }

                    // 光芒 (グレア) の板として描くかどうかの印です。自分で持つ bool のフィールドが 1 つだけあります。
                    System.Reflection.FieldInfo[] flags = Array.FindAll(type.GetFields(Own), f => f.FieldType == typeof(bool));
                    if (flags.Length == 1) SignalGlareField = flags[0];
                }

                if (patched == 0) Log.Write("信号の描画メソッドが見つかりません。信号も影を受けます。");
            }
            catch (Exception ex)
            {
                Log.Write("信号の描画メソッドに割り込めませんでした。信号も影を受けます。", ex);
            }
        }

        /// <summary>
        /// ウィンドウの大きさを変えたときの Device.Reset の直前に、影の面を手放すよう割り込みます。
        ///
        /// BVE はウィンドウの大きさが変わると、その場で Device.Reset を呼びます。このとき
        /// 「デバイスを手放せ」という通知 (MainForm.OnDeviceLost) は運転支援の表示にしか送られず、
        /// ObjectDrawer.OnDeviceLost は呼ばれません。MainForm.OnDeviceLost にも割り込んでいますが、
        /// 小さなメソッドなので呼び出し元に埋め込まれている (割り込みが効かない) おそれがあり、
        /// Reset を呼ぶメソッドそのものにも割り込みます。D3DPOOL_DEFAULT の面が 1 つでも残っていると Reset は D3DERR_INVALIDCALL で
        /// 失敗し、BVE は未処理の例外で止まります。Reset を呼ぶ BVE のメソッドを IL から探して割り込みます。
        /// </summary>
        private void PatchDeviceReset()
        {
            try
            {
                Type providerType = BveHacker.BveTypes.GetClassInfoOf<Direct3DProvider>().OriginalType;
                System.Reflection.MethodInfo reset = typeof(Device).GetMethod(nameof(Device.Reset), new[] { typeof(PresentParameters[]) });
                int patched = 0;
                foreach (System.Reflection.MethodInfo method in providerType.GetMethods(System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    // 描画のメソッド (IDrawable を受け取る) は、自分で OnDeviceLost を呼んでから Reset するので除きます。
                    if (method.GetParameters().Length != 0 || method.ReturnType != typeof(void)) continue;
                    if (!CallsMethod(method, reset)) continue;

                    AddPatch(method, PatchType.Prefix, OnDeviceLost);
                    patched++;
                }
                if (patched == 0) Log.Write("ウィンドウの大きさを変えたときのデバイスの作り直しを見つけられませんでした。");
            }
            catch (Exception ex)
            {
                Log.Write("ウィンドウの大きさを変えたときのデバイスの作り直しに割り込めませんでした。", ex);
            }
        }

        /// <summary>メソッドの IL に、指定したメソッドの呼び出しがあるかを調べます。</summary>
        private static bool CallsMethod(System.Reflection.MethodInfo method, System.Reflection.MethodInfo target)
        {
            byte[] il = method.GetMethodBody()?.GetILAsByteArray();
            if (il is null) return false;

            // call (0x28) と callvirt (0x6F) の後ろの 4 バイトがメソッドのトークンです。
            // 命令の区切りを正しく追わずに探すので、たまたま同じ並びのバイトがあっても、
            // トークンとして解決できて呼び先が一致したときだけ真にします。
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x28 && il[i] != 0x6F) continue;
                int token = BitConverter.ToInt32(il, i + 1);
                if ((token >> 24) != 0x0A && (token >> 24) != 0x06) continue;
                try
                {
                    if (method.Module.ResolveMethod(token) == target) return true;
                }
                catch (Exception)
                {
                }
            }
            return false;
        }

        /// <summary>
        /// 信号の光芒 (グレア) の板として描くかどうかを表す、BVE 側のフィールドです。
        /// 光芒の板は、BVE が描くたびに距離に応じて透明度と描く回を変えるので、影の計算から外します。
        /// </summary>
        private System.Reflection.FieldInfo SignalGlareField;

        private bool IsSignalGlare(object instance)
        {
            try
            {
                return !(SignalGlareField is null) && !(instance is null) && (bool)SignalGlareField.GetValue(instance);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 運転台の明暗 (VehiclePanel.Brightness) に割り込みます。時刻による変化で、日没後は夜の絵にします。
        /// 運転台がビルの陰などに入ったときも、昼の絵を少し薄くします (CabShadow)。
        /// 値を書き換える必要があるので、Harmony の前処理で直接受けます。
        /// </summary>
        private void PatchPanelBrightness()
        {
            try
            {
                var setter = (System.Reflection.MethodInfo)BveHacker.BveTypes.GetClassInfoOf<VehiclePanel>()
                    .GetSourcePropertySetterOf(nameof(VehiclePanel.Brightness)).Source;
                if (!PanelHooks.TryInstall(setter, PanelBrightnessLimit, out string error))
                {
                    Log.Write("運転台の明暗に割り込めないので、時刻による変化と影で運転台は変えません。" + error);
                }
            }
            catch (Exception ex)
            {
                Log.Write("運転台の明暗に割り込めないので、時刻による変化と影で運転台は変えません。", ex);
            }
        }

        /// <summary>
        /// 運転台の昼の絵の不透明度の上限です。時刻による変化の上限 (CabDayCycle) に、運転台が日陰に入った分の倍率
        /// lerp(1, CabShadowDim, 影の重み) を掛けます (CabShadow)。どちらも効かないときは NaN (変えない) です。確保しません。
        /// bveValue は BVE が渡そうとしている値です。CabShadow = routefirst では、路線が運転台の明るさを既定と違う値にした所 (この値か、
        /// マップの CabIlluminance から求めた値が 1 より暗い所) で、影の倍率を掛けません。
        /// </summary>
        private double PanelBrightnessLimit(double bveValue)
        {
            if (!IsActive) return double.NaN;
            double dayLimit = double.NaN;
            if (Settings.CabDayCycle && Renderer.DayCycleActive)
            {
                double elevation = Renderer.LastSunElevation;
                if (!double.IsNaN(elevation)) dayLimit = DayLight.CabBrightness(elevation);
            }

            bool routeSet = CabShade.RouteSetsCab(Renderer.CabIlluminance, bveValue);
            float factor = CabShade.Factor(Settings.CabShadowMode, Renderer.CabShadeWeight, Settings.CabShadowDim, routeSet);
            Renderer.LastPanelFactor = factor;
            Renderer.LastPanelRouteSet = routeSet;
            return CabShade.Limit(dayLimit, factor);
        }

        /// <summary>
        /// 他の列車を描いている間に印を付けます。動かない物の影は取っておいて使い回すので、
        /// 動く物を見分けられないときは使い回しをやめ、毎フレームすべてを描き直します。
        /// </summary>
        private void PatchTrainDraw()
        {
            try
            {
                FastMethod drawCars = BveHacker.BveTypes.GetClassInfoOf<Train>().GetSourceMethodOf(nameof(Train.DrawCars));
                AddPatch(drawCars, PatchType.Prefix, OnTrainDrawing);
                AddPatch(drawCars, PatchType.Postfix, OnTrainDrawn);
                Renderer.CanSeparateDynamic = true;
            }
            catch (Exception ex)
            {
                Log.Write("他の列車の描画メソッドが見つからないので、動かない物の影を使い回しません: " + ex.Message);
            }
        }

        private PatchInvokationResult OnTrainDrawing(object sender, PatchInvokedEventArgs e)
        {
            // ほかの列車は、その列車の距離程の光で描きます (路線の指定で光をブロックごとに変えるとき。仕様 6.7 の 17)。
            if (Recorder.TrainDepth++ == 0) RelightOtherTrain(e.Instance);
            return PatchInvokationResult.DoNothing(e);
        }

        private PatchInvokationResult OnTrainDrawn(object sender, PatchInvokedEventArgs e)
        {
            Recorder.TrainDepth = Math.Max(0, Recorder.TrainDepth - 1);
            if (Recorder.TrainDepth == 0) RestoreAfterOtherTrain();
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>
        /// 他線 (自列車の線路以外) に置かれた信号の描画オブジェクトです。自列車の現示ではないので、普通の物として影を受けます。
        /// BVE はブロックを作るたびに信号の描画オブジェクトを作り直すので、捨てられたものが残らないよう弱い参照で持ちます。
        /// </summary>
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> OtherTrackSignals
            = new System.Runtime.CompilerServices.ConditionalWeakTable<object, object>();
        private static readonly object OtherTrackMark = new object();

        /// <summary>直前に BVE が位置を求めた、線路に置く物 (Signal[].Put など) です。</summary>
        private object LastPlacedObject;

        /// <summary>
        /// 線路に置く物の位置を求める BVE のメソッド (LocatableMapObject, 距離程, ブロックの距離程 → 行列) に割り込みます。
        /// BVE は Signal[].Put の位置をこれで求めた直後に、信号の描画オブジェクトを作ります。
        /// </summary>
        private bool PatchSignalPlacement(Type[] types)
        {
            try
            {
                Type mapObject = BveHacker.BveTypes.GetClassInfoOf<LocatableMapObject>().OriginalType;
                const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
                    | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
                int patched = 0;
                foreach (Type type in types)
                {
                    if (type is null) continue;
                    foreach (System.Reflection.MethodInfo method in type.GetMethods(Any))
                    {
                        if (method.ReturnType != typeof(Matrix)) continue;
                        System.Reflection.ParameterInfo[] p = method.GetParameters();
                        if (p.Length != 3 || p[0].ParameterType != mapObject || p[1].ParameterType != typeof(double) || p[2].ParameterType != typeof(double)) continue;
                        AddPatch(method, PatchType.Prefix, OnObjectPlacing);
                        patched++;
                    }
                }
                if (patched == 0) Log.Write("信号の置き場所を求めるメソッドが見つかりません。他線の信号も影を受けません。");
                return patched > 0;
            }
            catch (Exception ex)
            {
                Log.Write("信号の置き場所に割り込めませんでした。他線の信号も影を受けません。", ex);
                return true;
            }
        }

        private PatchInvokationResult OnObjectPlacing(object sender, PatchInvokedEventArgs e)
        {
            LastPlacedObject = e.Args.Length > 0 ? e.Args[0] : null;
            return PatchInvokationResult.DoNothing(e);
        }

        private PatchInvokationResult OnSignalCreated(object sender, PatchInvokedEventArgs e)
        {
            try
            {
                object placed = LastPlacedObject;
                if (placed is null || e.Instance is null) return PatchInvokationResult.DoNothing(e);
                string key = Structure.FromSource(placed).TrackKey;
                // 自軌道は 0 です (書かれていないときも自軌道として扱います)。
                bool ownTrack = string.IsNullOrEmpty(key) || key.Trim() == "0";
                if (!ownTrack && !OtherTrackSignals.TryGetValue(e.Instance, out _)) OtherTrackSignals.Add(e.Instance, OtherTrackMark);
            }
            catch (Exception)
            {
                // 分からなければ、これまでどおり自列車の信号として扱います。
            }
            return PatchInvokationResult.DoNothing(e);
        }

        private bool IsOtherTrackSignal(object instance) => !(instance is null) && OtherTrackSignals.TryGetValue(instance, out _);

        private PatchInvokationResult OnSignalDrawing(object sender, PatchInvokedEventArgs e)
        {
            // 他線の信号は自列車の現示ではないので、影から外しません (光芒の板はどちらも外します)。
            if (!IsOtherTrackSignal(e.Instance)) Recorder.SignalDepth++;
            if (IsSignalGlare(e.Instance)) Recorder.GlareDepth++;

            // 暗いトンネルの扱いで BVE の光を弱めていても、信号の灯は暗くしません。描いている間だけ弱める前の光に戻します。
            if (SignalLightDepth++ == 0 && DimmedLight.HasValue && UndimmedLight.HasValue)
            {
                try { CurrentDevice?.SetLight(0, UndimmedLight.Value); }
                catch (Exception) { }
                // 信号の記録には、実際に当てた (弱める前の) 光を残します。
                Light undimmed = UndimmedLight.Value;
                Recorder.SetCurrentLight(Rgb(undimmed.Diffuse), Rgb(undimmed.Ambient));
            }
            return PatchInvokationResult.DoNothing(e);
        }

        private PatchInvokationResult OnSignalDrawn(object sender, PatchInvokedEventArgs e)
        {
            if (!IsOtherTrackSignal(e.Instance)) Recorder.SignalDepth = Math.Max(0, Recorder.SignalDepth - 1);
            if (IsSignalGlare(e.Instance)) Recorder.GlareDepth = Math.Max(0, Recorder.GlareDepth - 1);

            if (SignalLightDepth > 0 && --SignalLightDepth == 0 && DimmedLight.HasValue)
            {
                try { CurrentDevice?.SetLight(0, DimmedLight.Value); }
                catch (Exception) { }
                Light dimmed = DimmedLight.Value;
                Recorder.SetCurrentLight(Rgb(dimmed.Diffuse), Rgb(dimmed.Ambient));
            }
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>
        /// 暗いトンネルの扱い (TunnelLighting = dark、路線の指定の dark) と向きの無い光 (FlatLight)、光の色 (WhiteBalance の Light) で弱める前と後の BVE の光です。
        /// 弱めていないときは null です。信号を描いている間だけ、弱める前の光に戻します。ブロックごとに光を設定するたびに書き直します。
        /// </summary>
        private Light? UndimmedLight, DimmedLight;
        private int SignalLightDepth;

        private PatchInvokationResult OnObjectDrawerDrawing(object sender, PatchInvokedEventArgs e)
        {
            // ITV や MultiView が別の画面へ描く景色には、影を付けず、フレームの状態も進めません。
            if (!BeginObjectDraw()) return PatchInvokationResult.DoNothing(e);

            // 一時停止中は Tick が呼ばれないので、TS HUD のメニューで選んだ値はフレームの描き始めにも当てます。
            UpdateSpecCheck();
            UpdateVisualToolRegistration();
            ApplyRuntimeChanges();
            RefreshSunSettings();
            UpdateTrialSettingsDecision();

            // フレームの間隔は、影を切っているときも測ります。素の BVE と比べられるようにするためです。
            if (Metrics.Enabled)
            {
                long frameStart = Stopwatch.GetTimestamp();
                PendingIntervalMs = LastFrameStart > 0 ? Metrics.TicksToMilliseconds(frameStart - LastFrameStart) : 0;
                PendingOutsideMs = LastRenderEnd > 0 && LastRenderEnd > LastFrameStart ? Metrics.TicksToMilliseconds(frameStart - LastRenderEnd) : 0;
                LastFrameStart = frameStart;
                if (!IsActive)
                {
                    string plain = Metrics.AddFrame(frameStart, new FrameSample { IntervalMs = PendingIntervalMs });
                    if (plain != null) Log.Write(plain);
                }
            }

            SetLateMoves(IsActive);
            // 疑似影の板は、merge と hide のあいだだけ BVE に描かせません。影を切っている間は路線のままです。
            FakeShadowMaterials.Suppress(IsActive && Settings.FakeShadows != "keep");
            // ChangeMaterial と ChangeAlpha も、影を切っている間 (Ctrl+S、Bypass) は元に戻し、素の BVE の絵にします。
            MaterialOverrides.SetApplied(IsActive);
            // 車両の灯火の状態 (前照灯のハイ・ローと消灯、運転台の光の絵を隠す集合) です。BveShadow を切ったフレームでも呼び、隠す集合を外します。
            UpdateVehicleFrame();
            UpdateBackDrawDistance(e.Instance, IsActive);

            if (!IsActive)
            {
                // 影を切っている間は、地面に固定した座標系を追えません。再開したときに前の場所の影を使わないよう捨てます。
                Renderer.InvalidateCascadeCache();
                return PatchInvokationResult.DoNothing(e);
            }

            long startedAt = Metrics.Enabled ? Stopwatch.GetTimestamp() : 0;
            try
            {
                Device device = Direct3DProvider.Instance.Device;

                // 画面の解像度を変えると、BVE はデバイスを作り直します。前のデバイスで作った
                // 面はそのままでは使えず、Dispose もできません (既に無い COM を解放しようと
                // して落ちます)。作り直されたと分かった時点で、破棄せずに手放します。
                IntPtr pointer = device?.ComPointer ?? IntPtr.Zero;
                if (pointer != CurrentDevicePointer)
                {
                    if (CurrentDevicePointer != IntPtr.Zero)
                    {
                        Log.Write("描画デバイスが作り直されました。影の面を作り直します。");
                        try { Renderer.AbandonDeviceResources(); }
                        catch (Exception ex) { Log.Write("前のデバイスの面を手放せませんでした。", ex); }
                        Cache.Clear(disposeMeshes: false);
                        NamesReady = false;
                    }
                    CurrentDevicePointer = pointer;
                }

                // 画面の設定を変えた直後など、デバイスが使えない状態のことがあります。
                // そのまま描くと落ちるので、持っている面を先に解放してそのフレームは見送ります。
                if (!(device is null) && !IsDeviceUsable(device))
                {
                    CurrentDevice = null;
                    try { Renderer.ReleaseDeviceResources(); }
                    catch (Exception) { }
                    Recorder.EndFrame();
                    return PatchInvokationResult.DoNothing(e);
                }

                CurrentDevice = device;
                DetectJump();
                FramePollTicks = 0;
                FrameHookTicks = 0;
                if (!(device is null))
                {
                    long pollStart = Metrics.Enabled ? Stopwatch.GetTimestamp() : 0;
                    Renderer.PollProbe(device);
                    if (Metrics.Enabled) FramePollTicks = Stopwatch.GetTimestamp() - pollStart;
                }
                if (!NamesReady)
                {
                    ReadStructureNames(e.Instance);
                    // シナリオを読み込んだあと (と装置を作り直したあと) の最初のフレームで、路線の指定の色と局所光の面を先に用意します。
                    RequestProfilePrewarm();
                }
                // 自列車の位置の区間の値と、ChangeAlpha のアルファです。BVE が描き始める前に書きます。
                UpdateProfileFrame();
                // 自列車の位置で画面全体に決まる値 (地下と駅の度合い、影・AO・まぶしさ・局所光・画面の色) と、ブロックの光の作り方です。
                UpdateFrameLightSafely();
                // にじみ取りは、硬く抜いて描かせるときだけ行います。BVE の描き方のままなら不要です。
                ModelInfo.BleedCutoutColor = Settings.CutoutBleed && Settings.CutoutRender != CutoutRenderMode.Bve;
                Recorder.ClipCutouts = Settings.CutoutRender != CutoutRenderMode.Bve;
                Recorder.ClipEverything = Settings.CutoutRender == CutoutRenderMode.All;
                Recorder.ClipAlpha = Settings.CutoutRenderAlpha;
                Recorder.RecordDetailedStates = Capture.CapturePending;
                Recorder.BeginFrame();
                // BVE 自身が 3D を描くのに GPU がかかる時間も測ります。影の分と合わせて、GPU の持ち時間の内訳が分かります。
                if (Metrics.Enabled && !(device is null)) Renderer.Perf.MarkBveStart(device);
            }
            catch (Exception ex)
            {
                Fail("描画の開始時に失敗しました。", ex);
            }
            FrameProcessingTicks = Metrics.Enabled ? Stopwatch.GetTimestamp() - startedAt : 0;
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>前のフレームの自列車の距離程 [m] です。ジャンプ (100 m を超える移動) を見分けます。</summary>
        private double LastFrameLocation = double.NaN;

        /// <summary>
        /// 自列車が前のフレームから 100 m を超えて動いたら、ジャンプとして描画側へ知らせます。路線の指定が無い路線でも見分けます。
        /// 跳ぶ前の場所の「地上か地下か」を跳んだ先へ持ち越さないためです (地上から地下の駅へ跳んだときなど)。
        /// BveShadow が効いているフレームだけで追うので、切っている間に 100 m を超えて走ると、入れ直したフレームもジャンプとして知らせます
        /// (描画側の持っている判定は切っている間に古くなっているので、そのほうが合います)。
        /// 車両の灯火のジャンプ (キーで数える値を戻す) は、切っているフレームでも追う別の見分け (UpdateVehicleFrame の WatchVehicleInputs) です。
        /// </summary>
        private void DetectJump()
        {
            double location;
            try { location = BveHacker.IsScenarioCreated ? BveHacker.Scenario.VehicleLocation.Location : double.NaN; }
            catch (Exception) { location = double.NaN; }
            if (!double.IsNaN(LastFrameLocation) && !double.IsNaN(location) && Math.Abs(location - LastFrameLocation) > ZoneOverlay.JumpDistance)
            {
                Renderer.NotifyJump();
                NoteSunJump();
            }
            LastFrameLocation = location;
            Renderer.SunLocation = location;
        }

        /// <summary>
        /// ストラクチャー名とモデルの対応を読み取り、ストラクチャーと材質の表 (BveShadow.rules.txt と路線の指定の Structure) を作ります。
        /// ChangeMaterial と ChangeAlpha は、面の情報を作る前 (Cache.SetNames の前) にここで当てます。調査データの名前にも使います。
        /// </summary>
        private void ReadStructureNames(object objectDrawerSource)
        {
            NamesReady = true;
            DetectRouteWeather();

            var models = new List<StructureModelNames>();
            Map map = null;
            try
            {
                map = ObjectDrawer.FromSource(objectDrawerSource).Map;
                models = BuildStructureRules(map);
            }
            catch (Exception ex)
            {
                Log.Write("ストラクチャー名を読み取れませんでした。BveShadow.rules.txt と路線の指定の Structure は効きません。", ex);
                models.Clear();
                FullStructureRules = StructureRuleTable.Empty;
                LegacyStructureRules = StructureRuleTable.Empty;
            }

            CollectCabIlluminance(map);
            CollectLateMoves(map, objectDrawerSource, models);
            CollectBackgrounds(objectDrawerSource, models);

            // 路線の駅と距離程です。路線ごとの指定 (区間) を書くときや、調べる場所を決めるときに使います。
            try
            {
                if (map != null)
                {
                    var stationText = new System.Text.StringBuilder();
                    for (int i = 0; i < map.Stations.Count; i++)
                    {
                        Station station = Station.FromSource(map.Stations[i].Src);
                        if (stationText.Length > 0) stationText.Append("、");
                        stationText.Append($"{station.Name} {station.Location:0}");
                    }
                    Log.Write($"駅 {map.Stations.Count} 件: {stationText}");
                }
            }
            catch (Exception)
            {
            }

            // BVE が描く範囲 (前と後ろ) です。カメラより後ろの物は描かれないと、その影も影マップに入りません。
            try
            {
                DrawDistanceManager distances = ObjectDrawer.FromSource(objectDrawerSource).DrawDistanceManager;
                Log.Write($"BVE の描画距離: 前 {distances.FrontDrawDistance:0} m、後ろ {distances.BackDrawDistance:0} m (設定 {distances.DrawDistance:0} m)。");
            }
            catch (Exception)
            {
            }

            Cache.SetNames(models, ActiveStructureRules);
            int keyCount = 0;
            foreach (StructureModelNames names in models) keyCount += names.Keys.Count;
            Log.Write($"ストラクチャー {keyCount} 件の名前を読み取りました。"
                + (Rules.Count > 0 ? $"BveShadow.rules.txt の指定 {Rules.Count} 件を適用します。" : string.Empty));
        }

        /// <summary>
        /// BveShadow.rules.txt で Transparent と指定した面のうち、BVE が 1 回目 (深度を書く描画) に描くものです。
        /// RailSim の Transparent はほかの物を描き終えてから描く指定なので、BVE では半透明の面と同じ 2 回目へ移します。
        /// 光芒の板のように、ぼかした縁まで深度を書いて奥の物 (あとから描く列車やガラス) を欠けさせる面に使います。
        /// BVE は描くたびにマテリアルの Is2D を見て 1 回目と 2 回目に振り分けるので、メモリ上の値を変えるだけで済みます。
        /// 路線のファイルは変えません。影を切っている間と、シナリオを閉じたときは元に戻します。
        /// </summary>
        private readonly List<MaterialInfo> LateMoves = new List<MaterialInfo>();
        private bool LateMovesApplied;

        private void CollectLateMoves(Map map, object objectDrawerSource, List<StructureModelNames> models)
        {
            SetLateMoves(false);
            LateMoves.Clear();
            // Transparent は読み込み時だけ当てる指定です。路線の指定を運転中に入り切りしても、開き直すまでは変えません。
            IStructureRules rules = ActiveStructureRules;
            if (!rules.HasTransparent || map is null) return;

            try
            {
                // 背景 (Background.Change で使う空の物) は、BVE が 1 回目だけで描くので、2 回目へ移すと消えてしまいます。
                Type modelType = models.Count > 0 ? models[0].Source.GetType() : null;
                HashSet<object> backgrounds = CollectBackgroundModels(objectDrawerSource, modelType);
                foreach (StructureModelNames names in models)
                {
                    ModelRules modelRules = rules.Get(names.ModelId);
                    if (!modelRules.HasTransparent) continue;
                    MaterialInfo[] materials = names.Model.Materials;
                    if (materials is null) continue;
                    if (backgrounds.Contains(names.Source))
                    {
                        for (int i = 0; i < materials.Length; i++)
                        {
                            if ((modelRules.ToFlags(i) & ShadowFlags.Transparent) == 0) continue;
                            Log.Write($"「{names.Keys[0]}」は背景として描かれるので、Transparent の指定を当てません (2 回目へ移すと消えるため)。");
                            break;
                        }
                        continue;
                    }
                    for (int i = 0; i < materials.Length; i++)
                    {
                        if (materials[i] is null || materials[i].Is2D) continue;
                        if ((modelRules.ToFlags(i) & ShadowFlags.Transparent) != 0) LateMoves.Add(materials[i]);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("Transparent の指定を当てはめられませんでした。", ex);
                LateMoves.Clear();
                return;
            }

            if (LateMoves.Count > 0) Log.Write($"Transparent の指定で、{LateMoves.Count} 面を半透明の面と同じ 2 回目の描画へ移します。");
            // このフレームで作るモデルの情報が、移したあとの描き方を覚えるよう、すぐに当てはめます。
            SetLateMoves(IsActive);
        }

        /// <summary>背景として描かれるモデル (BVE 側の Model の実体) を集めます。</summary>
        private static HashSet<object> CollectBackgroundModels(object objectDrawerSource, Type modelType)
        {
            var models = new HashSet<object>();
            try
            {
                MapFunctionList list = ObjectDrawer.FromSource(objectDrawerSource)?.Background?.BackgroundObjects;
                if (list is null || modelType is null) return models;
                for (int i = 0; i < list.Count; i++) AddBackgroundModels(list[i]?.Src, modelType, models);
            }
            catch (Exception ex)
            {
                Log.Write("背景の一覧を読み取れませんでした。Transparent の指定は背景にも当てます。", ex);
            }
            return models;
        }

        /// <summary>
        /// 背景の 1 つ 1 つ (BVE の背景の変わり目) が描くモデルを集めます。背景はモデルをフィールドに持っています。
        /// 型を名前で決めつけずに、モデルの型のフィールドを探します。
        /// </summary>
        private static void AddBackgroundModels(object item, Type modelType, ICollection<object> models)
        {
            for (Type type = item?.GetType(); type != null; type = type.BaseType)
            {
                foreach (System.Reflection.FieldInfo field in type.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    if (field.FieldType != modelType) continue;
                    object model = field.GetValue(item);
                    if (model != null) models.Add(model);
                }
            }
        }

        /// <summary>
        /// 背景の変わり目 (Background.Change) の距離程と、そこから使う背景のモデルを読み、描画側に背景ごとの平均の明るさを求めさせます。
        /// 天井の物を置かずに背景を真っ黒にして地下を表す路線で、昼なのに真っ黒な背景を使う所を地下とみなすためです (BackgroundCue)。
        /// BVE が背景を切り替える所は、自列車の距離程で決まるものとして扱います。読めなければ、背景の暗さは使いません (今までどおりです)。
        /// </summary>
        private void CollectBackgrounds(object objectDrawerSource, List<StructureModelNames> models)
        {
            var locations = new List<double>();
            var sources = new List<object>();
            try
            {
                Type modelType = models.Count > 0 ? models[0].Source.GetType() : null;
                MapFunctionList list = ObjectDrawer.FromSource(objectDrawerSource)?.Background?.BackgroundObjects;
                if (list != null && modelType != null)
                {
                    var found = new List<object>();
                    for (int i = 0; i < list.Count; i++)
                    {
                        MapObjectBase item = list[i];
                        if (item is null) continue;
                        found.Clear();
                        AddBackgroundModels(item.Src, modelType, found);
                        locations.Add(item.Location);
                        sources.Add(found.Count > 0 ? found[0] : null);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("背景の変わり目を読み取れませんでした。背景の暗さは地下の手がかりに使いません。", ex);
                locations.Clear();
                sources.Clear();
            }

            try
            {
                Renderer.SetBackgrounds(CurrentDevice, locations, sources, models);
            }
            catch (Exception ex)
            {
                Log.Write("背景の明るさを求められませんでした。背景の暗さは地下の手がかりに使いません。", ex);
                Renderer.ClearBackgrounds();
            }
        }

        private void SetLateMoves(bool apply)
        {
            if (LateMovesApplied == apply) return;
            LateMovesApplied = apply;
            foreach (MaterialInfo material in LateMoves)
            {
                try { material.Is2D = apply; }
                catch (Exception) { }
            }
        }

        /// <summary>路線が指定した、運転台の明るさの変わり目です。</summary>
        private struct CabIlluminancePoint
        {
            public double Location;
            public float Value;
        }

        private readonly List<CabIlluminancePoint> CabIlluminances = new List<CabIlluminancePoint>();

        /// <summary>
        /// 路線が CabIlluminance 構文で指定した、運転台の明るさを読み取ります。
        /// 路線作者が「ここは暗い」と書いている区間なので、トンネルかどうかの判断に使えます。
        /// 影マップから推定するより確かで、駅の上家の下なども作者の意図どおりに扱えます。
        /// </summary>
        private void CollectCabIlluminance(Map map)
        {
            CabIlluminances.Clear();
            if (map is null) return;

            try
            {
                object list = map.CabIlluminanceObjects;
                if (list is null) return;

                foreach (object element in Enumerate(list))
                {
                    Type type = element.GetType();

                    double? location = ReadDouble(element, type.GetProperty("Location"));
                    if (!location.HasValue) continue;

                    // BVE は明るさそのものではなく、暗くする量を持っています。
                    // マップに CabIlluminance.Interpolate(0.75) と書くと 0.25 が入ります。
                    double? stored = ReadDouble(element, type.GetProperty("Value"));
                    if (!stored.HasValue) continue;

                    float value = (float)Math.Max(0, Math.Min(1, 1 - stored.Value));
                    CabIlluminances.Add(new CabIlluminancePoint { Location = location.Value, Value = value });
                }

                CabIlluminances.Sort((a, b) => a.Location.CompareTo(b.Location));
                if (CabIlluminances.Count > 0)
                {
                    var sample = new System.Text.StringBuilder();
                    for (int i = 0; i < Math.Min(5, CabIlluminances.Count); i++)
                    {
                        sample.Append($" [{CabIlluminances[i].Location:0} m = {CabIlluminances[i].Value:0.###}]");
                    }
                    Log.Write($"運転台の明るさの指定を {CabIlluminances.Count} 件読み取りました。暗い区間では影を控えます。{sample}");
                }
            }
            catch (Exception ex)
            {
                CabIlluminances.Clear();
                Log.Write("運転台の明るさを読み取れませんでした。影マップからの判定だけを使います。", ex);
            }
        }

        private static double? ReadDouble(object item, System.Reflection.PropertyInfo property)
        {
            if (property is null || !property.CanRead) return null;

            try
            {
                object value = property.GetValue(item);
                if (value is double d) return double.IsNaN(d) ? (double?)null : d;
                if (value is float f) return float.IsNaN(f) ? (double?)null : f;
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>
        /// BveEx の一覧を、変換できない要素で止まらないようにたどります。
        /// </summary>
        private static IEnumerable<object> Enumerate(object list)
        {
            if (!(list is System.Collections.IEnumerable sequence)) yield break;

            System.Collections.IEnumerator enumerator;
            try
            {
                enumerator = sequence.GetEnumerator();
            }
            catch (Exception)
            {
                yield break;
            }

            while (true)
            {
                object element;
                try
                {
                    if (!enumerator.MoveNext()) break;
                    element = enumerator.Current;
                }
                catch (Exception)
                {
                    continue;
                }

                if (!(element is null)) yield return element;
            }
        }

        /// <summary>
        /// いまいる場所の運転台の明るさを求め、描画側へ渡します。
        /// 指定が無い路線では 1 (明るい) として扱い、影マップからの判定だけを使います。
        /// </summary>
        private void UpdateCabIlluminance()
        {
            if (CabIlluminances.Count == 0)
            {
                Renderer.CabIlluminance = 1;
                return;
            }

            double trainLocation;
            try
            {
                if (!BveHacker.IsScenarioCreated)
                {
                    Renderer.CabIlluminance = 1;
                    return;
                }
                trainLocation = BveHacker.Scenario.VehicleLocation.Location;
            }
            catch (Exception)
            {
                Renderer.CabIlluminance = 1;
                return;
            }

            float value = 1;
            foreach (CabIlluminancePoint point in CabIlluminances)
            {
                if (point.Location > trainLocation) break;
                value = point.Value;
            }

            Renderer.CabIlluminance = Math.Max(0, Math.Min(1, value));
        }

        private PatchInvokationResult OnObjectDrawerDrawn(object sender, PatchInvokedEventArgs e)
        {
            if (!EndObjectDraw()) return PatchInvokationResult.DoNothing(e);

            // 他の列車まで描き終えたので、預かっていた半透明の面を描かせます。記録を閉じる前に行います。
            DrawDeferredStructures();

            if (!Recorder.IsRecording) return PatchInvokationResult.DoNothing(e);
            Recorder.EndFrame();

            if (!IsActive || CurrentDevice is null) return PatchInvokationResult.DoNothing(e);

            // BVE が 3D を描いていた時間です。描画の途中で BveShadow が記録に使った時間は除きます。
            if (Metrics.Enabled)
            {
                PendingBveDrawMs = Math.Max(0, Metrics.TicksToMilliseconds(Stopwatch.GetTimestamp() - LastFrameStart)
                    - Metrics.TicksToMilliseconds(FrameProcessingTicks));
            }

            try
            {
                // RouteDebug のときは、地下の区間で描いた灯りらしい材質のうち、光源に指定していないものを知らせます (仕様 13.2)。
                if (Settings.RouteDebug) CheckUndergroundLamps();
                // 装置の光を自列車のブロックの光に戻し、その弱める前の光を路線の光として読ませます (仕様 6.7 の 18)。
                PrepareSceneLight(CurrentDevice);
                Renderer.MeasurePerformance = Metrics.Enabled;
                Renderer.Render(CurrentDevice, Recorder);
                // 路線の光から北を推定するための記録を、地上にいる初めのフレームで取ります。
                if (!SunSnapshotDone) UpdateSunSnapshot();
                LastRenderEnd = Metrics.Enabled ? Stopwatch.GetTimestamp() : 0;
                if (Metrics.Enabled) AddMetricsFrame();
            }
            catch (Exception ex)
            {
                Fail("影の描画に失敗しました。", ex);
            }
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>前のフレームの描き始めからの間隔 [ms] です。このフレームの集計に使います。</summary>
        private double PendingIntervalMs;
        private long LastFrameStart;

        /// <summary>前のフレームで BveShadow が描き終えた時刻です。次のフレームの「それ以外」の時間を測ります。</summary>
        private long LastRenderEnd;
        private double PendingOutsideMs;
        private double PendingBveDrawMs;

        private bool LoggedGpuError;
        private bool LoggedGpuNote;

        /// <summary>影を描いたフレームの所要時間を集計に足し、区切りが来たらログに書きます。</summary>
        private void AddMetricsFrame()
        {
            if (!LoggedGpuError && Renderer.Perf.GpuError != null)
            {
                LoggedGpuError = true;
                Log.Write("GPU の時間を測れないので、CPU の時間だけを集計します: " + Renderer.Perf.GpuError);
            }
            if (!LoggedGpuNote && Renderer.Perf.GpuNote != null)
            {
                LoggedGpuNote = true;
                Log.Write("GPU の時間: " + Renderer.Perf.GpuNote);
            }

            // 配列は使い回します (FrameMetrics.AddFrame はその場で足し込むだけで、配列を持ち続けません)。
            int[] refresh = MetricsRefresh;
            int[] state = Renderer.CascadeRefreshState;
            for (int i = 0; i < refresh.Length; i++) refresh[i] = i < state.Length ? state[i] : 0;
            double recordMs = Metrics.TicksToMilliseconds(FrameProcessingTicks);
            double pollMs = Metrics.TicksToMilliseconds(FramePollTicks);
            double hookMs = Metrics.TicksToMilliseconds(FrameHookTicks);
            var sample = new FrameSample
            {
                IntervalMs = PendingIntervalMs,
                Shadowed = Renderer.LastFrameMeasured,
                RecordMs = recordMs,
                RecordPreludeMs = Math.Max(0, recordMs - pollMs - hookMs),
                RecordPollMs = pollMs,
                RecordHookMs = hookMs,
                BveDrawMs = PendingBveDrawMs,
                OutsideMs = PendingOutsideMs,
                Records = Recorder.Draws.Count,
                CasterDraws = Renderer.LastCasterDraws,
                ReceiverDraws = Renderer.LastReceiverDraws,
                AoDraws = Renderer.LastAoDraws,
                GlassDraws = Renderer.LastGlassDraws,
                CascadeRefresh = refresh,
            };
            if (sample.Shadowed)
            {
                PerfTimer perf = Renderer.Perf;
                double[] cpu = MetricsPhaseCpu;
                for (int i = 0; i < cpu.Length; i++) cpu[i] = Metrics.TicksToMilliseconds(perf.CpuTicks[i]);
                sample.PhaseCpuMs = cpu;
                if (perf.GpuFresh)
                {
                    Array.Copy(perf.GpuMs, MetricsPhaseGpu, Math.Min(perf.GpuMs.Length, MetricsPhaseGpu.Length));
                    sample.PhaseGpuMs = MetricsPhaseGpu;
                }
                sample.GpuBveMs = perf.GpuFresh ? perf.GpuBveMs : double.NaN;
            }
            string text = Metrics.AddFrame(Stopwatch.GetTimestamp(), sample);
            if (text != null) Log.Write(text);
        }

        /// <summary>AddMetricsFrame で FrameSample に渡す配列です。毎フレーム作らないよう使い回します。</summary>
        private readonly int[] MetricsRefresh = new int[4];
        private readonly double[] MetricsPhaseCpu = new double[PerfTimer.PhaseCount];
        private readonly double[] MetricsPhaseGpu = new double[PerfTimer.PhaseCount];

        private PatchInvokationResult OnBackgroundDrawing(object sender, PatchInvokedEventArgs e)
        {
            Recorder.PushSuppress();
            return PatchInvokationResult.DoNothing(e);
        }

        private PatchInvokationResult OnBackgroundDrawn(object sender, PatchInvokedEventArgs e)
        {
            Recorder.PopSuppress();
            return PatchInvokationResult.DoNothing(e);
        }

        private PatchInvokationResult OnStructureDrawing(object sender, PatchInvokedEventArgs e)
        {
            if (!Recorder.IsRecording || e.Args.Length < 2 || !(e.Args[1] is Matrix view)) return PatchInvokationResult.DoNothing(e);
            Recorder.SetStructureView(view);
            TrackAnchor(e.Instance);

            // BVE はストラクチャーを、不透明な面 → 半透明の面の順に描き、そのあとで他の列車を描きます。
            // 半透明の面は深度を書かないので、その奥を列車が通ると、列車がガラスより手前に見えます。
            // ここでは不透明な面だけを描かせ、半透明の面は列車を描き終えてから描かせます。
            if (Settings.TransparentOrder != TransparentOrderMode.Late || !IsActive) return PatchInvokationResult.DoNothing(e);
            try
            {
                if (!DrawStructureBlocks(e.Instance, e.Args[0], view, false)) return PatchInvokationResult.DoNothing(e);
                DeferredStructures = e.Instance;
                DeferredProvider = e.Args[0];
                DeferredView = view;
                return new PatchInvokationResult(SkipModes.SkipOriginal);
            }
            catch (Exception ex)
            {
                Fail("ストラクチャーの描画順を変えられませんでした。", ex);
                return PatchInvokationResult.DoNothing(e);
            }
        }

        /// <summary>付け替えを追うために覚えておくブロックの番号と、そのときの行列です。</summary>
        private int AnchorBlock = -1;
        private Matrix AnchorBlockWorld;

        /// <summary>いまのストラクチャーの基準の座標系から、地面に固定した座標系への変換です。</summary>
        private System.Numerics.Matrix4x4 BaseToAnchor = System.Numerics.Matrix4x4.Identity;

        /// <summary>
        /// BVE がストラクチャーの描画の基準を付け替えたら、その分を打ち消して、
        /// 影マップをそろえる座標系が地面に固定されたままになるようにします。
        ///
        /// BVE はブロック (25 m) を越えるたびに、描画の基準を新しいブロックへ移し、
        /// 各ブロックの行列を計算し直します。基準が動くと、影マップを 1 テクセル単位で
        /// そろえていた格子も動くので、25 m ごとに影全体が最大 1 テクセル (遠くでは数十 cm) 跳び、
        /// カーブでは光の向きまで基準と一緒に回っていました。
        /// 描画範囲の中ほどのブロックを 1 つ選んで行列を覚えておき、次のフレームで同じブロックの
        /// 行列が変わっていれば、それが基準の付け替えの分です。
        /// </summary>
        private void TrackAnchor(object drawerSource)
        {
            try
            {
                // 直に読む口があれば、ブロックの実体の配列をそのまま読みます (BveTypes の包みを作りません)。
                StructureBlockAccess access = BlockAccess;
                object[] rawBlocks = null;
                BveTypes.ClassWrappers.Extensions.WrappedArray<StructureBlock> blocks = null;
                int min, max;
                if (access != null)
                {
                    rawBlocks = access.Blocks(drawerSource);
                    min = access.MinDrawBlockIndex(drawerSource);
                    max = access.MaxDrawBlockIndexPlus1(drawerSource);
                }
                else
                {
                    StructureDrawer drawer = StructureDrawer.FromSource(drawerSource);
                    min = drawer.MinDrawBlockIndex;
                    max = drawer.MaxDrawBlockIndexPlus1;
                    blocks = drawer.Blocks;
                }

                if (AnchorBlock >= min && AnchorBlock < max)
                {
                    Matrix now = BlockWorld(access, rawBlocks, blocks, AnchorBlock);
                    if (!SameMatrix(now, AnchorBlockWorld))
                    {
                        // 行ベクトルの規約で、古い基準 → 新しい基準 = 古い行列の逆 × 新しい行列 です。
                        var oldWorld = MatrixConvert.ToNumerics(AnchorBlockWorld);
                        var newWorld = MatrixConvert.ToNumerics(now);
                        if (System.Numerics.Matrix4x4.Invert(oldWorld, out var oldInverse)
                            && System.Numerics.Matrix4x4.Invert(oldInverse * newWorld, out var newToOld))
                        {
                            BaseToAnchor = newToOld * BaseToAnchor;
                        }
                    }
                }
                else
                {
                    // ジャンプなどで追えなくなったら、いまの基準から数え直します。
                    BaseToAnchor = System.Numerics.Matrix4x4.Identity;
                    Recorder.AnchorEpoch++;
                    Recorder.AnchorOrientationEpoch++;
                }

                // 原点から遠ざかると float の精度が落ちるので、数 km ごとに原点だけを今の場所へ移します。
                // 向きまで戻すと、覚えている光の向きが別の向きを指してしまうので、向きは保ちます。
                // 移した分は描き手へ知らせ (Recorder.Reorigin)、取っておいた影と光の向きは捨てずに、位置合わせだけをずらして使い続けます。
                if (!Settings.StableAnchor)
                {
                    if (!BaseToAnchor.IsIdentity) Recorder.AnchorOrientationEpoch++;
                    BaseToAnchor = System.Numerics.Matrix4x4.Identity;
                }
                else if (BaseToAnchor.Translation.Length() > 4000)
                {
                    System.Numerics.Matrix4x4 kept = BaseToAnchor;
                    // 移す前の座標 = 移したあとの座標 + 移す前の平行移動 です。
                    Recorder.Reorigin(kept.Translation);
                    kept.M41 = 0;
                    kept.M42 = 0;
                    kept.M43 = 0;
                    BaseToAnchor = kept;
                }

                // 次のフレームで比べるブロックは、自列車のいるブロックにします。BVE が描画の基準 (行列が単位行列) にするブロックで、
                // 描く範囲がどう伸び縮みしても必ず入っています。範囲の中ほどにすると、ITV のプラグインが描画距離を書き換えて
                // 範囲が縮んだときに外れ、ジャンプと取り違えて取っておいた影を捨てていました。
                int trainBlock = ReadTrainBlockIndex();
                AnchorBlock = trainBlock >= min && trainBlock < max ? trainBlock : max > min ? (min + max) / 2 : -1;
                if (AnchorBlock >= 0) AnchorBlockWorld = BlockWorld(access, rawBlocks, blocks, AnchorBlock);

                // 各ブロックの起点 (レールの高さ) から 2 m 上の点を集めます。
                // 高くすると、天井の低い地下駅で点が天井より上に出て、地面の作られていない空から
                // 日が当たったと判定してしまいます。
                Recorder.TrackPoints.Clear();
                // 描く範囲のブロックの実体も覚えます。BVE がブロックを描くとき (TransparentOrder = bve) に、その番号を探すためです。
                BeginFrameBlocks(min, Math.Max(0, max - min));
                for (int i = min; i < max; i++)
                {
                    AddFrameBlock(rawBlocks != null ? rawBlocks[i] : blocks[i].Src);
                    Matrix world = BlockWorld(access, rawBlocks, blocks, i);
                    Recorder.TrackPoints.Add(new System.Numerics.Vector3(
                        world.M41 + world.M21 * 2, world.M42 + world.M22 * 2, world.M43 + world.M23 * 2));
                }

                System.Numerics.Matrix4x4.Invert(BaseToAnchor, out var anchorToBase);
                Recorder.AnchorToBase = anchorToBase;

                // 地面に固定した座標系が、路線の初めの直線から見てどちらを向いているかを求めます (向きを作り直したときだけ)。
                UpdateSunAnchor(access, rawBlocks, blocks, min, max);
            }
            catch (Exception)
            {
                DropSunAnchor();
                AnchorBlock = -1;
                BeginFrameBlocks(0, 0);
                Recorder.AnchorToBase = System.Numerics.Matrix4x4.Identity;
                Recorder.AnchorEpoch++;
                Recorder.AnchorOrientationEpoch++;
            }
        }

        /// <summary>i 番のブロックの行列 (ブロックの座標系 → BVE の描画の基準) です。直に読む口があれば、包みを作らずに読みます。</summary>
        private static Matrix BlockWorld(StructureBlockAccess access, object[] rawBlocks,
            BveTypes.ClassWrappers.Extensions.WrappedArray<StructureBlock> blocks, int i)
            => rawBlocks != null ? access.WorldMatrix(rawBlocks[i]) : blocks[i].WorldMatrix;

        /// <summary>自列車のいるブロックの番号です。読めなければ −1 です。</summary>
        private int ReadTrainBlockIndex()
        {
            try { return BveHacker.IsScenarioCreated ? BveHacker.Scenario.VehicleLocation.BlockIndex : -1; }
            catch (Exception) { return -1; }
        }

        private static bool SameMatrix(Matrix a, Matrix b)
        {
            return Math.Abs(a.M41 - b.M41) < 1e-3f && Math.Abs(a.M42 - b.M42) < 1e-3f && Math.Abs(a.M43 - b.M43) < 1e-3f
                && Math.Abs(a.M11 - b.M11) < 1e-6f && Math.Abs(a.M13 - b.M13) < 1e-6f && Math.Abs(a.M31 - b.M31) < 1e-6f
                && Math.Abs(a.M22 - b.M22) < 1e-6f && Math.Abs(a.M23 - b.M23) < 1e-6f && Math.Abs(a.M32 - b.M32) < 1e-6f;
        }

        /// <summary>半透明の面をあとで描くために預かった、ストラクチャーの描画の引数です。</summary>
        private object DeferredStructures;
        private object DeferredProvider;
        private Matrix DeferredView;

        private System.Reflection.MethodInfo BlockDraw;

        /// <summary>ブロックの描画メソッドに渡す引数の配列です。描くたびに作らないよう使い回します。</summary>
        private readonly object[] BlockDrawArgs = new object[3];
        private static readonly object BoxedTrue = true;
        private static readonly object BoxedFalse = false;

        /// <summary>
        /// ストラクチャーのブロックを、BVE と同じく奥から手前の順に描かせます。
        /// transparent が真なら半透明の面だけ、偽なら不透明な面だけです。
        /// </summary>
        private bool DrawStructureBlocks(object drawerSource, object provider, Matrix view, bool transparent)
        {
            if (BlockDraw is null)
            {
                Type blockType = BveHacker.BveTypes.GetClassInfoOf<StructureBlock>().OriginalType;
                foreach (System.Reflection.MethodInfo method in blockType.GetMethods(System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                {
                    System.Reflection.ParameterInfo[] p = method.GetParameters();
                    if (method.ReturnType == typeof(void) && p.Length == 3 && p[0].ParameterType == provider.GetType()
                        && p[1].ParameterType == typeof(Matrix) && p[2].ParameterType == typeof(bool))
                    {
                        BlockDraw = method;
                        break;
                    }
                }
                if (BlockDraw is null) return false;
                BlockDrawCall = StructureBlockAccess.CreateDraw(BlockDraw);
            }

            // 直に呼ぶ口と、ブロックを直に読む口があれば、引数の配列も包みも作らずに描かせます。
            StructureBlockAccess access = BlockAccess;
            Action<object, object, Matrix, bool> draw = BlockDrawCall;
            if (access != null && draw != null)
            {
                object[] rawBlocks = access.Blocks(drawerSource);
                int first = access.MinDrawBlockIndex(drawerSource);
                int last = access.MaxDrawBlockIndexPlus1(drawerSource) - 1;
                LoopingBlocks = true;
                try
                {
                    for (int i = last; i >= first; i--)
                    {
                        CurrentBlock = i;
                        draw(rawBlocks[i], provider, view, transparent);
                    }
                }
                finally
                {
                    CurrentBlock = -1;
                    LoopingBlocks = false;
                }
                return true;
            }

            StructureDrawer drawer = StructureDrawer.FromSource(drawerSource);
            var blocks = drawer.Blocks;
            int min = drawer.MinDrawBlockIndex;
            object[] args = BlockDrawArgs;
            args[0] = provider;
            args[1] = view;
            args[2] = transparent ? BoxedTrue : BoxedFalse;
            // 描いているブロックの番号を覚えます。BVE はブロックを描くたびに光を設定し直すので、その光をこのブロックの距離程で求めます。
            LoopingBlocks = true;
            try
            {
                for (int i = drawer.MaxDrawBlockIndexPlus1 - 1; i >= min; i--)
                {
                    CurrentBlock = i;
                    BlockDraw.Invoke(blocks[i].Src, args);
                }
            }
            finally
            {
                CurrentBlock = -1;
                LoopingBlocks = false;
                args[0] = null;
            }
            return true;
        }

        /// <summary>預かっておいた、ストラクチャーの半透明の面を描かせます。</summary>
        private void DrawDeferredStructures()
        {
            if (DeferredStructures is null) return;
            object drawer = DeferredStructures;
            DeferredStructures = null;
            try
            {
                DrawStructureBlocks(drawer, DeferredProvider, DeferredView, true);
            }
            catch (Exception ex)
            {
                Fail("ストラクチャーの半透明の面を描けませんでした。", ex);
            }
            finally
            {
                DeferredProvider = null;
            }
        }

        private PatchInvokationResult OnModelDrawing(object sender, PatchInvokedEventArgs e)
            => RecordModelDraw(e, null);

        private PatchInvokationResult OnPutBetweenDrawing(object sender, PatchInvokedEventArgs e)
            => RecordModelDraw(e, e.Args.Length >= 3 ? e.Args[2] as Vector3[] : null);

        private PatchInvokationResult RecordModelDraw(PatchInvokedEventArgs e, Vector3[] deformedPositions)
        {
            RecordFromHook(e.Instance, e.Args.Length >= 2 && e.Args[1] is bool b && b, deformedPositions);
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>BVE がモデルを描く直前に呼ばれます (FastDrawHooks と、汎用の割り込みの両方から)。</summary>
        internal void RecordFromHook(object instance, bool skipZWrite, Vector3[] deformedPositions)
        {
            if (!Recorder.IsRecording || CurrentDevice is null) return;

            long startedAt = Metrics.Enabled ? Stopwatch.GetTimestamp() : 0;
            try
            {
                Recorder.OnModelDraw(instance, CurrentDevice, skipZWrite, deformedPositions);
            }
            catch (Exception ex)
            {
                Recorder.EndFrame();
                Fail("モデルの記録に失敗しました。", ex);
            }
            if (Metrics.Enabled)
            {
                long ticks = Stopwatch.GetTimestamp() - startedAt;
                FrameProcessingTicks += ticks;
                FrameHookTicks += ticks;
            }
        }

        /// <summary>BVE がモデルを描き終えたあとに呼ばれます。記録のときに変えた描画の状態を戻します。</summary>
        internal void RestoreFromHook()
        {
            try { Recorder.RestoreAfterModelDraw(CurrentDevice); }
            catch (Exception ex) { Fail("モデルの描画状態を戻せませんでした。", ex); }
        }

        /// <summary>
        /// デバイスがいま描ける状態かどうかです。失われている間は面を作り直せません。
        /// </summary>
        private static bool IsDeviceUsable(Device device)
        {
            try
            {
                return device.TestCooperativeLevel().IsSuccess;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// モデルを描き終えたら、硬く抜くために変えた状態を元へ戻します。
        /// 戻さないと、続けて描かれる面まで同じ描き方になってしまいます。
        /// </summary>
        private PatchInvokationResult OnModelDrawn(object sender, PatchInvokedEventArgs e)
        {
            RestoreFromHook();
            return PatchInvokationResult.DoNothing(e);
        }

        private PatchInvokationResult OnDeviceLost(object sender, PatchInvokedEventArgs e)
        {
            Recorder.EndFrame();
            CurrentDevice = null;
            CurrentDevicePointer = IntPtr.Zero;
            try { Renderer.ReleaseDeviceResources(); }
            catch (Exception ex) { Fail("デバイスの解放に失敗しました。", ex); }
            // 装置を作り直したあとの最初のフレームで、色の補正と局所光の面を先に用意し直します。
            RequestProfilePrewarm();
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>
        /// BVE が前後の描画距離を求め直すメソッド (DrawDistanceManager.UpdateEachDirectionDrawDistance) の後ろに割り込みます。
        /// BVE は描画距離の設定が変わるたびに (ITV のプラグインが一時的に描画距離を書き換えて戻したときも) 後ろの距離を元の値に戻し、
        /// 続けて描くブロックの範囲を作り直します。ここで後ろの距離を伸ばしておけば、作り直す範囲にも伸ばした距離が入ります。
        /// </summary>
        private void PatchDrawDistance()
        {
            try
            {
                FastMethod update = BveHacker.BveTypes.GetClassInfoOf<DrawDistanceManager>()
                    .GetSourceMethodOf(nameof(DrawDistanceManager.UpdateEachDirectionDrawDistance));
                AddPatch(update, PatchType.Postfix, OnDrawDistanceUpdated);
            }
            catch (Exception ex)
            {
                Log.Write("描画距離を求め直すメソッドに割り込めませんでした。後ろの建物の影は、描画距離の設定が変わると一時的に欠けることがあります。", ex);
            }
        }

        private PatchInvokationResult OnDrawDistanceUpdated(object sender, PatchInvokedEventArgs e)
        {
            try
            {
                double wanted = Settings.ShadowBackDistance;
                if (!IsActive || !(wanted > 0) || e.Instance is null || !ReferenceEquals(e.Instance, BackDrawDistanceOwner)) return PatchInvokationResult.DoNothing(e);
                DrawDistanceManager distances = DrawDistanceManager.FromSource(e.Instance);
                // いま BVE が求め直した値が、BVE の元の値です。
                double original = distances.BackDrawDistance;
                OriginalBackDrawDistance = original;
                if (original < wanted) distances.BackDrawDistance = wanted;
            }
            catch (Exception)
            {
            }
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>BVE がもともと持っていた、カメラの後ろを描く距離 [m] です。伸ばしていなければ NaN です。</summary>
        private double OriginalBackDrawDistance = double.NaN;
        private object BackDrawDistanceOwner;

        /// <summary>
        /// 影を出している間だけ、BVE がカメラの後ろを描く距離を ShadowBackDistance まで伸ばします。
        /// BVE は後ろを 50 m ほどしか描かないので、通り過ぎた建物がその範囲を出たとたんに影ごと消えるためです。
        /// 影を切ったときと、シナリオを閉じたときは元に戻します。
        /// </summary>
        private void UpdateBackDrawDistance(object objectDrawerSource, bool active)
        {
            try
            {
                DrawDistanceManager distances = ObjectDrawer.FromSource(objectDrawerSource).DrawDistanceManager;
                // 遠景の影マップは、BVE の前の描画距離まで影を出します。投影の奥の距離は ITV などが一時的に変えるので、こちらを渡します。
                Renderer.FrontDrawDistance = (float)distances.FrontDrawDistance;
                if (!ReferenceEquals(distances.Src, BackDrawDistanceOwner))
                {
                    // シナリオを読み直すと別の物になります。前の物は元に戻す必要がありません。
                    BackDrawDistanceOwner = distances.Src;
                    OriginalBackDrawDistance = double.NaN;
                }

                double wanted = Settings.ShadowBackDistance;
                if (active && wanted > 0)
                {
                    if (double.IsNaN(OriginalBackDrawDistance)) OriginalBackDrawDistance = distances.BackDrawDistance;
                    double target = Math.Max(OriginalBackDrawDistance, wanted);
                    if (Math.Abs(distances.BackDrawDistance - target) > 0.01) distances.BackDrawDistance = target;
                }
                else if (!double.IsNaN(OriginalBackDrawDistance))
                {
                    distances.BackDrawDistance = OriginalBackDrawDistance;
                    OriginalBackDrawDistance = double.NaN;
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// 読み込んだマップの名前から、路線が選んだ天候 (雨や雪) を見分けます。
        /// 晴れ用と雨用のマップをランダムに選ぶ路線 (Map_fine.txt と Map_rain.txt、Map-Dry.txt と Map-Wet.txt など) で、
        /// 雨のマップなのに BveShadow が晴れの太陽を足して、路線の天候と食い違うのを防ぎます。
        /// </summary>
        private void DetectRouteWeather()
        {
            Renderer.RouteRainy = false;
            string path = null;
            try { path = BveHacker.MapLoader?.FilePath; }
            catch (Exception) { path = null; }
            if (string.IsNullOrEmpty(path)) return;

            string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            foreach (string word in RainWords)
            {
                if (name.IndexOf(word, StringComparison.Ordinal) < 0) continue;
                Renderer.RouteRainy = true;
                Log.Write($"読み込んだマップ「{Path.GetFileName(path)}」は雨や雪のマップなので、天候を路線に任せているあいだは、太陽まわりの効果 (直射光の無い路線の太陽、まぶしさ) を出しません。");
                return;
            }
        }

        /// <summary>雨や雪のマップの名前に含まれる語です。</summary>
        private static readonly string[] RainWords = { "rain", "wet", "snow", "storm", "雨", "雪" };

        private void OnScenarioClosed(EventArgs e)
        {
            TimetablePoints = null;
            StationLocations = null;
            SetLateMoves(false);
            LateMoves.Clear();
            // 書き換えた材質 (疑似影の板、ChangeMaterial、ChangeAlpha) を戻し、区間の表を捨てます。次のシナリオへ持ち越しません。
            ResetProfileSession();
            Recorder.EndFrame();
            CurrentDevice = null;
            Cache.Clear();
            Metrics.Reset();
            NamesReady = false;
            Renderer.ReleaseDeviceResources();
            Renderer.ResetDiagnostics();
            // 背景の変わり目と明るさは、次のシナリオへ持ち越しません。
            Renderer.ClearBackgrounds();
            Capture.Reset();
            Jumped = false;

            // 別の路線では、ブロックの番号が同じでも別の場所です。地面に固定した座標系を数え直します。
            AnchorBlock = -1;
            BaseToAnchor = System.Numerics.Matrix4x4.Identity;
            Recorder.AnchorToBase = System.Numerics.Matrix4x4.Identity;
            Recorder.AnchorEpoch++;
            DeferredStructures = null;
            DeferredProvider = null;
            AutoRunSeconds = 0;
            LastFrameLocation = double.NaN;
            ResetSunSession();
            ResetLightSession();
            // 車両の灯火の状態と隠す集合を捨てます。次のシナリオへ持ち越しません。
            ResetVehicleSession();
            Passes.Reset();
            LoggedOtherPass = false;
        }

        private void Fail(string message, Exception ex)
        {
            HasFailed = true;
            Log.Write(message + " このセッションでは影の描画を停止します。", ex);
            // BveShadow が光を描かなくなるので、隠していた運転台の光の絵を元に戻します。
            try
            {
                DropVehicleSession();
            }
            catch (Exception)
            {
            }
            try
            {
                Renderer.Dispose();
            }
            catch (Exception)
            {
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        private static bool IsKeyDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        /// <summary>
        /// 手前の窓が BVE の主画面かどうかです。影・天候・前照灯・路線の指定のキーは、このときだけ受け付けます。
        /// 試験用画面や MultiView・PanelViewEX の窓が手前のときに Ctrl+S などを押しても、影や天候が変わらないようにします
        /// (BVE のどれかの窓が手前かどうか (Form.ActiveForm) だけでは、これらの窓を見分けられません)。
        /// 主画面が分からないときは、今までどおり BVE のどれかの窓が手前かどうかで決めます。
        /// </summary>
        private bool IsMainWindowForeground()
        {
            IntPtr main = IntPtr.Zero;
            try
            {
                System.Windows.Forms.Form form = BveHacker.MainFormSource;
                if (form != null && !form.IsDisposed && form.IsHandleCreated) main = form.Handle;
            }
            catch (Exception)
            {
            }
            if (main == IntPtr.Zero) return System.Windows.Forms.Form.ActiveForm != null;
            return GetForegroundWindow() == main;
        }

        /// <summary>
        /// シナリオの時刻を描画側へ渡します。季節を指定しているときに、太陽の位置を決めるのに使います。
        /// </summary>
        private void UpdateSceneTime()
        {
            if (float.IsNaN(Settings.SunDeclination)) return;
            Renderer.SceneTimeHours = ReadSceneHours();
        }

        /// <summary>
        /// 太陽の位置を決める時刻 [時] (0〜24) です。SunClock (BVE の時計、時刻表、決まった時刻) と SunTimeOffset に従います。
        /// 分からなければ NaN です。季節の太陽 (UpdateSceneTime) と、ChangeAlpha の昼夜に使います。
        /// </summary>
        private double ReadSceneHours()
        {
            try
            {
                if (!BveHacker.IsScenarioCreated) return double.NaN;

                double hours;
                if (!double.IsNaN(Settings.SunClockHours))
                {
                    hours = Settings.SunClockHours;
                }
                else
                {
                    hours = BveHacker.Scenario.TimeManager.TimeMilliseconds / 3600000.0;
                    if (Settings.SunClock == "timetable")
                    {
                        double timetable = TimetableHours(BveHacker.Scenario.VehicleLocation.Location);
                        if (!double.IsNaN(timetable)) hours = timetable;
                    }
                }
                hours += Settings.SunTimeOffset;
                return ((hours % 24) + 24) % 24;
            }
            catch (Exception)
            {
                return double.NaN;
            }
        }

        /// <summary>駅の停止位置 [m] です。距離程の順に並べます。</summary>
        private List<double> StationLocations;

        /// <summary>
        /// 自列車が駅のホームの範囲 (停止位置から StationLength 手前まで) にいる度合いを、前後 StationFade でなめらかに求めます (自動の駅の範囲)。
        /// 路線の指定の区間の表が無いときに使います。区間の表があれば、フレームの描き始めに区間の表の停止位置で求め直し、Platform の K と C を重ねます。
        /// </summary>
        private void UpdateStationFactor()
        {
            // 駅の範囲は、駅で影を薄くするとき (StationShadow) と、暗いトンネルの扱いで駅を路線の光のままにするときに使います。
            // ここで見るのは ini の dark だけです。路線の指定の dark (TunnelLighting = auto) は区間の表があるときだけ効き、そのときはこの値を使いません。
            bool tunnelStations = Settings.TunnelLighting == "dark" && Settings.TunnelStations;
            if (!tunnelStations && Settings.StationShadow >= 0.999f)
            {
                SetAutoStation(0);
                return;
            }
            try
            {
                if (!BveHacker.IsScenarioCreated)
                {
                    SetAutoStation(0);
                    return;
                }
                if (StationLocations is null)
                {
                    StationLocations = new List<double>();
                    StationList stations = BveHacker.Scenario.Map.Stations;
                    for (int i = 0; i < stations.Count; i++) StationLocations.Add(Station.FromSource(stations[i].Src).Location);
                    StationLocations.Sort();
                }
                double location = BveHacker.Scenario.VehicleLocation.Location;
                double best = 0;
                foreach (double stop in StationLocations)
                {
                    double start = stop - Settings.StationLength;
                    double end = stop + 30;
                    double outside = location < start ? start - location : location > end ? location - end : 0;
                    double inside = 1 - Math.Min(1, outside / Math.Max(1, Settings.StationFade));
                    if (inside > best) best = inside;
                }
                // なめらかにつなぎます。
                SetAutoStation((float)(best * best * (3 - 2 * best)));
            }
            catch (Exception)
            {
                SetAutoStation(0);
            }
        }

        /// <summary>自動の駅の範囲の値を覚えます。描画側の駅らしさは、フレームの描き始めに区間の値を重ねて決め直します。</summary>
        private void SetAutoStation(float value)
        {
            AutoStationValue = value;
            Renderer.StationFactor = value;
        }

        /// <summary>駅の距離程と時刻 [ミリ秒] です。時刻のある駅だけを、距離程の順に並べます。</summary>
        private List<KeyValuePair<double, double>> TimetablePoints;

        /// <summary>
        /// いまの位置の時刻を、前後の駅に登録された時刻から距離程で割り振って求めます [時]。
        /// 前の駅は発車時刻 (無ければ到着時刻)、次の駅は到着時刻 (無ければ発車時刻) を使います。時刻が分からなければ NaN です。
        /// </summary>
        private double TimetableHours(double location)
        {
            if (TimetablePoints is null) TimetablePoints = ReadTimetable();
            List<KeyValuePair<double, double>> points = TimetablePoints;
            if (points.Count == 0) return double.NaN;
            if (location <= points[0].Key) return points[0].Value / 3600000.0;
            for (int i = 1; i < points.Count; i++)
            {
                if (location > points[i].Key) continue;
                KeyValuePair<double, double> a = points[i - 1];
                KeyValuePair<double, double> b = points[i];
                double t = (location - a.Key) / Math.Max(b.Key - a.Key, 1e-3);
                return (a.Value + (b.Value - a.Value) * t) / 3600000.0;
            }
            return points[points.Count - 1].Value / 3600000.0;
        }

        private List<KeyValuePair<double, double>> ReadTimetable()
        {
            var points = new List<KeyValuePair<double, double>>();
            try
            {
                StationList stations = BveHacker.Scenario.Map.Stations;
                for (int i = 0; i < stations.Count; i++)
                {
                    Station station = Station.FromSource(stations[i].Src);
                    double arrival = station.ArrivalTimeMilliseconds;
                    double departure = station.DepartureTimeMilliseconds;
                    // 時刻が書かれていない駅 (0 以下) は使いません。
                    if (arrival > 0) points.Add(new KeyValuePair<double, double>(station.Location, arrival));
                    if (departure > 0 && departure != arrival) points.Add(new KeyValuePair<double, double>(station.Location + 1e-3, departure));
                }
                points.Sort((a, b) => a.Key.CompareTo(b.Key));
                Log.Write($"駅の時刻を {points.Count} 点読み取りました (SunClock = timetable)。");
            }
            catch (Exception ex)
            {
                Log.Write("駅の時刻を読み取れませんでした。BVE の時計を使います。", ex);
                points.Clear();
            }
            return points;
        }

        /// <summary>
        /// 設定したキーで影を入り切りします。BVE の画面が手前にあるときだけ効きます。
        /// 影の有無を見比べながら走れるようにするためのものです。
        /// </summary>
        private void UpdateToggleKey()
        {
            if (Settings.ToggleKeyCode == 0) return;
            if (!IsMainWindowForeground()) return;

            bool down = IsKeyDown(Settings.ToggleKeyCode)
                && (!Settings.ToggleKeyCtrl || IsKeyDown(0x11))
                && (!Settings.ToggleKeyShift || IsKeyDown(0x10))
                && (!Settings.ToggleKeyAlt || IsKeyDown(0x12));

            if (down && !ToggleKeyWasDown)
            {
                IsEnabled = !IsEnabled;
                Log.Write(IsEnabled ? "影を有効にしました。" : "影を無効にしました。");
            }

            ToggleKeyWasDown = down;
        }

        private bool WeatherKeyWasDown;

        /// <summary>
        /// 設定したキーで天候を route → clear → overcast の順に切り替えます。見比べながら走れるようにするためのものです。
        /// 設定ファイルを読み直して天候だけ差し替え、描画の部品が持っている設定へ写します。
        /// </summary>
        private bool HeadlightKeyWasDown;

        /// <summary>
        /// 設定したキーで、前照灯のハイビームとロービームを切り替えます。前照灯が車両の状態 (ATS のパネルの値など) に従っている車両では切り替えず、
        /// シナリオで 1 回だけログに書きます (車両の仕様 9.4、決めたこと D4。OnHeadlightKeyPressed)。
        /// </summary>
        private void UpdateHeadlightKey()
        {
            if (Settings.HeadlightKeyCode == 0) return;
            if (!IsMainWindowForeground()) return;

            bool down = IsKeyDown(Settings.HeadlightKeyCode)
                && (!Settings.HeadlightKeyCtrl || IsKeyDown(0x11))
                && (!Settings.HeadlightKeyShift || IsKeyDown(0x10))
                && (!Settings.HeadlightKeyAlt || IsKeyDown(0x12));

            if (down && !HeadlightKeyWasDown) OnHeadlightKeyPressed();

            HeadlightKeyWasDown = down;
        }

        private void UpdateWeatherKey()
        {
            if (Settings.WeatherKeyCode == 0) return;
            if (!IsMainWindowForeground()) return;

            bool down = IsKeyDown(Settings.WeatherKeyCode)
                && (!Settings.WeatherKeyCtrl || IsKeyDown(0x11))
                && (!Settings.WeatherKeyShift || IsKeyDown(0x10))
                && (!Settings.WeatherKeyAlt || IsKeyDown(0x12));

            if (down && !WeatherKeyWasDown)
            {
                // TS HUD や一時停止の画面で選んだ天候からも順に進めます。当てるのは同じ Tick の ApplyRuntimeChanges です。
                WeatherKind next = ShadowSettings.NextWeather(ShadowSettings.ParseWeatherName(CurrentRaw("Weather")));
                Override("Weather", ShadowSettings.WeatherName(next));
                Log.Write($"天候を「{WeatherLabel(next)}」にしました。");
            }

            WeatherKeyWasDown = down;
        }

        /// <summary>天候の名前です。一時停止の画面の段 (路線のまま / 晴れ / 曇り) とそろえます。</summary>
        private static string WeatherLabel(WeatherKind weather)
            => weather == WeatherKind.Clear ? "晴れ" : weather == WeatherKind.Overcast ? "曇り" : "路線のまま";

        public override void Tick(TimeSpan elapsed)
        {
            AutoRun(elapsed);
            UpdateToggleKey();
            UpdateWeatherKey();
            UpdateHeadlightKey();
            UpdateRouteProfileKey();
            UpdateVehicleProfileKey();
            UpdateSpecCheck();
            UpdateVisualToolRegistration();
            ApplyRuntimeChanges();
            RefreshSunSettings();
            UpdateTrialSettingsDecision();
            UpdateSceneTime();
            UpdateStationFactor();
            UpdateCabIlluminance();

            // 調査用の駅ジャンプです。指定した距離程へ一度だけ移動します。
            // 影の出方を駅間や特定の地点で確かめたいときに使います。
            if (Jumped || !(Settings.JumpTo > 0)) return;

            try
            {
                if (!BveHacker.IsScenarioCreated) return;

                BveHacker.Scenario.VehicleLocation.SetLocation(Settings.JumpTo, true);
                Jumped = true;
                Log.Write($"距離程 {Settings.JumpTo:0} m へ移動しました。");
            }
            catch (Exception ex)
            {
                Jumped = true;
                Log.Write("距離程の指定に失敗しました。", ex);
            }
        }

        public override void Dispose()
        {
            TrialHost?.Dispose();
            SetLateMoves(false);
            Recorder.EndFrame();
            CurrentDevice = null;
            BveHacker.ScenarioClosed -= OnScenarioClosed;
            BveHacker.ScenarioCreated -= OnScenarioCreated;
            BveHacker.ScenarioCreated -= OnVehicleScenarioCreated;
            // 車両の ATS キーとレバーサーの通知の購読を外します。
            StopVehicleInputs();
            if (UsesFastDrawHooks) FastDrawHooks.Uninstall();
            MainPassHooks.Uninstall();
            LightHooks.Uninstall();
            PanelHooks.Uninstall();
            PanelElementHooks.Uninstall();
            if (VisualToolRegistered) VisualToolBridge.Unregister(HubPrefix);
            MaterialOverrides.RestoreAll();
            foreach (HarmonyPatch patch in Patches) patch.Dispose();
            Patches.Clear();
            Cache.Clear();
            Renderer.Dispose();
        }
    }
}
