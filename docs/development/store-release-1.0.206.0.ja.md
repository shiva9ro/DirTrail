# Store 向け検証ビルド 1.0.206.0

[English](store-release-1.0.206.0.md) | 日本語

| 項目 | 値 |
|---|---|
| ファイル | `DirTrail-Store-1.0.206.0-unsigned.msixbundle` |
| 生成先 | `artifacts/DirTrail-Store-1.0.206.0-20261122-210017-3846ec/release` |
| SHA-256 | `A49799D3120E400D969E9546C8203FA9EC0DBC902263F25F1D1D9F2B9BD1114E` |
| パッケージ名 | `shiva9ro.DirTrail` |
| アーキテクチャ | ARM64、x64 |

既存の Bundle は、開発者が当時のソースから生成したことを確認済み。対応するコミットは `70cb731`、タグは `store-1.0.206.0`。初回公開は `1.0.0` とし、マニュアルと試験記録を整備して公開するソースを確定した後に、パッケージバージョン `1.0.0.0` の Bundle を新たに生成する。

## 確認結果

- Bundle を展開し、ARM64・x64 の両方で本体、Explorer 拡張、ripgrep、Office/PDF 検索用 DLL のアーキテクチャを確認した。
- ソースの Release ビルドは ARM64・x64 とも警告・エラーなし。操作キュー、コピー・競合、全文検索の個別テストは通過した。
- xUnit 全体は VSTest が testhost に接続できず中止した。確定したソースで再実行し、結果を保存する。

## 初回提出版で確認すること

- [実機試験表](../../tests/release-cases.csv) に、起動、Explorer との双方向ドラッグ＆ドロップ、コピー・移動・削除と中断時の整合性を記録する。既定ファイラーを有効にした場合は、設定をオフにしたときとアンインストール後にフォルダーの起動設定が復元されることも確認する。
- Partner Center で製品 ID、バージョン、プライバシーポリシー URL を確認する。審査メモに、既定ファイラーを有効にする操作、書き換える `HKCU\Software\Classes\Directory\shell`、無効化とアンインストール後の復元手順を記載する。
