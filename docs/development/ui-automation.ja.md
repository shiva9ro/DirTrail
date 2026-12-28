# UI自動化とアクセシビリティ

[English](ui-automation.md) | 日本語

## 設計規約

- AutomationIdはGUI自動化のインターフェース契約。新規の固定IDは英語のPascalCaseを基本とし、階層はピリオドで区切る。言語で変えず、既存IDの変更時は既存テストへの影響を確認する。
- 動的IDにはパスのSHA-256または既存モデルの識別子を使う。改名やコンテナの再利用に合わせてIDとNameを更新する。
- AutomationProperties.Nameには表示名または翻訳済みの操作名を使う。識別はID、読み上げや表示名の検証はNameを使う。
- IDを設定したコントロールが実際のUIAツリーに公開されることを確認する。固定座標やWinApp CLIが生成したselectorを永続的な識別子として使うことは禁止する。

## 識別子

| 対象 | IDまたは末尾 |
| --- | --- |
| メイン・共通コマンド | `SharedCommands`, `NewCommand`, `CutCommand`, `CopyCommand`, `PasteCommand`, `RenameCommand`, `DeleteCommand`, `CopyPathCommand`, `FolderPathCommand`, `CompareCommand`, `FolderAppCommand`, `SidebarCommand`, `PaneModeCommand`, `PreviewCommand`, `ViewCommand` |
| サイドバーの配置 | `SidebarSplitter` |
| 表示メニュー | `View.FullScreen` |
| ペイン本体 | `Pane.Left`, `Pane.Right` |
| ペイン内 | `FileList`, `AddressCrumbs`, `EditAddress`, `AddressEditor`, `PaneTabs`, `BackButton`, `ForwardButton`, `ParentButton`, `RefreshButton`, `ToggleFilterButton`, `FilterBox`, `PaneStatus`, `SelectionStatus`, `LoadingIndicator`, `LocationWarning`, `LocationRetry`（フォルダー利用不能・自動更新一時停止時に表示）、`ClosePaneButton`, `ResetTabs`（タブのコンテキストメニューを開いた際に付与） |
| ファイル行 | `Pane.Left.FileItem.{SHA256}`, `Pane.Right.FileItem.{SHA256}` |
| 場所ツリー | `Sidebar.Places.Left`, `Sidebar.Places.Right`, `Sidebar.Places.Heading`, `Sidebar.Places.ToggleBranches` |
| 場所項目 | `Sidebar.Places.Item.Home`, `Sidebar.Places.Item.PC`, `Sidebar.Places.Item.Favorites`, `Sidebar.Places.Item.Network`, `Sidebar.Places.Item.RecycleBin`, `Sidebar.Places.Item.{Kind}.{SHA256}` |
| 履歴 | `Sidebar.History.Tree`, `Sidebar.History.Heading`, `Sidebar.History.ToggleBranches`, `Sidebar.History.Menu`, `Sidebar.History.Search`, `Sidebar.History.Item.{SHA256}`, `Sidebar.History.Cleanup`, `Sidebar.History.CleanupDialog.{Status,Message,Confirm,Cancel}` |
| ステータスセンター | `StatusCenterButton`, `StatusCenter.Flyout`, `StatusCenter.Operations`, `StatusCenter.ClearCompleted` |
| 操作カード | `StatusCenter.Operation.{id:N}` |
| 操作カード内 | `Title`, `State`, `Summary`, `Progress`, `Details`, `ToggleDetails`, `Cancel`, `Dismiss` |

ペイン内の末尾には `Pane.Left.` または `Pane.Right.` を、操作カード内の末尾には同じ操作の `StatusCenter.Operation.{id:N}.` を付ける。メインの共通コマンドは既存のXAML名による識別子で、実際の公開はGUI契約試験で確認する。ペイン本体、TreeView、FlyoutのStackPanel、カードのBorderは、IDを設定しても独立要素として公開されるかは未確認。

