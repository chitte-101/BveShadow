// BVE が描いた画面に、影の比率を乗算で重ねます。
// 出力は「影の部分の明るさ ÷ 日なたの明るさ」で、ブレンドは Dest × Src です。
// HAS_NORMAL: 頂点に法線があるときに定義します。
// HAS_UV: 頂点にテクスチャ座標があるときに定義します。
// INSTANCED: 同じモデルを何か所もまとめて描く (インスタンス) ときに定義します。モデル座標からカメラ空間への変換は置き場所ごとの頂点
//   (TEXCOORD4〜6、変換の 1〜3 列目) で、受け手の重みは TEXCOORD7 の x で受け取り、c0〜c3 はカメラ空間からクリップ空間への変換 (投影) になります。

// ---- 頂点シェーダー定数 ----
#ifdef INSTANCED
row_major float4x4 g_CameraToClip : register(c0);
#else
row_major float4x4 g_ModelToClip : register(c0);
row_major float4x4 g_ModelToCamera : register(c4);
#endif
float4 g_BveLight : register(c8);   // xyz: BVE のライトが光源へ向かう方向 (カメラ空間)。BVE が自分で付けた陰影を求め直すのに使います
float4 g_VertexBase : register(c9);    // rgb: 頭打ちする面だけ、g_BaseTerm と同じ値 (頂点ごとの明るさを BVE と同じく求めるため)
float4 g_VertexDirect : register(c10); // rgb: 頭打ちする面だけ、g_DirectTerm と同じ値
// 深度を手前へ寄せる量 (0〜1 の深度) は、距離 z [m] で min(x, max(y, z × z') × w ÷ z²) です (z' はこの z 成分)。
// x: 寄せる上限 (|ReceiverDepthBias|。W バッファーのときは 0 にして、描画の設定の DepthBias を使います)、y: 2 cm、z: 0.001、w: カメラの near [m]
float4 g_ReceiverBias : register(c11);
float4 g_SizeWeight : register(c12);   // x: 受け手の重み (1 つずつ描くとき)。画面で小さい物ほど 0 に近く、影を薄く重ねます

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
// c20〜c23 は面ごとに変わる値です。描画の回数が多いので、1 回の呼び出しでまとめて送れるよう並べています。
float4 g_BaseTerm : register(c20);        // rgb: Emissive + Ambient 成分、a: マテリアルのアルファ
float4 g_DirectTerm : register(c21);      // rgb: Diffuse × 光源の Diffuse、w: テクスチャの有無
float4 g_Fog : register(c22);             // x: フォグ有効、y: 開始距離、z: 終了距離、w: BVE の描き方 (0: 不透明、正: アルファテストの基準値、負: 半透明合成で -1 - 基準値)
float4 g_Glow     : register(c23);        // x: 自己発光で光っている割合。1 なら影を受けません
                                          // z: 1 なら、頂点ごとに頭打ちした BVE の明るさ (BveLit) で日陰を求めます
                                          // w: 1 なら、自己発光の面の影を、自己発光が無いものとしたときの割合で付けます (自己発光が最大でない面)
float4 g_Emissive : register(c35);        // rgb: マテリアルの自己発光 (g_Glow.w が 1 のときだけ)、w: 1 なら比ではなく、普通の物の明るさそのものにそろえます (ルールで必ず影を受けると指定した物)
                                          // y: ガラス越しの光を弱めるなら 1。ガラス自身は自分で暗くならないよう 0 にします
float4 g_Params : register(c33);          // x: 影の濃さ、y: 薄くし始める距離、z: 消える距離、w: アルファの閾値
float4 g_BveLightPS : register(c34);      // xyz: BVE のライトが光源へ向かう方向 (カメラ空間)。日なたを照らし直すのに使います
float4 g_Atlas : register(c24);           // x: アトラスの幅 [px]、y: 高さ [px]、z: カスケード数、w: ぼかし幅 [テクセル]
float4 g_Forward : register(c25);         // x: カメラ空間で前方を指す Z の符号、y: 面の向きの取り方 (0: モデルの法線、1: 三角形の向き、2: 使わない、3: 自動)
                                          // z: 1 なら日なたも面の向きで照らし直します (Relight)
float4 g_Debug : register(c26);           // x: 調査用表示 (0: 通常、1: カスケードと影の判定を色で表示)
float4 g_DepthRange : register(c27);      // 各カスケードの影マップの深度 0〜1 が表す長さ [m]
float4 g_SunColor : register(c29);        // rgb: 日なたに掛ける色、a: 強さ
float4 g_Blend    : register(c32);        // x: カスケードの境界で混ぜる帯の割合、y: 0 なら遠景の影マップを使わない、1 なら使う、
                                          //    2 なら使い、奥で薄めるのは落ちた影だけにして、太陽に背を向けた面の暗化と照らし直しは描く所まで保つ
                                          //    (影を出す範囲の奥が描画距離かフォグの終わりで、その奥に物が無いとき)
float4 g_Cab      : register(c31);        // x: 暗いとみなす上限、y: 下限、z: いまの運転台の明るさ、w: 太陽の高さによる効き
float4 g_Coverage : register(c30);        // x: アルファに掛ける傾き、y: 切片、z: 直射光の割合に掛ける補正、w: 日の差さない場所で残す暗化
float4 g_Shadow : register(c28);          // x: 影をさらに暗くする割合、y: 日の当たらない向きの面を暗くする割合、z: 明るさの下限、w: 影の青み
float4 g_Sunlit : register(c36);          // x, y: 地上らしさに重ねる路線の指定の Underground (K、C)。地上らしさ = saturate(smoothstep(0.1, 0.6, SunProbe) × K + C)
float4 g_CascadeReady : register(c37);    // 各カスケードの影を引いてよいかどうか (1 で引く)。地下で省いた影マップを作り直している間は、まだ作っていないものが 0 です
// 遠景の影マップ (最後のカスケードより遠くを、描画距離まで覆う 1 枚) です。
row_major float4x4 g_CameraToFar : register(c38); // カメラ空間 → 遠景の影マップのテクスチャ座標 (xy) と深度 (z)
float4 g_Far : register(c42);             // x: 遠景の影マップへ混ぜ始める距離 [m]、y: 最後のカスケードの奥 [m]、z: 解像度 [px]、w: 遠景の影の効き (ジャンプのあと 0.3 秒ほどで 0 から 1)
float4 g_FarParams : register(c43);       // x: 深度の許容差、y: 法線方向のずらし量 [m]、z: 深度 0〜1 が表す長さ [m]、w: 1 なら遠景の影マップを引く
// c44〜c45 はあとの段階のために空けておきます。
// 定数を増やすと、使わない値を送るだけでも重ね描きの GPU 時間が変わる (このノート PC の GPU で 0.07 ms 増えた) ので、
// 深度の許容差を寄せていく先は、今ある c17、c27、c42、c43 からシェーダーの中で求めます。

