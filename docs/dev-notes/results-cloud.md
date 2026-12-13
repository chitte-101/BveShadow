# クラウドでの作業の記録 (N1〜N5)

Windows の PC が使えないあいだに、GPU も BVE も要らない手順だけを Linux のコンテナーで進めた記録です。
手順ごとに 1 節ずつ足します。計画は `plan.md` の 5 章、設計は `sun-direction.md` です。

## 確かめ方と、ここでは確かめられないこと

- 試験は `dotnet test tests/BveShadow.Tests -c Release` (.NET SDK 8.0.134、Ubuntu 24.04) で回しました。
- 作業を始める前 (5b273eb) は 977 件のうち 926 件が通り、51 件が落ちます。落ちる 51 件はどれも Windows のパスの区切り (`\`) や
  ドライブ名を前提にした試験で、Linux では始めから通りません。内訳は次のとおりです。今回の変更とは関係が無く、どの手順でもこの 51 件は増減していません。
  - XMaterialTableTests 9、HidePanelResolverTests 7、PanelFileTests 6、AtsModuleChainTests 5、VehicleFileInfoTests 5、VehicleReportTests 5、
    StructureRuleTableTests 3、VehicleCatalogTests 3、ZoneResolverTests 3、VehicleSamplesTests 2、
    HeadlightStateTests 1、PanelElementMatcherTests 1、PathPatternTests 1、ProfileCatalogTests 1
- プラグイン本体 (`src/BveShadow/BveShadow.csproj`、net48・SlimDX・BveEX)、測定道具 (`tools/ShadowBench`)、RenderCheck、RouteProfileCheck、
  シェーダーの確認は、ここではビルドも実行もできません。本体のビルド (警告 0) は PC で確かめてください。
  Core の外で書き換えた行は、各節に書きます。

## N1. 太陽の計算

親: 5b273eb

**したこと**
- `SunPath.Compute` を atan2 の形にしました。時角は −180〜180 度に直します (`SunPath.Wrap180`)。真上の太陽と極でも NaN になりません。
- `SunPath.SolarHours(時計, 経度, 基準の経度)` を足しました。経度の差を −180〜180 度に直します。TimeZoneMeridian の意味は変えていません。
- `Core/Sun/SunSeasonMath.cs` を足しました。`Declination(北半球での赤緯, 緯度)` と `Declination(季節の名前, 緯度)` です。緯度 0 度は北半球として扱います。
- `SunLatitude` の範囲を −90〜90 にしました。
- 呼び出す側を新しい式にしました。
  - `ShadowRenderer.cs` の季節の太陽 (`SunPath.SolarHours` と `SunSeasonMath.Declination` を使う 3 行)。
  - `ShadowExtension.Profile.cs` の `AlphaSunSin` (`MaterialAlpha.SunSin` の 5 引数の版を呼ぶ 1 行)。
  - `MaterialAlpha.SunSin(時計, 季節の赤緯, 緯度, 経度, 基準の経度)` を足しました。季節なしの NaN は春分・秋分の 0 度にします。

**試験**: 1000 件のうち 949 件が通りました (新しい試験 23 件はすべて通り、落ちるのは始めからの 51 件だけです)。
`SunPathTests` と `SunSeasonMathTests` (どちらも `tests/BveShadow.Tests/SunPathTests.cs`) です。
東京では、高さは前の式と 1 ビットも変わらず、方位は時角 −179〜179 度で 1e-6 度以内、太陽の時刻は 1 ビットも変わりません。

**ねらって変えた動き**
- BveShadow.ini の `SunLatitude` が負の数のとき、季節がその場所の季節になります (夏 = 赤緯 −23.44 度)。前は北半球の夏でした。
- `SunLatitude` が ±66 度を超える値も、そのまま使います (前は ±66 度に切っていました)。
- 太陽の時刻が 24 時を超えるとき (東京では時計の 23:41 より後) と 0 時より前のとき、方位が正しくなります。前は東西が裏返っていました。
  夜なので、絵にはほぼ出ません。

**PC で確かめること (ここでは飛ばしました)**
- 本体のビルドが警告 0 で通ること。
- 測定道具の `--time 7.2` と `--time 15.0` (DayCycle あり) の PNG が、親と 1 ビットも変わらないこと。

## N2. 線路の形 (TrackGeometry)

親: c811574

**したこと**
- `Core/Sun/TrackGeometry.cs` を足しました。カーブの節 (距離程、曲率) から、どの距離程でも線路の向き (`HeadingAt`、rad) と
  位置 (`PositionAt`) を求めます。`HeadingDegreesAt` と `CurvatureAt` もあります。
- 節は距離程の順に並べ直し、同じ距離程では後に書かれたほうを使います。BVE の見張りの節 (−8.99e307) と数でない値は `Build` が飛ばします。
- 円弧は sinc の式で誤差なく進めます。問い合わせは二分探索で、メモリを確保しません (試験で 0 バイトを確かめています)。
- 位置は、初めの節より手前を向き 0 のまっすぐな線路とし、距離程 0 を原点に置きます。最後の節より先は、最後の節の曲率のまま続きます
  (BVE の GetDirectionAt と同じ)。

**試験**: 1015 件のうち 964 件が通りました (`TrackGeometryTests` 15 件はすべて通り、落ちるのは始めからの 51 件だけです)。
10 万個の節を作る時間は、試験の中で 50 ms 未満です。

**計画との違い**: ありません。Core と試験のほかは変えていません。

**PC で確かめること**: 本体のビルドが警告 0 で通ること。

## N3. 緯度・経度と UTC との差の読み取り

親: 9178de8

**したこと**
- `Core/Sun/GeoCoordinate.cs`: 緯度と経度を読みます。設計 3 章の文法 (小数、N/S/E/W、北緯・南緯・東経・西経、度分秒の単位、空白区切り、全角) と、
  表のエラー文をそのまま入れました。
  - `TryParse(値, 軸, …)`: 1 つだけ書く欄 (Latitude、Longitude) 用です。
  - `TryParsePair(1 つ目, 2 つ目, …)`: Point の「緯度, 経度」用です。印から逆の順と分かれば入れ替えて警告、印が無く 1 つ目が 90 度を超えれば
    「逆の順のようです」のエラーにします。
  - `TrySplitPair("緯度, 経度")`: Point の 2 つ値の形の文字列を分けます。区切りは「,」「，」「、」が 1 つか、分け方が 1 通りに決まる空白です。
  - 経度の 180 度を超える値は −180〜180 度に直し、情報の文を添えます。
- `Core/Sun/UtcOffset.cs`: TimeZone を読みます (数、"UTC+9"、"+5:30"、"UTC-03:00"、"GMT+8")。範囲は −12〜+14 時間です。
  書いていないときの見当 (`Estimate(緯度, 経度)`) と、知らせ用の形 (`Format`、UTC+5:30) もあります。

**試験**: 1159 件のうち 1108 件が通りました (`GeoCoordinateTests` と `UtcOffsetTests` はすべて通り、落ちるのは始めからの 51 件だけです)。
設計の表のエラー文は、1 字ずつ同じであることを確かめています。

**設計との違い**
- 時差の見当の表を 2 か所、設計より細かくしました。設計の表のままだと、大きな都市で外れるためです。
  - インドの四角を中国の四角より先に見ます (チベットに当たる「北緯 28 度より北で東経 80 度より東」は中国へ回します)。
    設計の順 (中国が先) だと、デリーとコルカタが +8 になります。
  - 「イギリス・アイルランド・ポルトガル」を 1 つの四角 (北緯 36〜61、西経 11〜東経 2) にせず、イギリス・アイルランド (北緯 49.9〜61、西経 11〜東経 1.8) と
    ポルトガル (北緯 36〜42.2、西経 10〜6.2) の 2 つに分けました。設計の四角だと、マドリードとボルドーが 0 になります。
  - 設計が挙げた 8 つの都市 (東京、石垣、上海、ムンバイ、パリ、ロンドン、ジャカルタ、シドニー) の値は設計どおりです。
- 設計に文が無かったので、足した文です。
  - 15 分刻みでない TimeZone: 情報「TimeZone の『5.4』は 15 分刻みではありません。そのまま使います。」
  - 1 つだけ書く欄で軸が違う印: 「『139.7E』は経度のようです。緯度は N / S か 北緯・南緯 で書きます。」(経度の欄はその逆)
  - Point の 2 つ目に北緯・南緯の印: 「2 つ目は経度です。『35.6N』は緯度のようです。」
  - 北緯・南緯の印と東経・西経の印を 1 つの値に書いた: 「『N35.6E』は北緯・南緯と東経・西経の両方を書いています。」
  - 経度を読めないときの例: 「…書き方の例: 139.7671 / 139.7671E / "東経139度46分2秒" / "139 46 1.6"。」
- 符号と印の両方のエラーは、`-` のときだけです。`+35N` は読みます。
- 「35.68 度」「35° 40′」のように、数と記号の単位 (° 度 ′ 分 ″ 秒) の間に空白を入れた形も読みます。英字の単位 (d m s) は空白を挟めません。

**PC で確かめること**: 本体のビルドが警告 0 で通ること。

## N4. 路線の指定の Sun{}

親: edb077d

**したこと**
- `ProfileModel.cs`: `RouteProfileFile.Suns`、`SunSpec`、`SunPointSpec`、`SunBearingSpec`、`SunFit` を足しました。
  `SunSpec` は、書いたファイルと層、Map ブロックの条件、行、Point と Bearing の並び、Latitude・Longitude・TimeZone (UtcOffset)・North・Fit を持ちます。
- `ProfileCompiler.cs`: `Context.Sun` と `CompileSun` を足しました。
  - Sun はファイルの頭と Map ブロックの中に書けます。1 つの場所に 1 つまでで、名前は書けません。
  - Point (3 つ値の形と、"緯度, 経度" を 1 つの文字列で書く形)、Bearing (方位だけの形と、場所を添える形)、Latitude、Longitude、TimeZone、North、Fit を読みます。
  - 場所は、距離程の数 (単位なしか m、km は 1000 倍して情報で知らせる) か "駅名" です。駅名は N5 の SunResolver がマップごとに距離程に直します。
  - RailSim の Sun の中の語 (LensFlare、Color、Size、Texture、Direction) と、`Sun = …;` の形、`EnvInfo` に、設計の文を出します。
- `ProfileParser.cs`: 致命的なエラーの文に手がかりを添えます (どれも致命的なままです)。
  - 囲まずに書いた `°` `′` `″`、数のすぐ後ろの `度` `分` `秒`、`北緯` `南緯` `東経` `西経`。
  - 度分秒の文字列のすぐ後ろで「;」が無いとき (秒を " で書いた場合)。
  - 値の頭の `+`。
- `IniKeyCatalog.cs`: 区分 `RouteFactLater` を `RouteFactSun` に替え、SunLatitude・SunLongitude・SunNorth・TimeZoneMeridian に Sun{} での書き方を添えました。

**試験**: 1173 件のうち 1122 件が通りました (落ちるのは始めからの 51 件だけです)。
ProfileCompilerTests に 10 件、ProfileParserTests に 4 件を足し、`RailSimWordsAreAcceptedWithWarning` と RouteSettingsTests の区分の期待値を直しました。
配布の見本 (`samples/BveShadow.Routes/KTKH_浅草線.txt`) を警告なしで読む今までの試験も通っています。

**Linux でできた確かめ**
- `dotnet build tools/RouteProfileCheck -c Release` が、警告 0 で通りました。この道具は net48・C# 7.3 で Core のソースをそのまま取り込むので、
  N1〜N4 の Core のコードが net48 と C# 7.3 で通ることを、ここで確かめられています。
- 実行はできません。道具がパスの区切りを `\` として扱うので、Linux ではマップのファイルを開けません (mono で試しました)。

**設計との違い**
- 置き場所の誤りの文は、今ある PlacesFor の形のままにしました。設計の例は「(ファイルの頭 か Map ブロック に書きます)」ですが、
  実際に出るのは「『Sun』は Zone の中には書けません (ファイルの頭、Map ブロック に書きます)。このブロックを飛ばします。」です。
  車両の指定の「(ファイルの頭、Vehicle ブロック に書きます)」と同じ形です。
- 使えない文字の手がかりは、今ある文の後半を差し替える形にしました:
  「使えない文字『°』です。度分秒や北緯・東経は "…" で囲んで書きます (例: "北緯35度40分52秒")。」
  `北` `南` `東` `西` は「緯」「経」が続くときだけ、`度` `分` `秒` は数のすぐ後ろのときだけ、この手がかりにします。
  囲まずに書いた駅名 (北千住、分倍河原) に、今までどおり「名前は "…" で囲みます。」を出すためです。
- `+` の手がかりは、値の頭の符号 (`=` か `,` のすぐ後ろで、数が続く) のときだけ添えます。式の `+` (87432+382) は今までの文のままです。
- 秒を " で書いた手がかりは、" の数が偶数のとき (緯度と経度の両方に書いたとき) だけ出ます。" が奇数だと、構文の前の字句の段で
  「リテラル文字列の終端がありません。」になります。設計が字句の段を変えないとしているので、そのままにしました。
- 設計に文が無かったので、足した文です。
  - 何も書いていない Sun: 「Sun に何も書いていません (Point、Bearing、Latitude などを書きます)。この Sun を飛ばします。」
    中の文がどれも誤りで使える欄が残らない Sun は、文ごとに知らせてあるので、重ねては知らせずに使いません。
  - km の距離程: 情報「12.5km を距離程 12500 m として読みました。」
  - m と km 以外の単位: 「距離程は m か km で書きます (『12.5mi』)。この点を飛ばします。」
  - Bearing の誤り: 「Bearing には方位 (真北から時計回りの度) を書きます (例: Bearing = 119.8; か Bearing = "品川", 119.8;)。この文を飛ばします。」
  - Fit の誤り: 「『Fit』は Local か Global で書きます。この文を飛ばします。」
  - 座標と TimeZone の誤りは、N3 の文の後ろに「この点を飛ばします。」(Point) か「この文を飛ばします。」を付けます。
- 「Point の値に範囲や組は書けません。」と同じ文を、Bearing・Latitude・Longitude・TimeZone にも使います (頭の語が替わります)。
- SunNorth の文は「『SunNorth』は BveShadow.ini のキーです。路線の指定では Sun{ Point = …; } (2 点以上) か Sun{ North = …; } で書きます。」にしました。

**PC で確かめること (ここでは飛ばしました)**
- 本体のビルドが警告 0 で通ること。
- `RouteProfileCheck` を `samples/BveShadow.Routes` のファイルに掛けて、新しい警告が無いこと。
- `RouteProfileCheck` を G:/Documents/BveTs の路線のフォルダーに掛けて、親 (edb077d) と比べ、Sun と EnvInfo と上の 4 つの ini のキーの文のほかに違いが無いこと。

## N5. SunResolver、SunSite、SunInference、SunYaw、AnchorHeading

親: 91a6c9a

**したこと** (どれも `Core/Sun/` の新しいファイルで、BVE にも SlimDX にも依存しません。まだ本体からは呼んでいません)
- `SunSite.cs`: 1 つのシナリオで使う値です。`NorthAt(距離程)` (真北の BVE の向き)、`LatitudeAt`、`LongitudeAt`、`SolarHoursAt`、`UtcOffsetHours`、
  出どころ `Source` (Profile / Inferred / Ini / Legacy)、`Describe()` (読み込みのときのログの 1 行) を持ちます。
  Sun{} から北が決まらなかったときは、あとから `SetFallbackNorth(出どころ, 向き, 推定の文)` で推定か ini の値を入れます。
- `SunResolver.cs`: `Resolve(当たったファイル, 線路の形, 駅, マップのパス, ini の値, 知らせ)` が SunSite を返します。
  - どの Sun を使うか: いちばん強い層の Sun をまるごと使います。1 つのファイルでは、当たった Map ブロックの Sun がファイルの頭の Sun より先です。
  - 点から北を決める: 全体の当てはめ (Global) と、区間ごとの向きを距離程でつなぐ形 (Local、既定) です。
  - 確かめ: 距離の比、外れた点、左右の反転、区間のずれ、近すぎる点、同じ距離程、極点、マップの線路の外。
  - Point が 1 つと Bearing、Bearing だけ、North だけ。強さの順は Point → Bearing → North です。
  - 場所は点の間を距離程でつなぎます (経度は 180 度の線をまたいでも続きます)。UTC との差は、書いた値、Sun の経度からの見当、ini の順です。
  - 路線の指定が無くても呼べます (ini の値の SunSite)。線路の形が null のときは、出どころを Legacy にして場所だけを決めます。
- `SunInference.cs`: `Infer(記録, 緯度, 経度, UTC との差, 季節の赤緯, ini の北)` が、路線の光から北を求めます。
  使えない 7 つの場合に、設計の文を返します。`IsDefaultTransform` (BVE の既定の光かどうか) と `LightDirection` もあります。
- `SunYaw.cs`: `Compute(出どころ, 北, 補正, 方位, 座標系の向き, ini の北)`。Legacy は今までの式 (ini の北 + 方位) そのままです。
  scene.txt 用の `BearingOf` (線路の向きの方位) と `CompassName` (16 方位の名前) もあります。
- `AnchorHeading.cs`: `FromBaseToAnchor(ブロックの向き, M31, M33)` と、遠くのブロックで確かめる `Check` です。
  2 つが 0.5 度より離れ、行列の回る向きを逆にすると合うときに `Flipped` を立てます。

**試験**: 1232 件のうち 1181 件が通りました (`SunResolverTests` 35 件、`SunInferenceTests` 24 件はすべて通り、落ちるのは始めからの 51 件だけです)。
- 2 点と 3 点以上 (Global・Local) で、北の向きが 0.01 度以内で戻ります。Local は、3 度のずれに 0.02 度以内で沿います。
- 10 km の弦に 100 m の誤差で、0.57 度です。
- シドニー (南半球) と、フィジー (経度 180 度の線をまたぐ線路) で戻ります。
- 警告と情報の文を、1 字ずつ確かめています。
- `SunYaw` の Legacy は今までの式と 1 ビットも違わず、北が座標系の向きと同じなら (ψ = θ_A) ほかの出どころでも同じ値です。
- 毎フレーム呼ぶもの (NorthAt、LatitudeAt、LongitudeAt、SolarHoursAt、SunYaw.Compute、SunPath.Compute) は、メモリを確保しません (0 バイトを確かめています)。

**Linux でできた確かめ**: `dotnet build tools/RouteProfileCheck -c Release` (net48・C# 7.3、Core をそのまま取り込む) が警告 0 で通りました。
途中で、記録の構造体 (SunInferenceSnapshot) の欄にどこからも値を入れていないという警告 (CS0649) が出たので、コンストラクターを足して消しました。
本体も同じ設定 (警告はエラー) なので、N6 より前でもビルドは通るはずです。

**設計との違い**
- Local の「0.01 度以内」は、赤道の近くで確かめました。東京の緯度では、東西に 10 km 離れると真北の向き (子午線の向き) が 0.05 度ほど違うので、
  区間ごとの向きは全体の向きと 0.06 度以内です (区間ごとの向きは、その場所の真北に合っています)。Global は東京でも 0.01 度以内です。
- 外れた点の確かめ (点のずれ) と区間のずれの確かめは、点が 3 つ以上のときだけ行います。2 点では、ずれは距離の比の違いそのものなので、距離の比の警告だけにします。
- 左右の反転と分かったときは、点ごとのずれと区間のずれの警告を重ねません (どの点も大きくずれるため)。
- 距離の比の警告の 2 つの距離は、いちばん遠い 2 点の、地図の上の直線の距離と、線路の座標の上の直線の距離です。
- マップの線路の外の確かめは、「最後のカーブの節」だけでなく「最後の駅」も見ます (最後のカーブのあとに長い直線がある路線で、情報が出すぎないように)。
  手前の側は「距離程 … m はマップの線路の手前です。直線が続くとして使います。」と書きます。
- 設計に文が無かったので、足した文です。
  - 使える点が 0 個: 「使える点が無いので、Point からは北の向きを決めません。」
  - 場所の分からない Bearing: 「Bearing を測った場所が分かりません (Bearing = 場所, 方位; の形で書きます)。この Bearing を飛ばします。」
  - マップに無い駅の Bearing: 情報「駅『大阪』がこのマップにないので、この Bearing は使いません。」
  - Bearing と North の両方: 「Bearing から北の向きを決めたので、North は使いません。」
  - Sun に Latitude が無いとき: 情報「Sun に Latitude が無いので、BveShadow.ini の SunLatitude (35.7) を使います。」(設計の Longitude の文の逆)
- 「使える点が 1 つだけ」の警告は、点を 2 つ以上書いたのに 1 つしか残らず、Bearing も North も無いときに出します。
  1 点だけを書いた Sun (場所だけを決める) には出しません。
- 同じ層の 2 つのファイルに Sun があるときの警告は、使わないほうのファイルの Sun の行に付けます。
- `SunYaw.Compute` は (北 − 座標系の向き) + 補正 + 方位 の順に足します。北が座標系の向きと同じときに、今までの値と 1 ビットも違わないようにするためです。
- `AnchorHeading.Check` で逆と分かったときの向きは、設計どおり「ブロックの向き + atan2(M31, M33)」です。どちらの符号でも合わないときは、
  想定どおりの向きを返して `Verified` を偽にします (N6 でログに書けます)。
- 推定の記録に使う「BVE の既定の光かどうか」は、行列の 9 つの数を受け取る `IsDefaultTransform` で調べます (Core は SlimDX の行列を知らないため)。

**PC で確かめること (ここでは飛ばしました)**
- 本体のビルドが警告 0 で通ること。
- N5 までは絵が変わらないこと (測定道具の PNG が N1 の親と同じ)。本体から新しい型を呼ぶのは N6 からです。

## まとめ (N1〜N5)

| 手順 | コミット | 試験 (通った数 / 全部) |
|---|---|---|
| 始める前 | 5b273eb | 926 / 977 |
| N1 太陽の計算 | c811574 | 949 / 1000 |
| N2 TrackGeometry | 9178de8 | 964 / 1015 |
| N3 GeoCoordinate、UtcOffset | edb077d | 1108 / 1159 |
| N4 Sun{} の構文 | 91a6c9a | 1122 / 1173 |
| N5 SunResolver ほか | c06da1e | 1181 / 1232 |

落ちる 51 件は、どの手順でも始めからの同じ 51 件 (Windows のパスを前提にした試験) です。新しく足した 255 件はすべて通っています。

**Core の外で書き換えた行** (ここではビルドできないので、PC のビルドで確かめてください)
- `src/BveShadow/Rendering/ShadowRenderer.cs`: 季節の太陽の 3 行 (N1)。`SunPath.SolarHours` と `BveShadow.Core.Sun.SunSeasonMath.Declination` を呼びます。
- `src/BveShadow/ShadowExtension.Profile.cs`: `AlphaSunSin` の 1 行 (N1)。`MaterialAlpha.SunSin` の 5 引数の版を呼びます。

**PC で行うこと**
1. `dotnet build src/BveShadow/BveShadow.csproj -c Release` が警告 0 で通ること (N1〜N5 のすべて)。
2. `dotnet test tests/BveShadow.Tests -c Release` が Windows で全部通ること (1232 件)。
3. `tools/RenderCheck`、`tools/RouteProfileCheck`、`tools/ShadowBench` のビルドと `tools/check.ps1`。
4. N1: 測定道具の `--time 7.2` と `--time 15.0` (DayCycle あり) の PNG が、5b273eb と 1 ビットも変わらないこと。
5. N4: `RouteProfileCheck` を `samples/BveShadow.Routes` に掛けて新しい警告が無いこと。G:/Documents/BveTs の路線のフォルダーに掛けて、
   edb077d と比べ、Sun・EnvInfo・4 つの ini のキーの文のほかに違いが無いこと。
6. N6・N7・N8 (本体へのつなぎ込み、太陽の向きの切り替え、見本) は手を付けていません。
