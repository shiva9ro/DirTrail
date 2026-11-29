# 資料一覧

[English](README.md) | 日本語

公開用資料は現在の実装に合わせて整理中です。

## 利用者向け

- [導入・基本操作](user/getting-started.ja.md)
- [検索と履歴からの移動](user/search.ja.md)
- [現在の制限・注意点](user/limitations.ja.md)

利用者向けの Markdown を更新したら、PowerShell 7 と Pandoc を用意し、リポジトリのルートで `./scripts/Build-Manual.ps1` を実行します。生成した `Assets/DirTrail-Manual.html` は、Markdown の変更と一緒に管理します。アプリのビルドは生成済み HTML を同梱します。

## 開発・配布

- [ビルド・テスト](development/getting-started.ja.md)
- [公開前テスト・実機チェックリスト](development/release-testing.ja.md)
- [配布ビルド](development/distribution.ja.md)
- [速度比較の測定手順](development/speed-comparison.ja.md)
- [検索の実装と診断](development/search-diagnostics.ja.md)

## 技術記事

- [UAC無効環境のD&D](development/drag-drop-uac.ja.md)（公開用に再構成予定）

過去の設計案・調査ログ・作業記録は内部保管に移しました。