sampler2D s_Diffuse : register(s0);
sampler2D s_Shadow : register(s1);
sampler2D s_Sunlit : register(s2);   // 1 画素。自列車から太陽が見えている割合です。
sampler2D s_Glass : register(s3);    // 影マップと同じ配置で、ガラス越しに光が通る割合です。
sampler2D s_GlassDepth : register(s4); // 同じ配置で、いちばん光源側にあるガラスの深度です。
sampler2D s_Far : register(s5);       // 遠景の影マップです。

struct VSInput
{
    float4 Position : POSITION;
#ifdef HAS_NORMAL
    float3 Normal : NORMAL;
#endif
#ifdef HAS_UV
    float2 TexCoord : TEXCOORD0;
#endif
#ifdef INSTANCED
    // モデル座標からカメラ空間への変換の 1〜3 列目と、受け手の重み (x) です。
    float4 ModelToCamera0 : TEXCOORD4;
    float4 ModelToCamera1 : TEXCOORD5;
    float4 ModelToCamera2 : TEXCOORD6;
    float4 Instance : TEXCOORD7;
#endif
};

struct VSOutput
{
    float4 Position : POSITION;
    float2 TexCoord : TEXCOORD0;
    float3 CameraPosition : TEXCOORD1;
    float3 CameraNormal : TEXCOORD2;
    float BveDirect : TEXCOORD3;
    float3 BveLit : TEXCOORD4;
    float SizeWeight : TEXCOORD5;
};

struct PSInput
{
    float2 TexCoord : TEXCOORD0;
    float3 CameraPosition : TEXCOORD1;
    float3 CameraNormal : TEXCOORD2;
    float BveDirect : TEXCOORD3;
    float3 BveLit : TEXCOORD4;
    float SizeWeight : TEXCOORD5;
};

VSOutput VSMain(VSInput input)
{
    VSOutput output;
    float4 position = float4(input.Position.xyz, 1);
#ifdef INSTANCED
    float3 camera = float3(dot(position, input.ModelToCamera0), dot(position, input.ModelToCamera1), dot(position, input.ModelToCamera2));
    output.Position = mul(float4(camera, 1), g_CameraToClip);
    output.CameraPosition = camera;
    output.SizeWeight = input.Instance.x;
#else
    output.Position = mul(position, g_ModelToClip);
    output.CameraPosition = mul(position, g_ModelToCamera).xyz;
    output.SizeWeight = g_SizeWeight.x;
#endif

    // 深度を手前へ少し寄せ、BVE が描いた同じ面より奥にならないようにします。寄せすぎると、その分だけ奥にある隠れた面の影まで
    // 手前の面に乗るので、寄せる量を距離で決めます (2 cm か距離の 0.1 % ぶん)。近くは今までの ReceiverDepthBias で頭打ちです。
    float w = max(output.Position.w, 1e-3);
    float depthBias = min(g_ReceiverBias.x, max(g_ReceiverBias.y, g_ReceiverBias.z * w) * g_ReceiverBias.w / (w * w));
    output.Position.z -= depthBias * output.Position.w;

#ifdef HAS_NORMAL
#ifdef INSTANCED
    output.CameraNormal = float3(dot(input.Normal, input.ModelToCamera0.xyz), dot(input.Normal, input.ModelToCamera1.xyz), dot(input.Normal, input.ModelToCamera2.xyz));
#else
    output.CameraNormal = mul(input.Normal, (float3x3)g_ModelToCamera);
#endif
    // BVE がこの頂点に当てた直射光の割合です。BVE の固定機能ライティングと同じく、モデルの法線と BVE のライトの向きで
    // 頂点ごとに求めて補間します (グーローシェーディング)。日陰でこの分を取り除くのに使います。
    // 長さ 0 の法線を正規化すると NaN になるので、ごく小さな値で割り止めます。
    float3 bveNormal = output.CameraNormal;
    output.BveDirect = saturate(dot(bveNormal, g_BveLight.xyz) * rsqrt(max(dot(bveNormal, bveNormal), 1e-12)));
#else
    output.CameraNormal = float3(0, 0, 0);
    output.BveDirect = 0;
#endif
    // BVE の固定機能ライティングは、頂点ごとに明るさを 1 で頭打ちしてから面の中を補間します。
    // 頭打ちする面 (環境光と直射光の和が 1 を超える面) では、画素ごとに求め直すと BVE の描いた明るさとずれるので、
    // BVE と同じ順で求めた値を渡します。頭打ちしない面では使いません (g_Glow.z が 0)。
    output.BveLit = saturate(g_VertexBase.rgb + g_VertexDirect.rgb * output.BveDirect);
#ifdef HAS_UV
    output.TexCoord = input.TexCoord;
#else
    output.TexCoord = float2(0, 0);
#endif
    return output;
}

// SampleShadow の、タップがすべてタイルの中に収まるときの物です。半径 r はコンパイル時に決まった数で呼び、1 行の中のタップを開いて並べます。
// タップの位置、重み、足す順は下の SampleShadow のループと同じなので、結果も同じです (はみ出さないので、位置を抑える必要がありません)。
// 行のループまで開くと、カスケードの境界で 2 回引く分も含めて命令が 2000 を超え、シェーダーのコンパイルに 1 秒ほどかかるので、行はループのままにします。
float FilterInside(float2 base, float2 f, float2 atlasSize, float receiverDepth, const int r, inout float nearestOccluder)
{
    float sum = 0;
    float weightSum = 0;
    [loop]
    for (int y = -r; y <= r + 1; y++)
    {
        float wy = (y <= -r) ? 1 - f.y : ((y > r) ? f.y : 1);

        [unroll]
        for (int x = -r; x <= r + 1; x++)
        {
            float wx = (x <= -r) ? 1 - f.x : ((x > r) ? f.x : 1);

            float2 p = base + float2(x, y);
            float occluderDepth = tex2Dlod(s_Shadow, float4((p + 0.5) / atlasSize, 0, 0)).r;
            float weight = wx * wy;
            sum += weight * step(receiverDepth, occluderDepth);
            weightSum += weight;
            if (occluderDepth < receiverDepth) nearestOccluder = min(nearestOccluder, occluderDepth);
        }
    }
    return sum / max(weightSum, 1e-4);
}

