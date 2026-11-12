using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace BveShadow.Core
{
    /// <summary>抜けのあるテクスチャを使った面の影の扱いです。</summary>
    public enum CutoutShadowMode
    {
        /// <summary>影を受けますが、影を落としません。板が落とす不自然な影を防ぎます。</summary>
        ReceiveOnly,

        /// <summary>影を落としますが、影を受けません。板の縞を防ぎます。</summary>
        CastOnly,

        /// <summary>影を落とし、影も受けます。</summary>
        Both,

        /// <summary>影に加わりません。</summary>
        None,
    }

    /// <summary>抜けのあるテクスチャを使った面を、BVE 本体にどう描かせるかです。</summary>
    public enum CutoutRenderMode
    {
        /// <summary>BVE の描き方をそのままにします。縁はアルファ合成でぼけます。</summary>
        Bve,

        /// <summary>
        /// アルファ合成をやめ、アルファテストで硬く抜かせます。
        /// 縁のなめらかさと引き換えに、抜きがはっきりし、影もそのとおりに乗ります。
        /// RailSim などで使われている描き方です。
        /// </summary>
        Clip,

        /// <summary>
        /// アルファを持つ面をすべて硬く抜かせます。縁はいちばんはっきりしますが、
        /// 一様に薄い汚れや影の板まで不透明になり、真っ黒な四角が出ることがあります。
        /// </summary>
        All,
    }

    /// <summary>ガラスのような半透明の面を、いつ描かせるかです。</summary>
    /// <summary>影の計算で、面の向きをどこから取るかです。</summary>
    /// <summary>天候です。路線の光のまま、晴天、曇天のどれで見せるかを選びます。</summary>
    public enum WeatherKind
    {
        /// <summary>路線の光のままです (路線規定)。何も変えません。</summary>
        Route,

        /// <summary>晴天です。直射光を強め、空の光を弱めて、影をはっきりさせます。</summary>
        Clear,

        /// <summary>曇天です。直射光と空の光をやや弱め、光を真上寄りにして、影を物の真下に薄くぼかします。</summary>
        Overcast,
    }

    public enum ShadowNormalMode
    {
        /// <summary>
        /// 三角形そのものの向きを使い、モデルの法線がそれと 15 度ほど以内でそろっている面 (円柱など) だけ、
        /// 明暗の境目をなめらかにするためにモデルの法線を混ぜます。既定です。
        /// </summary>
        Auto,

        /// <summary>
        /// 三角形そのものの向きだけを使います。モデルに書かれた法線は BVE の陰影のためのもので、
        /// なめらかに見せるために平均されていたり、裏返っていたりします。それに左右されません。
        /// </summary>
        Geometry,

        /// <summary>モデルに書かれた法線を使います。これまでの動きです。</summary>
        Mesh,

        /// <summary>
        /// 面の向きを使いません。影マップに写った物に遮られたところだけを影にします。
        /// 太陽に背を向けた面の暗さは、BVE の陰影に任せます。
        /// </summary>
        None,
    }

    public enum TransparentOrderMode
    {
        /// <summary>BVE のままです。建物の半透明の面は、他の列車より先に描かれます。</summary>
        Bve,

        /// <summary>
        /// 建物の半透明の面を、他の列車を描いたあとに回します。
        /// ガラスの奥を列車が通っても、列車がガラスより手前に見えなくなります。
        /// </summary>
        Late,
    }

    /// <summary>抜けのあるテクスチャを使った面の縁を、影マスクでどう扱うかです。</summary>
    public enum CutoutEdgeMode
    {
        /// <summary>
        /// BVE が描いた縁にそろえます。BVE が抜いた画素はここでも抜き、残った画素は面そのものとして
        /// 扱います。半透明合成をしている面だけ、その薄さぶんを影の重みにします。
        /// </summary>
        Match,

        /// <summary>
        /// <see cref="ShadowSettings.ReceiverAlpha"/> を境に、影を受ける画素と受けない画素をはっきり分けます。
        /// BVE 側の基準値が低すぎて、板全体が暗くなってしまう路線で使います。
        /// </summary>
        Hard,

        /// <summary>
        /// <see cref="ShadowSettings.ReceiverAlpha"/> から 1 へ、なだらかに影を濃くします。
        /// 柵や標識の縁が 1 画素ぶん明るく浮きますが、1.0.3 までと同じ見た目になります。
        /// </summary>
        Legacy,
    }

    /// <summary>BveShadow.ini の設定値です。</summary>
    public sealed class ShadowSettings
    {
        public bool Enabled { get; private set; } = true;

        /// <summary>カスケード 1 枚あたりの影マップの解像度 [px] です。</summary>
        public int Resolution { get; private set; } = 2048;

        /// <summary>
        /// 影の描画の重さの段階です (low / medium / high / ultra)。
        /// どの段階も、手前のカスケードより遠くは遠景の影マップで描画距離まで影を出すので、段階で影の届く距離は変わりません。
        /// 手前のカスケードの分け方 (Cascades)、間引く間隔 (CascadeUpdateInterval)、小物の省き方 (ReceiverMinPixels)、
        /// AO を効かせる距離 (AoDistance)、取っておく影マップの広さ (StaticCacheMargin、FarCacheMargin)、
        /// まとめて描き始める距離 (ReceiverBatchDistance) をまとめて決めます。
        /// 個別の項目を書けば、そちらが優先されます。
        /// 中央西線 勝川の計測では、重さのほとんどが遠く (180〜450 m) の物へ影を重ねる描画で、解像度はほとんど効きませんでした。
        /// 既定は medium です (勝川で素の BVE 60 fps に対し 46〜55 fps、high は 36〜38 fps)。
        /// 下の各項目の初期値も medium の値にそろえてあります。
        /// </summary>
        public string Quality { get; private set; } = "medium";

        /// <summary>手前の各カスケードが受け持つ距離の上限 [m] です。手前から順に並びます。最後の値より遠くは遠景の影マップが受け持ちます。</summary>
        public IReadOnlyList<float> CascadeDistances { get; private set; } = Array.AsReadOnly(new[] { 20f, 60f, 200f });

        /// <summary>
        /// 各カスケードを何フレームに 1 回描き直すかです。手前から順に 1〜8。1 は毎フレームです。
        /// 遠いカスケードは描く物が多いのに、1 フレームで動く量は 1 テクセルにも満たないので、間引いても見た目はほぼ変わりません。
        /// 描かないフレームは、地面に固定した座標系で前の影マップを使い回します。光の向きが変わったときや、
        /// カメラが余白を超えて動いたときは、すぐ描き直します。遠くを動く物 (他の列車) の影は、最大でこのフレーム数だけ遅れます。
        /// </summary>
        public IReadOnlyList<int> CascadeUpdateInterval { get; private set; } = Array.AsReadOnly(new[] { 1, 1, 2 });

        /// <summary>
        /// 画面の上でこの画素数 (半径) より小さく映る物には、影を重ねません。0 で省きません。
        /// 遠くの小物に影を重ねても見分けがつかないので、描く回数を減らすために省きます。
        /// この値から 1.5 倍までは大きさに応じて薄く重ね、2 枚目のカスケードより手前では省きません。
        /// </summary>
        public float ReceiverMinPixels { get; private set; } = 2f;

        /// <summary>
        /// 動かない物 (建物・線路・ホームなど) の影を取っておき、カメラがその範囲を出るまで使い回すかどうかです。
        /// 動く物 (他の列車・信号・自分の列車) の影だけを毎フレーム描き足します。真のときは CascadeUpdateInterval を使いません。
        /// </summary>
        public bool StaticShadowCache { get; private set; } = true;

        /// <summary>
        /// 取っておく影マップを、いま要る範囲の何倍の広さで描くかです (カスケードごと、手前から順に 1〜2)。
        /// 広いほどカメラが動いても長く使い回せますが、そのぶん影が粗くなります。
        /// 手前のカスケードは描く物が少なく描き直しても軽いので、狭くして細かさを保ちます。
        /// </summary>
        public IReadOnlyList<float> StaticCacheMargin { get; private set; } = Array.AsReadOnly(new[] { 1.1f, 1.2f, 1.25f });

        /// <summary>
        /// カスケード (Cascades) より遠くを、描画距離まで 1 枚の影マップ (遠景の影マップ) で覆うかどうかです。
        /// 偽 (FarShadow = off) なら今までどおり、最後のカスケードの奥で影が消えます。
        /// </summary>
        public bool FarShadowEnabled { get; private set; } = true;

        /// <summary>
        /// 遠景の影マップの奥の距離 [m] です。0 (FarShadow = auto) なら、BVE の前の描画距離・フォグの終わり・FarShadowMax の短いほうです。
        /// 値を書いたときも、描画距離とフォグの終わりより奥へは出しません。
        /// </summary>
        public float FarShadowDistance { get; private set; } = 0f;

        /// <summary>遠景の影マップの奥の距離の上限 [m] です (300〜3000)。</summary>
        public float FarShadowMax { get; private set; } = 1500f;

        /// <summary>遠景の影マップの解像度 [px] です (512〜4096)。Quality では変わりません。</summary>
        public int FarResolution { get; private set; } = 2048;

        /// <summary>遠景の影マップを、いま要る範囲の何倍の広さで描くかです (1.05〜2)。広いほど描き直しが減り、影が粗くなります。</summary>
        public float FarCacheMargin { get; private set; } = 1.15f;

        /// <summary>
        /// これより遠い物 (包み球の手前の端までの距離 [m]) は、影を重ねるときに同じモデルをまとめて描きます (BVE が描いた順ではなくなります)。
        /// 無限大 (ReceiverBatchDistance = off) なら、すべて 1 つずつ BVE の順に描きます (見比べるためです)。
        /// </summary>
        public float ReceiverBatchDistance { get; private set; } = 120f;

        public float Strength { get; private set; } = 0.9f;

        /// <summary>影の部分を、BVE の陰影よりさらに暗くする割合です。0〜1。</summary>
        public float Darkness { get; private set; } = 0.7f;

        /// <summary>
        /// 光源に背を向けた面を、さらに暗くする割合です。0〜1。
        /// ShadowNormals が Mesh のときだけ使います。ほかの方式では、太陽に背を向けた面を影と同じに扱うので要りません。
        /// </summary>
        public float AmbientDarkness { get; private set; } = 0.65f;

        /// <summary>
        /// 影の計算で、面の向きをどこから取るかです。既定は三角形そのものの向きを基本にする Auto です。
        /// モデルの法線で計算すると、BVE がその法線で付けた陰影の上に同じ陰影を重ねることになり、
        /// 日なたの壁まで暗くなったり、凹凸が平らに見えたりします。
        /// </summary>
        public ShadowNormalMode ShadowNormals { get; private set; } = ShadowNormalMode.Auto;

        /// <summary>
        /// 日なたも、面の本当の向き (ShadowNormals が auto か geometry のときの向き) で照らし直すかどうかです。
        /// 法線が崩れたモデルで BVE が付けた扇形の明暗を消します。法線が正しい面の明るさは変わりません。
        /// </summary>
        public bool Relight { get; private set; } = true;

        /// <summary>影の色味です。0 で灰色、1 に近づくほど青みがかった影になります。</summary>
        public float ShadowTint { get; private set; } = 0.08f;

        /// <summary>路線の Light 構文を無視して、太陽の向きを自分で決めるかどうかです。</summary>
        public bool LightOverride { get; private set; } = false;

        /// <summary>上書きする太陽の高さ [度] です。0 が地平線、90 が真上です。</summary>
        public float LightPitch { get; private set; } = 35f;

        /// <summary>上書きする太陽の方位 [度] です。路線の Light.Direction と同じ決めかたです。</summary>
        public float LightYaw { get; private set; } = 215f;

        /// <summary>暗くしたあとの明るさの下限です。トンネルの中などで暗くなりすぎるのを防ぎます。0〜1。</summary>
        public float MinBrightness { get; private set; } = 0.25f;
        public float Softness { get; private set; } = 1f;
        /// <summary>
        /// 影を引くときの深度の許容差です。影マップの 1 テクセルを単位にします。
        /// メートルの固定値だと、手前の細かいカスケードでは許容差が大きすぎて、
        /// 隣り合う物どうしの影 (戸袋が柱に落とす影など) まで消えてしまいます。
        /// テクセル単位にすると、どのカスケードでも効き方がそろいます。
        /// 光に対して寝ている面の縞は、NormalOffset のほうで防ぎます。
        /// </summary>
        public float DepthBiasTexels { get; private set; } = 1f;

        /// <summary>
        /// 受け側の点を法線方向へずらす量 [テクセル] です。
        /// 面が光に対して寝ているほど (sinθ に比例して) 大きくずらし、ぼかしの半径ぶんも増やします。
        /// </summary>
        public float NormalOffset { get; private set; } = 1.5f;

        /// <summary>信号機に影を受けさせるかどうかです。false にすると、現示が日陰で見づらくなるのを防げます。</summary>
        public bool SignalReceivesShadow { get; private set; } = false;

        /// <summary>自分の列車の影を、箱として影マップに描くかどうかです。BVE は自車を描かないため、そのままでは足元に影が出ません。</summary>
        public bool OwnTrainShadow { get; private set; } = true;

        /// <summary>自分の列車の箱の大きさ [m] です。</summary>
        public float OwnTrainLength { get; private set; } = 20f;
        public float OwnTrainWidth { get; private set; } = 2.9f;
        public float OwnTrainHeight { get; private set; } = 3.7f;

        /// <summary>運転台の目の位置から、車体の前端までの距離 [m] です。</summary>
        public float OwnTrainNose { get; private set; } = 1.5f;

        /// <summary>
        /// 影を出している間だけ、BVE がカメラの後ろを描く距離をこの長さ [m] まで伸ばします (0 なら BVE のまま)。
        /// BVE は後ろを 50 m ほどしか描かないので、通り過ぎた大きな建物がその範囲を出たとたんに、前へ伸びていた影ごと消えます。
        /// 後ろの物は画面に映らないので見た目は変わらず、影を落とす物としてだけ使われます。
        /// </summary>
        public float ShadowBackDistance { get; private set; } = 150f;

        /// <summary>いちばん手前のカスケードを、カメラより後ろへ広げる距離 [m] です。</summary>
        public float NearExtension { get; private set; } = 12f;

        /// <summary>カスケードの範囲より光源側に含める距離 [m] です。</summary>
        public float CasterBackDistance { get; private set; } = 150f;

        /// <summary>
        /// 影を落とす物体として扱う高さの上限 [m] です。カメラより上の高さで測ります。
        /// この高さより上にしかない物体は、空や雲の板とみなして影を落とさせません。0 で制限なしです。
        /// </summary>
        public float CasterMaxHeight { get; private set; } = 0f;

        /// <summary>
        /// 影を薄くして消す区間の割合です。遠景の影マップを使うときは、最後のカスケードから遠景の影マップの奥までのうち奥のこの割合
        /// (奥が描画距離かフォグの終わりなら 50 m まで)、使わないときは最後のカスケードのこの割合です。なめらかな形 (smoothstep) で薄めます。
        /// </summary>
        public float FadeRange { get; private set; } = 0.2f;

        /// <summary>
        /// 影を重ねる描画で深度を手前へ寄せる量の、カメラの近くでの上限です。遠くは距離に合わせて小さくします (FarShadowMath.ReceiverDepthBias)。
        /// W バッファーのときは、今までどおり D3D の DEPTHBIAS 値として使います。
        /// </summary>
        public float ReceiverDepthBias { get; private set; } = -0.00002f;

        /// <summary>影を重ねる描画で使う D3D の SLOPESCALEDEPTHBIAS 値です。</summary>
        public float ReceiverSlopeBias { get; private set; } = -1.0f;

        public float AlphaThreshold { get; private set; } = 0.5f;

        /// <summary>
        /// 影マスクを書き始めるアルファです。これより薄い面は影を受けません。
        /// 影マスクは合成後の画素に掛かるため、薄い面に書くとその面越しの背景まで暗くなります。
        /// </summary>
        public float ReceiverAlpha { get; private set; } = 0.45f;

        /// <summary>
        /// 平行光が弱く設定された路線で、影の濃さをどこまで補うかです。
        /// 影の濃さは「その面の明るさのうち直射光が占める割合」で弱めています。信号機や室内灯を
        /// 暗くしないための仕組みですが、路線全体の平行光が弱いと、普通の面まで一緒に弱まって
        /// しまいます。その路線で普通の面が取りうる割合がこの値より小さいときは、この値とみなして
        /// 計算します。0 で補いません。
        /// </summary>
        public float MinSunShare { get; private set; } = 0.6f;

        /// <summary>
        /// 現示を読みやすくする信号を、自列車の前方何 m まで対象にするかです。
        /// この範囲にある信号はすべて影を受けなくなります。運転士は手前だけでなく
        /// 遠方の現示も読むため、1 つに絞っていません。手前 1 割 (0.9〜1 倍) で、なめらかに影を受け始めます。
        /// </summary>
        public float SignalRange { get; private set; } = 600f;

        /// <summary>
        /// 運転台の明るさがこの値より下なら、日の差さない場所とみなします。
        /// 地上でも 0.5〜0.75 を指定している路線があるので、低めに取っています。
        /// 橋や駅舎の下で少し落とすだけの指定を拾わないよう、下回ったぶんだけなめらかに効かせます。
        /// </summary>
        public float CabIlluminanceDark { get; private set; } = 0.25f;

        /// <summary>
        /// 太陽の高さがこの角度 [度] より下なら、影を出しません。
        /// 夜のシナリオで、地平線の下にある太陽の影が落ちるのを防ぎます。
        /// </summary>
        public float MinSunElevation { get; private set; } = 2f;

        /// <summary>
        /// カスケードの境界で、隣と混ぜる帯の割合です。0 で混ぜません。
        /// 切り替えが一瞬で起きると、走行中に地面を横切る線が手前へ流れていきます。
        /// </summary>
        public float CascadeBlend { get; private set; } = 0.3f;

        /// <summary>
        /// 路線が CabIlluminance 構文で指定した運転台の明るさを、暗い場所の判断に使うかどうかです。
        /// 路線作者が「ここは暗い」と書いている区間なので、影マップからの推定より確かです。
        /// </summary>
        public bool UseCabIlluminance { get; private set; } = true;

        /// <summary>
        /// 太陽が見えているかの判定を、前のフレームからどれだけ寄せるかです。
        /// 小さいほど一瞬の遮蔽に動じず、続けて遮られたときだけ切り替わります。
        /// 60 フレーム毎秒で 0.03 なら、落ち着くまでおよそ 1 秒です。
        /// </summary>
        public float CoveredFollow { get; private set; } = 0.03f;

        /// <summary>
        /// 自列車から太陽が見えないとき (トンネルの中など) に、影をどれだけ残すかです。
        /// BVE は屋内と屋外を区別しないため、平行光を切っていない路線では地下まで影が落ちます。
        /// 0 で影を出さず、1 で屋外と同じだけ出します。
        /// </summary>
        public float CoveredShadow { get; private set; } = 0f;

        /// <summary>
        /// 上から見た覆いを、日の差さない場所の判定に使うかどうかです。真上から見下ろした小さな高さの地図 (160 m 四方、8 フレームに 1 回) で、
        /// 運転台のまわりと線路の前後の点の上に物があるかを数え、全部覆われたまま 40 m 進んだ所は、太陽の向きによらず地下とみなします。
        /// 路線の光が真横を向いている路線や、太陽が低いときに、トンネルの中を地上と取り違えないためです。
        /// 駅の屋根や短い高架下は、近くに切れ目があるので今までの判定のままです。
        /// </summary>
        public bool SkyCover { get; private set; } = true;

        /// <summary>抜けのあるテクスチャ (透過 PNG) を使った面の影の扱いです。</summary>
        public CutoutShadowMode CutoutShadow { get; private set; } = CutoutShadowMode.Both;

        /// <summary>抜けのあるテクスチャを使った面の縁を、影マスクでどう扱うかです。</summary>
        public CutoutEdgeMode CutoutEdge { get; private set; } = CutoutEdgeMode.Match;

        /// <summary>建物の半透明の面 (ガラスなど) を、他の列車の前と後のどちらで描かせるかです。</summary>
        public TransparentOrderMode TransparentOrder { get; private set; } = TransparentOrderMode.Late;

        /// <summary>
        /// 抜けのあるテクスチャを使った面を、BVE 本体にどう描かせるかです。
        /// clip にすると、柵や木の縁がぼけなくなり、影もその形のとおりに乗ります。
        /// </summary>
        public CutoutRenderMode CutoutRender { get; private set; } = CutoutRenderMode.Clip;

        /// <summary>
        /// 抜きのテクスチャで、透明な部分に残った色を隣の色で埋めるかどうかです。
        /// 透過 PNG は抜いた部分に下絵の色 (多くは真っ青) が残っていることが多く、
        /// 拡大や縮小で隣と混ざって、架線柱の斜材などの縁に青い筋として出ます。
        /// 変えたときは、シナリオを読み直すと効きます。
        /// </summary>
        public bool CutoutBleed { get; private set; } = true;

        /// <summary>
        /// <see cref="CutoutRender"/> が clip のときに、どのアルファから先を描くかです。
        /// 上げると細い物が痩せ、下げると縁のぼけた部分まで残ります。
        /// </summary>
        public float CutoutRenderAlpha { get; private set; } = 0.5f;

        /// <summary>
        /// 自己発光で光っている面を、影からどれだけ守るかです。
        /// 1 で、光りきっている面には影を落としません。0 で守りません。
        /// 蛍光灯やヘッドライト、光る看板や信号の現示が暗くなるのを防ぎます。
        /// </summary>
        public float GlowKeepsLight { get; private set; } = 1f;

        /// <summary>
        /// ガラスのような半透明の面が、光をさえぎる強さです (0〜1)。
        /// 面のアルファにこれを掛けたぶんだけ、ガラス越しに落ちる光を弱めます。0 で無効です。
        /// </summary>
        public float GlassShadow { get; private set; } = 0.6f;

        /// <summary>
        /// アンビエントオクルージョン (AO) の濃さです (0〜3)。0 で使いません。1 を超えると強調します。
        /// 隅や物の根元、軒下のように、まわりに面が迫っている所をやわらかく暗くします。
        /// 画面の奥行きから求めるので、路線データは変えません。地下でも効きます。
        /// </summary>
        public float AmbientOcclusion { get; private set; } = 2f;

        /// <summary>AO を調べる範囲の半径 [m] です。大きいほど広く、ぼんやり暗くなります。</summary>
        public float AoRadius { get; private set; } = 1f;

        /// <summary>AO を効かせる距離 [m] です。これより遠くでは薄れて消えます。</summary>
        public float AoDistance { get; private set; } = 60f;

        /// <summary>
        /// AO のために、画面の外をどれだけ余分に見ておくかです。画面の幅と高さに対する割合で、上下左右それぞれの幅です (0〜0.5)。
        /// 画面のすぐ外にある床や壁も、AO を求める手がかりにします。0 にすると、画面の端 (特に手前の下端) で AO が薄くなります。
        /// </summary>
        public float AoGuardBand { get; private set; } = 0.25f;

        /// <summary>直射光の当たっている面に AO を効かせる割合です (0〜1)。日陰と地下では常に全部効かせます。</summary>
        public float AoSunlit { get; private set; } = 1f;

        /// <summary>
        /// 面の明るさのうち自己発光が占める割合が、これを超えたら影を弱め始めます。
        /// 低くすると、少し発光しているだけの面まで影を受けなくなります。
        /// </summary>
        public float GlowThreshold { get; private set; } = 0.5f;
        public bool CastFromTranslucent { get; private set; } = false;

        /// <summary>画面全体のコントラストです。1 で変えません。</summary>
        public float Contrast { get; private set; } = 1f;

        /// <summary>
        /// 画面全体のホワイトバランス [K] です (2000〜20000)。カメラや写真の現像ソフトと同じ数え方で、
        /// 低いほど青く (2000 でかなり青く)、高いほど黄色く (暖かく) なります。6500 で絵は変わりません。
        /// 路線のテクスチャが黄色っぽいなら低め (5500 など)、青っぽいなら高め (7500 など) にします。
        /// </summary>
        public float Temperature { get; private set; } = ColorTemperature.Neutral;

        /// <summary>
        /// 路線の作者が決めるホワイトバランス [K] です (2000〜20000)。Temperature と同じ数え方で、
        /// 6500 からのずれを Temperature と足し合わせて (ミレッドで) 効かせます。利用者の好みとは別に、路線の色を整えるのに使います。
        /// </summary>
        public float RouteTemperature { get; private set; } = ColorTemperature.Neutral;

        /// <summary>緑 (−) 〜 マゼンタ (＋) の色かぶりの補正です (−1〜1)。写真の現像ソフトと同じ向きです。0 で変えません。</summary>
        public float Tint { get; private set; }

        /// <summary>路線の作者が決める、緑〜マゼンタの補正です (−1〜1)。Tint と足し合わせて効かせます。</summary>
        public float RouteTint { get; private set; }

        /// <summary>
        /// 明るい所 (白い空、灯り) で、色温度の補正をどれだけ弱めるかです (0〜1)。
        /// 強く補正しても、白が色付いたり、1 つの色だけ飽和したりしないようにします。
        /// </summary>
        public float WhitePreserve { get; private set; } = 0.7f;

        /// <summary>
        /// 夜とトンネルの中で、自己発光物 (光源) と自列車の前照灯で周りを照らすかどうかです (試作)。
        /// 昼の屋外では何もしないので、重さは増えません。
        /// </summary>
        public bool LocalLights { get; private set; } = true;

        /// <summary>
        /// 夜とみなす BVE の光の明るさです (0〜2)。RailSim の Lighting の NightThreshold にならった名前です。
        /// 路線の光 (Light.Diffuse と Light.Ambient の和の明るさ) がこれより暗いと、局所光を点けはじめます。
        /// </summary>
        public float NightThreshold { get; private set; } = 0.6f;

        /// <summary>
        /// トンネルの中 (日の差さない所と判定された所) の光の扱いです。
        /// auto: 路線の指定 (Zone の TunnelLighting) に従います。指定が無ければ route と同じです。既定です。
        /// route: 路線の光のまま (太陽の影と暗化だけを控えます。いままでの動きです)、
        /// dark: 太陽の光を消し、空の光も TunnelAmbient まで弱めて、局所光 (照明と前照灯) で照らします。
        /// dark は、照明が自己発光になっていない路線では駅が暗くなるので、BveShadow.rules.txt の LightSource と合わせて使います。
        /// route と dark は利用者の選択として、路線の指定より優先します。
        /// </summary>
        public string TunnelLighting { get; private set; } = "auto";

        /// <summary>
        /// TunnelLighting = dark でも、駅のホームでは路線の光のままにするかどうかです (駅は従来、駅間は新方式)。
        /// 路線に登録された駅の停止位置から StationLength だけ手前までを駅とし、前後 StationFade で切り替えます。
        /// </summary>
        public bool TunnelStations { get; private set; } = true;

        /// <summary>
        /// 自列車が駅のホームの範囲 (StationLength・StationFade) にいるあいだの、影の濃さの倍率です (0〜1、1 なら変えません)。
        /// 屋根の下の駅は、実物では照明や天窓で明るいのに、太陽の光だけで考えると構内全体が屋根の影で暗くなるためです。
        /// </summary>
        public float StationShadow { get; private set; } = 0.5f;

        /// <summary>駅とみなす範囲の長さ [m] です。停止位置から手前へ測ります (ホームの長さほど)。</summary>
        public float StationLength { get; private set; } = 210f;

        /// <summary>駅の範囲の前後で、路線の光と暗いトンネルを切り替える長さ [m] です。</summary>
        public float StationFade { get; private set; } = 120f;

        /// <summary>
        /// 直射光の無い路線 (Light.Diffuse が 0 で、環境光だけで一様に照らす路線) の扱いです。
        /// auto: 地上では環境光の一部 (FlatLightSunShare) を太陽の直射光に回し、影と時刻の変化が付くようにします。
        /// 地下 (日の差さない所) では路線の光のままです。off: 路線の光のまま (影は出ません)。
        /// </summary>
        public string FlatLightSun { get; private set; } = "auto";

        /// <summary>
        /// 晴天 (Weather = clear) のとき、空 (背景) を青空へ寄せる強さです (0〜1、0 なら路線の空のまま)。
        /// 路線の空のテクスチャが曇り空でも、晴れた日らしく見えるようにします。天頂ほど濃い青、地平線ほど淡くします。
        /// </summary>
        public float ClearSky { get; private set; } = 1f;

        /// <summary>直射光の無い路線で、環境光から太陽の直射光に回す割合です (0〜0.9)。</summary>
        public float FlatLightSunShare { get; private set; } = 0.5f;

        /// <summary>
        /// 路線の光 (Light.Direction) を、BVE のとおり線路の向きに合わせて回すかどうかです。
        /// false (既定) なら、路線が光の向きを変えるまで、地面に対して向きを固定します。カーブで建物の影が回らなくなります。
        /// BVE の陰影 (面の明暗) も、影と同じ向きにそろえます。季節と時刻から太陽を求めているときは使いません。
        /// </summary>
        public bool RouteLightFollowsTrack { get; private set; }

        /// <summary>
        /// 床下などの疑似影の板 (真っ黒な板にぼかしたアルファの絵を貼ったもの) の扱いです。
        /// keep: 路線のまま BVE が描きます (板の縁で BveShadow の影が四角く途切れることがあります)、
        /// merge: BVE には描かせず、板の濃さを BveShadow の影に掛けて描きます (重なった所だけ影が濃くなります)、
        /// hide: 影を出している間は描きません。どれも路線のファイルは変えず、影を切れば元の描き方に戻ります。
        /// </summary>
        public string FakeShadows { get; private set; } = "merge";

        /// <summary>
        /// TunnelLighting = dark のときに残す、空の光 (環境光) の割合です (0〜1)。
        /// NaN は auto で、路線の指定 (Zone の TunnelAmbient) に従います。指定が無ければ <see cref="DefaultTunnelAmbient"/> です。既定です。
        /// 値を書けば利用者の選択として、路線の指定より優先します。
        /// </summary>
        public float TunnelAmbient { get; private set; } = float.NaN;

        /// <summary>TunnelAmbient が auto (路線の指定に従う) かどうかです。</summary>
        public bool TunnelAmbientIsAuto => float.IsNaN(TunnelAmbient);

        /// <summary>TunnelAmbient が auto で、路線の指定も無いときの値です。今までのひな形の値です。</summary>
        public const float DefaultTunnelAmbient = 0.35f;

        /// <summary>TunnelAmbient の値です。auto のときは路線の指定が無いときの値 (<see cref="DefaultTunnelAmbient"/>) にします。</summary>
        public float TunnelAmbientOrDefault => TunnelAmbientIsAuto ? DefaultTunnelAmbient : TunnelAmbient;

        /// <summary>トンネルの中 (日の差さない所) で、昼でも局所光を点ける強さです (0〜1)。0 なら夜だけ点けます。</summary>
        public float TunnelLights { get; private set; } = 0.6f;

        /// <summary>自己発光物の光の強さです (0〜4)。</summary>
        public float LocalLightIntensity { get; private set; } = 1f;

        /// <summary>自己発光物の光が届く距離 [m] の目安です (2〜40)。光源の大きさでも変わります。</summary>
        public float LocalLightRange { get; private set; } = 10f;

        /// <summary>一度に照らす自己発光物の数の上限です (0〜16)。近くて明るい順に選びます。</summary>
        public int LocalLightCount { get; private set; } = 16;

        /// <summary>カメラからこの距離 [m] までの自己発光物を光源として拾います (10〜200)。</summary>
        public float LocalLightDistance { get; private set; } = 80f;

        /// <summary>自列車の前照灯です (auto: 夜とトンネルで点ける、on: いつも点ける、off: 点けない)。</summary>
        public string Headlight { get; private set; } = "auto";

        /// <summary>前照灯の明るさです (0〜4)。</summary>
        public float HeadlightIntensity { get; private set; } = 1.2f;

        /// <summary>前照灯の光が届く距離 [m] です (20〜400)。</summary>
        public float HeadlightRange { get; private set; } = 160f;

        /// <summary>前照灯の光の広がり [度] です (半角、5〜60)。この内側が明るく、外側 2.4 倍までなだらかに暗くなります。</summary>
        public float HeadlightAngle { get; private set; } = 9f;

        /// <summary>前照灯のレールからの高さ [m] です (0〜5)。京急の車両のように車体の上部にあるなら 3.3 ほどです。</summary>
        public float HeadlightHeight { get; private set; } = 3.3f;

        /// <summary>前照灯の光で物の影を落とすかどうかです。前照灯から見た影マップを 1 枚描きます。</summary>
        public bool HeadlightShadow { get; private set; } = true;

        /// <summary>左右の前照灯の間隔 [m] です (0〜3)。0 なら中央に 1 灯です。</summary>
        public float HeadlightSpacing { get; private set; } = 2f;

        /// <summary>
        /// 前照灯の向きです。high: ほぼ水平に遠くまで照らす (ハイビーム)、low: 下へ向けて手前を広めに照らす (ロービーム、減光)。
        /// 運転中は HeadlightKey で切り替えられます。
        /// </summary>
        public string HeadlightBeam { get; private set; } = "high";

        /// <summary>
        /// 前照灯の光の色です。halogen (3400 K)・hid (4300 K)・led (5700 K) の名前か、色温度 [K] を数で書きます (2500〜9000)。
        /// 京急の車両のようなハロゲンは黄色みのある白、最近の車両の LED や HID は白い光です。
        /// auto (既定) は、車両の指定の Lamp に色があればその色、無ければ halogen です (車両の仕様 7.4)。
        /// </summary>
        public string HeadlightColor { get; private set; } = "auto";

        /// <summary>
        /// <see cref="HeadlightColor"/> の色温度 [K] です。auto なら halogen と同じ 3400 K で、車両の指定に色の無い灯と、指定の無い車両に使います。
        /// </summary>
        public float HeadlightKelvin { get; private set; } = 3400f;

        /// <summary>前照灯の色が auto (車両の指定の色を使う) かどうかです。</summary>
        public bool HeadlightColorAuto => HeadlightColor == "auto";

        /// <summary>運転中に前照灯のハイビームとロービームを切り替えるキーです。none で無効にします。</summary>
        public string HeadlightKey { get; private set; } = "Ctrl+H";
        public int HeadlightKeyCode { get; private set; } = 0x48;   // H
        public bool HeadlightKeyCtrl { get; private set; } = true;
        public bool HeadlightKeyShift { get; private set; }
        public bool HeadlightKeyAlt { get; private set; }

        /// <summary>画面全体の明るさです。1 で変えません。</summary>
        public float Brightness { get; private set; } = 1f;

        /// <summary>画面全体の彩度です。1 で変えません。</summary>
        public float Saturation { get; private set; } = 1f;

        /// <summary>黒の持ち上げです。0 で変えません。影が沈みきらない調子になります。</summary>
        public float Lift { get; private set; } = 0f;

        /// <summary>色温度です。-1 で寒色、0 で変えず、+1 で暖色になります。</summary>
        public float WarmCool { get; private set; } = 0f;

        /// <summary>周辺光量を落とす強さです。0 で落としません。</summary>
        public float Vignette { get; private set; } = 0f;

        /// <summary>明るいところがにじむ強さです。0 でにじみません。信号や灯りもここでにじみます。</summary>
        public float Bloom { get; private set; } = 0.30f;

        /// <summary>にじませはじめる明るさです。大きいほど、本当に明るいものだけが残ります。</summary>
        public float BloomThreshold { get; private set; } = 0.86f;

        /// <summary>にじみの広がりです。1 で標準です。</summary>
        public float BloomSize { get; private set; } = 1.0f;

        /// <summary>暗部を締める強さです。0 で変えません。</summary>
        public float ShadowCrush { get; private set; } = 0f;

        /// <summary>逆光のときに、さらに暗部を締める強さです。目が絞られる感じになります。</summary>
        public float GlareCrush { get; private set; } = 0f;

        /// <summary>
        /// 効果全体の強さです。5 で味付けそのまま、0 で素の BVE、10 で倍になります。
        /// プリセットで方向を選び、ここで濃さを決める、という使い方を想定しています。
        /// </summary>
        public float Intensity { get; private set; } = 5f;

        /// <summary>日なたに掛ける、太陽の色の強さです。低い太陽ほどオレンジに寄ります。0 で変えません。</summary>
        public float SunWarmth { get; private set; } = 0f;

        /// <summary>白みが太陽のまわりに広がる幅です。画面の高さを 1 として測ります。</summary>
        public float WhiteoutSpread { get; private set; } = 0.9f;

        /// <summary>明るいほうが頭打ちになりはじめる値です。1 でばっさり切ります。</summary>
        public float HighlightKnee { get; private set; } = 1f;

        /// <summary>
        /// 調査用に、開始直後へ移動する距離程 [m] です。0 で移動しません。
        /// 駅間や特定の地点で影の出方を確かめたいときに使います。
        /// </summary>
        public float JumpTo { get; private set; } = 0f;

        /// <summary>調査用です。この速さ [km/h] で自列車を前へ動かし続けます。0 で動かしません。</summary>
        public float AutoRunSpeed { get; private set; } = 0f;

        /// <summary>調査用です。最初のこのフレーム数ぶん、影マップの位置合わせを BveShadow.trace.csv に記録します。</summary>
        public int TraceFrames { get; private set; } = 0;

        /// <summary>調査用です。走行中の画面を、このコマ数ぶん連続して保存します。0 で保存しません。</summary>
        public int SequenceFrames { get; private set; } = 0;

        /// <summary>調査用です。連続保存を、この距離程 [m] を過ぎてから始めます。0 なら最初から保存します。</summary>
        public float SequenceFrom { get; private set; } = 0;

        /// <summary>
        /// 調査用です。false にすると、影マップをそろえる座標系をブロックごとの付け替えに任せ、
        /// 光の向きも小さなためで合わせる、以前の動きに戻します。走行中の見え方を比べるためのものです。
        /// </summary>
        public bool StableAnchor { get; private set; } = true;

        /// <summary>
        /// 運転中に影を入り切りするキーです。none で無効にします。
        /// Ctrl、Shift、Alt と組み合わせられます。例: Ctrl+S、Shift+F5、F9。
        /// </summary>
        public string ToggleKey { get; private set; } = "Ctrl+S";

        /// <summary>
        /// 天候です (route: 路線のまま、clear: 晴天、overcast: 曇天)。
        /// BVE の路線は曇り気味の光で作られていることが多いので、晴天・曇天を選べるようにします。
        /// 個別の指定 (Strength など) をすべて当てたあとに、そこからの倍率として掛けます。書いた値は「基本の好み」として残ります。
        /// BVE の光 (Light.Ambient / Diffuse) の配分も実行中だけ変えます。路線データは変えません。影を切ると路線の光に戻ります。
        /// </summary>
        public WeatherKind Weather { get; private set; } = WeatherKind.Route;

        /// <summary>
        /// 天候が掛けた倍率とずれです。地下では天候の分を外すのに使います (路線の指定の Underground)。
        /// route では何も変えない値 (WeatherEffect.None) です。CopyFrom で同じものを指すように写します (書き換えないものとして扱います)。
        /// </summary>
        public WeatherEffect WeatherEffect { get; private set; } = WeatherEffect.None;

        /// <summary>天候で BVE の直射光 (Light.Diffuse) に掛ける倍率 (赤・緑・青) です。route では 1 です。</summary>
        public System.Numerics.Vector3 WeatherDiffuseGain => WeatherEffect.DiffuseGain;

        /// <summary>天候で BVE の空の光 (Light.Ambient) に掛ける倍率 (赤・緑・青) です。route では 1 です。</summary>
        public System.Numerics.Vector3 WeatherAmbientGain => WeatherEffect.AmbientGain;

        /// <summary>
        /// 天候で光の向きを真上へ寄せる割合です (0〜1)。route と clear では 0 です。
        /// 曇りの日は空全体が光るので、上を向いた面が明るく、横や下を向いた面は暗く、影は物の真下にぼんやりできます。
        /// </summary>
        public float WeatherLightTilt => WeatherEffect.LightTilt;

        /// <summary>運転中に天候を route → clear → overcast の順に切り替えるキーです。none で無効にします。</summary>
        public string WeatherKey { get; private set; } = "Ctrl+W";
        public int WeatherKeyCode { get; private set; } = 0x57;   // W
        public bool WeatherKeyCtrl { get; private set; } = true;
        public bool WeatherKeyShift { get; private set; }
        public bool WeatherKeyAlt { get; private set; }

        /// <summary>読み込んだ設定ファイルの行です。運転中に天候を切り替えるとき、読み直すのに使います。</summary>
        public IReadOnlyList<string> SourceLines { get; private set; } = Array.AsReadOnly(new string[0]);

        /// <summary>切り替えキーの仮想キーコードです。0 なら切り替えません。</summary>
        public int ToggleKeyCode { get; private set; } = 0x53;   // S
        public bool ToggleKeyCtrl { get; private set; } = true;
        public bool ToggleKeyShift { get; private set; }
        public bool ToggleKeyAlt { get; private set; }

        /// <summary>
        /// 季節から太陽の通り道を決めるかどうかです。off で路線の Light 構文に従います。
        /// spring / summer / autumn / winter を指定すると、シナリオの時刻から太陽の高さと
        /// 方位を計算し、運転しているあいだも動かします。夕方には影が伸びます。
        /// </summary>
        public string SunSeason { get; private set; } = "off";

        /// <summary>
        /// 時刻による変化です。季節 (SunSeason) を指定しているときに、太陽の高さに合わせて BVE の光の向き・色・強さと
        /// 空の色を変えます。夕方は光が暖かく弱くなり、日没後は暗く青くなって、局所光 (灯りと前照灯) が点きます。
        /// </summary>
        public bool DayCycle { get; private set; } = true;

        /// <summary>
        /// 時刻による変化で、運転台 (パネル) の明暗も日没後は夜の絵にするかどうかです。
        /// 路線の「運転台の明るさ」(CabIlluminance) を優先し、それより明るくはしません (トンネルで暗くした区間はそのままです)。
        /// </summary>
        public bool CabDayCycle { get; private set; } = true;

        /// <summary>
        /// 運転台 (パネル) の明暗を、運転台にかかる影に合わせるかどうかです。route: 路線のまま (影では変えません)、
        /// shadow: 影に連動 (昼の地上で、運転台がビルの陰や木漏れ日の陰に入ると、昼の絵の上限を下げます)、
        /// routefirst: 路線を優先 (影に連動しますが、路線が CabIlluminance で既定と違う明るさを書いた所では路線の値のままにします)。
        /// 運転台の日なたは、運転台の目の少し上の点で影マップを 9 か所引いて求めます。
        /// </summary>
        public string CabShadow { get; private set; } = "shadow";

        /// <summary><see cref="CabShadow"/> を列挙にした値です。毎フレーム読むので、文字列を比べずに済むよう、読んだときに決めておきます。</summary>
        public CabShadowMode CabShadowMode { get; private set; } = CabShadowMode.Shadow;

        /// <summary>
        /// 運転台が日陰に入りきったときに、運転台の昼の絵の上限に掛ける倍率です (0〜1)。1 で変えません。
        /// 上限 × lerp(1, CabShadowDim, 1 − 運転台の日なた) にします (昼の地上だけ)。
        /// </summary>
        public float CabShadowDim { get; private set; } = 0.75f;

        /// <summary>
        /// 太陽の位置を決める時刻の取り方です。bve: BVE の時計 (シナリオの時刻表どおりに進みます)、
        /// timetable: いまの位置の前後の駅に登録された時刻から距離程で割り振った時刻 (ジャンプしても合います)、
        /// 時:分 (例 17:30): その時刻に固定します。
        /// </summary>
        public string SunClock { get; private set; } = "bve";

        /// <summary>SunClock に時刻を書いたときの、その時刻 [時] です。それ以外は NaN です。</summary>
        public double SunClockHours { get; private set; } = double.NaN;

        /// <summary>太陽の位置を決める時刻に足す時間 [時] です (−24〜24)。朝の時刻表を夕方として試すときなどに使います。</summary>
        public float SunTimeOffset { get; private set; }

        /// <summary>
        /// 路線の経度 [度] です。時計の時刻 (標準時) と太陽の時刻のずれを直します。東京なら 139.7 で、
        /// 太陽は標準時より 19 分ほど早く南中します。
        /// </summary>
        public float SunLongitude { get; private set; } = 139.7f;

        /// <summary>標準時の基準の経度 [度] です。日本は 135 です。</summary>
        public float TimeZoneMeridian { get; private set; } = 135f;

        /// <summary>
        /// 季節による太陽の赤緯 [度] です。SunSeason から決まります。北半球での値です (夏が +23.44)。
        /// 南半球の場所で使うときは SunSeasonMath.Declination で、その場所の季節に直します。
        /// </summary>
        public float SunDeclination { get; private set; } = float.NaN;

        /// <summary>
        /// 北を指す BVE の向き [度] です。路線の初めの直線の向きから時計回りに測ります (走り始めの線路の向きではありません)。
        /// 路線の指定の Sun{} からも、路線の光からの推定でも北が決まらないときに使います。SunNorthMode = legacy のときだけ、今までどおり走り始めの線路の向きから測ります。
        /// </summary>
        public float SunNorth { get; private set; } = 0f;

        /// <summary>
        /// 北の向きの決め方です。auto: 路線の指定の Sun{}、無ければ路線の光 (Light.Direction) からの推定、それもできなければ SunNorth。
        /// noinfer: 推定をしません (Sun{}、無ければ SunNorth)。ini: いつも BveShadow.ini の値 (SunNorth・SunLatitude・SunLongitude・TimeZoneMeridian) です。
        /// legacy: 今までの式そのままで、走り始めの線路の向きから SunNorth を測ります (北の向きの補正も効きません)。
        /// </summary>
        public string SunNorthMode { get; private set; } = SunNorthAuto;

        public const string SunNorthAuto = "auto";
        public const string SunNorthNoInfer = "noinfer";
        public const string SunNorthIni = "ini";
        public const string SunNorthLegacy = "legacy";

        /// <summary>北の向きの補正 [度] (−180〜180) です。どの決め方で決めた北にも足します (legacy を除きます)。</summary>
        public float SunNorthTrim { get; private set; } = 0f;

        /// <summary>緯度 [度] (−90〜90) です。太陽の高さの計算に使います。南緯は負の数で、季節はその場所の季節になります。既定は東京です。</summary>
        public float SunLatitude { get; private set; } = 35.7f;

        /// <summary>画面全体に掛ける色です。</summary>
        public float TintRed { get; private set; } = 1f;
        public float TintGreen { get; private set; } = 1f;
        public float TintBlue { get; private set; } = 1f;

        /// <summary>
        /// 逆光のときに、どれだけ露出を絞るかです。大きいほど、明るいところは白く飛び、暗いところははっきり暗くなります。
        /// </summary>
        public float GlareContrast { get; private set; } = 0f;

        /// <summary>逆光のまぶしさを描くかどうかです。</summary>
        public bool SunGlare { get; private set; } = true;

        /// <summary>太陽本体の明るさです。0 で描きません。</summary>
        public float SunDisc { get; private set; } = 1.0f;

        /// <summary>太陽のまわりのにじみの強さです。画面全体ではなく、太陽の近くだけが光ります。</summary>
        public float SunHalo { get; private set; } = 0.35f;

        /// <summary>にじみの広がりです。太陽本体の半径の何倍まで光らせるかです。</summary>
        public float SunHaloSize { get; private set; } = 2.2f;

        /// <summary>太陽本体の見かけの大きさ [度] です。</summary>
        public float SunDiscSize { get; private set; } = 1.0f;

        /// <summary>太陽の方を向いたときに画面全体が白む強さです。0〜1。</summary>
        public float Whiteout { get; private set; } = 0.05f;

        /// <summary>白みを出しはじめる、視線と太陽の角度 [度] です。</summary>
        public float WhiteoutAngle { get; private set; } = 34f;

        /// <summary>白みと太陽本体の色です。</summary>
        public System.Numerics.Vector3 WhiteoutColor { get; private set; } = new System.Numerics.Vector3(1f, 1f, 1f);

        /// <summary>レンズのゴーストの強さです。0〜1。</summary>
        public float LensFlare { get; private set; } = 0.35f;

        /// <summary>ゴーストを出しはじめる、視線と太陽の角度 [度] です。</summary>
        public float LensFlareAngle { get; private set; } = 28f;

        /// <summary>太陽の光芒の筋の数です。0 で光芒を描きません。</summary>
        public float StarRays { get; private set; } = 6;

        /// <summary>光芒の明るさです。太陽本体に対する割合です。</summary>
        public float StarIntensity { get; private set; } = 0.5f;

        /// <summary>光芒の長さです。太陽本体の半径に対する倍率です。</summary>
        public float StarLength { get; private set; } = 3.2f;

        /// <summary>光芒の筋の細さです。大きいほど細く鋭くなります。</summary>
        public float StarSharpness { get; private set; } = 24f;

        /// <summary>光芒の横長さです。1 で丸、大きいほど横に伸びます。映画のような横一文字の光芒になります。</summary>
        public float StarAspect { get; private set; } = 1f;

        /// <summary>まぶしさのちらつきの度合いです。0〜1。</summary>
        public float Twinkle { get; private set; } = 0.08f;

        /// <summary>調査用表示です。0 は通常、1 はカスケードと影の判定を色で、2 は光源から見えている割合だけを白黒で表示します。</summary>
        public int DebugView { get; private set; } = 0;

        /// <summary>調査用に、影マップを画面の左上に表示するかどうかです。</summary>
        public bool ShowShadowMap { get; private set; } = false;

        /// <summary>影を 180 フレーム描画したあと、調査データを diagnostics フォルダーへ 1 回保存するかどうかです。</summary>
        public bool AutoCapture { get; private set; } = false;

        /// <summary>描画処理の所要時間と件数をログへ記録する間隔 [秒] です。0 で記録しません。</summary>
        public int MetricsIntervalSeconds { get; private set; } = 10;

        /// <summary>
        /// 調査用です。真なら影の記録と描画をすべて止め、フレームの間隔だけを測ります。
        /// 素の BVE と同じ描画で、BveShadow を入れたときと比べるためのものです。
        /// Enabled は BveEx のバージョン情報画面の状態で上書きされるので、比べるときはこちらを使います。
        /// </summary>
        public bool Bypass { get; private set; }

        /// <summary>
        /// 設定ファイルのひな形の版です。書いていなければ 0 です。
        /// 2 より古いひな形に書いてあった TunnelLighting = route と TunnelAmbient = 0.35 は、利用者が選んだ値ではないとみなして auto として読みます。
        /// </summary>
        public int IniVersion { get; private set; }

        /// <summary>
        /// 路線の指定 (BveShadow.txt など) の使い方です。
        /// on: すべて使う、user: BveShadow.user.txt と BveShadow.rules.txt だけ使う、off: 路線の指定を読まない (rules.txt は今までどおり効きます)。
        /// </summary>
        public string RouteProfile { get; private set; } = "on";

        /// <summary>路線の指定の色の補正 (WhiteBalance と SaturationScale) の効きです (0〜1)。0 で作者の色の補正を使いません。</summary>
        public float RouteWhiteBalance { get; private set; } = 1f;

        /// <summary>路線の指定の明るさの補正 (Exposure と FlatLight) の効きです (0〜1)。0 で作者の明るさの補正を使いません。</summary>
        public float RouteLight { get; private set; } = 1f;

        /// <summary>運転中に路線の指定を入り切りするキーです (見比べ用)。none で無効にします。</summary>
        public string RouteProfileKey { get; private set; } = "none";
        public int RouteProfileKeyCode { get; private set; }
        public bool RouteProfileKeyCtrl { get; private set; }
        public bool RouteProfileKeyShift { get; private set; }
        public bool RouteProfileKeyAlt { get; private set; }

        /// <summary>路線の指定を作る人のための調査です。区間の出入りをログに書き、ストラクチャーと材質の表を diagnostics に書きます。</summary>
        public bool RouteDebug { get; private set; }

        /// <summary>
        /// 起動時に PC の様子を調べるかどうかです (auto: 調べる、notice: 調べて知らせるが画質は変えない、off: 調べない)。
        /// auto では、影を出せない PC で影を切り、目安に届かない PC で画質を「低」で始め、BVE の読み込みエラーの一覧に 1 回だけ知らせます
        /// (SystemRequirements)。notice では、目安に届かない PC でも選んだ画質のまま始めます (影を出せない GPU では影を切ります)。
        /// </summary>
        public string SpecCheck { get; private set; } = "auto";

        // ---- 車両の灯火 (車両の仕様 11.1) ----

        /// <summary>
        /// 車両の灯火の指定 (BveShadow.Vehicle.txt・BveShadow.Vehicles フォルダー・同梱のプリセット) の使い方です。
        /// on: すべて使う、user: BveShadow.user.txt の Vehicle ブロックだけ使う、off: 探さない (今までと同じ 2 灯と BveShadow の切り替え)。
        /// ファイルを読むかどうかは、設定ファイルに書いた値だけで決めます (路線の RouteProfile と同じ)。
        /// </summary>
        public string VehicleProfile { get; private set; } = "on";

        /// <summary>
        /// 運転台の光の絵 (作者が描いた前照灯などの光) を隠すかどうかです。
        /// auto: 車両の指定と同梱のプリセットのとおりに隠す、profile: 車両の指定 (プリセットを除く) のとおりだけ隠す、off: 隠さない。
        /// </summary>
        public string VehiclePanelHide { get; private set; } = "auto";

        /// <summary>
        /// 前照灯のハイ・ローを何で決めるかです。
        /// auto: 状態の分かる車両は ATS プラグインに合わせる (その車両では HeadlightKey は効かない)、bveshadow: いつも HeadlightKey と一時停止の画面で決める。
        /// </summary>
        public string HeadlightControl { get; private set; } = "auto";

        /// <summary>HeadlightControl = bveshadow かどうかです (車両の状態を見ずに BveShadow の切り替えで決める)。</summary>
        public bool HeadlightControlByBveShadow => HeadlightControl == "bveshadow";

        /// <summary>車両の指定にある急行灯・標識灯・尾灯の光を描くかどうかです。</summary>
        public bool VehicleLamps { get; private set; } = true;

        /// <summary>
        /// 車両の灯の原点 (前の端の面と車体の中心線) を何で決めるかです。
        /// auto: 車両の指定 (プリセットを除く) があり、車両の [ViewPoint] が読めればそこから、無ければ ini (OwnTrainNose とカメラの中心)、
        /// viewpoint: いつも [ViewPoint] から、ini: いつも今までどおり。
        /// </summary>
        public string VehicleOrigin { get; private set; } = "auto";

        /// <summary>運転中に車両の指定を入り切りするキーです (見比べ用)。none (か空) で無効にします。</summary>
        public string VehicleProfileKey { get; private set; } = "none";
        public int VehicleProfileKeyCode { get; private set; }
        public bool VehicleProfileKeyCtrl { get; private set; }
        public bool VehicleProfileKeyShift { get; private set; }
        public bool VehicleProfileKeyAlt { get; private set; }

        /// <summary>車両の指定を作る人のための調査です (パネルの部品の表、状態の変化、押した ATS キーと変わったパネルの番号、下書き、灯の目印)。</summary>
        public bool VehicleDebug { get; private set; }

        /// <summary>
        /// 運転台の部品を隠す仕組みです (説明に載せない、確かめるためだけのキー)。
        /// hook: 部品の描画の前処理で飛ばす (既定)、list: 予備の仕組み (部品の一覧から抜く) を使う (車両の仕様 8.2)。
        /// </summary>
        public string VehiclePanelHideMethod { get; private set; } = "hook";

        /// <summary>
        /// 設定ファイル (と、重ねた運転中の上書き) に書いてあり、読み取れたキーです。大文字と小文字は区別しません。
        /// 古いひな形の値として auto に読み替えたキーは含めません。読むだけにしてください。
        /// </summary>
        public HashSet<string> ExplicitKeys { get; private set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>古いひな形の値を読み替えたときの知らせです。BveShadow の読み込み時に、ログへ 1 回書きます。</summary>
        public List<string> LegacyTemplateNotes { get; private set; } = new List<string>();

        public static ShadowSettings Default => new ShadowSettings();

        public static ShadowSettings Load(string path, ICollection<string> warnings)
        {
            if (!File.Exists(path)) return Default;

            try
            {
                return Parse(File.ReadAllLines(path), warnings);
            }
            catch (IOException ex)
            {
                warnings?.Add($"設定ファイルを読めないため、初期値を使います。{ex.Message}");
                return Default;
            }
            catch (UnauthorizedAccessException ex)
            {
                warnings?.Add($"設定ファイルへのアクセスが拒否されたため、初期値を使います。{ex.Message}");
                return Default;
            }
        }

        public static ShadowSettings Parse(IEnumerable<string> lines, ICollection<string> warnings)
            => Parse(lines, warnings, null);

        /// <param name="weatherOverride">ファイルの Weather の代わりに使う天候です。運転中に切り替えるときに渡します。</param>
        public static ShadowSettings Parse(IEnumerable<string> lines, ICollection<string> warnings, string weatherOverride)
        {
            var settings = new ShadowSettings();
            int lineNumber = 0;
            var source = new List<string>(lines);
            settings.SourceLines = source.AsReadOnly();
            lines = source;

            // 先に読み取る項目のうち、値を使えなかったものです。ExplicitKeys から外します。
            var unused = new List<string>();

            // 重さの段階も、先に当ててから個別の指定で上書きします。
            if (!settings.ApplyQuality(FindValue(lines, "Quality"), warnings)) unused.Add("Quality");

            // まぶしさの味付けは、先にプリセットを当ててから個別の指定で上書きします。
            if (!settings.ApplyPreset(FindValue(lines, "Preset") ?? FindValue(lines, "GlarePreset"), warnings))
            {
                unused.Add("Preset");
                unused.Add("GlarePreset");
            }
            if (!settings.ApplyIntensity(FindValue(lines, "Intensity"), warnings)) unused.Add("Intensity");

            // 古いひな形のままの値かどうかです。運転中の上書き (RuntimeSection より後の行) で選んだ値は、利用者が選んだ値として扱います。
            bool runtime = false;
            bool legacyTunnelLighting = false;
            bool legacyTunnelAmbient = false;

            foreach (string rawLine in lines)
            {
                lineNumber++;
                string line = StripComment(rawLine).Trim();
                if (line.Equals(RuntimeSection, StringComparison.Ordinal))
                {
                    runtime = true;
                    continue;
                }
                if (line.Length == 0 || line.StartsWith("[")) continue;

                int separator = line.IndexOf('=');
                if (separator <= 0)
                {
                    warnings?.Add($"{lineNumber} 行目: 「キー = 値」の形式ではありません。");
                    continue;
                }

                string key = line.Substring(0, separator).Trim();
                string value = line.Substring(separator + 1).Trim();

                try
                {
                    if (!settings.Apply(key, value))
                    {
                        warnings?.Add($"{lineNumber} 行目: 不明なキー「{key}」を無視しました。");
                        continue;
                    }
                    settings.ExplicitKeys.Add(key);
                    if (key.Equals("TunnelLighting", StringComparison.OrdinalIgnoreCase))
                    {
                        legacyTunnelLighting = !runtime && settings.TunnelLighting == "route";
                    }
                    else if (key.Equals("TunnelAmbient", StringComparison.OrdinalIgnoreCase))
                    {
                        legacyTunnelAmbient = !runtime && Math.Abs(settings.TunnelAmbient - DefaultTunnelAmbient) < 1e-6f;
                    }
                }
                catch (FormatException ex)
                {
                    warnings?.Add($"{lineNumber} 行目: {key} の値「{value}」を読めません。{ex.Message}");
                }
            }

            // 天候は、個別の指定をすべて当てたあとに、そこからの倍率として掛けます。
            if (weatherOverride != null) settings.ExplicitKeys.Add("Weather");
            if (!settings.ApplyWeather(weatherOverride ?? FindValue(lines, "Weather"), warnings)) unused.Add("Weather");
            foreach (string key in unused) settings.ExplicitKeys.Remove(key);

            // 今までのひな形には TunnelLighting = route と TunnelAmbient = 0.35 が書いてありました。
            // IniVersion の無い (2 より古い) ひな形でこの値のままなら、利用者が選んだ値ではないとみなし、路線の指定に従う auto として読みます。
            if (settings.IniVersion < 2)
            {
                if (legacyTunnelLighting)
                {
                    settings.TunnelLighting = "auto";
                    settings.ExplicitKeys.Remove("TunnelLighting");
                    settings.LegacyTemplateNotes.Add("古いひな形の TunnelLighting = route を auto として読みました。route に固定するなら IniVersion = 2 を書いてください。");
                }
                if (legacyTunnelAmbient)
                {
                    settings.TunnelAmbient = float.NaN;
                    settings.ExplicitKeys.Remove("TunnelAmbient");
                    settings.LegacyTemplateNotes.Add("古いひな形の TunnelAmbient = 0.35 を auto として読みました。0.35 に固定するなら IniVersion = 2 を書いてください。");
                }
            }
            return settings;
        }

        /// <summary>
        /// <see cref="Overlay"/> が運転中の上書きの前に置く行です。これより後の行は、利用者が運転中に選んだ値です
        /// (古いひな形の値の読み替えをしません)。「[」で始まるので、ほかの読み方では飛ばされます。
        /// </summary>
        public const string RuntimeSection = "[BveShadow.Runtime]";

        /// <summary>
        /// 別の設定の値を、すべてこの設定へ写します。描画の部品がこの設定を持ったままでも、
        /// 運転中の切り替え (天候) を反映できるようにするためです。
        /// </summary>
        public void CopyFrom(ShadowSettings other)
        {
            if (other is null) return;
            foreach (System.Reflection.PropertyInfo property in typeof(ShadowSettings).GetProperties(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
            {
                System.Reflection.MethodInfo setter = property.GetSetMethod(true);
                if (setter is null || property.GetIndexParameters().Length > 0) continue;
                setter.Invoke(this, new[] { property.GetValue(other) });
            }
        }

        /// <summary>
        /// 設定ファイルの行に、運転中に変えた値 (TS HUD の画面などから) を重ねた行を作ります。
        /// 変えたキーの行はファイルから外し、末尾に「キー = 値」を足します。
        /// Quality を変えたときは、Quality がまとめて決める個別の項目 (Cascades など) の行も外し、選んだ段階がそのまま効くようにします。
        /// </summary>
        public static List<string> Overlay(IEnumerable<string> lines, IEnumerable<KeyValuePair<string, string>> overrides)
        {
            var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var added = new List<string>();
            foreach (KeyValuePair<string, string> pair in overrides ?? new KeyValuePair<string, string>[0])
            {
                replaced.Add(pair.Key);
                if (pair.Key.Equals("Quality", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string key in QualityKeys) replaced.Add(key);
                }
                added.Add(pair.Key + " = " + pair.Value);
            }

            var result = new List<string>();
            foreach (string rawLine in lines ?? new string[0])
            {
                string line = StripComment(rawLine).Trim();
                int separator = line.IndexOf('=');
                if (separator > 0 && replaced.Contains(line.Substring(0, separator).Trim())) continue;
                result.Add(rawLine);
            }
            // 運転中に選んだ値は、古いひな形の値の読み替え (IniVersion) をせず、利用者の選択として読みます。
            if (added.Count > 0) result.Add(RuntimeSection);
            result.AddRange(added);
            return result;
        }

        /// <summary>Quality がまとめて決める個別の項目のキーです。運転中に影の画質を選ぶと、これらの行を設定ファイルから外して読みます (Overlay)。</summary>
        internal static readonly string[] QualityKeys = { "Cascades", "CascadeUpdateInterval", "ReceiverMinPixels", "AoDistance", "StaticCacheMargin", "FarCacheMargin", "ReceiverBatchDistance" };

        /// <summary>天候の次の候補です (route → clear → overcast → route)。</summary>
        public static WeatherKind NextWeather(WeatherKind weather)
            => weather == WeatherKind.Route ? WeatherKind.Clear : weather == WeatherKind.Clear ? WeatherKind.Overcast : WeatherKind.Route;

        /// <summary>天候の名前です (設定ファイルに書く値)。</summary>
        public static string WeatherName(WeatherKind weather)
            => weather == WeatherKind.Clear ? "clear" : weather == WeatherKind.Overcast ? "overcast" : "route";

        /// <summary><see cref="WeatherName"/> の逆です。分からない名前は route にします。</summary>
        public static WeatherKind ParseWeatherName(string name)
        {
            switch ((name ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "clear": return WeatherKind.Clear;
                case "overcast": return WeatherKind.Overcast;
                default: return WeatherKind.Route;
            }
        }

        /// <summary>
        /// 天候を当てます。個別の指定のあとに呼ぶので、値はそこからの倍率です。
        /// 数値は、BVE の路線によくある曇り気味の光 (環境光 0.6、直射光 0.7 前後) を基準に決めています。
        /// </summary>
        /// <returns>値を使ったかどうかです。書いていないか、分からない値なら偽です。</returns>
        private bool ApplyWeather(string value, ICollection<string> warnings)
        {
            if (string.IsNullOrEmpty(value)) return false;

            // 掛けた倍率とずれは WeatherEffect に残します。地下では、これで天候の分を外します。
            WeatherEffect effect;
            switch (value.Trim().ToLowerInvariant())
            {
                case "route":
                    Weather = WeatherKind.Route;
                    return true;

                case "clear":
                    Weather = WeatherKind.Clear;
                    effect = new WeatherEffect(WeatherKind.Clear);
                    // 晴れた日の直射光は強く少し暖かく、空の光は弱く少し青いです。
                    effect.DiffuseGain = new System.Numerics.Vector3(1.20f, 1.17f, 1.12f);
                    effect.AmbientGain = new System.Numerics.Vector3(0.80f, 0.82f, 0.88f);
                    (Darkness, effect.DarknessGain) = Weigh(Darkness, 1.1f, 0, 1);
                    (AmbientDarkness, effect.AmbientDarknessGain) = Weigh(AmbientDarkness, 1.1f, 0, 1);
                    (Whiteout, effect.WhiteoutGain) = Weigh(Whiteout, 1.2f, 0, 1);
                    (Saturation, effect.SaturationGain) = Weigh(Saturation, 1.12f, 0, 3);
                    (Contrast, effect.ContrastGain) = Weigh(Contrast, 1.06f, 0.2f, 3);
                    // 晴れた日は少し暖かく見せます (ホワイトバランス 6500 K なら 6700 K ほど)。
                    effect.MiredShift = ShiftMired(-5);
                    WeatherEffect = effect;
                    return true;

                case "overcast":
                    Weather = WeatherKind.Overcast;
                    effect = new WeatherEffect(WeatherKind.Overcast);
                    // 雲を通った光は、空全体から来ます。上を向いた面ほど明るく、屋根の下や物の真下は暗いままです。
                    // 光を真上寄り (太陽の高さ 35 度なら 75 度ほど) にして、強さを空の光ぶんに落とします。
                    // 環境光を強めると、屋根の裏まで明るくなって平板に見えるので、むしろ弱めます (池袋の大屋根で確かめました)。
                    // 影は物の真下に、薄くぼけて落ちます。そのぶん物の隅の暗がり (AO) が目立ちます。太陽のまぶしさはほぼ消えます。
                    effect.DiffuseGain = new System.Numerics.Vector3(0.80f, 0.80f, 0.82f);
                    effect.AmbientGain = new System.Numerics.Vector3(0.70f, 0.70f, 0.72f);
                    effect.LightTilt = 0.7f;
                    (Strength, effect.StrengthGain) = Weigh(Strength, 0.85f, 0, 1);
                    // ぼかしは 1 段だけ広げます。広げるほど影マップを引く回数が増えて重くなります。
                    float softness = Clamp(Softness + 1, 0, 4);
                    effect.SoftnessShift = softness - Softness;
                    Softness = softness;
                    (Darkness, effect.DarknessGain) = Weigh(Darkness, 0.6f, 0, 1);
                    (AmbientDarkness, effect.AmbientDarknessGain) = Weigh(AmbientDarkness, 0.3f, 0, 1);
                    (ShadowTint, effect.ShadowTintGain) = Weigh(ShadowTint, 0.3f, 0, 1);
                    (AmbientOcclusion, effect.AoGain) = Weigh(AmbientOcclusion, 1.3f, 0, 3);
                    (Whiteout, effect.WhiteoutGain) = Weigh(Whiteout, 0.15f, 0, 1);
                    (SunDisc, effect.SunDiscGain) = Weigh(SunDisc, 0.2f, 0, 4);
                    (StarIntensity, effect.StarIntensityGain) = Weigh(StarIntensity, 0.2f, 0, 4);
                    (LensFlare, effect.LensFlareGain) = Weigh(LensFlare, 0.1f, 0, 2);
                    Twinkle = 0;
                    effect.TwinkleGain = 0;
                    (Bloom, effect.BloomGain) = Weigh(Bloom, 0.6f, 0, 3);
                    (Saturation, effect.SaturationGain) = Weigh(Saturation, 0.9f, 0, 3);
                    (Contrast, effect.ContrastGain) = Weigh(Contrast, 0.95f, 0.2f, 3);
                    // 曇りの日は少し青く見せます (ホワイトバランス 6500 K なら 6050 K ほど)。
                    effect.MiredShift = ShiftMired(11);
                    WeatherEffect = effect;
                    return true;

                default:
                    warnings?.Add($"Weather の「{value}」は分かりません。route、clear、overcast のいずれかです。");
                    return false;
            }
        }

        /// <summary>
        /// 値に倍率を掛けて範囲に収めます。実際に掛かった倍率 (収めた後の値 ÷ 前の値) も返します。
        /// 前の値が 0 なら、外すときに割れないので名目の倍率を返します。
        /// </summary>
        private static (float value, float gain) Weigh(float value, float gain, float min, float max)
        {
            float result = Clamp(value * gain, min, max);
            return (result, Math.Abs(value) > 1e-6f ? result / value : gain);
        }

        /// <summary>Temperature をミレッドでずらして範囲に収め、実際にずれたミレッドを返します。</summary>
        private float ShiftMired(float mired)
        {
            float before = ColorTemperature.ToMired(Temperature);
            Temperature = Clamp(ColorTemperature.FromMired(before + mired), 2000, 20000);
            return ColorTemperature.ToMired(Temperature) - before;
        }

        /// <summary>指定したキーの値を、ファイル全体から先に探します。</summary>
        private static string FindValue(IEnumerable<string> lines, string key)
        {
            foreach (string rawLine in lines)
            {
                string line = StripComment(rawLine).Trim();
                int separator = line.IndexOf('=');
                if (separator <= 0) continue;
                if (!line.Substring(0, separator).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;

                return line.Substring(separator + 1).Trim();
            }

            return null;
        }

        /// <summary>季節の名前を、太陽の赤緯 [度] に直します。</summary>
        private void SetSunSeason(string value)
        {
            SunSeason = value ?? "off";

            switch (SunSeason.Trim().ToLowerInvariant())
            {
                // 春分と秋分の太陽は赤道の真上を通ります。
                case "spring":
                case "autumn":
                    SunDeclination = 0f;
                    return;

                // 夏至と冬至では、地軸の傾きのぶんだけ南北にずれます。
                case "summer":
                    SunDeclination = 23.44f;
                    return;
                case "winter":
                    SunDeclination = -23.44f;
                    return;

                default:
                    SunDeclination = float.NaN;
                    return;
            }
        }

        private void SetToggleKey(string value)
        {
            ToggleKey = value;
            ParseKey(value, out int code, out bool ctrl, out bool shift, out bool alt);
            ToggleKeyCode = code;
            ToggleKeyCtrl = ctrl;
            ToggleKeyShift = shift;
            ToggleKeyAlt = alt;
        }

        private void SetSunClock(string value)
        {
            string text = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (text == "bve" || text == "timetable")
            {
                SunClock = text;
                SunClockHours = double.NaN;
                return;
            }
            int colon = text.IndexOf(':');
            if (colon > 0
                && int.TryParse(text.Substring(0, colon), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int hour)
                && int.TryParse(text.Substring(colon + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int minute)
                && hour >= 0 && hour <= 47 && minute >= 0 && minute < 60)
            {
                SunClock = text;
                SunClockHours = hour + minute / 60.0;
                return;
            }
            throw new FormatException($"SunClock の「{value}」は分かりません。bve、timetable、または 17:30 のような時刻です。");
        }

        private void SetHeadlightBeam(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "high" && mode != "low") throw new FormatException($"HeadlightBeam の「{value}」は分かりません。high か low です。");
            HeadlightBeam = mode;
        }

        private void SetHeadlightKey(string value)
        {
            HeadlightKey = value;
            ParseKey(value, out int code, out bool ctrl, out bool shift, out bool alt);
            HeadlightKeyCode = code;
            HeadlightKeyCtrl = ctrl;
            HeadlightKeyShift = shift;
            HeadlightKeyAlt = alt;
        }

        private void SetSunNorthMode(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            switch (mode)
            {
                case SunNorthAuto: SunNorthMode = SunNorthAuto; return;
                case SunNorthNoInfer: SunNorthMode = SunNorthNoInfer; return;
                case SunNorthIni: SunNorthMode = SunNorthIni; return;
                case SunNorthLegacy: SunNorthMode = SunNorthLegacy; return;
                default: throw new FormatException($"SunNorthMode の「{value}」は分かりません。auto、noinfer、ini、legacy のどれかです。");
            }
        }

        private void SetFlatLightSun(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "auto" && mode != "off") throw new FormatException($"FlatLightSun の「{value}」は分かりません。auto か off です。");
            FlatLightSun = mode;
        }

        private void SetHeadlightColor(string value)
        {
            string text = (value ?? string.Empty).Trim().ToLowerInvariant();
            switch (text)
            {
                case "auto": HeadlightKelvin = 3400f; break;
                case "halogen": HeadlightKelvin = 3400f; break;
                case "hid": HeadlightKelvin = 4300f; break;
                case "led": HeadlightKelvin = 5700f; break;
                default:
                    HeadlightKelvin = Clamp(ParseFloat(text), 2500, 9000);
                    break;
            }
            HeadlightColor = text;
        }

        private void SetFakeShadows(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "keep" && mode != "merge" && mode != "hide") throw new FormatException($"FakeShadows の「{value}」は分かりません。keep、merge、hide のいずれかです。");
            FakeShadows = mode;
        }

        private void SetCabShadow(string value)
        {
            if (!CabShade.TryParseMode(value, out CabShadowMode mode)) throw new FormatException($"CabShadow の「{value}」は分かりません。route、shadow、routefirst のいずれかです。");
            CabShadow = CabShade.ModeName(mode);
            CabShadowMode = mode;
        }

        private void SetTunnelLighting(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "auto" && mode != "route" && mode != "dark") throw new FormatException($"TunnelLighting の「{value}」は分かりません。auto、route、dark のいずれかです。");
            TunnelLighting = mode;
        }

        private void SetTunnelAmbient(string value)
        {
            // auto は路線の指定に従います (NaN で持ちます)。
            if ((value ?? string.Empty).Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                TunnelAmbient = float.NaN;
                return;
            }
            TunnelAmbient = Clamp(ParseFloat(value), 0, 1);
        }

        private void SetRouteProfile(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "on" && mode != "user" && mode != "off") throw new FormatException($"RouteProfile の「{value}」は分かりません。on、user、off のいずれかです。");
            RouteProfile = mode;
        }

        private void SetSpecCheck(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "auto" && mode != "notice" && mode != "off") throw new FormatException($"SpecCheck の「{value}」は分かりません。auto か notice か off です。");
            SpecCheck = mode;
        }

        private void SetRouteProfileKey(string value)
        {
            RouteProfileKey = value;
            ParseKey(value, out int code, out bool ctrl, out bool shift, out bool alt);
            RouteProfileKeyCode = code;
            RouteProfileKeyCtrl = ctrl;
            RouteProfileKeyShift = shift;
            RouteProfileKeyAlt = alt;
        }

        private void SetVehicleProfile(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "on" && mode != "user" && mode != "off") throw new FormatException($"VehicleProfile の「{value}」は分かりません。on、user、off のいずれかです。");
            VehicleProfile = mode;
        }

        private void SetVehiclePanelHide(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "auto" && mode != "profile" && mode != "off") throw new FormatException($"VehiclePanelHide の「{value}」は分かりません。auto、profile、off のいずれかです。");
            VehiclePanelHide = mode;
        }

        private void SetHeadlightControl(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "auto" && mode != "bveshadow") throw new FormatException($"HeadlightControl の「{value}」は分かりません。auto か bveshadow です。");
            HeadlightControl = mode;
        }

        private void SetVehicleOrigin(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "auto" && mode != "viewpoint" && mode != "ini") throw new FormatException($"VehicleOrigin の「{value}」は分かりません。auto、viewpoint、ini のいずれかです。");
            VehicleOrigin = mode;
        }

        private void SetVehicleProfileKey(string value)
        {
            // 空のままの行 (VehicleProfileKey =) も none と同じに読みます。
            VehicleProfileKey = string.IsNullOrWhiteSpace(value) ? "none" : value;
            ParseKey(value, out int code, out bool ctrl, out bool shift, out bool alt);
            VehicleProfileKeyCode = code;
            VehicleProfileKeyCtrl = ctrl;
            VehicleProfileKeyShift = shift;
            VehicleProfileKeyAlt = alt;
        }

        private void SetVehiclePanelHideMethod(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "hook" && mode != "list") throw new FormatException($"VehiclePanelHideMethod の「{value}」は分かりません。hook か list です。");
            VehiclePanelHideMethod = mode;
        }

        private void SetHeadlight(string value)
        {
            string mode = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != "auto" && mode != "on" && mode != "off") throw new FormatException($"Headlight の「{value}」は分かりません。auto、on、off のいずれかです。");
            Headlight = mode;
        }

        private void SetWeatherKey(string value)
        {
            WeatherKey = value;
            ParseKey(value, out int code, out bool ctrl, out bool shift, out bool alt);
            WeatherKeyCode = code;
            WeatherKeyCtrl = ctrl;
            WeatherKeyShift = shift;
            WeatherKeyAlt = alt;
        }

        /// <summary>Ctrl+S のような指定を、仮想キーコードと修飾キーに分けます。キーが無ければ code は 0 です。</summary>
        private static void ParseKey(string value, out int code, out bool ctrl, out bool shift, out bool alt)
        {
            code = 0;
            ctrl = false;
            shift = false;
            alt = false;

            if (string.IsNullOrEmpty(value)) return;

            string[] parts = value.Split('+');
            string name = null;
            foreach (string part in parts)
            {
                string token = part.Trim();
                if (token.Length == 0) continue;

                switch (token.ToLowerInvariant())
                {
                    case "ctrl":
                    case "control":
                        ctrl = true;
                        break;
                    case "shift":
                        shift = true;
                        break;
                    case "alt":
                        alt = true;
                        break;
                    case "none":
                    case "off":
                        return;
                    default:
                        name = token;
                        break;
                }
            }

            if (name is null) return;

            if (name.Length == 1)
            {
                char c = char.ToUpperInvariant(name[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) code = c;
                return;
            }

            if ((name[0] == 'F' || name[0] == 'f') && int.TryParse(name.Substring(1), out int number)
                && number >= 1 && number <= 24)
            {
                code = 0x70 + number - 1;   // VK_F1 から順に並んでいます。
            }
        }

        /// <summary>
        /// 影とまぶしさの味付けをまとめて決めます。個別の指定があれば、そちらが優先されます。
        /// </summary>
        private bool ApplyQuality(string quality, ICollection<string> warnings)
        {
            if (string.IsNullOrEmpty(quality)) return false;

            switch (quality.ToLowerInvariant())
            {
                // どの段階も、カスケードより遠くは遠景の影マップで描画距離まで影を出します。段階で変わるのは、
                // 手前のカスケードの分け方、小物を省く大きさ、AO の距離、取っておく影マップの広さと、まとめて描き始める距離です。
                case "low":
                    // 最後のカスケードは medium と同じ 200 m です (120 m で切ると、遠景の影マップとの細かさの差が 6〜8 倍になり、ぼけが目に付くため)。
                    // 手前の 2 枚は前の版 (15・45 m) と同じくらい細かく保ちます (15・50 m)。線路や自列車の影が前の版より粗くならないようにです。
                    // 小物を大きく省き、AO は近くだけにし、60 m より遠い物はまとめて描きます。
                    SetQuality(new[] { 15f, 50f, 200f }, new[] { 1, 2, 4 }, 3f, 40f, new[] { 1.15f, 1.25f, 1.3f }, 1.2f, 60f);
                    break;
                case "medium":
                    // 既定です。値を変えるときは、各項目の初期値もそろえてください。
                    SetQuality(new[] { 20f, 60f, 200f }, new[] { 1, 1, 2 }, 2f, 60f, new[] { 1.1f, 1.2f, 1.25f }, 1.15f, 120f);
                    break;
                case "high":
                    SetQuality(new[] { 20f, 60f, 180f, 450f }, new[] { 1, 1, 2, 4 }, 1.5f, 80f, new[] { 1.1f, 1.2f, 1.25f, 1.25f }, 1.15f, 120f);
                    break;
                case "ultra":
                    // 4 枚目は前の版と同じ 600 m までです。450〜600 m を遠景の影マップに任せると、前の版より 1.2〜1.5 倍粗くなるためです。
                    // 小物もほとんど省かず、取っておく影マップも細かく保ち、200 m までは BVE の順に 1 つずつ描きます。
                    SetQuality(new[] { 20f, 60f, 200f, 600f }, new[] { 1, 1, 1, 2 }, 0.75f, 100f, new[] { 1.05f, 1.1f, 1.15f, 1.2f }, 1.1f, 200f);
                    break;
                default:
                    warnings?.Add($"Quality の「{quality}」は分かりません。low、medium、high、ultra のいずれかです。");
                    return false;
            }
            Quality = quality.ToLowerInvariant();
            return true;
        }

        private void SetQuality(float[] cascades, int[] intervals, float receiverMinPixels, float aoDistance, float[] staticMargins,
            float farCacheMargin, float receiverBatchDistance)
        {
            CascadeDistances = Array.AsReadOnly(cascades);
            CascadeUpdateInterval = Array.AsReadOnly(intervals);
            ReceiverMinPixels = receiverMinPixels;
            AoDistance = aoDistance;
            StaticCacheMargin = Array.AsReadOnly(staticMargins);
            FarCacheMargin = farCacheMargin;
            ReceiverBatchDistance = receiverBatchDistance;
        }

        private bool ApplyPreset(string preset, ICollection<string> warnings)
        {
            if (string.IsNullOrEmpty(preset)) return false;

            switch (preset.ToLowerInvariant())
            {
                case "off":
                    // 影だけを出します。まぶしさも絵作りもしません。
                    SunGlare = false;
                    SetLook(1f, 1f, 1f, 0f, 0f, 0f);
                    SetToneLook(0f, 0.9f, 1f, 0f, 0f, 0f, 1f);
                    return true;

                case "natural":
                    // 初期値です。BVE の色には手を触れず、影と、太陽を向いたときのまぶしさだけを足します。
                    SetShadowLook(0.70f, 0.65f, 0.25f, 0.08f, 1f);
                    SetLook(1.00f, 1.00f, 1.00f, 0.00f, 0.00f, 0.00f);
                    SetGlareLook(0.05f, 34f, 1.0f, 1.0f, 6f, 0.50f, 3.2f, 24f, 1f, 0.35f, 28f, 0.08f);
                    SetToneLook(0.30f, 0.86f, 1.0f, 0.00f, 0.00f, 0.00f, 1.00f);
                    return true;

                case "real":
                    // 逆光を肉眼に寄せた味付けです。色は変えず、日陰の締まりだけを強めます。
                    // 光芒とゴーストは出しません。
                    SetShadowLook(0.78f, 0.50f, 0.32f, 0.10f, 1.4f);
                    SetLook(1.00f, 1.00f, 1.00f, 0.00f, 0.00f, 0.00f);
                    SetGlareLook(0.20f, 42f, 0.85f, 1.0f, 0f, 0f, 6f, 24f, 1f, 0f, 30f, 0.04f);
                    SetToneLook(0.26f, 0.84f, 1.1f, 0.00f, 0.45f, 0.00f, 0.90f);
                    return true;

                case "game":
                    // 電車でGO! のような味付けです。光芒と小さなゴーストが出て、少しだけ締まります。
                    SetShadowLook(0.80f, 0.50f, 0.32f, 0.12f, 1.3f);
                    SetLook(1.06f, 1.01f, 1.04f, 0.00f, 0.00f, 0.08f);
                    SetGlareLook(0.22f, 38f, 1.0f, 1.1f, 6f, 0.55f, 7f, 24f, 1f, 0.30f, 32f, 0.10f);
                    SetToneLook(0.40f, 0.78f, 1.1f, 0.06f, 0.45f, 0.25f, 0.84f);
                    return true;

                case "cinema":
                    // 映画のような味付けです。横一文字の光芒が伸び、影は濃くやわらかくなります。
                    SetShadowLook(0.88f, 0.55f, 0.26f, 0.20f, 1.6f);
                    SetLook(1.16f, 0.97f, 0.92f, 0.10f, -0.20f, 0.26f);
                    SetGlareLook(0.18f, 34f, 1.1f, 1.0f, 2f, 0.70f, 14f, 40f, 3.5f, 0.40f, 36f, 0.06f);
                    SetToneLook(0.50f, 0.74f, 1.9f, 0.10f, 0.50f, 0.35f, 0.76f);
                    return true;

                case "photo":
                    // 写真のような味付けです。絞りの筋が細かく、六角のゴーストが目立ちます。
                    SetShadowLook(0.80f, 0.50f, 0.32f, 0.12f, 1.1f);
                    SetLook(1.10f, 1.00f, 1.06f, 0.00f, 0.04f, 0.16f);
                    SetGlareLook(0.15f, 30f, 1.0f, 0.9f, 16f, 0.40f, 6f, 60f, 1f, 0.50f, 40f, 0.08f);
                    SetToneLook(0.32f, 0.82f, 0.9f, 0.08f, 0.40f, 0.20f, 0.80f);
                    return true;

                case "overcast":
                    // 曇りの日の味付けです。太陽はぼんやりとして、影はやわらかく薄くなります。
                    SetShadowLook(0.55f, 0.35f, 0.45f, 0.06f, 2.0f);
                    SetLook(0.94f, 1.03f, 0.92f, 0.06f, -0.10f, 0.03f);
                    SetGlareLook(0.22f, 55f, 0.5f, 2.4f, 0f, 0f, 6f, 24f, 1f, 0f, 30f, 0.02f);
                    SetToneLook(0.16f, 0.88f, 1.5f, 0.00f, 0.10f, 0.00f, 0.92f);
                    return true;

                case "sunset":
                    // 夕方の味付けです。暖かい色の光が広がり、影は長く濃くなります。
                    SetShadowLook(0.85f, 0.55f, 0.30f, 0.12f, 1.4f);
                    SetLook(1.08f, 0.98f, 1.04f, 0.04f, 0.45f, 0.18f);
                    SetGlareLook(0.35f, 55f, 1.3f, 1.8f, 6f, 0.65f, 10f, 20f, 1f, 0.45f, 45f, 0.12f);
                    SetToneLook(0.45f, 0.74f, 1.7f, 0.08f, 0.45f, 0.60f, 0.78f);
                    WhiteoutColor = new System.Numerics.Vector3(1f, 0.84f, 0.66f);
                    return true;

                case "clear-spring":
                    // 春分・秋分の晴天です。太陽は赤道の真上を通ります。
                    SetShadowLook(0.72f, 0.65f, 0.25f, 0.08f, 1.3f);
                    SetLook(1.00f, 1.00f, 1.00f, 0.00f, 0.00f, 0.00f);
                    SetGlareLook(0.05f, 34f, 1.0f, 1.0f, 6f, 0.50f, 3.2f, 24f, 1f, 0.35f, 28f, 0.08f);
                    SetToneLook(0.30f, 0.86f, 1.0f, 0.00f, 0.00f, 0.00f, 1.00f);
                    SetSunSeason("spring");
                    return true;

                case "clear-summer":
                    // 夏の晴天です。太陽が高いので影は短く、輪郭もはっきりします。
                    SetShadowLook(0.80f, 0.68f, 0.22f, 0.08f, 1.1f);
                    SetLook(1.00f, 1.00f, 1.00f, 0.00f, 0.00f, 0.00f);
                    SetGlareLook(0.07f, 34f, 1.0f, 1.0f, 6f, 0.55f, 3.2f, 24f, 1f, 0.35f, 28f, 0.10f);
                    SetToneLook(0.34f, 0.84f, 1.0f, 0.00f, 0.00f, 0.00f, 1.00f);
                    SetSunSeason("summer");
                    return true;

                case "clear-autumn":
                    // 秋の晴天です。春と同じ通り道ですが、影をわずかにやわらかくしています。
                    SetShadowLook(0.72f, 0.65f, 0.25f, 0.08f, 1.4f);
                    SetLook(1.00f, 1.00f, 1.00f, 0.00f, 0.00f, 0.00f);
                    SetGlareLook(0.05f, 34f, 1.0f, 1.0f, 6f, 0.50f, 3.2f, 24f, 1f, 0.35f, 28f, 0.08f);
                    SetToneLook(0.30f, 0.86f, 1.0f, 0.00f, 0.00f, 0.00f, 1.00f);
                    SetSunSeason("autumn");
                    return true;

                case "clear-winter":
                    // 冬の晴天です。太陽が低いので影は一日じゅう長く、逆光になる時間も長くなります。
                    SetShadowLook(0.66f, 0.60f, 0.28f, 0.08f, 1.5f);
                    SetLook(1.00f, 1.00f, 1.00f, 0.00f, 0.00f, 0.00f);
                    SetGlareLook(0.06f, 36f, 1.0f, 1.0f, 6f, 0.50f, 3.2f, 24f, 1f, 0.35f, 30f, 0.08f);
                    SetToneLook(0.28f, 0.86f, 1.0f, 0.00f, 0.00f, 0.00f, 1.00f);
                    SetSunSeason("winter");
                    return true;

                case "night":
                    // 夜や地下の味付けです。白みはほとんど出ず、信号や灯りが強くにじみます。
                    SetShadowLook(0.70f, 0.45f, 0.35f, 0.14f, 1.6f);
                    SetLook(1.06f, 1.00f, 0.98f, 0.04f, -0.06f, 0.18f);
                    SetGlareLook(0.05f, 25f, 0.5f, 1.0f, 4f, 0.35f, 8f, 30f, 1f, 0.15f, 24f, 0.10f);
                    SetToneLook(0.55f, 0.66f, 1.4f, 0.12f, 0.10f, 0.00f, 0.86f);
                    return true;

                case "strong":
                    // 誇張した味付けです。
                    SetShadowLook(0.92f, 0.62f, 0.22f, 0.20f, 1.3f);
                    SetLook(1.22f, 1.00f, 1.10f, 0.00f, 0.08f, 0.24f);
                    SetGlareLook(0.45f, 55f, 1.4f, 1.6f, 8f, 0.80f, 10f, 18f, 1f, 0.65f, 45f, 0.18f);
                    SetToneLook(0.70f, 0.70f, 1.6f, 0.18f, 0.70f, 0.45f, 0.72f);
                    return true;

                default:
                    warnings?.Add($"Preset の「{preset}」は分かりません。off、natural、real、game、cinema、photo、overcast、sunset、night、strong、clear-spring、clear-summer、clear-autumn、clear-winter のいずれかです。");
                    return false;
            }
        }

        /// <summary>
        /// 効果全体の濃さをまとめて増減します。味付けの方向はそのままに、効き具合だけを動かします。
        /// 0 で素の BVE、5 でプリセットそのまま、10 で倍です。
        /// </summary>
        /// <returns>値を使ったかどうかです。書いていないか、数値でなければ偽です。</returns>
        private bool ApplyIntensity(string value, ICollection<string> warnings)
        {
            if (string.IsNullOrEmpty(value)) return false;

            // ほかの項目より先に、try の外で読むので、数値でない値 (Intensity = abc) で例外を投げると拡張機能ごと読み込めなくなります。
            if (!TryParseFloat(value, out float level))
            {
                warnings?.Add($"Intensity の「{value}」は数値ではありません。0〜10 で指定してください。");
                return false;
            }

            Intensity = Clamp(level, 0, 10);
            float k = Intensity / 5f;
            if (Math.Abs(k - 1) < 1e-4f) return true;

            // 影の濃さ
            Darkness = Clamp(Darkness * k, 0, 1);
            AmbientDarkness = Clamp(AmbientDarkness * k, 0, 1);
            ShadowTint = Clamp(ShadowTint * k, 0, 1);

            // 逆光
            Bloom = Clamp(Bloom * k, 0, 3);
            Whiteout = Clamp(Whiteout * k, 0, 1);
            ShadowCrush = Clamp(ShadowCrush * k, 0, 2);
            GlareCrush = Clamp(GlareCrush * k, 0, 2);
            GlareContrast = Clamp(GlareContrast * k, 0, 2);
            SunWarmth = Clamp(SunWarmth * k, 0, 1);
            LensFlare = Clamp(LensFlare * k, 0, 1);
            StarIntensity = Clamp(StarIntensity * k, 0, 2);
            SunDisc = Clamp(SunDisc * k, 0, 3);

            // 画面全体の絵作り
            Contrast = Clamp(1 + (Contrast - 1) * k, 0.2f, 3);
            Brightness = Clamp(1 + (Brightness - 1) * k, 0.2f, 3);
            Saturation = Clamp(1 + (Saturation - 1) * k, 0, 3);
            Lift = Clamp(Lift * k, 0, 1);
            Vignette = Clamp(Vignette * k, 0, 1);
            return true;
        }

        /// <summary>にじみと暗部の締まりをまとめて決めます。</summary>
        private void SetToneLook(float bloom, float bloomThreshold, float bloomSize, float shadowCrush, float glareCrush,
            float sunWarmth, float highlightKnee)
        {
            Bloom = bloom;
            BloomThreshold = bloomThreshold;
            BloomSize = bloomSize;
            ShadowCrush = shadowCrush;
            GlareCrush = glareCrush;
            SunWarmth = sunWarmth;
            HighlightKnee = highlightKnee;
        }

        /// <summary>画面全体の絵作りをまとめて決めます。</summary>
        private void SetLook(float contrast, float brightness, float saturation, float lift, float warmCool, float vignette)
        {
            Contrast = contrast;
            Brightness = brightness;
            Saturation = saturation;
            Lift = lift;
            WarmCool = warmCool;
            Vignette = vignette;
        }

        private void SetShadowLook(float darkness, float ambientDarkness, float minBrightness, float tint, float softness)
        {
            Darkness = darkness;
            AmbientDarkness = ambientDarkness;
            MinBrightness = minBrightness;
            ShadowTint = tint;
            Softness = softness;
        }

        private void SetGlareLook(float whiteout, float whiteoutAngle, float sunDisc, float sunDiscSize,
            float starRays, float starIntensity, float starLength, float starSharpness, float starAspect,
            float lensFlare, float lensFlareAngle, float twinkle)
        {
            Whiteout = whiteout;
            WhiteoutAngle = whiteoutAngle;
            SunDisc = sunDisc;
            SunDiscSize = sunDiscSize;
            StarRays = starRays;
            StarIntensity = starIntensity;
            StarLength = starLength;
            StarSharpness = starSharpness;
            StarAspect = starAspect;
            LensFlare = lensFlare;
            LensFlareAngle = lensFlareAngle;
            Twinkle = twinkle;
        }

        private bool Apply(string key, string value)
        {
            switch (key.ToLowerInvariant())
            {
                case "enabled": Enabled = ParseBool(value); return true;
                case "togglekey": SetToggleKey(value); return true;
                case "weatherkey": SetWeatherKey(value); return true;
                case "weather": return true;       // 個別の指定のあとに当てるので、ここでは受け流します。
                case "resolution": Resolution = Clamp(ParseInt(value), 512, 4096); return true;
                case "cascades": CascadeDistances = ParseCascades(value); return true;
                case "cascadeupdateinterval": CascadeUpdateInterval = ParseIntervals(value); return true;
                case "receiverminpixels": ReceiverMinPixels = Clamp(ParseFloat(value), 0, 16); return true;
                case "staticshadowcache": StaticShadowCache = ParseBool(value); return true;
                case "staticcachemargin": StaticCacheMargin = ParseMargins(value); return true;
                case "farshadow": SetFarShadow(value); return true;
                case "farshadowmax": FarShadowMax = Clamp(ParseFloat(value), 300, 3000); return true;
                case "farresolution": FarResolution = Clamp(ParseInt(value), 512, 4096); return true;
                case "farcachemargin": FarCacheMargin = Clamp(ParseFloat(value), 1.05f, 2); return true;
                case "receiverbatchdistance": ReceiverBatchDistance = IsOff(value) ? float.PositiveInfinity : Clamp(ParseFloat(value), 0, 3000); return true;
                case "strength": Strength = Clamp(ParseFloat(value), 0, 1); return true;
                case "darkness": Darkness = Clamp(ParseFloat(value), 0, 1); return true;
                case "ambientdarkness": AmbientDarkness = Clamp(ParseFloat(value), 0, 1); return true;
                case "shadowtint": ShadowTint = Clamp(ParseFloat(value), 0, 1); return true;
                case "lightoverride": LightOverride = ParseBool(value); return true;
                case "lightpitch": LightPitch = Clamp(ParseFloat(value), -89, 89); return true;
                case "lightyaw": LightYaw = ParseFloat(value); return true;
                case "sunseason": SetSunSeason(value); return true;
                case "daycycle": DayCycle = ParseBool(value); return true;
                case "cabdaycycle": CabDayCycle = ParseBool(value); return true;
                case "cabshadow": SetCabShadow(value); return true;
                case "cabshadowdim": CabShadowDim = Clamp(ParseFloat(value), 0, 1); return true;
                case "sunclock": SetSunClock(value); return true;
                case "suntimeoffset": SunTimeOffset = Clamp(ParseFloat(value), -24, 24); return true;
                case "sunlongitude": SunLongitude = Clamp(ParseFloat(value), -180, 180); return true;
                case "timezonemeridian": TimeZoneMeridian = Clamp(ParseFloat(value), -180, 180); return true;
                case "sunnorth": SunNorth = ParseFloat(value); return true;
                case "sunnorthmode": SetSunNorthMode(value); return true;
                case "sunnorthtrim": SunNorthTrim = Clamp(ParseFloat(value), -180, 180); return true;
                case "sunlatitude": SunLatitude = Clamp(ParseFloat(value), -90, 90); return true;
                case "minbrightness": MinBrightness = Clamp(ParseFloat(value), 0, 1); return true;
                case "softness": Softness = Clamp(ParseFloat(value), 0, 4); return true;
                case "depthbiastexels": DepthBiasTexels = Clamp(ParseFloat(value), 0, 8); return true;
                // 以前の DepthBias はメートルでした。意味が変わったので、読んでも使いません。
                case "depthbias": return true;
                case "normaloffset": NormalOffset = Clamp(ParseFloat(value), 0, 8); return true;
                case "signalreceivesshadow": SignalReceivesShadow = ParseBool(value); return true;
                case "signalrange": SignalRange = Clamp(ParseFloat(value), 0, 1000); return true;
                case "owntrainshadow": OwnTrainShadow = ParseBool(value); return true;
                case "owntrainlength": OwnTrainLength = Clamp(ParseFloat(value), 0, 500); return true;
                case "owntrainwidth": OwnTrainWidth = Clamp(ParseFloat(value), 0, 10); return true;
                case "owntrainheight": OwnTrainHeight = Clamp(ParseFloat(value), 0, 10); return true;
                case "owntrainnose": OwnTrainNose = Clamp(ParseFloat(value), -20, 20); return true;
                case "nearextension": NearExtension = Clamp(ParseFloat(value), 0, 100); return true;
                case "casterbackdistance": CasterBackDistance = Clamp(ParseFloat(value), 0, 2000); return true;
                case "castermaxheight": CasterMaxHeight = Clamp(ParseFloat(value), 0, 1000); return true;
                case "faderange": FadeRange = Clamp(ParseFloat(value), 0, 1); return true;
                case "receiverdepthbias": ReceiverDepthBias = Clamp(ParseFloat(value), -0.01f, 0.01f); return true;
                case "receiverslopebias": ReceiverSlopeBias = Clamp(ParseFloat(value), -16, 16); return true;
                case "receiveralpha": ReceiverAlpha = Clamp(ParseFloat(value), 0, 0.95f); return true;
                case "minsunshare": MinSunShare = Clamp(ParseFloat(value), 0, 1); return true;
                case "minsunelevation": MinSunElevation = Clamp(ParseFloat(value), -10, 30); return true;
                case "cascadeblend": CascadeBlend = Clamp(ParseFloat(value), 0, 0.5f); return true;
                case "cabilluminancedark": CabIlluminanceDark = Clamp(ParseFloat(value), 0, 1); return true;
                case "usecabilluminance": UseCabIlluminance = ParseBool(value); return true;
                case "coveredfollow": CoveredFollow = Clamp(ParseFloat(value), 0.001f, 1); return true;
                case "coveredshadow": CoveredShadow = Clamp(ParseFloat(value), 0, 1); return true;
                case "skycover": SkyCover = ParseBool(value); return true;
                case "alphathreshold": AlphaThreshold = Clamp(ParseFloat(value), 0, 1); return true;
                case "cutoutshadow": CutoutShadow = ParseCutout(value); return true;
                case "cutoutedge": CutoutEdge = ParseCutoutEdge(value); return true;
                case "transparentorder": TransparentOrder = ParseTransparentOrder(value); return true;
                case "shadownormals": ShadowNormals = ParseShadowNormals(value); return true;
                case "relight": Relight = ParseBool(value); return true;
                case "cutoutrender": CutoutRender = ParseCutoutRender(value); return true;
                case "cutoutrenderalpha": CutoutRenderAlpha = Clamp(ParseFloat(value), 0.02f, 0.98f); return true;
                case "cutoutbleed": CutoutBleed = ParseBool(value); return true;
                case "glowkeepslight": GlowKeepsLight = Clamp(ParseFloat(value), 0, 1); return true;
                case "glassshadow": GlassShadow = Clamp(ParseFloat(value), 0, 1); return true;
                case "ambientocclusion": AmbientOcclusion = Clamp(ParseFloat(value), 0, 3); return true;
                case "aoradius": AoRadius = Clamp(ParseFloat(value), 0.05f, 5); return true;
                case "aodistance": AoDistance = Clamp(ParseFloat(value), 5, 500); return true;
                case "aoguardband": AoGuardBand = Clamp(ParseFloat(value), 0, 0.5f); return true;
                case "aosunlit": AoSunlit = Clamp(ParseFloat(value), 0, 1); return true;
                case "glowthreshold": GlowThreshold = Clamp(ParseFloat(value), 0, 0.99f); return true;
                case "castfromtranslucent": CastFromTranslucent = ParseBool(value); return true;
                case "contrast": Contrast = Clamp(ParseFloat(value), 0.2f, 3); return true;
                case "temperature": Temperature = Clamp(ParseFloat(value), 2000, 20000); return true;
                case "routetemperature": RouteTemperature = Clamp(ParseFloat(value), 2000, 20000); return true;
                case "tint": Tint = Clamp(ParseFloat(value), -1, 1); return true;
                case "routetint": RouteTint = Clamp(ParseFloat(value), -1, 1); return true;
                case "whitepreserve": WhitePreserve = Clamp(ParseFloat(value), 0, 1); return true;
                case "locallights": LocalLights = ParseBool(value); return true;
                case "nightthreshold": NightThreshold = Clamp(ParseFloat(value), 0, 2); return true;
                case "tunnellights": TunnelLights = Clamp(ParseFloat(value), 0, 1); return true;
                case "tunnellighting": SetTunnelLighting(value); return true;
                case "fakeshadows": SetFakeShadows(value); return true;
                case "shadowbackdistance": ShadowBackDistance = Clamp(ParseFloat(value), 0, 1000); return true;
                case "routelightfollowstrack": RouteLightFollowsTrack = ParseBool(value); return true;
                case "flatlightsun": SetFlatLightSun(value); return true;
                case "clearsky": ClearSky = Clamp(ParseFloat(value), 0, 1); return true;
                case "flatlightsunshare": FlatLightSunShare = Clamp(ParseFloat(value), 0, 0.9f); return true;
                case "tunnelambient": SetTunnelAmbient(value); return true;
                case "tunnelstations": TunnelStations = ParseBool(value); return true;
                case "stationshadow": StationShadow = Clamp(ParseFloat(value), 0, 1); return true;
                case "stationlength": StationLength = Clamp(ParseFloat(value), 0, 600); return true;
                case "stationfade": StationFade = Clamp(ParseFloat(value), 1, 500); return true;
                case "locallightintensity": LocalLightIntensity = Clamp(ParseFloat(value), 0, 4); return true;
                case "locallightrange": LocalLightRange = Clamp(ParseFloat(value), 2, 40); return true;
                case "locallightcount": LocalLightCount = Clamp(ParseInt(value), 0, 16); return true;
                case "locallightdistance": LocalLightDistance = Clamp(ParseFloat(value), 10, 200); return true;
                case "headlight": SetHeadlight(value); return true;
                case "headlightintensity": HeadlightIntensity = Clamp(ParseFloat(value), 0, 4); return true;
                case "headlightrange": HeadlightRange = Clamp(ParseFloat(value), 20, 400); return true;
                case "headlightangle": HeadlightAngle = Clamp(ParseFloat(value), 5, 60); return true;
                case "headlightheight": HeadlightHeight = Clamp(ParseFloat(value), 0, 5); return true;
                case "headlightspacing": HeadlightSpacing = Clamp(ParseFloat(value), 0, 3); return true;
                case "headlightshadow": HeadlightShadow = ParseBool(value); return true;
                case "headlightbeam": SetHeadlightBeam(value); return true;
                case "headlightcolor": SetHeadlightColor(value); return true;
                case "headlightkey": SetHeadlightKey(value); return true;
                case "brightness": Brightness = Clamp(ParseFloat(value), 0.2f, 3); return true;
                case "saturation": Saturation = Clamp(ParseFloat(value), 0, 3); return true;
                case "lift": Lift = Clamp(ParseFloat(value), 0, 1); return true;
                case "warmcool": WarmCool = Clamp(ParseFloat(value), -1, 1); return true;
                case "vignette": Vignette = Clamp(ParseFloat(value), 0, 1); return true;
                case "sunwarmth": SunWarmth = Clamp(ParseFloat(value), 0, 1); return true;
                case "whiteoutspread": WhiteoutSpread = Clamp(ParseFloat(value), 0.05f, 4); return true;
                case "highlightknee": HighlightKnee = Clamp(ParseFloat(value), 0.1f, 1); return true;
                case "bloom": Bloom = Clamp(ParseFloat(value), 0, 3); return true;
                case "bloomthreshold": BloomThreshold = Clamp(ParseFloat(value), 0, 0.98f); return true;
                case "bloomsize": BloomSize = Clamp(ParseFloat(value), 0.1f, 6); return true;
                case "shadowcrush": ShadowCrush = Clamp(ParseFloat(value), 0, 2); return true;
                case "glarecrush": GlareCrush = Clamp(ParseFloat(value), 0, 2); return true;
                case "glarecontrast": GlareContrast = Clamp(ParseFloat(value), 0, 2); return true;
                case "sunhalo": SunHalo = Clamp(ParseFloat(value), 0, 3); return true;
                case "sunhalosize": SunHaloSize = Clamp(ParseFloat(value), 1, 20); return true;
                case "sunglare": SunGlare = ParseBool(value); return true;
                case "sundisc": SunDisc = Clamp(ParseFloat(value), 0, 4); return true;
                case "sundiscsize": SunDiscSize = Clamp(ParseFloat(value), 0.1f, 20); return true;
                case "whiteout": Whiteout = Clamp(ParseFloat(value), 0, 1); return true;
                case "whiteoutangle": WhiteoutAngle = Clamp(ParseFloat(value), 0, 180); return true;
                case "whiteoutcolor": WhiteoutColor = ParseColor(value); return true;
                case "lensflare": LensFlare = Clamp(ParseFloat(value), 0, 2); return true;
                case "lensflareangle": LensFlareAngle = Clamp(ParseFloat(value), 0, 180); return true;
                case "twinkle": Twinkle = Clamp(ParseFloat(value), 0, 1); return true;
                case "starrays": StarRays = Clamp(ParseFloat(value), 0, 32); return true;
                case "starintensity": StarIntensity = Clamp(ParseFloat(value), 0, 4); return true;
                case "starlength": StarLength = Clamp(ParseFloat(value), 1, 40); return true;
                case "starsharpness": StarSharpness = Clamp(ParseFloat(value), 1, 200); return true;
                case "staraspect": StarAspect = Clamp(ParseFloat(value), 1, 20); return true;
                case "intensity": return true;    // 先に読み取るので、ここでは受け流します。
                case "preset": return true;        // 先に読み取るので、ここでは受け流します。
                case "quality": return true;       // 先に読み取るので、ここでは受け流します。
                case "glarepreset": return true;
                case "debugview": DebugView = Clamp(ParseInt(value), 0, 3); return true;
                case "showshadowmap": ShowShadowMap = ParseBool(value); return true;
                case "jumpto": JumpTo = Clamp(ParseFloat(value), 0, 1000000); return true;
                case "autorunspeed": AutoRunSpeed = Clamp(ParseFloat(value), 0, 200); return true;
                case "traceframes": TraceFrames = (int)Clamp(ParseFloat(value), 0, 100000); return true;
                case "sequenceframes": SequenceFrames = (int)Clamp(ParseFloat(value), 0, 2000); return true;
                case "sequencefrom": SequenceFrom = Math.Max(0, ParseFloat(value)); return true;
                case "stableanchor": StableAnchor = ParseBool(value); return true;
                case "autocapture": AutoCapture = ParseBool(value); return true;
                case "metricsintervalseconds": MetricsIntervalSeconds = Clamp(ParseInt(value), 0, 3600); return true;
                case "bypass": Bypass = ParseBool(value); return true;
                case "iniversion": IniVersion = Clamp(ParseInt(value), 0, 1000); return true;
                case "routeprofile": SetRouteProfile(value); return true;
                case "routewhitebalance": RouteWhiteBalance = Clamp(ParseFloat(value), 0, 1); return true;
                case "routelight": RouteLight = Clamp(ParseFloat(value), 0, 1); return true;
                case "routeprofilekey": SetRouteProfileKey(value); return true;
                case "routedebug": RouteDebug = ParseBool(value); return true;
                case "speccheck": SetSpecCheck(value); return true;
                case "vehicleprofile": SetVehicleProfile(value); return true;
                case "vehiclepanelhide": SetVehiclePanelHide(value); return true;
                case "headlightcontrol": SetHeadlightControl(value); return true;
                case "vehiclelamps": VehicleLamps = ParseBool(value); return true;
                case "vehicleorigin": SetVehicleOrigin(value); return true;
                case "vehicleprofilekey": SetVehicleProfileKey(value); return true;
                case "vehicledebug": VehicleDebug = ParseBool(value); return true;
                case "vehiclepanelhidemethod": SetVehiclePanelHideMethod(value); return true;
                default: return false;
            }
        }

        /// <summary>FarShadow の値 (auto、off、距離 [m]) を読みます。</summary>
        private void SetFarShadow(string value)
        {
            string text = value.Trim();
            if (text.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                FarShadowEnabled = true;
                FarShadowDistance = 0;
            }
            else if (IsOff(text))
            {
                FarShadowEnabled = false;
                FarShadowDistance = 0;
            }
            else
            {
                FarShadowDistance = Clamp(ParseFloat(text), 100, 3000);
                FarShadowEnabled = true;
            }
        }

        private static bool IsOff(string value)
        {
            string text = value.Trim();
            return text.Equals("off", StringComparison.OrdinalIgnoreCase) || text.Equals("false", StringComparison.OrdinalIgnoreCase)
                || text.Equals("none", StringComparison.OrdinalIgnoreCase);
        }

        private static IReadOnlyList<int> ParseIntervals(string value)
        {
            int[] intervals = value.Split(',').Select(v => Clamp(ParseInt(v), 1, 8)).ToArray();
            if (intervals.Length < 1 || intervals.Length > 4) throw new FormatException("間隔は 1〜4 個で指定してください。");
            return Array.AsReadOnly(intervals);
        }

        private static IReadOnlyList<float> ParseMargins(string value)
        {
            // 1 ちょうどでは、描いた直後から余白が無く、毎フレーム描き直すことになります。
            float[] margins = value.Split(',').Select(v => Clamp(ParseFloat(v), 1.05f, 2)).ToArray();
            if (margins.Length < 1 || margins.Length > 4) throw new FormatException("広さは 1〜4 個で指定してください。");
            return Array.AsReadOnly(margins);
        }

        private static IReadOnlyList<float> ParseCascades(string value)
        {
            float[] distances = value.Split(',').Select(ParseFloat).ToArray();

            if (distances.Length < 1 || distances.Length > 4) throw new FormatException("距離は 1〜4 個で指定してください。");
            if (distances[0] <= 0) throw new FormatException("距離は 0 より大きくしてください。");
            for (int i = 1; i < distances.Length; i++)
            {
                if (distances[i] <= distances[i - 1]) throw new FormatException("距離は手前から順に大きくしてください。");
            }

            return Array.AsReadOnly(distances);
        }

        private static string StripComment(string line)
        {
            int index = line.IndexOfAny(new[] { ';', '#' });
            return index < 0 ? line : line.Substring(0, index);
        }

        private static CutoutShadowMode ParseCutout(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "receive": return CutoutShadowMode.ReceiveOnly;
                case "cast": return CutoutShadowMode.CastOnly;
                case "both": return CutoutShadowMode.Both;
                case "none": return CutoutShadowMode.None;
                default: throw new FormatException("receive、cast、both、none のいずれかで指定してください。");
            }
        }

        private static CutoutRenderMode ParseCutoutRender(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "bve": return CutoutRenderMode.Bve;
                case "clip": return CutoutRenderMode.Clip;
                case "all": return CutoutRenderMode.All;
                default: throw new FormatException("bve、clip、all のいずれかで指定してください。");
            }
        }

        private static ShadowNormalMode ParseShadowNormals(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "auto": return ShadowNormalMode.Auto;
                case "geometry": return ShadowNormalMode.Geometry;
                case "mesh": return ShadowNormalMode.Mesh;
                case "none": return ShadowNormalMode.None;
                default: throw new FormatException("auto、geometry、mesh、none のいずれかで指定してください。");
            }
        }

        private static TransparentOrderMode ParseTransparentOrder(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "bve": return TransparentOrderMode.Bve;
                case "late": return TransparentOrderMode.Late;
                default: throw new FormatException("bve、late のいずれかで指定してください。");
            }
        }

        private static CutoutEdgeMode ParseCutoutEdge(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "match": return CutoutEdgeMode.Match;
                case "hard": return CutoutEdgeMode.Hard;
                case "legacy": return CutoutEdgeMode.Legacy;
                default: throw new FormatException("match、hard、legacy のいずれかで指定してください。");
            }
        }

        /// <summary>「赤, 緑, 青」を 0〜255 または 0〜1 で読み取ります。</summary>
        private static System.Numerics.Vector3 ParseColor(string value)
        {
            string[] parts = value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3) throw new FormatException("「赤, 緑, 青」の 3 つで指定してください。");

            float r = ParseFloat(parts[0]);
            float g = ParseFloat(parts[1]);
            float b = ParseFloat(parts[2]);
            float scale = (r > 1 || g > 1 || b > 1) ? 1 / 255f : 1;

            return new System.Numerics.Vector3(Clamp(r * scale, 0, 1), Clamp(g * scale, 0, 1), Clamp(b * scale, 0, 1));
        }

        private static bool ParseBool(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "true": case "1": case "yes": case "on": return true;
                case "false": case "0": case "no": case "off": return false;
                default: throw new FormatException("true または false で指定してください。");
            }
        }

        private static int ParseInt(string value)
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)) return result;
            throw new FormatException("整数で指定してください。");
        }

        private static float ParseFloat(string value)
        {
            if (TryParseFloat(value, out float result)) return result;
            throw new FormatException("数値で指定してください。");
        }

        /// <summary>数値を読みます。数値でない値、NaN、無限大なら偽を返します (例外は投げません)。</summary>
        private static bool TryParseFloat(string value, out float result)
        {
            if (value != null && float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                && !float.IsNaN(result) && !float.IsInfinity(result)) return true;
            result = float.NaN;
            return false;
        }

        private static int Clamp(int x, int min, int max) => x < min ? min : x > max ? max : x;

        private static float Clamp(float x, float min, float max) => x < min ? min : x > max ? max : x;
    }
}
