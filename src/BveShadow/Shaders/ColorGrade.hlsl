// 画面全体の絵作りです。影とまぶしさを重ねたあとの画面を読み、そのまま置き換えます。
//
// 逆光の見え方を、次の順で作ります。
//   1. 明るいものがにじむ (太陽、空、信号や灯り)
//   2. まぶしいほど目が絞られ、暗部が締まる
//   3. コントラスト・彩度・色味・黒の持ち上げ・周辺光量
//
// 太陽を向いたときの白みは、遮られているかどうかを判定できるまぶしさ側で描きます。
//
// 座標変換済みの頂点 (XYZRHW) と組み合わせて使うので、ピクセルシェーダーだけです。

float4 g_Tone  : register(c0);   // x: コントラスト、y: 明るさ、z: 彩度、w: 黒の持ち上げ
float4 g_Tint  : register(c1);   // rgb: 掛ける色、a: 周辺光量を落とす強さ
float4 g_Bloom : register(c2);   // x: にじみの強さ、z: 暗部の締まり、w: 逆光で増える締まり
float4 g_Glare : register(c3);   // rgb: 白みの色、a: まぶしさ (0 なら逆光ではありません)
float4 g_Curve : register(c4);   // x: 逆光で増えるコントラスト、y: 明るいほうが頭打ちになりはじめる値、z: 露出の倍率 (画面の値に掛ける。1 で変えない)
float4 g_Sun   : register(c5);   // xy: 太陽の画面上の位置、z: 白みの広がり、w: 1 なら位置が分かっている
float4 g_Temp  : register(c6);   // rgb: ホワイトバランスの補正行列の 1 行目 (線形 sRGB)、a: 明るい所で補正を弱める割合
float4 g_TempG : register(c7);   // rgb: 補正行列の 2 行目
float4 g_TempB : register(c8);   // rgb: 補正行列の 3 行目

sampler2D s_Screen : register(s0);
sampler2D s_Bloom  : register(s1);
sampler2D s_Meter  : register(s2);   // 1 画素だけの、太陽が見えている度合いです。

static const float3 Luma = float3(0.299, 0.587, 0.114);

// 黒 (0) と白 (1) と中間の灰色 (0.5) を動かさないコントラストです。y = x^c ÷ (x^c + (1 − x)^c)。
// c が 1 より大きいと S 字に締まり、1 より小さいとなだらかになります。c = 1 ならそのままです (Core の ToneCurve.Contrast と同じ式です)。
// 以前の (x − 0.5) × c + 0.5 は暗い所を下へ押し出し、c = 1.06 (晴れの天候) でも 0.048 の暗部が 0.021 に沈んで、暗いトンネルが真っ黒になっていました。
//
// 速さのために、同じ曲線を 1 ÷ (1 + ((1 − x) ÷ x)^c) の形で求めます (pow が 1 回で済みます)。c は画面全体で同じ値なので、
// c = 1 (既定のコントラストで、逆光でもないとき) は本当の分岐で pow を飛ばします。分岐を平らにされると、c = 1 でも毎画素 pow を払います。
float Contrast(float x, float c)
{
    x = saturate(x);
    [branch]
    if (abs(c - 1) >= 1e-4)
    {
        float k = max(c, 0.01);
        float r = (1 - x) / max(x, 1e-12);
        x = 1 / (1 + pow(r, k));
    }
    return x;
}

float4 PSMain(float2 texCoord : TEXCOORD0) : COLOR0
{
    float3 color = tex2D(s_Screen, texCoord).rgb;
    float3 bloom = tex2D(s_Bloom, texCoord).rgb * g_Bloom.x;

    // 明るいものがにじみます。信号や灯りが少し目立ちます。
    color += bloom;

    // ホワイトバランス (色温度) の補正です。明暗やコントラストを触る前に、光の色をそろえます。
    // 画面の値を線形に戻してから、写真のソフトと同じ色順応の行列を掛けます。
    // 白い空や灯りのように明るい所では補正を弱め、白が色付いたり 1 つの色だけ飽和したりしないようにします。
    float brightest = max(color.r, max(color.g, color.b));
    float3 linearColor = pow(max(color, 0), 2.2);
    float3 balanced = float3(dot(g_Temp.rgb, linearColor), dot(g_TempG.rgb, linearColor), dot(g_TempB.rgb, linearColor));
    // 強く補正すると (2500 K より低いと灰色でも)、どれかの色が負になり色域の外へ出ます。そのまま切り捨てると
    // 色相がずれる (青がシアンになる) ので、輝度を保ったまま、負の色が 0 になるところまで灰色へ寄せます。
    float balancedLuma = max(dot(balanced, float3(0.2126, 0.7152, 0.0722)), 0);
    float lowest = min(balanced.r, min(balanced.g, balanced.b));
    if (lowest < 0) balanced = lerp(balancedLuma.xxx, balanced, balancedLuma / max(balancedLuma - lowest, 1e-5));
    balanced = pow(max(balanced, 0), 1 / 2.2);
    color = lerp(balanced, color, g_Temp.a * smoothstep(0.75, 1.0, brightest));

    // 太陽の方をどれだけ向いているかです。物陰に隠れているあいだは 0 になります。
    float glare = g_Glare.a * tex2D(s_Meter, float2(0.5, 0.5)).r;

    // 露出です (路線の指定の Exposure)。光の色をそろえたあと、明暗を触る前に画面全体を明るく (暗く) します。
    // 線形の光で 2 の EV 乗になるよう、CPU で 1/2.2 乗にした値を受け取ります。明るすぎる所は最後の頭打ちで丸めます。
    color *= g_Curve.z;

    color *= g_Tone.y;

    // 明暗の操作は、色ではなく明るさに対して行います。
    // チャンネルごとに掛けると、暗くしただけで色が濃くなり、絵が嘘くさくなります。
    float luma = max(dot(color, Luma), 1e-4);
    float toned = luma;

    // 暗部を締めます。太陽が実際に見えているときだけ、さらに強く絞ります。
    toned = pow(saturate(toned), 1 + g_Bloom.z + g_Bloom.w * glare);

    // コントラストです。黒と白と中間の灰色を動かさずに、S 字に伸び縮みさせます。逆光で増える分 (GlareContrast) も同じ曲線に掛けます。
    toned = Contrast(toned, g_Tone.x * (1 + g_Curve.x * glare));

    color *= max(toned, 0) / luma;

    // 彩度です。明るさを保ったまま、色の濃さだけ変えます。
    luma = dot(color, Luma);
    color = lerp(luma.xxx, color, g_Tone.z);

    // 色味です。暖色寄り・寒色寄りにします。
    color *= g_Tint.rgb;

    // 黒の持ち上げです。影が沈みきらない、フィルムのような調子になります。
    color = color * (1 - g_Tone.w) + g_Tone.w * 0.12;

    // 周辺光量です。画面の四隅を落とします。
    float2 offset = texCoord - 0.5;
    color *= saturate(1 - g_Tint.a * dot(offset, offset) * 2.4);

    // 明るいほうの頭打ちです。ばっさり白くせず、なだらかに 1 へ寄せます。
    // 空の階調や、太陽のまわりの明暗が残ります。
    float knee = g_Curve.y;
    float3 over = max(color - knee, 0);
    color = min(color, knee) + (1 - knee) * (over / (over + (1 - knee)));

    return float4(saturate(color), 1);
}
