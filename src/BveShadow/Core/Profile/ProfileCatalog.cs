using System;
using System.Collections.Generic;
using System.IO;

namespace BveShadow.Core.Profile
{
    /// <summary>見つけた路線の指定のファイルの 1 つです (パスと層)。</summary>
    public sealed class ProfileFileRef
    {
        public ProfileFileRef(string path, ProfileLayer layer)
        {
            Path = path;
            Layer = layer;
        }

        public string Path { get; }
        public ProfileLayer Layer { get; }

        public override string ToString() => $"{Path} ({Layer})";
    }

    /// <summary>
    /// 路線の指定のファイルを探して読みます (仕様 1.1、1.3)。シナリオを開くたび (ScenarioCreated) に使います。
    /// 読んだファイルは、パス・更新日時・大きさが前と同じなら読み直さず、そのとき出た知らせもそのまま返します。
    /// </summary>
    public static class ProfileCatalog
    {
        /// <summary>L1 (路線の作者) のファイル名です。続いて BveShadow.*.txt を名前の順に読みます。</summary>
        public const string AuthorFileName = "BveShadow.txt";

        /// <summary>L2 (配布) のファイルを置くフォルダーの名前です (&lt;拡張&gt; の下)。</summary>
        public const string DistributionFolderName = "BveShadow.Routes";

        /// <summary>L4 (利用者) のファイル名です (&lt;拡張&gt; の下)。</summary>
        public const string UserFileName = "BveShadow.user.txt";

        /// <summary>
        /// 車両の指定 (車両の仕様 3.1 の V1) のファイル名です。車両ファイルのフォルダーに置き、続いて BveShadow.Vehicle.*.txt を読みます。
        /// マップと同じフォルダーにあっても、路線の指定としては読みません。
        /// </summary>
        public const string VehicleFileName = "BveShadow.Vehicle.txt";

        private sealed class CacheEntry
        {
            public DateTime LastWrite;
            public long Length;
            public RouteProfileFile File;
            public ProfileMessage[] Messages;
        }

        private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 読み込んだマップと拡張機能のフォルダーから、路線の指定のファイルを層の順 (L1 → L2 → L4) に探します。
        /// routeProfileMode は ini の RouteProfile です (on: すべて、user: BveShadow.user.txt だけ、off: 探さない)。
        /// rules.txt (L3) はこの書式ではないので、ここでは探しません。探せなかったフォルダーは notes に書きます。
        /// </summary>
        public static List<ProfileFileRef> FindFiles(string mapPath, string extensionDirectory, string routeProfileMode, ICollection<string> notes)
        {
            var found = new List<ProfileFileRef>();
            string mode = (routeProfileMode ?? "on").Trim().ToLowerInvariant();
            if (mode == "off") return found;

            if (mode != "user")
            {
                string mapDirectory = DirectoryOf(mapPath);
                if (mapDirectory != null) AddAuthorFiles(mapDirectory, found, notes);
                if (!string.IsNullOrEmpty(extensionDirectory))
                    AddDistributionFiles(Path.Combine(extensionDirectory, DistributionFolderName), found, notes);
            }

            if (!string.IsNullOrEmpty(extensionDirectory))
            {
                string user = Path.Combine(extensionDirectory, UserFileName);
                if (SafeExists(user)) found.Add(new ProfileFileRef(user, ProfileLayer.L4User));
            }
            return found;
        }

        /// <summary>
        /// 車両の指定のファイル名 (BveShadow.Vehicle.txt と BveShadow.Vehicle.*.txt) かどうかです。大文字と小文字は区別しません。
        /// マップと車両が同じフォルダーにあるパックで、車両の指定を路線の指定として読まないために使います (車両の仕様 3.5)。
        /// </summary>
        public static bool IsVehicleFileName(string name)
            => name != null
                && name.StartsWith("BveShadow.Vehicle.", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

        /// <summary>マップのフォルダーの BveShadow.txt と、BveShadow.*.txt (名前の順) です。車両の指定 (BveShadow.Vehicle*.txt) は除きます。</summary>
        private static void AddAuthorFiles(string directory, List<ProfileFileRef> found, ICollection<string> notes)
        {
            string main = Path.Combine(directory, AuthorFileName);
            if (SafeExists(main)) found.Add(new ProfileFileRef(main, ProfileLayer.L1Author));

            var others = new List<string>();
            try
            {
                if (!Directory.Exists(directory)) return;
                // Windows のワイルドカードは 8.3 形式の名前にも当たるので、*.txt を集めてから名前を自分で比べます。
                foreach (string path in Directory.GetFiles(directory, "*.txt", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(path);
                    if (name.Length > "BveShadow..txt".Length
                        && name.StartsWith("BveShadow.", StringComparison.OrdinalIgnoreCase)
                        && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                        && !name.Equals(AuthorFileName, StringComparison.OrdinalIgnoreCase)
                        && !IsVehicleFileName(name))
                        others.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                notes?.Add($"マップのフォルダー ({directory}) を探せませんでした: {ex.Message}");
                return;
            }
            others.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a), Path.GetFileName(b)));
            foreach (string path in others) found.Add(new ProfileFileRef(path, ProfileLayer.L1Author));
        }

