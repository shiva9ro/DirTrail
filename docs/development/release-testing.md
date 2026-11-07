# 公開前テスト

## 自動試験（xUnit）

Windowsで.NET 8以降のSDK、.NET 8ランタイム、PowerShell 7を使います。初回はNuGetへの接続が必要です。リポジトリのルートから実行します。

```powershell
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release
```

Safe 21件とFixture 8件、計29件を実行します。Visual Studioではソリューションを開き「テスト エクスプローラー」から実行できます。本体のビルド・署名・インストールは不要で、テスト用パッケージもアプリには含まれません。

```powershell
# 専用ファイルを作らないSafeのみ
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release --filter 'Category=Safe'
# 名前で選ぶ
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release --filter 'DisplayName~DirectoryWork'
# 標準のTRX形式で結果を保存
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release --logger 'trx;LogFileName=tests.trx' --results-directory TestResults
```

移行範囲を区別します。BulkCollection・IncrementalRefresh・DropPolicyの3件は、本番ソースをリンクしてコンパイルするC#のxUnit試験です。残り26件は、既存の検証内容とプロセス分離を維持し、xUnitからPowerShell試験を実行します。**全試験のC#への書き換えは未完了**ですが、実行・成否・出力・結果保存はxUnitに統一しています。新規の純粋なロジック試験はC#のFact/Theoryで追加します。

スクリプト試験は1件60秒で打ち切り、その子プロセスだけを終了します。静的状態や監視試験の干渉を避けるため、このプロジェクトでは並列実行しません。FixtureはDownloads内のGUID付き専用フォルダーにファイルを作成して結果確認用に残します。通常の設定や利用者のファイルを変更しません。FolderSizesは専用フォルダー内への循環ジャンクションも作成します。

Integration・Toolchain・Artifactの19件は、実環境・外部ツール・配布物が必要なためxUnitの通常実行には含めません。成功やスキップ扱いで水増しせず、`tests/test-manifest.json`で別管理します。個別スクリプトの引数と副作用を確認して実行してください。従来の`Invoke-Tests.ps1`は互換用として残しています。

DirectoryWorkはキャンセル後の枠保持・回復を確認します。実ネットワークや15秒タイムアウトの実時間試験ではありません。署名除外も判定ロジックの試験であり、Windowsのタブ表示の保証ではありません。

## GitHub Actions

`.github/workflows/tests.yml`で、push・pull request・手動実行時にWindowsのランナー上で同じ29件を実行します。TRXをActionsの成果物に保存します。証明書・秘密情報・MSIX・GUI操作は不要です。チェックアウトしたコードだけを使い、他の参考リポジトリは不要です。privateリポジトリでも利用できますが、Actionsが許可されていることとアカウントの利用枠が必要です。

ローカルARM64とGitHubのWindows x64は別環境です。CIの通過は、実機のUNC・MTP・D&D・更新インストールの確認を代替しません。

2026-10-28にローカルARM64でxUnitから29件すべての通過を確認しました。GitHub上での実行はpush後に確認します。

## 実機試験

[実機ケース一覧](../../tests/release-cases.csv)をコピーして記録します。初期値はすべてNotRun。結果はPass / Fail / Blocked / NotRun、Evidenceはログ名・時刻・再現条件です。実データを使わず、削除・切断・登録解除は試験用の対象で行います。

環境ごとに一覧を複製し、アプリ版、ソース版、未コミット変更、OS、CPU、配布形式、表示倍率、外部ツール版を記録します。最低限ARM64とx64、MSIXと非パッケージ、ローカルとUNCを対象にします。USB/MTP、UAC無効は対応を表明する環境で追加確認します。試験のためにUACや組織設定は変更しません。

公開判定はP0を対象環境で通過し、P1の失敗・未確認事項を制限事項として判断してから行います。自動試験だけで公開可とはしません。性能は別の[計測手順](speed-comparison.md)で測り、今回の試験時間を性能指標にはしません。

更新・再インストールは、起動後に一度も常駐していない状態と、×で常駐した状態の両方で確認します。新しい終了処理が有効なのは修正版を実行している次回の更新からです。旧版から修正版への更新時には旧版の終了待ちが残る場合があります。通常の×は常駐を維持します。


