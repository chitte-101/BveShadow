using System;
using System.IO;
using System.Text;

using BveShadow.Core.Profile;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>.x の材質の並び (仕様 7.2) を読む試験です。Fixtures/X の自作の短い .x を使います (中身は README.txt)。</summary>
    public class XMaterialTableTests : ProfileTestBase
    {
        private const string Header = "xof 0303txt 0032\n";

        /// <summary>テクスチャの名前だけを並べた、1 つの Mesh の .x を作ります (null はテクスチャ無し)。</summary>
        internal static string MakeX(params string[] textures)
        {
            var text = new StringBuilder(Header);
            text.Append("Mesh {\n 3;\n 0;0;0;,\n 1;0;0;,\n 0;1;0;;\n 1;\n 3;0,1,2;;\n MeshMaterialList {\n  ")
                .Append(textures.Length).Append(";\n  1;\n  0;;\n");
            foreach (string texture in textures)
            {
                text.Append("  Material {\n   1.0;1.0;1.0;1.0;;\n   0.0;\n   0.0;0.0;0.0;;\n   0.0;0.0;0.0;;\n");
                if (texture != null) text.Append("   TextureFilename { \"").Append(texture).Append("\"; }\n");
                text.Append("  }\n");
            }
            text.Append(" }\n}\n");
            return text.ToString();
        }

        private static XMaterialTable Parse(string text, string path = null)
        {
            Assert.True(XMaterialTable.TryParse(Encoding.UTF8.GetBytes(text), path, out XMaterialTable table, out string reason), reason);
            return table;
        }

        private static string ParseError(string text)
        {
            Assert.False(XMaterialTable.TryParse(Encoding.UTF8.GetBytes(text), null, out XMaterialTable table, out string reason));
            Assert.Null(table);
            Assert.False(string.IsNullOrEmpty(reason));
            return reason;
        }

        private static XMaterialTable ReadFixture(string name)
        {
            Assert.True(XMaterialTable.TryRead(FixturePath("X", name), out XMaterialTable table, out string reason), reason);
            return table;
        }

        [Fact]
        public void ReadsInlineMaterialsAndReferencesInFileOrder()
        {
            XMaterialTable table = ReadFixture("inline_and_reference.x");

            // トップレベルの LampMaterial は数えず、2 つの Mesh の MeshMaterialList の中の順に並べます。
            Assert.Equal(5, table.Count);
            Assert.Equal(new[] { "ton_3.dds", null, "light.dds", "lamp/light.dds", "light.dds" },
                new[] { table[0].TextureFile, table[1].TextureFile, table[2].TextureFile, table[3].TextureFile, table[4].TextureFile });
            for (int i = 0; i < table.Count; i++) Assert.Equal(i, table[i].Index);

            Assert.Equal(new[] { 0.8f, 0.7f, 0.6f, 1f }, table[0].Diffuse);
            Assert.Equal(5f, table[0].Power);
            Assert.Equal(new[] { 0.1f, 0.2f, 0.3f }, table[0].Specular);
            Assert.Equal(new[] { 0f, 0f, 0f }, table[0].Emissive);
            Assert.Equal(new[] { 1f, 1f, 1f }, table[1].Emissive);
            Assert.Equal(0.5f, table[3].Diffuse[3]);

            // 参照した材質は、参照した名前と、名前付きの Material の値を持ちます。
            Assert.Equal("LampMaterial", table[2].Name);
            Assert.Equal("LampMaterial", table[4].Name);
            Assert.Equal(new[] { 1f, 1f, 1f, 1f }, table[2].Diffuse);
            Assert.Null(table[0].Name);
            Assert.Equal(ProfileText.Utf8, table.EncodingName);
        }

        [Fact]
        public void MatchesTextureByFileNameOrPathSuffix()
        {
            XMaterialTable table = ReadFixture("inline_and_reference.x");

            Assert.Equal(new[] { 2, 3, 4 }, Matching(table, "light.dds"));
            Assert.Equal(new[] { 2, 3, 4 }, Matching(table, "LIGHT.DDS"));
            Assert.Equal(new[] { 0, 2, 3, 4 }, Matching(table, "*.dds"));
            Assert.Equal(new[] { 0 }, Matching(table, "ton_?.dds"));

            // \ (か /) を含むパターンは、.x のフォルダーから解決したパスの末尾と比べます。
            Assert.Equal(new[] { 3 }, Matching(table, @"lamp\light.dds"));
            Assert.Equal(new[] { 3 }, Matching(table, "lamp/light.dds"));
            Assert.Equal(new[] { 2, 4 }, Matching(table, @"X\light.dds"));
            Assert.Empty(Matching(table, @"other\light.dds"));

            // テクスチャの無い材質と範囲外の番号には当たりません。
            Assert.False(table.MatchesTexture(1, "*"));
            Assert.False(table.MatchesTexture(5, "*"));
            Assert.False(table.MatchesTexture(-1, "*"));
            Assert.False(table.MatchesTexture(0, ""));
        }

        private static int[] Matching(XMaterialTable table, string pattern)
        {
            var result = new System.Collections.Generic.List<int>();
            for (int i = 0; i < table.Count; i++) if (table.MatchesTexture(i, pattern)) result.Add(i);
            return result.ToArray();
        }

        [Fact]
        public void TexturePathIsResolvedFromXFolder()
        {
            XMaterialTable table = ReadFixture("inline_and_reference.x");
            string folder = Path.GetDirectoryName(FixturePath("X", "inline_and_reference.x"));
            Assert.Equal(Path.Combine(folder, "lamp", "light.dds"), table[3].TexturePath, ignoreCase: true);
            Assert.Null(table[1].TexturePath);
        }

        [Fact]
        public void ReadsShiftJisWithCrLf()
        {
            XMaterialTable table = ReadFixture("cp932_texture.x");
            Assert.Equal(ProfileText.ShiftJis, table.EncodingName);
            Assert.Equal(2, table.Count);
            Assert.Equal("壁.bmp", table[0].TextureFile);
            Assert.Equal("照明.dds", table[1].TextureFile);
            Assert.True(table.MatchesTexture(1, "照明.dds"));
            Assert.False(table.MatchesTexture(0, "照明.dds"));
        }

        [Fact]
        public void AcceptsUtf8BomBeforeHeader()
        {
            // 路線のデータには、UTF-8 の BOM の後ろにヘッダーを書いた .x もあります。
            byte[] body = Encoding.UTF8.GetBytes(MakeX("a.bmp", "照明.dds"));
            var bytes = new byte[body.Length + 3];
            bytes[0] = 0xEF;
            bytes[1] = 0xBB;
            bytes[2] = 0xBF;
            Array.Copy(body, 0, bytes, 3, body.Length);

            Assert.True(XMaterialTable.TryParse(bytes, null, out XMaterialTable table, out string reason), reason);
            Assert.Equal(ProfileText.Utf8Bom, table.EncodingName);
            Assert.Equal(2, table.Count);
            Assert.Equal("照明.dds", table[1].TextureFile);

            bytes[3 + 8] = (byte)'b';
            bytes[3 + 9] = (byte)'i';
            bytes[3 + 10] = (byte)'n';
            Assert.False(XMaterialTable.TryParse(bytes, null, out table, out reason));
            Assert.Contains("バイナリ形式", reason);
        }

        [Fact]
        public void RejectsBinaryAndCompressedFormats()
        {
            Assert.False(XMaterialTable.TryRead(FixturePath("X", "binary_header.x"), out XMaterialTable table, out string reason));
            Assert.Null(table);
            Assert.Contains("バイナリ形式", reason);

            Assert.Contains("圧縮形式", ParseError("xof 0303tzip0032\nxxxx"));
            Assert.Contains("圧縮形式", ParseError("xof 0303bzip0032\nxxxx"));
            Assert.Contains("xof のヘッダーではない", ParseError("Mesh { }"));
            Assert.Contains("知らない形式", ParseError("xof 0303abc 0032\n"));
        }

        [Fact]
        public void MissingFileGivesReason()
        {
            Assert.False(XMaterialTable.TryRead(FixturePath("X", "no_such_file.x"), out XMaterialTable table, out string reason));
            Assert.Null(table);
            Assert.Contains("見つかりません", reason);
            Assert.False(XMaterialTable.TryRead("  ", out table, out reason));
        }

        [Fact]
        public void SkipsTemplatesCommentsAndFrames()
        {
            XMaterialTable table = Parse(Header +
                "// コメント { の中の括弧は数えません\n" +
                "# これもコメント }\n" +
                "template Material { <3d82ab4d-62da-11cf-ab39-0020af71e433> ColorRGBA faceColor; FLOAT power; [...] }\n" +
                "Header { 1; 0; 1; }\n" +
                "Frame Root {\n" +
                " FrameTransformMatrix { 1.0,0.0,0.0,0.0,0.0,1.0,0.0,0.0,0.0,0.0,1.0,0.0,0.0,0.0,0.0,1.0;; }\n" +
                " Frame Child {\n" +
                "  Mesh M1 { 3; 0;0;0;, 1;0;0;, 0;1;0;; 1; 3;0,1,2;;\n" +
                "   MeshNormals { 1; 0;0;1;; 1; 3;0,0,0;; }\n" +
                "   MeshMaterialList { 2; 1; 0;;\n" +
                "    Material Named1 { 1;0;0;1;; 3; 0;0;0;; 0;0;0;; TextureFilename { \"a.bmp\"; } }\n" +
                "    Material { 0;1;0;1;; 0; 0;0;0;; 0;0;0;; }\n" +
                "   }\n" +
                "  }\n" +
                " }\n" +
                " Mesh M2 { 3; 0;0;0;, 1;0;0;, 0;1;0;; 1; 3;0,1,2;;\n" +
                "  MeshMaterialList { 1; 1; 0;; { Named1 } }\n" +
                " }\n" +
                "}\n");

            Assert.Equal(3, table.Count);
            Assert.Equal("a.bmp", table[0].TextureFile);
            Assert.Equal("Named1", table[0].Name);
            Assert.Null(table[1].TextureFile);
            Assert.Equal(new[] { 0f, 1f, 0f, 1f }, table[1].Diffuse);
            Assert.Equal("a.bmp", table[2].TextureFile);
            Assert.Equal(3f, table[2].Power);
        }

        [Fact]
        public void ReferenceWithGuidAndForwardDefinition()
        {
            // 参照の後ろに GUID を書いた形と、参照より後に書いた名前付きの Material です。
            XMaterialTable table = Parse(Header +
                "Mesh { 3; 0;0;0;, 1;0;0;, 0;1;0;; 1; 3;0,1,2;;\n" +
                " MeshMaterialList { 2; 1; 0;; { Later <3d82ab4d-62da-11cf-ab39-0020af71e433> } {Later} }\n" +
                "}\n" +
                "Material Later { 1;1;1;1;; 0; 0;0;0;; 0;0;0;; TextureFilename { \"later.png\"; } }\n");
            Assert.Equal(2, table.Count);
            Assert.Equal("later.png", table[0].TextureFile);
            Assert.Equal("later.png", table[1].TextureFile);
        }

        [Fact]
        public void BrokenFilesGiveReasons()
        {
            Assert.Contains("見つからない", ParseError(Header + "Mesh { MeshMaterialList { 1; 1; 0;; { Nothing } } }\n"));
            Assert.Contains("名前の無い材質の参照", ParseError(Header + "Mesh { MeshMaterialList { 1; 1; 0;; { <3d82ab4d-62da-11cf-ab39-0020af71e433> } } }\n"));
            Assert.Contains("値が足りません", ParseError(Header + "Mesh { MeshMaterialList { 1; 1; 0;; Material { 1;1;1;1;; 0; } } }\n"));
            Assert.Contains("「}」", ParseError(Header + "Mesh { MeshMaterialList { 1; 1; 0;;\n"));
            Assert.Contains("閉じていません", ParseError(Header + "Mesh { MeshMaterialList { 1; 1; 0;; Material { 1;1;1;1;; 0; 0;0;0;; 0;0;0;; TextureFilename { \"a.bmp; } } } }\n"));
        }

        [Fact]
        public void EmptyMeshListGivesEmptyTable()
        {
            XMaterialTable table = Parse(Header + "Material Lonely { 1;1;1;1;; 0; 0;0;0;; 0;0;0;; }\n");
            Assert.Equal(0, table.Count);
        }

        [Fact]
        public void GeneratedFilesKeepTextureOrder()
        {
            // 浅草線のトンネル灯 (light.dds) は、.x ごとに番号が違っても同じ書き方で当たります (仕様 7.2)。
            XMaterialTable ton = Parse(MakeX("ton_3.dds", "tonyane3.dds", "ton_1_2.dds", "stawall_1_2.dds", "stawall_1_2.dds", "stawall_1_2.dds",
                "stawall_1_2.dds", "ton_3.dds", "tonyane_2.dds", "light.dds", "light.dds", "light.dds", "stawall_1_3.dds", "stawall_1_4.dds"));
            Assert.Equal(14, ton.Count);
            Assert.Equal(new[] { 9, 10, 11 }, Matching(ton, "light.dds"));
        }

        [Fact]
        public void CheckAgainstBveMaterials()
        {
            XMaterialTable table = ReadFixture("inline_and_reference.x");

            Assert.True(table.CheckAgainst(5, null));
            Assert.True(table.CheckAgainst(5, new[] { true, false, true, true, true }));

            // .x にテクスチャがあっても BVE が貼っていない (ファイルが無い) のは、並びの誤りとみなしません。
            Assert.True(table.CheckAgainst(5, new[] { false, false, false, false, false }));

            Assert.False(table.CheckAgainst(4, null, out string reason));
            Assert.Contains(".x は 5 個、BVE は 4 個", reason);

            // BVE がテクスチャを貼った材質に、.x のテクスチャが無ければ並びが違います。
            Assert.False(table.CheckAgainst(5, new[] { true, true, true, true, true }, out reason));
            Assert.Contains("材質 1", reason);
        }

        [Fact]
        public void TryReadCachesByPathAndTimestamp()
        {
            string folder = Path.Combine(Path.GetTempPath(), "BveShadowTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string path = Path.Combine(folder, "cache.x");
                File.WriteAllText(path, MakeX("a.bmp"));
                Assert.True(XMaterialTable.TryRead(path, out XMaterialTable first, out string reason), reason);
                Assert.True(XMaterialTable.TryRead(path, out XMaterialTable again, out reason), reason);
                Assert.Same(first, again);

                // 書き換えて更新日時が変われば読み直します。
                File.WriteAllText(path, MakeX("a.bmp", "b.bmp"));
                File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(5));
                Assert.True(XMaterialTable.TryRead(path, out XMaterialTable changed, out reason), reason);
                Assert.NotSame(first, changed);
                Assert.Equal(2, changed.Count);

                // 読めなかった理由も覚えます。
                File.WriteAllBytes(path, Encoding.ASCII.GetBytes("xof 0303bin 0032......"));
                File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(10));
                Assert.False(XMaterialTable.TryRead(path, out XMaterialTable binary, out reason));
                Assert.Contains("バイナリ形式", reason);
                Assert.False(XMaterialTable.TryRead(path, out binary, out reason));
                Assert.Contains("バイナリ形式", reason);
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
