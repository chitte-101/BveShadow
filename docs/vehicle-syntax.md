# BveShadow 車両の灯火の指定 仕様 v1

車両の灯火の指定には、自列車の灯火について次の 3 つを書きます。

- 前照灯・急行灯 (通過標識灯・標識灯)・尾灯が、車両のどこにあり、どう光るか。
- 運転台のパネルに作者が描いた「見せかけの光」(前照灯の光を描いた半透明の絵など) のうち、どれを隠すか。
- 前照灯のハイ・ロー・消灯を、車両の ATS プラグインのどの値で決めるか。

書き方は路線の指定 ([author-syntax.md](author-syntax.md)) と同じ形で、RailSim II のプラグイン定義 (`PluginHeader{…}`、`DefineSwitch`、`SourceCoord = (x, y, z);`) に合わせています。RailSim に無い考えは、BveShadow 独自の語で足しています。

- 状態: 実装しました。BVE の画面で確かめる点と、外れたときの逃げ道は 17 章にまとめました。
- 灯の位置の見本 (16 章と `samples\BveShadow.Vehicles`) は、実車の図面で確かめた値ではありません。パネルの行・番号・Subject・画像・キーは、実際の車両データで確かめた値です。

---

## 0. 要点

- 車両のファイル (車両ファイル・パネル・ATS プラグイン) は 1 つも変えません。BveShadow はこの指定を読んで、メモリの上で描き方を変えるだけです。影を切ったとき (Ctrl+S) は、素の BVE と同じ絵に戻ります。
- BVE は自列車の車体を描きません。そのため、灯そのものは見えません。見えるのは、灯の光が線路・トンネル・ホーム・他の列車に落ちた明るさだけです。
  - 前照灯は、円すいの形の光で線路やトンネルを遠くまで照らします。ハイとローで光り方を変えられます。
  - 急行灯・標識灯・尾灯は、灯の近く (数 m) だけを照らすにじみです。遠くからも見える灯ですが、周りを広く照らすことはありません。
  - 昼の屋外では、局所光は何も描きません (今までと同じ)。プラグインが「点灯」でも、昼の屋外では光は見えません。
- 運転台のパネルに描かれた光の絵は、BveShadow がその灯を描く設定の間だけ隠します。その瞬間に光っているかどうか (夜か、プラグインが点灯か) では決めません。坑口で絵が出たり消えたりしないためです。
- 前照灯のハイ・ロー・消灯は、ATS プラグインのパネルの値 (`ats45` など) で決めます。状態が車両から分かる車両では、利用者は車両のキー (例: C-ATS の 0 キー) を押すだけで、BveShadow の前照灯も切り替わります。そのときは BveShadow の HeadlightKey (Ctrl+H) は効きません。
- 指定もプリセットも当たらない車両では、今までと何も変わりません。前照灯は BveShadow.ini の 2 灯で、ハイ・ローは BveShadow の切り替えです。パネルにも触りません。
- 同梱のプリセット (C-ATS と、番号の意味を確かめた keisei.dll) に当たる車両では、作者が何も書かなくても、ハイ・ローがプラグインに合い、運転台の大きな光の絵が隠れます (`VehiclePanelHide = auto` のとき)。
- 毎フレームの仕事は、パネルの値を数個読み、整数を比べ、隠す部品の集合の参照を 1 つ差し替えることだけです。メモリは確保しません。

できないこと (v1):

- 灯そのもの (灯具が光って見えること) は描きません。RailSim の `Headlight` (レンズフレア) も描きません。
- 長い編成の尾灯は描きません。尾灯を描くのは、編成が 50 m 以下で、後ろの端が画面に入るときだけです (5.3、7 章)。
- `If`・`ApplySwitch` による切り替えは使えません。読み飛ばして警告します (3 章)。
- PanelView・PanelViewEX の別の窓に出した運転台には、光の絵を隠す処理が効きません (10.8)。

---

## 1. ファイル

### 1.1 置き場所と層

| 層 | 置き場所 | 書く人 | `PluginType` | `Target` |
|---|---|---|---|---|
| V0 プリセット | BveShadow.dll の中 (同梱のプリセット) と、`<拡張>\BveShadow.Vehicles\Presets\*.txt` (名前の順) | BveShadow に同梱 (利用者は同じ名前のファイルで書き換えたり、止めたりできます) | `Vehicle` | 必須 (無ければ致命的なエラー) |
| V1 作者 (1 つ上) | 車両ファイルのフォルダーの 1 つ上の `BveShadow.Vehicle.txt`、続いて `BveShadow.Vehicle.*.txt` (名前の順) | 車両の作者 (パックの根に 1 つだけ置くとき) | `Vehicle` | 必須 (無ければ警告して、このファイルを使いません) |
| V1 作者 | 実際に読み込んだ車両ファイルと同じフォルダーの `BveShadow.Vehicle.txt`、続いて `BveShadow.Vehicle.*.txt` | 車両の作者 | `Vehicle` | 省けます (省くと、このフォルダーの車両ファイルすべてに当たります) |
| V2 配布 | `<拡張>\BveShadow.Vehicles\` の下の `*.txt` (`Presets` を除き、下のフォルダーも探します。相対パスの順) | 利用者が入れる (他人の車両に足す指定) | `Vehicle` | 必須 (無ければ致命的なエラー) |
| V4 利用者 | `<拡張>\BveShadow.user.txt` の中の `Vehicle "パターン"{ … }` ブロック | 利用者 | `User` (路線の指定と同じファイル) | ブロックのパターンで絞ります |

- `<拡張>` は BveShadow.dll のあるフォルダーです。
- 下の行ほど強い層です (V0 < V1 (1 つ上) < V1 < V2 < V4)。V1 の中では、「1 つ上」より「同じフォルダー」が強い層です。利用者が最後に決めます。V3 は欠番です (路線の L3 = rules.txt に当たるものがないためです)。
- 「1 つ上」を探すのは、車両ファイルが `Vehicle\` と `Vehicle_M\` のように 2 つのフォルダーに分かれているパックのためです。それより上は探しません。
- 次の場所は探しません: パネルのフォルダー、ATS のフォルダー、シナリオのフォルダー。
- パス・更新日時・大きさが前と同じファイルは、読み直しません。
- BveShadow.ini の `VehicleProfile` で探す範囲を決めます (`on`: すべて、`user`: BveShadow.user.txt の Vehicle ブロックだけ、`off`: 探しません)。

同梱のプリセット (V0):

- 同梱のプリセット (`C-ATS.txt`、`keisei.txt`) は BveShadow.dll に入っています。BveShadow.dll だけを `Extensions` に置いても使えます。中身は配布物の `samples\BveShadow.Vehicles\Presets` にあるファイルと同じです (付録 C)。
- `<拡張>\BveShadow.Vehicles\Presets\` に同じ名前のファイルがあれば、名前 (大文字と小文字は区別しません) で比べて、次のように決めます。

| `Presets` の同じ名前のファイル | 使うもの | ログの知らせ |
|---|---|---|
| 無い (フォルダーが無い) | BveShadow.dll の中のプリセット | — |
| 中身を書き換えたファイル | そのファイル (BveShadow.dll の中のものの代わり) | 「同梱のプリセット keisei.txt の代わりに Presets\keisei.txt を使います。」 |
| 空のファイル (0 バイトか、BOM と空白だけ) | どちらも使いません (そのプリセットを止めます) | 「Presets\keisei.txt が空なので、同梱のプリセット keisei.txt を使いません。」 |
| 今の同梱と同じ中身 | BveShadow.dll の中のプリセット | 「Presets\keisei.txt は同梱のプリセット keisei.txt と同じ中身なので、BveShadow.dll に入っているほうを使います。」 |
| 前の版で同梱した中身 (書き換えていない古い写し) | BveShadow.dll の中の新しいプリセット | 「Presets\keisei.txt は前の版の同梱のプリセットなので、BveShadow.dll に入っている新しい keisei.txt を使います。」 |
| 同梱に無い名前 (`my.txt`) | そのファイル (プリセットに足します) | — |

- 中身を比べるときは、改行の CRLF と LF の違いを無視します。前の版の中身は、本体に表で持っています。
- プリセットを止めるには、ファイルを消すのではなく、同じ名前の空のファイルを置きます (BveShadow.dll の中のものは消せないためです)。
- 書き換えたファイルも、空のファイルも、層は V0 のままです。V1・V2・V4 の指定がプリセットより強いこと、`ConfirmFirst` の既定、`VehiclePanelHide = auto` のときだけ HidePanel を使うことは変わりません。
- BveShadow.dll の中のプリセットを使ったときは、ログの「車両の指定: ファイル [V0] …」の行の末尾に「(BveShadow.dll に同梱)」と付きます。

路線の指定との住み分け:

- 路線の指定はマップのフォルダーの `BveShadow.txt` と `BveShadow.*.txt` を読みますが、`BveShadow.Vehicle.txt` と `BveShadow.Vehicle.*.txt` は読みません。マップと車両が同じフォルダーにあるパックでも、路線の読み込みエラーになりません。`BveShadow.Vehicles.txt` (s の付いた名前) は路線の指定として読みます。
- 路線の場所に `PluginType = Vehicle` のファイルを置くと、情報「車両の指定 (PluginType = Vehicle) なので、路線の指定としては読みません。」を出して使いません。逆に、車両の場所に `PluginType = Route` のファイルを置くと、情報を出して使いません。
- `BveShadow.user.txt` は、路線の段と車両の段がそれぞれ読みます。路線の段は `Vehicle` ブロックを黙って飛ばし、車両の段は `Vehicle` ブロックの中だけを読みます。

### 1.2 文字コード

路線の指定と同じです ([author-syntax.md](author-syntax.md) の 1.2)。

1. 先頭に BOM があれば、それに従います (UTF-8 / UTF-16)。
2. BOM が無ければ、UTF-8 として厳密に読みます。
3. UTF-8 として正しくないバイト列があれば、Shift_JIS (cp932) で読み直します。

どれで読んだかはログに書きます。同梱の見本とプリセットは UTF-8 (BOM 付き) です。

### 1.3 読む時機

| 時機 | すること |
|---|---|
| BveEx の起動 | 車両の読み込み (`Vehicle.Load`) と、運転台の部品の描画に割り込みを入れます。`VehicleProfile = off` なら、運転台の部品には割り込みません |
| 車両の読み込み中 | 実際に読む車両ファイル・パネル・入口の ATS のパスを控えます |
| シナリオを読み終えたとき | 車両を識別し (2.4)、ファイルを探して読み、Target を判定して重ね (11 章)、灯の計画を作ります。HidePanel があれば、パネルファイルを読んで BVE の部品と突き合わせ、隠す部品を決めます。ATS キーで数える指定があれば、BVE のキーの通知を受け始めます。ログを書きます (15 章) |
| 毎フレームの描き始め | パネルの値を読んで前照灯の状態と灯ごとの点灯を決め、隠す部品の集合を差し替え、描く灯の値を描画へ渡します。BveShadow を切っているフレームでも呼び、隠す集合を外します |
| 局所光を描くとき | 灯の位置を車両の座標からカメラの座標へ直して描きます |
| シナリオを閉じたとき | 隠す集合と通知の受け取りを外し、状態を捨てます。次のシナリオへ持ち越しません |
| F5 で読み直したとき | 閉じたときと同じく捨てて、開いたときと同じく作り直します |

---

## 2. 当てる車両: Target と Vehicle ブロック

### 2.1 Target

```
Target{
    Vehicle        = "redballoon\KEIKYU1000s_VehiclePac\Vehicle\*.txt", "redballoon\KEIKYU1000s_VehiclePac\Vehicle_M\*.txt";
    ExcludeVehicle = "redballoon\KEIKYU1000s_VehiclePac\Vehicle\1081_sr.txt";
}
```

| 欄 | 比べる相手 | 比べ方 |
|---|---|---|
| `Vehicle` | 実際に読み込んだ車両ファイル | パスの末尾の一致 |
| `ExcludeVehicle` | 同上 | 当たれば外します |
| `Panel` | 車両のパネルファイル | パスの末尾の一致 |
| `AtsPlugin` | 車両ファイルの `Ats` / `Ats32` / `Ats64` が指す入口の DLL (BVE が選んだあとのもの) | パスの末尾の一致 |
| `AtsModule` | ATS のモジュールの並び (2.3) のどれか | パスの末尾の一致 (ファイル名だけでもかまいません) |
| `AtsModuleHash` | `AtsModule` で当たったモジュール (書かなければ並びのすべて) の md5 | 16 進の頭の一致。12 桁以上が要ります |
| `VehicleTitle` | シナリオの `VehicleTitle` | 全体の一致 (`*` `?`) |
| `Scenario` | シナリオファイル | パスの末尾の一致 |

- 違う欄は「かつ」です。同じ欄に並べた値は「または」です。書かなかった欄は調べません。
- Target は 1 つのファイルに 1 つだけ書けます。
- 当たらないファイルは使いません。どの欄で外れたかを、情報としてログに書きます。当たらないファイルの警告は出しません (ほかの車両のための指定だからです)。
- `AtsModuleHash` の値が 12 桁未満か 16 進でなければ、その値を使いません。使える値が 1 つも無ければ、そのファイルはどの車両にも当たりません。短い値のプリセットが広く当たってしまわないためです。
- `AtsPlugin` と `AtsModule` だけで当てるファイルには、ハイ・ローの意味が DLL で決まるプラグインのことだけを書いてください。同じ DLL でも、作者によって番号の意味が逆のことがあります (付録 C)。

### 2.2 パスの比べ方

路線の指定と同じです ([author-syntax.md](author-syntax.md) の 2.3)。パターンを `\` で区切り、実際のパスの末尾の同じ数の部分と 1 つずつ比べます。1 つの部分の中では `*` は 0 文字以上、`?` は 1 文字に当たり、`*` は区切りをまたぎません。大文字と小文字は区別しません。

例: `"HankyuTrainPack\J9\HK1000_1300\Vehicle*\*.txt"` は、`Vehicle\`、`Vehicle_\`、`Vehicle_up\` のどのフォルダーの車両ファイルにも当たります。

### 2.3 ATS のモジュールの並び

`AtsModule` と `AtsModuleHash` は、入口の DLL だけでなく、入口が読み込む DLL とも比べます。

| 入口 | 並び |
|---|---|
| `DetailManager.dll` | 同じフォルダーの `detailmodules.txt` (名前の大文字と小文字は区別しません) の各行。行頭の `;` `#` `//` はコメントで、`..\` も解きます。DetailManager.dll 自身は並びに入れません |
| `keisei.dll` / `keisei_x64.dll` | 同じフォルダーの `keisei.txt` の `[DLL_HEAD]` の行、入口自身、`[DLL_TAIL]` の行の順 |
| それ以外 | 入口だけ |

