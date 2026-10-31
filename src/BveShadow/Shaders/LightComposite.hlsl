// 局所光の光を画面に足します (局所光の試作)。
// 光は一度、影のマスクと同じ大きさの面に「置き換え」で描いてあります。重なった面 (隣り合うブロックの線路の板の縁など) で
// 光が 2 回足されて筋になるのを防ぐためです。ここで 1 回だけ加算します。

sampler2D s_Light : register(s0);

float4 PSMain(float2 texCoord : TEXCOORD0) : COLOR0
{
    return float4(tex2D(s_Light, texCoord).rgb, 1);
}
