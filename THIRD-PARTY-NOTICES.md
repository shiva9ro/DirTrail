# Third-party information

日本語 · [English](THIRD-PARTY-NOTICES.en.md)

DirTrail本体のコード・資料は、別途の表示があるものを除き[MIT](LICENSE)です。依存製品のライセンスをMITへ変更するものではありません。

## Windows / .NET
WinUI 3とWindows App SDKを利用します。配布物にMicrosoft.WindowsAppSDK 2.5.1の配布条件と第三者表示を原文のまま収録しています。

- [Microsoft Windows App SDK license](licenses/windows-app-sdk-2.5.1/license.txt)
- [Microsoft Windows App SDK third-party notices](licenses/windows-app-sdk-2.5.1/NOTICE.txt)
- WebView2 SDK 1.0.3719.77の [ライセンス](licenses/webview2-1.0.3719.77/LICENSE.txt) と [第三者表示](licenses/webview2-1.0.3719.77/NOTICE.txt)
- System.Numerics.Tensors 9.0.0の [ライセンス](licenses/system-numerics-tensors-9.0.0/LICENSE.TXT) と [第三者表示](licenses/system-numerics-tensors-9.0.0/THIRD-PARTY-NOTICES.TXT)

.NETランタイムをアプリ本体に同梱する配布物には、同梱版のランタイムパックから `LICENSE.TXT` と `THIRD-PARTY-NOTICES.TXT` を `licenses/dotnet-runtime/` に収録します。


SDKリポジトリのソースライセンスと、NuGet配布物の利用条件は区別してください。上記2文書だけで全依存物の表示が完結するという意味ではありません。.NETランタイムや依存DLLを含む配布物では、実際に収録した各コンポーネントのライセンス・通知を維持してください。

## 参考実装
以下のプロジェクトをUI・Windows連携・操作設計の参考にしています。参照したことと、ソースを転載したことは区別しています。

| プロジェクト | 確認した条件 | 備考 |
|---|---|---|
| Files | MIT / MPL-2.0（ファイル別） | MainPage.xamlはMIT、ShellPanesPage.xamlはMPL-2.0 |
| EdenExplorer | MIT、2026 Matthew Tucciarone | MITライセンス確認 |
| Waydir | MIT、2026 Mikołaj Badyl | MITライセンス確認 |

Filesフォークと共通のD&D処理3ファイルには、フォーク側で2026 shiva9ro / MITの表示があります。共通の計測コードはDirTrailとFilesに追加した比較用コードです。

### 参考実装のライセンス原文
- [Waydir MIT / Copyright (c) 2026 Mikołaj Badyl](licenses/waydir/LICENSE)
- [EdenExplorer MIT / Copyright (c) 2026 Matthew Tucciarone](licenses/edenexplorer/LICENSE)
- [Files MIT / Copyright (c) 2018 - present Files Community](licenses/files-mit/LICENSE)

特にServices/MultiRenamePlan.csのトークン仕様・展開は、Waydirのmulti_rename_dialog.dartの_applyFindReplace / _expandTokensを参考にしています。独自のタイムアウト・衝突検証を加えています。FilesのMPL対象ファイルに、このMIT本文を適用するものではありません。

## Office・PDF検索用ライブラリ

| NuGet | 同梱ネイティブDLL | ライセンスと通知 |
|---|---|---|
| [OfficeOxide 0.1.15](https://www.nuget.org/packages/OfficeOxide/0.1.15) | `office_oxide.dll` | [MIT](licenses/office-oxide/LICENSE-MIT) / [Apache-2.0](licenses/office-oxide/LICENSE-APACHE) / [NOTICE](licenses/office-oxide/NOTICE) |
| [PdfOxide 0.3.78](https://www.nuget.org/packages/PdfOxide/0.3.78) | `pdf_oxide.dll` | [MIT](licenses/pdf-oxide/LICENSE-MIT) / [Apache-2.0](licenses/pdf-oxide/LICENSE-APACHE) / [NOTICE](licenses/pdf-oxide/NOTICE) |

ライセンス文とNOTICEはNuGetのリポジトリーコミットに対応する公式crateから収録しています。ネイティブDLL内の第三者コンポーネントは各上流の依存関係を参照してください。NuGetパッケージにはDLLごとの依存コンポーネント一覧（SBOM）は含まれていません。

PdfOxideのWindows x64・ARM64 DLLに埋め込まれているDejaVu Sans / DejaVu Sans Boldの[ライセンス](licenses/pdf-oxide/LICENSE-DejaVu)も収録しています。

## コピー用ライブラリ

- [RoboSharp 1.6.3](https://www.nuget.org/packages/RoboSharp/1.6.3) の [MITライセンス](licenses/robosharp/LICENSE-MIT)
- 推移依存の [Microsoft.Management.Infrastructure 3.0.0](https://www.nuget.org/packages/Microsoft.Management.Infrastructure/3.0.0) の [ライセンス](licenses/robosharp/LICENSE-Microsoft.Management.Infrastructure)

## 外部ツール
Store提出版にはripgrepとzoxideの実行ファイルを同梱します。いずれも別プロセスとして実行します。

- [ripgrep](https://github.com/BurntSushi/ripgrep): MIT OR Unlicense。同梱先の `Tools/<CPU>/ripgrep/` に `COPYING`、`LICENSE-MIT`、`UNLICENSE` を収録しています。
- [zoxide](https://github.com/ajeetdsouza/zoxide/blob/main/LICENSE): MIT。同梱する Windows ARM64・x64 版は、shiva9roによるUNC対応修正を含む [v0.10.0-pr1277](https://github.com/shiva9ro/zoxide/releases/tag/v0.10.0-pr1277) です。`Tools/<CPU>/zoxide/` に `LICENSE` と `SOURCE.txt` を収録しています。

外部プロセスであることだけを理由に、ツール自体の再配布条件を免除されたとは扱いません。

## アプリアイコン
青いフォルダーアイコンは、開発時に採用したAI生成画像です。本プロジェクト側が許諾できる範囲でMITの対象とします。生成サービスや素材入力の利用条件を独立に検証したものではありません。
