using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// BveShadow.dll に入れた車両の灯火のプリセット (dropin-and-merge A3) の試験です。
    /// 試験のアセンブリにも本体と同じ samples\BveShadow.Vehicles\Presets\*.txt を埋め込んでいます。
    /// </summary>
    public class BuiltInPresetsTests : VehicleTestBase, IDisposable
    {
        private readonly string Root;
        private readonly string Extension;
        private readonly string VehicleFolder;

        public BuiltInPresetsTests()
        {
            Root = Path.Combine(Path.GetTempPath(), "BveShadowBuiltInPresets-" + Guid.NewGuid().ToString("N"));
            Extension = Path.Combine(Root, "Extensions");
            VehicleFolder = Path.Combine(Root, "Scenarios", "pack", "Vehicle");
            VehicleCatalog.ClearCache();
        }

        public void Dispose()
        {
            VehicleCatalog.ClearCache();
            try
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
        }

        private VehicleIdentity Vehicle => new VehicleIdentity(Path.Combine(VehicleFolder, "1081.txt"), null, null, null, null, null);

        private string PresetFolder => Path.Combine(Extension, VehicleCatalog.DistributionFolderName, VehicleCatalog.PresetFolderName);

        private void WritePreset(string name, byte[] bytes)
        {
            Directory.CreateDirectory(PresetFolder);
            File.WriteAllBytes(Path.Combine(PresetFolder, name), bytes);
        }

        private static string SamplePresetFolder => Path.Combine(AppContext.BaseDirectory, "BveShadow.Vehicles", "Presets");

        private static List<VehicleFileRef> V0(IEnumerable<VehicleFileRef> found) => found.Where(f => f.Layer == VehicleLayer.V0Preset).ToList();

        // 1
        [Fact]
        public void EmbeddedPresetsEqualTheSampleFiles()
        {
            IReadOnlyList<BuiltInPreset> embedded = BuiltInPresets.Embedded;
            string[] files = Directory.GetFiles(SamplePresetFolder, "*.txt").Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
            Assert.Equal(new[] { "C-ATS.txt", "keisei.txt" }, files);
            Assert.Equal(files, embedded.Select(p => p.FileName).ToArray());
            foreach (BuiltInPreset preset in embedded)
            {
                byte[] bytes = File.ReadAllBytes(Path.Combine(SamplePresetFolder, preset.FileName));
                Assert.Equal(bytes, preset.Bytes);
                Assert.Equal(BuiltInPresets.HashOf(bytes), preset.Sha256);
                Assert.Equal(64, preset.Sha256.Length);
            }
            Assert.Same(embedded, BuiltInPresets.Embedded);
        }

        // 2
        [Fact]
        public void MissingExtensionFolderGivesEveryBuiltIn()
        {
            var notes = new List<string>();
            List<VehicleFileRef> found = VehicleCatalog.FindFiles(Vehicle, Extension, "on", notes, BuiltInPresets.Embedded);

            Assert.Equal(new[] { "C-ATS.txt", "keisei.txt" }, found.Select(f => Path.GetFileName(f.Path)));
            Assert.All(found, f => Assert.Equal(VehicleLayer.V0Preset, f.Layer));
            Assert.All(found, f => Assert.NotNull(f.BuiltIn));
            Assert.Equal(Path.Combine(PresetFolder, "C-ATS.txt"), found[0].Path);
            Assert.DoesNotContain(found, f => f.Path.IndexOfAny(new[] { '<', '>' }) >= 0);
            Assert.Empty(notes);

            // 拡張のフォルダーが分からないときも、BveShadow.Vehicles\Presets\<名前> のパスで入れます。
            List<VehicleFileRef> noExtension = VehicleCatalog.FindFiles(Vehicle, null, "on", null, BuiltInPresets.Embedded);
            Assert.Equal(Path.Combine("BveShadow.Vehicles", "Presets", "keisei.txt"), noExtension[1].Path);
        }

        // 3
        [Fact]
        public void SameNamedDiskFileOverridesTheBuiltIn()
        {
            WritePreset("KEISEI.txt", Encoding.UTF8.GetBytes(VehicleHeader + "Target{ AtsModule = \"keisei.dll\"; }\n"));
            var notes = new List<string>();

            List<VehicleFileRef> found = VehicleCatalog.FindFiles(Vehicle, Extension, "on", notes, BuiltInPresets.Embedded);

            Assert.Equal(new[] { "C-ATS.txt", "KEISEI.txt" }, found.Select(f => Path.GetFileName(f.Path)));
            Assert.NotNull(found[0].BuiltIn);
            Assert.Null(found[1].BuiltIn);
            Assert.Equal(Path.Combine(PresetFolder, "KEISEI.txt"), found[1].Path);
            Assert.Equal(VehicleLayer.V0Preset, found[1].Layer);
            Assert.Equal("同梱のプリセット keisei.txt の代わりに Presets\\KEISEI.txt を使います。", Assert.Single(notes));

            // 中身が同梱と同じ (改行が LF でも CRLF でも) なら、BveShadow.dll に入っているほうを使います。
            File.Delete(Path.Combine(PresetFolder, "KEISEI.txt"));
            byte[] sample = File.ReadAllBytes(Path.Combine(SamplePresetFolder, "C-ATS.txt"));
            foreach (byte[] copy in new[] { sample, ToLf(sample), ToCrLf(sample) })
            {
                WritePreset("C-ATS.txt", copy);
                notes.Clear();
                found = VehicleCatalog.FindFiles(Vehicle, Extension, "on", notes, BuiltInPresets.Embedded);
                Assert.All(found, f => Assert.NotNull(f.BuiltIn));
                Assert.Equal(Path.Combine(PresetFolder, "C-ATS.txt"), found[0].Path);
                Assert.Equal("Presets\\C-ATS.txt は同梱のプリセット C-ATS.txt と同じ中身なので、BveShadow.dll に入っているほうを使います。", Assert.Single(notes));
            }
        }

        private static byte[] ToLf(byte[] bytes) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n"));

        private static byte[] ToCrLf(byte[] bytes) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(ToLf(bytes)).Replace("\n", "\r\n"));

        private static string OldPresetFolder => Path.Combine(AppContext.BaseDirectory, "Fixtures", "OldPresets", "e97be3b");

        // 前の版のコピー (02d7c62 までの導入で Presets に置いたもの) が残っていても、BveShadow.dll の新しいプリセットを使います。
        [Fact]
        public void EarlierShippedCopyGivesWayToTheBuiltIn()
        {
            foreach (string name in new[] { "C-ATS.txt", "keisei.txt" })
            {
                byte[] old = File.ReadAllBytes(Path.Combine(OldPresetFolder, name));
                BuiltInPreset preset = BuiltInPresets.Embedded.Single(p => p.FileName == name);
                Assert.NotEqual(preset.ContentHash, BuiltInPresets.ContentHashOf(old));

                // fixture は git の中身のまま (LF) です。導入したコピーは CRLF でした。
                foreach (byte[] copy in new[] { old, ToCrLf(old) })
                {
                    WritePreset(name, copy);
                    var notes = new List<string>();
                    List<VehicleFileRef> found = VehicleCatalog.FindFiles(Vehicle, Extension, "on", notes, BuiltInPresets.Embedded);
                    Assert.All(found, f => Assert.NotNull(f.BuiltIn));
                    Assert.Equal($"Presets\\{name} は前の版の同梱のプリセットなので、BveShadow.dll に入っている新しい {name} を使います。", Assert.Single(notes));

                    VehicleProfileFile file = VehicleCatalog.Load(found.Single(f => f.BuiltIn.FileName == name), out _);
                    Assert.True(file.BuiltIn);
                }

                // 1 文字でも直したコピーは、今までどおり同梱の代わりに使います。
                WritePreset(name, Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(old) + "\n// 直しました\n"));
                var editedNotes = new List<string>();
                List<VehicleFileRef> edited = VehicleCatalog.FindFiles(Vehicle, Extension, "on", editedNotes, BuiltInPresets.Embedded);
                Assert.Null(edited.Single(f => Path.GetFileName(f.Path) == name).BuiltIn);
                Assert.Equal($"同梱のプリセット {name} の代わりに Presets\\{name} を使います。", Assert.Single(editedNotes));
                File.Delete(Path.Combine(PresetFolder, name));
            }
        }

        // プリセットを直したら、配った版の表に新しい値を足すこと (足さないと、ここで落ちます)。
        [Fact]
        public void ShippedVersionsEndWithTheCurrentPresets()
        {
            foreach (BuiltInPreset preset in BuiltInPresets.Embedded)
            {
                IReadOnlyList<string> versions = BuiltInPresets.ShippedVersionsOf(preset.FileName);
                Assert.Equal(preset.ContentHash, versions[versions.Count - 1]);
                Assert.True(BuiltInPresets.IsShippedVersion(preset.FileName.ToUpperInvariant(), preset.ContentHash));
                Assert.Equal(versions.Count, versions.Distinct().Count());
            }
            Assert.False(BuiltInPresets.IsShippedVersion("C-ATS.txt", BuiltInPresets.ContentHashOf(Encoding.UTF8.GetBytes("//"))));
            Assert.Empty(BuiltInPresets.ShippedVersionsOf("D-ATS.txt"));
            Assert.Equal(BuiltInPresets.ContentHashOf(Encoding.UTF8.GetBytes("a\nb\r")), BuiltInPresets.ContentHashOf(Encoding.UTF8.GetBytes("a\r\nb\r")));
        }

        // RouteProfileCheck の --vehicle-profile で Presets のファイルを渡したときも、BveShadow.dll と同じく名前で置き換えます。
        [Fact]
        public void PresetFileFromTheCommandLineReplacesTheSameNamedBuiltIn()
        {
            string elsewhere = Path.Combine(Root, "edit", "Presets");
            Directory.CreateDirectory(elsewhere);
            string user = Path.Combine(Extension, "BveShadow.user.txt");
            Directory.CreateDirectory(Extension);
            File.WriteAllBytes(user, Encoding.UTF8.GetBytes(VehicleHeader));

            List<VehicleFileRef> Run(string name, byte[] bytes, List<string> notes)
            {
                string path = Path.Combine(elsewhere, name);
                File.WriteAllBytes(path, bytes);
                List<VehicleFileRef> found = VehicleCatalog.FindFiles(Vehicle, Extension, "on", notes, BuiltInPresets.Embedded);
                VehicleCatalog.AddPresetFile(found, path, BuiltInPresets.Embedded, notes);
                File.Delete(path);
                return found;
            }

            // 直したコピーは同じ名前のプリセットの代わりで、2 つにはなりません。
            var notes1 = new List<string>();
            List<VehicleFileRef> edited = Run("keisei.txt", Encoding.UTF8.GetBytes(VehicleHeader + "Target{ AtsModule = \"keisei.dll\"; }\n"), notes1);
            Assert.Equal(new[] { "C-ATS.txt", "keisei.txt", "BveShadow.user.txt" }, edited.Select(f => Path.GetFileName(f.Path)));
            Assert.Equal(Path.Combine(elsewhere, "keisei.txt"), edited[1].Path);
            Assert.Null(edited[1].BuiltIn);
            Assert.Equal(VehicleLayer.V4User, edited[2].Layer);
            Assert.Equal($"同梱のプリセット keisei.txt の代わりに {Path.Combine(elsewhere, "keisei.txt")} を使います。", Assert.Single(notes1));

            // 空のファイルは、そのプリセットを使わないしるしです。
            var notes2 = new List<string>();
            List<VehicleFileRef> blank = Run("keisei.txt", new byte[] { 0xEF, 0xBB, 0xBF }, notes2);
            Assert.Equal(new[] { "C-ATS.txt", "BveShadow.user.txt" }, blank.Select(f => Path.GetFileName(f.Path)));
            Assert.Equal($"{Path.Combine(elsewhere, "keisei.txt")} が空なので、同梱のプリセット keisei.txt を使いません。", Assert.Single(notes2));

            // 同梱と同じ中身なら同梱のまま、名前の違うファイルは名前の順に足します。
            var notes3 = new List<string>();
            List<VehicleFileRef> same = Run("c-ats.txt", File.ReadAllBytes(Path.Combine(SamplePresetFolder, "C-ATS.txt")), notes3);
            Assert.All(same.Take(2), f => Assert.NotNull(f.BuiltIn));
            Assert.Equal(Path.Combine(PresetFolder, "C-ATS.txt"), same[0].Path);
            var notes4 = new List<string>();
            List<VehicleFileRef> extra = Run("D-ATS.txt", Encoding.UTF8.GetBytes(VehicleHeader), notes4);
            Assert.Equal(new[] { "C-ATS.txt", "D-ATS.txt", "keisei.txt", "BveShadow.user.txt" }, extra.Select(f => Path.GetFileName(f.Path)));
            Assert.Empty(notes4);
        }

        // 4
        [Theory]
        [InlineData(new byte[0])]
        [InlineData(new byte[] { 0xEF, 0xBB, 0xBF })]
        [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x0D, 0x0A, 0x20, 0x09 })]
        [InlineData(new byte[] { 0xFF, 0xFE, 0x20, 0x00, 0x0A, 0x00 })]
        public void EmptySameNamedFileSwitchesTheBuiltInOff(byte[] bytes)
        {
            WritePreset("keisei.txt", bytes);
            var notes = new List<string>();
            var diag = new ProfileDiagnostics();

            List<VehicleFileRef> found = VehicleCatalog.FindFiles(Vehicle, Extension, "on", notes, BuiltInPresets.Embedded);
            List<VehicleProfileFile> files = VehicleCatalog.LoadAll(found, diag);

            Assert.Equal("C-ATS.txt", Path.GetFileName(Assert.Single(found).Path));
            Assert.Equal("Presets\\keisei.txt が空なので、同梱のプリセット keisei.txt を使いません。", Assert.Single(notes));
            Assert.Single(files);
            Assert.DoesNotContain(diag.Messages, m => m.Severity == ProfileSeverity.Fatal);
        }

        [Fact]
        public void BlankMeansOnlyBomAndWhitespace()
        {
            Assert.True(BuiltInPresets.IsBlank(new byte[0]));
            Assert.True(BuiltInPresets.IsBlank(Encoding.UTF8.GetBytes(" \r\n\t")));
            Assert.False(BuiltInPresets.IsBlank(Encoding.UTF8.GetBytes("//")));
            Assert.False(BuiltInPresets.IsBlank(new byte[] { 0xEF, 0xBB, 0xBF, 0x2F }));
            Assert.False(BuiltInPresets.IsBlank(new byte[] { 0x00 }));
        }

        // 5
        [Fact]
        public void ExtraDiskPresetIsAddedInNameOrder()
        {
            WritePreset("D-ATS.txt", Encoding.UTF8.GetBytes(VehicleHeader + "Target{ AtsModule = \"d.dll\"; }\n"));
            WritePreset("a.txt", Encoding.UTF8.GetBytes(VehicleHeader + "Target{ AtsModule = \"a.dll\"; }\n"));

            List<VehicleFileRef> found = VehicleCatalog.FindFiles(Vehicle, Extension, "on", null, BuiltInPresets.Embedded);

            Assert.Equal(new[] { "a.txt", "C-ATS.txt", "D-ATS.txt", "keisei.txt" }, found.Select(f => Path.GetFileName(f.Path)));
            Assert.Equal(new[] { false, true, false, true }, found.Select(f => f.BuiltIn != null));
        }

        // 6
        [Fact]
        public void UserAndOffGiveNoPresets()
        {
            Assert.Empty(V0(VehicleCatalog.FindFiles(Vehicle, Extension, "user", null, BuiltInPresets.Embedded)));
            Assert.Empty(VehicleCatalog.FindFiles(Vehicle, Extension, "off", null, BuiltInPresets.Embedded));
            // 4 つの引数の FindFiles は今までどおりで、入れたプリセットを使いません。
            Assert.Empty(VehicleCatalog.FindFiles(Vehicle, Extension, "on", null));
        }

        // 7
        [Fact]
        public void LoadingABuiltInDoesNotTouchTheDiskAndIsCached()
        {
            string missing = Path.Combine(Root, "no", "such", "folder");
            List<VehicleFileRef> found = VehicleCatalog.FindFiles(Vehicle, missing, "on", null, BuiltInPresets.Embedded);
            Assert.False(Directory.Exists(missing));

            VehicleProfileFile first = VehicleCatalog.Load(found[0], out IReadOnlyList<ProfileMessage> firstMessages);
            VehicleProfileFile second = VehicleCatalog.Load(found[0], out IReadOnlyList<ProfileMessage> secondMessages);

            Assert.NotNull(first);
            Assert.True(first.BuiltIn);
            Assert.Equal(VehicleLayer.V0Preset, first.Layer);
            Assert.Equal("C-ATS.txt", first.FileName);
            Assert.Equal(found[0].Path, first.Path);
            Assert.Same(first, second);
            Assert.Same(firstMessages, secondMessages);
            Assert.DoesNotContain(firstMessages, m => m.Severity != ProfileSeverity.Info);
            Assert.False(Directory.Exists(missing));

            // ディスクのファイルを指すものは、今までの Load と同じです (無ければ読めません)。
            Assert.Null(VehicleCatalog.Load(new VehicleFileRef(found[0].Path, VehicleLayer.V0Preset), out IReadOnlyList<ProfileMessage> messages));
            Assert.Equal(ProfileSeverity.Fatal, Assert.Single(messages).Severity);
        }
    }
}
