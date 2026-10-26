# 基本ファイル操作とマウスの戻る・進む

## コマンドバーと新規作成・パスコピー

- 各ペインに新規作成、切り取り、コピー、貼り付け、名前変更、削除を追加。パスコピーは「…」と右クリックから利用可能。切り取りは既存のPreferred DropEffectとShell移動処理を再利用。
- 新規フォルダーはCtrl+Shift+N、選択項目のパスコピーはCtrl+Shift+C。パスは複数選択を引用符付き・改行区切りでコピー。現在のフォルダーのパスは別コマンド。
- `NewItemService.CreateAsync` はバックグラウンドでフォルダーと空のテキスト文書を作成。同名時はWin32 CreateDirectoryW／FileMode.CreateNewで原子的に拒否。予約名・パス区切り・末尾の空白等を検証。新規項目を選択し、両ペインに更新を通知する。
- Filesの `Actions/FileSystem/CopyItemPathWithQuotesAction.cs:ExecuteAsync` と `Helpers/UI/UIFilesystemHelpers.cs:CreateFileFromDialogResultTypeForResult`（各MIT表記）を調査。動作を参考に独自実装し、コード転記なし。
- FilesのShellNewEntryによるアプリ登録テンプレート（Office文書等）、ショートカット作成、完全なShellコンテキストメニューは今回の範囲に含まない。
- `tests/Test-NewItems.ps1` は日本語名、ファイル／フォルダー衝突、既存内容の保持、不正名の拒否を検証。GUIとExplorer間のクリップボード操作はユーザー確認。

## 実装

- `Services/ShellCopyService.cs`: 既存の専用 STA / IFileOperation をコピー・移動・削除・名前変更で共有。全対象を事前検査し、欠落した対象を含む要求は実行前に拒否する。同じ親への移動は何もしない。フォルダー自身・配下への転送とルートの操作を拒否する。
- `Services/FileClipboard.cs`: WinRT StorageItems / FileDrop / Preferred DropEffect を設定。切り取りは Move、コピーは Copy。貼り付けは Preferred DropEffect または RequestedOperation で判定する。WinRT のテストでは SetData 自体が Preferred DropEffect のストリームを読むことを確認した。
- `Views/FilePane.Operations.cs`: 一覧にフォーカスがあるときの Ctrl+C/X/V/A、Delete、F2 と右クリックメニュー。アドレス欄のテキスト編集にはファイル用ショートカットを適用しない。
- 削除前に件数確認。Shell に FOFX_RECYCLEONDELETE と FOF_WANTNUKEWARNING を渡し、ごみ箱を使えない場合の完全削除確認を残す。Shift+Delete による直接の完全削除は今回追加していない。
- コピー・移動先と元の親フォルダーを両ペインで更新。処理中のナビゲーションがある場合は更新を保留し、完了時に現在地が一致するときだけ再取得する。既存の選択をパスで復元し、名前変更後は新しい名前を選ぶ。
- 移動中のクリップボード変更をシーケンス番号で検出し、新しく設定されたデータを消さない。中断や同じ場所への移動では切り取りデータを消さない。
- `FilePane.Pane_PointerPressed`: マウス下のペインをアクティブにして XButton1 = 戻る、XButton2 = 進む。
- `MainWindow.Window_PointerPressed`: サイドバー・ヘッダー上ではアクティブペインを操作。ペイン内の処理と重複させない。Ctrl+Tab はフォーカスも切り替える。

参考: Files の `Helpers/TransferHelpers.cs:ExecuteTransferAsync`、`Utils/Storage/Operations/FileOperationsHelpers.cs`、`Utils/Shell/ShellDataObject.cs:SetClipboard`（MIT）。転記せず既存サービスを拡張。フラグ値はインストール済み Windows SDK の `shellapi.h` / `ShObjIdl_core.h` で確認。

## 検証と限界

- `Test-ShellCopy.ps1`: Downloads の専用テストデータで、実際の Shell によるコピー・移動・名前変更、Unicode、フォルダー再帰、同じ場所への移動、無効な名前、自分自身への転送拒否、コピー・削除の事前検査を確認。実削除はこのテストで行わない。
- `Test-FileDropStream.ps1`: 実際の WinRT データでコピー／移動判定、曖昧な効果を移動扱いしないこと、ストリーム位置と寿命を確認。システムクリップボードは変更しない。
- 操作を一部スキップした場合、Shell の完了は全対象の成功を意味しない。表示は「処理が完了」とし、一覧を再取得する。操作はトランザクションではない。
- GUI、Explorer との実クリップボード転送、ごみ箱への削除、UNC での確認画面、マウス実機は未検証。
- 右クリックメニューは今回追加したアプリ内操作であり、Windows 11 の完全な Shell コンテキストメニューではない。

## 実機確認

1. 左で複数選択して Ctrl+C → 右で Ctrl+V。両方の表示と内容を確認。
2. Ctrl+X → Ctrl+V で移動。元が消え、先に存在すること。同じ場所への移動で重複しないこと。
3. Explorer と両方向にコピー・切り取り・貼り付け。同名確認をキャンセルした場合も確認。
4. テスト用ファイルを F2 で改名、Delete で削除し、ごみ箱で確認。UNC の完全削除確認はキャンセルして確認。
5. アドレス欄で Ctrl+C/X/V がテキストに作用すること。右クリックが選択した対象に作用すること。
6. 左右で異なる履歴を作り、各ペインとサイドバー上で親指ボタンを押す。1回に1段階だけ移動し、反対側の履歴を変更しないこと。
