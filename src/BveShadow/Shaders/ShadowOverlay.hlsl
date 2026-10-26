// 調査用: 影マップアトラスを画面の左上に白黒で表示します。白が遠く、黒が光源に近い物体です。
// 座標変換済みの頂点 (XYZRHW) と組み合わせて使うので、ピクセルシェーダーだけです。

sampler2D s_Shadow : register(s0);

float4 PSMain(float2 texCoord : TEXCOORD0) : COLOR0
{
    float depth = tex2D(s_Shadow, texCoord).r;
    return float4(depth, depth, depth, 1);
}
