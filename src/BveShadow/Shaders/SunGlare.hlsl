// 逆光のまぶしさを加算で重ねます。
// ホワイトアウト (画面全体が白む)、太陽本体、光芒、レンズのゴーストを同じ形で描きます。
// 太陽が見えているかどうかは、影マップを運転台の少し前で引いて決めます。
// 架線のような細いものや、抜きのあるテクスチャでも、実際に光が通っているかで判断できます。
// 座標変換済みの頂点 (XYZRHW) と組み合わせて使うので、ピクセルシェーダーだけです。

float4 g_Color : register(c0);    // rgb: 色、a: 強さ
float4 g_Shape : register(c1);    // x: 形 (0 円 / 1 六角形 / 2 光芒 / 3 一様)、y: 縁のやわらかさ、z: 光芒の筋の数、w: 光芒の鋭さ
float4 g_Camera : register(c2);   // xy: 判定する点の影マップ座標、z: その深度、w: 1 なら影マップで判定する
float4 g_Sample : register(c3);   // x: 判定を散らす幅、y: 深度の許容差

sampler2D s_Shadow : register(s0);

/// 判定する点が日なたにある割合を返します。1 点だけだとちらつくので、周りも見ます。
float SunVisibility()
{
    float2 uv = g_Camera.xy;
    float depth = g_Camera.z - g_Sample.y;
    float spread = g_Sample.x;

    // 9 点を広めに見ます。木や架線の陰でも、日なたの割合に応じて弱まります。
    float sum = 0;
    [unroll]
    for (int y = -1; y < 2; y++)
    {
        [unroll]
        for (int x = -1; x < 2; x++)
        {
            float2 at = uv + float2(x, y) * spread;
            sum += step(depth, tex2Dlod(s_Shadow, float4(at, 0, 0)).r);
        }
    }
    return sum / 9.0;
}

float4 PSMain(float2 texCoord : TEXCOORD0) : COLOR0
{
    float visibility = g_Camera.w > 0.5 ? SunVisibility() : 1;
    if (visibility <= 0.001) return float4(0, 0, 0, 1);

    // 一様に塗ります。ホワイトアウトに使います。
    if (g_Shape.x > 2.5) return float4(g_Color.rgb * (g_Color.a * visibility), 1);

    float2 p = texCoord * 2 - 1;
    float r = length(p);
    float intensity = g_Color.a * visibility;

    if (g_Shape.x > 1.5)
    {
        // 光芒です。中心から放射状に伸びる筋を描きます。
        float angle = atan2(p.y, p.x);
        float rays = pow(abs(cos(angle * g_Shape.z * 0.5)), max(g_Shape.w, 1));
        float core = pow(saturate(1 - r), max(g_Shape.y, 0.01));
        return float4(g_Color.rgb * (intensity * core * rays), 1);
    }

    if (g_Shape.x > 0.5)
    {
        // 六角形です。絞りの形を模して、3 方向の距離の最大値で測ります。
        float2 a = abs(p);
        r = max(a.y, max(a.x * 0.8660254 + a.y * 0.5, a.x * 0.8660254 - a.y * 0.5));
    }

    float falloff = pow(saturate(1 - r), max(g_Shape.y, 0.01));
    return float4(g_Color.rgb * (intensity * falloff), 1);
}
