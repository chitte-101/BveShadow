using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// BVE の車両ファイル (BveTs Vehicle x.xx) を自分で読んだ結果です (車両の仕様 3.7 の予備)。Vehicle.Load から VehicleFile を受け取れなかったときに使います。
    /// 1 行目の「BveTs Vehicle 1.00:shift_jis」の文字コードで読み、書いていなければ BOM → 厳密な UTF-8 → cp932 の順で読みます。
    /// キーは大文字と小文字を区別せず、値の前後の空白を落とし、車両ファイルのフォルダーからの相対パスを整えたフルパスにします。
    /// 読み込み時にだけ使います。
    /// </summary>
    public sealed class VehicleFileInfo
    {
        /// <summary>車両ファイルの整えたフルパスです。</summary>
        public string Path;

        /// <summary>見出しの版 (1.00 など) です。</summary>
        public string Version;

        /// <summary>どの文字コードで読んだかです (ログに出すため)。</summary>
        public string EncodingName;

        public string PanelPath;

        /// <summary>Ats = … (BVE5 からの書き方。32 ビットの ATS プラグイン) です。</summary>
        public string AtsPath;

        public string Ats32Path;
        public string Ats64Path;
        public string ParametersPath;

        /// <summary>
        /// BVE が選ぶ入口の ATS です。64 ビットのプロセスなら Ats64、32 ビットなら Ats32 (無ければ Ats) です。
        /// そのビット数の指定が無ければ、もう一方を返します (BVE は読み込みエラーにしますが、識別にはどちらかを使います)。
        /// </summary>
        public string SelectAtsPath(bool is64BitProcess)
        {
            string ats32 = Ats32Path ?? AtsPath;
            if (is64BitProcess) return Ats64Path ?? ats32;
            return ats32 ?? Ats64Path;
        }

        /// <summary>ファイルを読みます。読めないか車両ファイルでなければ null を返し、reason に理由を書きます。</summary>
        public static VehicleFileInfo Read(string path, out string reason)
        {
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                reason = ex.Message;
                return null;
            }
            return Parse(bytes, path, out reason);
        }

        /// <summary>バイト列を読みます。1 行目が車両ファイルの見出しでなければ null を返し、reason に理由を書きます。</summary>
        public static VehicleFileInfo Parse(byte[] bytes, string path, out string reason)
        {
            reason = null;
            string text = Decode(bytes, out string encodingName);
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            string header = lines.Length == 0 ? string.Empty : lines[0].Trim().TrimStart('﻿').Trim();
            const string Head = "BveTs Vehicle";
            if (!header.StartsWith(Head, StringComparison.OrdinalIgnoreCase))
            {
                reason = "1 行目が車両ファイルの見出し (BveTs Vehicle) ではありません";
                return null;
            }

            var info = new VehicleFileInfo
            {
                Path = string.IsNullOrWhiteSpace(path) ? null : PathPattern.Normalize(path),
                EncodingName = encodingName,
            };
            string version = header.Substring(Head.Length).Trim();
            int colon = version.IndexOf(':');
            info.Version = (colon < 0 ? version : version.Substring(0, colon)).Trim();

            string directory = VehicleIdentity.DirectoryOf(info.Path);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                string line = StripComment(lines[i]).Trim();
                int equal = line.IndexOf('=');
                if (equal <= 0) continue;
                string key = line.Substring(0, equal).Trim().ToLowerInvariant();
                string value = line.Substring(equal + 1).Trim();
                if (value.Length == 0) continue;
                // 同じキーを 2 回書いたときは、BVE は読み込みエラーにします。ここでは最初の値を使います。
                if (!seen.Add(key)) continue;
                switch (key)
                {
                    case "panel": info.PanelPath = Resolve(directory, value); break;
                    case "ats": info.AtsPath = Resolve(directory, value); break;
                    case "ats32": info.Ats32Path = Resolve(directory, value); break;
                    case "ats64": info.Ats64Path = Resolve(directory, value); break;
                    case "parameters": info.ParametersPath = Resolve(directory, value); break;
                }
            }
            return info;
        }

        /// <summary>見出しの文字コードで読みます。書いていないか分からなければ、ProfileText と同じく BOM → 厳密な UTF-8 → cp932 の順で読みます。</summary>
        private static string Decode(byte[] bytes, out string encodingName)
        {
            encodingName = ProfileText.Utf8;
            if (bytes is null || bytes.Length == 0) return string.Empty;
            bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            bool utf16 = bytes.Length >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF);
            if (!bom && !utf16)
            {
                // 1 行目は ASCII で書いてあるので、そのまま文字コードの名前を取り出せます (StructureListFile と同じ読み方)。
                int end = 0;
                while (end < bytes.Length && end < 256 && bytes[end] != (byte)'\n') end++;
                string header = Encoding.ASCII.GetString(bytes, 0, end);
                int colon = header.IndexOf(':');
                if (colon >= 0)
                {
                    string name = header.Substring(colon + 1).Trim().TrimEnd(',', ';', '\r').Trim();
                    if (name.Length > 0)
                    {
                        try
                        {
                            Encoding encoding = Encoding.GetEncoding(name);
                            encodingName = encoding.WebName;
                            return encoding.GetString(bytes);
                        }
                        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
                        {
                            // 知らない名前なら、中身から決めます。
                        }
                    }
                }
            }
            return ProfileText.Decode(bytes, null, out encodingName, new ProfileDiagnostics());
        }

        /// <summary>; か # から行の終わりまでと、行頭の // をコメントとして除きます。</summary>
        private static string StripComment(string line)
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("//", StringComparison.Ordinal)) return string.Empty;
            int hash = line.IndexOf('#');
            int semicolon = line.IndexOf(';');
            int cut = hash < 0 ? semicolon : semicolon < 0 ? hash : Math.Min(hash, semicolon);
            return cut < 0 ? line : line.Substring(0, cut);
        }

        private static string Resolve(string directory, string file)
        {
            try
            {
                string combined = directory is null || System.IO.Path.IsPathRooted(file) ? file : System.IO.Path.Combine(directory, file);
                return PathPattern.Normalize(combined);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return PathPattern.NormalizePattern(file);
            }
        }

        public override string ToString() => $"{Path} (Panel {PanelPath ?? "-"}、Ats {AtsPath ?? Ats32Path ?? Ats64Path ?? "-"})";
    }
}
