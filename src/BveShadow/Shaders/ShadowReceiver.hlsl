// BVE が描いた画面に、影の比率を乗算で重ねます。
// 出力は「影の部分の明るさ ÷ 日なたの明るさ」で、ブレンドは Dest × Src です。
// HAS_NORMAL: 頂点に法線があるときに定義します。
// HAS_UV: 頂点にテクスチャ座標があるときに定義します。

// ---- 頂点シェーダー定数 ----
row_major float4x4 g_ModelToClip : register(c0);
row_major float4x4 g_ModelToCamera : register(c4);

// ---- ピクセルシェーダー定数 ----
// カメラ空間 → 影マップアトラスのテクスチャ座標 (カスケードごと)
row_major float4x4 g_CameraToShadow0 : register(c0);
row_major float4x4 g_CameraToShadow1 : register(c4);
row_major float4x4 g_CameraToShadow2 : register(c8);
row_major float4x4 g_CameraToShadow3 : register(c12);
float4 g_CascadeFar : register(c16);      // 各カスケードの奥側の距離 [m]
float4 g_DepthBias : register(c17);       // 各カスケードの深度許容差 (影マップの深度単位)
float4 g_NormalOffset : register(c18);    // 各カスケードの法線方向のずらし量 [m]
float4 g_LightDir : register(c19);        // xyz: 光源へ向かう方向 (カメラ空間)
float4 g_BaseTerm : register(c20);        // rgb: Emissive + Ambient 成分、a: マテリアルのアルファ
float4 g_DirectTerm : register(c21);      // rgb: Diffuse × 光源の Diffuse、w: テクスチャの有無
float4 g_Params : register(c22);          // x: 影の濃さ、y: 薄くし始める距離、z: 消える距離、w: アルファの閾値
float4 g_Fog : register(c23);             // x: フォグ有効、y: 開始距離、z: 終了距離、w: BVE が使ったアルファテストの基準値 (0 なら抜かない)
float4 g_Atlas : register(c24);           // x: アトラスの幅 [px]、y: 高さ [px]、z: カスケード数、w: ぼかし幅 [テクセル]
float4 g_Forward : register(c25);         // x: カメラ空間で前方を指す Z の符号
float4 g_Debug : register(c26);           // x: 調査用表示 (0: 通常、1: カスケードと影の判定を色で表示)
float4 g_DepthRange : register(c27);      // 各カスケードの影マップの深度 0〜1 が表す長さ [m]
float4 g_Shadow : register(c28);          // x: 影をさらに暗くする割合、y: 日の当たらない向きの面を暗くする割合、z: 明るさの下限、w: 影の青み

sampler2D s_Diffuse : register(s0);
sampler2D s_Shadow : register(s1);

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
    float3 CameraPosition : TEXCOORD1;
    float3 CameraNormal : TEXCOORD2;
};

struct PSInput
{
    float2 TexCoord : TEXCOORD0;
    float3 CameraPosition : TEXCOORD1;
    float3 CameraNormal : TEXCOORD2;
};

VSOutput VSMain(VSInput input)
{
    VSOutput output;
    float4 position = float4(input.Position.xyz, 1);
    output.Position = mul(position, g_ModelToClip);
    output.CameraPosition = mul(position, g_ModelToCamera).xyz;
#ifdef HAS_NORMAL
    output.CameraNormal = mul(input.Normal, (float3x3)g_ModelToCamera);
#else
    output.CameraNormal = float3(0, 0, 0);
#endif
#ifdef HAS_UV
    output.TexCoord = input.TexCoord;
#else
    output.TexCoord = float2(0, 0);
#endif
    return output;
}

