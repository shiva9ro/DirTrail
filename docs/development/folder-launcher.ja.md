# フォルダー起動・アンインストール後の復旧

[English](folder-launcher.md) | 日本語

MSIX版で「既定のフォルダーアプリ」を有効にすると、`%LOCALAPPDATA%\DirTrail\ShellIntegration` にネイティブの `DirTrail.FolderLauncher.exe` と復旧情報を配置する。実際のLocalAppDataを取得し、パッケージの保存先へリダイレクトしない。既存のJSONバックアップは移動して引き継ぐ。

- 登録対象は従来どおりHKCUのDirectory\shellの既定値、open/exploreのcommandとDelegateExecuteのみ。
- パッケージ登録が存在すれば、ApplicationActivationManagerから起動する。既存のアクティベーション転送により、操作中ペインの新しいタブへ渡す。
- パッケージがないと確認できた時だけ、現在も本アプリを指す値を復元する。他アプリに変更された値は保持する。
- パッケージ照会エラーや起動失敗では登録を変更せずExplorerを明示起動する。起動成功後の本体ハングの検出機能はない。
- 自動復旧成功後だけ非表示のWindows PowerShellでCleanup-FolderLauncher.ps1を実行する。PIDと作成時刻を照合して補助EXEの終了を待ち、パッケージ再登録・起動コマンドの再設定がないことを確認して専用ファイルのみ削除する。待機上限60秒を超えた場合や削除失敗時は残す。ディレクトリの再帰削除は行わない。本体から無効化する場合も補助EXEとスクリプトの削除を試みる。
- バックアップ破損時はレジストリを変更しない。全復旧に失敗した場合も復旧情報を保持する。

## ビルド

既存のMSIX用Build-ShellCommand.ps1から、同じアーキテクチャのFolderLauncherもビルドし同梱する。補助EXEはCRT静的リンクで.NET/Windows App Runtimeに依存しない。dotnet runによる新規の既定登録は非対応。

## 検証

Test-ShellRegistrationToggles.ps1は一時キーを使ってC#登録処理・復旧データを検証する。Native/FolderLauncher/SelfTest.vcxprojは引数の引用、破損データ拒否、元の値への復元、他アプリの設定保持を検証する。いずれも実際のExplorer登録は使わない。

実機では新パッケージをビルド・インストール後、既定設定を一度オフ→オンにして新しい起動先へ切り替える。

1. 終了中・最小化・背面の各状態でフォルダーを開き、操作中ペインの新タブと前面化を確認。
2. 実行エイリアスを無効にしても、パッケージ登録がある間は誤復旧しないことを確認。
3. 設定オンのままアンインストールし、フォルダーを開くとExplorerが開くこと、その後も開けることを確認。
4. 再インストールしてオン→オフにし、元の登録と補助ファイルの削除を確認。
5. 更新中・起動失敗時のExplorer退避は実機確認が必要。MSIX全体の発行・インストールとGUI確認は別途行う。
