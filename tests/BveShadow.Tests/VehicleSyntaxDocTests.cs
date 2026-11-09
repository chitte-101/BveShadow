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
    /// 車両の灯火の指定の文書 (docs/vehicle-syntax.md) の書き方の例が、そのまま警告なしに読めるかを確かめます。
    /// 文書を直したときに、例と実装がずれないようにするためです。
    /// </summary>
    public class VehicleSyntaxDocTests : VehicleTestBase
    {
        /// <summary>車両の指定の文の頭になる語です。コードの区切りの中の最初の文がこれで始まるものだけを、指定の例とみなします。</summary>
        private static readonly string[] Words =
        {
            "PluginHeader", "Target", "Car", "TrainInfo", "Lamp", "HighBeam", "LowBeam", "HeadlightState", "DefineSwitch", "HidePanel", "Vehicle",
        };

        private static List<string[]> CodeBlocks()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "vehicle-syntax.md");
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            var blocks = new List<string[]>();
            List<string> current = null;
            foreach (string line in lines)
            {
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    if (current is null) current = new List<string>();
                    else
                    {
                        blocks.Add(current.ToArray());
                        current = null;
                    }
                    continue;
                }
                current?.Add(line);
            }
            return blocks;
        }

        private static bool IsSyntaxExample(string[] block)
        {
            string first = block.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal));
            if (first is null) return false;
            foreach (string word in Words)
                if (first.StartsWith(word + "{", StringComparison.Ordinal) || first.StartsWith(word + " \"", StringComparison.Ordinal)) return true;
            return false;
        }

        [Fact]
        public void EveryExampleReadsWithoutWarnings()
        {
            int examples = 0;
            foreach (string[] block in CodeBlocks())
            {
                if (!IsSyntaxExample(block)) continue;
                examples++;
                string text = string.Join("\n", block);
                bool hasHeader = text.TrimStart().StartsWith("PluginHeader", StringComparison.Ordinal);
                bool user = text.Contains("PluginType = User;");
                var diag = new ProfileDiagnostics();
                VehicleProfileFile file = VehicleProfileCompiler.Load(Encoding.UTF8.GetBytes(hasHeader ? text : VehicleHeader + text),
                    user ? "BveShadow.user.txt" : "BveShadow.Vehicle.txt", user ? VehicleLayer.V4User : VehicleLayer.V1Author, diag);
                string messages = string.Join(Environment.NewLine, diag.Messages.Select(m => m.ToString()));
                Assert.True(file != null && diag.Messages.All(m => m.Severity == ProfileSeverity.Info), "文書の例が読めません:" + Environment.NewLine + text + Environment.NewLine + messages);
            }
            // 例が見つからなくなったら (文書の形が変わったら)、この試験を直します。
            Assert.True(examples >= 15, $"文書の例は {examples} 個しか見つかりませんでした。");
        }

        [Fact]
        public void RailSimExampleShowsTheLoggedMessages()
        {
            // 16.5 の例を読んだときの知らせが、文書の「ログ:」の行と同じであることを確かめます。
            List<string[]> blocks = CodeBlocks();
            int example = blocks.FindIndex(b => b.Any(l => l.StartsWith("TrainInfo{ FrontLimit = 10.3;", StringComparison.Ordinal)));
            Assert.True(example >= 0);
            string[] logged = blocks[example + 1].Where(l => l.StartsWith("情報: ", StringComparison.Ordinal)).Select(l => l.Substring(4)).ToArray();
            Assert.Equal(2, logged.Length);

            Load(VehicleHeader + string.Join("\n", blocks[example]), out ProfileDiagnostics diag);
            string[] infos = Texts(diag, ProfileSeverity.Info);
            foreach (string line in logged) Assert.Contains(line, infos);
        }
    }
}
