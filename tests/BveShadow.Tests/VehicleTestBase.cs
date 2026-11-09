using System.Collections.Generic;
using System.Linq;
using System.Text;

using BveShadow.Core;
using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 車両の指定 (BveShadow.Vehicle.txt など) を読む試験の土台です。試験の材料は、ここで書いた短い文だけです (第三者の車両のファイルは写しません)。
    /// パスは形だけまねた架空のものです。
    /// </summary>
    public abstract class VehicleTestBase : ProfileTestBase
    {
        protected const string VehicleHeader = "PluginHeader{ BveShadowVersion = 1.00; PluginType = Vehicle; }\n";
        protected const string UserHeader = "PluginHeader{ BveShadowVersion = 1.00; PluginType = User; }\n";

        /// <summary>試験の車両ファイルです (京急新1000 のパックの形だけをまねた架空のパス)。</summary>
        protected const string VehiclePath = @"C:\BveTs\Scenarios\pack\KQ1000\Vehicle\1081_2012.txt";
        protected const string PanelPath = @"C:\BveTs\Scenarios\pack\KQ1000\Panel_v\panelA.txt";
        protected const string AtsPath = @"C:\BveTs\Scenarios\pack\KQ1000\C-ATS\20\DetailManager.dll";
        protected const string ModulePath = @"C:\BveTs\Scenarios\pack\KQ1000\C-ATS\C_ATS.dll";
        protected const string ModuleMd5 = "e1d0a625973f00112233445566778899";

        /// <summary>文字列を車両の指定として読みます。</summary>
        protected static VehicleProfileFile Load(string text, out ProfileDiagnostics diag, VehicleLayer layer = VehicleLayer.V1Author, string path = "BveShadow.Vehicle.txt")
        {
            diag = new ProfileDiagnostics();
            return VehicleProfileCompiler.Load(Encoding.UTF8.GetBytes(text), path, layer, diag);
        }

        /// <summary>ファイルの頭を付けて読み、致命的なエラーが無いことを確かめます。</summary>
        protected static VehicleProfileFile LoadBody(string body, out ProfileDiagnostics diag, VehicleLayer layer = VehicleLayer.V1Author, string path = "BveShadow.Vehicle.txt")
        {
            VehicleProfileFile file = Load(VehicleHeader + body, out diag, layer, path);
            Assert.DoesNotContain(diag.Messages, m => m.Severity == ProfileSeverity.Fatal);
            Assert.NotNull(file);
            return file;
        }

        protected static string[] Texts(ProfileDiagnostics diag, ProfileSeverity severity)
            => diag.Messages.Where(m => m.Severity == severity).Select(m => m.Text).ToArray();

        protected static void NoWarnings(ProfileDiagnostics diag)
            => Assert.DoesNotContain(diag.Messages, m => m.Severity != ProfileSeverity.Info);

        /// <summary>試験の車両の識別です。md5 は分かっているものとして渡します (ファイルは読みません)。</summary>
        protected static VehicleIdentity Identity(string vehiclePath = VehiclePath, string title = "京急新1000形", string md5 = ModuleMd5)
            => new VehicleIdentity(vehiclePath, PanelPath, AtsPath, new[] { new AtsModuleInfo(ModulePath, md5) }, title, @"C:\BveTs\Scenarios\KQ_test.txt");

        protected static ShadowSettings Settings(params string[] lines)
        {
            var all = new List<string> { "[Shadow]" };
            all.AddRange(lines);
            return ShadowSettings.Parse(all, new List<string>());
        }

        /// <summary>文字列から計画を作ります (どのファイルも V1Author の同じ名前のファイルとして読みます)。</summary>
        protected static VehicleLightPlan Plan(string body, out ProfileDiagnostics diag, ShadowSettings settings = null, VehicleIdentity identity = null)
        {
            VehicleProfileFile file = LoadBody(body, out diag);
            return VehicleLightPlan.Build(new[] { file }, identity ?? Identity(), settings ?? ShadowSettings.Default, diag);
        }
    }
}
