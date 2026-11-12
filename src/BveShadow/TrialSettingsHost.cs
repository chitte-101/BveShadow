using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BveShadow
{
    internal sealed class TrialSettingsHost : IDisposable
    {
        private readonly Timer timer;
        private readonly NotifyIcon icon;
        private readonly Func<string[]> lines;
        private readonly Func<bool> enabled;
        private readonly Action<string, string> change;
        private readonly Action reset;
        private readonly Action saveLog;
        private readonly Func<bool> logInMemory;
        private TrialSettingsForm window;
        private bool keyWasDown, disposed;
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        public TrialSettingsHost(Func<string[]> lines, Func<bool> enabled, Action<string, string> change, Action reset)
            : this(lines, enabled, change, reset, null, null)
        {
        }
        /// <summary>saveLog と logInMemory を渡すと、ログを書かずに持っている間だけ「ログを保存」のボタンを出します。</summary>
        public TrialSettingsHost(Func<string[]> lines, Func<bool> enabled, Action<string, string> change, Action reset, Action saveLog, Func<bool> logInMemory)
        {
            this.lines = lines; this.enabled = enabled; this.change = change; this.reset = reset;
            this.saveLog = saveLog; this.logInMemory = logInMemory;
            var menu = new ContextMenuStrip();
            menu.Items.Add("設定を開く", null, (s,e) => Open());
            icon = new NotifyIcon { Text = "BveShadow 試験用設定（Ctrl+Shift+F10）", Icon = SystemIcons.Application, ContextMenuStrip = menu, Visible = true };
            icon.DoubleClick += (s,e) => Open();
            timer = new Timer { Interval = 120 };
            timer.Tick += (s,e) => PollShortcut();
            timer.Start();
        }
        private void PollShortcut()
        {
            uint foregroundProcess;
            GetWindowThreadProcessId(GetForegroundWindow(), out foregroundProcess);
            bool down = foregroundProcess == (uint)System.Diagnostics.Process.GetCurrentProcess().Id
                && (GetAsyncKeyState(0x11) & 0x8000) != 0 && (GetAsyncKeyState(0x10) & 0x8000) != 0
                && (GetAsyncKeyState(0x12) & 0x8000) == 0 && (GetAsyncKeyState(0x79) & 0x8000) != 0;
            if (down && !keyWasDown) Open();
            keyWasDown = down;
        }
        public void Open()
        {
            if (disposed) return;
            try {
                if (window == null || window.IsDisposed) window = new TrialSettingsForm(lines, enabled, change, reset, saveLog, logInMemory);
                if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                window.Show(); window.Activate();
            } catch (Exception ex) { Log.Write("試験用設定画面を開けませんでした。", ex); }
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            timer.Stop(); timer.Dispose();
            if (window != null && !window.IsDisposed) window.Dispose();
            icon.Visible = false; icon.ContextMenuStrip.Dispose(); icon.Dispose();
        }
    }
}
