# UAC無効環境のD&D：Filesとの比較とDirTrailの対策

[English](drag-drop-uac.md) | 日本語

この文書は公開用に再構成中です。表内の詳細記録は内部保管しており、公開資料には含めません。

## 調査の発端
開発時の実機確認では、UAC無効環境でFilesのD&Dが利用できない問題があった。DirTrailでもExplorerから一覧へドラッグすると禁止カーソルになり、Eden・Waydirでは成功する状況が報告された。そこでWinUIのD&D経路とネイティブOLE経路を比較した。

これは当時の環境・版での観測であり、すべてのFiles・Windows・WinUIの版で再現するという意味ではない。「管理者として起動」「管理者グループ所属」「UAC無効（EnableLUA=0）」は区別する。UAC設定だけを唯一の原因と確定した記録ではない。

## 調査の流れ

| 段階 | 確認・変更 | 詳細 |
|---|---|---|
| Filesへの移植可能性 | WinUIのイベント到達と、StorageItems/FileDropの取得失敗を分けて調べる。データ取得クラスだけではイベント不達を解決できない | 管理者D&Dと移植可能性 |
| 受信 | DirTrailの通常画面をIDropTargetによるネイティブOLE受信へ変更。HWND・座標・ペイン判定を管理 | ネイティブOLE受信 |
| 内部・外向き | ボタンを離しても完了せず追加クリックが必要な症状を調査。専用STA案は実機で停止し撤回。内部ドラッグと外向きOLEを分離 | 入力配送の調査 |
| 外向きの改善 | 物理ボタン状態の監視を別スレッドへ移し、OLEへの入力補完を継続できるようにした。実機成功の記録あり | Waydirとの比較・改善後の状態 |

受信できない問題と、外向きドラッグがボタン解放で完了しない問題は別の段階として扱う。後者の改善をUAC問題全般の原因確定とはしない。

## 現行コードへの入口
- Services/OleFileReceiver.cs: ウィンドウへのOLE受信登録・解除
- Views/FilePane.NativeDrop.cs: ペイン内のドロップ先判定と実行
- MainWindow.LocalDrag.cs: ペイン間のローカルドラッグと外向きへの切り替え
- Services/OleFileSender.cs: IDataObject / IDropSourceとDoDragDrop
- Services/OleDragInputBridge.cs: 外向きOLEへの入力補完
- Services/DropOperationPolicy.cs: コピー／移動の効果選択

## Files側との境界
このリポジトリの記録は主にDirTrailの調査・対策を対象とする。FilesフォークにもD&D対応コードが追加されたが、その全変更・実機結果をここで網羅しているわけではない。2026-10-16の調査資料にある「Files本体は変更していない」は当日の状態であり、その後のフォーク変更を否定するものではない。

再検証では、アプリ版・Windows/SDK版・UAC設定・プロセスの権限を記録し、Explorer→アプリ、アプリ→Explorer、ペイン間を別々に確認する。セキュリティ設定を変更することを解決手順として推奨するものではない。
