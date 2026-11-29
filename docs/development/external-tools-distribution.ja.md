# 外部ツールの配布方針（調査：2026-11-01）

[English](external-tools-distribution.md) | 日本語

> 2026-11-01 時点の調査記録です。現行の同梱方式は [配布手順](distribution.ja.md)、`z`・`zi` と履歴共有の設定は [利用者ガイド](../user/search.ja.md) を参照してください。

調査時点では、ツールを利用者用のフォルダーに展開する方式を検討していた。
PopplerはEXEだけでなく付属DLL・データを維持する。WindowsAppsへは配置しない。

## 同梱する場合

- ripgrep: MIT / Unlicense。ライセンスと著作権表示を保持し、配布バイナリの依存物も確認する。
  https://github.com/BurntSushi/ripgrep/blob/master/COPYING
- Office Oxide: MIT / Apache-2.0。使用版・依存物の通知を保持する。製品名を自作品の名前として流用しない。
  https://github.com/yfedoseev/office_oxide/blob/main/LICENSE-MIT
- zoxide: MIT。改変版の再配布は可能。著作権・ライセンス表示を保持する。
  https://github.com/ajeetdsouza/zoxide/blob/main/LICENSE
- Poppler: GPL系の条件に従い、配布版に対応するソースの提供方法と同梱DLLの条件を確認する。
  今回は公式GitLabのCOPYING取得がアクセス拒否となったため、配布する実バージョンの最終監査は未完了。
  EXEを別プロセス起動する設計を維持し、同梱しただけで本体のライセンスがどうなるかを一律に断定しない。
  https://poppler.freedesktop.org/

同梱作業自体より、x64/ARM64別の配布物、更新追従、ソース・通知の管理が負担になる。
初回公開は公式配布先から取得してToolsへ展開する方式を推奨する。自動取得を追加するなら、取得先・版・ハッシュを固定し、実行前に利用者へ提示する。

## UNC対応zoxide

公開PR #1277は調査時点のページではOpen。通常版と修正版を混同しない。
https://github.com/ajeetdsouza/zoxide/pull/1277

推奨は別forkに修正を保持し、上流コミット・PRコミット・ビルド手順・ライセンス・SHA-256を添えてx64/ARM64のReleaseを作ること。
fork公開自体がMITの必須条件ではないが、出所と再現性を利用者に説明しやすくなる。
今回はfork作成・公開・バイナリ配布は行っていない。
