# 公開前テスト

[English](release-testing.md) | 日本語

## 提出前に実行する順番

1. **通常の自動試験を一括実行する。** WindowsのPowerShell 7で、リポジトリのルートから次を実行します。.NET 11 SDKと、PATH上の `python.exe`・`rg.exe` が必要です。初回はNuGetへの接続も必要です。

   ```powershell
   ./tests/Invoke-Tests.ps1 -Release
   ```

   提出用のバンドルを作成済みなら、その実ファイルを指定して検査します。ARM64・x64の両方について、内外のパッケージIDの一致、.NET 11、ネイティブファイルのCPU種別、ライセンス等の同梱物を確認し、バンドルのSHA-256をログに記録します。

   ```powershell
   ./tests/Invoke-Tests.ps1 -Release -StoreBundle '<提出用msixbundleのパス>'
   ```

   xUnit、全文検索、ネットワークコピー分岐、コピー競合・中断、移動などの取り消し／やり直しを実行します。`Downloads/DirTrail-TestResults/DirTrail-TestRun-Release-*` に結果一覧、各試験のログ、xUnitのTRXを保存します。途中で失敗した場合も、独立した試験は続行します。`-Release -WithoutVSTest` ではxUnitをPowerShell版の試験で代替し、xUnit専用ケースは対象外になります。

2. **インストール済み候補版のGUI試験を実行する。** 下の「インストール済みMSIXのGUI自動試験」を参照してください。クリップボードを置き換え、取り消し時にWindowsの確認画面が出る場合があります。
3. **候補版で実機試験を行う。** 下の「実機試験」に従い、Explorerとの双方向D&D、実SMB、USB・MTP、アンインストール後の復旧などを確認します。

## 自動試験（xUnit）

Windowsで.NET 11 SDK、PowerShell 7を使います。初回はNuGetへの接続が必要です。リポジトリのルートから実行します。

```powershell
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release
```

台帳のSafe・Fixtureと、C#で追加した回帰試験を実行します。Visual Studioではソリューションを開き「テスト エクスプローラー」から実行できます。本体のビルド・署名・インストールは不要で、テスト用パッケージもアプリには含まれません。

```powershell
# 専用ファイルを作らないSafeのみ
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release --filter 'Category=Safe'
# 名前で選ぶ
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release --filter 'DisplayName~DirectoryWork'
# 標準のTRX形式で結果を保存
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release --logger 'trx;LogFileName=tests.trx' --results-directory TestResults
```

BulkCollection・IncrementalRefresh・DropPolicyの3項目と追加の回帰試験は、本番ソースをリンクしてコンパイルするC#のxUnit試験です。他のSafe・Fixtureは、プロセス分離を維持してxUnitからPowerShell試験を実行します。新規の純粋なロジック試験はC#のFact/Theoryで追加します。

スクリプト試験は1件60秒で打ち切り、その子プロセスだけを終了します。静的状態や監視試験の干渉を避けるため、このプロジェクトでは並列実行しません。FixtureはDownloads内のGUID付き専用フォルダーにファイルを作成して結果確認用に残します。通常の設定や利用者のファイルを変更しません。FolderSizesは専用フォルダー内への循環ジャンクションも作成します。

Integration・Toolchain・Artifactは `tests/test-manifest.json` で管理します。個別スクリプトの引数と副作用を確認して実行してください。VSTestがtesthostとの通信で止まる環境では、次のコマンドでPowerShell版のSafeとFixtureを実行し、個別のログと結果表を保存できます。C#のxUnit専用ケースは通常のWindows環境で実行してください。

```powershell
./tests/Invoke-Tests.ps1 -IncludeFixtures -WithoutVSTest
```

出力先は既定で `Downloads/DirTrail-TestResults` です。ランナーのフォルダー名は `DirTrail-TestRun-Release-<GUID>` または `DirTrail-TestRun-Selected-<GUID>` です。`-ResultsRoot` で変更できます。実行ごとのサブフォルダーに `results.csv`、個別ログ、ファイルシステム試験用データが残ります。

DirectoryWorkはキャンセル後の枠保持・回復を確認します。実ネットワークや15秒タイムアウトの実時間試験ではありません。署名除外も判定ロジックの試験であり、Windowsのタブ表示の保証ではありません。

## GitHub Actions

