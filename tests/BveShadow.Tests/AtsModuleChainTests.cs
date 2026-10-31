using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>ATS のモジュールの並びと md5 (車両の仕様 3.7) の試験です。設定のファイルは形だけをまねて、ここで書きます。</summary>
    public class AtsModuleChainTests : ProfileTestBase, IDisposable
    {
        private readonly string Root;

        public AtsModuleChainTests()
        {
            Root = Path.Combine(Path.GetTempPath(), "BveShadowAtsChain-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(Root, "C-ATS", "20"));
            Directory.CreateDirectory(Path.Combine(Root, "ATS", "TOYO"));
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

        private static void Write(string path, string text, bool bom = false) => File.WriteAllText(path, text, new UTF8Encoding(bom));

        [Fact]
        public void DetailModulesAreReadRelativeToTheFolder()
        {
            string folder = Path.Combine(Root, "C-ATS", "20");
            // 大文字の DetailModules.txt も読みます。空の行とコメントの行は飛ばします。
            Write(Path.Combine(folder, "DetailModules.txt"), "..\\C_ATS.dll\r\n\r\n; コメント\r\n# 別の書き方\r\n// もう 1 つ\r\n  ..\\RealAnalogGauge.dll  \r\nTime_20.dll");
            var notes = new List<string>();

            List<string> modules = AtsModuleChain.Build(Path.Combine(folder, "detailmanager.DLL"), notes);

            Assert.Equal(new[]
            {
                Path.Combine(Root, "C-ATS", "C_ATS.dll"),
                Path.Combine(Root, "C-ATS", "RealAnalogGauge.dll"),
                Path.Combine(folder, "Time_20.dll"),
            }, modules);
            Assert.Empty(notes);
        }

        [Fact]
        public void MissingDetailModulesFallsBackToTheEntry()
        {
            string entry = Path.Combine(Root, "C-ATS", "20", "DetailManager.dll");
            var notes = new List<string>();

            Assert.Equal(new[] { entry }, AtsModuleChain.Build(entry, notes));
            Assert.Contains("detailmodules.txt が", Assert.Single(notes));
        }

        [Fact]
        public void KeiseiListsHeadEntryAndTail()
        {
            string folder = Path.Combine(Root, "ATS", "TOYO");
            Write(Path.Combine(folder, "keisei.txt"),
                "[DLL_HEAD]\r\ncats2.dll\r\nMotorMaster.dll\r\n\r\n[DLL_TAIL]\r\nTO5500.dll*\r\n\r\n[DLL_TAIL]\r\n..\\PanelView.dll\r\n// コメント\r\n\r\n[First]\r\nLanguage = 1\r\nParameters = Parameters.txt\r\n",
                bom: true);
            string entry = Path.Combine(folder, "keisei.dll");

            List<string> modules = AtsModuleChain.Build(entry, null);

            Assert.Equal(new[]
            {
                Path.Combine(folder, "cats2.dll"),
                Path.Combine(folder, "MotorMaster.dll"),
                entry,
                Path.Combine(folder, "TO5500.dll"),           // 後ろの「*」は外します。
                Path.Combine(Root, "ATS", "PanelView.dll"),
            }, modules);
        }

        [Fact]
        public void OtherPluginsAreTheEntryOnly()
        {
            string entry = Path.Combine(Root, "ATS", "TOYO", "Headlamp.dll");
            Assert.Equal(new[] { entry }, AtsModuleChain.Build(entry, null));
            Assert.Empty(AtsModuleChain.Build(null, null));
        }

        [Fact]
        public void Md5IsComputedAndCached()
        {
            string dll = Path.Combine(Root, "C-ATS", "C_ATS.dll");
            File.WriteAllBytes(dll, Encoding.ASCII.GetBytes("abc"));

            // "abc" の md5 は 900150983cd24fb0d6963f7d28e17f72 です (RFC 1321)。
            Assert.Equal("900150983cd24fb0d6963f7d28e17f72", AtsModuleChain.ComputeMd5(dll));
            Assert.Null(AtsModuleChain.ComputeMd5(Path.Combine(Root, "none.dll")));

            var identity = new VehicleIdentity(null, null, dll, new[] { new AtsModuleInfo(dll) }, null, null);
            Assert.False(identity.AtsModules[0].HashComputed);
            Assert.Equal("900150983cd24fb0d6963f7d28e17f72", identity.GetModuleHash(0));
            Assert.True(identity.AtsModules[0].HashComputed);
            Assert.Equal("C_ATS.dll (900150983cd2)", identity.DescribeModules());

            // 中身が変われば求め直します。
            File.WriteAllBytes(dll, Encoding.ASCII.GetBytes("abcd"));
            File.SetLastWriteTimeUtc(dll, DateTime.UtcNow.AddMinutes(1));
            Assert.Equal("e2fc714c4727ee9395f324cd2e7f331f", AtsModuleChain.ComputeMd5(dll));
        }

        [Fact]
        public void IdentityCreateUsesTheChain()
        {
            string folder = Path.Combine(Root, "C-ATS", "20");
            Write(Path.Combine(folder, "detailmodules.txt"), "..\\C_ATS.dll\n");

            VehicleIdentity identity = VehicleIdentity.Create(null, null, Path.Combine(folder, "..", "20", "DetailManager.dll"), null, null, null);

            Assert.Equal(Path.Combine(folder, "DetailManager.dll"), identity.AtsPath);    // .. を解いて持ちます。
            Assert.Equal(new[] { "C_ATS.dll" }, identity.AtsModules.Select(m => m.FileName));
        }
    }
}
