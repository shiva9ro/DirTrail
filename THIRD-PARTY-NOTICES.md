# Third-party information

DirTrail本体のコード・資料は、別途の表示があるものを除き[MIT](LICENSE)です。依存製品のライセンスをMITへ変更するものではありません。

## Windows / .NET
WinUI 3とWindows App SDKを利用します。復元したMicrosoft.WindowsAppSDK 2.5.1の配布条件と第三者表示を原文のまま保管しています。

- [Microsoft Windows App SDK license](licenses/windows-app-sdk-2.5.1/license.txt)
- [Microsoft Windows App SDK third-party notices](licenses/windows-app-sdk-2.5.1/NOTICE.txt)
- [復元パッケージの一覧](docs/development/dependency-licenses.md)

SDKリポジトリのソースライセンスと、NuGet配布物の利用条件は区別してください。上記2文書だけで全依存物の表示が完結するという意味ではありません。.NETランタイムや依存DLLを含む配布物では、実際に収録した各コンポーネントのライセンス・通知を維持してください。

## 参考実装
以下のローカルソースをUI・Windows連携・操作設計の参考にしています。参照したことと、ソースを転載したことは区別しています。

| プロジェクト | 確認した条件 | 備考 |
|---|---|---|
| Files | MIT / MPL-2.0（ファイル別） | MainPage.xamlはMIT、ShellPanesPage.xamlはMPL-2.0 |
| EdenExplorer | MIT、2026 Matthew Tucciarone | ローカルLICENSE確認 |
| Waydir | MIT、2026 Mikołaj Badyl | ローカルLICENSE確認 |

Filesフォークと共通のD&D処理3ファイルには、フォーク側で2026 shiva9ro / MITの表示があります。共通の計測コードはDirTrailとFilesに追加した比較用コードです。今回の比較と履歴確認は[調査記録](docs/development/license-audit.md)に記載しています。

### 参考実装のライセンス原文
- [Waydir MIT / Copyright (c) 2026 Mikołaj Badyl](licenses/waydir/LICENSE)
- [EdenExplorer MIT / Copyright (c) 2026 Matthew Tucciarone](licenses/edenexplorer/LICENSE)
- [Files MIT / Copyright (c) 2018 - present Files Community](licenses/files-mit/LICENSE)

特にServices/MultiRenamePlan.csのトークン仕様・展開は、Waydirのmulti_rename_dialog.dartの_applyFindReplace / _expandTokensを参考にしています。独自のタイムアウト・衝突検証を加えています。MTP・D&D・プレビューの具体的な共通点と相違点は[追加照合記録](docs/development/license-audit.md)を参照してください。FilesのMPL対象ファイルに、このMIT本文を適用するものではありません。

## 外部ツール
現在のソースツリーには以下の実行ファイルを同梱していません。利用者が用意したツールを別プロセスとして呼び出します。

- [ripgrep](https://github.com/BurntSushi/ripgrep): MIT OR Unlicense。
- [Office Oxide](https://github.com/yfedoseev/office_oxide): ローカルのoffice_oxide / office_oxide_cli 0.1.15はMIT OR Apache-2.0。
- [zoxide](https://github.com/ajeetdsouza/zoxide/blob/main/LICENSE): MIT。独自修正版を配布する場合は、その変更・依存物も確認する。
- pdftotext: 採用する配布元・版に従う。Poppler版を同梱する際は、本体・依存DLL・データの条件と対応ソースの提供方法を別途確認する。再配布確認は未完了。

外部プロセスであることだけを理由に、ツール自体の再配布条件を免除されたとは扱いません。

## アプリアイコン
青いフォルダーアイコンは、2026-10-26に作者がAI生成素材であると確認したユーザー提供画像です。Assets内のアプリアイコン群は2026-10-19の同一コミットで追加・更新されています。本プロジェクト側が許諾できる範囲でMITの対象とします。生成サービスや素材入力の利用条件を独立に検証したものではありません。
