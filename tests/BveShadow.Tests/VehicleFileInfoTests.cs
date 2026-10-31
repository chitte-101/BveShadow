using System.Text;

using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>BVE の車両ファイルを自分で読む予備の経路 (車両の仕様 3.7) の試験です。</summary>
    public class VehicleFileInfoTests : ProfileTestBase
    {
        private const string Path = @"C:\BveTs\Scenarios\pack\Vehicle\1000F.txt";

        [Fact]
        public void ReadsKeysTrimsValuesAndResolvesRelativePaths()
        {
            const string text = "BveTs Vehicle 1.00\r\n"
                + "PerformanceCurve = ..\\Notch\\Notch.txt\r\n"
                + "Parameters = ..\\Param\\Parameters.txt\r\n"
                + "PANEL = ..\\Panel\\1000\\1000F.txt  \r\n"        // 値の末尾の空白を落とします。
                + ";MotorNoise = M\\x.txt\r\n"
                + "Ats = ..\\Ats\\1000\\DetailManager.dll ; コメント\r\n";
            VehicleFileInfo info = VehicleFileInfo.Parse(Encoding.UTF8.GetBytes(text), Path, out string reason);

            Assert.Null(reason);
            Assert.Equal("1.00", info.Version);
            Assert.Equal(@"C:\BveTs\Scenarios\pack\Panel\1000\1000F.txt", info.PanelPath);
            Assert.Equal(@"C:\BveTs\Scenarios\pack\Ats\1000\DetailManager.dll", info.AtsPath);
            Assert.Equal(@"C:\BveTs\Scenarios\pack\Param\Parameters.txt", info.ParametersPath);
            Assert.Null(info.Ats32Path);
            Assert.Equal(info.AtsPath, info.SelectAtsPath(false));
            Assert.Equal(info.AtsPath, info.SelectAtsPath(true));    // 64 ビットの指定が無ければ、もう一方を返します。
        }

        [Fact]
        public void HeaderEncodingIsUsed()
        {
            // 見出しの :shift_jis で読みます。厳密な UTF-8 として読むと化ける名前のフォルダーです。
            byte[] bytes = Encoding.GetEncoding(932).GetBytes("BveTs Vehicle 1.00:shift_jis\r\n\r\nPanel = パネル\\運転台.txt\r\n");
            VehicleFileInfo info = VehicleFileInfo.Parse(bytes, Path, out _);

            Assert.Equal("1.00", info.Version);
            Assert.Equal("shift_jis", info.EncodingName);
            Assert.Equal(@"C:\BveTs\Scenarios\pack\Vehicle\パネル\運転台.txt", info.PanelPath);
        }

        [Fact]
        public void WithoutHeaderEncodingFallsBackToCp932()
        {
            byte[] bytes = Encoding.GetEncoding(932).GetBytes("Bvets Vehicle 1.00\r\nPanel = 運転台.txt\r\n");
            VehicleFileInfo info = VehicleFileInfo.Parse(bytes, Path, out _);

            Assert.Equal(ProfileText.ShiftJis, info.EncodingName);
            Assert.Equal(@"C:\BveTs\Scenarios\pack\Vehicle\運転台.txt", info.PanelPath);
        }

        [Fact]
        public void Ats32AndAts64AreChosenByProcessBits()
        {
            const string text = "\uFEFFBveTs Vehicle 2.00\nAts32 = ats\\x86\\a.dll\nAts64 = ats\\x64\\a.dll\nAts64 = ats\\other.dll\n";
            VehicleFileInfo info = VehicleFileInfo.Parse(Encoding.UTF8.GetBytes(text), Path, out _);

            Assert.Equal(@"C:\BveTs\Scenarios\pack\Vehicle\ats\x86\a.dll", info.SelectAtsPath(false));
            Assert.Equal(@"C:\BveTs\Scenarios\pack\Vehicle\ats\x64\a.dll", info.SelectAtsPath(true));   // 同じキーは最初の値です。
        }

        [Fact]
        public void OtherFilesAreRejected()
        {
            Assert.Null(VehicleFileInfo.Parse(Encoding.UTF8.GetBytes("BveTs Map 2.02\n"), Path, out string reason));
            Assert.Equal("1 行目が車両ファイルの見出し (BveTs Vehicle) ではありません", reason);
            Assert.Null(VehicleFileInfo.Parse(new byte[0], Path, out _));
        }

        [Fact]
        public void IdentityFromVehicleFileBuildsTheModuleChain()
        {
            VehicleFileInfo info = VehicleFileInfo.Parse(Encoding.UTF8.GetBytes("BveTs Vehicle 1.00\nPanel = p.txt\nAts = ..\\ats\\x.dll\n"), Path, out _);
            VehicleIdentity identity = VehicleIdentity.FromVehicleFile(info, true, "題名", null, null);

            Assert.Equal(@"C:\BveTs\Scenarios\pack\Vehicle\1000F.txt", identity.VehiclePath);
            Assert.Equal(@"C:\BveTs\Scenarios\pack\ats\x.dll", identity.AtsPath);
            Assert.Equal(@"C:\BveTs\Scenarios\pack\ats\x.dll", Assert.Single(identity.AtsModules).Path);
            Assert.Equal("車両ファイルを読んで", identity.Source);
            Assert.Equal("題名", identity.VehicleTitle);
        }
    }
}
