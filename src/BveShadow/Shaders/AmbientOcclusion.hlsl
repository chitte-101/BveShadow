// 画面の奥行きから、アンビエントオクルージョン (AO) を求めます。
// 各画素のまわりの半球に点を散らし、その点が手前の面に隠れている割合を数えます。
// 隅や物の根元、軒下のように、まわりに面が迫っている所ほど暗くなります。
// 座標変換済みの頂点 (XYZRHW) と組み合わせて使うので、ピクセルシェーダーだけです。
//
// ここでの座標は、カメラ空間の x, y と、前方を正にした奥行き z [m] です。
// AO_PACKED: 奥行きと面の向きを 1 枚の画像 (xyz が向き、w が奥行き) で受け取るときに定義します (AoDepth.hlsl と同じです)。
//   定義しないときは、奥行きを s_Depth の r、面の向きを s_Normal の rgb (× 0.5 + 0.5 で書いた値) で受け取ります。

float4 g_Projection : register(c0);   // x, y: 投影行列の 11, 22、z, w: 31, 32 に 34 を掛けたもの
float4 g_AoParams   : register(c1);   // x: 半径 [m]、y: 深度の許容差 [m]、z: 薄くし始める距離 [m]、w: 消える距離 [m]
float4 g_Pixel      : register(c2);   // x, y: 1 画素の大きさ (テクスチャ座標)、z, w: 幅と高さ [px]
float4 g_GuardMap   : register(c3);   // 画面のテクスチャ座標から奥行きの画像の座標へ: xy を掛けて zw を足します
float4 g_AoDebug    : register(c4);   // x: 1 なら AO の代わりに面の向きを色で出します (調査用)
float4 g_Fog        : register(c5);   // x: フォグ有効、y: 開始距離 [m]、z: 終了距離 [m]
float4 g_Guard      : register(c6);   // x, y: 奥行きの画像が、画面の何倍の範囲を写しているか (画面の外を余分に見ている分)

sampler2D s_Depth : register(s0);
#ifndef AO_PACKED
sampler2D s_Normal : register(s1);
#endif

static const float3 Kernel[12] =
{
    float3( 0.53,  0.12, 0.30), float3(-0.41,  0.38, 0.22), float3( 0.08, -0.62, 0.35),
    float3(-0.22, -0.18, 0.15), float3( 0.71, -0.33, 0.48), float3(-0.66, -0.47, 0.41),
    float3( 0.27,  0.74, 0.52), float3(-0.11,  0.21, 0.88), float3( 0.35, -0.12, 0.66),
    float3(-0.83,  0.15, 0.31), float3( 0.12,  0.43, 0.18), float3(-0.30, -0.80, 0.45),
};

// 奥行きの画像は、画面より上下左右に広い範囲を写しています。画面のすぐ外にある床や壁も、
// AO を求める手がかりにするためです。画面に収まる範囲だけだと、手前の下端では壁の根元の床が
// 画面の外にあり、壁の下の方が「隠れていない」と数えられて、AO が薄くなります。
// 以下の座標 (guv) は、その奥行きの画像の上の位置です。

// 書き出した奥行きです。
float Depth(float2 guv)
{
#ifdef AO_PACKED
    return tex2Dlod(s_Depth, float4(guv, 0, 0)).w;
#else
    return tex2Dlod(s_Depth, float4(guv, 0, 0)).r;
#endif
}

float3 ViewPosition(float2 guv, float z)
{
    // 奥行きの画像の NDC を、画面の NDC へ戻します。
    float2 ndc = float2(guv.x * 2 - 1, 1 - guv.y * 2) * g_Guard.xy;
    return float3((ndc.x - g_Projection.z) * z / g_Projection.x, (ndc.y - g_Projection.w) * z / g_Projection.y, z);
}

float2 ToUv(float3 p)
{
    float2 ndc = float2(p.x * g_Projection.x / p.z + g_Projection.z, p.y * g_Projection.y / p.z + g_Projection.w) / g_Guard.xy;
    return float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
}

