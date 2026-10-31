マップごとの駅の表 (CSV、UTF-8) を置きます。ZoneResolverTests と ZoneOverlayTests がこれを読み、仕様 14.2.4 の範囲と比べます。
1 行に 1 駅で、列は「駅名, 距離程 [m], 通過 (true / false)」です。並びはマップに書いた順です。# で始まる行は出典の説明で、読みません。
ファイル名はマップの名前にそろえます (例: KTKH_810H_Map.csv、Toei_1388K_Map.csv)。KTKH は ★nanakuro_KTKH★ (nanakuro\KTKH)、Toei は 都営浅草線・京急本線 です。

表は、マップの Station[…].Put を書いた所の距離程 (Include したファイルも読む) と、Station.Load の停車場リストの 2 列目 (駅名)・3 列目 (到着時刻が p なら通過) を、
路線のファイルを読むだけの道具で写したものです。駅名は停車場リストのまま (「押上(A20)」「泉岳寺引上げ線」など) にしてあります。
tools/RouteProfileCheck の --emit-fixtures で書き直せます。いまの 17 個は、次の出力とバイト単位で同じです。
  BveShadow.RouteProfileCheck.exe --scenarios "G:\Documents\BveTs\Scenarios" --map "G:\Documents\BveTs\Scenarios\nanakuro\KTKH\*_Map*.txt"
    --map "G:\Documents\BveTs\Scenarios\都営浅草線・京急本線\*_Map*.txt" --profile KTKH_浅草線.txt
    --filter "nanakuro\KTKH\*.txt" --filter "都営浅草線・京急本線\*.txt" --emit-fixtures <フォルダー> --fixture-prefix 都営浅草線・京急本線=Toei
