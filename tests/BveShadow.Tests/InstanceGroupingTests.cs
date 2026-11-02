using System;
using System.Numerics;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    public class InstanceGroupingTests
    {
        [Fact]
        public void SortAllKeepsGroupOrderAndRecordOrderInsideGroups()
        {
            // 記録ごとのまとまりの番号です (番号はモデルが最初に出てきた順に振ります)。
            int[] groups = { 0, 1, 0, 2, 1, 0, 2 };
            var starts = new int[4];
            var cursor = new int[3];
            var output = new int[groups.Length];
            InstanceGrouping.SortAll(groups, groups.Length, 3, starts, cursor, output);

            Assert.Equal(new[] { 0, 2, 5, 1, 4, 3, 6 }, output);
            Assert.Equal(new[] { 0, 3, 5, 7 }, starts);
        }

        [Fact]
        public void SortAllHandlesEmptyGroupsAndNoRecords()
        {
            var starts = new int[3];
            var cursor = new int[2];
            InstanceGrouping.SortAll(new int[0], 0, 2, starts, cursor, new int[0]);
            Assert.Equal(new[] { 0, 0, 0 }, starts);

            // 数えた記録が無いまとまり (番号 1) は、長さ 0 の範囲になります。
            int[] groups = { 2, 0, 2 };
            starts = new int[4];
            cursor = new int[3];
            var output = new int[3];
            InstanceGrouping.SortAll(groups, 3, 3, starts, cursor, output);
            Assert.Equal(new[] { 1, 0, 2 }, output);
            Assert.Equal(new[] { 0, 1, 1, 3 }, starts);
        }

        [Fact]
        public void SortListGroupsAPartOfTheRecords()
        {
            int[] groups = { 0, 1, 0, 2, 1, 0, 2 };
            // 半透明の記録だけ (記録の順) を、同じモデルが続くように並べ直します。
            int[] source = { 1, 2, 3, 5 };
            var cursor = new int[3];
            var output = new int[source.Length];
            InstanceGrouping.SortList(source, source.Length, groups, 3, cursor, output);
            Assert.Equal(new[] { 2, 5, 1, 3 }, output);
        }

        [Fact]
        public void SortRangeGroupsOnlyTheRecordsInTheRange()
        {
            int[] groups = { 0, 1, 0, 2, 1, 0, 2 };
            var cursor = new int[3];
            var output = new int[4];
            // 記録 2〜5 (深度を書かない記録の間の範囲) だけです。範囲の外の記録は入りません。
            InstanceGrouping.SortRange(2, 6, groups, 3, cursor, output);
            Assert.Equal(new[] { 2, 5, 4, 3 }, output);
        }

        [Fact]
        public void PackedColumnsReproduceTheModelToCameraTransform()
        {
            Matrix4x4 m = Matrix4x4.CreateScale(1.5f, 0.75f, 2f)
                * Matrix4x4.CreateFromYawPitchRoll(0.4f, -0.2f, 0.1f)
                * Matrix4x4.CreateTranslation(12.5f, -3.25f, 140f);
            Assert.True(InstanceGrouping.IsAffine(in m));

            var packed = new float[InstanceGrouping.FloatsPerInstance + 3];
            InstanceGrouping.Pack(in m, packed, 3);
            var p = new Vector4(2.5f, -1f, 7f, 1f);
            // シェーダーと同じく、dot(float4(位置, 1), 列) でカメラ空間の x、y、z を求めます。
            var column0 = new Vector4(packed[3], packed[4], packed[5], packed[6]);
            var column1 = new Vector4(packed[7], packed[8], packed[9], packed[10]);
            var column2 = new Vector4(packed[11], packed[12], packed[13], packed[14]);
            Vector3 expected = Vector3.Transform(new Vector3(p.X, p.Y, p.Z), m);
            Assert.Equal(expected.X, Vector4.Dot(p, column0), 4);
            Assert.Equal(expected.Y, Vector4.Dot(p, column1), 4);
            Assert.Equal(expected.Z, Vector4.Dot(p, column2), 4);
            // 予備の 4 つは 0 です。
            for (int i = 15; i < 19; i++) Assert.Equal(0f, packed[i]);
        }

        [Fact]
        public void ProjectiveTransformsAreNotPacked()
        {
            Matrix4x4 m = Matrix4x4.CreatePerspectiveFieldOfView(1f, 1.3f, 1f, 100f);
            Assert.False(InstanceGrouping.IsAffine(in m));
            Assert.True(InstanceGrouping.IsAffine(Matrix4x4.Identity));
        }
    }
}
