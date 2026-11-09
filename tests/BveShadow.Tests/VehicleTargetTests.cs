using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>車両の Target の当て方 (車両の仕様 3.2) の試験です。違う欄は「かつ」、同じ欄の値は「または」、書かなかった欄は調べません。</summary>
    public class VehicleTargetTests : VehicleTestBase
    {
        private static VehicleTargetSpec Target(string body)
        {
            VehicleProfileFile file = LoadBody("Target{ " + body + " }", out ProfileDiagnostics diag, VehicleLayer.V2Distribution);
            NoWarnings(diag);
            return file.Target;
        }

        private static bool Matches(string body, VehicleIdentity identity = null) => Target(body).Matches(identity ?? Identity(), out _);

        [Fact]
        public void EachFieldMatchesItsOwnValue()
        {
            Assert.True(Matches("Vehicle = \"pack\\KQ1000\\Vehicle\\*.txt\";"));
            Assert.False(Matches("Vehicle = \"pack\\KQ1000\\Vehicle_M\\*.txt\";"));
            Assert.True(Matches("Panel = \"Panel_v\\panel*.txt\";"));
            Assert.False(Matches("Panel = \"panel6_25.txt\";"));
            Assert.True(Matches("AtsPlugin = \"C-ATS\\20\\DetailManager.dll\";"));
            Assert.False(Matches("AtsPlugin = \"C_ATS.dll\";"));          // 入口は DetailManager.dll です。
            Assert.True(Matches("AtsModule = \"C_ATS.dll\";"));           // ファイル名だけでもよい。
            Assert.True(Matches("AtsModule = \"c-ats\\c_ats.DLL\";"));    // 大文字と小文字は区別しません。
            Assert.False(Matches("AtsModule = \"keisei.dll\";"));
            Assert.True(Matches("VehicleTitle = \"京急*\";"));
            Assert.False(Matches("VehicleTitle = \"都営*\";"));
            Assert.True(Matches("Scenario = \"KQ_*.txt\";"));
            Assert.False(Matches("Scenario = \"Toei_*.txt\";"));
        }

        [Fact]
        public void DifferentFieldsAreAndSameFieldIsOr()
        {
            Assert.True(Matches("Vehicle = \"x\\*.txt\", \"Vehicle\\1081_*.txt\";"));
            Assert.True(Matches("Vehicle = \"Vehicle\\*.txt\"; AtsModule = \"C_ATS.dll\";"));
            Assert.False(Matches("Vehicle = \"Vehicle\\*.txt\"; AtsModule = \"keisei.dll\";"));
            Assert.False(Matches("Vehicle = \"Vehicle\\*.txt\"; ExcludeVehicle = \"1081_2012.txt\";"));
            Assert.True(Matches("Vehicle = \"Vehicle\\*.txt\"; ExcludeVehicle = \"1081_sr.txt\";"));
        }

        [Fact]
        public void ReasonNamesTheFieldThatMatchedOrFailed()
        {
            VehicleTargetSpec target = Target("Vehicle = \"Vehicle\\*.txt\"; AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"e1d0a625973f\";");
            Assert.True(target.Matches(Identity(), out string reason));
            Assert.Contains("AtsModule「C_ATS.dll」が C_ATS.dll", reason);
            Assert.Contains("AtsModuleHash「e1d0a625973f」が C_ATS.dll", reason);

            Assert.False(Target("Panel = \"panel6_25.txt\";").Matches(Identity(), out reason));
            Assert.StartsWith("Panel のどのパターンも ", reason);

            // 車両ファイルのパスが分からなければ、Vehicle の欄は当たりません。
            var unknown = new VehicleIdentity(null, null, null, null, null, null);
            Assert.False(Target("Vehicle = \"*.txt\";").Matches(unknown, out reason));
            Assert.Equal("Vehicle を比べる相手 (のパス) が分かりません。", reason);
        }

        [Fact]
        public void HashComparesThePrefixOfTheMatchedModule()
        {
            Assert.True(Matches("AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"E1D0A625973F\";"));
            Assert.True(Matches("AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"f0970f5dab5c\", \"e1d0a625973f0011\";"));
            Assert.False(Matches("AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"f0970f5dab5c\";"));
            // AtsModule を書かなければ、並びのすべてと比べます。
            VehicleProfileFile file = LoadBody("Target{ AtsModuleHash = \"e1d0a625973f\"; }", out ProfileDiagnostics diag, VehicleLayer.V2Distribution);
            Assert.True(file.Target.Matches(Identity(), out _));
            Assert.Contains("AtsModuleHash は、AtsModule を書かなければ ATS のモジュールの並びのすべてと比べます。", Texts(diag, ProfileSeverity.Info));
            // md5 を読めないモジュールには当たりません。
            Assert.False(Matches("AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"e1d0a625973f\";", Identity(md5: null)));
        }

        [Fact]
        public void ShortHashesAreNotUsed()
        {
            VehicleProfileFile file = LoadBody("Target{ AtsModule = \"C_ATS.dll\"; AtsModuleHash = \"e1d0a6\", \"e1d0a625973f\"; }", out ProfileDiagnostics diag, VehicleLayer.V2Distribution);

            Assert.Equal(new[] { "e1d0a625973f" }, file.Target.AtsModuleHash);
            Assert.Equal("AtsModuleHash「e1d0a6」が短すぎます (md5 の頭を 12 桁以上書きます)。この値を使いません。", Assert.Single(Texts(diag, ProfileSeverity.Warning)));
            Assert.True(file.Target.Matches(Identity(), out _));
        }

        [Fact]
        public void UnmatchedFilesAreReportedAndNotUsed()
        {
            VehicleProfileFile file = LoadBody(
                "Target{ AtsModule = \"keisei.dll\"; }\nHeadlightState{ Low = ats213; High = ats214; Default = Off; }",
                out ProfileDiagnostics diag, VehicleLayer.V0Preset, "keisei.txt");
            VehicleLightPlan plan = VehicleLightPlan.Build(new[] { file }, Identity(), null, diag);

            Assert.Null(plan.HeadlightState);
            Assert.False(plan.HasPreset);
            VehicleFileMatch match = Assert.Single(plan.Files);
            Assert.False(match.Matched);
            Assert.Contains(diag.Messages, m => m.Severity == ProfileSeverity.Info && m.Text.StartsWith("この車両には当てません: AtsModule のどのパターンも"));
        }
    }
}
