// 時刻による変化で、空 (背景) の絵に色を掛けます。夕方は地平線を橙に、夜は全体を暗い青にします。
// BVE は背景を描いたあと深度を消すので、深度が 1 のまま残っている画素が空です。
// 全画面の板を深度 1 で描き、深度テスト (以下) を通った画素だけに掛けます。
// 合成は 2 倍乗算 (元の色 × 出力 × 2) なので、出力は半分にして渡します。太陽のまわりは 2 倍まで明るくできます。

float4 g_View : register(c0);     // x: 投影の横の倍率、y: 縦の倍率、z: 前方を指す Z の符号
float4 g_Up : register(c1);       // xyz: 真上 (カメラ空間)
float4 g_Sun : register(c2);      // xyz: 太陽へ向かう向き (カメラ空間)、w: 太陽のまわりを明るくする強さ
float4 g_Horizon : register(c3);  // rgb: 地平線側に掛ける色
float4 g_Zenith : register(c4);   // rgb: 天頂側に掛ける色
float4 g_Glow : register(c5);     // rgb: 太陽のまわりの色

float4 PSMain(float2 texCoord : TEXCOORD0) : COLOR0
{
    float2 ndc = float2(texCoord.x * 2 - 1, 1 - texCoord.y * 2);
    float3 ray = normalize(float3(ndc.x / g_View.x, ndc.y / g_View.y, g_View.z));

    float height = dot(ray, g_Up.xyz);
    float3 color = lerp(g_Horizon.rgb, g_Zenith.rgb, smoothstep(-0.05, 0.45, height));

    // 太陽のまわりは、低い太陽のときだけ明るく暖かくします。
    float toward = saturate(dot(ray, g_Sun.xyz));
    color += g_Glow.rgb * (g_Sun.w * pow(toward, 10)) * smoothstep(-0.15, 0.05, height);

    return float4(saturate(color * 0.5), 1);
}
