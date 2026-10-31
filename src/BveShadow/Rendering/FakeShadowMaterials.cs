using BveTypes.ClassWrappers;

using SlimDX.Direct3D9;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 床下などの疑似影の板 (真っ黒なマテリアルにぼかしたアルファのテクスチャを貼った、レールの高さの水平な板) のマテリアルです。
    /// FakeShadows = merge / hide のあいだは、BVE がその板を描かないよう、メモリ上のマテリアルのアルファだけを 0 にします。
    /// 板が奥行きを書くと、その下の地面に BveShadow の影が乗らず、板の縁で影が四角く途切れるためです。
    /// 路線のファイルは変えず、影を切っている間と、シナリオを閉じたときは元に戻します。
    ///
    /// 材質の書き換えは MaterialOverrides がまとめて持ちます (元の値 → ChangeMaterial → ChangeAlpha → 疑似影を隠す の順で組み直します)。
    /// ここはその上の入口です。
    /// </summary>
    internal static class FakeShadowMaterials
    {
        /// <summary>見つけた疑似影の板の数です。</summary>
        public static int Count => MaterialOverrides.FakeCount;

        /// <summary>
        /// 面の情報に使うマテリアルです。疑似影の板を隠すために書いたアルファ 0 と、ChangeAlpha のアルファは含みません
        /// (路線の指定を使っていれば ChangeMaterial は含みます)。覚えていなければ今の値です。
        /// </summary>
        public static Material Original(MaterialInfo material) => MaterialOverrides.Base(material);

        /// <summary>
        /// 疑似影の板のマテリアルを覚えます。いま隠している最中なら、すぐに隠します。
        /// その材質に ChangeMaterial か ChangeAlpha が当たっていたら外して、真を返します (呼ぶ側が警告します)。
        /// </summary>
        public static bool Add(MaterialInfo material) => MaterialOverrides.SetFakeHidden(material);

        /// <summary>BVE に疑似影の板を描かせるかどうかを切り替えます。</summary>
        public static void Suppress(bool suppress) => MaterialOverrides.SetFakeSuppressed(suppress);
    }
}
