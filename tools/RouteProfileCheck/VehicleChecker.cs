using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

namespace BveShadow.RouteProfileCheck
{
    /// <summary>
    /// 車両の灯火の指定 (docs/vehicle-syntax.md) を、BVE を起動せずに車両ファイルで確かめます (車両の仕様 12.3)。
    /// BveShadow がシナリオを開いたときと同じ順 (識別 → ファイルを探す → Target → 重ねる → パネルを読む → HidePanel) で解き、
    /// 識別 (パスとモジュール)、当たる指定とプリセット、前照灯の状態の番号、灯の位置と正面から見た並び、パネルの部品の表、隠す部品を書きます。
    /// BVE の部品の一覧は無いので、部品と結べたかは分かりません (CSV のその列は空です)。車両のファイルは読むだけで、何も書きません。
    /// </summary>
    internal sealed class VehicleChecker
    {
        private readonly Options Options;
        private readonly Report Out;

        public VehicleChecker(Options options, Report report)
        {
            Options = options;
            Out = report;
        }

        public int Run()
        {
            ShadowSettings settings = LoadSettings();
            int fatal = 0, warnings = 0;
            foreach (string vehicle in Options.Vehicles) CheckVehicle(vehicle, settings, ref fatal, ref warnings);
            Out.Line();
            Out.Line($"終わり (車両): 車両 {Options.Vehicles.Count} 個、致命的 {fatal} 件、警告 {warnings} 件。");
            return fatal > 0 ? 1 : 0;
        }

        /// <summary>拡張機能のフォルダーの BveShadow.ini を読みます (暗黙の前照灯と既定の値に使います)。無ければ既定の値です。</summary>
        private ShadowSettings LoadSettings()
        {
            if (string.IsNullOrEmpty(Options.Extension)) return ShadowSettings.Default;
            string path = Path.Combine(Options.Extension, "BveShadow.ini");
            if (!File.Exists(path)) return ShadowSettings.Default;
            var warnings = new List<string>();
            ShadowSettings settings = ShadowSettings.Load(path, warnings);
            Out.Line($"設定: {path}");
            foreach (string warning in warnings) Out.Line("  " + warning);
            return settings;
        }

