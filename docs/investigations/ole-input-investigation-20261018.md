# 追加クリックが必要な問題：14:26の実機ログ

対象: Downloads/DirTrail_native_drop.txt、PID 30284、UI thread 11108。

## 確認できたこと

- 14:26:23 Explorer起点のDropは完了（約239ms）。
- 14:26:25.762 自アプリからDoDragDrop開始、25.768 EnumFormatEtcに到達。最初のQueryContinueDragは28.984（約3.2秒後）。
- 14:26:36.418 次のDoDragDrop開始、36.420 EnumFormatEtcに到達。最初のQueryContinueDragは38.372（約1.95秒後）。
- 後者のボタン入力記録は38.375 WM_LBUTTONDOWN、40.065 WM_LBUTTONDOWN、40.066 WM_LBUTTONUP。記録されたイベントのageMsは15～16ms。これら自体が数秒間古いイベントだったという証拠はない。
- 40.070 Move開始、40.288完了（約218ms）。一覧更新より前、OLE入力処理段階で待っている。
- GetCaptureは開始前に0。XAMLキャプチャが残っていたという前の説明は、この記録からは裏付けられない。
- keys=0時physicalLeft=Trueは、追加クリック時に観測された不一致。これ単独で入力システムの故障やUACの影響は証明できない。

## 診断の限界と今回の変更

旧WH_GETMESSAGE診断はPM_REMOVEだけを記録していた。moves=0を根拠にマウス移動が全く届かないと結論してはいけない。PM_NOREMOVEも上限付きで記録するよう変更した。EnumFormatEtcも入口だけだったので、SHCreateStdEnumFmtEtcから戻ったことを確認できる出口ログを追加した。

動作方式は変更していない。UAC・レジストリ・入力イベントの書き換えも行っていない。

## 原因候補（未確定）

自アプリの開始経路はPointerMoved→DispatcherQueue.TryEnqueue→OleFileSender.Send→DoDragDrop。ネイティブOLEの入力待機とWinUI側入力処理の接続を調べる。EdenのWindowsDragDropBackend.begin_file_dragとIDropSource終了条件は確認済みで、終了条件は同じ。FilesのBaseLayoutPage.FileList_DragItemsStartingはWinUI起点であり、現在の混成経路とは異なる。

UAC無効が関連する可能性は残るが、このログだけでは断定不可。Explorer受信が成功していること、同一プロセスのペイン間でも起きることから、単純なプロセス間権限差だけでは説明できない。

## 14:30 再検証と最小変更

- EnumFormatEtc returningが記録され、12.394978→12.395231、23.562411→23.562727で返っている。形式列挙の停止は否定できる。
- 12.394に開始したOLEは21.470のEscまで残り、終了判定時keys=1/physicalLeft=False。33.177開始の回も39.879のEsc時に同じ状態。物理ボタン解放がOLEの判断に反映されていない。
- 成功した23.561開始の回では25.108と26.478にDOWN、26.479にUPを記録し、26.480から約79msでMove完了。記録されたマウスイベントのageMsは0。
- 2回の中止では移動メッセージが診断に記録されず、PM_NOREMOVEにも記録なし。1回目にはWM_MOUSEMOVEが1件あり、その時点でkeys=0の終了判定に進んでいる。

確定できるのは自アプリ起点のOLE入力追従が不十分なことまで。WinUIキューコールバック内でDoDragDropを実行する呼出位置を原因候補として、開始のみNativeDragDispatchの一回限りのWin32タイマーへ変更。同一UIスレッド/STAのまま、XAMLキュー処理の外から呼ぶ。受信登録、データ形式、移動処理、UACは変更していない。実機での改善は未確認。新経路はログtrigger=NativeMessageで識別する。

GetDataの同一形式への繰り返し問い合わせは一操作内で一回だけ記録し、調査ログによる同期ディスク書込を減らした。

## 診断 version=2 と再現操作

14:32～14:35でNativeMessage開始でも症状継続。開始をWinUIキュー外へ出すだけでは解消しなかった。

追加診断は動作を変えず、OLE実行中に(1)バックグラウンドから20ms間隔で物理左ボタンを監視し状態変化だけ記録、(2)同じUIスレッドのWH_CALLWNDPROCでウィンドウへ渡るマウス/ポインター/捕捉変更を記録、(3)既存WH_GETMESSAGEとQueryContinueDrag記録を比較する。入力注入やセキュリティ変更はない。記録は時刻付きでバッファしOLE終了時に書く。監視は終了時に解除する。20ms未満の押下は見逃し得るため、再現では各段階を数秒保つ。

