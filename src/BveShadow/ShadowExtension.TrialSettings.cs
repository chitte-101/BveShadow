using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using BveShadow.Core;

namespace BveShadow
{
    internal sealed partial class ShadowExtension
    {
        private sealed class TrialSnapshot
        {
            public readonly string[] Lines;
            public readonly bool Enabled;
            public readonly bool HighBeam;
            public readonly object SourceIdentity;
            public TrialSnapshot(ShadowSettings settings, bool enabled, bool highBeam)
            {
                SourceIdentity = settings.SourceLines;
                Lines = ShadowSettings.Overlay(settings.SourceLines, new[] { new KeyValuePair<string,string>("HeadlightBeam", highBeam ? "high" : "low") }).ToArray();
                Enabled = enabled; HighBeam = highBeam;
            }
        }
        private volatile TrialSnapshot TrialState;
        private TrialSettingsHost TrialHost;
        private readonly ConcurrentQueue<KeyValuePair<string,string>> TrialRequests = new ConcurrentQueue<KeyValuePair<string,string>>();
        /// <summary>試験用画面を作るかどうかを決めたかどうかです。最初のシナリオで一度だけ決めます。</summary>
        private bool TrialSettingsDecided;

        /// <summary>決める時刻です。最初のシナリオで Tick か描画の始まりが来てから 1 秒後にします。</summary>
        private DateTime TrialDecisionTime;

        /// <summary>
        /// 試験用画面 (通知領域のアイコンと Ctrl+Shift+F10) は、BVE Visual Tool が無いか、Visual Tool の一時停止の画面も
        /// hub に登録した TS HUD の一時停止メニューも無いとき (PauseUiAvailable が偽のとき) だけ作ります。
        /// どちらかがあれば BveShadow の項目はそこに並ぶので、入口を 2 つにしません。
        /// 決めるのは最初のシナリオの Tick か描画の始まり (一時停止中) で、そのあとは決め直しません。
        /// ScenarioCreated ではなくここで決めるのは、通知領域のアイコンとタイマーを BVE の画面のスレッドで作るためです。
        /// 1 秒待つのは、TS HUD が hub を見つけて登録するのが、最初の Tick になる場合があるためです。
        /// </summary>
        private void UpdateTrialSettingsDecision()
        {
            if (TrialSettingsDecided) return;
            try
            {
                if (!BveHacker.IsScenarioCreated) return;
            }
            catch (Exception)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            if (TrialDecisionTime == default(DateTime)) TrialDecisionTime = now.AddSeconds(1);
            if (now < TrialDecisionTime) return;
            TrialSettingsDecided = true;

            if (VisualToolBridge.PauseUiAvailable())
            {
                Log.Write("設定は一時停止の画面 (BVE Visual Tool) で変えられます。");
                return;
            }
            StartTrialSettings();
        }

        private void StartTrialSettings()
        {
            if (Renderer == null) return;
            TrialState = new TrialSnapshot(Settings, IsEnabled, Renderer.HighBeam);
            try {
                TrialHost = new TrialSettingsHost(() => (string[])TrialState.Lines.Clone(), () => TrialState.Enabled,
                    QueueTrialSetting,
                    () => QueueTrialSetting("__reset", ""),
                    SaveLog, () => Log.InMemory);
                Log.Write("BVE Visual Tool の一時停止の画面が使えないので、試験用設定画面を用意しました。Ctrl+Shift+F10 か、通知領域の BveShadow のアイコンから開けます。");
            } catch (Exception ex) { Log.Write("試験用設定画面の準備に失敗しました。影の描画は継続します。", ex); }
        }
        private void QueueTrialSetting(string key, string value)
        {
            TrialRequests.Enqueue(new KeyValuePair<string,string>(key,value));
            // BVEが一時停止中でも、次の描画開始時に変更を処理できるようにします。
            var form = BveHacker.MainFormSource;
            if (form != null && !form.IsDisposed) {
                if (form.InvokeRequired) form.BeginInvoke((Action)(() => form.Invalidate()));
                else form.Invalidate();
            }
        }
        private void PublishTrialSettings()
        {
            // 試験用画面を作っていなければ、渡す値も作りません。
            if (Renderer == null || TrialHost == null) return;
            TrialSnapshot prior = TrialState;
            if (prior != null && ReferenceEquals(prior.SourceIdentity, Settings.SourceLines)
                && prior.Enabled == IsEnabled && prior.HighBeam == Renderer.HighBeam) return;
            TrialState = new TrialSnapshot(Settings, IsEnabled, Renderer.HighBeam);
        }
        // GUIは描画の状態を直接書き換えません。Tickか描画の開始時に既存の変更処理へ渡します。
        private void DrainTrialSettings()
        {
            KeyValuePair<string,string> request;
            while (TrialRequests.TryDequeue(out request)) {
                // 設定ファイルの値に戻す処理は、BVE Visual Tool の「設定ファイルの値に戻す」と同じです。当てるのは続く ApplyRuntimeChanges です。
                if (request.Key == "__reset") ResetToFileSettings();
                else if (request.Key == "Enabled") PendingEnabled = request.Value == "true";
                else {
                    Override(request.Key, request.Value);
                    // 前照灯の向きは、一時停止の画面の前照灯と同じく、車両に従う車両ではそのシナリオの間の固定にします。
                    if (request.Key == "HeadlightBeam") PendingHeadlight = request.Value == "high" ? HeadlightRequest.High : HeadlightRequest.Low;
                }
            }
        }
    }
}
