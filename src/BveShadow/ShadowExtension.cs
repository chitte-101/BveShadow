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
using BveShadow.Rendering;

namespace BveShadow
{
    /// <summary>
    /// BVE の 3D 描画に、太陽光の影 (カスケードシャドウマップ) を加える BveEX 拡張機能です。
    /// </summary>
    [Plugin(PluginType.Extension)]
    [Togglable]
    internal sealed class ShadowExtension : AssemblyPluginBase, ITogglableExtension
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

        private Device CurrentDevice;
        private bool HasFailed;
        private bool NamesReady;

        public ShadowExtension(PluginBuilder builder) : base(builder)
        {
            string directory = Path.GetDirectoryName(Location);
            Log.Initialize(directory);

            var warnings = new List<string>();
            Settings = ShadowSettings.Load(Path.Combine(directory, "BveShadow.ini"), warnings);
            foreach (string warning in warnings) Log.Write("設定: " + warning);

            var ruleWarnings = new List<string>();
            Rules = ShadowRules.Load(Path.Combine(directory, "BveShadow.rules.txt"), ruleWarnings);
            foreach (string warning in ruleWarnings) Log.Write("BveShadow.rules.txt: " + warning);

            IsEnabled = Settings.Enabled;
            Recorder = new FrameRecorder(Cache);
            Capture = new DiagnosticsCapture(directory, Settings.AutoCapture);
            Renderer = new ShadowRenderer(Settings, Capture);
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

                FastMethod backgroundDraw = background.GetSourceMethodOf(nameof(Background.Draw));
                AddPatch(backgroundDraw, PatchType.Prefix, OnBackgroundDrawing);
                AddPatch(backgroundDraw, PatchType.Postfix, OnBackgroundDrawn);

                AddPatch(structureDrawer.GetSourceMethodOf(nameof(StructureDrawer.Draw)), PatchType.Prefix, OnStructureDrawing);
                AddPatch(model.GetSourceMethodOf(nameof(Model.Draw)), PatchType.Prefix, OnModelDrawing);
                AddPatch(objectDrawer.GetSourceMethodOf(nameof(ObjectDrawer.OnDeviceLost)), PatchType.Prefix, OnDeviceLost);
                BveHacker.ScenarioClosed += OnScenarioClosed;
            }
            catch
            {
                Dispose();
                throw;
            }

