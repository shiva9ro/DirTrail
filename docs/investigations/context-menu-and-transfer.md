# メニュー・ペイン間操作の比較と実装（2026-10-14）

参考リポジトリは読み取りのみ。コードの転載・依存追加はしていない。「未確認」は関連ソース検索の範囲であり、アプリ全体での不存在を断定しない。

## OneCommanderを参考にした機能

| 機能 | Files | EdenExplorer | Waydir | 今回の実装 |
| --- | --- | --- | --- | --- |
| 反対ペインへコピー・移動 | `src/Files.App/Views/ShellPanesPage.xaml.cs` の `OpenInOtherPane` は場所を開く処理。選択ファイル転送の専用操作は未確認 | 関連メニューで専用操作は未確認 | `lib/app/waydir_shell/actions.dart` の `_dualPaneTransfer` が選択元と反対ペインの現在地を取得し `enqueueCopy` / `enqueueMove`。`keyboard.dart`、`command_palette.dart` から呼ぶ | 同様に選択と転送先を固定し、既存の `ShellCopyService` で実行。右クリックに両方追加 |
| 複数のファイル名をコピー | `Actions` の CopyItemPath / CopyPath はパス操作。名前だけの一括操作は未確認 | 関連コードで未確認 | 関連コードで未確認 | `FilePane.CopyNamesAsync`。拡張子を含む名前を改行区切り。フォルダー選択も可 |
| ファイルのみ／両方 | `ShellViewModel.MatchesFilter` は名前のフィルター。該当する二択は未確認 | `src/gui/windows/containers/itemviewer.rs` の名前 fuzzy_match、隠し項目処理を確認。該当二択は未確認 | `lib/features/navigation/filter_query.dart` の `filterTypeValues`、種類判定で `type:file` をサポート | 表示メニューの「ファイルのみ表示」。再列挙せず現在の一覧を絞る。ペイン独立、今回は実行中のみ保持 |

実装箇所: `Views/FilePane.Operations.cs`、`Views/FilePane.xaml.cs`、`MainWindow.Commands.cs`。

## D&D

- Files: `src/Files.App/ViewModels/Layouts/BaseLayoutViewModel.cs` で Ctrl=コピー、Shift=移動、Alt/Ctrl+Shift=リンク、同一ドライブ=移動、別ドライブ=コピー。ZIPにはコピー例外あり。`Utils/Storage/Helpers/StorageFileExtensions.cs` の `AreItemsInSameDrive` はパスルート比較。
- EdenExplorer: `src/gui/windows/dragdrop.rs` の `current_effect` は対象の有無で移動／コピー。送出 `DoDragDrop` はコピー・移動・リンクを許可。対象側のキー状態引数は使用していない。
- Waydir: `lib/features/operations/drag_hint.dart` の `initialDragMode` は設定とAltでモード決定。`file_view.dart` / `file_grid.dart` がモードに従う。ドライブによる自動判定とは異なる。
- DirTrail: 既存 WinUI の受信・送信経路を維持し、コピー固定から変更。`DropOperationPolicy.Choose` で同一ルート=移動、異なるルート=コピー、Ctrl/Shiftの上書き、送信元の許可操作を尊重。混在元は全件が同じルートのときだけ移動。途中失敗でも移動元・先を更新。
- 同一フォルダーへの移動は既存Shell処理で実行しない。Ctrlコピーは重複名処理に委ねる。リンク作成は未実装のためAlt/Ctrl+Shiftは受け付けない。
- UNCは共有ルート単位。マウントポイント、同一共有のドライブ割当とUNCの別名同一性は解決しない。Explorerの全ケース同一ではない。
- OLE診断コードやUACは変更しない。実機のExplorer送受信はユーザー確認が必要。

## Windowsメニュー

- 旧メニュー: Filesの `src/Files.App/Utils/Shell/ContextMenu.cs` のShell選択→`BHID_SFUIObject`→`IContextMenu.QueryContextMenu` を参考に独自実装。`LegacyContextMenu.Show` はネイティブポップアップとIContextMenu2/3転送を使用。背景では現在のフォルダー自身のメニューであり、Explorerの背景専用メニューではない。
- 新メニュー: `ExplorerCommands` はインストール済みパッケージの `FileExplorerContextMenus/ItemType/Verb` 登録を読み、`IExplorerCommand` の状態・タイトル・子項目・実行を利用する試験対応。Explorerの新メニュー全体を複製する機能ではない。
- 旧／新の入口はアプリ設定で独立にオン・オフ。OS全体のレジストリは変更しない。初期値はオフ。
- 新メニューの制限: COM起動、ARM64対応、登録形式、Sparse Packageの配置、Explorerのサイトオブジェクトを要求する拡張などで表示・動作しない場合がある。アイコン、全背景項目、全登録形態には未対応。拡張の同期COM呼び出しが遅い場合もある。
- 3アプリの関連コードでは、汎用のWindows 11パッケージ拡張ホストとしてそのまま参考にできる実装を確認できなかった。
- 公式仕様: [IExplorerCommand](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-iexplorercommand)、[FileExplorerContextMenus](https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-desktop4-fileexplorercontextmenus)。

## 履歴と通知

履歴検索の入口は左側へ統一。Ctrl+Pで左の検索を開く。設定有効時はzoxide候補も追加するが、自前JSON履歴とは別管理のまま。自動zoxide登録の失敗はデバッグログのみ。通常の成功通知はステータス欄に表示し、閉じる操作を要求しない。実ファイル操作の失敗・警告は残す。

## 検証

`Test-DropPolicy.ps1`: 同一／別ドライブ、UNC、修飾キー、送信元許可、混在元。
`Test-LegacyMenu.ps1`: 実Shellで単一・複数・フォルダーのメニュー取得。表示・実行はしない。
`Test-ShellCopy.ps1`: 専用テストデータの実コピー・移動・改名。
`Test-ExplorerCommandCatalog.ps1`: マニフェスト解析と適用対象判定。実拡張起動を保証するテストではない。

実機確認: Explorerとの双方向D&D、左右転送、Ctrl/Shift、複数名コピー、ペイン別表示切替、旧メニューの実行、新メニューの実拡張、zoxide未接続時の通知。
