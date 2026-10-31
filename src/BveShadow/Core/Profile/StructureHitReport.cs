using System;
using System.Collections.Generic;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 1 つの Structure が、マップのどのキー・モデル・材質に当たったかを数えます (仕様 13.1 のログと、RouteProfileCheck の表)。
    /// その Structure だけで表を作って数えるので、ほかの指定 (rules.txt など) と混ざりません。読み込み時にだけ使います。
    /// </summary>
    public static class StructureHitReport
    {
        /// <summary>テクスチャの名前を並べる上限です。</summary>
        private const int MaxTextures = 8;

        /// <summary>
        /// 当たりを 1 行の文にします。何にも当たらなければ null です (そのことは、表を作るときに情報で出ます)。
        /// textureOf はモデル (ModelId) と材質番号からテクスチャのファイル名を返します (分からなければ null)。null を渡すとテクスチャを並べません。
        /// </summary>
        public static string Describe(StructureSpec spec, ProfileLayer layer, IReadOnlyList<StructureKeyInfo> keys, string mapPath,
            Func<string, XMaterialTable> xTables, Func<int, int> materialCount, Func<int, int, string> textureOf)
        {
            if (spec is null || spec.Invalid || keys is null) return null;
            StructureRuleTable alone = StructureRuleTable.Build(keys, new[] { new LayerSpecs(layer, new[] { spec }) }, mapPath,
                xTables, materialCount, new ProfileDiagnostics());
            if (alone.Count == 0) return null;

            int keyCount = 0, materials = 0, changes = 0;
            var textureNames = new List<string>();
            var textureCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<int, ModelRules> pair in alone.Entries)
            {
                ModelRules rules = pair.Value;
                keyCount += rules.Keys.Count;
                for (int m = 0; m < rules.MaterialCount; m++)
                {
                    bool flagged = !rules.GetMaterial(m).IsEmpty;
                    ChangeFields change = rules.GetChange(m);
                    bool changed = change != null && !change.IsEmpty;
                    if (flagged) materials++;
                    if (changed) changes++;
                    if (textureOf is null || !flagged && !changed) continue;
                    string texture = textureOf(pair.Key, m) ?? "(テクスチャ無し)";
                    if (textureCounts.TryGetValue(texture, out int n))
                    {
                        textureCounts[texture] = n + 1;
                    }
                    else
                    {
                        textureCounts.Add(texture, 1);
                        textureNames.Add(texture);
                    }
                }
            }

            string text = $"Structure ({FileNameOf(spec.SourceFile)}:{spec.Line}): キー {keyCount} 件 (モデル {alone.Count} 個) に当たりました。"
                + $"扱いを変える材質 {materials} 面、ChangeMaterial・ChangeAlpha の材質 {changes} 面";
            if (textureNames.Count > 0)
            {
                // 多い順に並べます (同じ数なら見つけた順)。
                var ordered = new List<string>(textureNames);
                ordered.Sort((a, b) =>
                {
                    int c = textureCounts[b].CompareTo(textureCounts[a]);
                    return c != 0 ? c : textureNames.IndexOf(a).CompareTo(textureNames.IndexOf(b));
                });
                var parts = new List<string>();
                for (int i = 0; i < ordered.Count && i < MaxTextures; i++) parts.Add($"{ordered[i]} {textureCounts[ordered[i]]} 面");
                text += "。材質のテクスチャ: " + string.Join("、", parts) + (ordered.Count > MaxTextures ? " ほか" : string.Empty);
            }
            return text + "。";
        }

        private static string FileNameOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return "(ファイル不明)";
            string normalized = PathPattern.NormalizePattern(path);
            int separator = normalized.LastIndexOf('\\');
            return separator >= 0 ? normalized.Substring(separator + 1) : normalized;
        }
    }
}