ハッシュはモデルのパス文字列をUTF-8でエンコードし、SHA-256を大文字16進64桁にする。大文字・小文字、UNCとドライブ割当、通常パスと長パス接頭辞付き表記など、同じ実体でも入力文字列が異なればIDは異なる。拡張子の表示設定はNameに反映し、IDはパスが同じ限り維持する。試験側は本体のコンバーターに依存せず独立に計算する。

- `C:\Trial\日本語.txt` の左ペインの行は `Pane.Left.FileItem.FF22111373BA3898FD54D99A8CAF3E6831998861A3B0EF18E266269943C4A03A`。右ペインの行は同じハッシュに `Pane.Right.FileItem.` を付ける。
- 同じパスのお気に入りは `Sidebar.Places.Item.favorite.FF22111373BA3898FD54D99A8CAF3E6831998861A3B0EF18E266269943C4A03A`、履歴は `Sidebar.History.Item.FF22111373BA3898FD54D99A8CAF3E6831998861A3B0EF18E266269943C4A03A`。場所の `{Kind}` は既存モデル値。パスのない所定の枝は表の固定IDを使う。その他のセクションは `Sidebar.Places.Item.Section.{SHA256}` とし、元のセクション名をハッシュ化する。同じ種別とパスが複数の枝・左右にある場合はツリー・枝・表示状態で検索を絞り、一意であることを確認する。
- GUID `00112233-4455-6677-8899-aabbccddeeff` の状態は `StatusCenter.Operation.00112233445566778899aabbccddeeff.State`。同じ操作では処理中から完了までGUIDを維持する。

## 設定の自動保存に関するID

- `Settings.ExternalApp.`: `DisplayName`, `ExecutablePath`, `Arguments`, `Browse`, `CheckExecutable`, `Error`
- `Settings.History.`: `Limit`, `LimitError`, `TrimConfirmation`
- `Settings.UnsavedChanges`, `Settings.ResetConfirmation`

- `Settings.WindowsIntegration.FileDialogAutoShow`：補助画面の自動表示トグル。Ctrl+Gは設定にかかわらず利用できます。
- `FileDialogPicker.Root`、`FileDialogPicker.Query`、`FileDialogPicker.Results`、`FileDialogPicker.History`、`FileDialogPicker.Close`、`FileDialogPicker.Status`：統一補助画面。検索欄が空の場合はResultsにタブ、Historyに履歴を表示し、検索時はお気に入りを含む全候補をResultsに表示します。

各確認ダイアログの主ボタンと閉じるボタンには、ダイアログのIDに `.Confirm` または `.Cancel` を付けます。[SET-001〜020の試験仕様](settings-autosave-tests.ja.md)を参照してください。

## GUI操作と契約の検証

GUIを起動しないロジック契約は、実行を承認した環境で `dotnet test tests/DirTrail.Tests/DirTrail.Tests.csproj --filter FullyQualifiedName~AutomationContractTests` を実行する。固定の期待ダイジェストとパス変更通知を検証し、GUID書式と固定のペインIDはソース契約として検査する。このコマンドはビルドを伴う。

主環境はWindows Home ARM64、.NET 11、PowerShell 7.6.10、WinApp CLI 0.8.0 ARM64。専用の対話ユーザープロファイルを使い、起動済みの別個体への転送が起きない状態にする。候補ビルドの実行ファイル、PID、HWND、CLIバージョンを記録する。CLIの `winapp ui --help` と各サブコマンドのヘルプで使用可能な引数を確認し、対象ウィンドウのツリーをJSONで保存する。フライアウトも対象に含め、必要に応じて対象アプリに属するポップアップを確認する。

操作前に対象ウィンドウとフォーカスを確認する。UIA Invokeと実マウス・キーボード入力は実行経路を区別して記録する。動的selectorは取得直後の操作に限り、展開・再描画・ナビゲーション後に取り直す。非表示または未実体化の行は検索結果に出ないことがある。スクロールで実体化してから採取する。

