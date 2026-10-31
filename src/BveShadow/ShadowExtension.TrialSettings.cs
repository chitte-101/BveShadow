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
        private void StartTrialSettings()
        {
            PublishTrialSettings();
            try {
                TrialHost = new TrialSettingsHost(() => (string[])TrialState.Lines.Clone(), () => TrialState.Enabled,
                    QueueTrialSetting,
                    () => QueueTrialSetting("__reset", ""));
                Log.Write("試験用設定画面はCtrl+Shift+F10、または通知領域のBveShadowアイコンから開けます。");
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
            if (Renderer == null) return;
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
                if (request.Key == "__reset") {
                    PendingOverrides.Clear(); RuntimeOverrides.Clear();
                    PendingEnabled = FileSettings.Enabled;
                    PendingHighBeam = FileSettings.HeadlightBeam != "low";
                    Settings.CopyFrom(FileSettings);
                    Renderer.InvalidateCascadeCache();
                    UpdateProfileActivation();
                } else if (request.Key == "Enabled") PendingEnabled = request.Value == "true";
                else {
                    Override(request.Key, request.Value);
                    if (request.Key == "HeadlightBeam") PendingHighBeam = request.Value == "high";
                }
            }
        }
    }
}
