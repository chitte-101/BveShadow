// ガラスのような半透明の面が、光をどれだけ通すかを影マップと同じ配置で書き込みます。
// 書き込み先は白で消しておき、ブレンドは Dest × Src にします。重なったガラスは掛け算になります。
// どのガラスより奥にあるかは、別に書いたガラスの深度で受け側が判定します。
// HAS_UV: モデルの頂点にテクスチャ座標があるときに定義します。
// INSTANCED: 同じモデルを何か所もまとめて描く (インスタンス) ときに定義します。モデル座標からカメラ空間への変換は
//   置き場所ごとの頂点 (TEXCOORD4〜6、変換の 1〜3 列目) で受け取り、c0〜c3 はカメラ空間から光源のクリップ空間への変換になります。

#ifdef INSTANCED
row_major float4x4 g_CameraToLightClip : register(c0);
#else
row_major float4x4 g_ModelToLightClip : register(c0);
#endif

// x: 影マップ 1 タイルの 1 画素の幅をクリップ空間で表した値の半分 (1 / 解像度)
float4 g_HalfPixel : register(c4);

// x: ガラスが光をさえぎる強さ、y: マテリアルのアルファ、z: テクスチャがあれば 1
float4 g_GlassParams : register(c4);

sampler2D s_Diffuse : register(s0);

struct VSInput
{
    float4 Position : POSITION;
#ifdef HAS_UV
    float2 TexCoord : TEXCOORD0;
#endif
#ifdef INSTANCED
    // モデル座標からカメラ空間への変換の 1〜3 列目です。4 列目は (0, 0, 0, 1) です。
    float4 ModelToCamera0 : TEXCOORD4;
    float4 ModelToCamera1 : TEXCOORD5;
    float4 ModelToCamera2 : TEXCOORD6;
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
    float4 position = float4(input.Position.xyz, 1);
#ifdef INSTANCED
    float4 camera = float4(dot(position, input.ModelToCamera0), dot(position, input.ModelToCamera1), dot(position, input.ModelToCamera2), 1);
    output.Position = mul(camera, g_CameraToLightClip);
#else
    output.Position = mul(position, g_ModelToLightClip);
#endif
    output.Position.xy += float2(-1, 1) * g_HalfPixel.x * output.Position.w;
#ifdef HAS_UV
    output.TexCoord = input.TexCoord;
#else
    output.TexCoord = float2(0, 0);
#endif
    output.Position.z = max(output.Position.z, 0);
    return output;
}

float4 PSMain(PSInput input) : COLOR0
{
    float alpha = g_GlassParams.y;
#ifdef HAS_UV
    if (g_GlassParams.z > 0.5) alpha *= tex2D(s_Diffuse, input.TexCoord).a;
#endif
    float through = 1 - saturate(alpha) * g_GlassParams.x;
    return float4(through, through, through, 1);
}