- 並びは 1 段だけ作ります (並びの中の DLL がさらに読み込むものは開きません)。
- md5 は、`AtsModuleHash` を書いたファイルがあるときだけ求めます。パス・更新日時・大きさが同じなら、求め直しません。

### 2.4 車両の識別

シナリオを開いたときに 1 回だけ、次の値を決めます。

| 値 | 第一 | 予備 |
|---|---|---|
| 車両ファイル・パネル・入口の ATS | 車両の読み込み (`Vehicle.Load`) で控えた値 | シナリオの「Vehicle =」から選ばれた車両ファイルを BveShadow が読んだ値 (見出しの文字コード、`Panel`・`Ats`・`Ats32`・`Ats64`・`Parameters`、値の末尾の空白を除く) |
| 車両の題名 | シナリオの `VehicleTitle` | — |
| 寸法 | BVE の 1 両の長さ (`CarLength`)、両数、運転士の視点 (`[ViewPoint]`) | BveShadow.ini の `OwnTrainLength`・`OwnTrainNose` |

### 2.5 Vehicle ブロック

ファイルの一部だけを、車両ファイルのパスで絞ります。

```
Vehicle "redballoon\KEIKYU1000s_VehiclePac\Vehicle\1325_2016.txt"{
    HidePanel "光の絵 (6 両)"{ Subject = ats45; Image = "hdlight.png"; }
}
```

- 比べ方は Target の `Vehicle` と同じです。値を並べれば「または」です。入れ子にできます。
- パターンを書かない `Vehicle{ … }` は、すべての車両に当たります (BveShadow.user.txt で使います)。
- 中には、`PluginHeader` と `Target` を除くすべての文を書けます。
- パネルで絞るときは、ブロックではなく HidePanel の `Panel` 欄を使います (10.1)。

---

## 3. 字句と文法

字句と文法は路線の指定と同じです ([author-syntax.md](author-syntax.md) の 3 章と 4 章)。コメントは `//` と `/* */`、文字列はエスケープの無い `"…"`、識別子は大文字と小文字を区別しません。全角の記号を半角として読み替えることも同じです。

路線の指定との違いは、次の 2 つだけです。

1. **組の値 `( 数, 数, … )`**: `Position = (0.95, 1.38, -0.35);` のように、数を括弧でまとめて書けます。中の数は、括弧を外して並べたのと同じ意味です (`Position = 0.95, 1.38, -0.35;` と同じ)。RailSim の `SourceCoord = (x, y, z);` をそのまま貼れます。
   - 閉じ忘れ、空の組 `()`、`( 1, )`、数でない値、入れ子の組は、致命的なエラーです。
   - `1.38 -0.35` のように `,` が抜けると、範囲 (1.38〜−0.35) として読まれます。車両の指定では「範囲 (…) は書けません。『,』が抜けていませんか」と警告して、その文を飛ばします。
   - 路線のファイルに組を書くと、警告「この欄に組 ( … ) は書けません (括弧を外して 1, 2, 3 のように書きます)。この文を飛ばします。」を出し、その文だけを飛ばします。
2. **`DefineSwitch "名前"{ … }`**: 車両の指定では、ふつうのブロックとして読みます (9.3)。路線の指定では、今までどおり予約語として読み飛ばします。

そのほかの決まり:

- `If`・`ApplySwitch`・`SetSwitch` と、外に書いた `Case`・`Else` は、v1 では括弧の対応だけを見て読み飛ばし、警告します。
- `HeadlightState` の `Default = Off;` は、代入として読みます (`Default` のすぐ後ろが `=` のときだけ)。
- 欄の順番は自由です。範囲の外の値は端に丸めて警告します。知らない語には、そのブロックで書ける語のうち編集距離 2 以内のものを「もしかして」として添えます。
- BveShadow.ini のキーを書くと (`HeadlightHeight = 3.2;` など)、警告して、対応する車両の語を知らせます (14 章)。
- 文法 (EBNF) の要点です。

```
file           = header { statement } ;
header         = "PluginHeader" "{" { header-item } "}" ;                  (* 最初の文。必須 *)
statement      = target | scope | scoped ;
scoped         = car | traininfo | lamp | beam | hstate | switch | hidepanel | rs-headlight ;
target         = "Target" "{" { target-key "=" string { "," string } ";" } "}" ;
scope          = "Vehicle" [ string { "," string } ] "{" { scope | scoped } "}" ;
lamp           = "Lamp" string "{" { lamp-item } "}" ;
beam           = ( "HighBeam" | "LowBeam" ) "{" { beam-item } "}" ;
hstate         = "HeadlightState" "{" { hstate-item } "}" ;
switch         = "DefineSwitch" string "{" { switch-item } "}" ;
hidepanel      = "HidePanel" string "{" { hide-item } "}" ;
vec3           = number "," number "," number | "(" number "," number "," number ")" ;
condition      = "Always" | "Never" | "Headlight" | "Low" | "High"
               | ats-ref [ "," value-set ]
               | value-set                                                (* HeadlightState で Subject を書いたときだけ *)
               | string "," string { "," string }                         (* "スイッチ名", "Entry 名", … *)
               | "Reverser" "," ( "F" | "N" | "B" ) { "," ( "F" | "N" | "B" ) } ;
value-set      = int-or-range { "," int-or-range } ;
int-or-range   = [ "-" ] integer [ "-" integer ] ;
ats-ref        = "ats0" 〜 "ats1023" ;
ats-key        = "S" | "A1" | "A2" | "B1" | "B2" | "C1" | "C2" | "D" | "E" | "F" | "G" | "H" | "I" | "J" | "K" | "L" ;
```

---

## 4. ファイルの頭: PluginHeader

```
PluginHeader{
    BveShadowVersion = 1.00;
    PluginType = Vehicle;
    PluginName = "京急新1000形 ステンレス車 (redballoon) の灯火";
    PluginAuthor = "作者の名前";
    Description = "前照灯のハイとローは C-ATS の ats45 に合わせます。";
}
```

| 欄 | 決まり |
|---|---|
| `BveShadowVersion` | 必須。車両の指定の版で、`1.00` です (路線の指定とは別の数え方)。本体の知っている版より大きければ警告して、知らない語を飛ばします |
| `PluginType` | 必須。`Vehicle` (V0・V1・V2) か `User` (BveShadow.user.txt)。置き場所と合わなければ致命的なエラーです |
| `PluginName` / `PluginAuthor` / `Description` | 任意。ログに出します |

ファイルの最初の文が `PluginHeader` でなければ、致命的なエラー「PluginHeader がありません。」です。

---

## 5. 座標

### 5.1 原点と軸

```
  横から見た図 (左が前)                         上から見た図 (上が前)
   +y                                                +z (前)
    ^                                                 ^
    |  灯 ● (z = -0.3 ほど)                           |   ● 灯 (+x = 運転士の右)
    |      |← 前の端の面 (z = 0)              -x ─────┼───── +x
 ───┴──────┴──── レール面 (y = 0)                     |
 +z ←                                          ── 前の端の面 (z = 0) ──

  正面から見た図 (車両の前に立って見る)
            y
            ^
    x = +1  |  x = -1
     ◎      |      ◎        ← 前照灯 (Mirror = yes の 2 灯)
     ○      |      ○        ← 急行灯
  ──────────┴──────────── レール面
  見る人の左               見る人の右
  (運転士から見て右、+x)   (運転士から見て左、-x)
```

- 原点は、**先頭車の前の端の面・車体の中心線・レール面**です。前の端は、BVE が `[Dynamics]` の `CarLength` で決める車体の端です。灯具はふつう z = 0〜−0.7 m にあります。
- 軸は、+x が運転士から見て右、+y が上、+z が前です。BVE の `[ViewPoint]` と RailSim と同じ軸なので、RailSim の `Direction = (0, 0, 1)` は書き換えずに使えます。
- **左右に気を付けてください。** 正面から車両を見る人には、+x が左に見えます。左右対称の灯は `Mirror = yes;` にすれば、符号の取り違えが起きません。ログには「運転士から見て右 1.05 m」と言葉でも書き、正面から見た並びも出します (15.1)。
- 単位は m です。

### 5.2 Mirror

`Mirror = yes;` は、x を反転したもう 1 灯を足します。2 灯は同じ名前です。x が 0 (中心線の上) の灯に書くと、情報を出して 1 灯にします。灯の数を数えるときは、Mirror の 2 灯を 2 灯と数えます。

### 5.3 後ろの端

`End = Rear` の灯 (尾灯) は、編成の最後尾の面の中心が原点です。軸は「後ろの運転台に立って外を向いたとき」で取ります (+z は後ろ向き、+x はその向きで右)。最後尾の車両はふつう先頭車を反転したものなので、前の端と同じ数を書けば同じ所になります。

### 5.4 RailSim の座標 (SourceCoord と FrontLimit)

- `SourceCoord` は、RailSim と同じく車体の中心が原点です。BveShadow は `z − FrontLimit` に直し、x と y はそのまま使います。
- `FrontLimit` (車体の中心から前の端まで) は、`Car` の `FrontLimit`、`TrainInfo` の `FrontLimit`、BVE の `CarLength / 2` の順に使います。どれも分からなければ、警告してその灯を使いません。
- `Position` と `SourceCoord` を両方書いたら、警告して `Position` を使います。
- ModelScale は掛けません (RailSim も掛けません)。

### 5.5 運転士の目からの置き方

BveShadow は、運転士の目 (カメラ) から見た前の端と中心線の所に灯を置きます。

- 線路の向きとレールの高さは、そのブロックの座標から取ります。曲線では、ブロックの中で少しずれます (v1 は今の前照灯と同じ近似です)。
- 目から前の端までの距離 (`EyeToFront`) と、目の左右の位置 (`EyeOffset`) は 6 章で決めます。
- 視点の移動 (利用者が視点を動かす操作) は差し引きません (今の前照灯と同じです)。

---

## 6. 寸法: Car と TrainInfo

```
Car{
    Width = 2.80;      // 自車の影の箱の幅と高さ
    Height = 3.70;
    // EyeToFront と EyeOffset は書かない: BVE の [ViewPoint] から求める
}
```

| 欄 | 単位 | 既定 | 意味 |
|---|---|---|---|
| `EyeToFront` | m (−20〜20) / `auto` | `auto` | 運転士の目から前の端の面まで (+ が前) |
| `EyeOffset` | m (−3〜3) / `auto` | `auto` | 運転士の目の左右の位置 (+ が右) |
| `FrontLimit` | m (0〜100) | BVE の `CarLength / 2` | RailSim の `SourceCoord` を読むための、車体の中心から前の端まで |
| `Length` | m | BVE の `CarLength × 両数`。読めなければ ini の `OwnTrainLength` | 編成の長さ (尾灯の位置) |
| `Width`・`Height` | m (0〜10) | ini の `OwnTrainWidth` (2.9)・`OwnTrainHeight` (3.7) | 自車の影の箱の幅と高さ。`Height` は灯の高さの確かめにも使います |

`EyeToFront` と `EyeOffset` の `auto` は、BveShadow.ini の `VehicleOrigin` で決めます。