テストは不要なファイル1個で一回のみ。別フォルダーの反対ペインの空白へ押したまま移動、2秒静止して離す。追加クリックせず3秒待つ。未完了ならEscで中止しログを確定する。

物理解放が記録されるのにウィンドウ側UPがない場合は入力経路/捕捉、UPがウィンドウ側まで届くのにOLE終了に進まない場合はOLE側入力処理を重点確認する。フックが取得できない/同スレッド外へ配送される等、診断範囲外の場合はその事実を報告し、同じテストを繰り返させない。

## 14:38～14:39の結果と送信側対策

物理解放41.761→Esc50.183、02.003→Esc05.194。2回ともOLE中のUIスレッドにマウス/ポインター移動と解放が記録されず、終了時のCLIPBRDWNDCLASS捕捉解除だけが記録された。入力の配送先そのものは未特定だが、同一UIスレッド上の呼出位置変更は解消につながらなかった。

対策: OleFileSender.SendAsyncで操作ごとに専用STAを作り、OleInitialize、IDataObject/IDropSource生成、DoDragDrop、OleUninitializeを全てそのスレッド内で完結させる。UI側はawaitしWinUI入力処理を継続する。パスはスナップショットで渡し、UI要素をワーカーから操作しない。完了後の更新はUIへ戻って行う。二重送信は全ペイン共通のフラグで防ぎ、送信中の閉じる操作とダブルクリックによるオープンを抑止する。無効だったNativeDragDispatchは削除。受信登録・ドロップ先判定・ShellCopyServiceは維持。

診断識別子: trigger=StaWorker、Source worker apartment=STA。診断version=2も送信ワーカー側で実行されるため、以前のUIスレッド監視とは監視対象が変わる点に注意。実機での解消はまだ未確認。

自動検証: 送信ワーカーが呼出元とは別のSTAで動くこと、完了結果と例外の伝達、既存CF_HDROPデータと終了条件をTest-OleFileSender.ps1で検証。

## 専用STA撤回と参考実装に合わせた経路分離

専用STA版は実機で固まったとの報告。14:42のログもworkerでEnumFormatEtc returning以降に進んでいない。専用STA処理とそのテストは撤去した。スレッド単体のテスト成功はGUI相互運用の証明にならない。

改めて確認した実装:
- Eden `src/gui/windows/mainwindow.rs` 約983～1032: primary_view.drag_stateが有効かつpointer_inside=falseで `WindowsDragDropBackend.begin_file_drag` を呼ぶ。内部ドラッグと外向きOLEの開始タイミングを分けている。
- Eden `src/gui/windows/dragdrop.rs` `begin_file_drag`: 現在のスレッドでDoDragDrop、QueryContinueDragはEsc/左ボタン解放を使用。
- Waydir `lib/features/files/file_view.dart` `_dragItemForPaths` / `_expandDragConfiguration`: localDataにpathsを保持し、fileUriも提供。DropRegion.onPerformDrop→`lib/utils/drag_drop.dart` `pathsFromSession` はまずlocalDataを取得する。
- Waydirのpubspec.lockはsuper_native_extensions 0.9.1。Windowsネイティブ実装はリポジトリに同梱されていないため、上流mainの `super_native_extensions/rust/src/win32/drag.rs` も参照。PlatformDragContext.start_drag→RunLoop.current.schedule_next→_start_drag→DoDragDrop。別STAを作らず、画像はIDragSourceHelperで提供。上流mainを確認したもので、固定版0.9.1との完全一致は未検証。

変更: `MainWindow.LocalDrag.cs` で同一ウィンドウ内のセッションを保持。UIの16msタイマーで実座標・ボタン状態を読み、既存のNativeDropEffect/NativeDropを使ってペイン/フォルダーへのコピー・移動を行う。外枠を越えた場合のみUIスレッドでOleFileSender.Sendへ切り替える。新規のネイティブ依存やコード流用はない。Explorerからの受信は変更しない。

実機確認対象はローカルセッションの解放時処理と、外枠通過時のOLE入力引き継ぎ。外向き改善は未確認。ログは `Local session begin` と `Local session crossing window boundary -> OLE UI source` で区別する。
