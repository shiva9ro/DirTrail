# 列幅・タブ機能と上部構成案

## 今回の実装

- 詳細列の3つの境界をドラッグして隣接列の比率を変更。ダブルクリックで初期幅へ戻す。各列48px以上の範囲で操作し、全体幅に合わせて伸縮する。
- フォルダー表示設定にColumnWidthsを追加。古い設定には既定値が適用される。タブ切替でも列幅スナップショットを保持。
- タブ右クリックで同じ場所を複製、閉じたタブを再表示。閉じたタブの履歴はアプリ実行中のみ。
- 左右のタブ一覧・選択位置を既存のセッション設定に保存。起動時は従来の選択場所初期化後に非選択タブを追加し、非選択タブのディレクトリは列挙しない。
- 再起動時の選択タブは従来のフォルダー設定から復元。タブ内の戻る・進む履歴、選択ファイル、スクロール位置は再起動では復元しない。
- 上部の配置は未変更。layout-options.htmlに概略3案を作成。

## 参考と候補

- Files: UserControls/Toolbar.xamlのContextCommandBar/BaseCommandBar、NavigationToolbar.xaml。移動と操作を分ける。A案は共通操作を維持しアイコン化と余白で整理。
- Waydir: lib/features/navigation/toolbar.dartのPaneLocationBar/_RightActions。480未満で補助操作を収納。lib/features/tabs/tabs_store.dartのfromPathsも参照。
- Eden: src/gui/windows/containers/itemviewer_navbar.rsのdraw_itemviewer_navigation_bar、itemviewer.rsのresizable/set_column_width。アイコン中心の移動欄と列幅調整。
- Explorer: Microsoft公式File Explorer案内（https://support.microsoft.com/en-us/windows/experience/fileexplorer/file-explorer-in-windows）。B案は場所→操作→一覧の流れを左右独立タブへ適用した独自案で、Explorerそのものの複製ではない。
- C案は共通操作列をなくす。従来のユーザー希望との違いが大きいため選択されるまで実装しない。

## 検証・残作業

git diff --checkとXAML XML構文の確認のみ。ユーザーの方針に従いビルド・GUI確認は未実施。
確認対象: 列ヘッダーと行の境界一致、スクロール後の列幅、左右同一フォルダー時の独立性、再起動時のタブ順序、閉じたタブ再表示、UNC未接続時の復元。
一括改名・改名Undo・左右比較は未着手。既存のコピー/移動Undoには変更なし。

## 採用: Filesベース（共通操作を維持）

ユーザー選択により、共通操作列は左ペインの左端にそろえて維持。FilesのContextCommandBar/BaseCommandBarに倣い、左のファイル操作と右の並べ替え・表示・検索を分離。新規作成は文字付き、切り取り・コピー・貼り付け・改名・削除はツールチップ付きアイコン。補助操作は既存メニューに残す。
操作列を囲む枠と上下の余白、各ペインのアドレス周囲の余白を追加。左右独立タブは継続し、Filesのタブ構成そのものには変更しない。ビルド・GUI確認は未実施。XAML XML構文と差分チェックのみ実施。