`.github/workflows/tests.yml`で、push・pull request・手動実行時にWindowsのランナー上でxUnitを実行し、TRXとVSTest診断ログを保存します。別ジョブで、固定版のripgrepと生成したOffice・PDF文書を使う全文検索、コピー競合、ネットワークコピー用の処理分岐、コピー中断とステージングの後始末を試験します。ネットワークコピー分岐の試験データはローカルに作成します。これらのCI試験にGUI操作やMSIXの導入は不要です。

ローカルARM64とGitHubのWindows x64は別環境です。CIの通過は、実機のUNC・MTP・D&D・更新インストールの確認を代替しません。

### ファイル操作の回帰試験

上書き・スキップ・中断・履歴の条件違いは、本番サービスを直接呼び、専用フォルダーのファイル内容と残存状態で判定します。通常CIではコピー競合・ステージングに加え、移動とフォルダー作成・名前変更の取り消し／やり直し、コピー先を編集したときの取り消し拒否を検証します。試験用のコンソールを.NET 11 SDKでビルドし、本体と同じバージョンのRoboSharpをNuGetから復元します。PowerShell 7から同じケースを実行できます。

```powershell
./tests/Test-CopyUndo.ps1 -NonInteractiveUndo
```

`Test-CopyUndo.ps1` をオプションなしで実行すると、コピーの取り消しなどWindowsの削除確認が出るケースも実行します。`-TestRecycle` はごみ箱からの復元まで検証します。これらは試験用デスクトップで実行してください。

2026-10-28にローカルARM64で当時の29項目の通過を確認しました。GitHub Actionsの実行結果はpush後に確認します。

## インストール済みMSIXのGUI自動試験

試験環境に候補パッケージをインストールし、起動中・通知領域に常駐中のDirTrailを終了します。Windowsのロックを解除し、リポジトリのルートからPowerShell 7で実行します。

```powershell
pwsh -NoProfile -STA -File ./tests/Test-InstalledAppSmoke.ps1 -RunInteractive
```

DirTrailの既知のパッケージ名から、現在のWindowsユーザーにインストール済みの本体を検出します。候補が複数ある場合は `-PackageName` に Identity Name または PackageFamilyName を指定します。試験する版を限定する場合は `-ExpectedVersion` を追加します。

試験はDirTrailを起動し、専用フォルダーのファイルをGUIでコピー、貼り付け、取り消しします。宛先へはアドレス欄で移動し、移動後のパスと一覧の目印ファイルをそれぞれ確認します。コピーが一覧に表示されることとSHA-256の一致を確認し、取り消し後はコピーが一覧とディスクから消え、元ファイルと宛先に置いた別ファイルが変わっていないことを検証します。

試験中はキーボードとクリップボードを使用します。取り消しでWindowsの削除確認が表示された場合は、タイムアウトを失敗として記録します。既定の結果フォルダーは `Downloads/DirTrail-TestResults/DirTrail-TestRun-InstalledSmoke-WinApp-<GUID>` です。ログはその中の `evidence/smoke.log` に残ります。試験が起動したDirTrailプロセスは、試験終了時に強制終了し、終了を確認します。ARM64とx64のパッケージは各環境で実行します。

### ファイル一覧のキーボード操作

```powershell
pwsh -NoProfile -STA -File ./tests/Test-InstalledAppSmoke.ps1 -RunInteractive -KeyboardNavigation
```

対象ビルドにはファイル一覧のショートカットと左右の `PaneTabs` AutomationId が必要です。左右それぞれで Enter、Backspace、Ctrl+Enter を実キー入力で送り、一覧の目印、アドレス、タブ数を検証します。証跡は `DirTrail-TestRun-KeyboardNavigation-WinApp-<GUID>` の `evidence` に保存します。

### ランナー経由のGUI試験

GUI試験には `--data-dir <絶対パス>` 対応版が必要です。各実行で試験専用の `profile` を指定し、設定、フォルダー表示、履歴、お気に入り、ネットワーク場所、サイドバーレイアウト、メニュー候補、ログ、zoxideデータを隔離します。保存先は `run.json` の `ProfileDirectory` で確認できます。試験後もプロファイルは証跡として残ります。

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest InstalledAppSmoke
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest KeyboardNavigation
```

1回の呼び出しにつき、指定したGUI試験を1件実行します。GUI操作には WinApp CLI を使用します。展開済みの0.8.0 ARM64版が `artifacts/winapp-0.8.0-arm64-*/bin/winapp.exe` に1個あれば、その絶対パスを使用します。別の場所には `-WinApp <exeのパス>` を指定できます。実行ごとに事前にDirTrailを終了し、ロック解除済みのデスクトップで実行します。ランナーの `results.csv` と `results.json` の `Evidence` 列から、個別試験の `run.json` を参照できます。

### サイドバー表示切り替え

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest SidebarToggle
```

