using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 路線の指定の文書 (docs/author-syntax.md) の「太陽の向き (Sun)」の章の書き方の例が、文書に書いた知らせのとおりに読めるかを確かめます。
    /// 例のすぐ後のコードの区切りが「警告: 」「情報: 」の行だけなら、それが読んだときの知らせです。無ければ、警告が出ないことを確かめます。
    /// </summary>
    public class AuthorSyntaxSunDocTests
    {
        private const string Header = "PluginHeader{ BveShadowVersion = 1.00; PluginType = Route; }\nTarget{ Map = \"*.txt\"; }\n";

        private static string[] Chapter()
        {
            string[] lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "author-syntax.md"), Encoding.UTF8);
            int start = Array.FindIndex(lines, l => l.StartsWith("## ", StringComparison.Ordinal) && l.Contains("太陽の向き (Sun)"));
            Assert.True(start >= 0, "author-syntax.md に「太陽の向き (Sun)」の章がありません。");
            int end = Array.FindIndex(lines, start + 1, l => l.StartsWith("## ", StringComparison.Ordinal));
            if (end < 0) end = lines.Length;
            return lines.Skip(start).Take(end - start).ToArray();
        }

        private static List<string[]> CodeBlocks(string[] lines)
        {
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

        private static string FirstStatement(string[] block)
            => block.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal));

        private static bool IsExample(string[] block)
        {
            string first = FirstStatement(block);
            if (first is null) return false;
            return first.StartsWith("Sun{", StringComparison.Ordinal) || first.StartsWith("Map \"", StringComparison.Ordinal)
                || first.StartsWith("PluginHeader", StringComparison.Ordinal);
        }

        private static bool IsMessages(string[] block)
        {
            string[] filled = block.Where(l => l.Trim().Length > 0).ToArray();
            return filled.Length > 0 && filled.All(l => l.StartsWith("警告: ", StringComparison.Ordinal) || l.StartsWith("情報: ", StringComparison.Ordinal));
        }

        private static RouteProfileFile Compile(string[] block, ProfileDiagnostics diag)
        {
            string text = string.Join("\n", block);
            if (!text.TrimStart().StartsWith("PluginHeader", StringComparison.Ordinal)) text = Header + text;
            return ProfileCompiler.Load(Encoding.UTF8.GetBytes(text), "BveShadow.Routes\\Sun.txt", ProfileLayer.L2Distribution, diag);
        }

        [Fact]
        public void EverySunExampleGivesTheWrittenMessages()
        {
            List<string[]> blocks = CodeBlocks(Chapter());
            int examples = 0, withMessages = 0;
            for (int i = 0; i < blocks.Count; i++)
            {
                if (!IsExample(blocks[i])) continue;
                examples++;
                var diag = new ProfileDiagnostics();
                RouteProfileFile file = Compile(blocks[i], diag);
                string text = string.Join(Environment.NewLine, blocks[i]);
                string got = string.Join(Environment.NewLine, diag.Messages.Select(m => m.Severity + ": " + m.Text));
                Assert.True(file != null, "文書の例が読めません:" + Environment.NewLine + text + Environment.NewLine + got);
                Assert.True(file.Suns.Count > 0, "文書の例に使える Sun がありません:" + Environment.NewLine + text + Environment.NewLine + got);

                string[] expected = i + 1 < blocks.Count && IsMessages(blocks[i + 1])
                    ? blocks[i + 1].Where(l => l.Trim().Length > 0).ToArray()
                    : new string[0];
                if (expected.Length > 0) withMessages++;

                string[] warnings = diag.Messages.Where(m => m.Severity != ProfileSeverity.Info).Select(m => m.Text).ToArray();
                string[] infos = diag.Messages.Where(m => m.Severity == ProfileSeverity.Info).Select(m => m.Text).ToArray();
                string[] expectedWarnings = expected.Where(l => l.StartsWith("警告: ", StringComparison.Ordinal)).Select(l => l.Substring(4)).ToArray();
                string[] expectedInfos = expected.Where(l => l.StartsWith("情報: ", StringComparison.Ordinal)).Select(l => l.Substring(4)).ToArray();

                Assert.True(expectedWarnings.Length == warnings.Length,
                    $"文書の例の警告の数が違います (文書 {expectedWarnings.Length}、読んだとき {warnings.Length}):" + Environment.NewLine + text + Environment.NewLine + got);
                foreach (string line in expectedWarnings) Assert.True(warnings.Contains(line), "文書の警告が出ません: " + line + Environment.NewLine + got);
                foreach (string line in expectedInfos) Assert.True(infos.Contains(line), "文書の情報が出ません: " + line + Environment.NewLine + got);
            }
            // 例が見つからなくなったら (文書の形が変わったら)、この試験を直します。
            Assert.True(examples >= 12, $"Sun の章の例は {examples} 個しか見つかりませんでした。");
            Assert.True(withMessages >= 5, $"知らせを書いた例は {withMessages} 個しか見つかりませんでした。");
        }

        [Fact]
        public void KtkhExcerptMatchesTheSample()
        {
            // 15.11.2 の抜き出しの点と Line が、同梱の見本 (samples\BveShadow.Routes\KTKH_浅草線.txt) と同じであることを確かめます。
            string[] excerpt = CodeBlocks(Chapter()).First(b => IsExample(b) && b.Any(l => l.Contains("\"高砂\", \"金沢文庫\"")));
            string[] sample = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BveShadow.Routes", "KTKH_浅草線.txt"), Encoding.UTF8);
            string Strip(string line)
            {
                int comment = line.IndexOf("//", StringComparison.Ordinal);
                string body = comment >= 0 ? line.Substring(0, comment) : line;
                return string.Join(" ", body.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
            }
            var sampleStatements = new HashSet<string>(sample.Select(Strip));
            int checkedLines = 0;
            foreach (string line in excerpt)
            {
                string statement = Strip(line);
                if (!statement.StartsWith("Point", StringComparison.Ordinal) && !statement.StartsWith("Line", StringComparison.Ordinal)) continue;
                checkedLines++;
                Assert.True(sampleStatements.Contains(statement), "文書の KTKH の行が見本にありません: " + statement);
            }
            Assert.True(checkedLines >= 15, $"KTKH の抜き出しの行は {checkedLines} 個しかありませんでした。");
        }
    }
}