        private void CheckVehicle(string vehiclePath, ShadowSettings settings, ref int fatal, ref int warnings)
        {
            string full = Path.GetFullPath(vehiclePath);
            Out.Line($"==== 車両 {full}");
            VehicleFileInfo info = VehicleFileInfo.Read(full, out string reason);
            if (info is null)
            {
                Out.Line($"  車両ファイルを読めません ({reason})。");
                fatal++;
                return;
            }

            var notes = new List<string>();
            // BVE 6 は 64 ビットなので、Ats64 があればそちらを入口にします (無ければ Ats32 か Ats)。
            VehicleIdentity identity = VehicleIdentity.FromVehicleFile(info, !Options.Vehicle32Bit, null, null, notes);
            Out.Line($"  パネル {identity.PanelPath ?? "(ありません)"}");
            Out.Line($"  ATS {identity.AtsPath ?? "(ありません)"} (モジュール: {identity.DescribeModules()})");

            // --extension を指定したときは、BveShadow.dll と同じく、入れたプリセットも V0 に入れます (同じ名前のファイルがあればそちら)。
            IReadOnlyList<BuiltInPreset> builtIns = string.IsNullOrEmpty(Options.Extension) ? null : BuiltInPresets.Embedded;
            var found = new List<VehicleFileRef>(VehicleCatalog.FindFiles(identity, Options.Extension, "on", notes, builtIns));
            foreach (string profile in Options.VehicleProfiles)
            {
                string profilePath = Path.GetFullPath(profile);
                VehicleLayer layer = LayerOf(profile);
                // Presets のファイルは、BveShadow.dll と同じく同じ名前のプリセットを置き換えます (空なら使わない、同梱と同じ中身なら同梱)。
                if (layer == VehicleLayer.V0Preset) VehicleCatalog.AddPresetFile(found, profilePath, builtIns, notes);
                else found.Add(new VehicleFileRef(profilePath, layer));
            }
            foreach (string note in notes) Out.Line("  " + note);

            var diag = new ProfileDiagnostics();
            var files = new List<VehicleProfileFile>();
            var fileMessages = new Dictionary<VehicleProfileFile, IReadOnlyList<ProfileMessage>>();
            foreach (VehicleFileRef reference in found)
            {
                VehicleProfileFile file = VehicleCatalog.Load(reference, out IReadOnlyList<ProfileMessage> messages);
                if (file is null)
                {
                    diag.AddRange(messages);
                    continue;
                }
                files.Add(file);
                fileMessages[file] = messages;
            }

            var planDiag = new ProfileDiagnostics();
            VehicleLightPlan plan = VehicleLightPlan.Build(files, identity, settings, planDiag);
            Out.Line($"  モジュール (md5 を求めたもの): {identity.DescribeModules()}");
            foreach (VehicleFileMatch match in plan.Files)
            {
                Out.Line($"  [{VehicleProfileCompiler.LayerName(match.File.Layer)}] {match.File.Path}{(match.File.BuiltIn ? " (BveShadow.dll に同梱)" : "")}: {(match.Matched ? "使います" : "使いません")} ({match.Reason})");
                if (match.Matched && fileMessages.TryGetValue(match.File, out IReadOnlyList<ProfileMessage> messages)) diag.AddRange(messages);
            }
            if (!plan.HasAnyProfile) Out.Line("  この車両に当たる指定もプリセットもありません (BveShadow は今までどおり、ini の前照灯 2 灯と BveShadow の切り替えを使います)。");
            foreach (PresetNearMiss miss in VehicleReport.PresetNearMisses(plan, identity)) Out.Line("  " + VehicleReport.DescribeNearMiss(miss));
            diag.AddRange(planDiag.Messages);

            Out.Line("  前照灯の状態: " + VehicleReport.DescribeHeadlightState(plan.HeadlightState, null));
            foreach (string line in VehicleReport.DescribeLamps(plan, null)) Out.Line("  " + line);
            foreach (string line in VehicleReport.FrontView(plan)) Out.Line("  " + line);
            string hint = VehicleReport.HeadlightColorHint(plan, settings);
            if (hint != null) Out.Line("  " + hint);

            Func<string, ImageSize> sizes = new ImageHeader.Cache().SizeOf;
            PanelFile panel = PanelFile.Read(identity.PanelPath, out string panelReason);
            Out.Line("  パネル: " + (panel != null ? VehicleReport.DescribePanel(panel, null) : $"読めません ({panelReason})"));
            HidePanelTable table = HidePanelResolver.Resolve(plan.HidePanels, plan.Lamps, identity.PanelPath, panel, null, null, sizes, diag);
            foreach (string line in VehicleReport.DescribeHidePanels(table, panel, null, sizes)) Out.Line("  " + line);
            foreach (KeyValuePair<HidePanelPlan, string> note in VehicleReport.LineElementNotes(plan)) diag.Info(note.Key.File, note.Key.Line, 0, note.Value);

            foreach (ProfileMessage message in diag.Messages)
            {
                if (message.Severity == ProfileSeverity.Fatal) fatal++;
                else if (message.Severity == ProfileSeverity.Warning) warnings++;
                foreach (string line in message.ToString().Split('\n')) Out.Line("  " + line.TrimEnd('\r'));
            }

            if (!string.IsNullOrEmpty(Options.VehicleOutput)) WriteFiles(identity, plan, panel, table, sizes);
            Out.Line();
        }

        /// <summary>--vehicle-out のフォルダーに、パネルの部品の表 (CSV) と、指定の無い車両の下書きを書きます。</summary>
        private void WriteFiles(VehicleIdentity identity, VehicleLightPlan plan, PanelFile panel, HidePanelTable table, Func<string, ImageSize> sizes)
        {
            string directory = Path.GetFullPath(Options.VehicleOutput);
            Directory.CreateDirectory(directory);
            string stem = VehicleReport.FileStem(identity.VehiclePath);
            if (panel != null)
            {
                string csv = Path.Combine(directory, "panel-" + stem + ".csv");
                File.WriteAllText(csv, VehicleReport.PanelCsv(panel, null, table, sizes), new UTF8Encoding(true));
                Out.Line($"  パネルの部品の表を書きました: {csv}");
            }
            if (!plan.HasAnyProfile)
            {
                string draft = Path.Combine(directory, "draft-" + stem + ".txt");
                File.WriteAllText(draft, VehicleReport.Draft(identity, panel, null, sizes, VehicleReport.PresetNearMisses(plan, identity), DateTime.Now), new UTF8Encoding(true));
                Out.Line($"  指定の下書きを書きました: {draft}");
            }
        }

        /// <summary>
        /// --vehicle-profile で渡したファイルの層です。BveShadow.user.txt は V4、BveShadow.Vehicle*.txt は V1、Presets フォルダーのファイルは V0 (同梱のプリセット)、
        /// ほかは V2 (BveShadow.Vehicles) です。
        /// </summary>
        private static VehicleLayer LayerOf(string path)
        {
            string name = Path.GetFileName(path);
            if (string.Equals(name, ProfileCatalog.UserFileName, StringComparison.OrdinalIgnoreCase)) return VehicleLayer.V4User;
            if (ProfileCatalog.IsVehicleFileName(name)) return VehicleLayer.V1Author;
            string folder = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty);
            if (string.Equals(folder, VehicleCatalog.PresetFolderName, StringComparison.OrdinalIgnoreCase)) return VehicleLayer.V0Preset;
            return VehicleLayer.V2Distribution;
        }
    }
}
