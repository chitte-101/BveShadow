using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

using BveShadow;
using BveShadow.Core;
using BveShadow.Rendering;

namespace BveShadowBenchmark
{
    /// <summary>
    /// BveShadowBenchmark の窓です。初めは「はかる」のボタンだけを大きく見せ、測っているあいだは描画と残りの時間、
    /// 測り終えたら、おすすめの画質と画質ごとの結果を見せます。くわしい値は「くわしく」の下に置きます。
    /// </summary>
    internal sealed class BenchmarkForm : Form
    {
        // 色 (Apple の HIG に近い、落ち着いた色)。差し色は水色です。
        private static readonly Color Background = Color.White;
        private static readonly Color Ink = Color.FromArgb(0x1D, 0x1D, 0x1F);
        private static readonly Color Secondary = Color.FromArgb(0x6E, 0x6E, 0x73);
        private static readonly Color Separator = Color.FromArgb(0xE5, 0xE5, 0xEA);
        private static readonly Color Fill = Color.FromArgb(0xF2, 0xF2, 0xF7);
        private static readonly Color Accent = Color.FromArgb(0x1A, 0x94, 0xD2);
        private static readonly Color AccentPressed = Color.FromArgb(0x13, 0x7C, 0xB3);
        private static readonly Color AccentTint = Color.FromArgb(0xE4, 0xF3, 0xFB);
        private static readonly Color Warning = Color.FromArgb(0xC9, 0x34, 0x00);

        private readonly StartOptions Start;
        private readonly string Version;
        private readonly int MeasureWidth, MeasureHeight;
        private readonly string FontName;

        private PcSpecs Specs;
        private SpecVerdict Verdict;
        private List<LevelResult> Results;
        private double MeasuredSeconds;
        private Measurement Running;
        private bool CloseAfterRun;
        public int ExitCode { get; private set; }

        private readonly FlowLayoutPanel Root;
        private readonly Panel StartPage, MeasurePage, ResultPage;
        private readonly TableLayoutPanel SpecTable;
        private readonly System.Windows.Forms.Label BveNote, ProgressText, RecommendValue, RecommendNote, TierText, StatusText;
        private readonly Panel Preview;
        private readonly ProgressBar Bar;
        private readonly TableLayoutPanel ResultTable;
        private readonly TextBox SpecBox, DetailsBox;
        private readonly Button CopyButton, MainButton, SaveButton;
        private readonly LinkLabel DetailsLink;

