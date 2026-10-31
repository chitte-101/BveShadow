using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>路線の指定のファイルの探し方 (仕様 1.1) と読み直しの決まり (1.3)、ストラクチャーリストの予備の読み方の試験です。</summary>
    public class ProfileCatalogTests : ProfileTestBase, IDisposable
    {
        private const string RouteHeader = "PluginHeader{ BveShadowVersion = 1.00; PluginType = Route; }\n";

        private const string VehicleHeader = "PluginHeader{ BveShadowVersion = 1.00; PluginType = Vehicle; }\n";

        private readonly string Root;
        private readonly string MapFolder;
        private readonly string Extension;

        public ProfileCatalogTests()
        {
            Root = Path.Combine(Path.GetTempPath(), "BveShadowCatalog-" + Guid.NewGuid().ToString("N"));
            MapFolder = Path.Combine(Root, "Scenarios", "route");
            Extension = Path.Combine(Root, "Extensions");
            Directory.CreateDirectory(MapFolder);
            Directory.CreateDirectory(Path.Combine(Extension, ProfileCatalog.DistributionFolderName, "b"));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
        }

        private static void Write(string path, string text) => File.WriteAllText(path, text, new UTF8Encoding(false));

        private string MapPath => Path.Combine(MapFolder, "810H_Map.txt");

        [Fact]
        public void FindsFilesInLayerAndNameOrder()
        {
            Write(Path.Combine(MapFolder, "BveShadow.z.txt"), RouteHeader);
            Write(Path.Combine(MapFolder, "BveShadow.a.txt"), RouteHeader);
            Write(Path.Combine(MapFolder, "BveShadow.txt"), RouteHeader);
            Write(Path.Combine(MapFolder, "readme.txt"), "");
            Write(Path.Combine(Extension, ProfileCatalog.DistributionFolderName, "b", "a.txt"), RouteHeader);
            Write(Path.Combine(Extension, ProfileCatalog.DistributionFolderName, "c.txt"), RouteHeader);
            Write(Path.Combine(Extension, ProfileCatalog.DistributionFolderName, "a.txt"), RouteHeader);
            Write(Path.Combine(Extension, ProfileCatalog.UserFileName), "");

            List<ProfileFileRef> found = ProfileCatalog.FindFiles(MapPath, Extension, "on", null);
            string[] names = found.Select(f => f.Layer + ":" + Path.GetFileName(Path.GetDirectoryName(f.Path)) + "\\" + Path.GetFileName(f.Path)).ToArray();
            Assert.Equal(new[]
            {
                "L1Author:route\\BveShadow.txt",
                "L1Author:route\\BveShadow.a.txt",
                "L1Author:route\\BveShadow.z.txt",
                "L2Distribution:BveShadow.Routes\\a.txt",
                "L2Distribution:b\\a.txt",
                "L2Distribution:BveShadow.Routes\\c.txt",
                "L4User:Extensions\\BveShadow.user.txt",
            }, names);

            // user は BveShadow.user.txt だけ、off は何も探しません。
            Assert.Equal(new[] { ProfileLayer.L4User }, ProfileCatalog.FindFiles(MapPath, Extension, "user", null).Select(f => f.Layer).ToArray());
            Assert.Empty(ProfileCatalog.FindFiles(MapPath, Extension, "off", null));
        }

        [Fact]
        public void RouteSearchSkipsVehicleProfiles()
        {
            // マップと車両が同じフォルダーにあるパックでも、車両の指定 (BveShadow.Vehicle*.txt) は路線の指定として読みません (車両の仕様 3.5)。
            Write(Path.Combine(MapFolder, "BveShadow.txt"), RouteHeader);
            Write(Path.Combine(MapFolder, ProfileCatalog.VehicleFileName), VehicleHeader);
            Write(Path.Combine(MapFolder, "bveshadow.vehicle.8両.txt"), VehicleHeader);
            Write(Path.Combine(MapFolder, "BveShadow.Vehicles.txt"), RouteHeader);
            Write(Path.Combine(MapFolder, "BveShadow.a.txt"), RouteHeader);

            string[] names = ProfileCatalog.FindFiles(MapPath, Extension, "on", null).Select(f => Path.GetFileName(f.Path)).ToArray();
            Assert.Equal(new[] { "BveShadow.txt", "BveShadow.a.txt", "BveShadow.Vehicles.txt" }, names);

            Assert.True(ProfileCatalog.IsVehicleFileName("BveShadow.Vehicle.txt"));
            Assert.True(ProfileCatalog.IsVehicleFileName("BVESHADOW.VEHICLE.京急.TXT"));
            Assert.False(ProfileCatalog.IsVehicleFileName("BveShadow.Vehicles.txt"));
            Assert.False(ProfileCatalog.IsVehicleFileName("BveShadow.txt"));
            Assert.False(ProfileCatalog.IsVehicleFileName(null));
        }

        [Fact]
        public void VehicleProfileInDistributionFolderIsNotUsed()
        {
            // BveShadow.Routes に置いた車両の指定は、致命的なエラーにせず、情報を出して使いません。
            string path = Path.Combine(Extension, ProfileCatalog.DistributionFolderName, "keikyu1000.txt");
            Write(path, VehicleHeader + "Lamp \"前照灯\"{ Type = Headlight; Position = (1.05, 3.23, -0.62); Mirror = yes; }\n");

            Assert.Null(ProfileCatalog.Load(path, ProfileLayer.L2Distribution, out IReadOnlyList<ProfileMessage> messages));
            ProfileMessage info = Assert.Single(messages);
            Assert.Equal(ProfileSeverity.Info, info.Severity);
            Assert.Equal("車両の指定 (PluginType = Vehicle) なので、路線の指定としては読みません。", info.Text);
        }

        [Fact]
        public void MissingFoldersAreNotErrors()
        {
            var notes = new List<string>();
            Assert.Empty(ProfileCatalog.FindFiles(Path.Combine(Root, "none", "map.txt"), Path.Combine(Root, "noext"), "on", notes));
            Assert.Empty(notes);
            Assert.Empty(ProfileCatalog.FindFiles(null, null, "on", notes));
        }

        [Fact]
        public void LoadReusesUnchangedFilesWithTheirMessages()
        {
            string path = Path.Combine(MapFolder, "BveShadow.txt");
            Write(path, RouteHeader + "Zone \"a\"{ Range = All; Undergruond = yes; }\n");

            RouteProfileFile first = ProfileCatalog.Load(path, ProfileLayer.L1Author, out IReadOnlyList<ProfileMessage> firstMessages);
            RouteProfileFile second = ProfileCatalog.Load(path, ProfileLayer.L1Author, out IReadOnlyList<ProfileMessage> secondMessages);

            Assert.NotNull(first);
            Assert.Same(first, second);
            ProfileMessage warning = Assert.Single(secondMessages);
            Assert.Equal("不明な指定「Undergruond」を飛ばしました (もしかして Underground)。", warning.Text);
            Assert.Same(firstMessages[0], warning);

            // 中身 (大きさ) が変われば読み直します。
            Write(path, RouteHeader + "// 直した\nZone \"a\"{ Range = All; Underground = yes; }\n");
            RouteProfileFile third = ProfileCatalog.Load(path, ProfileLayer.L1Author, out IReadOnlyList<ProfileMessage> thirdMessages);
            Assert.NotSame(first, third);
            Assert.Empty(thirdMessages);
        }

        [Fact]
        public void FatalFilesReturnNullWithTheReason()
        {
            string path = Path.Combine(MapFolder, "BveShadow.txt");
            Write(path, "Zone \"a\"{ Range = All; }\n");
            Assert.Null(ProfileCatalog.Load(path, ProfileLayer.L1Author, out IReadOnlyList<ProfileMessage> messages));
            Assert.Equal("PluginHeader がありません。", Assert.Single(messages, m => m.Severity == ProfileSeverity.Fatal).Text);

            Assert.Null(ProfileCatalog.Load(Path.Combine(MapFolder, "missing.txt"), ProfileLayer.L1Author, out messages));
            Assert.StartsWith("ファイルを読めませんでした", Assert.Single(messages).Text);
        }

        // ---- ストラクチャーリスト (予備の経路) --------------------------------------

        [Fact]
        public void StructureListUsesHeaderEncodingAndResolvesPaths()
        {
            string list = Path.Combine(MapFolder, "810H_Structures.csv");
            string text = "BveTs Structure List 1.00:shift_jis,\r\n"
                + "Rail0,structures\\rail.x\r\n"
                + "# コメントの行\r\n"
                + "壁L19, structures\\KEIKYU_mike\\wall\\ton\\ton_light5.x ; 末尾のコメント\r\n"
                + "Background0,..\\common\\sky.x\r\n"
                + ",empty.x\r\n"
                + "nofile,\r\n";
            File.WriteAllBytes(list, Encoding.GetEncoding(932).GetBytes(text));

            Assert.True(StructureListFile.TryRead(list, out List<StructureListEntry> entries, out string reason), reason);
            Assert.Equal(new[] { "Rail0", "壁L19", "Background0" }, entries.Select(e => e.Key).ToArray());
            Assert.Equal(Path.Combine(MapFolder, "structures", "rail.x"), entries[0].XPath);
            Assert.Equal(Path.Combine(MapFolder, "structures", "KEIKYU_mike", "wall", "ton", "ton_light5.x"), entries[1].XPath);
            Assert.Equal(Path.GetFullPath(Path.Combine(MapFolder, "..", "common", "sky.x")), entries[2].XPath);
        }

        [Fact]
        public void StructureListWithoutEncodingIsDetected()
        {
            byte[] utf8 = Encoding.UTF8.GetBytes("BveTs Structure List 2.00\nキー,a.x\n");
            Assert.Equal("キー", Assert.Single(StructureListFile.Parse(utf8, @"C:\r\list.csv", out _)).Key);

            byte[] sjis = Encoding.GetEncoding(932).GetBytes("BveTs Structure List 2.00\nキー,a.x\n");
            Assert.Equal("キー", Assert.Single(StructureListFile.Parse(sjis, @"C:\r\list.csv", out _)).Key);

            Assert.Null(StructureListFile.Parse(Encoding.UTF8.GetBytes("BveTs Station List 2.00\na,b\n"), @"C:\r\list.csv", out string reason));
            Assert.Contains("ストラクチャーリスト", reason);
        }
    }
}
