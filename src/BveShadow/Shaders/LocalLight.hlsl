// 夜とトンネルの中で、自己発光物 (光源) と自列車の前照灯・急行灯・尾灯の光を、BVE が描いた画面に足します (試作)。
// BVE が描いたモデルをもう一度描き、面の色 (テクスチャ × マテリアルの拡散色) × 光 を加算で重ねます。
// 前照灯はビーム (円すいのスポット 2 灯) で遠くまで広く照らし、急行灯・標識灯・尾灯は点光源に向きの項を掛けたにじみで、灯の近くだけを照らします。
// HAS_NORMAL: 頂点に法線があるときに定義します。
// HAS_UV: 頂点にテクスチャ座標があるときに定義します。

// ---- 頂点シェーダー定数 ----
row_major float4x4 g_ModelToClip : register(c0);
row_major float4x4 g_ModelToCamera : register(c4);

// ---- ピクセルシェーダー定数 ----
float4 g_Albedo : register(c0);      // rgb: マテリアルの拡散色、a: マテリアルのアルファ
float4 g_Surface : register(c1);     // x: テクスチャがあれば 1、y: 抜きの基準値 (0 なら抜かない)、z: フォグが有効なら 1、w: 1 なら照明器具そのもの (面の色で光らせる)
float4 g_Night : register(c2);       // x: フォグの開始距離、y: 終了距離、z: 夜の度合い (0〜1)、w: トンネルの中で点ける強さ
float4 g_HeadPos : register(c3);     // xyz: 前照灯の位置 (カメラ空間)、w: 明るさ
float4 g_HeadDir : register(c4);     // xyz: 前照灯の向き (カメラ空間)、w: 明るい内側の cos
float4 g_HeadCone : register(c5);    // x: 外側の cos、y: 届く距離 [m]、z: 明るさが半分になる距離 [m]、w: 1 なら昼でも点ける
float4 g_HeadColor : register(c6);   // rgb: 前照灯の色
float4 g_Misc : register(c7);        // x: カメラ空間で前方を指す Z の符号、y: 光源の数
float4 g_HeadPos2 : register(c8);    // xyz: 2 灯目の前照灯の位置 (カメラ空間)、w: 2 灯目の重み (0〜1。左右対称の 2 灯は 0.5、1 灯なら 0)
float4 g_Sunlit : register(c9);      // x, y: 地上らしさに重ねる路線の指定の Underground (K、C)。区間の外は 1 と 0 です
float4 g_Spot : register(c44);       // x: 1 なら前照灯の影マップを使う、y: 1 / 影マップの大きさ、z: 1 / 届く距離、w: 1 テクセルの大きさ ÷ 距離
row_major float4x4 g_CameraToSpotClip : register(c45);  // カメラ空間 → 前照灯から見たクリップ空間 (c45〜c48)
float4 g_SpotCenter : register(c49); // xyz: 影マップを描いた位置 (左右の前照灯の真ん中、カメラ空間)、w: 深度の許容差の最小 [m]
float4 g_LightPos[16] : register(c12);   // xyz: 光源の位置 (カメラ空間)、w: 届く距離 [m]
float4 g_LightColor[16] : register(c28); // rgb: 色 × 明るさ、w: 明るさが半分になる距離 [m]
// 光源の向きの項です (c50〜c65)。xyz: 光軸 × k、w: −cos外 × k (k = 1 / (cos内 − cos外))。向きの無い光源 (路線の光源) は 0, 0, 0, 1 です。
// 必ず register で番号を決めます。決めないと、fxc が宣言の無い番号に数の定数 (def) を置き、CPU から送った値とぶつかるためです。
float4 g_LightAxis[16] : register(c50);

sampler2D s_Diffuse : register(s0);
sampler2D s_Sunlit : register(s2);   // 1 画素。r が地上らしさ (SunProbe) です。
sampler2D s_Spot : register(s3);     // 前照灯の影マップ。前照灯からの距離 ÷ 届く距離です。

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

