using System;
using System.Numerics;

using BveShadow.Core;

using Xunit;

namespace BveShadow.Tests
{
    public class CascadeCullTests
    {
        [Fact]
        public void CullGivesTheSameAnswerAsIntersectsCascade()
        {
            // 光の向きと範囲がいろいろなカスケードで、ランダムな球について、先に値を取り出した判定と、もとの判定が同じ答えになるかを見ます。
            var random = new Random(12345);
            int inside = 0, outside = 0;
            for (int f = 0; f < 20; f++)
            {
                Vector3 travel = Vector3.Normalize(new Vector3((float)random.NextDouble() - 0.5f, -0.2f - (float)random.NextDouble(), (float)random.NextDouble() - 0.5f));
                Matrix4x4 lookAt = Matrix4x4.CreateLookAt(-travel * 300, Vector3.Zero, Math.Abs(travel.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY);
                float halfExtent = 10 + (float)random.NextDouble() * 400;
                float depthRange = 200 + (float)random.NextDouble() * 1000;
                Matrix4x4 cameraToClip = lookAt * Matrix4x4.CreateOrthographic(halfExtent * 2, halfExtent * 2, 0, depthRange);
                var fit = new CascadeFit(cameraToClip, halfExtent, depthRange);
                var cull = new CascadeCull(in fit);
                for (int i = 0; i < 500; i++)
                {
                    var center = new Vector3(
                        ((float)random.NextDouble() - 0.5f) * halfExtent * 4,
                        ((float)random.NextDouble() - 0.5f) * 100,
                        ((float)random.NextDouble() - 0.5f) * halfExtent * 4);
                    var sphere = new BoundingSphere(center, (float)random.NextDouble() * 30);
                    bool expected = ShadowMath.IntersectsCascade(sphere, fit);
                    Assert.Equal(expected, cull.Intersects(in sphere));
                    if (expected) inside++;
                    else outside++;
                }
            }
            // 範囲に入る球も入らない球も、どちらも十分に試していることを確かめます。
            Assert.True(inside > 1000);
            Assert.True(outside > 1000);
        }
    }
}
