# 既存ウィンドウと日付ソート（2026-10-19）

## 起動要求（この調査では起動処理を変更していない）
- Files: src/Files.App/Program.cs。OpenTabInExistingInstanceは既定true。
  AppInstance.FindOrRegisterForKey / RedirectActivationToAsyncで既存側に渡す。
  新規ウィンドウ等の明示指定は別経路。
- EdenExplorer: src/core/launch.rs のacquire_or_forward / forward_paths。
  名前付きmutexとWM_COPYDATAで既存へ送信。--new-windowも提供。
  src/gui/windows/mainwindow.rs のtake_forwarded_paths後にopen_new_tabを呼ぶ。
- Waydir: windows/runner/main.cppのwWinMainでFlutterWindowを毎回生成。
  調査した起動コードでは既存インスタンスへの転送は見つからなかった。
- DirTrail: App.xaml.csのOnLaunchedが常にMainWindowを生成。
  推奨はFiles/Eden同様、起動済みなら操作中ペインの新しいタブで開く。
  既存タブの作業場所を上書きせず、明示指定時だけ新規ウィンドウにする。

## 日付グループ
- Files: Helpers/Layout/LayoutPreferencesManager.csの
  DirectorySortDirectionとDirectoryGroupDirectionは独立した設定。
  Downloadsの既定はDateCreated＋Descending。
- Eden/Waydir: 調査した一覧・並べ替え実装では同等の日付グループは見つからなかった。
- DirTrailの旧実装は作成日のグループ順を固定していた。
  今回はユーザーが示したExplorerの操作感に合わせ、更新日時ソート時は
  グループ判定もModifiedに変更。昇順=古いグループ先、降順=新しいグループ先。
  名前等のソート時は従来の作成日グループ・新しいグループ先を維持。
  グループ内は既存のフォルダー優先、その後選択した並べ替え順。
  並べ替え列変更で同じ項目順になっても見出しを再評価する。
- 確認項目: 作成日と更新日が異なるファイルを含め、更新日時の昇順/降順、
  名前順への切り替え、再入場時の設定復元。

## 操作中ペイン
「操作対象：左／右」を削除。操作中の枠3 DIP、非操作中1 DIP。
枠+内側余白の合計を3 DIPに揃え、左右を切り替えても一覧が動かないようにする。
ビルド・実画面の検証は未実施。
