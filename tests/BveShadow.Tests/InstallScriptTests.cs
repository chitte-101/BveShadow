using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BveShadow.Core.Vehicles;
using Xunit;

namespace BveShadow.Tests
{
    /// <summary>tools/install/install.ps1 の、これまでに配った見本の表です。</summary>
    public class InstallScriptTests
    {
        private static string Script()
            => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "BenchmarkSource", "install.ps1"), Encoding.UTF8);

        /// <summary>
        /// 今の路線の見本の中身は、install.ps1 の「配った版」の表にあります。見本を直して表に足し忘れると、
        /// 次の版の install.ps1 が、配ったままのこの見本を「利用者が直したもの」とみなして新しくしなくなります。
        /// </summary>
        [Fact]
        public void ShippedRouteSamplesAreListedInInstallScript()
        {
            string script = Script();
            string[] samples = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "BveShadow.Routes"), "*.txt");
            Assert.Equal(16, samples.Length);
            foreach (string path in samples)
            {
                string name = Path.GetFileName(path);
                string hash = BuiltInPresets.ContentHashOf(File.ReadAllBytes(path));
                Match row = Regex.Match(script, "'" + Regex.Escape(name) + @"' = @\((?<list>[^)]*)\)");
                Assert.True(row.Success, name + " が install.ps1 の $shippedRoutes にありません。");
                Assert.Contains("'" + hash + "'", row.Groups["list"].Value);
            }
        }

        /// <summary>プリセットの表は、プラグインの表 (BuiltInPresets) と同じ値を持ちます。</summary>
        [Fact]
        public void ShippedPresetHashesMatchThePlugin()
        {
            string script = Script();
            foreach (string name in new[] { "C-ATS.txt", "keisei.txt" })
            {
                Match row = Regex.Match(script, "'" + Regex.Escape(name) + @"'\s*= @\((?<list>[^)]*)\)");
                Assert.True(row.Success, name);
                foreach (string hash in BuiltInPresets.ShippedVersionsOf(name))
                    Assert.Contains("'" + hash + "'", row.Groups["list"].Value);
            }
        }
    }
}