        public BenchmarkForm(StartOptions start)
        {
            Start = start;
            Version = (Attribute.GetCustomAttribute(typeof(App).Assembly, typeof(AssemblyInformationalVersionAttribute)) as AssemblyInformationalVersionAttribute)?.InformationalVersion
                ?? typeof(App).Assembly.GetName().Version.ToString();
            Rectangle screen = Screen.PrimaryScreen.Bounds;
            if (start.Width > 0 && start.Height > 0) { MeasureWidth = start.Width; MeasureHeight = start.Height; }
            else BenchmarkReport.MeasureSize(screen.Width, screen.Height, out MeasureWidth, out MeasureHeight);
            FontName = PickFont();

            Text = "BveShadowBenchmark";
            BackColor = Background;
            ForeColor = Ink;
            Font = new Font(FontName, 10f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            AutoScaleMode = AutoScaleMode.None;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch (Exception) { }

            int width = S(560);
            Root = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(S(28), S(24), S(28), S(20)),
                BackColor = Background,
            };
            Controls.Add(Root);

            Root.Controls.Add(Text1("BveShadow の重さをはかる", 15f, FontStyle.Bold, Ink, width, 0));
            Root.Controls.Add(Text1("BVE を起動せずに、BveShadow と同じ描画で影の重さを画質ごとにはかります。1 分ほどかかります。", 10f, FontStyle.Regular, Secondary, width, S(6)));

            // ---- はかる前: この PC ----
            StartPage = Page(width);
            var startFlow = Flow(width);
            startFlow.Controls.Add(Header("この PC", width, S(20)));
            SpecTable = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, S(6), 0, 0), Width = width };
            SpecTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(96)));
            SpecTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width - S(96)));
            startFlow.Controls.Add(SpecTable);
            StatusText = Text1("調べています…", 10f, FontStyle.Regular, Secondary, width, S(4));
            startFlow.Controls.Add(StatusText);
            BveNote = Text1("BVE が動いています。BVE を閉じてからはかると、正しい値になります。", 10f, FontStyle.Regular, Warning, width, S(12));
            BveNote.Visible = false;
            startFlow.Controls.Add(BveNote);
            StartPage.Controls.Add(startFlow);
            Root.Controls.Add(StartPage);

            // ---- はかっているあいだ ----
            MeasurePage = Page(width);
            var measureFlow = Flow(width);
            Preview = new Panel { Width = width, Height = width * 9 / 16, BackColor = Color.FromArgb(0x1C, 0x1C, 0x1E), Margin = new Padding(0, S(18), 0, 0) };
            measureFlow.Controls.Add(Preview);
            Bar = new ProgressBar { Width = width, Height = S(6), Minimum = 0, Maximum = 1000, Style = ProgressBarStyle.Continuous, Margin = new Padding(0, S(14), 0, 0) };
            measureFlow.Controls.Add(Bar);
            ProgressText = Text1(" ", 10f, FontStyle.Regular, Secondary, width, S(8));
            measureFlow.Controls.Add(ProgressText);
            MeasurePage.Controls.Add(measureFlow);
            MeasurePage.Visible = false;
            Root.Controls.Add(MeasurePage);

            // ---- 結果 ----
            ResultPage = Page(width);
            var resultFlow = Flow(width);
            resultFlow.Controls.Add(Header("おすすめの画質", width, S(20)));
            RecommendValue = Text1(" ", 26f, FontStyle.Bold, Accent, width, S(2));
            resultFlow.Controls.Add(RecommendValue);
            RecommendNote = Text1(" ", 10f, FontStyle.Regular, Secondary, width, S(2));
            resultFlow.Controls.Add(RecommendNote);
            ResultTable = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Margin = new Padding(0, S(16), 0, 0), Width = width, BackColor = Fill, Padding = new Padding(S(14), S(10), S(14), S(10)) };
            ResultTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(64)));
            ResultTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(176)));
            ResultTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(104)));
            ResultTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width - S(28) - S(344)));
            resultFlow.Controls.Add(ResultTable);
            TierText = Text1(" ", 10f, FontStyle.Regular, Ink, width, S(12));
            resultFlow.Controls.Add(TierText);
            ResultPage.Controls.Add(resultFlow);
            ResultPage.Visible = false;
            Root.Controls.Add(ResultPage);

            // ---- PC の様子の 1 行 ----
            Root.Controls.Add(new Panel { Width = width, Height = 1, BackColor = Separator, Margin = new Padding(0, S(22), 0, 0) });
            Root.Controls.Add(Header("不具合を知らせるときは、この 1 行を写してください", width, S(14)));
            var copyRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0, S(6), 0, 0) };
            SpecBox = new TextBox { ReadOnly = true, Width = width - S(96), BorderStyle = BorderStyle.FixedSingle, BackColor = Fill, ForeColor = Ink, Margin = new Padding(0, 0, S(8), 0) };
            CopyButton = SecondaryButton("コピー", S(88));
            CopyButton.Margin = new Padding(0);
            CopyButton.Height = Math.Max(S(36), SpecBox.PreferredHeight + S(8));
            SpecBox.Margin = new Padding(0, (CopyButton.Height - SpecBox.PreferredHeight) / 2, S(8), 0);
            CopyButton.Click += (s, e) => Copy();
            copyRow.Controls.Add(SpecBox);
            copyRow.Controls.Add(CopyButton);
            Root.Controls.Add(copyRow);

            DetailsLink = new LinkLabel
            {
                Text = "くわしく",
                AutoSize = true,
                LinkColor = Accent,
                ActiveLinkColor = AccentPressed,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Margin = new Padding(0, S(14), 0, 0),
            };
            DetailsLink.LinkClicked += (s, e) => ToggleDetails();
            Root.Controls.Add(DetailsLink);
            DetailsBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                Width = width,
                Height = S(220),
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Fill,
                Font = new Font(MonoFont(), 9f),
                Margin = new Padding(0, S(6), 0, 0),
                Visible = false,
            };
            Root.Controls.Add(DetailsBox);

            // ---- ボタン ----
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Width = width, Height = S(48), Margin = new Padding(0, S(18), 0, 0) };
            MainButton = PrimaryButton("はかる", S(180));
            MainButton.Click += (s, e) => OnMain();
            SaveButton = SecondaryButton("結果を保存", S(120));
            SaveButton.Click += (s, e) => Save();
            SaveButton.Visible = false;
            SaveButton.Margin = new Padding(0, S(4), S(12), 0);
            buttons.Controls.Add(MainButton);
            buttons.Controls.Add(SaveButton);
            Root.Controls.Add(buttons);

            AcceptButton = MainButton;
            // PC の様子を調べ終えるまで (ふつう 0.2 秒ほど) は押せません。
            MainButton.Enabled = false;
            UpdateSpecBox();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // 影の面のシェーダーは、BVE と同じく先に裏でコンパイルしておきます (測るときに待たないためです)。
            try { ShadowRenderer.PrepareShaders(); }
            catch (Exception) { }
            CheckBve();
            Task.Run(() => SpecProbe.Detect()).ContinueWith(task =>
            {
                if (IsDisposed) return;
                try { BeginInvoke(new Action(() => OnSpecs(task.Status == TaskStatus.RanToCompletion ? task.Result : new PcSpecs()))); }
                catch (InvalidOperationException) { }
            });
        }

        private void OnSpecs(PcSpecs specs)
        {
            Specs = specs;
            Verdict = SystemRequirements.Evaluate(specs);
            SpecTable.SuspendLayout();
            SpecTable.Controls.Clear();
            GpuAdapterInfo gpu = specs.Gpu ?? new GpuAdapterInfo();
            string gpuText = string.IsNullOrWhiteSpace(gpu.Name) ? "不明" : gpu.Name.Trim();
            if (SystemRequirements.IsIntegrated(gpu)) gpuText += " (内蔵)";
            else if (gpu.DedicatedMB >= 0) gpuText += " (VRAM " + SystemRequirements.FormatMB(gpu.DedicatedMB) + ")";
            AddSpecRow("GPU", gpuText);
            AddSpecRow("CPU", string.IsNullOrWhiteSpace(specs.CpuName) ? "不明" : specs.CpuName.Trim() + (specs.LogicalCores > 0 ? " (" + specs.LogicalCores + " スレッド)" : ""));
            AddSpecRow("メモリ", specs.RamMB >= 0 ? SystemRequirements.FormatRam(specs.RamMB) : "不明");
            AddSpecRow("はかる大きさ", MeasureWidth + "×" + MeasureHeight);
            SpecTable.ResumeLayout();
            if (Verdict.Tier == SpecTier.Unsupported)
            {
                StatusText.Text = "この GPU では BveShadow の影を出せません (" + string.Join("、", Verdict.Missing) + " がありません)。";
                StatusText.ForeColor = Warning;
            }
            else if (BenchmarkReport.HybridNote(Verdict) != null)
            {
                StatusText.Text = BenchmarkReport.HybridNote(Verdict);
                StatusText.ForeColor = Warning;
            }
            else StatusText.Text = " ";
            StatusText.Visible = StatusText.Text.Trim().Length > 0;
            UpdateSpecBox();
            MainButton.Enabled = true;
            if (Start.Auto && Results is null && Running is null) BeginInvoke(new Action(OnMain));
        }

        private void AddSpecRow(string name, string value)
        {
            int row = SpecTable.RowCount++;
            SpecTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            SpecTable.Controls.Add(new System.Windows.Forms.Label { Text = name, AutoSize = true, ForeColor = Secondary, Margin = new Padding(0, S(3), 0, S(3)) }, 0, row);
            SpecTable.Controls.Add(new System.Windows.Forms.Label { Text = value, AutoSize = true, ForeColor = Ink, MaximumSize = new Size(SpecTable.Width - S(100), 0), Margin = new Padding(0, S(3), 0, S(3)) }, 1, row);
        }

        private bool CheckBve()
        {
            bool running = false;
            try
            {
                foreach (string name in new[] { "BveTs", "BveTs6" })
                {
                    Process[] found = Process.GetProcessesByName(name);
                    if (found.Length > 0) running = true;
                    foreach (Process p in found) p.Dispose();
                }
            }
            catch (Exception) { }
            BveNote.Visible = running && StartPage.Visible;
            return running;
        }

        // ---- はかる ----

        private void OnMain()
        {
            if (Running != null)
            {
                Running.CancelRequested = true;
                MainButton.Enabled = false;
                return;
            }
            if (Specs is null) return;
            CheckBve();
            Measure();
        }

        private void Measure()
        {
            StartPage.Visible = false;
            ResultPage.Visible = false;
            MeasurePage.Visible = true;
            SaveButton.Visible = false;
            BveNote.Visible = false;
            MainButton.Text = "やめる";
            SetPrimary(MainButton, false);
            Bar.Value = 0;
            ProgressText.Text = "準備しています";
            Application.DoEvents();

            Process process = Process.GetCurrentProcess();
            ProcessPriorityClass priority = process.PriorityClass;
            // ShadowBench と同じく、ほかの処理に CPU を取られて時間が揺れるのを減らします (測り終えたら戻します)。
            try { process.PriorityClass = ProcessPriorityClass.High; }
            catch (Exception) { }
            Stopwatch watch = Stopwatch.StartNew();
            List<LevelResult> results = null;
            string error = null;
            bool cancelled = false;
            try
            {
                if (!IsHandleCreated) CreateHandle();
                Log.Initialize(AppDomain.CurrentDomain.BaseDirectory, false);
                using (var measurement = new Measurement(this, Preview, MeasureWidth, MeasureHeight))
                {
                    Running = measurement;
                    measurement.Progress += OnProgress;
                    measurement.Open();
                    results = measurement.Run();
                    cancelled = measurement.CancelRequested;
                }
            }
            catch (Exception ex)
            {
                error = App.Describe(ex);
                DetailsBox.Text = ex.ToString();
            }
            finally
            {
                Running = null;
                try { process.PriorityClass = priority; }
                catch (Exception) { }
                process.Dispose();
            }
            MeasuredSeconds = watch.Elapsed.TotalSeconds;
            MainButton.Enabled = true;
            SetPrimary(MainButton, true);
            MeasurePage.Visible = false;

            if (CloseAfterRun) { Close(); return; }
            if (error != null || cancelled || results is null || results.Count < BenchmarkReport.Qualities.Length || !Complete(results))
            {
                StartPage.Visible = true;
                MainButton.Text = "はかる";
                StatusText.Visible = true;
                StatusText.ForeColor = error != null ? Warning : Secondary;
                StatusText.Text = error != null ? BenchmarkReport.FailureText(error) : "途中でやめました。";
                ExitCode = error != null ? 1 : 3;
                if (Start.Report != null)
                {
                    try { File.WriteAllText(Start.Report, StatusText.Text + Environment.NewLine + DetailsBox.Text, new UTF8Encoding(true)); }
                    catch (Exception) { }
                }
                if (Start.Auto) Close();
                return;
            }
            Results = results;
            ShowResults();
            try
            {
                if (Start.Report != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Start.Report));
                    WriteReport(Start.Report);
                }
                if (Start.Screenshot != null) TakeScreenshot(Start.Screenshot);
            }
            catch (Exception)
            {
                ExitCode = 4;
            }
            if (Start.Report != null || Start.Screenshot != null) Close();
        }

        private static bool Complete(List<LevelResult> results)
        {
            foreach (LevelResult result in results)
                if (result.Day is null || result.Night is null) return false;
            return true;
        }

        private void OnProgress(MeasureProgress progress)
        {
            Bar.Value = Math.Max(Bar.Minimum, Math.Min(Bar.Maximum, (int)Math.Round(progress.Fraction * Bar.Maximum)));
            string what = progress.Preparing || progress.Quality is null
                ? "準備しています"
                : "画質「" + SystemRequirements.QualityLabel(progress.Quality) + "」の" + (progress.Night ? "夜" : "昼") + "をはかっています";
            string left = BenchmarkReport.SecondsLeftText(progress.SecondsLeft);
            string text = left.Length > 0 ? what + "　" + left : what;
            if (ProgressText.Text != text) ProgressText.Text = text;
        }

        private void ShowResults()
        {
            StartPage.Visible = false;
            ResultPage.Visible = true;
            MainButton.Text = "もう一度はかる";
            SaveButton.Visible = true;
            string recommended = BenchmarkReport.Recommend(Results);
            RecommendValue.Text = BenchmarkReport.RecommendLabel(Results);
            string note = BenchmarkReport.RecommendNote(Results);
            string hybrid = BenchmarkReport.HybridNote(Verdict);
            RecommendNote.Text = hybrid != null ? note + Environment.NewLine + hybrid : note;

            ResultTable.SuspendLayout();
            ResultTable.Controls.Clear();
            ResultTable.RowStyles.Clear();
            ResultTable.RowCount = 0;
            AddResultRow("画質", "1 フレームに増える時間", "fps の目安", "60 fps のとき", true, false, Secondary);
            foreach (string quality in BenchmarkReport.Qualities)
            {
                LevelResult result = BenchmarkReport.Find(Results, quality);
                if (result is null) continue;
                FrameRoom room = result.Room;
                AddResultRow(SystemRequirements.QualityLabel(quality), "約 " + BenchmarkReport.Ms(result.CostMs), BenchmarkReport.FpsText(result.CostMs),
                    BenchmarkReport.RoomShortText(room),
                    false, quality == recommended, room == FrameRoom.Short ? Warning : room == FrameRoom.Unknown ? Secondary : Ink);
            }
            ResultTable.ResumeLayout();

            SpecTier tier = BenchmarkReport.MeasuredTier(Results);
            TierText.Text = "BveShadow の目安: " + BenchmarkReport.MeasuredTierText(tier);
            ExitCode = 0;
            UpdateSpecBox();
            DetailsBox.Text = BenchmarkReport.Details(Specs, Verdict, Results, MeasureWidth, MeasureHeight, Version, MeasuredSeconds);
        }

        private void AddResultRow(string quality, string ms, string fps, string room, bool header, bool recommended, Color roomColor)
        {
            int row = ResultTable.RowCount++;
            ResultTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            FontStyle style = recommended ? FontStyle.Bold : FontStyle.Regular;
            float size = header ? 9f : 10.5f;
            Color color = header ? Secondary : Ink;
            var margin = new Padding(0, S(header ? 2 : 5), 0, S(header ? 4 : 5));
            ResultTable.Controls.Add(new System.Windows.Forms.Label { Text = quality, AutoSize = true, Font = new Font(FontName, size, style), ForeColor = recommended ? Accent : color, Margin = margin }, 0, row);
            ResultTable.Controls.Add(new System.Windows.Forms.Label { Text = ms, AutoSize = true, Font = new Font(FontName, size, style), ForeColor = color, Margin = margin }, 1, row);
            ResultTable.Controls.Add(new System.Windows.Forms.Label { Text = fps, AutoSize = true, Font = new Font(FontName, size, style), ForeColor = color, Margin = margin }, 2, row);
            ResultTable.Controls.Add(new System.Windows.Forms.Label { Text = room, AutoSize = true, Font = new Font(FontName, size, style), ForeColor = header ? Secondary : roomColor, Margin = margin }, 3, row);
        }

        // ---- 1 行、くわしく、保存 ----

        private void UpdateSpecBox()
        {
            SpecBox.Text = Specs is null ? "調べています…" : BenchmarkReport.CopyLine(Specs, Results, MeasureWidth, MeasureHeight, Version);
            if (Results is null && Specs != null) DetailsBox.Text = BenchmarkReport.Details(Specs, Verdict, null, MeasureWidth, MeasureHeight, Version, 0);
        }

        private void Copy()
        {
            if (Specs is null) return;
            try
            {
                Clipboard.SetText(SpecBox.Text);
                CopyButton.Text = "コピーしました";
                var timer = new Timer { Interval = 1500 };
                timer.Tick += (s, e) => { timer.Stop(); timer.Dispose(); if (!CopyButton.IsDisposed) CopyButton.Text = "コピー"; };
                timer.Start();
            }
            catch (Exception)
            {
                SpecBox.Focus();
                SpecBox.SelectAll();
            }
        }

        private void ToggleDetails()
        {
            DetailsBox.Visible = !DetailsBox.Visible;
            DetailsLink.Text = DetailsBox.Visible ? "くわしくを閉じる" : "くわしく";
        }

        private void Save()
        {
            if (Results is null) return;
            using (var dialog = new SaveFileDialog
            {
                Title = "結果を保存",
                Filter = "テキスト (*.txt)|*.txt",
                FileName = "BveShadowBenchmark-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".txt",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                OverwritePrompt = true,
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    WriteReport(dialog.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "保存できませんでした。" + ex.Message, "BveShadowBenchmark", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private void WriteReport(string path)
        {
            string text = SpecBox.Text + Environment.NewLine + Environment.NewLine + DetailsBox.Text;
            File.WriteAllText(path, text, new UTF8Encoding(true));
        }

        /// <summary>窓の中身を PNG にします (README の画像を作る開発用の引数 --screenshot)。</summary>
        private void TakeScreenshot(string path)
        {
            PerformLayout();
            Application.DoEvents();
            using (var bitmap = new Bitmap(Root.Width, Root.Height))
            {
                Root.DrawToBitmap(bitmap, new Rectangle(0, 0, Root.Width, Root.Height));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (Running != null)
            {
                // 描画の途中で閉じると装置を正しく捨てられないので、測るのを止めてから閉じます。
                Running.CancelRequested = true;
                CloseAfterRun = true;
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        // ---- 見た目の部品 ----

        private int S(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        private static string PickFont()
        {
            foreach (string name in new[] { "Yu Gothic UI", "Meiryo UI", "MS UI Gothic" })
            {
                using (var font = new Font(name, 10f))
                    if (string.Equals(font.Name, name, StringComparison.OrdinalIgnoreCase)) return name;
            }
            return SystemFonts.MessageBoxFont.Name;
        }

        private static string MonoFont()
        {
            foreach (string name in new[] { "BIZ UDGothic", "MS Gothic" })
            {
                using (var font = new Font(name, 9f))
                    if (string.Equals(font.Name, name, StringComparison.OrdinalIgnoreCase)) return name;
            }
            return FontFamily.GenericMonospace.Name;
        }

        private System.Windows.Forms.Label Text1(string text, float size, FontStyle style, Color color, int width, int top)
            => new System.Windows.Forms.Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(width, 0),
                Font = new Font(FontName, size, style),
                ForeColor = color,
                Margin = new Padding(0, top, 0, 0),
            };

        private System.Windows.Forms.Label Header(string text, int width, int top) => Text1(text, 9f, FontStyle.Bold, Secondary, width, top);

        private Panel Page(int width) => new Panel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Width = width, Margin = new Padding(0), Padding = new Padding(0) };

        private FlowLayoutPanel Flow(int width)
            => new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0), MinimumSize = new Size(width, 0) };

        private Button PrimaryButton(string text, int width)
        {
            var button = new Button
            {
                Text = text,
                Width = width,
                Height = S(44),
                FlatStyle = FlatStyle.Flat,
                Font = new Font(FontName, 12f, FontStyle.Bold),
                Margin = new Padding(0),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
            };
            button.FlatAppearance.BorderSize = 0;
            SetPrimary(button, true);
            return button;
        }

        /// <summary>true なら水色の塗り (はかる)、false なら淡い塗り (やめる) にします。</summary>
        private static void SetPrimary(Button button, bool filled)
        {
            button.BackColor = filled ? Accent : AccentTint;
            button.ForeColor = filled ? Color.White : AccentPressed;
            button.FlatAppearance.MouseOverBackColor = filled ? AccentPressed : Color.FromArgb(0xD3, 0xEC, 0xF8);
            button.FlatAppearance.MouseDownBackColor = filled ? AccentPressed : Color.FromArgb(0xC2, 0xE4, 0xF5);
        }

        private Button SecondaryButton(string text, int width)
        {
            var button = new Button
            {
                Text = text,
                Width = width,
                Height = S(36),
                FlatStyle = FlatStyle.Flat,
                BackColor = AccentTint,
                ForeColor = AccentPressed,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xD3, 0xEC, 0xF8);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(0xC2, 0xE4, 0xF5);
            return button;
        }
    }
}