// 4×4 テクセルを双線形の重みで比較し、3×3 テクセル相当の柔らかい境界にします。
float SampleShadow(float3 shadowCoord, float tileIndex, float bias, out float nearestOccluder)
{
    nearestOccluder = 1;
    float2 atlasSize = g_Atlas.xy;
    float tileWidth = atlasSize.x / g_Atlas.z;

    // タップは必ず 1 テクセル間隔で並べます。間隔を広げると、その隙間に落ちた細い物
    // (架線や柵) が遮蔽として数えられず、走行中に影が現れたり消えたりします。
    // ぼかしの強さは、間隔ではなくタップを並べる範囲で決めます。
    int radius = (int)clamp(g_Atlas.w, 0, 4);

    // 0 のときは 1 点だけ引きます。にじみが出ないので、平らな面には平らな影が出ます。
    if (radius <= 0)
    {
        float2 single = floor(shadowCoord.xy * atlasSize) + 0.5;
        single.x = clamp(single.x, tileIndex * tileWidth + 0.5, tileIndex * tileWidth + tileWidth - 0.5);
        single.y = clamp(single.y, 0.5, atlasSize.y - 0.5);

        float depth = tex2Dlod(s_Shadow, float4(single / atlasSize, 0, 0)).r;
        if (depth < shadowCoord.z - bias) nearestOccluder = depth;
        return step(shadowCoord.z - bias, depth);
    }

    float2 texel = shadowCoord.xy * atlasSize - 0.5;
    float2 base = floor(texel);
    float2 f = texel - base;

    float minX = tileIndex * tileWidth;
    float maxX = minX + tileWidth - 1;
    float receiverDepth = shadowCoord.z - bias;

    // タップを並べる範囲 (base − radius 〜 base + radius + 1) がタイルの中に収まる画素では、位置を抑えずに、
    // 半径ごとに開いたループで引きます。ほとんどの画素はこちらです。収まらない画素 (タイルの縁) だけ、下の抑えるループを通ります。
    // 半径は全画素で同じ定数 (g_Atlas.w) から決まるので、半径による分かれ道は揃って同じ側へ進みます。
    // 開くのは、品質の段階と天気でふつう使う半径 1 と 2 だけです。3 と 4 は下のループのままです。
    if (base.x - radius >= minX && base.x + radius + 1 <= maxX && base.y - radius >= 0 && base.y + radius + 1 <= atlasSize.y - 1)
    {
        if (radius == 1) return FilterInside(base, f, atlasSize, receiverDepth, 1, nearestOccluder);
        if (radius == 2) return FilterInside(base, f, atlasSize, receiverDepth, 2, nearestOccluder);
    }

    float sum = 0;
    float weightSum = 0;

    // 端の 1 列は、テクセルの中での位置に応じて重みを減らします。
    // これで、1 テクセル動いたときに結果が跳ばず、なめらかにつながります。
    for (int y = -radius; y <= radius + 1; y++)
    {
        float wy = (y <= -radius) ? 1 - f.y : ((y > radius) ? f.y : 1);

        for (int x = -radius; x <= radius + 1; x++)
        {
            float wx = (x <= -radius) ? 1 - f.x : ((x > radius) ? f.x : 1);

            float2 p = base + float2(x, y);
            p.x = clamp(p.x, minX, maxX);
            p.y = clamp(p.y, 0, atlasSize.y - 1);

            float occluderDepth = tex2Dlod(s_Shadow, float4((p + 0.5) / atlasSize, 0, 0)).r;
            float weight = wx * wy;
            sum += weight * step(receiverDepth, occluderDepth);
            weightSum += weight;
            if (occluderDepth < receiverDepth) nearestOccluder = min(nearestOccluder, occluderDepth);
        }
    }

    return sum / max(weightSum, 1e-4);
}


/// 距離からカスケードの番号を返します。
float CascadeIndex(float depth)
{
    if (depth < g_CascadeFar.x) return 0;
    if (depth < g_CascadeFar.y) return 1;
    if (depth < g_CascadeFar.z) return 2;
    return 3;
}

/// 番号からそのカスケードの奥側の距離を返します。
float CascadeFarOf(float index)
{
    if (index < 0.5) return g_CascadeFar.x;
    if (index < 1.5) return g_CascadeFar.y;
    if (index < 2.5) return g_CascadeFar.z;
    return g_CascadeFar.w;
}

/// 0〜1 の t を、両端で傾きが 0 になるようになめらかにします (smoothstep と同じ形です)。
float Smooth01(float t)
{
    return t * t * (3 - 2 * t);
}

/// 番号 index のカスケードの成分だけが 1 の値です。カスケードごとの値 (float4) との内積で、そのカスケードの値を取り出します。
float4 CascadeSelector(float index)
{
    return (float4)(abs(index - float4(0, 1, 2, 3)) < 0.5);
}

