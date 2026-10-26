# Waydir 0.9.1依存との外向きD&D比較

## 現在の状態（2026-10-18、監視の別スレッド化後）

ユーザーによる `OleDragInputBridge` の System.Threading.Timer 化で実機動作が成功。
GetGUIThreadInfo で UI スレッドのキャプチャを確認し、同一プロセス・スレッドの
CLIPBRDWNDCLASS に通知する経路を維持する。以下の調査記録は修正前の経緯を含む。

今回の整理では、調査用 OleInputTrace の2つの入力フックと別の20ms監視タイマーを削除。
実際の入力補助用16msタイマーは維持。使われなくなったキャンセル引数・フラグも削除した。
Esc は Source.QueryContinueDrag の OLE 通知と物理キー状態で判定する。

表示の比較（コードの転用なし）:
- Waydir `lib/features/files/file_view.dart::_buildDragImage`: アイコンと単一項目名／複数件数。
- Eden `src/core/utils/widgets.rs::draw_object_drag_ghost`: カーソル付近のラベルと Grab カーソル。
- Files `src/Files.App/Views/Layouts/BaseLayoutPage.cs`: DragUIOverride.Caption でコピー／移動と対象フォルダーを表示。

本アプリはユーザー指定に合わせ、移動先パスを表示せず、件数とコピー／移動／ドロップ不可の
小さなバッジにする。操作元は外向きドラッグ中も「N 項目をドラッグ中」を維持し、終了時に消す。
下部の項目数ステータスは上書きしない。外部カーソルは引き続き OLE 標準表示を使う。
外部追従の独自ドラッグ画像は今回追加していない。

自動検証: Test-OleFileSender.ps1、Test-DropPolicy.ps1。
整理後の実際の Explorer 相互操作と表示は実機確認が必要。

## 過去の調査記録

2026-10-18。ペイン間はユーザー実機で成功。今回は外向きの比較調査であり、動作コードは変更しない。

## 比較したソース

- Waydir `pubspec.lock`: super_native_extensions 0.9.1。
- Waydir `lib/features/files/file_view.dart`: `_dragItemForPaths`、`_expandDragConfiguration`、DragItemWidget/DraggableWidget。fileUriとlocalDataを供給。
- 固定タグ `super_native_extensions-v0.9.1` の `super_native_extensions/rust/src/win32/drag.rs`: `PlatformDragContext.start_drag` → 現在のRunLoop.schedule_next → `_start_drag` → DoDragDrop。IDragSourceHelper.InitializeFromBitmapで画像を付ける。IDropSource.QueryContinueDragでEsc/左ボタン解放判定。終了時はperformed_drop_effectを優先して結果を通知。
- 同タグ `data_object.rs`: IDataObjectとIDataObjectAsyncCapabilityを実装。CF_HDROPをUTF-16で提供。SetDataをextra_dataへ保存し、GetDataでも読み出せる。performed_drop_effectはLogical Performed DropEffect→Performed DropEffectの順で読む。
- DirTrail `MainWindow.LocalDrag.cs`: LocalDragTickで外枠通過時にOleFileSender.Sendを呼ぶ。
- DirTrail `Services/OleFileSender.cs`: SendCore、Source.QueryContinueDrag、FileData.GetData/SetData。

## 差分と影響

| 対象 | Waydir側 | 現状 | 今回の停止との関係 |
|---|---|---|---|
| 開始/入力元 | Flutterのドラッグセッションから現在RunLoopへ予約 | WinUIの独自セッションからXAMLタイマー経由でOLEへ切替 | フレームワークと入力引継ぎが異なる。主な調査対象 |
| スレッド | 現在のRunLoop上 | UI STA上 | 専用STA化は撤回済み。基本方針は一致 |
| ボタン解放判定 | QueryContinueDragのMK_LBUTTON | 同条件 | 判定式の違いではなく呼び出しが来ない |
| データ | CF_HDROP、追加形式、仮想データ対応 | 実パスCF_HDROPのみ | 通常ファイル用CF_HDROPは提供でき、Explorerから取得要求も来る |
| 画像 | IDragSourceHelper | 未実装 | 見やすさの差。入力不達を解消する根拠なし |
| SetData | 保存/再提供、実行結果の判定に利用 | 解放のみで値を捨てる | 完了結果を取りこぼし得る。入力判定前の停止とは別問題 |
| 非同期 | IDataObjectAsyncCapability | 未実装 | 仮想ファイル等に重要。通常CF_HDROPの必須条件ではない |

## 最新ログの事実

14:52:26.631 DoDragDrop開始、26.632形式列挙終了、27.404物理解放。OLEの最初のQueryContinueDragは28.081で、追加押下28.077の直後。ExplorerがCF_HDROPを要求したのは28.100。終了は30.160、effect=0。途中で別座標へ移動した後に終了しており、当初の解放位置へのドロップ成功は記録されていない。

結論: 完了結果保持は改善点だが、それだけを直して「移動未実行」を解消したと扱ってはいけない。まず外向きOLEへの入力引継ぎが必要。今回の調査では根本的な配送先/不達要因までは未特定。UACの直接因果も未証明。

## 出典

- https://github.com/superlistapp/super_native_extensions/blob/super_native_extensions-v0.9.1/super_native_extensions/rust/src/win32/drag.rs
- https://github.com/superlistapp/super_native_extensions/blob/super_native_extensions-v0.9.1/super_native_extensions/rust/src/win32/data_object.rs

今回はコードをコピー/適応していない。参考リポジトリや依存は変更していない。

## 外向き対策：実入力のOLEメッセージへの補完

比較後の修正。ペイン間のLocalDragには触れず、OleFileSender.SendCoreのDoDragDrop中だけOleDragInputBridgeを有効にする。同じUIスレッドのWin32タイマー（16ms）から現在の座標とボタン・Ctrl/Shift状態を取得し、OLEが捕捉するCLIPBRDWNDCLASSへWM_MOUSEMOVEを通知する。左ボタンが離れている場合はMK_LBUTTONなしで通知し、既存のQueryContinueDragがDropを返す。EscはQueryContinueDragで物理状態も確認する。

通知対象はGetCaptureで得た、自プロセス・同一スレッド・CLIPBRDWNDCLASSの3条件を満たすウィンドウだけ。他アプリやWinUIのウィンドウには通知しない。SendInput/グローバルフック/レジストリ変更なし。Release通知後は追加通知を停止し、DoDragDrop終了時にタイマーを解除する。座標は通知先のクライアント座標へ変換する。

これはWaydirのコード流用ではなく、実機ログで判明したWinUI→OLEの入力不達を補う限定的な回避処理。OLEの内部ウィンドウクラスに依存するため、Windows更新時の互換性には実機確認が必要。対象不一致では送信せずログへ記録する。

自動検証は対象プロセス/スレッド/クラスの制限、実入力状態からDrop/継続/Escへ至る判定、Ctrl保持、負座標、CF_HDROP。OSへの実入力からExplorer転送完了までの相互運用は自動検証で証明していない。ログは `OLE input bridge ... posted=True` と最終Source completedを確認する。
