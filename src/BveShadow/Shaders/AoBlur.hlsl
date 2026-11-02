// アンビエントオクルージョン (AO) を 4×4 画素でならします。
// 散らす向きを 4×4 画素ごとに回しているので、この範囲でならすと縞が消えます。
// 向きの違う面や、奥行きが 5% 以上違う画素は混ぜず、物の縁で AO がにじまないようにします。
// 奥行きの差を画素ごとの絶対値で見ると、斜めから見た面では隣どうしでも差が大きく、
// ならせずに縞が残ります。
// 座標変換済みの頂点 (XYZRHW) と組み合わせて使うので、ピクセルシェーダーだけです。
// AO_PACKED: 奥行きと面の向きを 1 枚の画像 (xyz が向き、w が奥行き) で受け取るときに定義します (AoDepth.hlsl と同じです)。
//   定義しないときは、奥行きを s_Depth の r、面の向きを s_Normal の rgb (× 0.5 + 0.5 で書いた値) で受け取ります。

float4 g_Pixel : register(c0);   // x, y: 1 画素の大きさ (テクスチャ座標)
float4 g_GuardMap : register(c1);   // 画面のテクスチャ座標から、画面の外まで写した奥行きの画像の座標へ: xy を掛けて zw を足します

sampler2D s_Ao : register(s0);
sampler2D s_Depth : register(s1);
#ifndef AO_PACKED
sampler2D s_Normal : register(s2);
#endif

// 奥行きの画像の座標 guv の、面の向き (xyz) と奥行き (w) です。
// 分けた 2 枚は、段を 1 つしか持たない画像を点で引くので、tex2D でも tex2Dlod と同じテクセルを読みます。
// 命令の枠が少ない tex2D で引き、1 枚の画像を引いていたときより枠を増やしません。
float4 Surface(float2 guv)
{
#ifdef AO_PACKED
    return tex2Dlod(s_Depth, float4(guv, 0, 0));
#else
    return float4(tex2D(s_Normal, guv).rgb * 2 - 1, tex2D(s_Depth, guv).r);
#endif
}

float4 PSMain(float2 uv : TEXCOORD0) : COLOR0
{
    float4 center = Surface(uv * g_GuardMap.xy + g_GuardMap.zw);
    float z = center.w;
    if (z <= 0) return float4(1, 1, 1, 1);

    float sum = 0;
    float weightSum = 0;
    [unroll]
    for (int y = -2; y < 2; y++)
    {
        [unroll]
        for (int x = -2; x < 2; x++)
        {
            float2 at = uv + float2(x, y) * g_Pixel.xy;
            float4 other = Surface(at * g_GuardMap.xy + g_GuardMap.zw);
            float weight = other.w > 0 && dot(other.xyz, center.xyz) > 0.8
                ? saturate(1 - abs(other.w - z) / (0.05 * z)) : 0;
            sum += tex2Dlod(s_Ao, float4(at, 0, 0)).r * weight;
            weightSum += weight;
        }
    }

    float ao = weightSum > 0 ? sum / weightSum : 1;
    return float4(ao, ao, ao, 1);
}
