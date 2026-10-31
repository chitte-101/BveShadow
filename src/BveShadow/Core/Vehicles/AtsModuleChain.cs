using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// ATS のモジュールの並びを作ります (車両の仕様 3.7)。Target の AtsModule と AtsModuleHash で比べるためです。
    /// 入口が DetailManager.dll なら同じフォルダーの detailmodules.txt の各行、keisei.dll / keisei_x64.dll なら keisei.txt の
    /// [DLL_HEAD] と [DLL_TAIL] の行と入口自身、それ以外は入口だけです。読めなければ入口だけにします。
    /// md5 も求めます (パス・更新日時・大きさが同じなら求め直しません)。どれも読み込み時にだけ使います。
    /// </summary>
    public static class AtsModuleChain
    {
        public const string DetailManagerName = "DetailManager.dll";
        public const string DetailModulesName = "detailmodules.txt";
        public const string KeiseiConfigName = "keisei.txt";

        private static readonly string[] KeiseiNames = { "keisei.dll", "keisei_x64.dll" };

        private sealed class HashEntry
        {
            public DateTime LastWrite;
            public long Length;
            public string Md5;
        }

        private static readonly Dictionary<string, HashEntry> HashCache = new Dictionary<string, HashEntry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 入口の DLL (整えたフルパス) からモジュールの並びを作ります。並びは整えたフルパスで、書いた順です。
        /// 設定のファイルが無いか読めなければ入口だけを返し、notes にそのことを書きます。
        /// </summary>
        public static List<string> Build(string entryPath, ICollection<string> notes)
        {
            var modules = new List<string>();
            if (string.IsNullOrWhiteSpace(entryPath)) return modules;
            string entry = PathPattern.Normalize(entryPath);
            string name = AtsModuleInfo.SafeFileName(entry);
            string directory = VehicleIdentity.DirectoryOf(entry);

            if (string.Equals(name, DetailManagerName, StringComparison.OrdinalIgnoreCase))
            {
                string list = FindFile(directory, DetailModulesName);
                if (list is null)
                {
                    notes?.Add($"{DetailManagerName} の {DetailModulesName} が {directory} に見つかりません。ATS のモジュールは入口だけにします。");
                    modules.Add(entry);
                    return modules;
                }
                string text = ReadText(list, notes);
                if (text is null)
                {
                    modules.Add(entry);
                    return modules;
                }
                modules.AddRange(ParseDetailModules(text, directory));
                if (modules.Count == 0)
                {
                    notes?.Add($"{list} にモジュールが書いてありません。ATS のモジュールは入口だけにします。");
                    modules.Add(entry);
                }
                return modules;
            }

            if (IsKeisei(name))
            {
                string config = FindFile(directory, KeiseiConfigName);
                string text = config is null ? null : ReadText(config, notes);
                if (text is null)
                {
                    if (config is null) notes?.Add($"{name} の {KeiseiConfigName} が {directory} に見つかりません。ATS のモジュールは入口だけにします。");
                    modules.Add(entry);
                    return modules;
                }
                return ParseKeisei(text, directory, entry);
            }

            modules.Add(entry);
            return modules;
        }

        /// <summary>keisei.dll か keisei_x64.dll かどうかです (大文字と小文字は区別しません)。</summary>
        public static bool IsKeisei(string fileName)
        {
            foreach (string keisei in KeiseiNames)
                if (string.Equals(keisei, fileName, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// detailmodules.txt の中身から並びを作ります。各行を、そのフォルダーからの相対パス (絶対パスも可) として読みます。
        /// 空の行と、行頭の ;・#・// のコメントの行は飛ばします。
        /// </summary>
        public static List<string> ParseDetailModules(string text, string directory)
        {
            var modules = new List<string>();
            foreach (string raw in SplitLines(text))
            {
                string line = raw.Trim();
                if (line.Length == 0 || IsCommentLine(line)) continue;
                modules.Add(Resolve(directory, line));
            }
            return modules;
        }

        /// <summary>
        /// keisei.txt の中身から並びを作ります: [DLL_HEAD] の行、入口自身、[DLL_TAIL] の行の順です。節は何度出てきてもよく、ほかの節 ([First] など) は読みません。
        /// 名前の後ろの「*」(都営5500 の keisei.txt の「TO5500.dll*」) は、ファイル名の一部ではないので外します。
        /// </summary>
        public static List<string> ParseKeisei(string text, string directory, string entryPath)
        {
            var head = new List<string>();
            var tail = new List<string>();
            List<string> current = null;
            foreach (string raw in SplitLines(text))
            {
                string line = raw.Trim().TrimStart('﻿');
                if (line.Length == 0 || IsCommentLine(line)) continue;
                if (line.StartsWith("[", StringComparison.Ordinal))
                {
                    int close = line.IndexOf(']');
                    string section = close < 0 ? line.Substring(1) : line.Substring(1, close - 1);
                    section = section.Trim();
                    if (string.Equals(section, "DLL_HEAD", StringComparison.OrdinalIgnoreCase)) current = head;
                    else if (string.Equals(section, "DLL_TAIL", StringComparison.OrdinalIgnoreCase)) current = tail;
                    else current = null;
                    continue;
                }
                if (current is null) continue;
                string module = line.TrimEnd('*').Trim();
                if (module.Length > 0) current.Add(Resolve(directory, module));
            }

            var modules = new List<string>(head.Count + tail.Count + 1);
            modules.AddRange(head);
            if (!string.IsNullOrWhiteSpace(entryPath)) modules.Add(PathPattern.Normalize(entryPath));
            modules.AddRange(tail);
            return modules;
        }

        /// <summary>
        /// ファイルの md5 (小文字の 16 進 32 桁) です。読めなければ null です。パス・更新日時・大きさが前と同じなら求め直しません。
        /// </summary>
        public static string ComputeMd5(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            DateTime lastWrite;
            long length;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return null;
                lastWrite = info.LastWriteTimeUtc;
                length = info.Length;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return null;
            }

            if (HashCache.TryGetValue(path, out HashEntry cached) && cached.LastWrite == lastWrite && cached.Length == length) return cached.Md5;

            string md5 = null;
            try
            {
                using (MD5 hasher = MD5.Create())
                using (FileStream stream = File.OpenRead(path))
                {
                    byte[] hash = hasher.ComputeHash(stream);
                    var text = new StringBuilder(hash.Length * 2);
                    foreach (byte b in hash) text.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                    md5 = text.ToString();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException
                || ex is InvalidOperationException || ex is CryptographicException)
            {
                // FIPS の設定で MD5 を使えない環境 (InvalidOperationException) も、読めないものとして扱います。
                md5 = null;
            }
            HashCache[path] = new HashEntry { LastWrite = lastWrite, Length = length, Md5 = md5 };
            return md5;
        }

        /// <summary>求めた md5 を忘れます (試験用)。</summary>
        public static void ClearCache() => HashCache.Clear();

        private static bool IsCommentLine(string line)
            => line.StartsWith(";", StringComparison.Ordinal) || line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith("//", StringComparison.Ordinal);

        private static string[] SplitLines(string text) => (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        private static string Resolve(string directory, string file)
        {
            try
            {
                string combined = directory is null || Path.IsPathRooted(file) ? file : Path.Combine(directory, file);
                return PathPattern.Normalize(combined);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return PathPattern.NormalizePattern(file);
            }
        }

        /// <summary>フォルダーの中の、その名前のファイルです (大文字と小文字は区別しません。DetailModules.txt もある)。無ければ null です。</summary>
        private static string FindFile(string directory, string name)
        {
            if (string.IsNullOrEmpty(directory)) return null;
            try
            {
                if (!Directory.Exists(directory)) return null;
                foreach (string path in Directory.GetFiles(directory))
                    if (string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase)) return path;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
            }
            return null;
        }

        /// <summary>設定のファイルを、ProfileText と同じ決まり (BOM → 厳密な UTF-8 → cp932) で読みます。読めなければ notes に書いて null を返します。</summary>
        private static string ReadText(string path, ICollection<string> notes)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                return ProfileText.Decode(bytes, path, out _, new ProfileDiagnostics());
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                notes?.Add($"{path} を読めませんでした: {ex.Message}。ATS のモジュールは入口だけにします。");
                return null;
            }
        }
    }
}
