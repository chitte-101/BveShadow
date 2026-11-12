using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// BveShadow.dll だけを入れたとき、頼まれるまでファイルを 1 つも書かないことの試験です (dropin-and-merge A4)。
    /// ログ (Log) は静的なので、この試験のクラスだけが使います (試験のクラスは同時に走りません)。
    /// </summary>
    public class DropInWritesNothingTests : IDisposable
    {
        private readonly string Root = Path.Combine(Path.GetTempPath(), "BveShadowDropIn-" + Guid.NewGuid().ToString("N"));

        public DropInWritesNothingTests()
        {
            VehicleCatalog.ClearCache();
            ProfileCatalog.ClearCache();
        }

        public void Dispose()
        {
            VehicleCatalog.ClearCache();
            ProfileCatalog.ClearCache();
            try
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
        }

        private static string[] Entries(string folder)
            => Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();

        [Fact]
        public void EmptyExtensionFolderStaysEmptyUntilTheLogIsSaved()
        {
            // BveShadow.dll だけを置いた拡張機能のフォルダーです (BveShadow.dll そのものは無くてかまいません)。
            string ext = Path.Combine(Root, "Extensions");
            Directory.CreateDirectory(ext);

            // ShadowExtension の作り始めと同じ順です: ini の有無 → ログ → 設定 → 決まり。
            string iniPath = Path.Combine(ext, "BveShadow.ini");
            bool hasIni = File.Exists(iniPath);
            Assert.False(hasIni);
            Log.Initialize(ext, hasIni);
            Assert.True(Log.InMemory);
            Log.Write(RuntimeItemCatalog.MissingIniLine);

            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Load(iniPath, warnings);
            foreach (string warning in warnings) Log.Write("設定: " + warning);
            var ruleWarnings = new List<string>();
            ShadowRules.Load(Path.Combine(ext, "BveShadow.rules.txt"), ruleWarnings);
            foreach (string warning in ruleWarnings) Log.Write("BveShadow.rules.txt: " + warning);

            // シナリオの始まり: 路線の指定を探し、C-ATS の車両で車両の灯火の指定 (同梱のプリセット) を読みます。
            string scenario = Path.Combine(Root, "Scenarios", "pack");
            var routeNotes = new List<string>();
            List<ProfileFileRef> routeFiles = ProfileCatalog.FindFiles(Path.Combine(scenario, "Map.txt"), ext, settings.RouteProfile, routeNotes);
            Assert.Empty(routeFiles);
            foreach (string note in routeNotes) Log.Write("路線の指定: " + note);

            var identity = new VehicleIdentity(Path.Combine(scenario, "Vehicle", "a.txt"), null, Path.Combine(scenario, "ats", "entry.dll"),
                new[] { new AtsModuleInfo(Path.Combine(scenario, "C-ATS", "C_ATS.dll"), "e1d0a625973fee562cf635229aa3a1f6") }, "C-ATS", Path.Combine(scenario, "test.txt"));
            var notes = new List<string>();
            List<VehicleFileRef> found = VehicleCatalog.FindFiles(identity, ext, settings.VehicleProfile, notes, BuiltInPresets.Embedded);
            var diag = new ProfileDiagnostics();
            List<VehicleProfileFile> files = VehicleCatalog.LoadAll(found, diag);
            VehicleLightPlan plan = VehicleLightPlan.Build(files.ToArray(), identity, settings, diag);
            Assert.True(plan.HasPreset);
            foreach (VehicleProfileFile file in files) Log.Write("車両の指定: ファイル " + file.FileName + " (BveShadow.dll に同梱)");
            for (int i = 0; i < 50; i++) Log.Write("状況 " + i);

            // ここまで、フォルダーには何もできません。
            Assert.Empty(Entries(ext));
            Assert.False(Directory.Exists(Path.Combine(ext, "BveShadow.Vehicles")));

            // 「ログを保存」で、BveShadow.log だけができます。それまでの行がすべて入り、このあとの行も書き足します。
            Assert.True(Log.SaveToFile());
            Assert.False(Log.InMemory);
            Assert.Equal(new[] { LogFiles.FileName }, Entries(ext));
            Log.Write("保存のあと");
            string[] lines = File.ReadAllLines(Path.Combine(ext, LogFiles.FileName), Encoding.UTF8);
            Assert.EndsWith("ログの記録を開始しました。", lines[0]);
            Assert.EndsWith(RuntimeItemCatalog.MissingIniLine, lines[1]);
            Assert.Contains(lines, l => l.EndsWith("車両の指定: ファイル C-ATS.txt (BveShadow.dll に同梱)", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.EndsWith("状況 49", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.Contains("ログを BveShadow.log に保存しました。"));
            Assert.EndsWith("保存のあと", lines[lines.Length - 1]);

            // もう一度押しても、何も変わりません (ファイルに書いている間は、行が隠れています)。
            Assert.True(Log.SaveToFile());
            Assert.Equal(new[] { LogFiles.FileName }, Entries(ext));
        }

        [Fact]
        public void SavingAgainInALaterSessionMovesTheOldLog()
        {
            string ext = Path.Combine(Root, "Extensions2");
            Directory.CreateDirectory(ext);
            Log.Initialize(ext, false);
            Log.Write("1 回目");
            Assert.True(Log.SaveToFile());

            // 次の起動 (ini はまだ無い) では、また書かずに持ち、保存したときに前のログを BveShadow.previous.log に移します。
            Log.Initialize(ext, false);
            Log.Write("2 回目");
            Assert.Equal(new[] { LogFiles.FileName }, Entries(ext));
            Assert.True(Log.SaveToFile());
            Assert.Equal(new[] { LogFiles.FileName, LogFiles.PreviousFileName }, Entries(ext));
            Assert.Contains(File.ReadAllLines(Path.Combine(ext, LogFiles.PreviousFileName), Encoding.UTF8), l => l.EndsWith("1 回目", StringComparison.Ordinal));
            Assert.Contains(File.ReadAllLines(Path.Combine(ext, LogFiles.FileName), Encoding.UTF8), l => l.EndsWith("2 回目", StringComparison.Ordinal));
        }

        [Fact]
        public void FileModeWritesTheLogAtOnceAsBefore()
        {
            // ini があるとき (全部入れたとき)、ベンチと RenderCheck (Log.Initialize(string)) は、今までどおり始めから BveShadow.log に書きます。
            string ext = Path.Combine(Root, "Full");
            Directory.CreateDirectory(ext);
            Log.Initialize(ext);
            Assert.False(Log.InMemory);
            Log.Write("すぐ書く");
            string[] lines = File.ReadAllLines(Path.Combine(ext, LogFiles.FileName), Encoding.UTF8);
            Assert.Equal(2, lines.Length);
            Assert.EndsWith("すぐ書く", lines[1]);
        }

        [Fact]
        public void EveryOptInWriteIsOffByDefault()
        {
            // ログのほかにファイルを書くのは、どれも ini で頼んだときだけです (dropin-and-merge A4 の表)。ini が無いときの値 (Default) では、どれも切れています。
            ShadowSettings d = ShadowSettings.Default;
            Assert.False(d.AutoCapture);
            Assert.Equal(0, d.SequenceFrames);
            Assert.Equal(0f, d.AutoRunSpeed);
            Assert.Equal(0, d.TraceFrames);
            Assert.False(d.RouteDebug);
            Assert.False(d.VehicleDebug);
            Assert.Equal(d.AutoCapture, ShadowSettings.Load(Path.Combine(Root, "missing", "BveShadow.ini"), null).AutoCapture);
        }

        /// <summary>ファイルやフォルダーを作る・書く・消す呼び出しです。読むだけの FileStream (FileAccess.Read) は除きます。</summary>
        private static readonly Regex WriteCall = new Regex(
            @"File\.(WriteAll\w*|AppendAll\w*|Copy|Delete|Move|Replace|Create\w*|OpenWrite|SetAttributes)\s*\(|Directory\.(CreateDirectory|Delete|Move)\s*\(|new\s+(System\.IO\.)?(StreamWriter|FileStream)\s*\(|\.Save\s*\(",
            RegexOptions.Compiled);

        [Fact]
        public void NoOtherWriteSiteExists()
        {
            // 書く所は、ログ (LogBuffer.cs の LogFiles) と、頼まれたときだけの調査データ (A4 の表) だけです。増えたときは、既定で動かないことを確かめて、ここと表に足します。
            string source = Path.Combine(AppContext.BaseDirectory, "Source");
            var sites = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories))
            {
                string relative = path.Substring(source.Length + 1).Replace('\\', '/');
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string code = line.Trim();
                    if (code.StartsWith("//", StringComparison.Ordinal)) continue;
                    if (code.Contains("FileAccess.Read)") || code.Contains("FileAccess.Read,")) continue;
                    if (WriteCall.IsMatch(code)) sites.Add(relative);
                }
            }
            Assert.Equal(new[]
            {
                "Core/LogBuffer.cs",                       // BveShadow.log (ini があるとき、または「ログを保存」のあと)
                "Rendering/DiagnosticsCapture.cs",         // capture.request か AutoCapture
                "Rendering/ShadowRenderer.cs",             // SequenceFrames・TraceFrames・調査データ
                "ShadowExtension.Diagnostics.cs",          // RouteDebug
                "ShadowExtension.VehicleDiagnostics.cs",   // VehicleDebug
            }, sites.ToArray());
            Assert.Contains("Log.cs", Directory.GetFiles(source).Select(Path.GetFileName));
        }
    }
}
