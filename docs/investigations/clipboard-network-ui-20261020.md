# 2026-10-20 コピー停止・ネットワーク更新・操作表示

## 確認したログ
Downloads の DirTrail-20261019-17828.log と 20261020 の 17828 / 18884 / 4000 / 6096 / 6436。
18884: 09:05:41 43件コピー開始、StorageItem解決7991ms、SetContent8001ms、Flush31087ms。
同じログの次回はStorageItem5400ms、SetContent5403ms、Flush21448ms。
確定: UIスレッドのClipboard.Flushに約23秒/16秒。
未確定: 2→1ペイン切替そのものが止まったか。既存ログには切替段階がない。
読み込み・監視エラーは従来ファイルログに記録されず、今回の6ファイルに証拠なし。

## 実装
- FileClipboard.SetAsync / NativeFileClipboard: CF_HDROPとPreferred DropEffectを実体化してワーカースレッドで登録。StorageItem照会とClipboard.Flushを廃止。
- クリップボード競合は30ms×10回まで。成功したHGLOBALはWindowsへ所有権を渡す。失敗時の未転送メモリは解放。
- MainWindow.TogglePaneMode: 開始、レイアウト反映、保存受付、UI応答をログに追加。切替不具合の解消自体は未確認。
- FilePane.Watching: 自動更新失敗時も一覧を維持、接続状態だけ表示、30秒後に再試行。停止監視の参照を外しF5でも再生成可能に。
- LoadDirectoryAsync: background失敗はInfoBarを開かずログ記録。コピー後の自動再読込もbackgroundに変更。手動操作の失敗は従来の警告。
- FilePane.SelectionStatus: 選択イベントをまとめて下部の選択数を更新。
- FilePane.Columns: 境界12px・横サイズ変更カーソル・境界線。列が48px未満でも幅を回復可能に。既存のフォルダー別保存を継続。
- LegacyMenuCatalog: HKCRの静的verbとContextMenuHandlersを読み取り専用で一括取得。COM実体化・ダミーファイル生成なし。固定コマンドを設定候補へ、動的拡張は別一覧に。動的個別コマンドは従来どおり実メニューから学習。
- 名称: ソースのDIrTrail残存なし。既存バージョン1.0.11.0・署名者は変更していない。過去の成果物やリポジトリルートの物理名は対象外。

## 参考
Waydir lib/core/clipboard/file_clipboard.dart: パス一覧を渡す処理。
Files src/Files.App/Helpers/TransferHelpers.cs: StorageItemsを使う処理。
Files src/Files.App/Views/Layouts/BaseLayoutPage.cs: 選択数更新。
既存コードの転載なし。

## 検証
Test-ClipboardDiscovery.ps1: 独立した実サービスをコンパイル。Unicode/UNCパス往復、owner未指定の拒否、HKCR読み取りで固定76件・動的30件、空ID/重複なし。
Test-FileDropPayload.ps1: Unicode/UNC/複数パス・不正データ拒否PASS。
Test-DirectoryMonitor.ps1: 作成集中・変更・削除・連続書込み・短命tmp・停止PASS。
C#構文・XAML/XML・diff --checkを確認。アプリのビルド・実機GUI検証は未実施。
実機: UNCの複数コピー/切取→Explorer貼付、コピー後1/2ペイン切替、瞬断復帰、Ctrl+A選択数、狭い列の拡大とフォルダー再訪問。