| `VehicleOrigin` | 決め方 |
|---|---|
| `auto` (既定) | 車両の指定 (V1・V2・V4。プリセットだけのときは含めません) が当たり、`[ViewPoint]` が読めれば、`EyeToFront = −ViewPoint.Z`、`EyeOffset = ViewPoint.X`。それ以外は今までどおり (`EyeToFront` = ini の `OwnTrainNose`、`EyeOffset` = 0) |
| `viewpoint` | `[ViewPoint]` が読めれば、いつもそこから (指定もプリセットも当たらない車両でも、ini の 2 灯と自車の影の箱をそこから置きます) |
| `ini` | いつも今までどおり |

- `Car` に数を書いた欄は、`VehicleOrigin` によらず、いつもその値を使います。
- 京急新1000 の `[ViewPoint]` は X −0.80、Z −1.20 です。この車両では、前の端は目の 1.20 m 前、中心線は目の 0.80 m 右です (`[ViewPoint]` の符号の読み方は、BVE の画面で確かめる点の 1 つです。17 章)。今までの前照灯 (左右はカメラの中心) は、中心線から 0.8 m 左に寄っていました。車両の指定を書くと、これが直ります。
- 自車の影の箱の長さは、いつも ini の `OwnTrainLength` です (まっすぐな箱を編成の全長にすると、曲線で外れるためです)。`Length` は尾灯の位置にだけ使います。

`TrainInfo{ … }` は、RailSim の `Train2.txt` から貼ったものを受け付けます。使うのは `FrontLimit` だけで (`Car` に書いた方が勝ちます)、`TailLimit`・`MaxVelocity`・`MaxAcceleration`・`MaxDeceleration`・`TiltSpeed`・`DoorClosingTime` は情報を出して飛ばします。

---

## 7. 灯: Lamp

```
Lamp "前照灯"{
    Type = Headlight;
    Position = 1.05, 3.23, -0.62;   // 前の端の面・中心線・レール面から [m]。x は運転士から見て右が +
    Mirror = yes;                   // x を反転したもう 1 灯
    Color = hid;
}
```

| 欄 | 値・単位 | 既定 | 書ける Type | 意味 |
|---|---|---|---|---|
| `Type` | `Headlight` / `Marker` / `Tail` | 必須 | — | 光り方と既定の値 (下の表) |
| `Position` | x, y, z [m] (組でもかまいません) | 必須 (`SourceCoord` でもかまいません) | 全部 | 5 章の座標 |
| `SourceCoord` | (x, y, z) [m] | — | 全部 | RailSim の座標。`z − FrontLimit` に直します |
| `Mirror` | yes / no | no | 全部 | x を反転したもう 1 灯を足します |
| `End` | `Front` / `Rear` | Headlight と Marker は `Front`、Tail は `Rear` | Marker・Tail | どちらの端の面に付くか (前照灯は前の端だけ) |
| `Direction` | x, y, z (長さは 1 にそろえます) | 0, 0, 1 (その端から外向き) | Marker・Tail | にじみの向き。前照灯の向きは HighBeam・LowBeam で決めます |
| `Color` | `halogen` / `hid` / `led` / 2500〜9000 [K] / `#RRGGBB` / `#AARRGGBB` / `auto` | Headlight: ini の `HeadlightColor`。Marker: 6000 K。Tail: `#FF2A10` | 全部 | 色。名前と色温度は、今の前照灯と同じ色の作り方です。`#AARRGGBB` の AA (RailSim と同じく先頭) は明るさに掛けます。`6000K` の K は、情報を出して受け付けます |
| `Intensity` | 0〜2 | Headlight 1、Marker 0.3、Tail 0.25 | 全部 | Headlight は群の中での重み、ほかは明るさ。利用者の `HeadlightIntensity` (Headlight) か `LocalLightIntensity` (Marker・Tail) を掛けます |
| `Beams` | `High`, `Low` | 両方 | Headlight | この灯が点くビーム (ハイのときだけ足される補助灯など) |
| `Shadow` | yes / no | yes | Headlight | 影マップの中心を求めるときに入れるか。利用者が ini で `HeadlightShadow = false` なら、どの灯も影を落としません |
| `Range` | m (0.5〜20) | Marker 6、Tail 4 | Marker・Tail | 光が 0 になる距離 |
| `HalfDistance` | m (0.05〜20) | Marker 1.0、Tail 0.8 | Marker・Tail | 明るさが半分になる距離 |
| `Angle` | 度 (半角、0〜90) | 35 | Marker・Tail | ここまでは同じ明るさ |
| `OuterAngle` | 度 (半角、`Angle`〜180) | 75 | Marker・Tail | ここで 0。180 ならほぼ全方向です |
| `Lit` | 条件 (9.2) | Headlight: `Headlight`。Marker・Tail: `Always` | 全部 | いつ点くか。何度も書けば「または」 |
| `Active` | yes / no | yes | 全部 | 上の層から止める・戻す (11 章) |

Type ごとの光り方:

| Type | 光り方 |
|---|---|
| `Headlight` (前照灯) | 円すいの形の光で、線路やトンネルを遠くまで照らします。前照灯の灯は何灯でも 1 つの群で、描くときは群を 2 灯にまとめます (8 章)。影マップは 1 枚です |
| `Marker` (急行灯・通過標識灯・標識灯) | 前の端に付き、前を向いたにじみです。灯の近く (既定で 6 m) だけを照らします |
| `Tail` (尾灯) | 後ろの端に付き、後ろを向いたにじみです (既定で 4 m)。描くのは、編成の長さが車両から分かり 50 m 以下で、後ろの端が画面に入るときだけです |

- 前照灯は 8 灯まで、急行灯・標識灯・尾灯は合わせて 8 灯までです。超えた分は警告して使いません。急行灯・標識灯・尾灯は、画面にかかるものから 1 フレームに 4 灯までを描きます。照らす光源の数は、路線の光源と合わせて利用者の `LocalLightCount` までです。
- `Position` の y が 0 未満か `Car` の `Height` より上なら警告します。z が −3 より後ろか +1 より前なら、情報「前の端の面から離れています」を出します。
- Type に合わない欄 (前照灯の `Range`・`Direction`・`End = Rear`、急行灯・尾灯の `Beams`・`Shadow`) は警告して使いません。
- 前照灯の灯を 1 つも書かなければ、BveShadow.ini から暗黙の前照灯 `Lamp "Headlight"` を作ります (位置は `±HeadlightSpacing/2, HeadlightHeight, +0.3`、間隔が 0.05 以下なら中央に 1 灯)。今の前照灯と同じ所に同じ光を出すためです。暗黙の前照灯は、BveShadow.user.txt の `Lamp "Headlight"{ … }` で書き換えられます (11 章)。
- 急行灯・尾灯のにじみの既定 (6 m、1.0 m、0.3 など) は仮の値です。運転台から何が見えるかを BVE で見て決め直します (17 章)。

---

## 8. 前照灯の光り方: HighBeam と LowBeam

前照灯はすべて 1 つの群として描きます。円すい・届く距離・向きは、ビームごとに 1 組です。

```
HighBeam{ Angle = 8; Range = 200; }
LowBeam{ AimAt = 30, 0.5; }
```

| 欄 | 単位 | `HighBeam` の既定 | `LowBeam` の既定 | 意味 |
|---|---|---|---|---|
| `Angle` | 度 (半角、1〜60) | ini の `HeadlightAngle` (9) | ハイの `Angle` × 1.4 | 明るい内側の広がり |
| `OuterAngle` | 度 (半角、`Angle`〜85) | `min(85, Angle × 2.4)` | 同じ式 | 光の縁 |
| `Range` | m (10〜400) | ini の `HeadlightRange` (160) | ハイの `Range` × 0.45 | 光が 0 になる距離 |
| `HalfDistance` | m (1〜400) | 26 | 16 | 明るさが半分になる距離 |
| `Pitch` | 度 (−10〜10。+ が上) | 下がり 0.006 (約 −0.34°) | — | 光軸の上下の傾き |
| `AimAt` | 距離 [m] (5〜400) [, 高さ [m] (0〜5)] | — | `35, 0.5` | 光軸がレール面からその高さまで下りる距離。高さを省けば 0 (レール面) です |
| `Intensity` | 0〜2 | 1 | 0.8 | 群の明るさ。利用者の `HeadlightIntensity` を掛けます |

- 既定の値は、今の前照灯の式と同じです。どちらのブロックも書かなければ、今と同じ光り方です。
- `AimAt` は、点いている灯の重み付きの高さ H から、`Pitch = −atan(max(0.02, (H − 高さ) / 距離))` で光軸を決めます。
- `Pitch` と `AimAt` を両方書いたら、後に書いた方を使って警告します。
- 群を 2 灯にまとめるとき: 点いている灯が 0 灯なら消灯、1 灯ならその灯、2 灯ならそのまま、3 灯以上なら、x と y のうち散らばりの大きい軸で重み付きの平均より左右 (上下) に分け、それぞれの重心を 2 灯にします。色は点いている灯の色の重み付きの平均です。影マップは `Shadow = yes` の灯の重心から 1 枚描きます。
- 全体の明るさは灯の数によりません。明るさは HighBeam・LowBeam の `Intensity` と ini で決まります。

---

## 9. いつ点くか

### 9.1 HeadlightState (前照灯の状態の出どころ)

```
HeadlightState{
    Subject = ats45;    // 数だけの条件で比べるパネルの番号
    Low = 0;            // ats45 が 0 ならロー
    High = 1;           // ats45 が 1 ならハイ
}
```

| 欄 | 値 | 既定 | 意味 |
|---|---|---|---|
| `Subject` | `atsN` | — | 数だけの条件 (`Low = 0;`) の相手 |
| `On` | 条件 | — | 書けば、偽のとき消灯 |
| `Off` / `Low` / `High` | 条件 | — | その状態になる条件。何度も書けば「または」 |
| `Default` | `Off` / `Low` / `High` | `Low` | どの条件にも当たらないとき |
| `PowerKey` | ATS キー | — | 押すたびに消灯と点灯を入れ替えます (キーで追うとき) |
| `BeamKey` | ATS キー | — | 点いている間だけ、押すたびにローとハイを入れ替えます |
| `KeyWhen` | 条件 | — | 真のときだけキーを受け付けます (例 `Reverser, F`) |
| `Initial` | `Off` / `Low` / `High` | `Low` | キーで追うときの初めの値 |
| `ConfirmFirst` | yes / no | プリセット (V0) は yes、ほかは no | 消灯以外の値を一度読むまで「分からない」とします |
| `Active` | yes / no | yes | 上の層から止めます (BveShadow の切り替えに戻ります) |

決め方 (毎フレーム):

1. BveShadow.ini が `HeadlightControl = bveshadow` なら、BveShadow の切り替え (今までどおり) です。
2. 一時停止の画面の「前照灯」でハイかローを選んでいれば、その値です (そのシナリオの間、「車両に合わせる」を選ぶまで)。
3. 車両の状態を評価します。
   1. `HeadlightState` が無いか `Active = no` なら、「分からない」です。
   2. パネルの条件があるのに、ATS プラグインが読み込まれていないか、値の配列が無ければ、「分からない」です (ログに 1 回)。
   3. `ConfirmFirst = yes` で、まだ消灯以外の値を一度も読んでいなければ、「分からない」です。
   4. `On` を書いていて偽なら消灯、`Off` に当たれば消灯、`High` に当たればハイ、`Low` に当たればロー、どれでもなければ `Default` です。
   5. パネルの条件が無くキーだけなら、キーで数えた値です。
4. 「分からない」なら、BveShadow の切り替えに戻ります。

- 状態とは別に、点け具合は今までどおりです。C-ATS のように消灯の状態が無いプラグインでは、点けるかどうかは ini の `Headlight = auto` (夜とトンネル) のまま、ハイとローだけがプラグインに合います。
- `ConfirmFirst` を書かなければ、`HeadlightState` を最初に書いた層で決まります。プリセットの `HeadlightState` を作者の指定で書き換えたときも、プリセットの既定 (yes) のままです。
- BVE 本体には前照灯の状態がありません。BVE の値で使えるのはレバーサーだけです (9.2)。

実際の車両で見つかった 5 つの形:

| 形 | 例 | 書き方 |
|---|---|---|
| 1 つの値を並べる | C-ATS の ats45: 0 = ロー (既定)、1 = ハイ、消灯なし | `Subject = ats45; Low = 0; High = 1;` |
| 2 つの真偽 | keisei.dll (NNN2 氏) の ats213 (下向) と ats214 (上向)、FWCH 阪急の ats103 と ats106 | `Low = ats213; High = ats214; Default = Off;` |
| 点灯 + ハイの印 | 相鉄21000 (δ 氏) の ats83 (前灯) と ats18 (ハイ) | `On = ats83; High = ats18;` |
| 選択スイッチの値 | 315 系 (kuusemi 氏) の ats29 = 2 で光る | `Subject = ats29; High = 2;` (ほかの値の意味は確かめていません) |
| 灯ごとに別の番号 | 東京メトロ16000 (L16 氏): ロー ats92、ハイ ats222、尾灯 ats223 | `Low = ats92; High = ats222; Default = Off;`、尾灯は `Lit = ats223;` |

