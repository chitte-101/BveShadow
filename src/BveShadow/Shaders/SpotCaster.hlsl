// 前照灯から見た影マップ (R32F) を書きます (局所光の試作)。
// 前照灯の位置から透視で見て、前照灯からの距離 ÷ 届く距離 (0〜1) を書き込みます。
// 距離は画素ごとに求めます。頂点ごとの距離を補間すると、大きな地面の板では遠めにずれて、影が欠けます。
// HAS_UV: モデルの頂点にテクスチャ座標があるときに定義します。

// ---- 頂点シェーダー定数 ----
row_major float4x4 g_ModelToSpotClip : register(c0);
row_major float4x4 g_ModelToSpotView : register(c4);

// ---- ピクセルシェーダー定数 ----
float4 g_AlphaParams : register(c0);    // x: BVE が使ったアルファテストの基準値 (0 なら抜かない)、y: マテリアルのアルファ
float4 g_SpotRange : register(c1);      // x: 1 / 届く距離

sampler2D s_Diffuse : register(s0);

struct VSInput
{
    float4 Position : POSITION;
#ifdef HAS_UV
    float2 TexCoord : TEXCOORD0;
#endif
};

struct VSOutput
{
    float4 Position : POSITION;
    float2 TexCoord : TEXCOORD0;
    float3 SpotView : TEXCOORD1;
};

struct PSInput
{
    float2 TexCoord : TEXCOORD0;
    float3 SpotView : TEXCOORD1;
};

VSOutput VSMain(VSInput input)
{
    VSOutput output;
    float4 position = float4(input.Position.xyz, 1);
    output.Position = mul(position, g_ModelToSpotClip);
    output.SpotView = mul(position, g_ModelToSpotView).xyz;
#ifdef HAS_UV
    output.TexCoord = input.TexCoord;
#else
    output.TexCoord = float2(0, 0);
#endif
    return output;
}

float4 PSMain(PSInput input) : COLOR0
{
#ifdef HAS_UV
    // 縮小された絵ではアルファがぼけて板全体が残るため、元の大きさの絵で判定します。
    if (g_AlphaParams.x > 0) clip(tex2Dlod(s_Diffuse, float4(input.TexCoord, 0, 0)).a * g_AlphaParams.y - g_AlphaParams.x);
#endif
    return float4(saturate(length(input.SpotView) * g_SpotRange.x), 0, 0, 1);
}
