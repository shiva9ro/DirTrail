# 機能差分調査 2026-10-15

追補: この調査後、ファイル起動、変更監視、隠し／システム項目切替、Windows標準プロパティ、左右独立タブを実装した。下表は調査時点の記録。最新の仕様と制限は `basic-operations-and-tabs.md` を参照。

比較対象は手元の `../Files`、`../EdenExplorer`、`../Waydir`。各製品の最新配布版を比較したものではない。ソース調査のみでGUI検証は行っていない。未確認は関連ソース検索で見つからなかったことを表す。機能が実装されていることと、速度・安定性が実測で優れていることは区別する。

## 結論と実装順

1. ファイルを開く基本操作、一覧の外部変更反映、隠し項目切替、プロパティへの直接入口。
2. ペインごとのタブ、パンくず、列幅・表示設定の改善。
3. 一括改名、ごみ箱の表示・復元、Undo対象拡充、操作進捗の見える化。
4. プレビュー、圧縮・展開。タグ・SFTP・Git・埋め込み端末は基礎機能より後。埋め込み端末はユーザー判断で見送り済み。

## 比較表

| 項目 | DirTrail | Files | EdenExplorer | Waydir |
| --- | --- | --- | --- | --- |
| 既定アプリで開く | 標準のダブルクリックはフォルダーだけ。ファイルの直接起動・Enterは未実装。旧Shellメニュー経由は別 | OpenItemAction | OpenWithDefault→ShellExecuteW | _openEntry→openWithDefaultApp |
| 外部変更の自動反映 | 自アプリ操作後の更新とF5。常時監視未実装 | WatchForStorageFolderChangesAsync | 今回確認できず | DirectoryWatcherService.watch |
| タブ | 左右に1フォルダーずつ。タブUI／状態なし | TabBar、MultitaskingTabsHelpers | draw_tabs、open_new_tab | TabsStore.addTab/closeTab/reorderTab |
| 隠し項目の表示切替 | 属性取得はあるが、表示切替・隠し属性フィルターなし | ToggleShowHiddenItemsAction | draw_item_viewerでshow_hidden_files_folders判定 | showHiddenDefault |
| プロパティ | 専用入口なし。旧Shellメニューに項目があれば利用可能 | OpenPropertiesAction、各Propertiesページ | open_properties/open_properties_multi | quick_look/info_panel |
| 複数一括改名 | 1件のF2改名のみ | BulkRenameDialog | 関連処理では単一RenameRequest。バッチ未確認 | showMultiRenameDialog |
| ごみ箱の一覧・復元 | Shell削除でごみ箱を利用するが、一覧・復元UIなし | StorageTrashBinService、StorageHistoryOperations | load_recycle_bin_view、restore_paths_native | TrashService、enqueueTrashRestore |
| 圧縮・展開・内部閲覧 | 専用実装なし。Shell拡張に委ねる場合は別 | StorageArchiveService.CompressAsync/DecompressAsync | 関連ソースでは未確認 | ArchiveService、enqueueExtract/enqueueCompress、_openEntryのアーカイブ分岐 |
| 大きなプレビュー／内容確認 | アイコン・サムネイルのみ。FilePreviewは一覧用部品 | TogglePreviewPaneAction、PreviewPopupService | draw_gallery_viewは画像表示。汎用内容プレビューは未確認 | showQuickLook、PDF/image/markdown/code各表示 |
| 操作キュー・進捗・再試行 | Shell処理と簡易ステータス、busy管理。アプリ独自の操作一覧・再試行なし | Shell操作・履歴などの関連機構あり。キュー詳細は今回未精査 | ネイティブShell操作あり。独自キュー未確認 | OperationStore._processQueue/_executeTask |
| Undo/Redo | コピー／移動最大20操作。削除・改名・新規作成・上書き復元は未対応 | StorageHistoryOperations.Undo/Redoに複数操作種別 | FOF_ALLOWUNDOは確認。アプリ独自のUndo履歴未確認 | ファイル操作のUndoスタック未確認 |
| タグ | なし | FileTagsService | containers/tags.rs | TagStore |

## 自アプリの根拠と注意点