**キーで追う (予備)**: プラグインが状態をパネルに出していない車両では、ATS キーを数えて状態を追えます。

- BVE のキーの通知 (キーボードの割り当てと、入力機器の ATS ボタンの両方が通ります) を受け、押し始めだけを数えます。押しっぱなしは 1 回です。BveShadow はキーを送りも横取りもしません。
- キーを押したまま別の窓へ移ると、離したことの通知が BVE に届きません。そのため、BVE の画面が手前に無いと分かったら押している印を外し、戻って次に押したときを数えます。前の通知から 1.5 秒より長くあいて同じキーの通知が来たときも、押し直しと数えます (プラグインも同じ通知を受けるので、数えないと食い違うためです)。
- `PowerKey` は押すたびに消灯と点灯を入れ替え、点けるときは前のビームに戻します。`BeamKey` は、点いている間だけローとハイを入れ替えます。
- シナリオを開いたときと駅ジャンプのあとは、`Initial` から数えます。Ctrl+S などで BveShadow を切っている間もキーを数え、駅ジャンプも見分けるので、切っている間に走っても、入れ直したときに `Initial` へ戻すことはありません。
- パネルの条件 (`On`・`Off`・`Low`・`High`) とキーを両方書いたら、状態はパネルの値で決めます。キーは、ログに「ATS L (0 キー)」と出すことと、VehicleDebug の知らせ (15.2) にだけ使います。

キーで追えないもの (パネルの値で書いてください):

- Shift と一緒に押すキー (keisei.dll の Shift+3 = 前部標識灯、Shift+8 = 急行灯)。BVE のキーの通知では、Shift の有無を区別できません。
- プラグインが条件しだいで受け付けないキー。
- 駅ジャンプやリセットで、プラグインが状態を戻したとき。

ATS キーの名前と、BVE の既定のキーボードの割り当てです (利用者が変えていれば、その割り当てに従います):

| ATS キー | S | A1 | A2 | B1 | B2 | C1 | C2 | D | E | F | G | H | I | J | K | L |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 既定のキー | Space | Insert | Delete | Home | End | PageUp | PageDown | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 0 |

### 9.2 条件と Lit

| 書き方 | 真になるとき |
|---|---|
| `ats213` | パネルの値 `ats213` が 0 でない |
| `ats29, 2` / `ats29, 1-3` / `ats29, 0, 2` | 値がどれかに等しい (範囲・負の数も書けます) |
| `2` / `1-3` | `HeadlightState` の `Subject` の値がそれ (Subject が無ければ警告して使いません) |
| `"通過標識灯", "点灯"` | DefineSwitch がその Entry (Entry を並べれば「または」) |
| `Reverser, F` (F / N / B) | BVE のレバーサーの位置 |
| `Always` / `Never` | いつも真 / いつも偽 |
| `Headlight` / `Low` / `High` | 前照灯の状態がロー・ハイ / ロー / ハイ (`Lit` だけ) |

- 同じ欄を何度も書けば「または」です。「かつ」は v1 では書けません (`HeadlightState` の `On` と、`Lamp` の `Beams` で足ります)。
- `atsN` の N がパネルの値の配列の外なら偽です。シナリオを開いたときに 1 回だけ警告します。
- ATS プラグインが読み込まれていなければ、`atsN` の条件は偽です。プラグインが無いだけで前照灯まで消すことはしません (前照灯の状態は「分からない」になり、BveShadow の切り替えに戻ります)。
- 急行灯・標識灯も同じ形で書けます。keisei.dll の ats224 (急行灯 NFB) なら `Lit = ats224;` です。

### 9.3 DefineSwitch

```
DefineSwitch "通過標識灯"{
    Entry = "消灯";              // 0 番。RailSim と同じく、最初の Entry が初めの値
    Entry = "点灯";              // 1 番
}
DefineSwitch "急行灯"{
    Entry = "消灯";
    Entry = "点灯", ats224;      // 条件つきの Entry
}
DefineSwitch "入換"{
    Entry = "切"; Entry = "入";
    AtsKey = H;                  // 押すたびに次の Entry (最後の次は 0 番)
}
```

| 欄 | 値 | 既定 | 意味 |
|---|---|---|---|
| `Entry` | 文字列 [, 条件] | 1 つ以上必須 | 選択肢。0 番から数えます |
| `Subject` | `atsN` | — | パネルの値をそのまま Entry の番号にします (範囲の外は 0 番) |
| `AtsKey` | ATS キー | — | 押すたびに次の Entry へ進めます |
| `KeyWhen` | 条件 | — | 真のときだけキーを受け付けます |
| `Initial` | Entry の名前 | 最初の Entry | 出どころがキーか無いときの初めの値 |
| `GroupCommon` | 文字列 | — | 受け付けるだけです (自列車は 1 編成なので使いません。情報を出します) |
| `Active` | yes / no | yes | 止める・戻す |

- 条件つきの Entry は、**当たったうち最後に書いたもの**です。どれにも当たらなければ、条件の無い最初の Entry (無ければ 0 番) です。「消灯 < ロー < ハイ」の順に書けば、強い方が勝ちます。
- `Subject`・条件つきの `Entry`・`AtsKey` は、どれか 1 つだけ書けます。2 つ以上書いたら、`Subject` > 条件 > キーの順で 1 つを使い、警告します。
- パネルの値で決まるスイッチは、パネルの値が分からない間は `Initial` のままです。
- 出どころの無いスイッチは `Initial` のままです。v1 では、一時停止の画面の「急行灯・尾灯の光」で一括して点ける・消すができます (12.2)。スイッチごとの項目は出しません。

---

## 10. 運転台の光の絵: HidePanel

運転台のパネルに描いた見せかけの光 (前照灯の光を描いた半透明の絵、急行灯や尾灯のにじみの絵) を、BveShadow がその灯を描いている間だけ描きません。RailSim の `"_SHADOW"` (システムの影が効いている間は、作者の擬似的な表現を消すスイッチ) と同じ考えです。

```
HidePanel "前照灯の光の絵"{
    Subject = ats45;              // 選び方: 違う欄は「かつ」、同じ欄の値は「または」
    Image = "hdlight*.png";
    Replaces = Headlight;         // この灯を BveShadow が描いている間だけ隠す (既定)
}
```

### 10.1 選び方

| 欄 | 値 | 当たる部品・意味 |
|---|---|---|
| `Element` | 整数・範囲の並び | パネルファイルの計器の節の通し番号です。**1 から数え、`[This]` は数えません。** コメントアウトした節は数えません。`[Timetable]` と知らない節 (`[LinearGauge]` など) は数えます (部品はできないので、指したら警告します) |
| `Line` | 整数・範囲の並び | その行を含む節です (見出しの行でも、中の行でもかまいません)。行は 1 から数え、エディターの行番号と同じです |
| `Subject` | Subject の名前の並び | 部品の Subject (`ats45`、`kmph`、`door` など)。`true` は書けません |
| `Image` | パターンの並び (`*` `?`) | 昼か夜の画像のどちらかが、パスの末尾で当たる部品です。夜だけ光る型 (昼の絵が透明な小さい絵) にも当たります |
| `Kind` | `PilotLamp` / `Needle` / `DigitalNumber` / `DigitalGauge` の並び | 節の種類 |
| `Coverage` | % (0〜100) | 1 コマが `[This]` の範囲に占める割合がこれ以上の部品。DigitalNumber の 1 コマは幅 × `Interval` です。昼と夜の大きい方で測ります |
| `Panel` | パターンの並び | このパネルファイルのときだけ使います |
| `Replaces` | `Headlight` / `Marker` / `Tail` / `Always` / "Lamp の名前" | どの灯の代わりかです (既定 `Headlight`。10.4) |
| `Active` | yes / no | 止める・戻す |

- `Element`・`Line`・`Subject`・`Image`・`Coverage` のどれか 1 つは必須です。
- 画像は、パネルファイルのフォルダーと値を合わせたフルパスで比べます。他の作者のフォルダーへの `..\` も解きます。
- パネルファイルは BveShadow が自分で読みます。見出しは `BveTs Instrument Panel 2.00`・`2.01` と BVE4 の `Version 1.0` を読み、拡張子は問いません (`.cfg` も読みます)。節の見出しは行の頭の `[名前]` だけを読み、`]` の後ろは捨てます (`[PilotLamp];ハイビーム` も `[PilotLamp]#ハイビーム` も読めます)。節の名前とキーは大文字と小文字を区別しません。コメントは `;` から行の終わりと、行頭の `#` と `//` です。
- BVE は読み終えた部品を Layer で並べ替えるので、作者に見せる番号と行は、BveShadow がパネルファイルを読んで決めます。BVE の部品とは、種類・Subject (atsN なら番号まで)・画像のパスで突き合わせます。

### 10.2 Subject だけのときの自動の絞り

`Subject` だけ (と `Kind`・`Panel`) で選んだ指定には、自動で `Coverage = 25` を足します。同じ Subject で表示灯やスイッチの絵を出す車両が普通だからです。

- 例: 京急新1000 (redballoon 氏) の ats45 は、光の絵 `hdlight2.png` (画面の 100%) と、ハイの表示灯 `z.png` (6.4%) の両方です。`Subject = ats45;` だけなら、光の絵だけを隠します。
- 情報「HidePanel「…」は Subject だけで選んでいるので、画面の 25% 以上を覆う絵だけに絞りました (1 個)。z.png は残しました。」を出します。
- 絞らないなら `Coverage = 0;` と書きます。
- 1 枚に収まらない光の絵をいくつかに分けて並べたパネル (1 枚が画面の 25% に届かない) は、Subject だけでは隠れません。`Subject` と `Image` を書きます。

### 10.3 Element と Line の数え方と、勧める書き方

番号の例 (実際のパネルで数えた値です):

| パネル | 節 | Line | Element | 扱い |
|---|---|---|---|---|
| redballoon 京急新1000 `Panel_v\panelA.txt` | `[DigitalNumber]` ats45 `hdlight2.png` | 116 | 10 | 隠す |
| 同 | `[DigitalNumber]` ats45 `z.png` (表示灯) | 123 | 11 | 残す |
| FWCH 阪急1000 `Panel\1000\1000F.txt` | `[PilotLamp]` ats106 `HighBeamInd.png` / ats103 `LowBeamInd.png` (表示灯) | 291 / 298 | 29 / 30 | 残す |
| 同 | `[PilotLamp]` ats106 `HighBeam.png` / ats103 `LowBeam.png` (Layer −1) | 305 / 312 | 31 / 32 | 隠す |
| KEIHIN 京急600 `panel.txt` | `[PilotLamp]` Subject = true (運転台の絵) | 14 | 1 | どの決まりでも隠れない |
| 同 | `[PilotLamp]` ats213 夜 `lb.png` / ats214 夜 `hb.png` | 22 / 30 | 2 / 3 | 隠す |
| 同 | `[DigitalNumber]` ats224 `sw_b.png` (急行灯のスイッチ) | 322 | 28 | 残す |
| 同 | `[Pilotlamp]` ats214 `hb_.png` (表示灯) | 352 | 32 | 残す |
| jus 都営5500 `panels\5509-1_8A.txt` | `[PilotLamp]` ats213 / ats214 `light.png` | 19 / 25 | 2 / 3 | 隠す |
| 同 | `[Pilotlamp]` ats214 `hb_.png` (表示灯) | 179 | 19 | 残す |

- 配布するときや、パネルが何枚もあるときは、`Subject + Image` で書くことを勧めます。パネルごとに行と番号が違っても、1 つの HidePanel で当たります。
- 自分のパネル 1 枚なら、`Line` (と `Subject`) でもかまいません。
- `Line` か `Element` で選んだ HidePanel を、何枚ものパネルに当たりうるファイル (Target が無い、Vehicle にワイルドカードがある、などで `Panel` 欄が無いもの) に書くと、情報を出します。同じパックでもパネルごとに行が違い、別の部品を指してしまうことがあるためです (京急新1000 の `panel_56a.txt` では、116 行目は別の表示灯です)。

### 10.4 Replaces と隠す時機

`Replaces` ごとに、次の条件が真の間だけ隠します。

| `Replaces` | 隠す条件 |
|---|---|
| `Headlight` (既定) | BveShadow が効いている (Ctrl+S で切っていない、`Bypass` でない)、車両の指定を使っている、`VehiclePanelHide` が off でない、`LocalLights` が入、`Headlight` が off でない、`HeadlightIntensity` が 0 より大きい、前照灯の灯が 1 つ以上ある (暗黙の前照灯も数えます) |
| `Marker` / `Tail` / "Lamp の名前" | 上の最初の 3 つ、`LocalLights` が入、`VehicleLamps` が入、`LocalLightCount` と `LocalLightIntensity` が 0 より大きい、一時停止の画面の「急行灯・尾灯の光」が「消す」でない、その種類の灯がある (描かない長い編成の尾灯は数えません) |
| `Always` | 上の最初の 3 つ |

