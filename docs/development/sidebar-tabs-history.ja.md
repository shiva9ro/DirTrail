# サイドバー操作・左右のタブ移動・履歴整理

2026-12-02。実装済みのコードと、未実施のGUI検証を区別する。

## サイドバー

`FolderTree.AddLocationCommands` → `FilePane.AddSidebarCommands`。
右クリックしたパスを捕捉し、一覧の選択項目を変更せず、既存のコピー・パスのコピー・プロパティ処理へ渡す。
Filesのサイドバーを参考に、実フォルダー削除・名前変更・切り取り・貼り付けは表示しない。
お気に入り／履歴からの除外と、既存のサイドバーへのファイルドロップ経路は維持する。
実パスを持たないHome等の見出しにはファイル操作を付けない。
ドライブ・共有ルートとUNCサーバーのコピーは従来どおり無効。
`AddSearchExtensions` を介して既存の Windows 11 `ExplorerCommands` と旧Shellメニュー設定を再利用する。
サイドバーの旧Shellメニューは既存のSession経由で拡張項目を表示し、標準操作をverbで除外する。ファイル一覧・検索のネイティブメニューは変更しない。

## タブ移動

確認した参照実装（いずれも読み取りのみ、コードのコピーなし）:

- EdenExplorer: `src/gui/windows/dragdrop.rs` の `FileDropSource` / `WindowDropTarget`。`IDataObject`、`CF_HDROP`、`DoDragDrop` とウィンドウ座標による受信判定。
- Waydir: `lib/features/tabs/tab_strip.dart` の `ReorderableDragStartListener` → `tabsStore.reorderTab`。ファイルは `file_grid.dart` の `DragItemWidget` と `file_view.dart` の `DropRegion.onPerformDrop`、`utils/drag_drop.dart` の `pathsFromSession` で内部パスまたはfile URIを取得する。
- Files_v4.3: `src/Files.App/UserControls/TabBar/TabBar.xaml.cs` の `TabView_TabDragStarting` → `TabView_TabStripDrop` → `TabView_TabDragCompleted`。WinUIのDataPackageにタブ情報を格納する。

DirTrailは `OleFileReceiver` が所有HWNDと入力ホストへ `IDropTarget` を登録し、既存WinUI登録を置き換える場合がある。
ファイル送信は `MainWindow.LocalDrag` → `OleFileSender`（UIのSTA上で `IDataObject` / `IDropSource` / `DoDragDrop`）を使う。
このためタブは新しいOLE／WinUIデータ転送を開始せず、`FilePane.TabDrag` のポインター捕捉で同一ウィンドウ内の挿入位置を判定する。
同じペイン内の並べ替えも同じ経路で扱い、ファイルのD&D経路を変更しない。

タブ状態を複製して移動先を選択後、移動元を除去する。履歴スタックは独立して複製する。
列・表示・選択・フィルター・スクロール位置を引き継ぐ。読み込み途中は移動先で再要求し、未確定のナビゲーション種別を引き継ぐ。
最後の1枚を移す場合は元ペインに同じ場所の独立タブを残す。キャンセル・対象外へのドロップでは移動しない。

## 履歴

枝単位削除は区切り文字を含めて子孫を判定し、似た名前の兄弟を削除しない。
既定ではDirTrail履歴を削除し、zoxide由来の同一パスは永続的な非表示記録で再出現を防ぐ。DirTrailで再訪問するとそのパスの非表示を解除する。
共有削除を選んだ場合のみzoxideの `remove` を実行する。実フォルダーは削除しない。

設定の存在確認は最大1000件。`Directory.Exists == false` を削除根拠にせず、アクセスできるルート上の「見つからない」エラーだけを候補にする。
アクセス拒否・切断・タイムアウトは判定保留。`DirectoryWork` の既存15秒タイムアウトと枠制限を再利用し、変更していない。
中止時も確認済み候補を残し、選択した候補だけを明示操作で履歴から削除する。

## 検証

本体ビルドは利用者の停止指示により未実施。
独立テスト `Test-Navigation.ps1`、`Test-VisitHistory.ps1`、`Test-HistoryCleanup.ps1`、`Test-Zoxide.ps1` は成功。
専用フィクスチャのみを使用し、利用者の履歴・zoxide DBは変更していない。

以下はGUI実機検証が必要:

- 左右両方向のタブ移動、同一ペイン並べ替え、最後の1枚、非選択タブ、読込中、Esc、ウィンドウ外での解放。
- 履歴・列・選択・スクロールの維持と、移動後の両ペインの独立性。
- サイドバー各種項目で右クリック対象のパスを使うこと。UNC・USB・MTPの対応範囲。
- サイドバーのコピーの実際のファイル結果とShell拡張。削除・名前変更・切り取り・貼り付けが表示されないこと。
- ExplorerとのファイルD&Dが両方向とも退行していないこと。
- UNC未接続・アクセス拒否・USB抜去時に履歴を削除候補にしないこと。
