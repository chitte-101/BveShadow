// 自列車が地上にいるか、トンネルや地下のように「日の差さない場所」にいるかを、1 画素に書き出します。
// 線路に沿って前方に並べた点で影マップを引き、日が当たっている点があるかを調べます。
//
// 近くの点 (0〜3) と遠くの点 (4〜7) を分けて、ためのある判定にします。
//   ・近く (90 m 以内) に日が当たれば地上です。
//   ・近くが遮られていても、地上から来ていて、遠く (〜350 m) に出口が見えるうちは地上のままです。
//     短い隧道、駅の大屋根、高架下がこれに当たります。中は日陰として暗くなります。
//   ・それ以外は地下です。地下に入ったら、近くに日が当たるまで地下のままです。
//     長いトンネルの出口の手前で、中が先に暗くなるのを防ぎます。
//   ・上から見た覆い (SkyCover) で、全部覆われたまま進んだ所と CPU が決めたとき (g_Sample.z) は、太陽の向きによらず地下です。
//     路線の光が真横を向いている路線や太陽が低いときに、光がトンネルの軸に沿って抜け、中を地上と取り違えるのを防ぎます。
//   ・太陽が低いとき (g_CabParams.w) は、上に物が無い所を地下とはみなしません。低い光は線路脇の建物や遠くの物にも遮られ、
//     開けた所でもどの点も日陰になるためです。上から見た覆いが半分に届く所 (トンネル、長い屋根の下) だけ、影マップの判定を使います。
// 前のフレームの値と混ぜて時間方向にならします。
//
// ほかに、運転台の目の少し上の点が日なたにある割合 (運転台の明暗に使います) と、上から見た覆いの割合も書き出します。
//
// 出力: r = 地上らしさ (1 で地上、0 で地下)、g = 近くの開け具合 (屋根の下などで下がる)、
//       b = 運転台の日なたの割合 (時間方向に軽くならします)、a = 上から見た覆いの割合 (ならしません。点が足りなければ 0)
// 座標変換済みの頂点 (XYZRHW) と組み合わせて使うので、ピクセルシェーダーだけです。

float4 g_Points[8] : register(c0);   // xy: 判定する点の影マップ座標、z: その深度、w: 1 なら影マップの中
float4 g_Spread[2] : register(c8);   // 各点の、判定を散らす幅 (4 点ずつ)
float4 g_Bias[2]   : register(c10);  // 各点の、深度の許容差 (4 点ずつ)
float4 g_Sample    : register(c12);  // x: 前の値から寄せる速さ、y: 運転台の日なたを寄せる速さ、z: 1 なら地下とみなす、w: 1 なら上から見た地図がある
float4 g_Cab       : register(c13);  // 運転台の点の影マップ座標 (xy)、深度 (z)、w: 1 なら影マップの中
float4 g_CabParams : register(c14);  // x: 運転台の点を散らす幅、y: その深度の許容差、z: 覆いの割合を出すのに要る点の数、w: 1 なら影マップの判定を使わない (日没後)、0 より大きく 1 より小さければ、覆いの割合がその値に届かない所では使わない (低い太陽)
float4 g_Cover[16] : register(c15);  // 覆いを調べる点: xy 地図の座標 (x < 0 なら使わない)、z 覆いの下限の深度、w 覆いの上限の深度

sampler2D s_Shadow : register(s0);
sampler2D s_Previous : register(s1);
sampler2D s_Cover : register(s2);    // 上から見た地図。いちばん高い影の元の深度です (何も無ければ 1)。

// 1 点のまわり 9 か所を引いて、日なたの割合を返します。
float Visibility(float4 at, float spread, float bias)
{
    float depth = at.z - bias;
    float sum = 0;
    [unroll]
    for (int y = -1; y < 2; y++)
    {
        [unroll]
        for (int x = -1; x < 2; x++)
        {
            float2 uv = at.xy + float2(x, y) * spread;
            sum += step(depth, tex2Dlod(s_Shadow, float4(uv, 0, 0)).r);
        }
    }
    return sum / 9.0;
}

float4 PSMain(float2 texCoord : TEXCOORD0) : COLOR0
{
    // 影マップの外の点は数えません。どの点も外なら、さえぎるものはないとみなします。
    float nearSun = 0, nearCounted = 0;
    float farSun = 0, farCounted = 0;

    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float4 at = g_Points[i];
        if (at.w > 0.5)
        {
            float v = Visibility(at, g_Spread[i / 4][i % 4], g_Bias[i / 4][i % 4]);
            if (i < 4) { nearSun = max(nearSun, v); nearCounted += 1; }
            else { farSun = max(farSun, v); farCounted += 1; }
        }
    }
    if (nearCounted < 0.5) nearSun = 1;
    if (farCounted < 0.5) farSun = 0;

    float4 previous = tex2Dlod(s_Previous, float4(0.5, 0.5, 0, 0));
    bool wasAbove = previous.r > 0.5;

    float target = nearSun > 0.3 || (wasAbove && farSun > 0.3) ? 1 : 0;

    // 上から見た覆いの割合です。地図の中の点のうち、覆いの下限より上、上限より下に影の元がある点の割合です。
    float covered = 0, counted = 0;
    [unroll]
    for (int k = 0; k < 16; k++)
    {
        float4 tap = g_Cover[k];
        if (tap.x >= 0)
        {
            float d = tex2Dlod(s_Cover, float4(tap.xy, 0, 0)).r;
            counted += 1;
            covered += d < tap.z && d >= tap.w ? 1 : 0;
        }
    }
    float cover = g_Sample.w > 0.5 && counted >= g_CabParams.z ? covered / max(counted, 1) : 0;

    // 日没後 (時刻による変化で太陽が地平線の近くか下) の影マップは地平線すれすれの光で描いたもので、開けた所でも遮られます。
    // 影マップの判定は使わずに地上とみなし、下の覆いと背景の判定 (force) だけで地下へ寄せます。
    // 太陽が低いとき (w が 0 と 1 の間) も、上から見た覆いが w に届かない所は同じ扱いにします。上に物が無いのに日が当たらないのは、
    // 低い光が線路脇の建物や遠くの物に遮られているだけで、地下ではないためです。覆いが分からない (地図が無い、点が足りない) フレームでは、CPU が w を 0 にして、影マップの判定だけで決めさせます (DayLight.SunProbeCoverNeeded)。
    if (g_CabParams.w > 0.95 || (g_CabParams.w > 0 && cover < g_CabParams.w))
    {
        target = 1;
        nearSun = 1;
    }

    // 上から見て全部覆われたまま進んだ所 (トンネル) は、太陽の向きによらず地下へ寄せます。近くの開け具合も閉じていきます。
    float force = saturate(g_Sample.z);
    target *= 1 - force;
    float nearOpen = nearSun * (1 - force);

    // 前の値から少しずつ寄せます。一瞬の遮蔽では動かず、続けば落ち着きます。
    float rate = saturate(g_Sample.x);
    float above = previous.r + (target - previous.r) * rate;
    float open = previous.g + (nearOpen - previous.g) * rate;

    // 運転台の日なたの割合です。影マップの外なら日なたとみなします。軽くならして、木漏れ日のちらつきを抑えます。
    float cabTarget = g_Cab.w > 0.5 ? Visibility(g_Cab, g_CabParams.x, g_CabParams.y) : 1;
    float cabSun = previous.b + (cabTarget - previous.b) * saturate(g_Sample.y);

    return float4(above, open, cabSun, cover);
}