- `Views/FilePane.xaml.cs::FileList_DoubleTapped` は `item.IsDirectory` の場合だけ `LoadDirectory`。`Views/FilePane.Operations.cs::FileList_KeyDown` にEnter起動処理なし。右クリックにも通常の「開く」がない。優先度が高い。
- `MainWindow.xaml.cs` の自操作後通知、`Views/FilePane.Operations.cs` の `FilesCopied`、`FilePane.RefreshLocation` はあるが、外部変更監視用 `FileSystemWatcher` / `ReadDirectoryChanges` のアプリ実装はない。
- `MainWindow.xaml` に固定左右のFilePane。`Services/AppPreferences.cs` の保存先も左右1つずつ。
- `Services/FileSystemService.cs::GetEntries` はHidden/System属性で除外していない。`FilePane.ApplySort` の絞り込みは名前とFilesOnly。Explorerと見える項目が違う原因になり得る。
- `Views/FilePane.xaml` の詳細列は固定比率。`FolderViewSettings` の保存対象は表示形式・ソート列・方向のみ。列幅、列順、FilesOnlyの保存などは別途必要性を検討する。
- `Services/ShellCopyService.History.cs` は20操作のスタックを実装済み。非対応操作や記録不能・途中失敗で履歴をクリアする制約がある。外部アプリの変更を完全に追跡する仕組みではない。
- `MainWindow.Search.cs::Search_Click`、`Services/FileSearch.cs` は名前／ripgrep内容検索を実装済み。最大1000件・2分。結果は単一選択で保存場所を開く方式で、結果内の複数ファイル操作・検索条件保存・内容行プレビューはない。
- `Views/FolderTree.History.cs`、`VisitHistory`、`ZoxideService` は履歴ツリー・外部履歴統合を実装済み。これを未実装扱いにしない。
- Windows 11メニューは `ExplorerCommands` による拡張取得であり、Explorer全メニューの互換ホストではない。旧メニューとは区別する。
- D&Dは基本コピー／移動あり。Altによるリンク作成、ルート文字列とは異なる実ボリューム判定などは未対応。直近の範囲選択・20段階UndoのGUI確認と、x64実機確認はこの調査では行っていない。
- UNC直接移動・列挙制限・再接続などの基礎はあるが、SFTP等の独立したリモート接続管理はない。別プロトコルをUNCと同じ機能とは数えない。

## 参考ファイル・シンボル

Files (`../Files/src/Files.App/`):

- `Actions/FileSystem/OpenItemAction.cs` — OpenItemAction
- `ViewModels/ShellViewModel.cs` — WatchForStorageFolderChangesAsync
- `UserControls/TabBar/TabBar.xaml.cs`、`Helpers/Navigation/MultitaskingTabsHelpers.cs` — タブとCloseOtherTabs等
- `Actions/Show/ToggleShowHiddenItemsAction.cs` — ToggleShowHiddenItemsAction
- `Actions/Open/OpenPropertiesAction.cs`、`Views/Properties/` — プロパティ
- `Dialogs/BulkRenameDialog.xaml.cs` — BulkRenameDialog.ShowAsync
- `Services/Storage/StorageTrashBinService.cs` — GetAllRecycleBinFoldersAsync、EmptyTrashBin
- `Services/Storage/StorageArchiveService.cs` — CompressAsync、DecompressAsync
- `Utils/Storage/History/StorageHistoryOperations.cs` — Undo、Redo
- `Actions/Show/TogglePreviewPaneAction.cs`、`Services/PreviewPopupProviders/PreviewPopupService.cs`

EdenExplorer (`../EdenExplorer/`):

- `src/gui/windows/mainwindow_imp.rs` — open_new_tab、load_recycle_bin_view、open_properties_multi、OpenWithDefault分岐
- `src/gui/windows/containers/tabs.rs` — draw_tabs
- `src/gui/windows/containers/itemviewer.rs` — draw_item_viewer、隠し項目判定
- `src/gui/windows/containers/itemviewer_gallery.rs` — draw_gallery_view、fit_rect
- `src/core/utils/files.rs` — delete_paths_native、restore_paths_native
- `src/gui/windows/containers/tags.rs` — タグUI

Waydir (`../Waydir/`):

- `lib/features/navigation/navigation_store.dart` — _openEntry
- `lib/core/fs/directory_watcher_service.dart` — DirectoryWatcherService.watch
- `lib/features/tabs/tabs_store.dart` — addTab、closeTab、reorderTab
- `lib/core/settings/settings_store.dart` — showHiddenDefault
- `lib/ui/dialogs/multi_rename_dialog.dart` — showMultiRenameDialog
- `lib/features/operations/operation_store.dart` — enqueueCopy/Move/TrashRestore/Extract/Compress、_processQueue
- `lib/features/quick_look/quick_look.dart` — showQuickLook、`info_panel.dart` 等
- `lib/core/archive/archive_service.dart` — ArchiveService
- `lib/features/navigation/breadcrumbs/breadcrumb_bar.dart` — パンくずUI

## 名前の再検討

特徴は「左右で扱う」「訪問履歴をたどる」「ローカルと共有フォルダーを行き来する」。単に高速・Modern・Explorer互換を掲げるより、この使い方を軸にする。性能は比較実測未実施なので名前の説明でも最速は謳わない。

| 候補 | 読み | 意図 |
| --- | --- | --- |
| Tadori | タドリ | 履歴とフォルダーをたどる。今後機能が増えても意味が狭くならない |
| Futaba | フタバ | 左右2つのペインとフォルダーツリー。柔らかい日本語名 |
| Pathloom | パスルーム | path＋loom。複数の場所や作業をつなぐイメージ |
| Michi | ミチ | パス・移動を短い言葉にまとめる |

第一候補はTadori。英語UIの補足名を付けるなら「Tadori — File Manager」。これらは命名案であり、同名ソフト・商標・ドメインの利用可否は未調査。正式決定前に別途確認する。アプリ名や設定保存先は変更していない。
