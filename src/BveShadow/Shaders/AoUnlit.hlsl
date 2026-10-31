// AO を受けない半透明の面 (光芒の板、Transparent で移した面、影を受けない指定のガラスなど) の上で、AO を消します。
// BVE はこれらの面を 2 回目に深度を書かずに描くので、AO の奥行きには載らず、奥の物の AO が板の上に乗ってしまいます。
// ならした AO の画像に、面が覆っている割合 (アルファ) で 1 (遮られていない) を混ぜます。重ね描きの影と同じ混ぜ方です。
// HAS_UV: モデルの頂点にテクスチャ座標があるときに定義します。

row_major float4x4 g_ModelToClip : register(c0);

// x: マテリアルのアルファ、y: テクスチャがあれば 1
float4 g_Params : register(c0);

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
};

struct PSInput
{
    float2 TexCoord : TEXCOORD0;
};

VSOutput VSMain(VSInput input)
{
    VSOutput output;
    output.Position = mul(float4(input.Position.xyz, 1), g_ModelToClip);
#ifdef HAS_UV
    output.TexCoord = input.TexCoord;
#else
    output.TexCoord = float2(0, 0);
#endif
    return output;
}

float4 PSMain(PSInput input) : COLOR0
{
    float alpha = g_Params.x;
#ifdef HAS_UV
    if (g_Params.y > 0.5) alpha *= tex2D(s_Diffuse, input.TexCoord).a;
#endif
    return float4(1, 1, 1, saturate(alpha));
}
