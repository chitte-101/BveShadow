// 光源から見た深度を影マップ (R32F) に書き込みます。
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

// x: BVE が使ったアルファテストの基準値 (0 なら抜かない)、y: マテリアルのアルファ
float4 g_AlphaParams : register(c4);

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
    float4 position = float4(input.Position.xyz, 1);
#ifdef INSTANCED
    float4 camera = float4(dot(position, input.ModelToCamera0), dot(position, input.ModelToCamera1), dot(position, input.ModelToCamera2), 1);
    output.Position = mul(camera, g_CameraToLightClip);
#else
    output.Position = mul(position, g_ModelToLightClip);
#endif
    // Direct3D 9 では画素の中心が半画素ずれています。受け側が引く位置と合わせておかないと、
    // 影マップ全体が半テクセルずれ、そのぶん許容差を大きく取る必要が出ます。
    output.Position.xy += float2(-1, 1) * g_HalfPixel.x * output.Position.w;
#ifdef HAS_UV
    output.TexCoord = input.TexCoord;
#else
    output.TexCoord = float2(0, 0);
#endif
    // 正射影なので w は 1 です。光源側へ飛び出した頂点が近平面で落ちると、
    // 高い建物の長い影の先が欠けます。手前で止めて、遮るものとして残します。
    output.Position.z = max(output.Position.z, 0);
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
