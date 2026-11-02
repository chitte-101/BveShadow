// アンビエントオクルージョン (AO) のために、画面の各画素の面の向きと奥行き [m] を書き出します。
// 画面の外も少し見ておくため、画面より広い範囲を、専用の深度バッファで描きます。いちばん手前の面が残ります。
// 面の向きは三角形そのものの向き (画素の位置の差) から求めます。奥行きの画像から後で求めると、
// 斜めから見た面で向きがぶれて縞になるためです。
// HAS_UV: モデルの頂点にテクスチャ座標があるときに定義します。
// INSTANCED: 同じモデルを何か所もまとめて描く (インスタンス) ときに定義します。モデル座標からカメラ空間への変換は
//   置き場所ごとの頂点 (TEXCOORD4〜6、変換の 1〜3 列目) で受け取り、c0〜c3 はカメラ空間からクリップ空間への変換になります (c4〜c7 は使いません)。

#ifdef INSTANCED
row_major float4x4 g_CameraToClip : register(c0);
#else
row_major float4x4 g_ModelToClip : register(c0);
row_major float4x4 g_ModelToCamera : register(c4);
#endif
float4 g_VertexParams : register(c8);   // x: カメラ空間で前方を指す Z の符号

// x: アルファで抜く基準値 (0 なら抜かない)、y: マテリアルのアルファ、z: テクスチャがあれば 1
float4 g_DepthParams : register(c0);

// x: 1 なら、AO を受けない面です (自己発光物や、影を受けない指定の面)。奥行きを負の値で書いて印にします。
// 奥行きの大きさはそのままなので、周りの面の AO では遮る物として数えます (自己発光物も AO は出します)。
float4 g_DepthFlags : register(c1);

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
    float3 ViewPosition : TEXCOORD1;
};

struct PSInput
{
    float2 TexCoord : TEXCOORD0;
    float3 ViewPosition : TEXCOORD1;
};

VSOutput VSMain(VSInput input)
{
    VSOutput output;
    float4 position = float4(input.Position.xyz, 1);
#ifdef INSTANCED
    float3 camera = float3(dot(position, input.ModelToCamera0), dot(position, input.ModelToCamera1), dot(position, input.ModelToCamera2));
    output.Position = mul(float4(camera, 1), g_CameraToClip);
#else
    output.Position = mul(position, g_ModelToClip);
    float3 camera = mul(position, g_ModelToCamera).xyz;
#endif
    // AO の計算と同じく、カメラ空間の x, y と、前方を正にした奥行きで表します。
    output.ViewPosition = float3(camera.xy, camera.z * g_VertexParams.x);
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
    if (g_DepthParams.x > 0 && g_DepthParams.z > 0.5)
    {
        clip(tex2D(s_Diffuse, input.TexCoord).a * g_DepthParams.y - g_DepthParams.x);
    }
#endif
    float3 p = input.ViewPosition;
    float3 n = normalize(cross(ddy(p), ddx(p)));
    // カメラの側を向くようにそろえます。
    if (dot(n, -p) < 0) n = -n;
    return float4(n, g_DepthFlags.x > 0.5 ? -p.z : p.z);
}
