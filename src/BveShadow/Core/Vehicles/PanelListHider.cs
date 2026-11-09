using System.Collections;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// 運転台の部品の一覧から、隠す部品を描く間だけ抜いて戻す処理です (車両の仕様 8.2 の予備の方法)。BveEx の側 (PanelElementHooks) が、
    /// 運転台の描画 (VehiclePanel.Draw) の前処理で <see cref="TryRemove"/>、Finalizer で <see cref="Restore"/> を呼びます。
    /// 一覧は BVE の List&lt;部品&gt; をそのまま IList として受けます。番号は小さい順に並べ、抜くのは後ろから、戻すのは前からなので、
    /// 戻したあとは元と同じ並びになります。確保しません (抜いた数だけ戻すので、List の容量も変わりません)。
    /// </summary>
    public static class PanelListHider
    {
        /// <summary>
        /// 一覧の indices の番号 (小さい順) にある items を、後ろから順に抜きます。抜いたものは removed に印を付けます。
        /// 抜く前に、どの番号の部品も items と同じ実体かを確かめ、1 つでも違えば (一覧が作り直された・ほかの拡張が並べ替えた) 何も抜かずに偽を返します。
        /// </summary>
        public static bool TryRemove(IList list, int[] indices, object[] items, bool[] removed)
        {
            if (list is null || indices is null || items is null || removed is null) return false;
            if (indices.Length != items.Length || removed.Length < indices.Length) return false;
            int count = list.Count;
            int previous = -1;
            for (int i = 0; i < indices.Length; i++)
            {
                int index = indices[i];
                if (index <= previous || index >= count || !ReferenceEquals(list[index], items[i])) return false;
                previous = index;
            }
            for (int i = indices.Length - 1; i >= 0; i--)
            {
                list.RemoveAt(indices[i]);
                removed[i] = true;
            }
            return true;
        }

        /// <summary>
        /// <see cref="TryRemove"/> で抜いたもの (removed に印のあるもの) を、前から順に元の番号へ戻し、印を消します。
        /// 途中で抜くのに失敗していても、抜いた分だけを戻します。
        /// </summary>
        public static void Restore(IList list, int[] indices, object[] items, bool[] removed)
        {
            if (list is null || indices is null || items is null || removed is null) return;
            for (int i = 0; i < indices.Length && i < removed.Length; i++)
            {
                if (!removed[i]) continue;
                list.Insert(indices[i], items[i]);
                removed[i] = false;
            }
        }
    }
}