Ctrl+Bとツールバーによる表示切り替え、ペイン幅、フォーカス復帰、F6の非表示領域スキップ、1／2ペインとプレビューとの共存、再起動後の表示状態・保存幅・履歴の折りたたみ状態、「現在の場所をツリーに表示」を検証する。

### 全画面表示

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest FullScreen
```

F11と表示メニューによる切り替えを実モニターの矩形で検証する。左右ペインとサイドバーの維持、通常・最大化ウィンドウへの復帰、全画面表示中に終了した場合の再起動後の最大化状態・通常時の位置とサイズを検証する。

### フォーカス領域の移動

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest FocusRegions
```

左右ペインで F6 / Shift+F6 の順方向・逆方向、折りたたまれた場所・履歴のスキップ、選択状態とタブ数の維持、フォーカスのみの項目が選択されないことを検証する。通常の Tab の経路も実入力で調査し、主要領域への到達範囲を `evidence/tab-focus-route.json` に記録する。

### 削除ショートカット

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest DeleteShortcuts
```

隔離プロファイルで、Ctrl+Dによるごみ箱への移動と元に戻す操作、Shift+Deleteによる完全削除の確認・キャンセル・実行を検証します。未選択のフォーカス項目とアドレス入力中のファイルが削除されないこと、対象外のファイルが残ることも確認します。既存のごみ箱項目は変更しません。

### ファイルダイアログ連携

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest FileDialogNavigation
```

候補版をインストールし、タスクトレイを含めDirTrailを終了してからロック解除済みデスクトップで実行します。分離プロファイルと、固有名の試験文書を開いたWindows標準メモ帳を使用し、実際の「開く」「名前を付けて保存」ダイアログを自動起動します。自動表示OFF時のCtrl+G、非アクティブでの自動表示、タブ・履歴の実クリックによる移動、Ctrl+Gによる同一画面の再利用、移動先パスと目印、ファイル名保持、キャンセル、前面切替による登録解除と再登録、メモ帳の通常ウィンドウでのCtrl+G予約解除を検証します。Office等のインストールや手動操作は不要で、ダイアログの開く・保存ボタンは押しません。メモ帳は強制終了せず、照合済みの試験タブだけを閉じます。ケース別run.json、UIA情報、メモ帳のウィンドウ情報を証跡に残します。非GUIの `-Release` 試験とは別に実行します。

### 履歴の整理

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest HistoryCleanup
```

分離プロファイルに存在するフォルダーと存在しないフォルダーの履歴を用意し、履歴見出しの右クリックと「…」ボタンの両方から整理画面を開きます。確認のキャンセル、欠落した履歴だけの削除と非表示、実フォルダーの保全、履歴ツリーの更新、削除候補がなくなった場合の表示を検証します。実際の履歴やzoxideは変更しません。

### フォルダーの復元・ペインのレイアウト

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest LocationRecovery
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest PaneLayout
```

候補版をインストールし、DirTrailを完全に終了してから個別に実行します。LocationRecoveryは専用の2フォルダーを実際に開いて終了し、保存済みのパスを確認してからそのフォルダーだけ削除します。起動時・タブ切替時の警告、ステータスセンターの空状態、再作成後のボタン・F5復旧、明示的な移動失敗のエラーを確認します。実USBの取り外し検知は別途実機確認が必要です。PaneLayoutはウィンドウを通常・最大化・通常に切り替え、列・行の実際の境界、横余白をクリックしての貼り付けとハッシュ、800 DIP超のプレビュー幅へのドラッグ、保存・再起動後の表示幅を確認します。最大化しても十分な幅がない画面ではBlockedとして記録されます。両方とも隔離プロファイルを使い、通常利用の設定・履歴は変更しません。