- **その瞬間に光っているか (夜・トンネル・プラグインの状態) では決めません。** 昼の屋外では BveShadow も前照灯を描かないので、光の絵も光もありません。これは実物に近い見え方です。C-ATS の光の絵は消灯のコマが無く、昼もうっすら出ていたので、むしろ直ります。
- `Replaces` が指す種類の灯がこの車両に無ければ (前照灯をすべて `Active = no` で止めた、急行灯を書いていないなど)、警告してその HidePanel を使いません。BveShadow が代わりの光を描かないのに、光の絵だけが消えてしまうためです。
- プリセット (V0) の HidePanel は、`VehiclePanelHide = auto` のときだけ使います (`profile` なら V1・V2・V4 だけです)。プリセットの HidePanel を同じ名前で書き換えて、部品の選び方 (`Element`・`Line`・`Subject`・`Image`・`Panel`・`Kind`・`Coverage`) を書いたものは、書いたファイルの層の HidePanel として扱います (`profile` でも使います)。`Active` や `Replaces` だけを書き換えたものは、プリセットのままです。

| 操作 | パネル |
|---|---|
| Ctrl+S・`Bypass`・BveEx の入り切り | 次のフレームで元の絵に戻ります |
| 一時停止の画面の「車両の灯火の指定」で「光の絵を隠さずに使う」か「使わない」/ ini の `VehiclePanelHide = off` | 同上 |
| 一時停止の画面の「前照灯」で「消す」 | `Replaces = Headlight` の部品は元の絵に戻ります (BveShadow が描かないなら、車両の表現に戻します) |
| BveShadow.user.txt の `HidePanel "…"{ Active = no; }` | シナリオを開き直すと元の絵になります。同じ部品をほかの名前の HidePanel (同梱のプリセットの分など) も隠していれば、それも止めます (11 章の例) |
| シナリオを閉じる・BveShadow が止まる | 隠す集合を捨てます |

### 10.5 パネルを壊さない守り

1. `[This]` の背景と `Subject = true` の部品 (運転台の絵など、いつも出す部品) は、どの選び方でも隠しません。
2. `Needle` と `DigitalGauge` は、`Element` か `Line` で明示したときだけ隠します。
3. 1 つの HidePanel で隠せるのは 8 個まで、かつ部品の数の 25% までです (部品の少ないパネルでも 1 個は隠せます)。超えたら、その HidePanel を使わずに警告し、当たった部品をログに並べます。
4. `Line`・`Element` で指した節が、`Subject`・`Image`・`Kind` と食い違えば、隠さずに警告します。パネルが直されて行や番号がずれたときに、別の部品を消さないためです。
5. 無い番号や行、部品にならない節を指したら警告します。BVE の部品が見つからない節 (画像が無いなど) を指したら、警告して、その節は隠しません。
6. 隠す処理の中で例外が起きたら、その部品は描き、そのシナリオでは隠すのをやめます。
7. 部品の描画に割り込めなければ、運転台を描く間だけ部品の一覧から抜く方法を試します。それも駄目なら隠しません (光が重なって見えますが、ほかは動きます)。

### 10.6 1 枚の絵に表示灯と光が描いてある部品

表示灯と光が同じ 1 枚の絵に描いてある部品は、部品ごと消えます。部品の中の一部だけを消すことはできません。

### 10.7 運転台を隠す機能との関係

TS HUD の「運転台を隠す」(パネル全体を描かない) とは一緒に使えます。

### 10.8 PanelView・PanelViewEX には効かない

mikangogo 氏の PanelView と、PanelViewEX の別の窓に出した運転台には、HidePanel が効きません。どちらもパネルファイルを自分で読んで描くので、BveShadow が BVE の運転台の部品を描かないようにしても、別の窓には光の絵が残ります。redballoon 氏の京急の車両 (C-ATS) や、浅草線の多くの車両には PanelView が入っています。別の窓に光の絵が残ったまま、BVE の画面では光の絵が消えて BveShadow の前照灯が描かれます。

---

## 11. 重ね方と利用者の上書き

当たったファイルを「層の順 → 層の中のファイルの順 → ファイルの中の順」に並べ、名前で重ねます。路線の指定の Zone の決まりと同じです。

- `Lamp`・`HidePanel`・`DefineSwitch`: 同じ名前があれば、書いた欄だけを置き換えます。`Active = no;` で止め、`Active = yes;` で戻します。相手が無ければ新しく足します (`Lamp` は `Type` と位置が無ければ足さず、情報を出します)。
- `Car`・`HighBeam`・`LowBeam`・`HeadlightState`: 車両に 1 つずつです。欄ごとに上の層が勝ちます。
- 同じ層の別のファイルに、同じ名前のブロックか、同じ 1 つずつのブロックがあれば、後のファイルを使って警告します。ただし `HidePanel` は両方を使います (隠す部品を合わせるだけで、害が無いためです)。下の層に同じ名前の `HidePanel` があるときも同じで、同じ層の 2 つのファイルの書き換えは、それぞれ下の層の `HidePanel` に重ねた別の `HidePanel` になり、両方を使います。
- 下の層のブロックを書き換えたときは、情報「… (ファイル:行) を書き換えました。」を出します。
- 暗黙の前照灯 (`Lamp "Headlight"`) は、BveShadow.user.txt の `Lamp "Headlight"{ … }` だけで書き換えられます。作者のファイルで `Lamp "Headlight"` と書くと、新しい前照灯になります。どの層にも `Type = Headlight` の灯が無いときだけ、暗黙の前照灯を使います (`Active = no` の灯も、あるものとして数えます)。
- 重ねるのは、シナリオを開いたときに 1 回だけです。

BveShadow.user.txt の例:

```
PluginHeader{
    BveShadowVersion = 1.00;
    PluginType = User;
}

Vehicle "redballoon\KEIKYU1000s_VehiclePac\*\*.txt"{
    Lamp "前照灯"{ Color = 5000; }                       // 名前で書き換え (書いた欄だけ。ここでは色だけ)
    HighBeam{ Intensity = 0.8; }                         // 前照灯を少し暗くする (明るさはビームの Intensity で決まる)
    LowBeam{ Intensity = 0.64; }
    DefineSwitch "通過標識灯"{ Initial = "点灯"; }       // 快特として走るので点けておく
    HidePanel "前照灯の光の絵"{ Active = no; }            // 見比べのため、パネルの絵を残す
    HidePanel "C-ATS の前照灯の光の絵"{ Active = no; }    // 同じ部品を隠す、同梱のプリセットの分も止める
}
Vehicle{                                                  // すべての車両 (下の注意)
    Lamp "Headlight"{ Color = led; }                      // 指定の無い車両の暗黙の前照灯
}
```

- 車両の文は、`Vehicle "パターン"{ … }` (パターンを書かなければすべての車両) の中にだけ書けます。その外に書いた `DefineSwitch` や `Lamp` は、車両には当てません (路線の段が警告を出します)。
- 前照灯 (`Type = Headlight`) の `Lamp` の `Intensity` は、灯どうしの重みです。左右対称の 2 灯で書き換えても、明るさは変わりません。前照灯を暗くするには、この例のように `HighBeam`・`LowBeam` の `Intensity` (既定はハイ 1、ロー 0.8) を書くか、すべての車両なら BveShadow.ini の `HeadlightIntensity` を使います。
- 光の絵を残すには、その部品を隠している HidePanel をすべて止めます。京急新1000 は同梱のプリセット (`Presets\C-ATS.txt`) にも当たり、プリセットの HidePanel「C-ATS の前照灯の光の絵」も同じ部品 (`hdlight*.png`) を隠すので、例では両方を止めています。どの HidePanel がどの部品を隠すかは、BveShadow.log の「HidePanel「…」(層、…) → 部品 … 個」の行で分かります。プリセットの分だけをまとめて止めるなら ini の `VehiclePanelHide = profile`、この車両の光の絵をすべて残すなら一時停止の画面の「車両の灯火の指定」で「光の絵を隠さずに使う」です。
- `Vehicle{ … }` (すべての車両) に書くと、指定もプリセットも無かった車両も、車両の指定を使う車両になります。`VehicleOrigin = auto` (既定) では、灯と自車の影の箱の前の端と中心線を `[ViewPoint]` から決めるので (6 章)、前照灯の位置が今までと変わり、一時停止の画面に「車両の灯火の指定」が出ます。前照灯の色を変えたいだけなら、ini の `HeadlightColor` か、一時停止の画面の「前照灯の色」を使います。置き方を今までどおりにしたまま書くなら、ini を `VehicleOrigin = ini` にします (指定のある車両の置き方も今までどおりになります)。
- 路線の指定の文 (`Zone`・`Structure`) も、同じ BveShadow.user.txt に書けます。路線の段はそちらだけを、車両の段は `Vehicle` ブロックだけを読みます。

---

## 12. BveShadow.ini と一時停止の画面

### 12.1 BveShadow.ini のキー

```
VehicleProfile = on        ; on: 車両の指定と同梱のプリセットを使う / user: BveShadow.user.txt の Vehicle ブロックだけ / off: 使わない (今までと同じ)
VehiclePanelHide = auto    ; auto: 指定とプリセットのとおりに運転台の光の絵を隠す / profile: 指定 (プリセットを除く) だけ / off: 隠さない
HeadlightControl = auto    ; auto: 状態の分かる車両はプラグインに合わせる (HeadlightKey は効かない) / bveshadow: いつも HeadlightKey と一時停止の画面
VehicleLamps = true        ; 急行灯・標識灯・尾灯の光
VehicleOrigin = auto       ; 灯の原点: auto / viewpoint / ini (6 章)
VehicleProfileKey = none   ; 見比べ用に車両の指定を入り切りするキー (例 Ctrl+Shift+V)
VehicleDebug = false       ; 作者向けの調査 (15.2)
HeadlightColor = auto      ; auto: 車両の指定の色、無ければ halogen
```

- `VehicleProfile = off` なら、車両の指定のファイルを探しもせず、運転台の部品にも割り込みません。今の版と同じ描き方です。
- ファイルを読むかどうかは、ini に書いた `VehicleProfile` だけで決めます (路線の `RouteProfile` と同じです)。運転中に切ったときは、そのシナリオで既に読んであれば、入れ直すとその場で効きます。
- 前照灯の色は、一時停止の画面で選んだ色、ini の `HeadlightColor` が `auto` 以外ならその色、車両の `Color`、ハロゲンの順に決めます。古い ini (`HeadlightColor = halogen`) のままで、車両の指定に前照灯の色があれば、ログに 1 回だけ「…を使うには、BveShadow.ini を HeadlightColor = auto にします」と書きます。
- ini の `HeadlightHeight`・`HeadlightSpacing`・`HeadlightAngle`・`HeadlightRange`・`OwnTrain*` は、車両の指定が書いていない所の既定と、暗黙の前照灯にだけ使います。明るさの倍率 (`HeadlightIntensity`・`LocalLightIntensity`)・影の有無 (`HeadlightShadow`)・`Headlight` の auto/on/off・`LocalLights`・`LocalLightCount` は利用者の好みで、車両のファイルには書けません。

### 12.2 一時停止の画面 (BVE Visual Tool・TS HUD) の項目

「前照灯と灯り」のまとまりに出ます。

| 項目 | 段 | 中身 |
|---|---|---|
| 前照灯 | 車両に合わせる / ハイビーム / ロービーム / 消す | 下の表 |
| 前照灯の色 | 車両に合わせる / ハロゲン / HID / LED | `HeadlightColor` の auto / halogen / hid / led |
| 急行灯・尾灯の光 | 車両に合わせる / 点ける / 消す | 「車両に合わせる」は `Lit` のとおり。「点ける」は `Lit` を見ずに点けます。「消す」は描かず、光の絵も元に戻します。この車両に、BveShadow が描くことのある急行灯か尾灯があるときだけ出ます |
| 車両の灯火の指定 | 使う / 光の絵を隠さずに使う / 使わない | `VehicleProfile` と `VehiclePanelHide` をまとめて決めます。この車両に指定 (プリセットを含む) が当たったときだけ出ます |

- 選んだ値は、今までどおり BVE を閉じるまで覚えます。設定ファイルには書き込みません。
- 車両の状態 (スイッチの値、前照灯の状態、一時停止の画面での固定、隠す部品) は設定の外に持つので、一時停止の画面の操作で設定を読み直しても消えません。

### 12.3 HeadlightKey (Ctrl+H) が効かない車両

