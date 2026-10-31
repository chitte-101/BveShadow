// 床下などの疑似影の板を、影の比率 (影マスク) へ掛けて描きます (FakeShadows = merge)。
// 板は真っ黒なので、BVE が描くと下の色は (1 − アルファ) 倍になります。同じ値を影の比率に掛ければ、
// 「地面に影を落としてから、その上に半透明の板を重ねた」のと同じ見た目になり、縁もアルファのとおりにぼけます。
// ブレンドは Dest × Src です。
// HAS_NORMAL: 頂点に法線があるときに定義します (使いませんが、頂点の形式に合わせます)。
// HAS_UV: 頂点にテクスチャ座標があるときに定義します。

// ---- 頂点シェーダー定数 ----
row_major float4x4 g_ModelToClip : register(c0);
row_major float4x4 g_ModelToCamera : register(c4);

// ---- ピクセルシェーダー定数 ----
float4 g_Board : register(c0);   // x: マテリアルのアルファ、y: テクスチャがあれば 1、z: フォグが有効なら 1、w: カメラ空間で前方を指す Z の符号
float4 g_Fog : register(c1);     // x: フォグの開始距離、y: 終了距離

sampler2D s_Diffuse : register(s0);

struct VSInput
{
    float4 Position : POSITION;
#ifdef HAS_NORMAL
    float3 Normal : NORMAL;
#endif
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

VSOutput VSMain(VSInput input)
{
    VSOutput output;
    float4 position = float4(input.Position.xyz, 1);
    output.Position = mul(position, g_ModelToClip);
    output.Depth = mul(position, g_ModelToCamera).z;
#ifdef HAS_UV
    output.TexCoord = input.TexCoord;
#else
    output.TexCoord = float2(0, 0);
#endif
    return output;
}

float4 PSMain(float2 texCoord : TEXCOORD0, float depth : TEXCOORD1) : COLOR0
{
    float alpha = g_Board.x;
    if (g_Board.y > 0.5) alpha *= tex2D(s_Diffuse, texCoord).a;

    // 霧の中では、BVE が板の黒も霧の色へ寄せるので、その分だけ薄くします。
    if (g_Board.z > 0.5)
    {
        float distance = depth * g_Board.w;
        alpha *= saturate((g_Fog.y - distance) / max(g_Fog.y - g_Fog.x, 1e-3));
    }
    float ratio = 1 - saturate(alpha);
    return float4(ratio, ratio, ratio, 1);
}
