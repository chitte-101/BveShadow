namespace BveShadow.Core.Profile
{
    /// <summary>
    /// マップが読み込んだストラクチャーの 1 つのキーです (仕様 7.1)。Structure の選ぶ条件 (キー、StructureList、XFile) をこれと比べます。
    /// BVE は同じ .x を読んだ複数のキーで 1 つのモデルを使い回すことがあるので、モデルは ModelId で見分けます。
    /// </summary>
    public sealed class StructureKeyInfo
    {
        /// <param name="key">ストラクチャーリストの左の列 (キー) です。</param>
        /// <param name="listPath">そのキーを定義したストラクチャーリストのパスです。分からなければ null です。</param>
        /// <param name="xPath">リストの右の列の .x のパス (リストのフォルダーから解決したもの) です。分からなければ null です。</param>
        /// <param name="modelId">BVE のモデル (Model.Src の参照) ごとの通し番号です。同じモデルを使い回すキーは同じ番号です。</param>
        public StructureKeyInfo(string key, string listPath, string xPath, int modelId)
        {
            Key = key;
            ListPath = string.IsNullOrWhiteSpace(listPath) ? null : PathPattern.Normalize(listPath);
            XPath = string.IsNullOrWhiteSpace(xPath) ? null : PathPattern.Normalize(xPath);
            ModelId = modelId;
        }

        public string Key { get; }

        /// <summary>そのキーを定義したストラクチャーリストのパス (整えたもの) です。同じキーを複数のリストが定義したときは、後に読んだリストです。</summary>
        public string ListPath { get; }

        /// <summary>.x のパス (整えたもの) です。</summary>
        public string XPath { get; }

        public int ModelId { get; }

        public override string ToString() => $"{Key} (モデル {ModelId})";
    }
}
