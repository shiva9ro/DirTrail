# ビルド・テスト

[English](getting-started.md) | 日本語

コマンドはリポジトリのルートで実行します。

## 開発環境
Windows、.NET 11 SDK、Windows SDK、WinUI 3のビルド環境が必要です。依存パッケージの初回復元にはネットワーク接続が必要です。スクリプトはPowerShell 7を基本とします。

Visual StudioではDirTrail.slnxを開きます。slnx対応版とWinUI開発用コンポーネントが必要です。実際のSDK・NuGetパッケージの固定値はDirTrail.csprojを参照してください。

## 通常の開発
画面や操作を手早く確認するときは、非パッケージ版をビルドして起動します。CPUは自動判定され、起動する場合の既定はDebugです。

```powershell
./build.ps1 -Run
./build.ps1 -Run -NoRestore
./build.ps1 -Run -NoBuild
```

初回や依存関係を変更した後は `-NoRestore` を外します。起動済みのDirTrailに処理が転送される場合は、先に既存のDirTrailを終了してください。この経路ではMSIXの生成・署名・インストールを省略します。MSIXのコンテキストメニュー登録やStore配布時の動作はパッケージ版で確認します。

`-NoBuild` は、同じ構成とCPU向けにビルド済みのアプリを起動します。ソースを変更した場合は通常の `-Run` でビルドし直してください。

ビルドだけなら次を使用できます。

```powershell
./build.ps1 -Configuration Release -Platform x64
./build.ps1 -Configuration Release -Platform ARM64
```

## パッケージ
Visual Studio内ではMSIXが既定です。署名証明書は開発者ごとに設定してください。現在のプロジェクトには既存配布用の証明書拇印が残っているため、別環境ではそのまま署名できません。秘密鍵はGitに含めません。

[配布ビルド](distribution.ja.md)にはPowerShellからZIP・MSIXBundleを作成する手順があります。同梱する外部検索ツールとライセンスも配布手順を参照してください。

## テスト
[公開前テスト](release-testing.ja.md)にxUnit・GitHub Actionsの手順と実機チェックリストをまとめています。

```powershell
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release
```

ロジック試験と専用ファイルを作る試験を実行します。Shell操作・レジストリ変更・外部ツール等の実環境に依存する試験は個別実行です。

速度比較はDirTrail・Filesに加えてEdenExplorer・Waydirも測定済みです。[速度比較](speed-comparison.ja.md)の2026-10-22の表は当時の2アプリだけの記録で、後日の4アプリ測定とは区別します。一覧データ反映と全アイコン描画完了は異なる指標です。

## ディレクトリ

- Models: 一覧項目などのデータ
- Services: ファイル操作・検索・Windows連携
- Views: ペイン・ツリー等のUI
- Assets: アプリアイコン等
- scripts: 配布・開発支援
- tests: テスト・計測
- docs/user: 利用者向け手順
- docs/development: 開発・実装資料