// 4×4 テクセルを双線形の重みで比較し、3×3 テクセル相当の柔らかい境界にします。
float SampleShadow(float3 shadowCoord, float tileIndex, float bias, out float nearestOccluder)
{
    nearestOccluder = 1;
    float2 atlasSize = g_Atlas.xy;
    float tileWidth = atlasSize.x / g_Atlas.z;
    float spread = g_Atlas.w;

    float2 texel = (shadowCoord.xy * atlasSize - 0.5) / spread;
    float2 base = floor(texel);
    float2 f = texel - base;

    float minX = tileIndex * tileWidth;
    float maxX = minX + tileWidth - 1;
    float receiverDepth = shadowCoord.z - bias;

    float sum = 0;
    float weightSum = 0;

    [unroll]
    for (float y = -1; y < 2.5; y++)
    {
        float wy = (y < -0.5) ? 1 - f.y : ((y > 1.5) ? f.y : 1);

        [unroll]
        for (float x = -1; x < 2.5; x++)
        {
            float wx = (x < -0.5) ? 1 - f.x : ((x > 1.5) ? f.x : 1);

            float2 p = floor((base + float2(x, y)) * spread + 0.5);
            p.x = clamp(p.x, minX, maxX);
            p.y = clamp(p.y, 0, atlasSize.y - 1);

            float occluderDepth = tex2Dlod(s_Shadow, float4((p + 0.5) / atlasSize, 0, 0)).r;
            float weight = wx * wy;
            sum += weight * step(receiverDepth, occluderDepth);
            weightSum += weight;
            if (occluderDepth < receiverDepth) nearestOccluder = min(nearestOccluder, occluderDepth);
        }
    }

    return sum / weightSum;
}

