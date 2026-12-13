using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace BveShadow.Core.Vehicles
{
    /// <summary>BveShadow.dll に入れた車両の灯火のプリセットの 1 つです (ファイルの名前と中身)。</summary>
    public sealed class BuiltInPreset
    {
        public BuiltInPreset(string fileName, byte[] bytes)
        {
            FileName = fileName;
            Bytes = bytes ?? new byte[0];
            Sha256 = BuiltInPresets.HashOf(Bytes);
            ContentHash = BuiltInPresets.ContentHashOf(Bytes);
        }

        /// <summary>改行を LF にそろえた中身の SHA-256 です (CRLF で取り出したコピーとも同じになります)。</summary>
        public string ContentHash { get; }

        /// <summary>ファイルの名前です (C-ATS.txt など)。</summary>
        public string FileName { get; }

        /// <summary>ファイルの中身です (samples\BveShadow.Vehicles\Presets のファイルのとおり。BOM も含みます)。</summary>
        public byte[] Bytes { get; }

        /// <summary>中身の SHA-256 (小文字の 16 進) です。</summary>
        public string Sha256 { get; }

        public override string ToString() => FileName;
    }

    /// <summary>
    /// BveShadow.dll に入れた車両の灯火のプリセット (V0) です (dropin-and-merge A3)。
    /// もとは samples\BveShadow.Vehicles\Presets\*.txt で、ビルドのときに埋め込みます。
    /// &lt;拡張&gt;\BveShadow.Vehicles\Presets に同じ名前のファイルがあればそちらを使い、空のファイルならそのプリセットを使いません (VehicleCatalog)。
    /// </summary>
    public static class BuiltInPresets
    {
        /// <summary>埋め込んだプリセットの名前の頭です。</summary>
        public const string ResourcePrefix = "BveShadow.Vehicles.Presets.";

        private static readonly object Gate = new object();
        private static IReadOnlyList<BuiltInPreset> embedded;

        /// <summary>Core をコンパイルしたアセンブリ (プラグイン、RouteProfileCheck、試験) に埋め込んだプリセットです。無ければ空です。</summary>
        public static IReadOnlyList<BuiltInPreset> Embedded
        {
            get
            {
                lock (Gate)
                {
                    if (embedded is null) embedded = FromAssembly(typeof(BuiltInPresets).Assembly);
                    return embedded;
                }
            }
        }

        /// <summary>アセンブリに埋め込んだプリセット (*.txt だけ) を、ファイルの名前の順 (大文字と小文字を区別しない) で返します。</summary>
        public static IReadOnlyList<BuiltInPreset> FromAssembly(Assembly assembly)
        {
            var list = new List<BuiltInPreset>();
            if (assembly is null) return list;
            foreach (string resource in assembly.GetManifestResourceNames())
            {
                if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;
                if (!resource.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                string name = resource.Substring(ResourcePrefix.Length);
                if (name.Length <= ".txt".Length) continue;
                using (Stream stream = assembly.GetManifestResourceStream(resource))
                {
                    if (stream is null) continue;
                    using (var memory = new MemoryStream())
                    {
                        stream.CopyTo(memory);
                        list.Add(new BuiltInPreset(name, memory.ToArray()));
                    }
                }
            }
            list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FileName, b.FileName));
            return list;
        }

        /// <summary>
        /// これまでに配ったプリセットの中身の SHA-256 (ContentHashOf) です。今の版も入れます。
        /// プリセットを直したら、新しい版の値を足してください (古い値は消しません)。
        /// 前の版のコピーが &lt;拡張&gt;\BveShadow.Vehicles\Presets に残っていても、BveShadow.dll の新しいほうを使えるようにするためです。
        /// </summary>
        private static readonly Dictionary<string, string[]> ShippedContentHashes = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["C-ATS.txt"] = new[]
            {
                "6d213bf41bf9c4129483a01996e24707f1f87ffc22a2e210ee7478a44755aacf", // 8e0031a (車両の灯火の最初の版)
                "53a962e87197e04a3d344c23d7bb1f7926c8a943d855881616ad1020dcb6f930", // cf7e5b4 (BveShadow.dll に入れたときの説明)
            },
            ["keisei.txt"] = new[]
            {
                "95cc5b955c6843dbd477a309769dd96d5dbb15e5295e589a0a5768686ceb6985", // 8e0031a
                "f19295d80a2bee8adb9af50e030cdb7ec2cac1009fe6dfbe3869cede462bdc8b", // cf7e5b4
            },
        };

        /// <summary>そのプリセットの、これまでに配った版の中身の SHA-256 です (古い順)。無ければ空です。</summary>
        public static IReadOnlyList<string> ShippedVersionsOf(string fileName)
        {
            if (fileName != null && ShippedContentHashes.TryGetValue(fileName, out string[] hashes)) return hashes;
            return new string[0];
        }

        /// <summary>中身 (contentHash は ContentHashOf の値) が、そのプリセットのこれまでに配ったどれかの版と同じかを返します。</summary>
        public static bool IsShippedVersion(string fileName, string contentHash)
        {
            if (contentHash is null) return false;
            foreach (string hash in ShippedVersionsOf(fileName))
                if (string.Equals(hash, contentHash, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// 改行の CRLF を LF にそろえてから SHA-256 を返します (BOM はそのままです)。
        /// git の取り出し方で改行が変わっても、同じ中身なら同じ値になります。
        /// </summary>
        public static string ContentHashOf(byte[] bytes)
        {
            if (bytes is null) return HashOf(null);
            int crlf = 0;
            for (int i = 0; i + 1 < bytes.Length; i++)
                if (bytes[i] == 0x0D && bytes[i + 1] == 0x0A) crlf++;
            if (crlf == 0) return HashOf(bytes);
            var normalized = new byte[bytes.Length - crlf];
            int n = 0;
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] == 0x0D && i + 1 < bytes.Length && bytes[i + 1] == 0x0A) continue;
                normalized[n++] = bytes[i];
            }
            return HashOf(normalized);
        }

        /// <summary>SHA-256 を小文字の 16 進で返します。</summary>
        public static string HashOf(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes ?? new byte[0]);
                var text = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) text.Append(b.ToString("x2"));
                return text.ToString();
            }
        }

        /// <summary>
        /// 中身が空か (0 バイト、または BOM と空白だけ) を返します。同じ名前のプリセットを使わないしるしです。
        /// UTF-8・UTF-16 の BOM と、空白・タブ・改行 (UTF-16 のときの 0 も) を空と見ます。
        /// </summary>
        public static bool IsBlank(byte[] bytes)
        {
            if (bytes is null) return true;
            int start = 0;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) start = 3;
            else if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF))) start = 2;
            bool utf16 = start == 2;
            for (int i = start; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                if (b == 0x20 || b == 0x09 || b == 0x0D || b == 0x0A) continue;
                if (utf16 && b == 0x00) continue;
                return false;
            }
            return true;
        }
    }
}
