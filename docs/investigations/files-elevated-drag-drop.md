# Filesの管理者D&DとDirTrailからの移植可能性

調査日: 2026-10-16。Files本体は変更していない。

## 結論

FileDrop形式の送受信は2クラスを移植しやすい。しかし、管理者モード固有のイベント配送問題を解決した独立クラスが現行DirTrailにあるわけではない。
過去の実機成功は重要だが、両プロセスのIntegrity Level・UAC状態・アプリ版を揃えた比較ログは今回確認できていない。成功を管理者D&D全般への対応済みという根拠にはしない。
「管理者として起動」「EnableLUA=0」「管理者グループ所属」は同義ではない。

## 移植対象と依存

| DirTrail | 役割 | Filesへの適用 |
|---|---|---|
| Services/FileDropPayload.cs: Create / Parse | DROPFILESバイト列の生成・検証、.NETのみ | 名前空間変更で利用しやすい。Unicode実パス専用 |
| Services/FileDropData.cs: CreateStream / ReadAsync / ReadStreamAsync | DataPackageとWinRTストリーム、上記クラスに依存 | FileDrop優先取得を実ファイル用経路へ移植 |
| Views/FilePane.xaml.cs: FileList_DragItemsStarting | FileDrop即時提供＋StorageItems遅延提供 | ListedItemから実パスへ変換するアダプターが必要 |
| 同: FileList_DragEnter / DragOver / Drop | 非同期取得の再利用、キャンセル世代、効果選択、実行 | UI状態・コピー処理との結合がある。丸ごとコピーしない |
| Services/DropOperationPolicy.cs | 同一ドライブ・修飾キー・許可効果 | Files既存のZIP・リンク等の仕様を維持するため置換不要 |
| Services/NativeOleDropTarget.cs | 診断用IDropTarget | 製品用の左右ペイン受信クラスではない |
| Services/OleDropDiagnostic.cs | 診断用HWND作成、OLE/legacyモード | MainWindow_Activatedの明示的診断引数時のみ。通常経路では未使用 |

Files側:
- src/Files.App/Views/Layouts/BaseLayoutPage.cs: FileList_DragItemsStarting。実パス通常表示はShell IDList、その他はStorageItemsを設定。
- src/Files.App/ViewModels/Layouts/BaseLayoutViewModel.cs: DragOverAsync / DropAsync。WinUI DragEventArgsを使用。
- src/Files.App/Utils/Storage/Operations/FilesystemHelpers.cs: HasDraggedStorageItems / GetDraggedStorageItems。StorageItems一般例外時にreturnし、後段FileDropへ到達しない。
- 項目上、一覧背景、タブ、サイドバーにもD&D経路がある。一覧のみの変更を全領域対応とはしない。

参考:
- EdenExplorer/src/gui/windows/dragdrop.rs: WindowDropTarget、RegisterDragDrop、DoDragDrop。ネイティブOLE経路。
- Waydir/lib/utils/drag_drop.dart: pathsFromSession。super_drag_and_drop経由で独自形式/fileUriを取得する。C#クラスとして直接移植できない。

## 最小の検証順

1. 同じPC・同じフォルダーでDirTrailとFilesの通常/管理者起動を記録。Explorer→アプリ、アプリ→Explorer、アプリ内部を別々に試す。OS・SDK・アプリ版、各プロセスの実際の権限を記録する。UACやポリシーは変更しない。
2. FilesのDragItemsStarting、DragEnter/DragOver、Drop入口をログ化。取得前後の形式・件数・HRESULTも記録する。大量のDragOverログは避ける。
3. イベントが到達する場合: 実パスの受信をFileDrop優先にし、StorageItems失敗でもfallback可能にする。DragOverのdeferralをfinallyで必ず完了する。外向きは既存Shell IDListを維持しFileDropを追加する。仮想項目・ごみ箱・ZIPは従来経路を維持。
4. 到達しない場合: データ形式の移植では改善しない。HWND所有関係、STA、WinUI側の登録、プロセス権限差を調査。その後にネイティブOLE受信を検討する。既存HWNDへの無条件Revoke/Registerは行わない。

第3段階は小規模な変更で試せる。第4段階は製品用の受信領域・座標変換・破棄・スクロール・タブ切替・WinUIとの共存が必要であり、診断クラスをコピーするだけでは完了しない。
診断のChangeWindowMessageFilterExはlegacy WM_DROPFILESの実験用であり、OLE/WinUI全般の解決策とは扱わない。

Microsoft一次情報:
- https://github.com/microsoft/WindowsAppSDK/issues/4433 は管理者モードでの並べ替えD&Dクラッシュ報告で、別issueへ誘導して閉じられている。
- https://github.com/microsoft/microsoft-ui-xaml/issues/7690 が昇格アプリ内D&D問題を追跡。これだけで手元Filesの原因や現行SDKの再現を確定しない。

## 他の残件

ZIP内蔵は追加しない。圧縮・展開は7-Zipでの操作に統一する方針。既存Windowsメニューに7-Zipが登録されていればそこから利用できるが、その端末の登録状態は実機確認が必要。
今回追加: 左右の表示項目の差分選択、6アプリ共通の速度比較用データ作成・記録・集計。
残り: 一括リネームと取り消し、操作進捗/結果、検索結果の複数操作、ごみ箱一覧/復元。比較の再帰走査・内容ハッシュ照合は今回未実装。
