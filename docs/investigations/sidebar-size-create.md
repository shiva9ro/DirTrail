# サイドバー・Shellメニュー・容量・新規作成（2026-10-19）

## 実装した範囲
- 「場所」と「履歴」横は枝を折りたたむ専用ボタン。「お気に入り」「ネットワーク」見出しに＋を配置。
- お気に入り見出しの右クリックでExplorerのお気に入り取り込み。「現在の場所をツリーに表示」はペイン空白部分の右クリック。
- 空白部分では選択項目用の旧Shellメニュー・固定した旧メニュー項目を列挙しない。現在のフォルダー自身を選択項目の代わりに渡さない。選択した項目上の7-Zipは維持。
- 容量は選択フォルダーの右クリック、または詳細のサイズ欄から明示取得。未計算のフォルダーに「計算」と表示。
- 再帰走査は全ペインで最大1件、ナビゲーション用ワーカーと分離。中止・フォルダー移動でUIへの反映を止める。OS内のSMB応答待ちは強制終了せず、戻るまでワーカー枠を保持する。
- ファイル内容は読み取らず、列挙で得たLengthを合計。隠し項目も合計。再解析ポイントには入らず、アクセス拒否・消失等とともに「一部」と表示。
- 計算結果はペイン内で最大256件保持。ツールチップに計算日時を表示。自動再走査・全フォルダー自動取得はしない。サイズソートにも反映。
- 新規作成はEden方式。重複しない名前で実体を作成してから、詳細・一覧・アイコン表示の名前欄を編集。Enterまたはフォーカス移動で確定、Escで名前変更を中止（作成済み項目は残る）。
- 同名作成は原子的に失敗させ、連番で再試行。既存ファイル・フォルダーを上書きしない。通常表示時にはTextBoxを生成しない。
- 新規作成の成功InfoBarを廃止。作成した項目を表示するため、一覧フィルターは解除し、フォルダー作成時は「ファイルのみ」を解除する。

## 削除の質問への回答
今回、DeleteSelectedAsyncの独自確認は変更していない。
ShellCopyService.Executeの削除フラグはFOFX_RECYCLEONDELETEとFOF_WANTNUKEWARNING。
通常のごみ箱移動を優先し、ごみ箱を使えず完全削除する場合にWindowsへ確認表示を要求している。
USB接続という条件だけではなく、Windowsがその対象をリサイクルできるかで決まる。
独自確認を将来省いても、このフラグは維持する。

[Microsoft: SetOperationFlags](https://learn.microsoft.com/ja-jp/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperation-setoperationflags)

## Waydirとの違い
参照: ../Waydir/lib/features/navigation/navigation_store.dart
- startCreate: pendingCreateに仮項目を置いて一覧内編集。
- _commitCreate: 名前確定・重複チェック後にcreateDirectory。
- cancelRename: pendingCreateを破棄。確定前にEscなら作成しない。
Edenの ../EdenExplorer/src/gui/windows/mainwindow_imp.rs / create_new_folder は先にcreate_dir、次にrename_stateを設定。
今回のユーザー指定はEden方式。

## 検証
- Test-FolderSizes.ps1: 再帰合計、空フォルダー、消失フォルダー、自己参照junctionの除外、中止、再計算。
- Test-NewItems.ps1: 日本語名、不正名拒否、既存内容保護、5件同時作成時の連番、ファイル/フォルダーの異種衝突。
- C#構文解析・XAMLのXML解析。これらはアプリのビルドや実画面確認の代わりではない。
- アプリのビルド・MSIX作成・GUI操作は実施しない。

実機確認対象: サイドバー＋と見出し右クリック、空白には7-Zipが出ず項目上には出ること、容量取得/中止、各表示形式で新規作成→Enter/Esc/名前重複時の操作。
