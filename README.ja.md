# DirTrail

[English](README.md) | 日本語

Windows向けのファイルマネージャーです。左右独立のタブを持つ2ペイン表示と1ペイン表示を切り替え、ローカル・ネットワーク・スマートフォンのファイルを扱います。

ソースコードは GitHub で公開しています。環境や接続先によって未検証の動作があります。

## 開発について

DirTrailはshiva9roとOpenAI Codexの共同制作です。要件検討・設計・コード実装・実機検証を重ねて開発しています。

## 主な機能

- 1／2ペイン切り替え、左右独立のタブ、戻る・進む、フォルダーツリー
- コピー・移動・削除・取り消し／やり直し、Explorerとのドラッグ＆ドロップ
- お気に入り、訪問履歴、`z`・`zi` でのフォルダー移動、PowerShell との履歴共有
- 詳細・アイコン表示、画像のサムネイル、選択に追従するプレビュー欄
- ファイル名検索、Office・PDF・テキストの内容検索、正規表現、結果のCSV出力
- 一括名前変更、ゴミ箱、Windowsの右クリック拡張
- MTP接続のスマートフォンの閲覧・転送・ファイル起動

## はじめに

- [導入・基本操作](docs/user/getting-started.ja.md)
- [検索と履歴からの移動](docs/user/search.ja.md)
- [現在の制限・注意点](docs/user/limitations.ja.md)
- [プライバシーポリシー / Privacy Policy](PRIVACY.ja.md)
- [ビルド・テスト](docs/development/getting-started.ja.md)
- [資料一覧](docs/README.ja.md)

[Microsoft Store](https://apps.microsoft.com/detail/9MTLZMWHRD5M) から DirTrail をインストールできます。

## 動作環境・制限

Windows専用、C# / .NET 11 / WinUI 3で開発しています。配布用MSIXBundleはx64・ARM64を対象とします。プロジェクトのWindows最小バージョン指定は全環境での動作保証ではありません。

配布版には、Office・PDFの内容検索に使うOfficeOxide・PdfOxideと、TXT・CSVなどの内容検索に使うripgrepが含まれます。名前の検索は.NET標準APIでフォルダーを列挙して照合し、Windows Searchのインデックスは使いません。

スマートフォンはロック解除とファイル転送の許可が必要です。MTPはドライブ文字付きのファイルシステムとは異なり、端末・ドライバーにより速度や対応操作が異なります。Officeプレビューは文字表示で、文書のレイアウトを再現しません。

## 不具合の報告

アプリのバージョン、Windowsのバージョン、x64／ARM64、操作手順、ローカル／UNC／MTPのどこで起きたかを添えてください。ログにはファイル名やパスが含まれるため、公開前に個人情報・組織名・共有先を確認してください。

## ライセンス

本体は[MIT License](LICENSE)です。依存製品・外部ツールの条件は[第三者情報](THIRD-PARTY-NOTICES.ja.md)を参照してください。