/// 指定したカスケードで影を引きます。範囲外のときは日なたとして 1 を返します。
// 深度の許容差は、grow (0〜1) に応じて、このカスケードの値 (c17) から次の物 (次のカスケードか、最後のカスケードなら遠景の影マップ) の値へ寄せます。
// 許容差はカスケードごとに深度の単位が違うので、長さ [m] に直してから寄せ、このカスケードの単位へ戻します。次の物の値が自分より小さいときは、自分の値のままです。
// 使わないカスケードの値は、最後のカスケードの写しです (C# の UploadReceiverFrameConstants)。
// 法線方向のずらし量は、このカスケードの値 (c18) のままです。
float SampleCascade(float index, float3 cameraPosition, float3 normal, float slope, float grow,
    out float3 shadowCoord, out bool outside, out float nearestOccluder)
{
    float4x4 cameraToShadow;
    float4 pick = CascadeSelector(index);
    float4 biasMeters = g_DepthBias * g_DepthRange;
    float ownBias = dot(biasMeters, pick);
    // 遠景の影マップの値へは、ジャンプのあとに遠景の影を濃くしていくのと同じだけ寄せます (g_Far.w)。
    float farBias = g_FarParams.w > 0.5 ? lerp(ownBias, g_FarParams.x * g_FarParams.z, g_Far.w) : ownBias;
    float nextBias = index < g_Atlas.z - 1.5 ? dot(biasMeters.yzww, pick) : farBias;
    float bias = lerp(ownBias, max(ownBias, nextBias), grow) / dot(g_DepthRange, pick);
    float offset = dot(g_NormalOffset, pick);

    // 行列は分岐で選びます。4 枚の行列を全部読んで選ぶ形にすると、fxc が一時レジスターを使い切ってコンパイルできません。
    [branch] if (index < 0.5) cameraToShadow = g_CameraToShadow0;
    else [branch] if (index < 1.5) cameraToShadow = g_CameraToShadow1;
    else [branch] if (index < 2.5) cameraToShadow = g_CameraToShadow2;
    else cameraToShadow = g_CameraToShadow3;

    // 光に対して寝ている面ほど、1 テクセルの中で深度が大きく変わります。
    // 法線方向へ sinθ に比例してずらすと、平らな面からは光の向きに tanθ に比例した余裕ができ、
    // 傾きによらず縞が出ません。許容差のほうは傾きで増やしません。
    // 許容差に tanθ を掛けると、斜めの面では奥のカスケードで数 m にもなり、
    // 戸袋が隣の柱に落とすような近い影まで消してしまいます。
    float cosTheta = max(1 - slope, 1e-3);
    // 0 の平方根を定数で畳み込むと fxc が 0 除算の警告を出すので、ごく小さな値を足します。
    float sinTheta = sqrt(saturate(1 - cosTheta * cosTheta) + 1e-8);
    offset *= sinTheta;

    float3 position = cameraPosition + normal * offset;
    shadowCoord = mul(float4(position, 1), cameraToShadow).xyz;

    // 影マップの範囲外は、端のテクセルを引き伸ばすと偽の影が出るため、日なたとして扱います。
    float2 tileUv = float2(shadowCoord.x * g_Atlas.z - index, shadowCoord.y);
    outside = any(tileUv < 0) || any(tileUv > 1) || shadowCoord.z < 0 || shadowCoord.z > 1;

    nearestOccluder = 1;
    if (outside) return 1;

    // まだ作り直していないカスケードは、影を出しません (範囲外と同じく日なたとして扱います)。
    float ready = index < 0.5 ? g_CascadeReady.x : (index < 1.5 ? g_CascadeReady.y : (index < 2.5 ? g_CascadeReady.z : g_CascadeReady.w));
    if (ready < 0.5)
    {
        outside = true;
        return 1;
    }

    // ガラスより奥にある面だけ、ガラス越しの光を通る割合のぶんだけ弱くします。
    // ガラスの面は影マップの半分の解像度なので、許容差も 2 倍にします。
    float glass = 1;
    if (g_Glow.y > 0.5)
    {
        float glassDepth = tex2Dlod(s_GlassDepth, float4(shadowCoord.xy, 0, 0)).r;
        if (shadowCoord.z - 2 * bias > glassDepth) glass = tex2Dlod(s_Glass, float4(shadowCoord.xy, 0, 0)).r;
    }
    return SampleShadow(shadowCoord, index, bias, nearestOccluder) * glass;
}

/// 遠景の影マップで影を引きます。4×4 テクセルを双線形の重みで比べます (カスケードのぼかし半径 1 と同じ形)。範囲外のときは日なたとして 1 を返します。
/// 遠景の影マップには動かない物だけを描き、ガラスは描きません。
float SampleFar(float3 cameraPosition, float3 normal, float slope, out float3 coord, out bool outside, out float nearestOccluder)
{
    float cosTheta = max(1 - slope, 1e-3);
    float sinTheta = sqrt(saturate(1 - cosTheta * cosTheta) + 1e-8);
    float3 position = cameraPosition + normal * (g_FarParams.y * sinTheta);
    coord = mul(float4(position, 1), g_CameraToFar).xyz;
    outside = any(coord.xy < 0) || any(coord.xy > 1) || coord.z < 0 || coord.z > 1;
    nearestOccluder = 1;
    if (outside) return 1;

    float size = g_Far.z;
    float2 texel = coord.xy * size - 0.5;
    float2 base = floor(texel);
    float2 f = texel - base;
    float receiverDepth = coord.z - g_FarParams.x;
    float sum = 0;
    float weightSum = 0;
    [loop]
    for (int y = -1; y <= 2; y++)
    {
        float wy = (y <= -1) ? 1 - f.y : ((y > 1) ? f.y : 1);

        [unroll]
        for (int x = -1; x <= 2; x++)
        {
            float wx = (x <= -1) ? 1 - f.x : ((x > 1) ? f.x : 1);
            // 端からはみ出したタップは、サンプラーの Clamp で端のテクセルを引きます (位置を抑えたのと同じです)。
            float2 p = base + float2(x, y);
            float occluderDepth = tex2Dlod(s_Far, float4((p + 0.5) / size, 0, 0)).r;
            float weight = wx * wy;
            sum += weight * step(receiverDepth, occluderDepth);
            weightSum += weight;
            if (occluderDepth < receiverDepth) nearestOccluder = min(nearestOccluder, occluderDepth);
        }
    }
    // ジャンプのあとは、描き上がった遠景の影を少しずつ濃くします (急に現れないように)。
    return lerp(1, sum / max(weightSum, 1e-4), g_Far.w);
}