float4 PSMain(float2 uv : TEXCOORD0) : COLOR0
{
    float2 guv = uv * g_GuardMap.xy + g_GuardMap.zw;
    float z = Depth(guv);
    if (z <= 0 || z >= g_AoParams.w) return float4(1, 1, 1, 1);

    float3 p = ViewPosition(guv, z);
#ifdef AO_PACKED
    float3 n = normalize(tex2Dlod(s_Depth, float4(guv, 0, 0)).xyz);
#else
    float3 n = normalize(tex2Dlod(s_Normal, float4(guv, 0, 0)).rgb * 2 - 1);
#endif
    if (g_AoDebug.x > 0.5) return float4(n * 0.5 + 0.5, 1);

    // 画素ごとに散らす向きを回し、少ない点数でも縞にならないようにします。後でならして消します。
    float2 pixel = floor(uv * g_Pixel.zw);
    float angle = frac(sin(dot(fmod(pixel, 4), float2(12.9898, 78.233))) * 43758.5453) * 6.2831853;
    float3 helper = abs(n.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0);
    float3 t0 = normalize(cross(helper, n));
    float3 b0 = cross(n, t0);
    float s, c;
    sincos(angle, s, c);
    float3 t = t0 * c + b0 * s;
    float3 b = cross(n, t);

    float radius = g_AoParams.x;
    float occlusion = 0;
    // 奥行きの画像の外やカメラの後ろに出た点は、隠れているかどうか分かりません。数えた点の数で割ります。
    // 12 で割ると、端の近くでは点が外に出た分だけ、AO が薄くなります。
    float counted = 0;
    [unroll]
    for (int i = 0; i < 12; i++)
    {
        float3 k = Kernel[i];
        float3 q = p + (t * k.x + b * k.y + n * k.z) * radius;
        if (q.z <= 0.1) continue;

        float2 quv = ToUv(q);
        if (any(quv < 0) || any(quv > 1)) continue;
        counted += 1;

        // 空 (何も描かれていない所) は遮るものがないので、数えるだけです。
        // AO を受けない面 (自己発光物など) は奥行きが負で書いてありますが、遮る物としては数えます。
        float sceneZ = abs(Depth(quv));
        if (sceneZ <= 0) continue;

        // 点より手前に面があれば遮られています。
        // 半径より奥行きが離れた面は数えません。人や柱の板のすぐ奥の床が、板に遮られたと数えられて
        // 板のまわりに黒い縁取りができるのを防ぎます。半径の半分までは全部、そこから半径までで薄れます。
        float range = saturate((radius - abs(z - sceneZ)) / (0.5 * radius));
        // 遠い面ほど奥行きの誤差が大きいので、許容差も距離に応じて増やします。
        occlusion += (sceneZ < q.z - g_AoParams.y - z * 0.003) ? range : 0;
    }

    // 数えた点が少なすぎると、ざらつきが目立つだけなので、4 点分を下限にします。
    float ao = 1 - occlusion / max(counted, 4.0);
    // 薄める範囲は、視線の向きの距離 z ではなく、カメラからのまっすぐな距離で決めます。カーブで向きが変わっても、横の物の AO が濃くなったり薄くなったりしません。
    // 両端で傾きが 0 になる形で薄めるので、薄くなり始めと消える所に帯の境目が見えません。消える距離より遠い画素は ao が 1 になります。
    float fade = saturate((length(p) - g_AoParams.z) / max(g_AoParams.w - g_AoParams.z, 1e-3));
    fade = fade * fade * (3 - 2 * fade);
    ao = lerp(ao, 1, fade);

    // BVE が霧で覆った面では、影と同じく AO も薄めます。霧に隠れた建物の隅が黒く浮かないようにします。
    if (g_Fog.x > 0.5) ao = lerp(1, ao, saturate((g_Fog.z - z) / max(g_Fog.z - g_Fog.y, 1e-3)));
    return float4(ao, ao, ao, 1);
}
