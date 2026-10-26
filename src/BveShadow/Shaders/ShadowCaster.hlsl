// 光源から見た深度を影マップ (R32F) に書き込みます。
// HAS_UV: モデルの頂点にテクスチャ座標があるときに定義します。

row_major float4x4 g_ModelToLightClip : register(c0);

// x: BVE が使ったアルファテストの基準値 (0 なら抜かない)、y: マテリアルのアルファ
float4 g_AlphaParams : register(c4);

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
    float Depth : TEXCOORD1;
};

struct PSInput
{
    float2 TexCoord : TEXCOORD0;
    float Depth : TEXCOORD1;
};

VSOutput VSMain(VSInput input)
{
    VSOutput output;
    output.Position = mul(float4(input.Position.xyz, 1), g_ModelToLightClip);
#ifdef HAS_UV
    output.TexCoord = input.TexCoord;
#else
    output.TexCoord = float2(0, 0);
#endif
    output.Depth = output.Position.z / output.Position.w;
    return output;
}

float4 PSMain(PSInput input) : COLOR0
{
#ifdef HAS_UV
    if (g_AlphaParams.x > 0)
    {
        // 縮小された絵ではアルファがぼけて板全体が残るため、元の大きさの絵で判定します。
        clip(tex2Dlod(s_Diffuse, float4(input.TexCoord, 0, 0)).a * g_AlphaParams.y - g_AlphaParams.x);
    }
#endif
    return float4(input.Depth, 0, 0, 1);
}
