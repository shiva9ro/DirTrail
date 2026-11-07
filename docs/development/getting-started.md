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
[公開前テスト](release-testing.md)にxUnit・GitHub Actionsの手順と実機チェックリストをまとめています。

```powershell
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release
```

確認済みのロジック試験と専用ファイルを作る試験の計29件を実行します。Shell操作・レジストリ変更・外部ツール等の実環境に依存する試験は個別実行です。

速度比較はDirTrail・Filesに加えてEdenExplorer・Waydirも測定済みです。[速度比較](speed-comparison.md)の2026-10-22の表は当時の2アプリだけの記録で、後日の4アプリ測定とは区別します。一覧データ反映と全アイコン描画完了は異なる指標です。

## ディレクトリ

- Models: 一覧項目などのデータ
- Services: ファイル操作・検索・Windows連携
- Views: ペイン・ツリー等のUI
- Assets: アプリアイコン等
- scripts: 配布・開発支援
- tests: テスト・計測
- docs/user: 利用者向け手順
- docs/development: 開発・実装資料
