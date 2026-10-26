# DirTrail 配布ビルド

PowerShell 7、.NET SDK、Windows SDK（MakeAppx/SignTool）が必要です。
Visual StudioでもVS Codeでもターミナルから同じコマンドで実行できます。
依存パッケージが未取得の場合、初回はオンライン復元が必要です。

## 証明書なしで作成
    .\scripts\package.ps1 -Version 1.0.0.0

artifacts/DirTrail-バージョン-日時-識別子/release に出力します。
- ARM64用ZIP、x64用ZIP（.NETとWindows App SDKを同梱）
- 両アーキテクチャ入りの未署名MSIXBundle
- README.txt、SHA256SUMS.txt

ZIPだけなら -Format Zip、MSIXBundleだけなら -Format Msix。
未署名Bundleは通常インストールできません。ZIPは一式を展開してください。
同じバージョンでも既存出力は上書きしません。stagingは調査用に残します。
配布するのはreleaseの内容だけです。設定は従来のユーザー領域に保存します。

## Visual Studioで用意した証明書を使う
SubjectをPackage.appxmanifestのPublisher（現在CN=shiva9ro）と一致させます。
PFXしかない場合は、自分で「現在のユーザー／個人」へ取り込みます。

    $password = Read-Host 'PFXのパスワード' -AsSecureString
    Import-PfxCertificate -FilePath 'C:\証明書の場所\DirTrail.pfx' -CertStoreLocation Cert:\CurrentUser\My -Password $password
    Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Select-Object Subject, Thumbprint, NotAfter
    .\scripts\package.ps1 -Version 1.0.0.0 -CertificateThumbprint '証明書の拇印'

署名後にSignToolで検証します。未信頼証明書なら検証に失敗します。
信頼設定は組織の手順に従ってください。publisher.cerは公開証明書だけです。
必要なら発行者のRFC3161タイムスタンプURLを -TimestampUrl で指定します。
証明書作成・信頼登録・パッケージインストールはスクリプトでは行いません。
秘密鍵/PFX/パスワードはGitへ保存しないでください。

## 更新と確認
更新時は4桁バージョンを増やし、Package IdentityとPublisherを維持します。
MSIX版の設定・履歴引き継ぎ、ExplorerとのD&D、OfficePDFBinder、オフライン起動は
実機確認が必要です。生成成功と動作確認は別です。
通常の開発は従来のbuild.ps1 / dotnet runを使用できます。

公式資料:
https://learn.microsoft.com/en-us/windows/msix/package/create-app-package-with-makeappx-tool
https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/unpackage-winui-app

右クリック拡張の現在の設定は、アプリの設定画面から確認してください。

## 拡張候補の共通一覧
新旧の候補は menu-candidates.json に表示名と識別子だけを蓄積する。
設定のオン・オフや順序とは別に保存するため、候補の追加がユーザーの非表示設定を解除しない。
新メニューは右クリックで取得した候補も自動保存する。
旧メニューは固定項目の取得または設定画面での候補取得で蓄積する。
初めてのファイル種類でしか提供されない拡張は、その種類で一度取得する必要がある。
以降は設定画面で選択中のファイルと無関係に変更できる。

## 名称統一後の保存先
名前空間・パッケージ名・ログ名・設定保存先はDirTrailへ統一。
設定はLocalApplicationData配下のDirTrailを使用し、旧保存先から自動移行しない。
初回起動では設定・お気に入り・履歴が新規状態になる。

## Visual StudioでMSIXBundleを作成する
DirTrail.slnxを開き、プロジェクトの「パッケージ化と公開」から「アプリ パッケージの作成」を使用します。
サイドローディング用証明書を選び、Release、x64とARM64、バンドル生成を確認してください。
プロジェクトの既定値はAppxBundle=Always、AppxBundlePlatforms=x64|ARM64です。
Visual StudioではWindowsPackageType=MSIX、コマンドラインの通常開発ではNoneを既定値とします。
scripts/package.ps1は明示的にNoneで発行後、MakeAppxで両アーキテクチャを束ねます。
署名には秘密鍵付き証明書が必要です。cerだけでは署名できません。
これらの設定変更後のビルド・署名・インストールは未検証です。

## 診断ログ
設定 → 診断・ログ → ログフォルダーを開く。
- MSIX版: ApplicationData.Current.LocalFolder内のLogs
  （通常は%LOCALAPPDATA%\\Packages\\<PackageFamilyName>\\LocalState\\Logs）。
- 通常EXE版: %LOCALAPPDATA%\\DirTrail\\Logs。
- クリップボード、貼り付け、Shellファイル操作、D&D、ツリー、zoxide、ShellメニューをJSON行形式に集約。
- 日付・プロセス別。1ファイル2MiB目安、世代3つ。起動時に7日より古いログを削除。
- 別スレッドで書き込み。キュー上限2048件を超えると古い未書き込みログを破棄します。
  強制終了時には末尾の未書き込み記録が失われる場合があります。
- 操作対象パス・例外・HRESULTを含みます。ファイル本文は記録しません。
- 貼り付けは操作ID、取得形式、件数、対象パス、コピー/移動、段階、経過時間、結果を記録。
旧Downloads内ログは自動移動・削除しません。
