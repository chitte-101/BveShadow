// 画面ぶんの影マスクを、そのまま画面へ掛けるためのピクセルシェーダーです。
// 座標変換済みの頂点 (XYZRHW) と組み合わせて使います。

sampler2D s_Mask : register(s0);

float4 PSMain(float2 texCoord : TEXCOORD0) : COLOR0
{
    return float4(tex2D(s_Mask, texCoord).rgb, 1);
}
