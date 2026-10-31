using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>運転台の部品の一覧から、描く間だけ隠す部品を抜いて戻す処理 (車両の仕様 8.2 の予備の方法、PanelListHider) の試験です。</summary>
    public class PanelListHiderTests
    {
        /// <summary>BVE の部品の代わりです。Equals を上書きしないので、参照で比べられます (BVE の部品と同じ)。</summary>
        private sealed class Part
        {
            public Part(string name) { Name = name; }
            public string Name { get; }
            public override string ToString() => Name;
        }

        private static List<Part> Parts(int count) => Enumerable.Range(0, count).Select(i => new Part("p" + i)).ToList();

        [Fact]
        public void RemovesFromTheBackAndRestoresTheSameOrder()
        {
            List<Part> parts = Parts(10);
            var original = parts.ToArray();
            int[] indices = { 2, 5, 9 };
            object[] items = { parts[2], parts[5], parts[9] };
            var removed = new bool[3];

            Assert.True(PanelListHider.TryRemove(parts, indices, items, removed));
            Assert.Equal(7, parts.Count);
            Assert.DoesNotContain(original[2], parts);
            Assert.DoesNotContain(original[5], parts);
            Assert.DoesNotContain(original[9], parts);
            Assert.Equal(new[] { true, true, true }, removed);

            PanelListHider.Restore(parts, indices, items, removed);
            Assert.Equal(original, parts.ToArray());
            Assert.Equal(new[] { false, false, false }, removed);
        }

        [Fact]
        public void DoesNothingWhenTheListChanged()
        {
            List<Part> parts = Parts(6);
            object[] items = { parts[1], parts[4] };
            var removed = new bool[2];

            // ほかの拡張が並べ替えたなど、覚えた番号に別の部品があれば、何も抜きません。
            Part moved = parts[4];
            parts.RemoveAt(4);
            parts.Insert(0, moved);
            Part[] before = parts.ToArray();
            Assert.False(PanelListHider.TryRemove(parts, new[] { 1, 4 }, items, removed));
            Assert.Equal(before, parts.ToArray());
            Assert.Equal(new[] { false, false }, removed);

            // 一覧が短くなっていても、番号が小さい順でなくても抜きません。
            Assert.False(PanelListHider.TryRemove(Parts(2), new[] { 1, 4 }, items, removed));
            List<Part> fresh = Parts(6);
            Assert.False(PanelListHider.TryRemove(fresh, new[] { 4, 1 }, new object[] { fresh[4], fresh[1] }, removed));
            Assert.Equal(6, fresh.Count);
        }

        [Fact]
        public void RestoresOnlyWhatWasRemoved()
        {
            // 抜く途中で失敗したとき (後ろの 2 つだけ抜けた) も、抜いた分だけを元の番号へ戻します。
            List<Part> parts = Parts(10);
            var original = parts.ToArray();
            int[] indices = { 2, 5, 8 };
            object[] items = { parts[2], parts[5], parts[8] };
            var removed = new bool[] { false, true, true };
            parts.RemoveAt(8);
            parts.RemoveAt(5);

            PanelListHider.Restore(parts, indices, items, removed);
            Assert.Equal(original, parts.ToArray());
        }

        [Fact]
        public void WorksWithTheUntypedListAndDoesNotAllocate()
        {
            // BVE の一覧は List<部品> で、BveShadow は IList として受けます。抜いて戻すのを繰り返しても、確保しません。
            IList parts = Parts(200);
            int[] indices = { 3, 50, 51, 199 };
            object[] items = indices.Select(i => parts[i]).ToArray();
            var removed = new bool[indices.Length];
            object[] original = parts.Cast<object>().ToArray();

            Assert.True(PanelListHider.TryRemove(parts, indices, items, removed));
            PanelListHider.Restore(parts, indices, items, removed);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                PanelListHider.TryRemove(parts, indices, items, removed);
                PanelListHider.Restore(parts, indices, items, removed);
            }
            Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
            Assert.Equal(original, parts.Cast<object>().ToArray());
        }

        [Fact]
        public void RejectsMissingArguments()
        {
            List<Part> parts = Parts(3);
            Assert.False(PanelListHider.TryRemove(null, new[] { 0 }, new object[] { parts[0] }, new bool[1]));
            Assert.False(PanelListHider.TryRemove(parts, new[] { 0 }, new object[0], new bool[1]));
            Assert.False(PanelListHider.TryRemove(parts, new[] { 0 }, new object[] { parts[0] }, new bool[0]));
            PanelListHider.Restore(null, new[] { 0 }, new object[] { parts[0] }, new[] { true });
            Assert.Equal(3, parts.Count);
        }
    }
}
