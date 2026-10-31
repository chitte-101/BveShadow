// 画面ぶんの影マスクを、そのまま画面へ掛けるためのピクセルシェーダーです。
// アンビエントオクルージョン (AO) を使うときは、ここで一緒に掛けます。
// 座標変換済みの頂点 (XYZRHW) と組み合わせて使います。

sampler2D s_Mask : register(s0);
sampler2D s_Ao : register(s1);
sampler2D s_Sunlit : register(s2);   // 1 画素。自列車から太陽が見えている割合です。

// x: AO の濃さ (0 で使わない。1 を超えると強調します)、y: 日なたの面に効かせる割合
float4 g_Ao : register(c0);   // x: AO の強さ、y: 日なたでの効き、z: 出力に掛ける倍率 (2 倍乗算の合成では 0.5)
float4 g_Sunlit : register(c1);   // x, y: 地上らしさに重ねる路線の指定の Underground (K、C)。区間の外は 1 と 0 です

float4 PSMain(float2 texCoord : TEXCOORD0) : COLOR0
{
    float3 mask = tex2D(s_Mask, texCoord).rgb;
    if (g_Ao.x <= 0) return float4(mask * g_Ao.z, 1);

    // AO は回り込む光をさえぎる効果なので、直射光の当たる面には弱く、日陰の面に強く効かせます。
    float ao = tex2D(s_Ao, texCoord).r;
    // 地下のように日の差さない場所では、どの面も回り込む光だけで照らされているので、全部の濃さで効かせます。
    float shade = saturate((1 - dot(mask, float3(0.333, 0.333, 0.334))) / 0.4);
    // 路線の指定で地下と宣言した所では、SunProbe の判定によらず日の差さない場所として扱います (K、C を重ねます)。
    shade = max(shade, 1 - saturate(tex2D(s_Sunlit, float2(0.5, 0.5)).r * g_Sunlit.x + g_Sunlit.y));
    float weight = g_Ao.x * lerp(g_Ao.y, 1, shade);
    // 濃さを AO のべき乗にします。1 までは素直に暗くなり、1 を超えると暗い所ほど強調されます。
    // 掛け算で外挿すると負になるので、べき乗で 0 に近づけるだけにします。
    return float4(mask * pow(saturate(ao), weight) * g_Ao.z, 1);
}
