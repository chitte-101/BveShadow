using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using BveShadow.Core;

namespace BveShadow
{
    internal sealed class TrialSettingsForm : Form
    {
        private readonly Func<string[]> readLines;
        private readonly Func<bool> readEnabled;
        private readonly Action<string, string> change;
        private readonly Action reset;
        private readonly PropertyGrid grid;
        private readonly CheckBox enabled;
        private readonly Label status;
        private readonly TabControl tabs;
        private TrialSettingsModel model;
        private bool loading;

        public TrialSettingsForm(Func<string[]> readLines, Func<bool> readEnabled, Action<string, string> change, Action reset)
            : this(readLines, readEnabled, change, reset, null, null)
        {
        }

        /// <summary>saveLog と logInMemory を渡すと、ログを書かずに持っている間だけ「ログを保存」のボタンを出します (一時停止の画面の「ログを保存」と同じです)。</summary>
        public TrialSettingsForm(Func<string[]> readLines, Func<bool> readEnabled, Action<string, string> change, Action reset, Action saveLog, Func<bool> logInMemory)
        {
            this.readLines = readLines; this.readEnabled = readEnabled; this.change = change; this.reset = reset;
            Text = "BveShadow 試験用設定";
            Font = new Font("Yu Gothic UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(620, 650);
            MinimumSize = new Size(550, 480);
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            Controls.Add(layout);
            enabled = new CheckBox { Text = "影を有効にする", AutoSize = true, Anchor = AnchorStyles.Left, AccessibleName = "影を有効にする" };
            enabled.CheckedChanged += (s, e) => { if (!loading) { change("Enabled", enabled.Checked ? "true" : "false"); status.Text = "変更を反映します。設定ファイルには保存しません。"; } };
            layout.Controls.Add(enabled, 0, 0);

            tabs = new TabControl { Dock = DockStyle.Fill, AccessibleName = "設定の種類" };
            foreach (string group in TrialSettingsCatalog.Items.Select(x => x.Group).Distinct()) tabs.TabPages.Add(new TabPage(group));
            grid = new PropertyGrid {
                Dock = DockStyle.Fill, ToolbarVisible = false, PropertySort = PropertySort.NoSort,
                HelpVisible = true, CommandsVisibleIfAvailable = false, AccessibleName = "BveShadowの設定値"
            };
            tabs.SelectedIndexChanged += (s, e) => ShowGroup();
            grid.PropertyValueChanged += (s, e) => { grid.Refresh(); status.Text = "変更を反映します。設定ファイルには保存しません。"; };
            layout.Controls.Add(tabs, 0, 1);
            status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Text = "変更は今回の起動中だけ有効です。" };
            layout.Controls.Add(status, 0, 2);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var close = new Button { Text = "閉じる", AutoSize = true, Padding = new Padding(8, 0, 8, 0) };
            close.Click += (s, e) => Close();
            var reload = new Button { Text = "現在値を取得", AutoSize = true, Padding = new Padding(8, 0, 8, 0) };
            reload.Click += (s, e) => ReloadValues();
            var restore = new Button { Text = "起動時の値に戻す", AutoSize = true, Padding = new Padding(8, 0, 8, 0) };
            restore.Click += (s, e) => { reset(); status.Text = "起動時の値へ戻す処理を受け付けました。"; ScheduleReload(); };
            buttons.Controls.Add(close); buttons.Controls.Add(reload); buttons.Controls.Add(restore);
            if (saveLog != null && logInMemory != null && logInMemory())
            {
                var save = new Button { Text = "ログを保存", AutoSize = true, Padding = new Padding(8, 0, 8, 0) };
                save.Click += (s, e) =>
                {
                    saveLog();
                    bool saved = !logInMemory();
                    save.Visible = !saved;
                    status.Text = saved ? "BveShadow.log を保存しました。このあとの記録も書き足します。" : "BveShadow.log を書けませんでした。";
                };
                buttons.Controls.Add(save);
            }
            layout.Controls.Add(buttons, 0, 3);
            CancelButton = close;
            ReloadValues();
            Shown += (s, e) => ReloadValues();
        }

        private void ScheduleReload()
        {
            var timer = new Timer { Interval = 200 };
            timer.Tick += (s, e) => { timer.Stop(); timer.Dispose(); if (!IsDisposed) ReloadValues(); };
            FormClosed += (s, e) => timer.Dispose();
            timer.Start();
        }
        private void ReloadValues()
        {
            loading = true;
            try { model = new TrialSettingsModel(readLines(), change); enabled.Checked = readEnabled(); ShowGroup(); }
            finally { loading = false; }
            status.Text = "変更は今回の起動中だけ有効です。";
        }
        private void ShowGroup()
        {
            if (tabs.SelectedTab == null || model == null) return;
            grid.Parent = tabs.SelectedTab;
            grid.SelectedObject = new GroupModel(model, tabs.SelectedTab.Text);
        }
        private sealed class GroupModel : System.ComponentModel.CustomTypeDescriptor
        {
            private readonly TrialSettingsModel model;
            private readonly string group;
            public GroupModel(TrialSettingsModel model, string group) { this.model = model; this.group = group; }
            public override object GetPropertyOwner(System.ComponentModel.PropertyDescriptor pd) => model;
            public override System.ComponentModel.PropertyDescriptorCollection GetProperties() => GetProperties(null);
            public override System.ComponentModel.PropertyDescriptorCollection GetProperties(Attribute[] attributes)
                => new System.ComponentModel.PropertyDescriptorCollection(model.GetProperties().Cast<System.ComponentModel.PropertyDescriptor>().Where(x => x.Category == group).ToArray());
        }
    }
}