// 前照灯の光が位置 p の面に届く割合 (0〜1) です。前照灯から見て手前に物があれば影になります。
// 2×2 テクセルを比べて、縁を少しだけなめらかにします。
float SpotVisibility(float3 p, float3 normal)
{
    // 前照灯は高い所からほぼ水平に照らすので、道床には極端に浅い角度で当たります。影マップの 1 テクセルが地面の上では
    // 長く伸び、その中で距離が大きく変わるので、許容差を「テクセルの大きさ × 面の傾き」に合わせて大きくします。
    // 小さいままだと、線路が自分自身の影に入って暗くなります。
    float3 toLamp = g_SpotCenter.xyz - p;
    float distance = length(toLamp);
    float facing = saturate(dot(normal, toLamp / max(distance, 1e-3)));
    float texel = distance * g_Spot.w;
    float slope = min(sqrt(1 - facing * facing) / max(facing, 0.08), 12);
    float bias = texel * (1 + 1.5 * slope) + g_SpotCenter.w;

    // 面の向きへも 1 テクセルほどずらしてから比べます。
    float3 shifted = p + normal * texel;
    float4 clip = mul(float4(shifted, 1), g_CameraToSpotClip);
    if (clip.w <= 1e-3) return 1;
    float2 uv = float2(clip.x / clip.w * 0.5 + 0.5, 0.5 - clip.y / clip.w * 0.5);
    if (uv.x < 0 || uv.x > 1 || uv.y < 0 || uv.y > 1) return 1;
    float receiver = (length(shifted - g_SpotCenter.xyz) - bias) * g_Spot.z;
    float2 step2 = g_Spot.yy;
    float2 corner = uv - step2 * 0.5;
    float visible = step(receiver, tex2Dlod(s_Spot, float4(corner, 0, 0)).r);
    visible += step(receiver, tex2Dlod(s_Spot, float4(corner + float2(step2.x, 0), 0, 0)).r);
    visible += step(receiver, tex2Dlod(s_Spot, float4(corner + float2(0, step2.y), 0, 0)).r);
    visible += step(receiver, tex2Dlod(s_Spot, float4(corner + step2, 0, 0)).r);
    return visible * 0.25;
}

// 1 灯の前照灯が、位置 p の面を照らす強さです。光は距離の 2 乗で弱まり、届く距離でなだらかに 0 にします。
float3 Headlight(float3 lampPosition, float3 p, float3 normal)
{
    float3 toLight = lampPosition - p;
    float distanceSquared = dot(toLight, toLight);
    float distance = sqrt(distanceSquared);
    float3 direction = toLight / max(distance, 1e-3);
    float cone = smoothstep(g_HeadCone.x, g_HeadDir.w, dot(-direction, g_HeadDir.xyz));
    float halfSquared = g_HeadCone.z * g_HeadCone.z;
    float falloff = halfSquared / (halfSquared + distanceSquared) * saturate(1 - distance / g_HeadCone.y);
    // 前照灯の光はレールや道床にほぼ水平に当たるので、面の向きだけで決めると前方がほとんど照らされません。
    // 実物は道床の凹凸で前方がよく照らされて見えるので、向きによる弱まりを半分ほどに抑えます (裏側は照らしません)。
    float cosine = dot(normal, direction);
    float facing = saturate(cosine) * 0.4 + 0.6 * saturate(cosine * 0.5 + 0.5) * step(-0.2, cosine);
    return (falloff * cone * facing).xxx;
}

