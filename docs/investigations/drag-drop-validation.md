# Explorer D&D コピー実装

チェックポイント: `3fad51f`（実装開始前）。既存の .NET 8 ターゲットを維持。

## 今回の範囲

- ファイル一覧から外向きの Copy ドラッグ。Ctrl/Shift による複数選択、親項目 `..` の除外。
- `FileDrop`（Unicode DROPFILES）と遅延取得の `StorageItems` を提供。
- 左右一覧の背景・ファイル行への受信は、そのペインの現在のフォルダーにコピー。フォルダー行ではそのフォルダー内へコピー（親項目 `..` は除外）。ドラッグ表示で宛先を確認できる。
- Windows Shell IFileOperation を専用 STA で実行。同名確認・進捗・キャンセルは Shell UI を使用。
- ドロップ時点の宛先を固定し、処理中の画面移動で宛先を変えない。処理終了後は該当パスを表示中の両ペインを更新。
- Copy限定。Moveは未実装。中断時には一部がコピー済みの場合がある。
- 全コピー元が宛先と同じフォルダーにある場合は、Shellが別名を付けて複製。別フォルダーとの名前衝突は通常の確認画面を表示。
- 通常起動では診断ウィンドウを開かない。
- `--drop-diagnostic=ole`: 独立トップレベル HWND に OLE IDropTarget を登録。
- `--drop-diagnostic=legacy`: 既存の WM_DROPFILES 試験。
- OLE モードは WinUI の登録を解除せず、メッセージフィルターも変更しない。

## 実行

PowerShell 7、リポジトリのルートから:

```powershell
dotnet build DirTrail.csproj --no-restore -p:Platform=ARM64 -p:RuntimeIdentifier=win-arm64
& './bin/ARM64/Debug/net8.0-windows10.0.19041.0/win-arm64/DirTrail.exe'
```

通常起動した Explorer とアプリで、テスト専用ファイルを使用する。

1. 左右それぞれの一覧から Explorer の別フォルダーへドラッグ。ファイル内容と件数が一致し、元ファイルが残ること。
2. 単一・複数（17件以上も含む）・日本語名・フォルダー・到達可能な UNC を確認。
3. Esc 中断、`..` 単独、Ctrl/Shift 操作でも意図しない Move が起きないこと。
4. Explorer から左右それぞれの一覧へドロップ。CopyStart/CopyEnd とコピーされた内容を確認。
5. 左右ペイン間もコピー。同じフォルダーを両方で表示した場合の一覧更新も確認。
6. 同名ファイルのShell確認、キャンセル、アクセス拒否、コピー中のナビゲーションを確認。
7. 左→右・右→左の単一／複数ファイル、フォルダー行へのドロップを確認。

アプリを閉じてから次のモードを個別に実行:

```powershell
& './bin/ARM64/Debug/net8.0-windows10.0.19041.0/win-arm64/DirTrail.exe' --drop-diagnostic=ole
```

独立ウィンドウの空白部分へ Explorer のファイルをドロップ。
`OleInitialize`、`RegisterDragDrop`、`OLE.DragEnter entry`、`OLE.Drop entry`、全パスを確認。
左ボタン押下中は1秒ごとにマウス直下 HWND を記録するため、コールバック未到達でも登録対象と比較可能。
ウィンドウ移動、異なるDPIのモニター、診断ウィンドウを先に閉じる操作も確認。

必要に応じて同じ条件で `--drop-diagnostic=legacy` と比較する。
既存 legacy モードにはウィンドウ単位のメッセージフィルター設定がある。UACやレジストリは変更しない。

## ログ

Downloads 内:

- `DirTrail_dragdrop_diagnostic.txt`: 一覧の送受信
- `DirTrail_ole_toplevel_diagnostic.txt`: 独立 OLE 試験
- `DirTrail_wm_dropfiles_diagnostic.txt`: 既存 legacy 試験

ログのパスは実ファイル名を含む。試験時の起動方法・Explorerとアプリの権限状態・実行時刻を併記する。

## 自動確認と残作業

`pwsh -File tests/Test-FileDropPayload.ps1` は外部パッケージ不要で DROPFILES の形式と不正入力拒否を確認する。
ビルドとこのテストは実機 D&D 成功を証明しない。

2026-10-12 の既存ログで WinUI Drop とファイルパス取得、外向き Copy 結果を確認済み。
`pwsh -File tests/Test-ShellCopy.ps1` は Downloads に専用試験フォルダーを作り、ネイティブShellコピーと事前検証を確認する。試験データは保持する。
新しい内向きコピーと Shell ダイアログの GUI 操作は別途実機検証が必要。
ユーザー確認で Explorer → 一覧の実コピー成功。左右間は23:19のログでクローン非対応ストリームの例外を確認し、GetInputStreamAt依存を除去。
`pwsh -File tests/Test-FileDropStream.ps1` は実際のWinRT DataPackageで旧例外を再現し、内部／ネイティブストリームの読み取り、複数回の読み取り、位置・寿命保持を検証する。一時ハーネスはDownloadsに保存する。
ANSI FileDrop・仮想ファイル・Move・Shellの右ドラッグメニューは今回未対応。
ネットワーク上の StorageItems の遅延取得には現時点で独自タイムアウトがない。