            Log.Write($"BveShadow {Version} を読み込みました。解像度 {Settings.Resolution}px、カスケード {string.Join(" / ", Settings.CascadeDistances)} m、影の濃さ {Settings.Strength}。");
        }

        public override string Title => "BveShadow";
        public override string Description => "太陽光による影を BVE の 3D 表示に加えます。";

        public bool IsEnabled { get; set; }

        private void AddPatch(FastMethod method, PatchType type, PatchInvokedEventHandler handler)
        {
            HarmonyPatch patch = HarmonyPatch.Patch(nameof(BveShadow), method.Source, type);
            Patches.Add(patch);
            patch.Invoked += handler;
        }

        private bool IsActive => IsEnabled && !HasFailed;

        private PatchInvokationResult OnObjectDrawerDrawing(object sender, PatchInvokedEventArgs e)
        {
            if (!IsActive) return PatchInvokationResult.DoNothing(e);

            long startedAt = Metrics.Enabled ? Stopwatch.GetTimestamp() : 0;
            try
            {
                CurrentDevice = Direct3DProvider.Instance.Device;
                if (!NamesReady) ReadStructureNames(e.Instance);
                Recorder.BeginFrame();
            }
            catch (Exception ex)
            {
                Fail("描画の開始時に失敗しました。", ex);
            }
            FrameProcessingTicks = Metrics.Enabled ? Stopwatch.GetTimestamp() - startedAt : 0;
            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>
        /// ストラクチャー名とモデルの対応を読み取ります。BveShadow.rules.txt の指定と、調査データの名前に使います。
        /// </summary>
        private void ReadStructureNames(object objectDrawerSource)
        {
            NamesReady = true;

            var names = new List<KeyValuePair<object, string>>();
            var signals = new List<object>();
            Map map = null;
            try
            {
                map = ObjectDrawer.FromSource(objectDrawerSource).Map;
                foreach (string key in map.StructureModels.Keys)
                {
                    Model model = map.StructureModels[key];
                    if (!(model is null)) names.Add(new KeyValuePair<object, string>(model.Src, key));
                }
            }
            catch (Exception ex)
            {
                Log.Write("ストラクチャー名を読み取れませんでした。BveShadow.rules.txt の指定は効きません。", ex);
                names.Clear();
            }

            if (!Settings.SignalReceivesShadow && !(map is null)) CollectSignalModels(map, signals);

            Cache.SetNames(names, Rules, signals, Settings.SignalReceivesShadow);
            Log.Write($"ストラクチャー {names.Count} 件の名前を読み取りました。"
                + (Rules.Count > 0 ? $"BveShadow.rules.txt の指定 {Rules.Count} 件を適用します。" : string.Empty)
                + (signals.Count > 0 ? $"信号機 {signals.Count} 件は影を受けません。" : string.Empty));
        }

        /// <summary>
        /// Signal[].Put で置かれた信号ストラクチャーのモデルを集めます。
        /// 現示が日陰で見づらくならないよう、影を受けない対象にします。
        /// BveEx の型は路線によって中身が変わるため、反射でたどり、読めない要素は飛ばします。
        /// </summary>
        private static void CollectSignalModels(Map map, List<object> models)
        {
            try
            {
                object structures = map.Structures;
                object signals = structures?.GetType().GetProperty("Signals")?.GetValue(structures);
                AddModelsFrom(signals, models, 0);
            }
            catch (Exception ex)
            {
                Log.Write("信号ストラクチャーの一覧を読み取れませんでした。信号機も影を受けます。", ex);
            }
        }

        /// <summary>入れ子になったリストをたどって、Model を持つ要素を集めます。読めない要素は飛ばします。</summary>
        private static void AddModelsFrom(object item, List<object> models, int depth)
        {
            if (item is null || depth > 4) return;

            if (item is Model wrapper)
            {
                if (!(wrapper.Src is null)) models.Add(wrapper.Src);
                return;
            }

            Type type = item.GetType();

            System.Reflection.PropertyInfo modelProperty = type.GetProperty("Model");
            if (!(modelProperty is null))
            {
                try
                {
                    AddModelsFrom(modelProperty.GetValue(item), models, depth + 1);
                }
                catch (Exception)
                {
                }
                return;
            }

            // 番号で 1 つずつ取り出します。ラッパーに変換できない要素があっても、そこで止まりません。
            System.Reflection.PropertyInfo countProperty = type.GetProperty("Count");
            System.Reflection.PropertyInfo indexer = type.GetProperty("Item", new[] { typeof(int) });
            if (!(countProperty is null) && !(indexer is null))
            {
                int count;
                try
                {
                    count = (int)countProperty.GetValue(item);
                }
                catch (Exception)
                {
                    return;
                }

                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        AddModelsFrom(indexer.GetValue(item, new object[] { i }), models, depth + 1);
                    }
                    catch (Exception)
                    {
                    }
                }
                return;
            }

            if (item is System.Collections.IEnumerable sequence && !(item is string))
            {
                System.Collections.IEnumerator enumerator = sequence.GetEnumerator();
                try
                {
                    while (true)
                    {
                        object current;
                        try
                        {
                            if (!enumerator.MoveNext()) break;
                            current = enumerator.Current;
                        }
                        catch (Exception)
                        {
                            break;
                        }
                        AddModelsFrom(current, models, depth + 1);
                    }
                }
                finally
                {
                    (enumerator as IDisposable)?.Dispose();
                }
            }
        }

        private PatchInvokationResult OnObjectDrawerDrawn(object sender, PatchInvokedEventArgs e)
        {
            if (!Recorder.IsRecording) return PatchInvokationResult.DoNothing(e);
            Recorder.EndFrame();

            if (!IsActive || CurrentDevice is null) return PatchInvokationResult.DoNothing(e);

            long startedAt = Metrics.Enabled ? Stopwatch.GetTimestamp() : 0;
            try
            {
                Renderer.Render(CurrentDevice, Recorder);
                if (Metrics.Enabled)
                {
                    long timestamp = Stopwatch.GetTimestamp();
                    string sample = Metrics.AddFrame(timestamp, FrameProcessingTicks + timestamp - startedAt, Recorder.Draws.Count);
                    if (sample != null) Log.Write(sample);
                }
            }
            catch (Exception ex)
            {
                Fail("影の描画に失敗しました。", ex);
            }
            return PatchInvokationResult.DoNothing(e);
        }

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
            if (Recorder.IsRecording && e.Args.Length >= 2 && e.Args[1] is Matrix view) Recorder.SetStructureView(view);
            return PatchInvokationResult.DoNothing(e);
        }

        private PatchInvokationResult OnModelDrawing(object sender, PatchInvokedEventArgs e)
        {
            if (!Recorder.IsRecording || CurrentDevice is null) return PatchInvokationResult.DoNothing(e);

            long startedAt = Metrics.Enabled ? Stopwatch.GetTimestamp() : 0;
            try
            {
                bool skipZWrite = e.Args.Length >= 2 && e.Args[1] is bool b && b;
                Recorder.OnModelDraw(e.Instance, CurrentDevice, skipZWrite);
            }
            catch (Exception ex)
            {
                Recorder.EndFrame();
                Fail("モデルの記録に失敗しました。", ex);
            }
            if (Metrics.Enabled) FrameProcessingTicks += Stopwatch.GetTimestamp() - startedAt;
            return PatchInvokationResult.DoNothing(e);
        }

        private PatchInvokationResult OnDeviceLost(object sender, PatchInvokedEventArgs e)
        {
            Recorder.EndFrame();
            CurrentDevice = null;
            try { Renderer.ReleaseDeviceResources(); }
            catch (Exception ex) { Fail("デバイスの解放に失敗しました。", ex); }
            return PatchInvokationResult.DoNothing(e);
        }

        private void OnScenarioClosed(EventArgs e)
        {
            Recorder.EndFrame();
            CurrentDevice = null;
            Cache.Clear();
            Metrics.Reset();
            NamesReady = false;
            Renderer.ReleaseDeviceResources();
            Renderer.ResetDiagnostics();
            Capture.Reset();
        }

        private void Fail(string message, Exception ex)
        {
            HasFailed = true;
            Log.Write(message + " このセッションでは影の描画を停止します。", ex);
            try
            {
                Renderer.Dispose();
            }
            catch (Exception)
            {
            }
        }

        public override void Tick(TimeSpan elapsed)
        {
        }

        public override void Dispose()
        {
            Recorder.EndFrame();
            CurrentDevice = null;
            BveHacker.ScenarioClosed -= OnScenarioClosed;
            foreach (HarmonyPatch patch in Patches) patch.Dispose();
            Patches.Clear();
            Cache.Clear();
            Renderer.Dispose();
        }
    }
}