| 状況 | ハイ・ローを決めるもの | Ctrl+H | 一時停止の画面の「前照灯」 |
|---|---|---|---|
| `HeadlightControl = bveshadow`、または車両の状態の出どころが無い・分からない | BveShadow の切り替え (今までどおり) | 効きます | ハイビーム・ロービーム・消すは今までどおりです。表示は今のビームです |
| 車両の状態が分かる | 車両 (パネルの値かキー) | **効きません** (押されたら、シナリオごとに 1 回ログに書きます) | ハイビーム・ロービームを選ぶと、そのシナリオの間だけ固定します。「車両に合わせる」で戻ります |

- 利用者が押すのは車両のキーだけです。Ctrl+H を一時的な上書きにすると、運転台の表示灯と BveShadow の光が食い違うためです。
- 車両の状態が分からないのに一時停止の画面で固定しているときは、Ctrl+H で固定のハイとローを入れ替えます。

### 12.4 元に戻し方

| したいこと | 操作 |
|---|---|
| BveShadow 全体を切る | Ctrl+S (`ToggleKey`) |
| 車両の指定をこの場で切る | 一時停止の画面の「車両の灯火の指定」で「使わない」、または `VehicleProfileKey` |
| 光の絵だけを元に戻す | 一時停止の画面の「車両の灯火の指定」で「光の絵を隠さずに使う」、または ini の `VehiclePanelHide = off` |
| プリセットの光の絵だけを元に戻す | ini の `VehiclePanelHide = profile` |
| ハイ・ローをいつも BveShadow で決める | ini の `HeadlightControl = bveshadow` |
| 急行灯・尾灯の光を消す | 一時停止の画面の「急行灯・尾灯の光」で「消す」、または ini の `VehicleLamps = false` |
| 1 つの指定だけを止める | BveShadow.user.txt に `Vehicle "…"{ HidePanel "名前"{ Active = no; } }` など |
| 車両の指定を使わない | ini の `VehicleProfile = off` |

---

## 13. RailSim II との対応

詳しい表は付録 A です。要点は次のとおりです。

- RailSim の `Headlight{ AttachObject; SourceCoord; Direction; MaxDistance; LensFlare{…} }` は、レンズフレア (照らさない光) の語です。BveShadow でも同じ意味で読みますが、v1 では描かず、情報「『Headlight』は RailSim のレンズフレアの語です (v1 では描きません)。周りを照らすには Lamp を書きます: …」と、そのまま写せる `Lamp` の 1 行をログに出します。周りを照らす光は `Lamp` で書きます。
- `TrainInfo` は `FrontLimit` だけを使います。`SourceCoord` は `FrontLimit` で前の端の座標に直します (5.4)。
- `DefineSwitch`・`Entry` は同じ意味です。`GroupCommon` は受け付けるだけです。BveShadow は値の出どころ (`Subject`・条件つきの `Entry`・`AtsKey`) を足しました。
- `If`・`ApplySwitch`・`Case`・`Default`・`Else` は、v1 では読み飛ばして警告します。BVE の自列車では、前の端の灯は `End = Front` (既定)、後ろの端の灯は `Type = Tail` と書きます。
- システムスイッチ (`"_FRONT"`・`"_CONNECT1"`・`"_CONNECT2"`・`"_NIGHT"`・`"_CABINVIEW"`) は v1 では使えません。
- `"_SHADOW"` (システムの影が効いている間は、作者の擬似的な表現を消す) の考えは、`HidePanel` そのものです。BVE のパネルは条件を判定できないので、BveShadow が消します。
- 色 `#AARRGGBB` は `Color` で書けます。

---

## 14. 知らせ

重さと知らせ先は、路線の指定と同じです。

| 重さ | ファイルの扱い | BveShadow.log | BVE の読み込みエラーの一覧 |
|---|---|---|---|
| 致命的 | そのファイルを使わない | 出す | 出す |
| 警告 | その文 (かブロック) だけ飛ばす | 出す | `VehicleDebug = true` のときだけ出す |
| 情報 | そのまま使う | 出す | 出さない |

- BveShadow.user.txt の致命的なエラーは、路線の段が一覧に出すので、車両の段ではログにだけ書きます (同じ誤りが 2 回並ばないようにするためです)。
- 走行中に車両の灯火の処理で例外が起きたら、そのシナリオでは車両の指定を止めてログに書きます。影の描画は止めません。

主な文言:

| 種類 | 文言 | 重さ |
|---|---|---|
| ファイルの頭 | PluginHeader がありません。/ 不正なバージョンです。/ RailSimVersion ではなく BveShadowVersion と書きます。/ 不正なプラグインタイプです (この場所には Vehicle を置きます)。/ Target がありません (BveShadow.Vehicles のファイルには必須です)。 | 致命的 |
| 置き場所 | Target がありません。車両ファイルのフォルダーの 1 つ上に置いたファイルには Target が必須です。このファイルを使いません。 | 警告 |
| 置き場所 | 路線の指定 (PluginType = Route) なので、車両の指定としては読みません。 | 情報 |
| 値 | 範囲 (…) は書けません。『,』が抜けていませんか。この文を飛ばします。/ 『Color』は halogen、hid、led、auto、色温度 (2500〜9000)、#RRGGBB、#AARRGGBB のどれかで書きます。/ 色温度の K は書かなくてもかまいません (6000K → 6000)。 | 警告 (K は情報) |
| ini のキー | 『HeadlightHeight』は BveShadow.ini のキーです。車両の指定では Lamp の Position (と Mirror) で書きます。/ 『HeadlightAngle』… HighBeam{} と LowBeam{} の Angle・Range で書きます。/ 『HeadlightColor』… Lamp の Color で書きます。/ 『OwnTrainNose』… Car の EyeToFront・Width・Height・Length で書きます。 | 警告 |
| RailSim | 『Headlight』は RailSim のレンズフレアの語です (v1 では描きません)。周りを照らすには Lamp を書きます: … / 『TailLimit』は BveShadow では使いません (TrainInfo では FrontLimit だけを使います)。 | 情報 |
| 予約語 | v1 では If は使えません。この If の中身は当てません。BVE の自列車では、前の端の灯は End = Front (既定)、後ろの端の灯は Type = Tail と書きます。If の外に出してください。/ v1 では SetSwitch は使えません。この文を飛ばします。 | 警告 |
| 灯 | 前照灯は合わせて 8 灯までです (Mirror の 2 灯は 2 灯と数えます)。/ Lamp「…」の高さ … m が、レール面から車体の高さ (… m) までの外です。/ Lamp「…」の SourceCoord を前の端の座標に直すための FrontLimit が分かりません (Car か TrainInfo に FrontLimit を書きます)。この灯を使いません。 | 警告 |
| 灯 | Lamp「…」は前の端の面から離れています (z = … m)。/ Lamp「…」は x = 0 (中心線の上) なので、Mirror は要りません。1 灯にします。 | 情報 |
| 状態 | 数だけの条件 (…) は HeadlightState の Subject を書いたときだけ使えます。この条件を使いません。/ 条件 (…) の DefineSwitch「…」がありません。この条件を使いません。/ ats… は ATS プラグインのパネルの値の配列 (長さ …) の外です。その番号を読む条件は、いつも偽です。 | 警告 |
| 重ね方 | … は同じ層のほかのファイル (…) にもあります。後のファイル (…) の値を使います。 | 警告 |
| 重ね方 | … (ファイル:行) を書き換えました。/ この車両には当てません: … | 情報 |
| HidePanel | HidePanel「…」はこのパネルのどの部品にも当たりません。/ HidePanel「…」は n 個の部品に当たりました。1 つの HidePanel で隠せるのは 8 個まで、かつ部品の数 (n 個) の 25% までなので、この HidePanel を使いません。/ HidePanel「…」が指す Element n (…) は Subject が … で、Subject = … と食い違います。パネルが直されて行や番号がずれたかもしれないので、隠しません。/ HidePanel「…」が当たった … に結び付く BVE の部品が見つかりません (画像が無いなど)。この節は隠せません。/ HidePanel「…」は Replaces = Marker ですが、この車両には Type = Marker の Lamp がありません。BveShadow が代わりの光を描かないので、この HidePanel を使いません。 | 警告 |
| HidePanel | HidePanel「…」は Subject だけで選んでいるので、画面の 25% 以上を覆う絵だけに絞りました (n 個)。… は残しました。/ HidePanel「…」は Line で選んでいます。この指定は何枚ものパネルの車両に当たるかもしれません。… | 情報 |

- 同梱のプリセットの HidePanel の知らせは、利用者が書いたものではないので、警告ではなく情報にします。
- 行と桁の書き方は路線の指定と同じです ([author-syntax.md](author-syntax.md) の 12.2)。

---

## 15. 作者向けの確かめ方

### 15.1 ログ

BveShadow.log には、シナリオを開くたびに次を書きます (行の頭は「車両の指定: 」です)。

- 車両ファイルと、そのパスをどこから取ったか。パネル (読んだときは見出し・文字コード・節の数・BVE の部品と結び付いた数)、ATS の入口とモジュールの並び (md5 を求めたものは頭の 12 桁)、パネルの値の配列の長さ。
- 編成の長さと視点、灯の原点の決め方 (例「前の端は目の 1.20 m 前、中心線は目の 0.80 m 右 (VehicleOrigin = auto: viewpoint)」)。
- 使ったファイルと、Target のどの欄で当たったか。BveShadow.dll の中のプリセットには「(BveShadow.dll に同梱)」と付けます。`Presets` の同じ名前のファイルで書き換えた・止めた・古い写しだったときは、その知らせ (1.1) も書きます。当てなかったプリセット (番号の意味を確かめていない版のプラグイン) があれば、その md5。
- 前照灯の状態の出どころ (例「ats45 (0 = ロー、1 = ハイ、ほか = ロー)。車両のキー ハイとロー ATS L (0 キー)」) と、HeadlightKey を使うかどうか。
- 灯ごとの 1 行 (例「Lamp「前照灯」 Headlight 2 灯: 運転士から見て右 1.05 m と左 1.05 m、高さ 3.23 m、前の端の面の 0.62 m 奥、HID (4300 K)」) と、前照灯の光り方 (ロー・ハイの角度・届く距離・光軸)。
- 正面から見た灯の並び。高さごとに 1 行で、見る人の左から右へ並べます。左右を取り違えていないかを、ここで確かめます。

```
車両の指定: 正面から見た灯の並び (見る人の左から右へ。見る人の左が、運転士から見て右 (x が +) です):
車両の指定:   高さ 3.23 m: ◎ 前照灯 x+1.05   ◎ 前照灯 x-1.05
車両の指定:   高さ 1.38 m: ○ 通過標識灯 x+0.95   ○ 通過標識灯 x-0.95
```

- HidePanel ごとの結果と、隠す部品・残した同じ Subject の部品 (例「panelA.txt:116 Element 10 DigitalNumber ats45 hdlight2.png (100%)」「残した同じ Subject の部品: panelA.txt:123 Element 11 DigitalNumber ats45 z.png (6.4%)」)、隠し方。
- パネルの節のうち、BVE の部品が見つからないもの。
- 前照灯の状態が変わるたびに 1 行 (1 秒に 1 回まで): 「12345 m: 前照灯 ロー → ハイ (車両の ats45)」。

### 15.2 VehicleDebug = true

BveShadow.ini に `VehicleDebug = true` と書くと、次のことをします。車両の指定の警告も、BVE の読み込みエラーの一覧に出します。

- **パネルの部品の表**: `<拡張>\diagnostics\vehicle\panel-<車両ファイル名>-<日時>.csv` (UTF-8、BOM 付き) を書きます。1 行が 1 つの節です。

| 列 | 中身 |
|---|---|
| `line` | 節の行の範囲 (見出しの行から中身の最後の行まで) |
| `element` | Element の番号 (`[This]` は `This`) |
| `section` | 節の名前 |
| `subject` | Subject |
| `day_image`・`night_image` | 書いたとおりの昼と夜の画像 |
| `frame_size` | 1 コマの大きさ [px] (昼と夜の大きい方。DigitalNumber は幅 × Interval) |
| `coverage` | 1 コマが `[This]` の範囲に占める割合 [%] |
| `layer`・`location` | Layer と Location |
| `bve_element` | BVE の部品と結べたか (`yes` / `no`) |
| `hidden` | 隠すなら、その時機 (`Headlight`、`Marker`、`Tail`、`Always`。プリセットの分は「(プリセット)」) |
| `hide_panel` | 当たった HidePanel (名前とファイル:行) |
| `comment` | 節の直前のコメントと、見出しの後ろのコメント (`;ハイビーム` など) |
| `candidate` | 見せかけの光の候補の印 (下) |

  - 候補は「Subject が atsN、1 コマが画面の 25% 以上、PilotLamp か DigitalNumber」の節です。画像の名前に light・beam・head・lamp を含めば理由として添えますが、名前で自動に隠すことはしません (名前に light が入っていても、スタフ灯や計器灯の絵のことがあるためです)。25% に届かないのに名前が光の絵らしいものは「名前だけ」と書きます。
- **押した ATS キーと変わったパネルの番号**: キーを押すと、そのあと 1 秒の間に変わったパネルの番号をログに書きます。

