using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.RegularExpressions;

using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>
    /// 局所光のシェーダー (LocalLight.hlsl) が、Core の式 (GlowCone・HeadlightFrame) と同じ約束で書かれているかの試験です (車両の仕様 10.3)。
    /// シェーダーはコンパイルせず、ソースを読んで確かめます (命令枠は tools/check-shaders.ps1 が確かめます)。
    /// </summary>
    public class LocalLightShaderTests
    {
        private static string Source => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LocalLight.hlsl"));

        [Fact]
        public void LightAxisIsDeclaredWithItsRegister()
        {
            string source = Source;
            // 向きの項は c50〜c65 です。番号を決めないと、fxc が宣言の無い番号に数の定数 (def) を置き、CPU から送った値とぶつかります。
            Assert.Contains("float4 g_LightAxis[16] : register(c50);", source);
            // にじみの向きの項は GlowCone.Shade と同じ式です: saturate(dot(−L, axis.xyz) + axis.w)。
            Assert.Contains("float cone = saturate(dot(-direction, axis.xyz) + axis.w);", source);
            Assert.Contains("lamps += color.rgb * (falloff * facing * cone);", source);
            // 前照灯の 2 灯目は重みで混ぜ、届かない画素は飛ばします。
            Assert.Contains("beams = lerp(beams, Headlight(g_HeadPos2.xyz, p, normal), g_HeadPos2.w);", source);
            Assert.Contains("[branch] if (headPower > 1e-4)", source);
            // 点光源の繰り返しは、番号を固定して展開したままです ([loop] にすると定数の引き方が遅くなります)。
            Assert.Contains("[unroll] for (int i = 0; i < 16; i++)", source);
        }

        [Fact]
        public void EveryConstantHasItsOwnRegisters()
        {
            // 定数はすべて register(cN) で番号を決め、ピクセルシェーダーの定数どうしで番号が重なりません (頂点シェーダーの定数は別の番号の組です)。
            var used = new Dictionary<int, string>();
            var declaration = new Regex(@"^\s*(?:row_major\s+)?float(4|4x4)\s+(g_\w+)(?:\[(\d+)\])?\s*:\s*register\(c(\d+)\)\s*;", RegexOptions.Multiline);
            var any = new Regex(@"^\s*(?:row_major\s+)?float\w*\s+g_\w+", RegexOptions.Multiline);
            string all = Source;
            Assert.Equal(any.Matches(all).Count, declaration.Matches(all).Count);
            int pixel = all.IndexOf("// ---- ピクセルシェーダー定数 ----", StringComparison.Ordinal);
            Assert.True(pixel > 0);
            string source = all.Substring(pixel);
            foreach (Match match in declaration.Matches(source))
            {
                int rows = match.Groups[1].Value == "4x4" ? 4 : 1;
                int count = match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : 1;
                int start = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
                for (int r = start; r < start + rows * count; r++)
                {
                    Assert.False(used.ContainsKey(r), $"c{r} を {match.Groups[2].Value} と {(used.ContainsKey(r) ? used[r] : null)} が使っています。");
                    used[r] = match.Groups[2].Value;
                }
            }
            // ps_3_0 の定数は c0〜c223 です。
            Assert.All(used.Keys, r => Assert.InRange(r, 0, 223));
            Assert.Equal("g_LightAxis", used[50]);
            Assert.Equal("g_LightAxis", used[65]);
        }

        [Fact]
        public void GlowConeMatchesTheShaderAndTheReference()
        {
            // 光軸から θ だけ外れた面の向きの項です。Angle の内側は 1、OuterAngle の外は 0、その間はなめらかに下がります。
            GlowCone cone = GlowCone.FromAngles(35, 75);
            Vector3 axis = Vector3.Normalize(new Vector3(0.1f, -0.2f, 1f));
            Vector4 sent = cone.Axis(axis);
            foreach (double degrees in new[] { 0.0, 20.0, 35.0, 50.0, 74.0, 90.0, 150.0 })
            {
                // 光源から面への向きを光軸から degrees だけ回し、シェーダーの direction (面から光源への向き) にします。
                Vector3 side = Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitY));
                double radians = degrees * Math.PI / 180;
                Vector3 toSurface = Vector3.Normalize(axis * (float)Math.Cos(radians) + side * (float)Math.Sin(radians));
                Vector3 direction = -toSurface;
                float shader = GlowCone.Shade(sent, direction);
                float reference = GlowCone.Reference(axis, 35, 75, direction);
                Assert.Equal(reference, shader, 4);
                if (degrees <= 35) Assert.Equal(1f, shader, 4);
                if (degrees >= 75) Assert.Equal(0f, shader, 4);
            }
            // 路線の光源 (向きの無い光) は、どの向きにも 1 です。
            Assert.Equal(1f, GlowCone.Shade(GlowCone.None.Axis(axis), Vector3.UnitX));
        }
    }
}
