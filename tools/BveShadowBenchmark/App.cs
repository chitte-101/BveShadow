using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace BveShadowBenchmark
{
    /// <summary>
    /// 入口です。SlimDX や BveShadow の型に触る前に、DLL の探し先 (AssemblyResolve) と DPI を決め、2 つ目の起動を止めます。
    ///
    /// SlimDX と BveEX の DLL は配布しません。SlimDX は BVE と一緒に入る SlimDX Runtime (GAC) から読みます。
    /// 測る処理は BveEX の型 (BveTypes など) に触らないので、ふつうは BveEX の DLL を読みません。もし要ったときと、SlimDX が GAC に無いときは、
    /// この exe のフォルダーと BveEX のフォルダー (C:\Users\Public\Documents\BveEx\2.0) から読みます。どこにも書き込みません。
    ///
    /// 開発用の引数 (配布の説明には書きません): --auto (開いてすぐ測る)、--size 幅x高さ、--screenshot ファイル (測り終えたら窓を PNG にして閉じる)、
    /// --report ファイル (測り終えたらくわしい結果を書いて閉じる)。
    /// </summary>
    internal static class App
    {
        public const string DefaultBveExFolder = @"C:\Users\Public\Documents\BveEx\2.0";

        private static readonly string[] SearchedNames = { "SlimDX", "BveTypes", "BveEx.PluginHost", "FastMember", "FastCaching", "TypeWrapping", "0Harmony", "ObjectiveHarmonyPatch" };

        /// <summary>DLL を探すフォルダーです (順に探します)。</summary>
        public static readonly List<string> SearchFolders = new List<string>();

        [STAThread]
        private static int Main(string[] args)
        {
            SearchFolders.Add(AppDomain.CurrentDomain.BaseDirectory);
            SearchFolders.Add(DefaultBveExFolder);
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            // ShadowBench の Driver は、描画の中で割り当てたメモリを数えます (ShadowBench と同じ設定にします)。
            AppDomain.MonitoringIsEnabled = true;
            try { SetProcessDPIAware(); }
            catch (Exception) { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var mutex = new Mutex(true, @"Local\BveShadowBenchmark", out bool first))
            {
                if (!first)
                {
                    ShowOtherInstance();
                    return 0;
                }
                return Start(args);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Start(string[] args)
        {
            var options = StartOptions.Parse(args);
            if (!CanLoadSlimDX(out string missing))
            {
                MessageBox.Show(missing, "BveShadowBenchmark", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 2;
            }
            return RunForm(options);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunForm(StartOptions options)
        {
            using (var form = new BenchmarkForm(options))
            {
                Application.Run(form);
                return form.ExitCode;
            }
        }

        /// <summary>SlimDX を読めるかを確かめます。読めなければ、利用者に見せる文を返します。</summary>
        private static bool CanLoadSlimDX(out string message)
        {
            message = null;
            try
            {
                Assembly.Load("SlimDX, Version=4.0.13.43, Culture=neutral, PublicKeyToken=b1b0c32fd1ffe4f9");
                return true;
            }
            catch (Exception)
            {
                message = "SlimDX が見つからないので、測れません。" + Environment.NewLine
                    + "BVE Trainsim 6 を入れた PC で使ってください (BVE と一緒に SlimDX Runtime が入ります)。";
                return false;
            }
        }

        private static Assembly Resolve(object sender, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name;
            if (Array.IndexOf(SearchedNames, name) < 0) return null;
            foreach (string folder in SearchFolders.ToArray())
            {
                try
                {
                    string path = Path.Combine(folder, name + ".dll");
                    if (File.Exists(path)) return Assembly.LoadFrom(path);
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        /// <summary>測れなかったわけを、利用者に見せる短い文にします。</summary>
        public static string Describe(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                string name = (e as FileNotFoundException)?.FileName ?? (e as FileLoadException)?.FileName ?? (e as TypeLoadException)?.TypeName ?? string.Empty;
                if (name.IndexOf("SlimDX", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "SlimDX が見つかりません。BVE Trainsim 6 を入れた PC で使ってください。";
                foreach (string bveEx in SearchedNames)
                    if (name.IndexOf(bveEx, StringComparison.OrdinalIgnoreCase) >= 0)
                        return "BveEX が見つかりません。BveEX 2.0 を入れてから使ってください (" + DefaultBveExFolder + " を探します)。";
                if (e.GetType().Name == "Direct3D9Exception")
                    return "Direct3D 9 で描けませんでした (" + e.Message.Trim() + ")。";
            }
            return ex.Message;
        }

        /// <summary>すでに開いている BveShadowBenchmark の窓を前に出します。</summary>
        private static void ShowOtherInstance()
        {
            try
            {
                int self = Process.GetCurrentProcess().Id;
                foreach (Process process in Process.GetProcessesByName("BveShadowBenchmark"))
                {
                    if (process.Id == self) continue;
                    IntPtr window = process.MainWindowHandle;
                    if (window == IntPtr.Zero) continue;
                    if (IsIconic(window)) ShowWindow(window, 9);
                    SetForegroundWindow(window);
                    return;
                }
            }
            catch (Exception)
            {
            }
            MessageBox.Show("BveShadowBenchmark はもう開いています。", "BveShadowBenchmark", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);
    }

    /// <summary>開発用の引数です。</summary>
    internal sealed class StartOptions
    {
        public bool Auto;
        public int Width, Height;
        public string Screenshot;
        public string Report;

        public static StartOptions Parse(string[] args)
        {
            var o = new StartOptions();
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--auto": o.Auto = true; break;
                    case "--size":
                        if (i + 1 < args.Length)
                        {
                            string[] size = args[++i].Split('x');
                            if (size.Length == 2 && int.TryParse(size[0], out int w) && int.TryParse(size[1], out int h)) { o.Width = w; o.Height = h; }
                        }
                        break;
                    case "--screenshot": if (i + 1 < args.Length) { o.Screenshot = Path.GetFullPath(args[++i]); o.Auto = true; } break;
                    case "--report": if (i + 1 < args.Length) { o.Report = Path.GetFullPath(args[++i]); o.Auto = true; } break;
                }
            }
            return o;
        }
    }
}
