# 開発のメモ

BveShadow を作る途中で書いた計画と設計と作業の記録を、そのまま残しています。どれも作業用のメモで、利用者向けの説明ではありません。いまの動きは [README](../../README.md) と [author-syntax.md](../author-syntax.md)・[vehicle-syntax.md](../vehicle-syntax.md) が正です。

| ファイル | 書いた時期 | 中身 |
| --- | --- | --- |
| [plan.md](plan.md) | 2026年11月2日 | 0.1.9 に向けた作業の計画 (英語)。夕方の暗さ、太陽の向き、DLL だけで動かす作り、枝の統合、文書と配布の手順 |
| [sun-direction.md](sun-direction.md) | 2026年11月上旬 | 太陽の向きを地図に合わせる設計 (英語)。線路の向きの求め方、`Sun{ }` の構文、路線の光から北を推定する方法 |
| [results-cloud.md](results-cloud.md) | 2026年11月11日 | Windows の PC が使えない間に、Linux で進めた手順 N1〜N5 の記録 |

- メモの中のコミットの番号は、公開した履歴の番号に直しています。`results-cloud.md` の N1〜N5 の節は、公開していない作業ブランチでの記録なので、番号の代わりに「N1 の版」のように書いています。同じ変更は、のちに `main` に入れ直しました。
- メモの中の PC のフォルダーの名前は `user` に置き換えています。
- `sun-direction.md` の 1 章の BVE の内部の型の名前は、BveEX が公開している型の対応表 (BveTypes) に載っている名前です。
