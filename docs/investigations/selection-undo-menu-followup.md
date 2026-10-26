# 範囲選択・コピー取り消し・Windows 11メニュー（2026-10-14）

## 最新仕様：20操作の履歴

コピー／移動を最大20操作分保持するUndo/Redoスタックへ拡張。複数選択の一括操作は1操作として数え、左右ペインで共通。`ShellCopyService.History.cs` の `PushHistory` が末尾をスタック先頭として扱い、21操作目で最古を除く。取り消し成功時にUndoからRedoへ、やり直し成功時にRedoからUndoへ移す。新しいファイル操作はRedoを破棄する。履歴は起動中のみ。

既存の保護は維持: 対象変更や戻し先の衝突は処理しない。途中失敗・中断時は不確かな履歴を残さず両スタックを破棄。非対応の削除・改名や、安全に記録できない上書き／結合なども履歴の境界として扱う。このため常に20回戻れる保証ではなく、最大20回。以下の「直前1回」は過去の段階の説明。

実ファイル検証: 21回コピー後の20回取り消し／20回やり直し、LIFO順序、Redo分岐破棄、コピー→移動の連続Undo/Redo。既存の変更済みファイル保護・戻し先同名保護も通過。PowerShellの埋め込みは見送り、既存の別ウィンドウ起動は変更なし。

## 実機フィードバック後の追補

- 直前1回の移動もCtrl+Z/Yの対象に拡張。`PreMoveItem`で移動前パスを捕捉し、`PostMoveItem`の実際の移動先と対応付ける。戻し先が占有されている場合は上書きしない。以下の初回実装説明にある「移動未対応」は解消済み。
- 確認ダイアログ前に履歴の有無を判定。対象がなければステータス表示のみ。確認文言はコピー／移動で分ける。
- パスコピー2項目を通常のコマンド列へ移動。幅不足時のみ自動オーバーフローし、三点ボタンはAuto表示。
- 一覧右側のPaddingを40 DIPに拡大。項目・スクロールバーを避けて矩形選択を開始するための余白。
- `Test-CopyUndo.ps1`にファイル・フォルダーの移動取り消し／やり直し、戻し先の同名項目保護、履歴有無判定を追加。実ファイルで通過。

PowerShellは説明のみで変更しない。現在は `Services/ShellLauncher.cs` の `Open` が `Process.Start` で別ウィンドウを起動する独自実装。Waydirの埋め込み方式を移植したものではない。Waydirは `lib/features/panes/pane_view.dart` の `_TerminalPanel`、`lib/core/terminal/pty_session.dart` の `PtySession`、`rust/waydir_core/src/pty.rs` の `waydir_pty_open` を接続。画面側はxterm.dart由来の `packages/waydir_term`、端末側はportable-ptyを利用。WinUIへの実装には端末描画と疑似端末の入出力・サイズ・終了管理を別途組み込む必要がある。

## 参考ソース

- Files: `src/Files.App/UserControls/Selection/RectangleSelection_ListViewBase.cs` の `RectangleSelection_PointerPressed` / `RectangleSelection_PointerMoved`。ドラッグ閾値、矩形交差、スクロール補正、Ctrl反転・Shift追加。
- Waydir: `lib/features/files/rubber_band_layer.dart` の `_RubberBandLayerState`。矩形選択と端での自動スクロール。
- EdenExplorer: `src/gui/windows/containers/itemviewer.rs` の行クリック処理と `row_resp.drag_started`。既存選択を保ったファイルD&Dを確認。今回調べた箇所では矩形選択は確認できなかった。
- Files: `Actions/Global/UndoAction.cs` → `StorageHistoryHelpers.TryUndo` → `Utils/Storage/History/StorageHistoryOperations.cs` の `Undo`。コピー先の削除、移動元への復帰などを操作履歴から実行。コピーの取り消し時にも確認を要求する。
- EdenExplorer: `src/core/utils/files.rs` の `delete_paths_native`、`src/gui/windows/mainwindow_imp.rs` のネイティブ操作に `FOF_ALLOWUNDO`。これはアプリ内Ctrl+Zの操作履歴とは別。Waydirのファイル操作側には対応するUndo/Redoを確認できなかった（コードエディターのundoとは区別）。
- 旧ShellメニューはFilesの `Utils/Shell/ContextMenu.cs` にIContextMenu実装がある。3アプリの関連コードで、今回のパッケージ型新メニュー問題を直接解決するホスト実装は確認できなかった。

参照のみ。各リポジトリのコードはコピーしていない。

## 修正内容

### マウス

`Views/FilePane.Selection.cs` を追加。空白・一覧端からのドラッグで矩形選択。5px閾値、端の自動スクロール、Ctrl反転、Shift追加に対応。実体化済みコンテナの位置を記録し、スクロール中に通過した項目も扱う。項目上からのドラッグは従来のD&Dを優先。通常のCtrl/ShiftクリックはWinUIのExtended選択を維持する。

### コピー取り消し

`ShellCopyService.History.cs` に直前1回分のコピー結果を記録。`IFileOperationProgressSink.PostCopyItem` が返す実際の作成先を使用するため、同名を回避した複製にも対応。Ctrl+Zで確認後に作成先をShell削除、Ctrl+Yで再コピーする。自前操作の直前のコピーのみで、Explorer全体のUndo履歴には触れない。

制限: 移動・改名・削除の取り消し、上書き・フォルダー結合、リンクを含むコピー、再起動後の履歴は未対応。別操作は履歴を無効化。コピー元・先のメタデータと子項目から変更を検出し、変更済み対象は処理しない。バイト内容の完全同一性までは検査しない。処理量を抑えるため、各対象の再帰記録は1万項目まで。安全な記録ができなければコピー自体は成功しても取り消し対象外。

### Windows 11メニュー

以前は `GetState(false)` が `E_PENDING` の場合も除外していた。専用STA上で `GetState(true)` を再実行するよう修正。複数種類を同じCLSIDで登録した拡張の混在選択にも対応。失敗・非表示理由を `Downloads/DirTrail_shell_menu.txt` に記録する。

[MicrosoftのGetState仕様](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-iexplorercommand-getstate)に基づく。

この端末で実コマンドを実行せずメタデータ取得を検証:

- プロジェクトファイル: メモ帳で編集、Copilotに質問。
- プロジェクトフォルダー: ターミナルで開く、Open project in ChatGPT。
- OneDrive: COM起動で `0x80070003`（パスが見つからない）。原因の詳細までは未確定。外部アプリ・登録は変更していない。
- VS Code: `GetState` 成功、状態 `ECS_HIDDEN`。拡張の非表示要求を尊重。[公式実装](https://github.com/microsoft/vscode-explorer-command/blob/main/src/explorer_command.cc)も設定によりこの状態を返す。

本機能はパッケージ拡張一覧であり、Explorerが内部で構成する「開く」「共有」などを含めた新メニュー全体の複製ではない。選択ファイルの種類によって項目が異なる。Sparse Package、アーキテクチャ、Explorerのサイト要求などの互換性は残る。

## 検証範囲

`Test-CopyUndo.ps1`: 実ファイル・フォルダーのコピー→取り消し→やり直し、変更済み対象保護、同一フォルダー複製の取り消し。
`Test-ModernMenu.ps1`: インストール済み登録の読み取りと実COMメタデータ取得。コマンドは実行しない。
画面操作はユーザー担当。範囲選択、既存のD&D、Ctrl+Z/Yのキー到達、新メニューからのコマンド実行は実機確認が必要。
