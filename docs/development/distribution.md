# 配布ビルド

## Visual StudioでMSIXBundleを作成する

DirTrail.slnxを開き、プロジェクトの「パッケージ化と公開」から「アプリ パッケージの作成」を使用します。署名証明書を選び、Release、x64とARM64、バンドル生成を確認してください。

署名証明書のSubjectはPackage.appxmanifestのPublisher（現在CN=shiva9ro）と一致させます。プロジェクトに保存された証明書の拇印は開発環境固有です。別の開発環境では使用する証明書に変更してください。署名には秘密鍵付き証明書が必要で、cerだけでは署名できません。秘密鍵・PFX・パスワードをGitに含めないでください。

自己署名版を別PCに導入する場合、そのPCで公開証明書を信頼登録する必要があります。組織の端末では管理方針に従ってください。

## スクリプトで作成する

PowerShell 7、.NET SDK、Windows SDKのMakeAppx・SignToolが必要です。リポジトリのルートから実行します。バージョンは配布する版に置き換えてください。

    ./scripts/package.ps1 -Version 1.0.0.0 -CertificateThumbprint '証明書の拇印'

出力先はartifacts/DirTrail-バージョン-日時-識別子/releaseです。x64・ARM64のZIPと、両アーキテクチャのMSIXBundleを作成します。ZIPだけなら「-Format Zip」、Bundleだけなら「-Format Msix」を指定します。証明書を指定しない場合、Bundleは未署名となり、通常のインストールには使えません。

ZIPはフォルダー全体を展開して使用します。EXEだけを取り出さないでください。外部検索ツールは別途用意します。同梱する場合はCPU構成と再配布条件を確認してください。

## 更新・配布前の確認

更新版は4桁のバージョンを増やし、Package IdentityとPublisherを維持します。生成成功だけでは配布物の動作を確認できません。

- x64・ARM64それぞれのインストールと起動
- 既存版から更新したときの設定・履歴の引き継ぎ
- ExplorerとのD&D、右クリック拡張、ネットワーク接続
- 外部ツール未導入時の動作と、オフラインでの起動

Visual Studioで作成したMSIXBundleには実機利用の実績があります。スクリプトで生成する各形式については、配布する版ごとの確認が必要です。この資料の整理時にビルド・署名・インストールは実施していません。

通常の開発は[ビルド・テスト](getting-started.md)を参照してください。


## 知人・テスター向けの初回導入

Visual Studioのサイドロード用パッケージ生成時、標準のAdd-AppDevPackage.ps1が出力されるフォルダーへInstall-DirTrail.cmdを自動コピーします。原本はscripts/Install-DirTrail.cmdです。通常のdotnet runや非パッケージビルドではコピーしません。

AppPackages/DirTrail_<バージョン>_Testフォルダー全体をZIPにして渡し、受け取った側はすべて展開してInstall-DirTrail.cmdをダブルクリックします。MSIXBundle、CER、Add-AppDevPackage.ps1、Add-AppDevPackage.resources、Dependencies（生成されている場合）を一緒に保持してください。PFXや秘密鍵は配布しません。

CMDはWindows標準のWindows PowerShellからSDK生成のスクリプトを呼びます。PowerShell 7の追加導入は不要です。標準スクリプトが署名とCERの一致確認、必要な証明書登録、依存パッケージと本体のインストールを行います。初回は確認や管理者承認が必要です。CMDを「管理者として実行」せず、利用するユーザーで通常起動してください。証明書登録のみ標準スクリプトが昇格します。

実行前にコピーなどを完了してDirTrailを終了してください。標準スクリプトのAdd-AppxPackageは更新対象アプリを終了する指定を含みます。テレメトリー送信はSkipLoggingTelemetryで無効にしています。標準スクリプト自体は変更しません。

同じ証明書が信頼済みで依存関係が揃っていれば、次回はMSIXBundle単体のダブルクリックでも更新できます。古いApp Installer等で開けない場合にもCMDから導入できます。

この自動コピーはVisual Studio/SDKのサイドロード出力用です。独自のscripts/package.ps1は標準PS1を生成しないため対象外です。標準PS1は証明書の導入が必要な場合に使用します。既存のInstall-DirTrailCertificate.cmdは証明書だけを登録する用途として残しています。

導入用CMDはInstall-DirTrail.ps1とセットです。標準PS1への証明書登録は管理者子プロセスで-Forceを指定して行い、Y/N入力を省きます。署名とCERの一致・登録後の署名信頼を確認してから、元の利用者で本体を導入します。Windowsの管理者承認は残り、成功時はコンソールを自動で閉じ、失敗・キャンセル時だけCMDでキー入力を待ちます。

導入成功後は、現在のユーザーに登録されたDirTrailを起動します。失敗・キャンセル時は起動しません。起動要求だけが失敗した場合は導入成功・起動失敗と案内し、終了コード2を返してコンソールを残します。スタートメニューから起動できます。


### Explorerの「DirTrailで開く」

MSIXでは `Native/ShellCommand` の `IExplorerCommand` をパッケージ拡張として登録します。
Visual StudioのC++ v143ツールセット（x64 / ARM64）とWindows SDKが必要です。
MSIXビルド時に拡張DLLを自動ビルドし、対応するアーキテクチャのDLLを同梱します。
`dotnet run` 等の非パッケージ開発では、この追加ビルドは行いません。

対象は単一のフォルダー選択です。実行はアプリの既存の外部起動経路へ渡します。
設定でオフにすると `LocalState/shell-menu.disabled` が作られ、次回メニュー表示から非表示になります。
パッケージの削除時はWindowsが拡張登録を削除します。
右クリック登録はMSIX版だけで提供します。非パッケージ版では設定を無効にし「インストール版で利用できます」と表示します。
既定ファイラー変更は今回の対象外で、従来の方式です。
この変更だけでは既定ファイラー登録のアンインストール問題は解決しません。

実機確認：x64/ARM64で単一フォルダーの右クリック→DirTrailで開く、設定のオン/オフ、
日本語・空白・UNCパス、起動済み/最小化/終了状態、削除後にメニューが消えること。
アンインストール確認の前に、従来の「フォルダーをDirTrailで開く」はオフにしてください。
旧方式で登録した開発端末は、自動移行しません。

本体の導入は `Add-AppxPackage` を直接呼び出し、OSのアーキテクチャに合うDependenciesを渡します。
標準PS1の開発者ライセンス事前判定は使用しません。証明書の検証・導入とWindowsの配布ポリシーは維持します。
導入エラーではWindowsのメッセージとError IDを表示し、コンソールを残します。
