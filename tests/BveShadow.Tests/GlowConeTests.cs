using System;
using System.Numerics;

using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>にじみの向きの項 GlowCone (車両の仕様 10.2) の試験です。</summary>
    public class GlowConeTests
    {
        /// <summary>光軸から angle 度だけ傾いた向きに光が出たときの、面から光源への単位ベクトルです (光は −toLight の向きへ進みます)。</summary>
        private static Vector3 ToLightAt(Vector3 axis, Vector3 side, double degrees)
        {
            double r = degrees * Math.PI / 180;
            Vector3 outgoing = Vector3.Normalize(axis * (float)Math.Cos(r) + side * (float)Math.Sin(r));
            return -outgoing;
        }

        [Theory]
        [InlineData(35, 75)]
        [InlineData(10, 20)]
        [InlineData(0, 90)]
        [InlineData(60, 180)]
        public void ShaderFormulaMatchesTheStraightFormula(double inner, double outer)
        {
            GlowCone cone = GlowCone.FromAngles(inner, outer);
            foreach (Vector3 axis in new[] { Vector3.UnitZ, Vector3.Normalize(new Vector3(0.3f, -0.2f, 0.9f)), -Vector3.UnitX })
            {
                Vector3 side = Vector3.Normalize(Vector3.Cross(axis, Math.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
                Vector4 shaderAxis = cone.Axis(axis);
                for (double angle = 0; angle <= 180; angle += 2.5)
                {
                    Vector3 toLight = ToLightAt(axis, side, angle);
                    float expected = GlowCone.Reference(axis, inner, outer, toLight);
                    Assert.Equal(expected, GlowCone.Shade(shaderAxis, toLight), 4);
                }
            }
        }

        [Fact]
        public void InsideTheAngleIsFullAndOutsideTheOuterAngleIsZero()
        {
            GlowCone cone = GlowCone.FromAngles(35, 75);
            Vector4 axis = cone.Axis(Vector3.UnitZ);
            Assert.Equal(1f, GlowCone.Shade(axis, ToLightAt(Vector3.UnitZ, Vector3.UnitX, 0)));
            Assert.Equal(1f, GlowCone.Shade(axis, ToLightAt(Vector3.UnitZ, Vector3.UnitX, 30)));
            Assert.Equal(0f, GlowCone.Shade(axis, ToLightAt(Vector3.UnitZ, Vector3.UnitX, 80)));
            Assert.Equal(0f, GlowCone.Shade(axis, ToLightAt(Vector3.UnitZ, Vector3.UnitX, 180)));
            float half = GlowCone.Shade(axis, ToLightAt(Vector3.UnitZ, Vector3.UnitX, 55));
            Assert.InRange(half, 0.3f, 0.7f);

            // k と −cos外 × k は、設計の式のとおりです。
            double cosInner = Math.Cos(35 * Math.PI / 180), cosOuter = Math.Cos(75 * Math.PI / 180);
            Assert.Equal((float)(1 / (cosInner - cosOuter)), cone.K, 5);
            Assert.Equal((float)(-cosOuter / (cosInner - cosOuter)), cone.Offset, 5);
        }

        [Fact]
        public void LightsWithoutDirectionAreOneEverywhere()
        {
            // 路線の光源は (0, 0, 0, 1) を送るので、見え方は変わりません。
            Vector4 axis = GlowCone.None.Axis(Vector3.UnitZ);
            Assert.Equal(new Vector4(0, 0, 0, 1), axis);
            for (double angle = 0; angle <= 180; angle += 15)
                Assert.Equal(1f, GlowCone.Shade(axis, ToLightAt(Vector3.UnitZ, Vector3.UnitX, angle)));
        }

        [Fact]
        public void SameAngleAndOuterAngleIsAHardEdge()
        {
            GlowCone cone = GlowCone.FromAngles(30, 30);
            Assert.False(float.IsInfinity(cone.K) || float.IsNaN(cone.K));
            Vector4 axis = cone.Axis(Vector3.UnitZ);
            Assert.Equal(1f, GlowCone.Shade(axis, ToLightAt(Vector3.UnitZ, Vector3.UnitX, 29)));
            Assert.Equal(0f, GlowCone.Shade(axis, ToLightAt(Vector3.UnitZ, Vector3.UnitX, 31)));

            // 外側が内側より小さい値や、範囲の外の値は収めます。
            GlowCone clamped = GlowCone.FromAngles(50, 20);
            Assert.Equal(GlowCone.FromAngles(50, 50).K, clamped.K);
            Assert.Equal(GlowCone.FromAngles(0, 180).Offset, GlowCone.FromAngles(-5, 400).Offset);
        }

        [Fact]
        public void OuterAngle180ReachesEveryDirectionButStraightBack()
        {
            Vector4 axis = GlowCone.FromAngles(35, 180).Axis(Vector3.UnitZ);
            Assert.True(GlowCone.Shade(axis, ToLightAt(Vector3.UnitZ, Vector3.UnitX, 170)) > 0);
            Assert.Equal(0f, GlowCone.Shade(axis, ToLightAt(Vector3.UnitZ, Vector3.UnitX, 180)), 5);
        }
    }
}
