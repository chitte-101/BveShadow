using System;
using System.Collections.Generic;
using System.IO;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>見つけた車両の指定のファイルの 1 つです (パスと層。BveShadow.dll に入れたプリセットなら、その中身も)。</summary>
    public sealed class VehicleFileRef
    {
        public VehicleFileRef(string path, VehicleLayer layer)
        {
            Path = path;
            Layer = layer;
        }

        /// <summary>BveShadow.dll に入れたプリセットです (層は V0)。path は &lt;拡張&gt;\BveShadow.Vehicles\Presets\&lt;名前&gt; で、ファイルは無くてかまいません。</summary>
        public VehicleFileRef(string path, BuiltInPreset builtIn)
        {
            Path = path;
            Layer = VehicleLayer.V0Preset;
            BuiltIn = builtIn;
        }

        public string Path { get; }
        public VehicleLayer Layer { get; }

        /// <summary>BveShadow.dll に入れたプリセットならその中身、ディスクのファイルなら null です。</summary>
        public BuiltInPreset BuiltIn { get; }

        public override string ToString() => $"{Path} ({VehicleProfileCompiler.LayerName(Layer)})";
    }

    /// <summary>
    /// 車両の指定のファイルを探して読みます (車両の仕様 3.1)。シナリオを開くたび (ScenarioCreated) に使います。
    /// 読んだファイルは、パス・更新日時・大きさが前と同じなら読み直さず、そのとき出た知らせもそのまま返します (路線の ProfileCatalog と同じ決まり)。
    /// 探すのは車両ファイルのフォルダーとその 1 つ上、&lt;拡張&gt;\BveShadow.Vehicles と BveShadow.user.txt だけです。
    /// パネル・ATS・シナリオのフォルダーは探しません。
    /// </summary>
    public static class VehicleCatalog
    {
        /// <summary>V0 (プリセット) と V2 (配布) のファイルを置くフォルダーの名前です (&lt;拡張&gt; の下)。</summary>
        public const string DistributionFolderName = "BveShadow.Vehicles";

        /// <summary>V0 (プリセット) のファイルを置くフォルダーの名前です (BveShadow.Vehicles の下)。V2 の探し方では除きます。</summary>
        public const string PresetFolderName = "Presets";

        private sealed class CacheEntry
        {
            public DateTime LastWrite;
            public long Length;
            public VehicleProfileFile File;
            public ProfileMessage[] Messages;
        }

        private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 車両の指定のファイルを層の順 (V0 → V1 の 1 つ上 → V1 → V2 → V4) に探します。層の中はファイルの順です。
        /// vehicleProfileMode は ini の VehicleProfile です (on: すべて、user: BveShadow.user.txt だけ、off: 探さない)。
        /// 車両ファイルのパスが分からなければ V1 は探しません。探せなかったフォルダーは notes に書きます。
        /// </summary>
        public static List<VehicleFileRef> FindFiles(VehicleIdentity identity, string extensionDirectory, string vehicleProfileMode, ICollection<string> notes)
            => FindFiles(identity, extensionDirectory, vehicleProfileMode, notes, null);

        /// <summary>
        /// 上と同じですが、V0 に BveShadow.dll に入れたプリセット (builtIns) も入れます (dropin-and-merge A3)。
        /// &lt;拡張&gt;\BveShadow.Vehicles\Presets に同じ名前 (大文字と小文字を区別しない) のファイルがあればそちらを使い、
        /// そのファイルが空 (0 バイト、または BOM と空白だけ) ならそのプリセットを使いません。どちらも notes に書きます。
        /// V0 はファイルの名前の順です (ディスクのファイルと入れたプリセットを合わせて並べます)。
        /// </summary>
        public static List<VehicleFileRef> FindFiles(VehicleIdentity identity, string extensionDirectory, string vehicleProfileMode, ICollection<string> notes, IReadOnlyList<BuiltInPreset> builtIns)
        {
            var found = new List<VehicleFileRef>();
            string mode = (vehicleProfileMode ?? "on").Trim().ToLowerInvariant();
            if (mode == "off") return found;

            if (mode != "user")
            {
                AddPresetFiles(extensionDirectory, builtIns, found, notes);

                string vehicleDirectory = VehicleIdentity.DirectoryOf(identity?.VehiclePath);
                if (vehicleDirectory != null)
                {
                    string parent = VehicleIdentity.DirectoryOf(vehicleDirectory);
                    if (parent != null && !SamePath(parent, vehicleDirectory)) AddAuthorFiles(parent, VehicleLayer.V1Parent, found, notes);
                    AddAuthorFiles(vehicleDirectory, VehicleLayer.V1Author, found, notes);
                }
                else
                {
                    notes?.Add("車両ファイルのパスが分からないので、車両のフォルダーの BveShadow.Vehicle.txt は探しません。");
                }

                if (!string.IsNullOrEmpty(extensionDirectory))
                    AddDistributionFiles(Path.Combine(extensionDirectory, DistributionFolderName), found, notes);
            }

            if (!string.IsNullOrEmpty(extensionDirectory))
            {
                string user = Path.Combine(extensionDirectory, ProfileCatalog.UserFileName);
                if (SafeExists(user)) found.Add(new VehicleFileRef(user, VehicleLayer.V4User));
            }
            return found;
        }

        /// <summary>
        /// V0 です。BveShadow.Vehicles\Presets の *.txt (下のフォルダーは探しません) と、BveShadow.dll に入れたプリセットを、ファイルの名前の順に並べます。
        /// 同じ名前のファイルがあれば入れたプリセットの代わりにそれを使い、空のファイルならどちらも使いません。
        /// </summary>
        private static void AddPresetFiles(string extensionDirectory, IReadOnlyList<BuiltInPreset> builtIns, List<VehicleFileRef> found, ICollection<string> notes)
        {
            bool hasExtension = !string.IsNullOrEmpty(extensionDirectory);
            string directory = hasExtension
                ? Path.Combine(extensionDirectory, DistributionFolderName, PresetFolderName)
                : Path.Combine(DistributionFolderName, PresetFolderName);

            var files = new List<string>();
            if (hasExtension)
            {
                try
                {
                    if (Directory.Exists(directory))
                    {
                        foreach (string path in Directory.GetFiles(directory, "*.txt", SearchOption.TopDirectoryOnly))
                            if (path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) files.Add(path);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    notes?.Add($"プリセットのフォルダー ({directory}) を探せませんでした: {ex.Message}");
                    files.Clear();
                }
            }

            var refs = new List<VehicleFileRef>();
            var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (builtIns != null)
            {
                foreach (BuiltInPreset preset in builtIns)
                {
                    if (preset is null || string.IsNullOrEmpty(preset.FileName) || !handled.Add(preset.FileName)) continue;
                    string disk = null;
                    foreach (string path in files)
                    {
                        if (string.Equals(Path.GetFileName(path), preset.FileName, StringComparison.OrdinalIgnoreCase))
                        {
                            disk = path;
                            break;
                        }
                    }
                    VehicleFileRef chosen = disk is null
                        ? new VehicleFileRef(Path.Combine(directory, preset.FileName), preset)
                        : ChoosePreset(preset, Path.Combine(directory, preset.FileName), disk, PresetFolderName + "\\" + Path.GetFileName(disk), notes);
                    if (chosen != null) refs.Add(chosen);
                }
            }
            foreach (string path in files)
                if (!handled.Contains(Path.GetFileName(path))) refs.Add(new VehicleFileRef(path, VehicleLayer.V0Preset));

            SortByName(refs);
            found.AddRange(refs);
        }

        private static void SortByName(List<VehicleFileRef> refs)
            => refs.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a.Path), Path.GetFileName(b.Path)));

        /// <summary>
        /// 入れたプリセットと同じ名前のファイル (disk) があるときに、どちらを使うかを決めます。null はどちらも使わないことです。
        /// 空のファイルならプリセットを使いません。中身 (改行の違いは見ません) が今の版か前の版の同梱のプリセットと同じなら、
        /// BveShadow.dll に入っているほうを使います (前の版のコピーが残っていても、直したプリセットが効くように)。ほかは disk を使います。
        /// </summary>
        private static VehicleFileRef ChoosePreset(BuiltInPreset preset, string builtInPath, string disk, string shown, ICollection<string> notes)
        {
            byte[] bytes = null;
            try
            {
                bytes = File.ReadAllBytes(disk);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                // 読めないファイルも、同梱の代わりに置いたものとして扱います (読むときに「ファイルを読めませんでした」と知らせます)。
            }
            if (bytes != null && BuiltInPresets.IsBlank(bytes))
            {
                notes?.Add($"{shown} が空なので、同梱のプリセット {preset.FileName} を使いません。");
                return null;
            }
            if (bytes != null)
            {
                string content = BuiltInPresets.ContentHashOf(bytes);
                if (string.Equals(content, preset.ContentHash, StringComparison.Ordinal))
                {
                    notes?.Add($"{shown} は同梱のプリセット {preset.FileName} と同じ中身なので、BveShadow.dll に入っているほうを使います。");
                    return new VehicleFileRef(builtInPath, preset);
                }
                if (BuiltInPresets.IsShippedVersion(preset.FileName, content))
                {
                    notes?.Add($"{shown} は前の版の同梱のプリセットなので、BveShadow.dll に入っている新しい {preset.FileName} を使います。");
                    return new VehicleFileRef(builtInPath, preset);
                }
            }
            notes?.Add($"同梱のプリセット {preset.FileName} の代わりに {shown} を使います。");
            return new VehicleFileRef(disk, VehicleLayer.V0Preset);
        }

        /// <summary>
        /// FindFiles の結果 (found) に、Presets のファイルとして path を足します (RouteProfileCheck の --vehicle-profile)。
        /// &lt;拡張&gt;\BveShadow.Vehicles\Presets に置いたときと同じく、同じ名前 (大文字と小文字を区別しない) の V0 を置き換えます。
        /// 入れたプリセット (builtIns) と同じ名前なら、空のファイルはそのプリセットを使わないしるしで、同梱と同じ中身なら同梱を使います。
        /// V0 はファイルの名前の順に並べ直します。
        /// </summary>
        public static void AddPresetFile(List<VehicleFileRef> found, string path, IReadOnlyList<BuiltInPreset> builtIns, ICollection<string> notes)
        {
            if (found is null || string.IsNullOrEmpty(path)) return;
            string name = Path.GetFileName(path);
            // V0 は FindFiles の結果の初めにまとまっています。いったん外して、並べ直してから初めに戻します。
            var presets = new List<VehicleFileRef>();
            string builtInPath = null;
            for (int i = found.Count - 1; i >= 0; i--)
            {
                VehicleFileRef existing = found[i];
                if (existing.Layer != VehicleLayer.V0Preset) continue;
                found.RemoveAt(i);
                if (string.Equals(Path.GetFileName(existing.Path), name, StringComparison.OrdinalIgnoreCase))
                {
                    if (existing.BuiltIn is null) notes?.Add($"{existing.Path} の代わりに {path} を使います。");
                    else builtInPath = existing.Path;
                    continue;
                }
                presets.Add(existing);
            }

            BuiltInPreset preset = null;
            if (builtIns != null)
            {
                foreach (BuiltInPreset candidate in builtIns)
                {
                    if (candidate != null && string.Equals(candidate.FileName, name, StringComparison.OrdinalIgnoreCase))
                    {
                        preset = candidate;
                        break;
                    }
                }
            }
            VehicleFileRef chosen = preset is null
                ? new VehicleFileRef(path, VehicleLayer.V0Preset)
                : ChoosePreset(preset, builtInPath ?? Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, preset.FileName), path, path, notes);
            if (chosen != null) presets.Add(chosen);
            SortByName(presets);
            found.InsertRange(0, presets);
        }

        /// <summary>そのフォルダーの BveShadow.Vehicle.txt と、BveShadow.Vehicle.*.txt (名前の順) です。</summary>
        private static void AddAuthorFiles(string directory, VehicleLayer layer, List<VehicleFileRef> found, ICollection<string> notes)
        {
            string main = Path.Combine(directory, ProfileCatalog.VehicleFileName);
            if (SafeExists(main)) found.Add(new VehicleFileRef(main, layer));

            var others = new List<string>();
            try
            {
                if (!Directory.Exists(directory)) return;
                // Windows のワイルドカードは 8.3 形式の名前にも当たるので、*.txt を集めてから名前を自分で比べます。
                foreach (string path in Directory.GetFiles(directory, "*.txt", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(path);
                    if (name.Length > "BveShadow.Vehicle..txt".Length
                        && ProfileCatalog.IsVehicleFileName(name)
                        && !name.Equals(ProfileCatalog.VehicleFileName, StringComparison.OrdinalIgnoreCase))
                        others.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                notes?.Add($"車両のフォルダー ({directory}) を探せませんでした: {ex.Message}");
                return;
            }
            others.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a), Path.GetFileName(b)));
            foreach (string path in others) found.Add(new VehicleFileRef(path, layer));
        }

        /// <summary>BveShadow.Vehicles の下の *.txt です (下のフォルダーも探し、相対パスの順)。Presets のフォルダーは除きます。</summary>
        private static void AddDistributionFiles(string root, List<VehicleFileRef> found, ICollection<string> notes)
        {
            var files = new List<string>();
            int prefix = root.TrimEnd('\\', '/').Length + 1;
            try
            {
                if (!Directory.Exists(root)) return;
                foreach (string path in Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories))
                {
                    if (!path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                    string relative = Relative(path, prefix);
                    int separator = relative.IndexOfAny(new[] { '\\', '/' });
                    if (separator > 0 && string.Equals(relative.Substring(0, separator), PresetFolderName, StringComparison.OrdinalIgnoreCase)) continue;
                    files.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                notes?.Add($"{DistributionFolderName} ({root}) を探せませんでした: {ex.Message}");
                return;
            }
            files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(Relative(a, prefix), Relative(b, prefix)));
            foreach (string path in files) found.Add(new VehicleFileRef(path, VehicleLayer.V2Distribution));
        }

        private static string Relative(string path, int prefix) => path.Length > prefix ? path.Substring(prefix) : path;

        /// <summary>
        /// ファイルを読んで (文字コードの判定 → 字句 → 構文 → 意味) 車両の指定を返します。致命的なエラーか読めないときは null です。
        /// 路線の指定 (PluginType = Route) だったときと、1 つ上のフォルダーのファイルに Target が無いときも null で、messages にはそのことを知らせる情報か警告が入ります。
        /// messages には、このファイルについての知らせを返します (読み直さなかったときは、前に読んだときの知らせです)。
        /// </summary>
        public static VehicleProfileFile Load(string path, VehicleLayer layer, out IReadOnlyList<ProfileMessage> messages)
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

            // BveShadow.user.txt は路線の段も別の読み方で読むので、鍵に読み方を入れます (ProfileCatalog と同じ形)。
            string key = layer + "|" + ProfileSyntax.Vehicle + "|" + path;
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
            VehicleProfileFile file = VehicleProfileCompiler.Load(bytes, path, layer, diag);
            var list = new ProfileMessage[diag.Messages.Count];
            for (int i = 0; i < list.Length; i++) list[i] = diag.Messages[i];
            Cache[key] = new CacheEntry { LastWrite = lastWrite, Length = length, File = file, Messages = list };
            messages = list;
            return file;
        }

        /// <summary>
        /// FindFiles が返したものを読みます。ディスクのファイルは Load(path, layer, …) と同じです。
        /// BveShadow.dll に入れたプリセットはディスクを読まずに中身をコンパイルし、名前と SHA-256 (とパス) ごとに 1 度だけコンパイルして覚えておきます。
        /// </summary>
        public static VehicleProfileFile Load(VehicleFileRef reference, out IReadOnlyList<ProfileMessage> messages)
        {
            if (reference is null)
            {
                messages = new ProfileMessage[0];
                return null;
            }
            BuiltInPreset preset = reference.BuiltIn;
            if (preset is null) return Load(reference.Path, reference.Layer, out messages);

            string key = "builtin|" + preset.FileName + "|" + preset.Sha256 + "|" + reference.Path;
            if (Cache.TryGetValue(key, out CacheEntry cached))
            {
                messages = cached.Messages;
                return cached.File;
            }

            var diag = new ProfileDiagnostics();
            VehicleProfileFile file = VehicleProfileCompiler.Load(preset.Bytes, reference.Path, VehicleLayer.V0Preset, diag);
            if (file != null) file.BuiltIn = true;
            var list = new ProfileMessage[diag.Messages.Count];
            for (int i = 0; i < list.Length; i++) list[i] = diag.Messages[i];
            Cache[key] = new CacheEntry { File = file, Messages = list };
            messages = list;
            return file;
        }

        /// <summary>
        /// 見つけたファイルをすべて読みます。知らせは diag に足します (読み直さなかったファイルの知らせも、そのまま足します)。
        /// 使えるファイル (致命的なエラーが無く、車両の指定だったもの) を層の順に返します。
        /// </summary>
        public static List<VehicleProfileFile> LoadAll(IEnumerable<VehicleFileRef> files, ProfileDiagnostics diag)
        {
            var loaded = new List<VehicleProfileFile>();
            if (files is null) return loaded;
            foreach (VehicleFileRef reference in files)
            {
                if (reference is null) continue;
                VehicleProfileFile file = Load(reference, out IReadOnlyList<ProfileMessage> messages);
                diag?.AddRange(messages);
                if (file != null) loaded.Add(file);
            }
            return loaded;
        }

        /// <summary>読んだファイルを忘れます (試験用)。</summary>
        public static void ClearCache() => Cache.Clear();

        private static bool SamePath(string a, string b)
            => string.Equals(a?.TrimEnd('\\', '/'), b?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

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