float4 PSMain(PSInput input) : COLOR0
{
    // 三角形そのものの向きです。画素の位置の差から求めるので、モデルに書かれた法線には左右されません。
    // 分岐の中では差を取れないので、最初に求めます。両面の板は、見ている側を表とします。
    float3 faceNormal = normalize(cross(ddy(input.CameraPosition), ddx(input.CameraPosition)));
    faceNormal *= dot(faceNormal, -input.CameraPosition) < 0 ? -1 : 1;

    // テクスチャの抜けている部分には影を落としません。
    // 架線柱のように、透過 PNG の板で作られた物体の板全体が暗くなるのを防ぎます。
    //
    // g_Fog.w は BVE がこの面をどう描いたかです。
    // 0 なら不透明、正ならアルファテストの基準値、負なら半透明合成 (-1 - 基準値) です。
    float blended = g_Fog.w < 0 ? 1 : 0;
    float alphaRef = blended > 0.5 ? (-g_Fog.w - 1) : g_Fog.w;

    float surfaceAlpha = saturate(g_BaseTerm.a);
#ifdef HAS_UV
    if (g_DirectTerm.w > 0.5)
    {
        // BVE 本体と同じ読み方をします。サンプラーの設定 (フィルターと、ミップマップを使わないこと) を
        // BVE から写しているので、BVE が抜いた画素はここでも抜けます。
        surfaceAlpha = saturate(tex2D(s_Diffuse, input.TexCoord).a * g_BaseTerm.a);
    }
#endif

    // BVE が抜いた画素は、ここでも同じ基準で抜きます。これで縁が BVE の描いた縁とそろいます。
    if (alphaRef > 0) clip(surfaceAlpha - alphaRef);

    // 抜いただけの面は、残った画素が面そのものです。薄さを影の重みにするのは、
    // BVE がアルファで合成している面だけにします。
    float alpha = blended > 0.5 ? surfaceAlpha : 1;

    // この面が画素をどれだけ覆っているかです。マスクはこの割合で元の値に混ざります。
    // 画面で小さい物 (ReceiverMinPixels の近く) は、その大きさに応じた重みで薄く重ねます。小物の影が急に消えたり付いたりしないためです。
    float coverage = saturate(alpha * g_Coverage.x + g_Coverage.y) * input.SizeWeight;

    // まったく覆っていない画素は書きません。混ぜても元のままなので、塗る手間だけ省きます。
    clip(coverage - 0.002);

    // 調査用表示 2 では、面がどれだけ不透明として扱われたかを赤で出します。
    // 何も描かれていないところは白のままなので、見分けがつきます。
    if (g_Debug.x > 1.5 && g_Debug.x < 2.5) return float4(coverage, 0, 0, 1);

    // 調査用表示 3 では、受け側が見ているテクスチャをそのまま出します。
    if (g_Debug.x > 2.5)
    {
#ifdef HAS_UV
        return float4(tex2D(s_Diffuse, input.TexCoord).rgb, 1);
#else
        return float4(0, 1, 0, 1);
#endif
    }

    float depth = input.CameraPosition.z * g_Forward.x;
    // カスケードの選び方、混ぜる帯、影を薄める範囲は、視線の向きの距離 (depth) ではなく、カメラからのまっすぐな距離で決めます。
    // 視線の向きで決めると、カーブで向きが変わるたびに横の建物の影の細かさや濃さが変わって見えます。フォグだけは BVE と同じく depth です。
    float radial = length(input.CameraPosition);

    // 日なたか日陰かを決める面の向きです (g_Forward.y)。
    //   3 自動 (既定): 三角形そのものの向きを使い、モデルの法線がそれと 15 度ほど以内でそろっている面 (円柱など) だけ、
    //                  明暗の境目をなめらかにするためにモデルの法線を混ぜます。
    //   1 三角形の向きだけを使います。
    //   2 向きを使わず、影マップに写った物に遮られたかどうかだけで決めます。
    //   0 モデルの法線を使います (0.1.8 までの動き)。
    // モデルの法線は BVE の陰影のためのもので、なめらかに見せるために平均されていたり、法線の無いモデルで
    // BVE が角の頂点を共有して作ったために大きく傾いていたりします。それで日なたか日陰かを決めると、
    // 日陰の面を日なたと取り違えます (中央西線 勝川の高架壁は、天端の側へ 45〜55 度傾いていました)。
    float mode = g_Forward.y;
    bool meshNormals = mode < 0.5;
    bool noNormals = mode > 1.5 && mode < 2.5;
    bool autoNormals = mode > 2.5;
#ifdef HAS_NORMAL
    // 長さ 0 の法線 (書き出しの誤りや、向きが打ち消し合う共有頂点) を正規化すると NaN になり、
    // 自動の方式では三角形の向きへ戻れなくなります。モデルの法線を使う方式だけ、これまでの式のままにします。
    float vertexLength2 = dot(input.CameraNormal, input.CameraNormal);
    float3 vertexNormal = meshNormals ? normalize(input.CameraNormal)
        : input.CameraNormal * rsqrt(max(vertexLength2, 1e-12));
#else
    float3 vertexNormal = float3(0, 0, 0);
#endif
    float3 normal = meshNormals ? vertexNormal : faceNormal;
    if (autoNormals)
    {
        // 混ぜるのは、モデルの法線が三角形の向きと 10〜18 度以内でそろっているときだけです。
        // 35 度まで混ぜていたころは、法線が頂点ごとにばらばらに傾いた壁 (中央西線 勝川の高架壁) で、補間の途中で
        // その境目をまたぐ所だけ「太陽の側を向いている」と判定され、扇形の明暗が出ていました。近くでは影マップが
        // 壁の天端の陰を拾って隠れますが、影マップの粗い遠くでは隠れず、遠くの壁だけ扇形が残っていました。
        float agree = smoothstep(0.951, 0.985, dot(vertexNormal, faceNormal));
        normal = normalize(lerp(faceNormal, vertexNormal, agree));
    }

    // 抜きのある板 (木や金網) も、ほかの面と同じく、見ている側の向きで決めます。太陽の反対側から見た板は日陰です。
    // 板を両面から日が当たる扱いにすると、抜きのある防音壁 (新浜線の mtwall*、35〜63% が透明) まで日なたになり、
    // テクスチャの透明率では木の板 (48%) と見分けられませんでした。
    float nDotL = saturate(dot(normal, g_LightDir.xyz));
#ifndef HAS_NORMAL
    if (meshNormals) nDotL = 1;
#endif
    if (noNormals) nDotL = 1;

    // 太陽の側へ向いている度合いです。三角形の向きは面ごとに段がつくので、境目だけ少しなだらかにします。
    // モデルの法線で計算するときは、向いていない面を AmbientDarkness で暗くしていたので、ここでは使いません。
    float sunFacing = meshNormals ? 1 : smoothstep(0, 0.1, nDotL);
    bool turnedAway = meshNormals ? nDotL <= 0 : sunFacing <= 0;

    // 自分自身への影 (縞) を避けるずらしの向きです。影マップに描かれた三角形の傾きで縞が出るので、
    // 日なたか日陰かの決め方によらず、三角形の向きを光源の側へ向けて使います。
    // 光源の向きへ一定の量だけずらすと、光に対して寝た面 (朝夕の地面) で余裕が足りずに縞が出ます。
    float3 offsetNormal = faceNormal * (dot(faceNormal, g_LightDir.xyz) < 0 ? -1 : 1);
    if (meshNormals) offsetNormal = vertexNormal;
    float offsetSlope = saturate(1 - (meshNormals ? nDotL : abs(dot(faceNormal, g_LightDir.xyz))));

    bool debugView = g_Debug.x > 0.5;
    bool visibilityView = g_Debug.x > 1.5;

    // 影を出す範囲の奥 (遠景の影マップを使うときは描画距離の手前、使わないときは最後のカスケードの手前) で、影を徐々に消します。
    // 両端で傾きが 0 になる形で薄めるので、薄くなり始めと消える所に境目が見えません。
    // 奥に物が無いとき (g_Blend.y が 2) は、薄めるのは落ちた影 (castFade) だけです。太陽に背を向けた面の暗化と照らし直し (lookFade) は、
    // 描く所まで同じ強さに保ちます。どちらも薄めると、奥の建物が一様に明るくなり、近づくと暗くなっていくのが見えるためです。
    // 奥にも物があるとき (遠景の影マップを使わないか、FarShadowMax で切ったとき) は、今までどおりどちらも薄めます。
    // 消えきった画素もここでは返さず、最後に返します。画素ごとに分かれる分岐で先に返すと、fxc が先頭の
    // 微分 (ddx/ddy) をその分岐の中へ動かし、2×2 の組の一部しか動いていないところで差が不定になるためです。
    float fade = Smooth01(saturate((g_Params.z - radial) / max(g_Params.z - g_Params.y, 1e-3)));
    // separate は 0 か 1 なので、lerp(1, fade, separate) と lerp(fade, 1, separate) を max で求めます。
    float separate = saturate(g_Blend.y - 1);
    float castFade = max(fade, 1 - separate);
    float lookFade = max(fade, separate);
    bool faded = fade <= 0;

    float visibility = 1;
    float nearestOccluder = 1;
    float tileIndex = 0;
    float3 shadowCoord = float3(0, 0, 0);
    bool outside = true;

    // 遠景の影マップへ移る割合です。最後のカスケードの帯 (g_Far.x〜g_Far.y) で 0 から 1 へなめらかに増え、その奥は遠景の影マップだけを引きます。
    bool farOn = g_FarParams.w > 0.5;
    float farWeight = farOn ? Smooth01(saturate((radial - g_Far.x) / max(g_Far.y - g_Far.x, 1e-3))) : 0;

    // 光源に背を向けた面と、消えきった画素は、影マップを引く必要がありません。
    if (!turnedAway && !faded)
    {
        // 光に対して寝ている面ほど、1 テクセルの中で深度が大きく変わります。
        // 許容差とずらし量を傾きに応じて増やし、自分自身への影 (縞) が出ないようにします。
        float slope = offsetSlope;

        if (farWeight < 1)
        {
        float lastIndex = g_Atlas.z - 1;
        float index = min(CascadeIndex(radial), lastIndex);

        float farHere = CascadeFarOf(index);
        float nearHere = index < 0.5 ? 0 : CascadeFarOf(index - 1);

        // 境界の手前に帯を設け、そこだけ隣のカスケードと混ぜます。両端で傾きが 0 になる形で混ぜます。
        // 切り替えが一瞬で起きると、走行中に地面を横切る線が手前へ流れていきます。
        float band = (farHere - nearHere) * g_Blend.x;
        bool hasNext = index < lastIndex - 0.5;
        float blend = band > 1e-3 && hasNext
            ? Smooth01(saturate((radial - (farHere - band)) / band))
            : 0;

        // 深度の許容差は、カスケードの中で距離とともに、そのカスケードの値から次の物 (次のカスケードか遠景の影マップ) の値へ
        // 少しずつ増やし (grow)、混ぜる帯の始まりで次の物の値になります。帯の中は 2 枚とも次の物の値で引きます (次のカスケードは grow = 0 で引きます)。
        // カスケードごとに決まった値のままだと、境界で影の先や接地する所が跳びます (朝夕の低い太陽のとき)。
        // 法線方向のずらし量も同じように寄せると、カスケードの奥側で細い物の影が痩せ、走行中の影の揺れもかえって増えたので (段階 6 の計測)、寄せません。
        float growEnd = hasNext ? farHere - band : (farOn ? g_Far.x : farHere);
        float grow = saturate((radial - nearHere) / max(growEnd - nearHere, 1e-3));

        tileIndex = index;
        visibility = SampleCascade(index, input.CameraPosition, offsetNormal, slope, grow, shadowCoord, outside, nearestOccluder);

        if (blend > 0)
        {
            float3 nextCoord = float3(0, 0, 0);
            bool nextOutside = false;
            float nextOccluder = 1;
            float nextVisibility = SampleCascade(index + 1, input.CameraPosition, offsetNormal, slope, 0,
                nextCoord, nextOutside, nextOccluder);

            // 手前のカスケードから外れている画素は、隣の結果をそのまま使います。
            float weight = outside ? 1 : blend;
            visibility = lerp(visibility, nextVisibility, weight);

            if (weight > 0.5)
            {
                tileIndex = index + 1;
                shadowCoord = nextCoord;
                outside = nextOutside;
                nearestOccluder = nextOccluder;
            }
            else
            {
                outside = outside && nextOutside;
            }
        }
        }

        if (farWeight > 0)
        {
            float3 farCoord = float3(0, 0, 0);
            bool farOutside = true;
            float farOccluder = 1;
            float farVisibility = SampleFar(input.CameraPosition, offsetNormal, slope, farCoord, farOutside, farOccluder);

            // カスケードから外れている画素と、カスケードを引かなかった画素は、遠景の影マップの結果をそのまま使います。
            float weight = outside ? 1 : farWeight;
            visibility = lerp(visibility, farVisibility, weight);
            if (weight > 0.5)
            {
                tileIndex = 4;
                shadowCoord = farCoord;
                outside = farOutside;
                nearestOccluder = farOccluder;
            }
            else
            {
                outside = outside && farOutside;
            }
        }
    }
    else if (!meshNormals)
    {
        // 太陽に背を向けた面は、それ自体の陰の中にあります。下の計算で落ちた影と同じ暗さにそろえます。
        outside = false;
    }

    if (lookFade <= 0)
    {
        return visibilityView ? float4(0.2, 0.2, 0.2, 1) : float4(1, 1, 1, 1);
    }

    if (visibilityView)
    {
        // 光源から見えている割合だけを表します。青は光源に背を向けた面、赤紫は影マップの範囲外です。
        if (turnedAway) return float4(0, 0, 1, 1);
        if (outside) return float4(1, 0, 1, 1);
        if (visibility > 0.999) return float4(1, 1, 1, 1);

        // 影のときは、遮っている物体が受け手から光源の向きに何 m 離れているかを色で表します。
        // 赤 0.2 m 未満 (自分自身)、橙 2 m 未満、緑 10 m 未満、水色 50 m 未満、黄 50 m 以上。
        float range = (tileIndex > 3.5) ? g_FarParams.z : (tileIndex < 0.5) ? g_DepthRange.x : ((tileIndex < 1.5) ? g_DepthRange.y : ((tileIndex < 2.5) ? g_DepthRange.z : g_DepthRange.w));
        float gap = (shadowCoord.z - nearestOccluder) * range;
        if (gap < 0.2) return float4(1, 0, 0, 1);
        if (gap < 2) return float4(1, 0.6, 0, 1);
        if (gap < 10) return float4(0, 0.8, 0, 1);
        if (gap < 50) return float4(0, 0.9, 0.9, 1);
        return float4(1, 1, 0, 1);
    }

    if (debugView)
    {
        // 赤・緑・青・黄でカスケードを、水色で遠景の影マップを、明るさで影の判定 (暗い = 影) を表します。
        // 光源に背を向けた面は紫、影マップの範囲外は白黒の縞で表します。
        if (turnedAway) return float4(0.6, 0.3, 0.8, 1);
        if (outside) return float4(frac(depth * 0.5) < 0.5 ? float3(1, 1, 1) : float3(0.2, 0.2, 0.2), 1);

        float3 tint = (tileIndex > 3.5) ? float3(0.45, 1, 1) : (tileIndex < 0.5) ? float3(1, 0.45, 0.45)
            : ((tileIndex < 1.5) ? float3(0.45, 1, 0.45)
            : ((tileIndex < 2.5) ? float3(0.45, 0.45, 1) : float3(1, 1, 0.45)));
        return float4(tint * (0.25 + 0.75 * visibility), 1);
    }

    // 日が当たっている割合は、影マップから見た見え方と、面が太陽の側へ向いている度合いの積です。
    // 奥で薄めるのは、影マップから見た見え方 (落ちた影) だけです (castFade)。lookFade は全体を薄めます。
    float occlusion = g_Params.x * (1 - lerp(1, visibility, castFade) * sunFacing) * lookFade;

    // BVE がこの画素を描いた明るさと、日陰での明るさです。
    // モデルの法線で計算するときは、BVE の陰影も同じ法線で求め直します (0.1.8 までの動き)。
    // それ以外では、BVE が実際に使った頂点の法線と光の向きで頂点ごとに求めた値を使い、
    // 日陰の明るさを「直射光を除いた明るさ」(環境光と自己発光の分) にそろえます。BVE が法線の向きしだいで
    // 当てた直射光は、法線が正しくても傾いていても日陰ではすべて取り除かれ、日陰の面はどれも同じ明るさになります。
    float3 lit;
    float3 shadowed;
    if (meshNormals)
    {
        lit = saturate(g_BaseTerm.rgb + g_DirectTerm.rgb * nDotL);
        shadowed = saturate(g_BaseTerm.rgb + g_DirectTerm.rgb * (nDotL * (1 - occlusion)));
    }
    else
    {
        // 頭打ち (環境光と直射光の和が 1 を超える面) の余りも BVE と同じく残します。頭打ちしない面では、
        // 日陰の明るさは「直射光を除いた明るさ」に影の濃さ (Strength) の分だけ近づきます。
        lit = saturate(g_BaseTerm.rgb + g_DirectTerm.rgb * input.BveDirect);
        shadowed = saturate(g_BaseTerm.rgb + g_DirectTerm.rgb * (input.BveDirect * (1 - occlusion)));
    }
    float3 factor = (lit > 1e-4) ? shadowed / max(lit, 1e-4) : float3(1, 1, 1);

    // 頭打ちする面では、BVE が描いた明るさは頂点ごとに 1 で切ってから補間した値 (BveLit) で、
    // 画素ごとに求めた lit より三角形の中ほどで暗くなります。lit との比のまま掛けると、日陰で三角形ごとの帯が出ます
    // (中央西線 勝川の高架壁。環境光 0.6 と直射光 0.7 で頭打ちしていました)。
    // そこで、画素ごとの式で直射光を取り除いた割合 t を求め、BVE の明るさから「直射光を除いた明るさ」へ t だけ寄せます。
    // 日なた (t = 0) では BVE の絵のまま、影の中 (t = 1) では面の中で一様な明るさになります。
    // 日なたも、面の本当の向きで照らし直します (Relight)。
    // BVE は頂点の法線で陰影を付けます。法線が崩れたモデル (中央西線 勝川の高架壁は、頂点の向きが天端の側へ 45〜55 度傾いていた) では、
    // 平らな壁の中に扇形の明暗が出ます。影の中は上で直射光を取り除いて一様にしていますが、日なたでは BVE の絵のままでした。
    // ここでは、BVE が実際に描いた明るさ (頂点ごとに頭打ちしてから補間した値) を、面の向きで求め直した明るさに置き換えます。
    // 法線が正しい面では、求め直した値は BVE の値とほぼ同じなので、明るさは変わりません。
    // 照らし直しは影マップを使わないので、影を薄くしていく範囲でも薄めません。重ね描きを打ち切る距離の手前 5% だけで、
    // BVE の法線の値へなめらかにつなぎます (それより遠くは BVE の絵のままです)。奥に物が無いとき (g_Blend.y が 2) は、描く所まで薄めません。
    bool relight = !meshNormals && !noNormals && g_Forward.z > 0.5;
    if (relight)
    {
        float3 bveLit = g_Glow.z > 0.5 ? input.BveLit : saturate(g_BaseTerm.rgb + g_DirectTerm.rgb * input.BveDirect);
        float relightFade = max(Smooth01(saturate((g_Params.z - radial) / max(g_Params.z * 0.05, 1e-3))), separate);
        float relitDirect = lerp(input.BveDirect, saturate(dot(normal, g_BveLightPS.xyz)), relightFade);
        float3 target = saturate(g_BaseTerm.rgb + g_DirectTerm.rgb * (relitDirect * (1 - occlusion)));
        // マスクは 2 倍まで表せます (合成が 2 倍乗算)。
        factor = (bveLit > 1e-4) ? min(target / max(bveLit, 1e-4), 2) : float3(1, 1, 1);
    }
    else if (!meshNormals && g_Glow.z > 0.5)
    {
        float3 unlit = saturate(g_BaseTerm.rgb);
        float3 removable = lit - unlit;
        float3 t = (removable > 1e-4) ? saturate((lit - shadowed) / max(removable, 1e-4)) : occlusion.xxx;
        float3 target = lerp(input.BveLit, unlit, t);
        factor = (input.BveLit > 1e-4) ? target / max(input.BveLit, 1e-4) : float3(1, 1, 1);
    }

    // 自己発光が最大でない面 (写真の板の旅客など、均一に明るく見せるための設定) は、BVE が明るさを頭打ちにするので、
    // 直射光を引いても暗くならず、影がほとんど乗りません (中央西線 勝川のホームの p_*、自己発光 0.8)。
    // 自己発光が無いものとしたときの日なたと日陰の明るさの比で、普通の面と同じだけ暗くします。日なたは BVE の絵のままです。
    // 自己発光が最大の面 (光源) は、下で影から外します。
    if (g_Glow.w > 0.5)
    {
        float directHere = meshNormals ? nDotL
            : (noNormals || g_Forward.z < 0.5 ? input.BveDirect : saturate(dot(normal, g_BveLightPS.xyz)));
        float3 ambientOnly = saturate(g_BaseTerm.rgb - g_Emissive.rgb);
        float3 litWithout = saturate(ambientOnly + g_DirectTerm.rgb * directHere);
        float3 shadowedWithout = saturate(ambientOnly + g_DirectTerm.rgb * (directHere * (1 - occlusion)));
        factor = (litWithout > 1e-4) ? shadowedWithout / max(litWithout, 1e-4) : float3(1, 1, 1);
        if (g_Emissive.w > 0.5)
        {
            // ルールで必ず影を受けると指定した物は、作者の自己発光を光源ではないものとみなし、
            // 同じ場所にある普通の物の明るさそのものにそろえます。太陽に背を向けた面は、日なたでも暗くなります。
            float3 bveShown = saturate(g_BaseTerm.rgb + g_DirectTerm.rgb * input.BveDirect);
            factor = (bveShown > 1e-4) ? min(shadowedWithout / max(bveShown, 1e-4), 2) : float3(1, 1, 1);
        }
    }

    // 面の明るさのうち、直射光が占める割合です。自己発光や環境光だけで光っている面は 0 に近くなります。
    // 信号機や室内灯のような面を暗くしないために使います。
    float3 full = saturate(g_BaseTerm.rgb + g_DirectTerm.rgb);
    // 路線の平行光が弱いときは、普通の面がほかの路線と同じ割合になるように持ち上げます。
    // 自己発光する面はもともと割合がほぼ 0 なので、持ち上げても暗くなりません。
    float sunShare = saturate(dot(g_DirectTerm.rgb, float3(1, 1, 1)) / max(dot(full, float3(1, 1, 1)), 1e-4)
        * g_Coverage.z);

    // BVE の固定機能ライティングは環境光が強く、直射光を取り除いただけでは影がほとんど見えません。
    // 影の部分と、光源に背を向けた面を、設定した分だけさらに暗くします。
    // 自列車から太陽が見えていないとき (トンネルの中など) は、見た目のための暗化を控えます。
    // BVE は屋内と屋外を区別しないので、そのままだと地下区間が一様に暗くなってしまいます。
    // 路線が指定した運転台の明るさと、影マップから見た太陽の見え方の、暗いほうを採ります。
    // 運転台の明るさは、橋や駅舎の下で少し落とす・トンネル照明で少し上げる、といった使い方も
    // されます。線形に効かせると誤って拾うので、はっきり暗いときだけ効く形にします。
    //
    // 日の差し方に合わせて、影の強さを目が慣れるように変えます。
    // 地上では必ず影を出し、地下では消します。地上でも駅の屋根の下などでは少しだけ薄くします (明順応・暗順応)。
    //
    // 判定は SunProbe.hlsl が線路に沿った前方の点で行い、ためを持たせています。
    //   r: 地上らしさ。近くに日が当たるか、地上から来て遠くに出口が見えるうちは 1、地下では 0。
    //      短い隧道、駅の大屋根、高架下は地上のままで、中は日陰として暗くなります。
    //   g: 近くの開け具合。開けた場所で 1、屋根の下などで下がります。
    // 路線の指定の Underground は、判定の値に K と C を重ねて効かせます (区間の外は K = 1、C = 0 で判定のまま)。
    float4 probe = tex2Dlod(s_Sunlit, float4(0.5, 0.5, 0, 0));
    float above = saturate(smoothstep(0.1, 0.6, probe.r) * g_Sunlit.x + g_Sunlit.y);

    // 路線が「運転台がとても暗い」と書いた区間は、地上の判定が付かないときだけ消します。
    // 高架下を暗く書いただけの場所で、影が消えないようにするためです。
    float cabBright = smoothstep(g_Cab.y, g_Cab.x, g_Cab.z);
    float cabOff = (1 - cabBright) * (1 - above);

    // 地上で薄くする幅は、近くの開け具合と運転台の明るさのうち、強いほうで決めます。最大 3 割です。
    float adaptOpen = lerp(0.7, 1, smoothstep(0.2, 0.8, probe.g));
    float adaptCab = lerp(0.75, 1, saturate((g_Cab.z - g_Cab.x) / max(1 - g_Cab.x, 1e-3)));
    float adapt = min(adaptOpen, adaptCab);

    float night = g_Cab.w;
    float sunVisible = min(above, night) * (1 - cabOff) * adapt;
    float look = lerp(g_Coverage.w, 1, sunVisible);

    // 照らし直しで明るくする分 (1 を超える分) は、影の暗化や青みと分けて扱います。
    float3 boost = max(factor, 1);
    factor = min(factor, 1);

    factor *= 1 - g_Shadow.x * occlusion * sunShare;
    factor *= 1 - g_Shadow.y * (1 - nDotL) * lookFade * sunShare;

    // 影に青みを足します。空からの光だけで照らされた日陰の色に近づきます。
    factor = 1 - (1 - factor) * float3(1 + 0.3 * g_Shadow.w, 1, 1 - 0.5 * g_Shadow.w);

    // 暗くしすぎないための下限です。トンネルの中のように、画面全体が影になる場所で効きます。
    factor = max(factor, g_Shadow.z) * boost;

    // 日なたは太陽の色を帯びます。低い太陽ほどオレンジに寄るので、日陰の青さとの差が出ます。
    // モデルの法線を使わない方式では、BVE が当てた直射光の割合 (面の傾き) と、太陽の側を向いている度合いで重みを付けます。
    float sunlit = saturate((meshNormals ? nDotL : input.BveDirect * sunFacing) * (1 - occlusion)) * sunShare;
    factor *= lerp(float3(1, 1, 1), g_SunColor.rgb, g_SunColor.a * sunlit);

    // 日の差さない場所では、影そのものを弱めます。地下駅やトンネルの中では影が出ません。
    // BVE は屋内と屋外を区別しないので、ここで判断しないと地下まで影が落ちてしまいます。
    factor = lerp(float3(1, 1, 1), factor, look);

    // 自分で光っている面は影を受けません。蛍光灯やヘッドライト、光る看板や信号の現示に
    // くっきり影が落ちると、光っているのに暗いという絵になります。
    factor = lerp(factor, float3(1, 1, 1), g_Glow.x);

    float fogVisibility = 1;
    if (g_Fog.x > 0.5)
    {
        fogVisibility = saturate((g_Fog.z - depth) / max(g_Fog.z - g_Fog.y, 1e-3));
    }
    factor = 1 - (1 - factor) * fogVisibility;

    // アルファは色ではなく、この面が画素を覆う割合です。合成器がこの割合で元のマスクに混ぜます。
    return float4(factor, coverage);
}
