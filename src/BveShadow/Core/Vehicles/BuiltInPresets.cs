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
        }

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
