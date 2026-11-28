# 配布ビルド

## Visual StudioでMSIXBundleを作成する

DirTrail.slnxを開き、プロジェクトの「パッケージ化と公開」から「アプリ パッケージの作成」を使用します。署名証明書を選び、Release、x64とARM64、バンドル生成を確認してください。

配布方法は「サイドロード」を選び、バンドル生成を「常に」に設定します。「作成」を押すと、Visual Studioがx64・ARM64を含む署名済みBundleを `AppPackages` に出力します。確認用の出力は署名済みバンドルです。Store提出用は、下記のコマンドで必要なときに生成します。

署名証明書のSubjectはPackage.appxmanifestのPublisher（現在CN=shiva9ro）と一致させます。プロジェクトに保存された証明書の拇印は開発環境固有です。別の開発環境では使用する証明書に変更してください。署名には秘密鍵付き証明書が必要で、cerだけでは署名できません。秘密鍵・PFX・パスワードをGitに含めないでください。

自己署名版を別PCに導入する場合、そのPCで公開証明書を信頼登録する必要があります。組織の端末では管理方針に従ってください。

Visual Studioで作る署名済みサイドロード版は、実行先に対象CPU用の .NET 11 ランタイムと Windows App Runtime が必要です。Windows App Runtime はMSIXのフレームワーク依存関係として解決します。配布スクリプトで作るサイドロード版は両ランタイムを同梱します。Store提出版は .NET 11 を同梱し、Windows App Runtime は Store が解決します。

## スクリプトで作成する

PowerShell 7、.NET SDK、Windows SDKのMakeAppx・SignToolが必要です。リポジトリのルートから実行します。バージョンは配布する版に置き換えてください。

    ./scripts/package.ps1 -Version 1.0.0.0 -CertificateThumbprint '証明書の拇印'

出力先はartifacts/DirTrail-バージョン-日時-識別子/releaseです。x64・ARM64のZIPと、両アーキテクチャのMSIXBundleを作成します。ZIPだけなら「-Format Zip」、Bundleだけなら「-Format Msix」を指定します。証明書を指定しない場合、Bundleは未署名となり、通常のインストールには使えません。

ZIPはフォルダー全体を展開して使用します。.NET 11 と Windows App Runtime は同梱されています。

ZIPとMSIXBundleには、x64・ARM64それぞれの公式ripgrepとライセンスを同梱します。初回の配布ビルドはGitHub Releasesへの接続が必要です。ビルド時に固定バージョンのZIPを取得してSHA-256を検証し、`artifacts/ripgrep` にキャッシュします。ARM64・x64 用の [UNC対応 zoxide](https://github.com/shiva9ro/zoxide/releases/tag/v0.10.0-pr1277) も、固定版のZIPをSHA-256で検証して同梱します。

## Microsoft Storeへの提出用Bundle

Partner Centerの製品IDページにあるパッケージ名、発行元ID、発行元表示名を指定し、リポジトリのルートで実行します。PowerShell 7とWindows SDKのMakeAppxが必要です。

```powershell
./scripts/package.ps1 -Format Store `
    -StorePackageName '<Partner CenterのName>' `
    -StorePublisher '<Partner CenterのPublisher>' `
    -StorePublisherDisplayName '<Partner CenterのPublisherDisplayName>'
```

x64・ARM64を含む未署名の `DirTrail-Store-<バージョン>-unsigned.msixbundle` が `artifacts/DirTrail-Store-*/release` に出力されます。そのBundleをPartner Centerの「パッケージ」にアップロードします。公開時にStoreが署名します。

制限付き機能の用途説明と実機での確認手順は [Microsoft Store の審査メモ](store-certification-notes.md) にあります。

既定では `Package.appxmanifest` のバージョンの末尾を `.0` にして使います。更新申請では前回提出時より大きいバージョンを `-Version` で指定できます。企業向けのパッケージIDと証明書は従来の設定を使います。

## 更新・配布前の確認

更新版は4桁のバージョンを増やし、Package IdentityとPublisherを維持します。生成成功だけでは配布物の動作を確認できません。

- x64・ARM64それぞれのインストールと起動
- 既存版から更新したときの設定・履歴の引き継ぎ
- ExplorerとのD&D、右クリック拡張、ネットワーク接続
- 外部ツール未導入時の動作と、オフラインでの起動

Visual Studioで作成したMSIXBundleには実機利用の実績があります。スクリプトで生成する各形式については、配布する版ごとの確認が必要です。この資料の整理時にビルド・署名・インストールは実施していません。

通常の開発は[ビルド・テスト](getting-started.md)を参照してください。


## 職場向け x64 配布 ZIP

Visual Studioで作成して動作確認した署名付きMSIXBundleと、Microsoftのx64ランタイムインストーラー2本を用意します。PowerShell 7で次を実行します。

```powershell
./scripts/New-DirTrailWorkplaceZip.ps1 -BundlePath '<署名付きMSIXBundleのパス>' -RuntimeDirectory '<インストーラー2本を置いたフォルダー>'
```

必要なファイルは `WindowsAppRuntimeInstall-x64.exe`（2.5系）と `dotnet-runtime-11.0.0-win-x64.exe` です。スクリプトは署名、バージョン、バンドルのx64対応を確認し、`artifacts` に職場向けZIPを作成します。

利用者はZIPをすべて展開し、DirTrailで実行中の操作を終えてから `Install-DirTrail.cmd` をダブルクリックします。Windows標準のPowerShellで不足するランタイムとDirTrailを導入します。端末のポリシーにより管理者承認が必要です。初回の証明書登録もCMDから実行します。署名証明書を更新する場合は、DirTrail.csprojとInstall-DirTrail.ps1の拇印を更新します。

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