```
12345 m: 車両の指定 (VehicleDebug): ATS E (3 キー) を押しました → 1 秒以内に ats213 1 → 0、ats214 0 → 1。
```

  - 押す前から変わり続けていた番号 (時計や速度など) は省き、省いたことを添えます。
  - `HeadlightState` をパネルの値で決める指定で、そのキー (`PowerKey`・`BeamKey`) を押したのに、状態の番号が 1 秒たっても変わらなければ、「前照灯の状態の番号 (ats45) は変わりませんでした。HeadlightState の番号かキーが、この車両のプラグインと合っていないかもしれません。」と添えます。
  - 作者は実際にキーを押して、前照灯の状態の番号を調べられます。キーで追う指定が無い車両でも、VehicleDebug のときはキーの通知を受けます。
  - 急行灯・標識灯・尾灯が点いたり消えたりしたときも、1 行書きます。
- **下書き**: 指定もプリセットも当たらない車両では、`<拡張>\diagnostics\vehicle\draft-<車両ファイル名>.txt` を書きます。
  - Target (車両ファイルのパスの末尾 3 段) と、見せかけの光の候補ごとにコメントアウトした `HeadlightState` と `HidePanel` を書き、節の直前のコメントを横に写します。
  - どちらがハイかは、自動では決めません。同じプラグインでも、作者によって番号の意味が逆の例があるためです。
  - 確かめていない版の keisei.dll など、プリセットを当てなかったプラグインなら、プリセットと同じ形の `HeadlightState` と `HidePanel` もコメントアウトして書きます。
  - 下書きを `<拡張>\BveShadow.Vehicles\` に写し、確かめた行の `//` を外せば効くようになります。BVE の外へは何も送りません。
- **灯の目印**: 灯の位置に小さな十字、光軸に線 (前照灯は 5 m、急行灯・尾灯は 1 m)、前の端の面に枠と車体の中心線を、画面のいちばん上に線で描きます。前照灯は黄、急行灯・標識灯は白、尾灯は赤、枠は緑で、点いていない灯は暗い色です。直線の区間で、枠が 2 本のレールの真ん中にあるか、灯の十字が車体の正しい所にあるかを確かめるのに使います。
- **調査データ**: `capture.request` で保存する scene.txt に「車両の灯火」の節を足します。使ったファイル、前照灯の状態と何で決めたか、点いている灯の数、このフレームで描いたにじみの数、隠している部品の数と隠し方、灯の原点です。この節は VehicleDebug でなくても書きます。

### 15.3 BVE を起動せずに確かめる道具

`tools/RouteProfileCheck` の道具で、車両の指定も確かめられます (`--vehicle`)。BveShadow がシナリオを開いたときと同じ順 (識別 → ファイルを探す → Target → 重ねる → パネルを読む → HidePanel) で解き、ログと同じ文で書きます。車両のファイルは読むだけで、何も書きません。

```
BveShadow.RouteProfileCheck.exe --vehicle "G:\Documents\BveTs\Scenarios\redballoon\KEIKYU1000s_VehiclePac\Vehicle\1081_2012.txt" --extension "C:\…\BveShadow" --vehicle-out "C:\work\vehicle"
```

- `--vehicle` は何度でも書けます。車両のフォルダーと 1 つ上の `BveShadow.Vehicle.txt` と、`--extension` の `BveShadow.Vehicles` (プリセットを含む)・`BveShadow.user.txt`・`BveShadow.ini` を読みます。同梱のプリセットは道具の中にもあるので、`--extension` のフォルダーが空でも、BveShadow.dll だけを置いたときと同じに解きます。
- `--vehicle-profile <パス>` で、指定のファイルを足せます (`BveShadow.user.txt` は V4、`BveShadow.Vehicle*.txt` は V1、`Presets` フォルダーのファイルは V0、ほかは V2 として読みます)。`Presets` フォルダーのファイルは、同じ名前のプリセットの代わりになります (1.1 と同じ決まり。空のファイルならそのプリセットを止めます)。
- `--vehicle-out <フォルダー>` で、パネルの部品の表 (CSV) と、指定の無い車両の下書きを書きます。BVE の部品の一覧は無いので、CSV の `bve_element` の列は空です。
- 入口の ATS は BVE 6 と同じく `Ats64` から選びます (`--x86` で `Ats32`)。BVE の寸法 (`CarLength`・両数・`[ViewPoint]`) は読まないので、灯の原点は ini の値で書きます。

---

## 16. 例

### 16.1 京急新1000形 ステンレス車 (redballoon 氏) — C-ATS の ats45 に合わせる

同梱の `samples\BveShadow.Vehicles\redballoon_KEIKYU1000s.txt` です。`<拡張>\BveShadow.Vehicles\` に写して使います。車両の作者が同梱するなら、パックの根 (`Vehicle` と `Vehicle_M` の 1 つ上) に `BveShadow.Vehicle.txt` という名前で置けます。灯の位置は、KTKH 氏の他列車モデルから読んだ推定の値です。

```
PluginHeader{
    BveShadowVersion = 1.00;
    PluginType = Vehicle;
    PluginName = "京急新1000形 ステンレス車 (redballoon) の灯火";
}

Target{
    Vehicle = "redballoon\KEIKYU1000s_VehiclePac\Vehicle\*.txt",
              "redballoon\KEIKYU1000s_VehiclePac\Vehicle_M\*.txt";
}

Car{
    Width = 2.80;
    Height = 3.70;
}

// C-ATS は ats45 が 0 ならロー (既定)、1 ならハイ。消灯の状態は無い。
HeadlightState{
    Subject = ats45;
    Low = 0;
    High = 1;
    BeamKey = L;       // ログに「ATS L (0 キー)」と出すため
}

Lamp "前照灯"{
    Type = Headlight;
    Position = 1.05, 3.23, -0.62;
    Mirror = yes;
    Color = hid;
}

// C-ATS は通過標識灯を扱わないので、BveShadow のスイッチにする。
DefineSwitch "通過標識灯"{
    Entry = "消灯";
    Entry = "点灯";
}

Lamp "通過標識灯"{
    Type = Marker;
    Position = 0.95, 1.38, -0.35;
    Mirror = yes;
    Color = 6000;
    Lit = "通過標識灯", "点灯";
}

Lamp "尾灯"{
    Type = Tail;                    // 144 m 後ろなので、運転台の視点では描かない
    Position = 0.80, 1.38, -0.33;
    Mirror = yes;
    Color = #FF2A10;
}

// panelA.txt の 116 行目は hdlight2.png、ほかの 17 枚のパネルは hdlight.png。表示灯 z.png は当たらない。
HidePanel "前照灯の光の絵"{
    Subject = ats45;
    Image = "hdlight*.png";
}
```

通過標識灯は、一時停止の画面の「急行灯・尾灯の光」で「点ける」を選ぶか、BveShadow.user.txt に `Vehicle "redballoon\KEIKYU1000s_VehiclePac\*\*.txt"{ DefineSwitch "通過標識灯"{ Initial = "点灯"; } }` と書くと点きます (種別で決まる灯は、v1 では `Initial` か一時停止の画面で選びます)。BveShadow.user.txt の車両の文は、`Vehicle` ブロックの中にだけ書けます (11 章)。

### 16.2 阪急1000系・1300系 (FWCH 氏) — パネルで光を描いている車両

同梱の `samples\BveShadow.Vehicles\FWCH_hankyu1000_1300.txt` の要点です。

```
Target{
    Vehicle = "FWCH\hankyu1000_1300\Vehicle\*.txt",
              "HankyuTrainPack\J9\HK1000_1300\Vehicle*\*.txt";   // Vehicle、Vehicle_、Vehicle_up
}

HeadlightState{
    Low = ats103;
    High = ats106;
    Default = Off;
    ConfirmFirst = yes;    // 両方 0 が「消灯」か「まだ値を出していない」か分からないので、一度値を見てから従う
}

Lamp "前照灯"{ Type = Headlight; Position = 0.62, 1.30, -0.10; Mirror = yes; Color = halogen; }

// 画像の名前で選ぶので、行の違う何枚ものパネルに当たる。表示灯 HighBeamInd.png・LowBeamInd.png は当たらない。
HidePanel "ハイとローの光の絵"{
    Subject = ats103, ats106;
    Image = "HighBeam.png", "LowBeam.png";
}
// パネル 1 枚だけなら番号でも書けます。HankyuTrainPack にも同じ名前の Panel\1000\1000F.txt があり、31・32 番は別の部品なので、
// Panel はパックの名前から書き、Image も添えます (番号の指す部品の画像が違えば、隠さずに警告します):
// HidePanel "光の絵"{ Panel = "FWCH\hankyu1000_1300\Panel\1000\1000F.txt"; Element = 31, 32; Image = "HighBeam.png", "LowBeam.png"; }
```

プラグインのキーは文書が見つからず分かりませんが、パネルの値に合わせるので、利用者は車両のキーをそのまま押せば BveShadow の前照灯も切り替わります。

### 16.3 京急600形 (KEIHIN 氏) — プラグインがハイ・ローをキーで切り替える車両

同梱の `samples\BveShadow.Vehicles\KEIHIN_KEIKYU600.txt` の要点です。keisei.dll (NNN2 氏) は 3 キー (ATS E) で上向と下向、Shift+3 で前部標識灯の入切、Shift+8 で急行灯 NFB の入切です。Shift と一緒に押すキーは BVE のキーの通知で区別できないので、状態はパネルの値で決めます。

```
Target{ Vehicle = "KEIHIN\KEIKYU600\*.txt"; }

HeadlightState{
    Low = ats213;
    High = ats214;
    Default = Off;     // 両方 0 = 前部標識灯を切った
    BeamKey = E;
}