ファイル操作は元・先の実ファイル名、種類、内容ハッシュなどで独立に検証する。試験データと証跡は別ディレクトリに置く。ステータスセンターを閉じると `OperationCenter.DismissDisplayed(_reviewedResults)` により確認済みの結果が消去され、確認済み集合もクリアされる。詳細の値や画面・UIA JSONは閉じる前に取得する。

| ケース | 操作と合格基準 |
| --- | --- |
| UIA-001～003 | 2ペインで両FileListとタブ・主要ボタンをそれぞれ一意に取得。左右のEditAddressを順に操作し、対応するAddressEditorがフォーカスを持つことを確認。 |
| UIA-004～008 | 拡張子付きの日本語ファイルと、別フォルダーの同名ファイルを用意。Name、独立計算したID、左右差、改名前後のIDとNameを照合。表示形式・拡張子設定を変えてIDを照合し、長い一覧を往復スクロールして新しく実体化した行に旧ID・旧Nameが残らないことを確認。 |
| UIA-009～010 | 同一フォルダーをお気に入り・通常枝・左右の場所ツリー・履歴に表示。展開・折りたたみとスクロールの前後でツリーと項目のID・Name・検索範囲内の一意性を確認。内部のListControlだけが見える場合は、公開ノードと親子関係を記録。 |
| UIA-011～016 | 専用データの操作を2件実行。フライアウトを開き操作一覧、Title、State、Summaryを取得。詳細を開きDetailsを採取して閉じる。処理中にProgress・Cancelが表示される条件で採取し、別操作のGUIDが異なることと、同じ操作の処理中・完了時のGUIDが同じことを確認。Flyout・カードの親要素が現れるかも記録。表示を捕捉できなければ未確認。 |
| UIA-017～020 | 左右それぞれを残すペイン切替、再起動、日本語・英語の切替を実施。表示対象のIDが維持され、翻訳対象のNameが言語に応じて変わり、既存の主要共通コマンドを取得できることを確認。 |

各ケースに前提条件、ターゲット、操作、期待値、実測、証跡、Pass / Fail / Blocked / NotRunを残す。親ノードが未公開の場合は子IDを直接指定し、一意に取得できるかを確認する。ツリーIDや親ノードが必要な場合は、Peer・内部ListView・Control Viewを確認したうえで、必要な改修を別途提示する。恒久的なGUIケースの実装先は後続の共通基盤で決める。

## 性能回帰の比較手順

[既存の測定手順](speed-comparison.ja.md)と `tests/New-SpeedComparison.ps1` を利用する。独立プロファイルで同じARM64構成、同じローカル試験フォルダー（1,000件と10,000件）、表示形式・並び順・グループ・ウィンドウサイズを使う。UIA導入前のコミットと現在の候補を基準比較し、今回追加分だけを分ける場合は追加直前のコミットも比較する。

ウォームアップを1回行って除外し、以後は旧→新／新→旧を交互に各6回測る。ウォームと、実際に条件を揃えられたコールドを別集計する。試験データ生成直後をコールド扱いしない。UIAクライアントを接続しない通常利用を測り、接続時を別条件として比較する場合は両版に同じ操作を行う。

初期表示（ナビゲーション開始から一覧の初回表示まで）、一定量の往復スクロールとコンテナ再利用、同一のフォルダー間移動、同一変更の反映・一覧更新を測る。列挙・一覧反映・アイコン描画を区別し、同じ区間でプロセスの作業セット、GCヒープ・割り当て、世代別GC回数を記録する。取得できない指標は空欄と理由を記録する。中央値、各回の値、順序、キャッシュ条件、診断の有無を残す。実測で低下を確認するまでは、ハッシュのキャッシュ化などの最適化は加えない。

- `Settings.Page.WindowsIntegration.FirstControl`：既定フォルダー登録とExplorer捕捉の統合トグル。Windowsへの登録ができないプロファイルでは同じIDで捕捉のみを切り替える。
