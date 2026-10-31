// 明るいところだけを取り出して、ぼかします。
// 横方向と縦方向に 2 回かけることで、少ない回数で広がりのあるにじみになります。
// 画面を 4 分の 1 に縮めた絵に対してかけるので、負荷はほとんどありません。
// 座標変換済みの頂点 (XYZRHW) と組み合わせて使うので、ピクセルシェーダーだけです。

float4 g_Pass : register(c0);   // xy: 1 歩ずらす量、z: 取り出す明るさの下限、w: 1 なら下限で切る

sampler2D s_Source : register(s0);

// 中心から 4 歩ぶんの、なだらかな重みです。
static const float Weights[5] = { 0.2270270, 0.1945946, 0.1216216, 0.0540541, 0.0162162 };

float3 Fetch(float2 uv)
{
    float3 color = tex2D(s_Source, uv).rgb;

    // 下限より明るい分だけを残します。信号や灯り、空や太陽だけが残ります。
    // 判定は明るさで行い、色はそのまま残します。チャンネルごとに引くと、
    // 青い空から赤だけが消えるようなことが起き、色が変わってしまいます。
    float luma = dot(color, float3(0.299, 0.587, 0.114));
    float weight = max(luma - g_Pass.z, 0) / max(1 - g_Pass.z, 0.001);
    return lerp(color, color * weight, g_Pass.w);
}

float4 PSMain(float2 texCoord : TEXCOORD0) : COLOR0
{
    float3 sum = Fetch(texCoord) * Weights[0];

    [unroll]
    for (int i = 1; i < 5; i++)
    {
        float2 offset = g_Pass.xy * i;
        sum += Fetch(texCoord + offset) * Weights[i];
        sum += Fetch(texCoord - offset) * Weights[i];
    }

    return float4(sum, 1);
}