Lamp "前照灯"{ Type = Headlight; Position = 0.30, 3.35, -0.30; Mirror = yes; Color = halogen; }
Lamp "急行灯"{ Type = Marker; Position = 0.95, 1.55, -0.30; Mirror = yes; Color = 5500; Lit = ats224; }
Lamp "尾灯"{ Type = Tail; Position = 0.95, 1.55, -0.30; Mirror = yes; Color = #FF2A10; }

// 夜の絵の lb.png・hb.png だけに当たる。352 行目の表示灯 hb_.png は当たらない。
HidePanel "前照灯の光 (夜の絵)"{
    Subject = ats213, ats214;
    Image = "panel\misc\lb.png", "panel\misc\hb.png";
}
```

この車両は同梱のプリセット (keisei.txt) にも当たります。プリセットの `HeadlightState` を見本が書き換えるので、`ConfirmFirst` はプリセットの既定 (yes) のままです。

### 16.4 キーしか手がかりが無い車両 (jnr_locopack 氏の電気機関車)

プラグインが前照灯の状態をパネルに出していない車両の例です。文書の「D2 = 前照灯」「D3 = ハイビーム (前照灯が点いている時のみ動作)」に合わせます。

```
Target{ Vehicle = "jnr_locopack\vehicle\16_*.txt"; }
HeadlightState{
    PowerKey = D;      // 押すたびに点灯と消灯
    BeamKey = E;       // 点いている間だけ、押すたびにハイとロー
    Initial = Off;
}
Lamp "前照灯"{ Type = Headlight; Position = 0, 3.40, -0.20; Color = halogen; }   // 屋根の上の 1 灯 (例)
```

駅ジャンプのあとは `Initial` から数え直します。プラグインがジャンプで状態を戻さないと、BveShadow とずれることがあります。そのときは一時停止の画面の「前照灯」で合わせ直します。

### 16.5 RailSim の車両から写す

RailSim の `Train2.txt` の `TrainInfo` と `Headlight` を貼ると、ログに `Lamp` の形が出ます。

```
TrainInfo{ FrontLimit = 10.3; TailLimit = -10.3; }
Headlight{ SourceCoord = (0.85, 1.2, 9.97); Direction = (0, 0, 1); }
```

ログ:

```
情報: 『TailLimit』は BveShadow では使いません (TrainInfo では FrontLimit だけを使います)。
情報: 『Headlight』は RailSim のレンズフレアの語です (v1 では描きません)。周りを照らすには Lamp を書きます: Lamp "前照灯"{ Type = Headlight; SourceCoord = (0.85, 1.2, 9.97); }
```

`SourceCoord` の z は `FrontLimit` (10.3) を引いて −0.33 m (前の端の面の 0.33 m 奥) になります。

RailSim は灯ごとに `Headlight` を書き、`Mirror` がありません。何個も貼ると、前を向いたものは `Lamp "前照灯"`、`Lamp "前照灯 2"` … と名前を変えた行が出ます (同じ名前で写すと、後の灯の位置で書き換えて 1 灯になるためです)。先に書いた `Headlight` と左右対称なら、その `Lamp` に `Mirror = yes;` を足せば済むことも添えます。後ろを向いたもの (`Direction` の z が負) は、前照灯の行を出しません。尾灯なら `Type = Tail` の `Lamp` を、後ろの端から外を向いて見た `Position` で書きます。

---

## 17. BVE の画面で確かめること

次の点は、BVE を動かして決めます。外れたときの逃げ道も書いておきます。

| 確かめること | 外れたときの逃げ道 |
|---|---|
| `[ViewPoint]` の Z が前の端から前向きに測った値で、X が中心線から目までの左右か | ini の `VehicleOrigin = ini` (今までと同じ置き方)。符号が逆なら本体を直します |
| 運転台の部品の描画への割り込みで、隠した部品だけが消えるか (Needle と DigitalNumber でも) | 割り込めなければ、運転台を描く間だけ部品の一覧から抜く方法に自動で替えます (10.5 の 7) |
| `[This]` が Subject = true の部品として一覧に入るか、画像の無い節を BVE が落とすか | 組で比べるので番号はずれません。CSV の `bve_element` に出ます |
| 押しっぱなしで BVE のキーの通知が繰り返し来るか / Shift+3 で ATS E が通知されるか | 押し始めだけを数えるので、どちらでも動きます。Shift と一緒に押すキーはパネルの値で書きます |
| DetailManager の車両で、パネルの値の配列が 256 より長いか | ログに配列の長さを出します |
| 急行灯・尾灯のにじみの既定 (6 m・4 m) が運転台から見えるか | `Range`・`Intensity` の既定を見直します |
| 4 灯の前照灯を 2 灯にまとめた見え方 | 必要なら群を分けます |
| プラグインが駅ジャンプで状態を戻すか (キーで追う車両) | 一時停止の画面で合わせ直します |
| F5 で読み直したときと、車両の候補を何個も書いたシナリオで、実際に読み込んだ車両を受け取れるか | 受け取れなければ、シナリオの `Vehicle =` で選ばれた車両ファイルを自分で読みます (ログの車両の行が「(車両ファイルを読んで)」になります) |
| BVE のキーの通知とレバーサーの通知を受けられるか | 受けられなければ、キーで数える値は `Initial` のまま、`Reverser` の条件はいつも偽です (ログに出ます) |
| ATS プラグインの無い車両で、パネルの値が「分からない」になるか | 分からない間は、BveShadow の切り替えで描きます |
| 運転台を描く間だけ部品の一覧から抜く方法 (割り込めないときの予備) で、部品が元の順に戻るか | 戻らなければ、隠すのをやめます |
| 一時停止中も、隠す部品の切り替えが運転台の描画より先に来るか | — |
| DigitalNumber の 1 コマが「幅 × Interval」か (`Coverage` の分母) | `Coverage` の求め方を直します。`Coverage = 0;` と書けば絞りません |
| 京急600 の ats224 (急行灯の NFB) と、急行灯が実際に点いているか | 見本の番号を書き直します |
| 外からの視点 (視点を切り替えたとき) での灯の位置 | v1 は運転士の目から測って置くので、外からの視点では灯の光がずれます (今までの前照灯と同じです) |
| 重さ (`VehicleProfile` の on と off) | — |

---

## 付録 A. RailSim II との対応

| RailSim II | この仕様 | 違い |
|---|---|---|
| `PluginHeader`、`PluginName`、`PluginAuthor`、`Description` | 同じ | `PluginType = Vehicle`、`BveShadowVersion` |
| `RailSimVersion` | 使わない | `BveShadowVersion` と書きます (書くと致命的なエラー) |
| `TrainInfo{ FrontLimit; TailLimit; … }` | `TrainInfo` (FrontLimit だけ) と `Car` | ほかの欄は情報を出して飛ばします |
| `Headlight{ AttachObject; SourceCoord; Direction; MaxDistance; LensFlare }` | 同じ意味 (フレア) で読み、知らせるだけ | 照らす光は `Lamp`。v1 ではフレアを描きません |
| `SourceCoord`・`Direction`・`(x, y, z)` | `Lamp` で使える | `FrontLimit` で前の端の座標に直します |
| 座標の軸 (+x 右、+y 上、+z 前) | 同じ | 原点は車体の中心ではなく、先頭車の前の端の面・中心線・レール面です (`Position`) |
| `DefineSwitch`・`Entry`・`GroupCommon` | 同じ (`GroupCommon` は受け付けるだけ) | 値の出どころ (`Subject`、条件つきの `Entry`、`AtsKey`) を足しました |
| `If`・`Else`・`ApplySwitch`・`Case`・`Default` | v1 は読み飛ばして警告 | — |
| `"_FRONT"`・`"_CONNECT1"`・`"_CONNECT2"` | v1 は `End` | BVE の自列車は、前の端が必ず運転台です |
| `"_SHADOW"`・`"_ENVMAP"` (システムの機能が効いている間は、作者の擬似的な表現を消す) | `HidePanel` の考え方 | BVE のパネルは条件を判定できないので、BveShadow が消します |
| 色 `#AARRGGBB` | `Color` (`#RRGGBB`・色温度・halogen/hid/led も) | — |
| 識別子の大文字と小文字 | 区別しない | RailSim は区別します |
| 文字列の `\"` | エスケープは無い | `"` は書けません |
| — (照らす光・急行灯・尾灯の区別が無い) | `Lamp` の `Type` | BveShadow 独自 |
| — (キーの割り当てが無い) | `HeadlightState`・`AtsKey` | BveShadow 独自 |

---

## 付録 B. 調べた車両データ

`G:\Documents\BveTs\Scenarios` の車両データを読むだけで調べました (2026 年 10 月)。前照灯らしい大きな半透明の重ね絵を持つパネルは、画像の名前と大きさで拾うと、およそ 539 ファイル・29 作者のフォルダーにありました。

光の絵の 5 つの型:

| 型 | 中身 | 例 |
|---|---|---|
| (A) DigitalNumber 1 個で 2 コマ | コマ 0 = ロー、コマ 1 = ハイ。消灯のコマが無いので、昼もうっすら出ます | C-ATS の ats45 を使う京急・都営・京成系 (redballoon 氏、vvvf_vvvf 氏、Sakaguchi 氏、なっぱ 氏) |
| (B) PilotLamp 2 個を別の番号で出し分け | ロー用とハイ用の絵 | keisei.dll の ats213・ats214、FWCH 阪急の ats103・ats106、Headlamp.dll の ats125・ats126、KarasumaATC の ats200・ats201 |
| (C) タイルに分けた絵 | 1 枚に収まらない光の絵を 2〜4 枚に分けて並べる | shallowf 氏の 221 系 (4 枚)、kiihioki 氏の 223 系 (2 枚)。1 枚が画面の 25% に届かないことがあるので、`Subject + Image` で書きます |
| (D) 夜だけ出す | 昼の絵を透明な小さい絵にして、夜の絵に光を描く | KEIHIN 氏の京急600、相鉄20000 |
| (E) 光源のにじみだけ | 灯の周りの輪だけを描く | 東京メトロ16000 (L16 氏) の白い輪 (前照灯) と赤い輪 (尾灯)、相鉄21000 (δ 氏) の標識灯 |

気を付けること:

- 同じ Subject で、表示灯やスイッチの絵も出しているのが普通です (redballoon 氏の ats45 = 光の絵と表示灯 z.png、Sakaguchi 氏の京急800 の ats45 = スイッチの絵)。Subject だけで消すと壊れるので、自動で 25% 以上に絞ります (10.2)。
- 名前に light が入っていても、光の絵ではないものがあります (スタフ灯の照り返し、マイクの絵、計器灯)。名前で自動に隠すことはしません。

プラグインごとの番号とキー:

| プラグイン | 主な車両 | キー | 状態を出す番号 |
|---|---|---|---|
| C-ATS `C_ATS.dll` (ゆにこん氏) | redballoon 氏の京急、vvvf_vvvf 氏の都営5300・京成3000、Sakaguchi 氏の京急2000 | L (0 キー) | ats45: 0 = ロー (既定)、1 = ハイ。消灯なし |
| 京成型 `keisei.dll` (NNN2 氏) | jus 氏の都営5500、napper_napalm 氏の京成3600、KEIHIN 氏の京急600・1500 | E (3 キー) = 減光、Shift+3 = 前部標識灯、Shift+8 = 急行灯 | ats213 = 下向、ats214 = 上向、ats224 = 急行灯 NFB |
| `Headlamp.dll` (GeneralAtsPlugin 系) | Rock_On 氏の 103 系、shallowf 氏の 221 系、kiihioki 氏の 223 系 | 不明 | ats125・ats126 (どちらがハイかは作者でずれます) |
| FWCH `Other.dll` | FWCH 氏・HankyuTrainPack の阪急1000・1300 | 不明 | ats103 = ロー、ats106 = ハイ |
| 多目的スイッチプラグイン `SoundKey.dll` | 相鉄20000 ほか | ini で決める (例 J = 8 キー) | ini で決める (例 ats209) |
| Usao メトロ総合プラグイン | 相鉄20000 ATC 版、東京メトロ16000 ほか | マスコンキー右回し (東急キー時) | ats18 = ハイビーム |
| jnr_locopack のプラグイン | jnr_locopack 氏の電気機関車 | D (2 キー) = 前照灯、E (3 キー) = ハイビーム | 確かめていません |

---

## 付録 C. プリセットに入れたビルドと入れなかったもの

プリセットに入れるのは、番号の意味を確かめたビルドの、前照灯の状態と隠す候補の決まりだけです。灯の位置は車両ごとに違うので入れません (書かなければ、BveShadow.ini の 2 灯のままです)。

- 2 つのプリセットは BveShadow.dll に入っています。配布物の `samples\BveShadow.Vehicles\Presets\` に同じ中身のファイルがあります。
- 書き換えるときは、そのファイルを `<拡張>\BveShadow.Vehicles\Presets\` に同じ名前で写して直します。止めるときは、同じ名前の空のファイルを置きます (1.1)。
- 前の版の配布物で `Presets` に入れたファイルを書き換えずに残していれば、BveShadow.dll の中の新しいほうを使います。
- 本体のプリセットを直したときは、その中身の値 (`BuiltInPresets` の表) も足します。足し忘れると単体試験が失敗します。

`Presets\C-ATS.txt` (C-ATS、ゆにこん氏):

```
Target{ AtsModule = "C_ATS.dll"; AtsModuleHash = "e1d0a625973f", "f0970f5dab5c"; }
HeadlightState{ Subject = ats45; Low = 0; High = 1; BeamKey = L; }
HidePanel "C-ATS の前照灯の光の絵"{ Subject = ats45; Kind = DigitalNumber, PilotLamp; Coverage = 25; }
```

- ats45 は 0 がロー (既定)、1 がハイで、消灯の状態はありません。3 作者・5 つの readme が一致します。
- md5 は 2 つのビルドです (`e1d0a625973f` が 19 か所、`f0970f5dab5c` が 2 か所)。名前の違う `C_ATS_.dll` は別のファイルなので入れません。

`Presets\keisei.txt` (京成型 keisei.dll、NNN2 氏):

```
Target{ AtsModule = "keisei.dll"; AtsModuleHash = "caaa35d9e70c", "3c713d1e59d2", "3586bc398ef2", "43739da38250", "11e7693c6581"; }
HeadlightState{ Low = ats213; High = ats214; Default = Off; BeamKey = E; }
HidePanel "keisei.dll の前照灯の光の絵"{ Subject = ats213, ats214; Kind = PilotLamp, DigitalNumber; Coverage = 25; }
```

| md5 の頭 | 使っている車両 |
|---|---|
| `caaa35d9e70c` | jus 氏の都営5500 |
| `3c713d1e59d2`、`3586bc398ef2` | napper_napalm 氏の京成3600 (4 両と 8 両) |
| `43739da38250` | KEIHIN 氏の京急600・京急1500 |
| `11e7693c6581` | saha 氏の京急1000 (旧) |

- 確かめていないビルド (`8903068f3966`、`1b01cbd71c87`、`2d7275ab068b`、`bfa818ebdf7c`、x64 の `47b87923ea79`・`f3a62f21e0bf`) には当てません。当たらなかったときは、ログに「プリセット keisei.txt は当てません。keisei.dll (md5 …) は、プリセットで番号の意味を確かめたビルドではありません。」と書き、VehicleDebug なら下書きにプリセットと同じ形を書きます。
- プリセットの `ConfirmFirst` は既定の yes です。C-ATS は 0 がローなので待たずに合わせ、keisei.dll は上向か下向の値を一度読むまで BveShadow の切り替えで描きます。

入れなかったもの:

| プラグイン | 入れない理由 |
|---|---|
| `Headlamp.dll` (GeneralAtsPlugin 系) | 作者によって ats125・ats126 の意味が逆です |
| `ats.dll` | 同じ名前で、別々のプラグインが多くあります (219 両) |
| `SoundKey.dll` | 汎用のスイッチで、番号とキーが ini で変わります。前照灯に使っているとは限りません |
| FWCH `Other.dll`、KarasumaATC、`Headlights.dll`、AtsPT5 | 1 作者・数両でしか確かめていません。車両ごとの指定 (V2) の見本にします |
