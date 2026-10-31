using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// BVE のストラクチャーリスト (BveTs Structure List) の 1 行です。キーと、右の列の .x のパス (リストのフォルダーから解決したもの) です。
    /// </summary>
    public struct StructureListEntry
    {
        public StructureListEntry(string key, string xPath)
        {
            Key = key;
            XPath = xPath;
        }

        public string Key;
        public string XPath;

        public override string ToString() => $"{Key}, {XPath}";
    }

    /// <summary>
    /// ストラクチャーリストの CSV を読みます。マップを読む処理への割り込みでキーと .x のパスを取れなかったときの予備の経路です (実装計画 14 番)。
    /// 1 行目の「BveTs Structure List 2.00:shift_jis」の文字コードで読み、書いていなければ厳密な UTF-8 → cp932 の順で読みます。
    /// 読み込み時にだけ使います。
    /// </summary>
    public static class StructureListFile
    {
        /// <summary>ファイルを読みます。読めなければ偽を返し、reason に理由を書きます。</summary>
        public static bool TryRead(string listPath, out List<StructureListEntry> entries, out string reason)
        {
            entries = null;
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(listPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                reason = ex.Message;
                return false;
            }
            entries = Parse(bytes, listPath, out reason);
            return entries != null;
        }

        /// <summary>バイト列を読みます。1 行目がストラクチャーリストの頭でなければ null を返し、reason に理由を書きます。</summary>
        public static List<StructureListEntry> Parse(byte[] bytes, string listPath, out string reason)
        {
            reason = null;
            string text = Decode(bytes);
            string[] lines = text.Split('\n');
            if (lines.Length == 0 || lines[0].TrimStart('﻿', ' ', '\t').IndexOf("Structure List", StringComparison.OrdinalIgnoreCase) < 0)
            {
                reason = "1 行目がストラクチャーリストの頭 (BveTs Structure List) ではありません";
                return null;
            }

            string directory = null;
            try
            {
                directory = Path.GetDirectoryName(listPath);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is PathTooLongException)
            {
                directory = null;
            }

            var entries = new List<StructureListEntry>();
            for (int i = 1; i < lines.Length; i++)
            {
                string line = StripComment(lines[i].TrimEnd('\r'));
                int comma = line.IndexOf(',');
                if (comma <= 0) continue;
                string key = line.Substring(0, comma).Trim();
                string rest = line.Substring(comma + 1);
                int next = rest.IndexOf(',');
                string file = (next < 0 ? rest : rest.Substring(0, next)).Trim();
                if (key.Length == 0 || file.Length == 0) continue;
                entries.Add(new StructureListEntry(key, Resolve(directory, file)));
            }
            return entries;
        }

        /// <summary>1 行目の文字コードで読みます。書いていないか分からなければ、ProfileText と同じく厳密な UTF-8 → cp932 の順で読みます。</summary>
        private static string Decode(byte[] bytes)
        {
            if (bytes is null || bytes.Length == 0) return string.Empty;

            // 1 行目は ASCII で書いてあるので、そのまま文字コードの名前を取り出せます。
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
                        return Encoding.GetEncoding(name).GetString(bytes);
                    }
                    catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
                    {
                        // 知らない名前なら、中身から決めます。
                    }
                }
            }
            return ProfileText.Decode(bytes, null, out _, new ProfileDiagnostics());
        }

        /// <summary># か ; から行の終わりまでをコメントとして除きます (BVE のリストと同じ)。</summary>
        private static string StripComment(string line)
        {
            int hash = line.IndexOf('#');
            int semicolon = line.IndexOf(';');
            int cut = hash < 0 ? semicolon : semicolon < 0 ? hash : Math.Min(hash, semicolon);
            return cut < 0 ? line : line.Substring(0, cut);
        }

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
    }
}
