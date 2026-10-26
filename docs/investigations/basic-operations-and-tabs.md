# 基本操作と左右独立タブ（2026-10-15）

## 採用した設計

ユーザー確認により、プロパティはWindows標準、タブは左右それぞれで独立する方式を採用。PowerShell埋め込みとアプリ名変更は行わない。

参照は手元のソース。コードは転載していない。

- Files `Actions/FileSystem/OpenItemAction.cs::ExecuteAsync` はEnterから選択項目を開く。Eden `mainwindow_imp.rs` の `OpenWithDefault` はShellExecuteW。Waydir `navigation_store.dart::_openEntry` は既定アプリ／フォルダーを分岐する。
- Files `Actions/Open/OpenClassicPropertiesAction.cs` とEden `open_properties` はWindowsのproperties verb。Files独自Properties画面とは別。こちらは既存IContextMenu経路のcanonical verbを使い、単一・複数・現在のフォルダーに対応。
- Files `ShellViewModel.WatchForStorageFolderChangesAsync` とWaydir `DirectoryWatcherService.watch` を参考に非再帰監視とイベント集約。今回の実装は通知後に一覧を再列挙し、Waydirの項目単位パッチまでは行わない。
- 隠し項目はFiles `ToggleShowHiddenItemsAction`、Eden `draw_item_viewer` の隠し属性判定、Waydir `showHiddenDefault` を比較。表示メニューに隠し／システム属性の切替を独立に置く。
- Files `ShellPanesPage` は `ITabBarItemContent` として複数ペインを持つ。Eden `TabState` / `TabView` とWaydir `TabsStore` / `pane_view.dart` を比較し、Waydir型の左右独立を選択。

## 実装

- `Views/FilePane.Open.cs`: ファイルを既定アプリで開く。ダブルクリックは押した項目を対象にする（背景ダブルクリックで古い選択を開かない）。Enter／右クリック「開く」も追加。10件を超える一括起動は確認する。複数フォルダーの一括起動は行わない。
- プロパティ: Alt+Enter、右クリック「プロパティ」。選択がなければ現在のフォルダー。旧メニュー設定のオン／オフに依存しない。
- `DirectoryChangeMonitor` / `FilePane.Watching.cs`: 開いている左右の場所だけ監視。350msで通知を集約し、UIでさらに実行タイミングを調整。ファイル操作・ナビゲーション・矩形選択・受信D&D中は保留。パス切替・Unloadedで解除。監視開始はバックグラウンド。監視エラーはステータスへ表示しF5で再接続する。ネットワーク切断時に無限の再接続を行わない。
- 隠し／システム項目: 既定は両方非表示。両属性を持つ項目には両方の表示を有効にする。既存のフォルダー別表示設定へ保存。既に開いている別ペイン・別タブの設定は連動させない。
- `FilePane.Tabs.cs`: 各ペインにタブ。＋／Ctrl+T、閉じるボタン／Ctrl+W、順序変更、フォルダー右クリック「新しいタブで開く」。最後の1タブは閉じない。Ctrl+Tabは既存の左右切替を維持。
- タブごとにパス、NavigationHistory、表示・ソート、隠し属性、FilesOnly、名前絞り込み、選択、縦スクロール位置を保持。切替時に再列挙し、非表示タブに監視は残さない。切替先を読めなければ旧タブの選択・場所を維持する。
- 今回のタブ一覧は起動中のみ。再起動時は従来どおり左右で最後に開いていた場所を復元する。全タブ復元、閉じたタブの復元、別ウィンドウへのタブ移動は未実装。

## 検証と残る確認

- `Test-DirectoryMonitor.ps1`: 作成連打の通知集約、改名・削除の検出、Dispose後の通知停止を専用実ファイルで確認。
- `Test-FolderViewSettings.ps1`: 隠し／システム設定を含む保存・再読込、左右スナップショット独立、旧設定の既定値を既存検査と合わせて確認。
- `Test-LegacyMenu.ps1`: 単一・複数・フォルダーのShellメニュー取得。プロパティ画面の表示は行わない。
- GUIはユーザー確認: 通常ファイルの起動、複数選択プロパティ、外部変更時の選択維持、UNC切断とF5再接続、左右独立タブの履歴・表示復元、Ctrl+T/W、既存D&D。監視は全件再列挙なので、大規模ディレクトリでの負荷は実測が必要。
