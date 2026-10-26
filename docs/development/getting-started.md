# ビルド・テスト

コマンドはリポジトリのルートで実行します。

## 開発環境
Windows、.NET 8を対象にできる.NET SDK、Windows SDK、WinUI 3のビルド環境が必要です。依存パッケージの初回復元にはネットワーク接続が必要です。スクリプトはPowerShell 7を基本とします。

Visual StudioではDirTrail.slnxを開きます。slnx対応版とWinUI開発用コンポーネントが必要です。実際のSDK・NuGetパッケージの固定値はDirTrail.csprojを参照してください。

## 通常の開発
コマンドラインでは非パッケージ版が既定です。

```powershell
dotnet run --project .\DirTrail.csproj --launch-profile "DirTrail (Unpackaged)" -p:Platform=ARM64
```

x64ではPlatformをx64に変更します。ビルドだけなら次を使用できます。

```powershell
./build.ps1 -Configuration Release -Platform x64
./build.ps1 -Configuration Release -Platform ARM64
```

## パッケージ
Visual Studio内ではMSIXが既定です。署名証明書は開発者ごとに設定してください。現在のプロジェクトには既存配布用の証明書拇印が残っているため、別環境ではそのまま署名できません。秘密鍵はGitに含めません。

[配布ビルド](distribution.md)にはPowerShellからZIP・MSIXBundleを作成する手順があります。外部検索ツールは未同梱です。CPU別バイナリやライセンスを確認せず配布物へ追加しないでください。

## テスト
testsには用途別のPowerShellテストがあります。一括実行せず、対象テストの先頭・引数・副作用を確認して選択します。Shell操作、レジストリ、ファイル作成、外部ツール、配布物を必要とするテストもあります。

端末へ接続せずにスマートフォン処理の基本ロジックを検証する例:

```powershell
pwsh -NoProfile -File ./tests/Test-PortableDevices.ps1
```

テストによっては開発環境のWindows SDK参照パスが固定されており、別環境向けの調整が必要です。自動テスト通過とGUI・実機での動作確認は別です。[速度比較](speed-comparison.md)も参照してください。

## ディレクトリ

- Models: 一覧項目などのデータ
- Services: ファイル操作・検索・Windows連携
- Views: ペイン・ツリー等のUI
- Assets: アプリアイコン等
- scripts: 配布・開発支援
- tests: テスト・計測
- docs/user: 利用者向け手順
- docs/development: 開発・実装資料
- docs/investigations: 過去の調査記録
