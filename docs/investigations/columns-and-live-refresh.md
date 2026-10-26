# 列・自動更新・ツールバーの見直し（2026-10-19）

## 参考ソースとの比較

| 対象 | Files | EdenExplorer | Waydir |
|---|---|---|---|
| 詳細列 | src/Files.App/Views/Layouts/DetailsLayoutPage.xaml: 列ヘッダーのメニューから更新日時・作成日時・種類・サイズ・パス等を表示切替。ColumnsViewModel の UserCollapsed を記憶 | src/gui/windows/containers/itemviewer_helper.rs: 列の表示チェック。structs.rs の toggle_column_visibility。名前は必須、通常フォルダーでは種類・サイズ・更新日時・作成日時を選択 | lib/features/files/file_view.dart: FileColumn、_visibleColumns。サイズ・更新日・種類・作成日・追加日・権限・所有者等を選択 |
| 変更監視 | src/Files.App/ViewModels/ShellViewModel.cs: WatchForDirectoryChanges → ProcessOperationQueueAsync。変更パスをキューへ集約、200msのサンプラー、更新キューの重複除去。既存項目のプロパティ更新を利用 | 調査した src 内では外部ファイル変更の常時監視・debounce は確認できず。mainwindow_imp.rs の更新操作、mainwindow.rs の dropped_files_pending_ui_refresh では load_path を呼ぶ。この範囲から監視方式が同じとは判断しない | lib/core/fs/directory_watcher_service.dart: 100ms集約、変更パスを保持、64件超やrenameは再列挙。navigation_store.dart の _onWatcherEvent が通常時は対象パスだけstatして反映 |
| ツールバー | src/Files.App/UserControls/Toolbar.xaml の ContextCommandBar と Toolbar.xaml.cs の PopulateToolbarItems。PrimaryCommands を構成し動的overflowを利用 | containers/topbar.rs と itemviewer_navbar.rs にタイトル・操作・パンくずを分けた描画。今回の「余った幅へ全コマンドを出す」仕様と同一ではない | navigation/toolbar.dart の _RightActions。幅480未満で右側操作を _OverflowMenuButton へまとめる |

参考コードのコピーは行わず、既存のDirTrailの構造で実装。

## 修正

### アドレス編集
WinUI 2.3.9の generic.xaml にある DefaultTextBoxStyle の ContentElement は Padding を参照するが、VerticalContentAlignment を参照していない。
前回の Padding=10,0 が文字を上側に寄せていた。フォント14・高さ36を維持し、Padding=10,6,10,6 に変更。

### 列
Views/FilePane.Columns.cs の DetailColumns を7列へ拡張。既存4列に作成日時・拡張子・属性を追加。
列ヘッダーの右クリック、または上部「表示」→「詳細表示の列」で表示選択。名前は必須。
表示列と幅を既存のフォルダー設定へ保存し、タブ切替時も復元。開いている他ペインには即時反映しない。
作成日時等によるソートも対応。旧4列の幅設定を保持して読み込む。
作成日時・属性は既に列挙時に取得済み、拡張子は名前から算出するため追加I/Oなし。
属性は R=読み取り専用、H=隠し、S=システム、A=アーカイブ、C=圧縮、E=暗号化、L=再解析ポイント、O=オフライン。
所有者・タグ・動画情報など追加取得が必要な列は今回対象外。

### 明滅
従来はメタデータの変わった FileItem を削除・挿入し、日付グループ変更のたびに CollectionViewSource を作り直していた。
- Models/FileItem.cs: UpdateFrom と INotifyPropertyChanged。既存の行を保持し表示値の変化だけを通知。
- Services/CollectionReconciler.cs: 行とグループの共通差分適用。Reset通知を使わない。
- Views/FilePane.Grouping.cs: ObservableCollection のグループを維持。追加・削除・移動だけを反映。
- Views/FilePreview.cs: 更新時も既存画像を保持し、必要な個別画像のみ差し替える。
- Services/DirectoryChangeMonitor.cs: 800ms静穏待ち、連続変更でも最長2秒で通知。さらに既存のUI側400ms待ち・操作中保留がある。拡張子によるtmp除外はしない。
- Views/FilePane.xaml: 行の追加削除アニメーションを無効化。
- Services/FileSystemService.cs: 列挙途中で消えた一時ファイルだけをスキップ。アクセス拒否等を一律無視しない。

Waydir同様のパス単位statまでは変更していない。監視後の列挙自体は既存方式を維持し、今回は画面の安定性を優先。

### 上部の「…」
MainWindow.xaml の固定 SecondaryCommands を PrimaryCommands に移動。標準アイコン・ツールチップ付き。
Commands_OverflowChanged で実際にあふれた項目がある場合だけ「…」を表示する。
並べ替え・表示・検索・ペイン切替の右側グループは維持。

[Microsoft: Command bar](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/command-bar)

## Visual Studioの完了通知
Services/ShellRegistration.cs と ShellRegistration.Open.cs は Directory の verb/open/explore の登録。
explorer.exe の直接実行や Explorer専用APIを横取りするものではない。
SHOpenFolderAndSelectItems はExplorerウィンドウを開くAPIであり、通常のフォルダー既定アプリとは別の経路。
今回のVisual Studio通知がどの経路を使用するかは未確定。推測でシステム全体の登録範囲を広げない。

[Microsoft: SHOpenFolderAndSelectItems](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shopenfolderandselectitems)

## 検証
- Test-IncrementalRefresh.ps1: 不変行の無通知、並び替え・追加削除でResetなし。
- Test-RefreshMetadata.ps1: 実際のモデル・グループ更新コードをWinUIの表示元だけスタブにして実行。値変更通知、行・グループ・表示元維持、日付移動を確認。実画面の描画保証ではない。
- Test-FolderViewSettings.ps1: 新しい列設定の保存再読込、他ペインの設定保持、フォルダー別・UNC・既存の破損ファイル保護。
- Test-DirectoryMonitor.ps1: burst、rename/delete、4.2秒連続書き込みの飢餓防止と通知回数、短命tmp、停止。
- アプリ本体のビルド、配布物作成、GUI操作は実施しない。

実機確認：アドレス編集時の縦位置（100/150%）、列の追加・非表示と幅調整、タブ・フォルダー移動時の復元、DownloadsでZIP作成中の一覧、上部バーを狭めた際の「…」と再拡大。