float4 PSMain(PSInput input) : COLOR0
{
    // テクスチャの抜けている部分には影を落としません。
    // 架線柱のように、透過 PNG の板で作られた物体の板全体が暗くなるのを防ぎます。
    float coverage = saturate(g_BaseTerm.a);
#ifdef HAS_UV
    if (g_DirectTerm.w > 0.5)
    {
        float textureAlpha = tex2D(s_Diffuse, input.TexCoord).a * g_BaseTerm.a;
        if (g_Fog.w > 0) clip(textureAlpha - g_Fog.w);
        coverage = saturate(textureAlpha);
    }
#endif

    float depth = input.CameraPosition.z * g_Forward.x;

#ifdef HAS_NORMAL
    float3 normal = normalize(input.CameraNormal);
    float nDotL = saturate(dot(normal, g_LightDir.xyz));
#else
    float3 normal = float3(0, 0, 0);
    float nDotL = 1;
#endif

    bool debugView = g_Debug.x > 0.5;
    bool visibilityView = g_Debug.x > 1.5;

    // 最後のカスケードの手前で、影も陰影の足しこみも徐々に消します。
    float fade = saturate((g_Params.z - depth) / max(g_Params.z - g_Params.y, 1e-3));
    if (fade <= 0)
    {
        return visibilityView ? float4(0.2, 0.2, 0.2, 1) : float4(1, 1, 1, 1);
    }

    float visibility = 1;
    float nearestOccluder = 1;
    float tileIndex = 0;
    float3 shadowCoord = float3(0, 0, 0);
    bool outside = true;

    // 光源に背を向けた面は影マップを引く必要がありません。BVE の陰影ですでに暗くなっています。
    if (nDotL > 0)
    {
        float4x4 cameraToShadow;
        float bias;
        float offset;

        if (depth < g_CascadeFar.x)
        {
            cameraToShadow = g_CameraToShadow0; tileIndex = 0; bias = g_DepthBias.x; offset = g_NormalOffset.x;
        }
        else if (depth < g_CascadeFar.y)
        {
            cameraToShadow = g_CameraToShadow1; tileIndex = 1; bias = g_DepthBias.y; offset = g_NormalOffset.y;
        }
        else if (depth < g_CascadeFar.z)
        {
            cameraToShadow = g_CameraToShadow2; tileIndex = 2; bias = g_DepthBias.z; offset = g_NormalOffset.z;
        }
        else
        {
            cameraToShadow = g_CameraToShadow3; tileIndex = 3; bias = g_DepthBias.w; offset = g_NormalOffset.w;
        }
        tileIndex = min(tileIndex, g_Atlas.z - 1);

        // 光に対して寝ている面ほど、1 テクセルの中で深度が大きく変わります。
        // 許容差とずらし量を傾きに応じて増やし、自分自身への影 (縞) が出ないようにします。
        float slope = saturate(1 - nDotL);
        bias *= 1 + 6 * slope;
        offset *= 1 + 3 * slope;

        float3 position = input.CameraPosition + normal * offset;
        shadowCoord = mul(float4(position, 1), cameraToShadow).xyz;

        // 影マップの範囲外は、端のテクセルを引き伸ばすと偽の影が出るため、日なたとして扱います。
        float2 tileUv = float2(shadowCoord.x * g_Atlas.z - tileIndex, shadowCoord.y);
        outside = any(tileUv < 0) || any(tileUv > 1) || shadowCoord.z < 0 || shadowCoord.z > 1;
        visibility = outside ? 1 : SampleShadow(shadowCoord, tileIndex, bias, nearestOccluder);
    }

    if (visibilityView)
    {
        // 光源から見えている割合だけを表します。青は光源に背を向けた面、赤紫は影マップの範囲外です。
        if (nDotL <= 0) return float4(0, 0, 1, 1);
        if (outside) return float4(1, 0, 1, 1);
        if (visibility > 0.999) return float4(1, 1, 1, 1);

        // 影のときは、遮っている物体が受け手から光源の向きに何 m 離れているかを色で表します。
        // 赤 0.2 m 未満 (自分自身)、橙 2 m 未満、緑 10 m 未満、水色 50 m 未満、黄 50 m 以上。
        float range = (tileIndex < 0.5) ? g_DepthRange.x : ((tileIndex < 1.5) ? g_DepthRange.y : ((tileIndex < 2.5) ? g_DepthRange.z : g_DepthRange.w));
        float gap = (shadowCoord.z - nearestOccluder) * range;
        if (gap < 0.2) return float4(1, 0, 0, 1);
        if (gap < 2) return float4(1, 0.6, 0, 1);
        if (gap < 10) return float4(0, 0.8, 0, 1);
        if (gap < 50) return float4(0, 0.9, 0.9, 1);
        return float4(1, 1, 0, 1);
    }

    if (debugView)
    {
        // 赤・緑・青・黄でカスケードを、明るさで影の判定 (暗い = 影) を表します。
        // 光源に背を向けた面は紫、影マップの範囲外は白黒の縞で表します。
        if (nDotL <= 0) return float4(0.6, 0.3, 0.8, 1);
        if (outside) return float4(frac(depth * 0.5) < 0.5 ? float3(1, 1, 1) : float3(0.2, 0.2, 0.2), 1);

        float3 tint = (tileIndex < 0.5) ? float3(1, 0.45, 0.45)
            : ((tileIndex < 1.5) ? float3(0.45, 1, 0.45)
            : ((tileIndex < 2.5) ? float3(0.45, 0.45, 1) : float3(1, 1, 0.45)));
        return float4(tint * (0.25 + 0.75 * visibility), 1);
    }

    float occlusion = g_Params.x * (1 - visibility) * fade;

    float3 lit = saturate(g_BaseTerm.rgb + g_DirectTerm.rgb * nDotL);
    float3 shadowed = saturate(g_BaseTerm.rgb + g_DirectTerm.rgb * (nDotL * (1 - occlusion)));
    float3 factor = (lit > 1e-4) ? shadowed / max(lit, 1e-4) : float3(1, 1, 1);

    // 面の明るさのうち、直射光が占める割合です。自己発光や環境光だけで光っている面は 0 に近くなります。
    // 信号機や室内灯のような面を暗くしないために使います。
    float3 full = saturate(g_BaseTerm.rgb + g_DirectTerm.rgb);
    float sunShare = saturate(dot(g_DirectTerm.rgb, float3(1, 1, 1)) / max(dot(full, float3(1, 1, 1)), 1e-4));

    // BVE の固定機能ライティングは環境光が強く、直射光を取り除いただけでは影がほとんど見えません。
    // 影の部分と、光源に背を向けた面を、設定した分だけさらに暗くします。
    factor *= 1 - g_Shadow.x * occlusion * sunShare;
    factor *= 1 - g_Shadow.y * (1 - nDotL) * fade * sunShare;

    // 影に青みを足します。空からの光だけで照らされた日陰の色に近づきます。
    factor = 1 - (1 - factor) * float3(1 + 0.3 * g_Shadow.w, 1, 1 - 0.5 * g_Shadow.w);

    // 暗くしすぎないための下限です。トンネルの中のように、画面全体が影になる場所で効きます。
    factor = max(factor, g_Shadow.z);

    // 抜けている部分は影も抜けます。
    factor = 1 - (1 - factor) * coverage;

    float fogVisibility = 1;
    if (g_Fog.x > 0.5)
    {
        fogVisibility = saturate((g_Fog.z - depth) / max(g_Fog.z - g_Fog.y, 1e-3));
    }
    factor = 1 - (1 - factor) * fogVisibility;

    return float4(factor, 1);
}
