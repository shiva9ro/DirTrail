# ペイン切り替え・Explorer連携

## 参考実装
- Files: src/Files.App/Actions/Show/ToggleDualPaneAction.cs / ExecuteAsync。
  Ctrl+Shift+Sで切り替え、1ペイン時はCloseOtherPaneで操作中の側を残す。
- EdenExplorer: src/gui/windows/mainwindow_imp.rs（split_view切り替え）、
  containers/topbar.rs（分割ボタン）。タブ内の副ビューを生成・破棄。
- Waydir: lib/features/panes/shell_store.dart / toggleDual, enterDual, exitDual。
  副ペインを生成、閉じるとdispose。keyboard.dartとmenus.dartから切り替え。
- DirTrailは既存の左右独立タブを壊さないよう、非操作側を非表示にして保持。
  UIボタンとFiles同様のCtrl+Shift+S。非表示側のD&Dとペイン間操作・比較は無効。
- Files: src/Files.App/Services/Windows/WindowsQuickAccessService.cs /
  GetPinnedFoldersAsyncはFrequent Places（3936e9e4-d92c-4eee-a85a-bc16d5ea0819）と
  System.Home.IsPinnedを利用。DirTrailもこの情報から取り込み、Explorer側は変更しない。
- Files: ViewModels/Settings/AdvancedViewModel.cs と
  Assets/FilesOpenDialog/SetFilesAsDefault.reg は既定マネージャー登録を提供。
  FilesはFolder/open・explore、Win+Eまで変更するが、DirTrailは通常Directoryの
  独自verbだけを登録。Win+E、仮想フォルダー、ドライブルートは変更しない。
- Eden/Waydirの調査したソースでは同等の既定マネージャー登録と
  Explorerピン留め取り込みは見つからなかった（製品全体での不存在の断定ではない）。
参考コードのコピーは行わず既存構造で実装。

## 利用
- 上部のペインボタン、またはCtrl+Shift+S。表示モードは再起動時にも復元。
- 場所の「…」→ Explorerのお気に入りを取り込む。重複は除外。
  自動追加される最近の場所や最近使ったファイルは対象外。ネットワーク先の存在確認は行わない。
  任意順なら末尾追加、通常は既存のドライブ・フォルダー順を維持。
- 設定 → Explorer連携。右クリック登録と既定化は別ボタン。
  ボタンを押すまで登録変更しない。既定変更前のHKCU/Directory/shellの値は保存。
  解除は現在もDirTrailが既定のときだけその値を復元し、後からの他アプリの変更を維持。
  手動登録を上書きしない。既存の手動登録キーはこの管理対象とは別。
- MSIXはDirTrail.exe実行エイリアス、通常EXEは現在の実行パスを使用。
  --open と絶対パスを受け、新しいウィンドウの操作ペインで開く。
- アンインストール前／通常EXE移動前には登録を解除する。

## 検証状況・実機確認
ビルド・Windows登録は未実施。XML構文と差分を確認。
1. 左右それぞれを操作対象にして1→2ペイン。タブ・履歴・選択が維持されること。
2. 1ペインで再起動。D&Dが表示ペインだけを対象にすること。
3. Explorerピン留めを2回取り込み。重複なし、UNCも追加され、Explorer側は不変。
4. 右クリック登録からスペース・日本語を含むローカル／UNCのフォルダーを開く。
5. 既定登録→解除で元の既定値へ戻ること。MSIX更新後もエイリアスから開けること。

## 2026-10-19: 登録・背景操作の修正
- 初期実装はDirectory/shellの既定verbだけを設定していた。
  明示的なopen/exploreは別経路のため、Directory/shell/open/commandと
  explore/commandも登録し、DelegateExecuteを空文字で抑止。
  変更前の値と型をshell-open-backup.jsonに保存。現在も自アプリの設定の場合だけ復元。
  FilesのFolder/open・explore登録を参考に、対象は実フォルダーのDirectoryに限定。
- MSIXにはHKCU書き込みの仮想化がある。Windows 11のExcludedKeysで
  HKCU/Software/Classes/Directory/shellのみ公開し、unvirtualizedResourcesを宣言。
  それ以外の設定・ログの仮想化は変更しない。
  https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization
  MSIXの登録機能はWindows 11以降。通常EXEは従来どおり。
  更新MSIXのインストール後、設定から再登録が必要。PC再起動を対策にはしない。
- ネットワーク復元は、前回のUNC/ネットワークドライブを起動時には開かず、
  接続待ちを避ける既存設計。ボタンをアドレス欄から一覧下の通知領域へ移動。
  対象パスを表示し「前回のネットワークフォルダーを開く」と説明。
- 右側余白40→64 DIP、一覧末尾余白8→48 DIP。左右両ペイン・全表示形式に適用。
  背景右クリック時の選択解除は既存処理を維持し、選択項目専用コマンドを非表示。
- Files: Views/Layouts/BaseLayoutPage.cs / BaseContextFlyout_Openingは背景メニューで選択解除。
- Waydir: lib/features/files/file_view.dartの背景onSecondaryTapUpは_rowAt<0で
  onBackgroundTap/onBackgroundContextMenu、項目は_handleSecondaryTapで別処理。
- Eden: src/gui/windows/containers/itemviewer.rsはtable_background_responseを先に登録し、
  項目のrow_respとは別に背景操作を扱う。
  3製品が同じ幅の余白を設けているという意味ではない。DirTrailの64 DIPは独自の調整値。
検証: XML構文・差分の静的確認のみ。ビルド、実際のレジストリ登録、GUIは未検証。