float4 PSMain(PSInput input) : COLOR0
{
    // 勾配を使う命令は分岐の外で求めます (ps_3_0 の制約)。
    float3 p = input.CameraPosition;
    float3 faceNormal = normalize(cross(ddy(p), ddx(p)));
    float4 texel = tex2D(s_Diffuse, input.TexCoord);

    float4 surface = g_Surface.x > 0.5 ? texel : float4(1, 1, 1, 1);
    float alpha = surface.a * g_Albedo.a;
    if (g_Surface.y > 0) clip(alpha - g_Surface.y);

    // カメラの側を向く面の向きです。頂点の法線が面の向きとほぼそろっていれば、なめらかな方を使います (円柱など)。
    if (dot(faceNormal, -p) < 0) faceNormal = -faceNormal;
    float3 normal = faceNormal;
#ifdef HAS_NORMAL
    float3 vertexNormal = input.CameraNormal;
    float lengthSquared = dot(vertexNormal, vertexNormal);
    if (lengthSquared > 1e-8)
    {
        vertexNormal *= rsqrt(lengthSquared);
        if (dot(vertexNormal, faceNormal) < 0) vertexNormal = -vertexNormal;
        normal = normalize(lerp(faceNormal, vertexNormal, smoothstep(0.85, 0.97, dot(vertexNormal, faceNormal))));
    }
#endif

    // 夜の度合いと、トンネルの中 (日の差さない所) の度合いの大きいほうで点けます。
    float above = tex2Dlod(s_Sunlit, float4(0.5, 0.5, 0, 0)).r;
    float underground = 1 - saturate(smoothstep(0.1, 0.6, above) * g_Sunlit.x + g_Sunlit.y);
    float strength = max(g_Night.z, underground * g_Night.w);

    // 照明器具そのもの (自己発光ではないが、規則で光源とした面) は、点けている度合いだけ面の色で光らせます。
    // BVE は普通の面として描くので、暗いトンネルや夜には器具まで暗くなってしまうためです。
    if (g_Surface.w > 0.5)
    {
        float3 glow = surface.rgb * g_Albedo.rgb * strength;
        if (g_Surface.z > 0.5)
        {
            float glowDepth = p.z * g_Misc.x;
            glow *= saturate((g_Night.y - glowDepth) / max(g_Night.y - g_Night.x, 1e-3));
        }
        return float4(glow, 1);
    }

    // 自列車の前照灯 (スポットライト 2 灯) です。2 灯目は重み g_HeadPos2.w で混ぜます (左右対称の 2 灯は 0.5 で、それぞれ半分の明るさです)。
    // 前照灯が消えているか、昼で点けないときは、2 灯の計算と影マップの参照を飛ばします。
    float3 light = float3(0, 0, 0);
    float headPower = g_HeadPos.w * max(strength, g_HeadCone.w);
    [branch] if (headPower > 1e-4)
    {
        float3 beams = Headlight(g_HeadPos.xyz, p, normal);
        [branch] if (g_HeadPos2.w > 0) beams = lerp(beams, Headlight(g_HeadPos2.xyz, p, normal), g_HeadPos2.w);
        [branch] if (g_Spot.x > 0.5) beams *= SpotVisibility(p, normal);
        light += g_HeadColor.rgb * headPower * beams;
    }

    // 自己発光物の光と、自列車の急行灯・標識灯・尾灯のにじみです (点光源)。番号を固定して展開し、光の届かない灯りはすぐ飛ばします。
    // 番号で定数を引く繰り返しにすると、ps_3_0 では比較の連なりで代用されて 1 灯あたり 60 命令近くになります。
    float3 lamps = float3(0, 0, 0);
    [unroll] for (int i = 0; i < 16; i++)
    {
        [branch] if (i < g_Misc.y)
        {
            float4 position = g_LightPos[i];
            float3 toLight = position.xyz - p;
            float distanceSquared = dot(toLight, toLight);
            float rangeSquared = position.w * position.w;
            [branch] if (distanceSquared < rangeSquared)
            {
                float4 color = g_LightColor[i];
                float window = 1 - distanceSquared / rangeSquared;
                window *= window;
                float halfSquared = color.w * color.w;
                float falloff = halfSquared / (halfSquared + distanceSquared) * window;
                float3 direction = toLight * rsqrt(max(distanceSquared, 1e-6));
                // 真上の灯りが床をかすめるように照らすときも、少しは明るくなるよう回り込ませます。
                float facing = saturate(dot(normal, direction) * 0.8 + 0.2);
                // 向きのある光源 (急行灯・尾灯) は、光軸から外れるほど弱め、外側の角度で 0 にします。向きの無い光源は 1 です。
                float4 axis = g_LightAxis[i];
                float cone = saturate(dot(-direction, axis.xyz) + axis.w);
                lamps += color.rgb * (falloff * facing * cone);
            }
        }
    }
    light += lamps * strength;

    float3 result = surface.rgb * g_Albedo.rgb * light;

    // 霧の中では、BVE が霧の色へ寄せた分だけ弱めます。
    if (g_Surface.z > 0.5)
    {
        float depth = p.z * g_Misc.x;
        result *= saturate((g_Night.y - depth) / max(g_Night.y - g_Night.x, 1e-3));
    }
    return float4(result, 1);
}
