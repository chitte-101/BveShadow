namespace BveShadow.Core.Profile
{
    /// <summary>
    /// モデルごとの影と材質の扱いの表です (仕様 7.6)。シナリオの読み込み時に 1 回だけ作り、描画中は引くだけです。
    /// </summary>
    public interface IStructureRules
    {
        /// <summary>そのモデルの扱いです。指定の無いモデルは <see cref="ModelRules.Empty"/> です。</summary>
        ModelRules Get(int modelId);

        /// <summary>Transparent (BVE の 2 回目の描画へ移す) の材質を持つモデルがあるかどうかです。</summary>
        bool HasTransparent { get; }

        /// <summary>何かの指定が当たったモデルの数です。</summary>
        int Count { get; }
    }
}
