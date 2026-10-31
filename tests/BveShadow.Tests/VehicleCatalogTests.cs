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
    /// <summary>車両の指定のファイルの探し方 (車両の仕様 3.1) と読み直しの決まりの試験です。</summary>
    public class VehicleCatalogTests : VehicleTestBase, IDisposable
    {
        private const string TargetBody = "Target{ Vehicle = \"pack\\*\\*.txt\"; }\n";

        private readonly string Root;
        private readonly string Pack;
        private readonly string VehicleFolder;
        private readonly string Extension;

        public VehicleCatalogTests()
        {
            Root = Path.Combine(Path.GetTempPath(), "BveShadowVehicleCatalog-" + Guid.NewGuid().ToString("N"));
            Pack = Path.Combine(Root, "Scenarios", "pack");
            VehicleFolder = Path.Combine(Pack, "Vehicle");
            Extension = Path.Combine(Root, "Extensions");
            Directory.CreateDirectory(VehicleFolder);
            Directory.CreateDirectory(Path.Combine(Extension, VehicleCatalog.DistributionFolderName, VehicleCatalog.PresetFolderName));
            Directory.CreateDirectory(Path.Combine(Extension, VehicleCatalog.DistributionFolderName, "b"));
            VehicleCatalog.ClearCache();
        }

        public void Dispose()
        {
            VehicleCatalog.ClearCache();
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
        }

        private static void Write(string path, string text) => File.WriteAllText(path, text, new UTF8Encoding(false));

        private string VehicleFile => Path.Combine(VehicleFolder, "1081.txt");

        private VehicleIdentity Vehicle => new VehicleIdentity(VehicleFile, null, null, null, null, null);

        private string Distribution(params string[] parts) => Path.Combine(new[] { Extension, VehicleCatalog.DistributionFolderName }.Concat(parts).ToArray());

        [Fact]
        public void FindsFilesInLayerAndNameOrder()
        {
            Write(Distribution(VehicleCatalog.PresetFolderName, "keisei.txt"), VehicleHeader);
            Write(Distribution(VehicleCatalog.PresetFolderName, "C-ATS.txt"), VehicleHeader);
            Write(Path.Combine(Pack, "BveShadow.Vehicle.txt"), VehicleHeader);
            Write(Path.Combine(VehicleFolder, "BveShadow.Vehicle.z.txt"), VehicleHeader);
            Write(Path.Combine(VehicleFolder, "BveShadow.Vehicle.a.txt"), VehicleHeader);
            Write(Path.Combine(VehicleFolder, "BveShadow.Vehicle.txt"), VehicleHeader);
            Write(Path.Combine(VehicleFolder, "BveShadow.txt"), VehicleHeader);          // 路線の指定の名前は読みません。
            Write(Path.Combine(VehicleFolder, "BveShadow.Vehicles.txt"), VehicleHeader); // BveShadow.Vehicle. で始まらない名前も読みません。
            Write(Path.Combine(VehicleFolder, "1081.txt"), "BveTs Vehicle 1.00\n");
            Write(Distribution("b", "a.txt"), VehicleHeader);
            Write(Distribution("c.txt"), VehicleHeader);
            Write(Distribution("a.txt"), VehicleHeader);
            Write(Path.Combine(Extension, ProfileCatalog.UserFileName), UserHeader);

            List<VehicleFileRef> found = VehicleCatalog.FindFiles(Vehicle, Extension, "on", null);

            Assert.Equal(new[]
            {
                (VehicleLayer.V0Preset, "C-ATS.txt"),
                (VehicleLayer.V0Preset, "keisei.txt"),
                (VehicleLayer.V1Parent, "BveShadow.Vehicle.txt"),
                (VehicleLayer.V1Author, "BveShadow.Vehicle.txt"),
                (VehicleLayer.V1Author, "BveShadow.Vehicle.a.txt"),
                (VehicleLayer.V1Author, "BveShadow.Vehicle.z.txt"),
                (VehicleLayer.V2Distribution, "a.txt"),
                (VehicleLayer.V2Distribution, "a.txt"),
                (VehicleLayer.V2Distribution, "c.txt"),
                (VehicleLayer.V4User, ProfileCatalog.UserFileName),
            }, found.Select(f => (f.Layer, Path.GetFileName(f.Path))));
            // 配布の a.txt と b\a.txt は、相対パスの順です。Presets の下は配布として読みません。
            Assert.Equal(Distribution("a.txt"), found[6].Path);
            Assert.Equal(Distribution("b", "a.txt"), found[7].Path);
            Assert.DoesNotContain(found, f => f.Layer == VehicleLayer.V2Distribution && f.Path.Contains(VehicleCatalog.PresetFolderName));
        }

        [Fact]
        public void ModeUserReadsOnlyUserFileAndOffReadsNothing()
        {
            Write(Path.Combine(VehicleFolder, "BveShadow.Vehicle.txt"), VehicleHeader);
            Write(Path.Combine(Extension, ProfileCatalog.UserFileName), UserHeader);

            Assert.Equal(new[] { VehicleLayer.V4User }, VehicleCatalog.FindFiles(Vehicle, Extension, "user", null).Select(f => f.Layer));
            Assert.Empty(VehicleCatalog.FindFiles(Vehicle, Extension, "off", null));
        }

        [Fact]
        public void UnknownVehiclePathSkipsTheVehicleFolders()
        {
            Write(Path.Combine(VehicleFolder, "BveShadow.Vehicle.txt"), VehicleHeader);
            var notes = new List<string>();

            List<VehicleFileRef> found = VehicleCatalog.FindFiles(new VehicleIdentity(null, null, null, null, null, null), Extension, "on", notes);

            Assert.Empty(found);
            Assert.Equal("車両ファイルのパスが分からないので、車両のフォルダーの BveShadow.Vehicle.txt は探しません。", Assert.Single(notes));
        }

        [Fact]
        public void ParentFolderFileNeedsTarget()
        {
            string parent = Path.Combine(Pack, "BveShadow.Vehicle.txt");
            Write(parent, VehicleHeader + "Lamp \"a\"{ Type = Marker; Position = 0, 1, 0; }");

            Assert.Null(VehicleCatalog.Load(parent, VehicleLayer.V1Parent, out IReadOnlyList<ProfileMessage> messages));
            Assert.Contains(messages, m => m.Severity == ProfileSeverity.Warning && m.Text.Contains("Target が必須です"));

            // 同じファイルでも、車両ファイルと同じフォルダーなら Target を省けます。
            Assert.NotNull(VehicleCatalog.Load(parent, VehicleLayer.V1Author, out _));

            Write(parent, VehicleHeader + TargetBody + "Lamp \"a\"{ Type = Marker; Position = 0, 1, 0; }");
            Assert.NotNull(VehicleCatalog.Load(parent, VehicleLayer.V1Parent, out messages));
            Assert.Empty(messages);
        }

        [Fact]
        public void LoadUsesCacheUntilTheFileChanges()
        {
            string path = Path.Combine(VehicleFolder, "BveShadow.Vehicle.txt");
            Write(path, VehicleHeader + "Lamp \"a\"{ Type = Marker; Position = 0, 1, 0; Mirorr = yes; }");

            VehicleProfileFile first = VehicleCatalog.Load(path, VehicleLayer.V1Author, out IReadOnlyList<ProfileMessage> firstMessages);
            VehicleProfileFile second = VehicleCatalog.Load(path, VehicleLayer.V1Author, out IReadOnlyList<ProfileMessage> secondMessages);
            Assert.Same(first, second);
            Assert.Same(firstMessages, secondMessages);
            Assert.Single(firstMessages);

            Write(path, VehicleHeader + "Lamp \"b\"{ Type = Marker; Position = 0, 1, 0; }\n");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            VehicleProfileFile third = VehicleCatalog.Load(path, VehicleLayer.V1Author, out IReadOnlyList<ProfileMessage> thirdMessages);
            Assert.NotSame(first, third);
            Assert.Equal("b", third.Lamps[0].Name);
            Assert.Empty(thirdMessages);
        }

        [Fact]
        public void LoadAllAddsMessagesAndSkipsUnusableFiles()
        {
            Write(Path.Combine(Pack, "BveShadow.Vehicle.txt"), VehicleHeader);   // Target が無いので使いません。
            Write(Path.Combine(VehicleFolder, "BveShadow.Vehicle.txt"), VehicleHeader + "Lamp \"a\"{ Type = Marker; Position = 0, 1, 0; }");
            Write(Path.Combine(VehicleFolder, "BveShadow.Vehicle.route.txt"), "PluginHeader{ BveShadowVersion = 1.00; PluginType = Route; }");
            Write(Path.Combine(Extension, ProfileCatalog.UserFileName), UserHeader + "Zone \"a\"{ Range = All; }\nVehicle{ Lamp \"a\"{ Intensity = 0.5; } }");
            var diag = new ProfileDiagnostics();

            List<VehicleProfileFile> files = VehicleCatalog.LoadAll(VehicleCatalog.FindFiles(Vehicle, Extension, "on", null), diag);

            Assert.Equal(new[] { VehicleLayer.V1Author, VehicleLayer.V4User }, files.Select(f => f.Layer));
            Assert.Contains(diag.Messages, m => m.Text == "路線の指定 (PluginType = Route) なので、車両の指定としては読みません。");
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Warning && m.Text.Contains("Target が必須です"));
            Assert.DoesNotContain(diag.Messages, m => m.Severity == ProfileSeverity.Fatal);

            VehicleLightPlan plan = VehicleLightPlan.Build(files, Vehicle, null, diag);
            LampPlan lamp = plan.Lamps.Single(l => l.Name == "a");
            Assert.Equal(0.5f, lamp.Intensity);
            Assert.True(plan.HasAuthorProfile);
            Assert.True(plan.HasUserProfile);
        }

        [Fact]
        public void RouteCatalogAndVehicleCatalogDoNotReadEachOthersFiles()
        {
            Write(Path.Combine(VehicleFolder, "BveShadow.txt"), "PluginHeader{ BveShadowVersion = 1.00; PluginType = Route; }");
            Write(Path.Combine(VehicleFolder, "BveShadow.Vehicle.txt"), VehicleHeader);

            List<ProfileFileRef> route = ProfileCatalog.FindFiles(Path.Combine(VehicleFolder, "map.txt"), null, "on", null);
            List<VehicleFileRef> vehicle = VehicleCatalog.FindFiles(Vehicle, null, "on", null);

            Assert.Equal("BveShadow.txt", Path.GetFileName(Assert.Single(route).Path));
            Assert.Equal("BveShadow.Vehicle.txt", Path.GetFileName(Assert.Single(vehicle).Path));
        }
    }
}