### 左右ペイン間のドラッグ＆ドロップ

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest PaneDragDrop
```

WinApp CLIの `ui drag` に左右のファイル行のAutomationIdを渡してドロップします。0.8.0では `ui drag --help` に修飾キー指定がなく、`ui drag 1,1 2,2 --modifiers ctrl` は引数エラーでした。Ctrlを押して離す処理だけをWin32で補います。コピーの完了カードと、右ペインの一覧、宛先のSHA-256、コピー元と選択外ファイルの保全を照合します。実行中はマウスとキーボードを操作しないでください。

### エクスプローラーとの相互運用

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest ExplorerInterop
```

コピーと貼り付け、切り取りと貼り付け、Ctrl＋ドラッグによるコピーを、DirTrail と Windows エクスプローラーの両方向で確認します。試験専用のウィンドウとフォルダーを使い、各操作後に両フォルダーのファイル名と SHA-256 を照合します。切り取りではコピー元からの消失も判定します。

WinApp CLI 0.8.0 の `ui drag --help` にある画面座標指定を使います。ドラッグの始点と終点は UI Automation で確認し、ウィンドウの配置と Ctrl キーの保持は Win32 で補います。試験中はクリップボードを使用します。失敗時はそのケースのログと試験データが残ります。

## 実機試験

[実機ケース一覧](../../tests/release-cases.csv)をコピーして記録します。初期値はすべてNotRun。結果はPass / Fail / Blocked / NotRun、Evidenceはログ名・時刻・再現条件です。実データを使わず、削除・切断・登録解除は試験用の対象で行います。

環境ごとに一覧を複製し、アプリ版、ソース版、未コミット変更、OS、CPU、配布形式、表示倍率、外部ツール版を記録します。最低限ARM64とx64、MSIXと非パッケージ、ローカルとUNCを対象にします。USB/MTP、UAC無効は対応を表明する環境で追加確認します。試験のためにUACや組織設定は変更しません。

公開判定はP0を対象環境で通過し、P1の失敗・未確認事項を制限事項として判断してから行います。自動試験だけで公開可とはしません。性能は別の[計測手順](speed-comparison.ja.md)で測り、今回の試験時間を性能指標にはしません。

更新・再インストールは、起動後に一度も常駐していない状態と、×で常駐した状態の両方で確認します。新しい終了処理が有効なのは修正版を実行している次回の更新からです。旧版から修正版への更新時には旧版の終了待ちが残る場合があります。通常の×は常駐を維持します。

新規Explorer捕捉のGUI回帰試験（インストール版、隔離プロファイル、実Explorer起動。試験中は他のExplorerウィンドウを新規起動しないこと）:
```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest ExplorerTakeover
```
先取り・事後捕捉の両フックのON/OFF、新規フォルダーと選択状態の移送、元ウィンドウの消滅、既存ウィンドウ維持、OFF時の非捕捉を検証する。隔離プロファイルでは実レジストリを変更しない。インストール版の統合設定と部分登録は別途確認する。

ExplorerTakeover専用の待機上限は設定操作・フックの状態確認が5秒、捕捉結果・行表示の確認が各8秒とする。OFF時の非捕捉の観察時間5.5秒は本体の捕捉期限5秒を超えるため維持し、共通GUI待機は変更しない。

### インストール版の実レジストリ登録一貫試験

```powershell
pwsh -NoProfile -STA -File ./tests/Test-ShellIntegration.ps1 -RunInteractive -ToggleRegistration
```

強制タイムアウトのあるランナーを経由せず、明示的に直接実行する。インストール版の通常プロファイルと実際のユーザーレジストリを使用し、設定画面からフォルダー連携を切り替える。5か所のフォルダー・ごみ箱のcommandとDelegateExecute、既定動詞、通常フォルダーとごみ箱の直接起動、Explorerの捕捉、OFF時の登録復元と非捕捉、再ONを確認し、finallyで試験前の設定に戻す。証跡は `Downloads/DirTrail-TestResults/DirTrail-ShellIntegration-*/evidence` に出力される。`run.json` の試験結果と `Restoration=Pass` の両方を確認する。

設定画面を閉じ、他のファイラーの捕捉を無効にしてから実行し、試験中はロック解除済みデスクトップを操作しない。部分登録・他アプリの登録がある場合は試験を中止する。ごみ箱の中身と右クリックメニュー設定は変更しない。通常プロファイルに試験用タブと履歴が残る。プロセスを強制終了すると設定の復元は保証できないため途中で強制停止しないこと。UACの確認操作は自動化しない。通常の `-GuiTest ShellIntegration` は登録設定を変更しない。
