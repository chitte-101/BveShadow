using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.RouteProfileCheck
{
    /// <summary>BVE の路線のテキストファイルの文字コードを決めて読みます。</summary>
    internal static class TextFiles
    {
        /// <summary>
        /// バイト列を文字列にします。BOM があればそれに従い、1 行目に「…:shift_jis」のように文字コードが書いてあればそれで読みます。
        /// どちらも無ければ、路線の指定のファイルと同じく厳密な UTF-8 → cp932 の順で読みます。
        /// </summary>
        public static string Decode(byte[] bytes, out string encodingName)
        {
            if (bytes is null || bytes.Length == 0)
            {
                encodingName = "(空)";
                return string.Empty;
            }
            bool bom = bytes.Length >= 2 && (bytes[0] == 0xEF && bytes.Length >= 3 && bytes[1] == 0xBB && bytes[2] == 0xBF
                || bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF);
            if (!bom)
            {
                // 1 行目は ASCII で書いてあるので、そのまま文字コードの名前を取り出せます。
                int end = 0;
                while (end < bytes.Length && end < 256 && bytes[end] != (byte)'\n') end++;
                string header = Encoding.ASCII.GetString(bytes, 0, end);
                int colon = header.IndexOf(':');
                if (colon >= 0)
                {
                    string name = header.Substring(colon + 1).Trim().TrimEnd(',', ';', '\r', '\t').Trim();
                    if (name.Length > 0)
                    {
                        try
                        {
                            Encoding encoding = Encoding.GetEncoding(name);
                            encodingName = name;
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

        /// <summary>ファイルを読みます。読めなければ null を返し、reason に理由を書きます。</summary>
        public static string Read(string path, out string encodingName, out string reason)
        {
            encodingName = null;
            reason = null;
            try
            {
                return Decode(File.ReadAllBytes(path), out encodingName);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                reason = ex.Message;
                return null;
            }
        }

        /// <summary>相対のパスを、基準のフォルダーから解決して整えます。</summary>
        public static string Resolve(string directory, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string text = path.Trim().Replace('/', '\\');
            try
            {
                if (!Path.IsPathRooted(text) && !string.IsNullOrEmpty(directory)) text = Path.Combine(directory, text);
            }
            catch (ArgumentException)
            {
            }
            return PathPattern.Normalize(text);
        }

        /// <summary>前後の空白と、全体を囲んだ引用符 ("…") を外します (一部の停車場リストは駅名を "…" で囲んでいます)。</summary>
        public static string StripQuotes(string text)
        {
            if (text is null) return string.Empty;
            string value = text.Trim();
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"') value = value.Substring(1, value.Length - 2).Trim();
            return value;
        }

        public static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>シナリオファイル (BveTs Scenario) の、確かめに使う欄です。</summary>
    internal sealed class ScenarioFile
    {
        public string Path;
        public string FileName;
        public string Title;
        public string RouteTitle;

        /// <summary>「Route =」に並べたマップのパス (シナリオのフォルダーから解決して整えたもの) です。</summary>
        public readonly List<string> Maps = new List<string>();

        public override string ToString() => FileName;

        /// <summary>シナリオファイルを読みます。1 行目が BveTs Scenario でなければ null です。</summary>
        public static ScenarioFile TryRead(string path)
        {
            string text = TextFiles.Read(path, out _, out _);
            if (text is null) return null;
            string[] lines = text.Split('\n');
            if (lines.Length == 0 || lines[0].TrimStart('﻿', ' ', '\t').IndexOf("BveTs Scenario", StringComparison.OrdinalIgnoreCase) != 0) return null;

            var scenario = new ScenarioFile { Path = PathPattern.Normalize(path), FileName = System.IO.Path.GetFileName(path) };
            string directory = System.IO.Path.GetDirectoryName(path);
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash);
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string value = line.Substring(eq + 1).Trim();
                switch (key)
                {
                    case "title":
                        scenario.Title = value;
                        break;
                    case "routetitle":
                        scenario.RouteTitle = value;
                        break;
                    case "route":
                        foreach (string item in value.Split('|'))
                        {
                            string file = StripWeight(item);
                            if (file.Length == 0) continue;
                            string resolved = TextFiles.Resolve(directory, file);
                            if (resolved != null && !scenario.Maps.Exists(m => string.Equals(m, resolved, StringComparison.OrdinalIgnoreCase))) scenario.Maps.Add(resolved);
                        }
                        break;
                }
            }
            return scenario;
        }

        /// <summary>「ファイル * 重み」の重みを外します。</summary>
        private static string StripWeight(string item)
        {
            string text = item.Trim();
            int star = text.LastIndexOf('*');
            if (star > 0 && double.TryParse(text.Substring(star + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                text = text.Substring(0, star).Trim();
            return text;
        }
    }
}