        /// <summary>BveShadow.Routes の下の *.txt です (下のフォルダーも探し、相対パスの順)。</summary>
        private static void AddDistributionFiles(string root, List<ProfileFileRef> found, ICollection<string> notes)
        {
            var files = new List<string>();
            try
            {
                if (!Directory.Exists(root)) return;
                foreach (string path in Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories))
                    if (path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) files.Add(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                notes?.Add($"{DistributionFolderName} ({root}) を探せませんでした: {ex.Message}");
                return;
            }
            int prefix = root.TrimEnd('\\', '/').Length + 1;
            files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(Relative(a, prefix), Relative(b, prefix)));
            foreach (string path in files) found.Add(new ProfileFileRef(path, ProfileLayer.L2Distribution));
        }

        private static string Relative(string path, int prefix) => path.Length > prefix ? path.Substring(prefix) : path;

        /// <summary>
        /// ファイルを読んで (文字コードの判定 → 字句 → 構文 → 意味) 路線の指定を返します。致命的なエラーか読めないときは null です。
        /// 車両の指定 (PluginType = Vehicle) だったときも null で、messages にはそのことを知らせる情報が入ります (致命的なエラーにはしません)。
        /// messages には、このファイルについての知らせを返します (読み直さなかったときは、前に読んだときの知らせです)。
        /// </summary>
        public static RouteProfileFile Load(string path, ProfileLayer layer, out IReadOnlyList<ProfileMessage> messages)
        {
            DateTime lastWrite;
            long length;
            try
            {
                var info = new FileInfo(path);
                lastWrite = info.LastWriteTimeUtc;
                length = info.Length;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                messages = new[] { new ProfileMessage(ProfileSeverity.Fatal, path, 0, 0, "ファイルを読めませんでした: " + ex.Message, null) };
                return null;
            }

            string key = CacheKey(layer, ProfileSyntax.Route, path);
            if (Cache.TryGetValue(key, out CacheEntry cached) && cached.LastWrite == lastWrite && cached.Length == length)
            {
                messages = cached.Messages;
                return cached.File;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                messages = new[] { new ProfileMessage(ProfileSeverity.Fatal, path, 0, 0, "ファイルを読めませんでした: " + ex.Message, null) };
                return null;
            }

            var diag = new ProfileDiagnostics();
            RouteProfileFile file = ProfileCompiler.Load(bytes, path, layer, diag);
            var list = new ProfileMessage[diag.Messages.Count];
            for (int i = 0; i < list.Length; i++) list[i] = diag.Messages[i];
            Cache[key] = new CacheEntry { LastWrite = lastWrite, Length = length, File = file, Messages = list };
            messages = list;
            return file;
        }

        /// <summary>
        /// 読み直さないための鍵です。BveShadow.user.txt は路線の段 (Route) と車両の段 (Vehicle) が別の読み方でそれぞれ読むので、
        /// 層とパスに読み方も入れます (車両の仕様 4.1)。
        /// </summary>
        private static string CacheKey(ProfileLayer layer, ProfileSyntax syntax, string path) => layer + "|" + syntax + "|" + path;

        /// <summary>読んだファイルを忘れます (試験用)。</summary>
        public static void ClearCache() => Cache.Clear();

        /// <summary>置き場所の名前です (ログに出すため)。</summary>
        public static string PlaceName(ProfileLayer layer)
        {
            switch (layer)
            {
                case ProfileLayer.L1Author: return "マップのフォルダー";
                case ProfileLayer.L2Distribution: return DistributionFolderName;
                case ProfileLayer.L3Rules: return "BveShadow.rules.txt";
                default: return UserFileName;
            }
        }

        /// <summary>層の短い名前です (L1〜L4)。</summary>
        public static string LayerName(ProfileLayer layer)
        {
            switch (layer)
            {
                case ProfileLayer.L1Author: return "L1";
                case ProfileLayer.L2Distribution: return "L2";
                case ProfileLayer.L3Rules: return "L3";
                default: return "L4";
            }
        }

        private static string DirectoryOf(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                return Path.GetDirectoryName(path.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException || ex is PathTooLongException)
            {
                return null;
            }
        }

        private static bool SafeExists(string path)
        {
            try
            {
                return File.Exists(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                return false;
            }
        }
    }
}
