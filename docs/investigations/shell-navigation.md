# PowerShellとアドレス欄の z / zi

## 操作
- 共通コマンドバーの「PowerShell」または Ctrl+Shift+T: 操作対象ペインの現在のフォルダーから外部PowerShell 7を開く。
- Ctrl+Lでアドレス欄へ移動し、`z work` → Enter: zoxideの最上位候補へ移動。
- `z work project`: zoxideに複数キーワードを渡す。
- `z` はホーム、`z -` はペインの戻る、`z ..`・`z "C:\Work Files"` は既存ディレクトリへ直接移動。
- `zi work`: zoxideの履歴を順位順で取得し、GUIの候補一覧で選択して操作したペインを移動する。GUI側は既存のあいまい絞り込みを使用し、fzfそのものではない。
- 通常のフォルダーパス入力は従来通り。実在する相対フォルダ `z` / `zi` を開く際は `.\z` / `.\zi` と入力する。
- 「履歴から開く」(Ctrl+P) はお気に入り・自前履歴・設定に応じたzoxide候補を合わせた一覧。明示的な `z` / `zi` 入力は自前履歴ではなくzoxideを使用する。

## 会社の端末
1. PowerShell 7 (`pwsh.exe`) を標準インストール場所またはPATHに配置。
2. zoxide.exeをPATHに配置するか、本アプリの設定で絶対パスを指定。
3. PowerShellで `zi` を利用するには `fzf.exe` をPATHに配置。アプリのGUI版 `zi` はfzf不要。
4. アプリの訪問先を共有したい場合は「このアプリの訪問先をzoxideにも記録」を有効にする。

アプリから開くPowerShellでは、既存プロファイルを読み込んだ後、そのプロセス内だけで設定したzoxideの初期化を行う。プロファイルやシステムPATHは変更しない。通常起動のPowerShellにも必要なら `$PROFILE` に次を追加する（既にあれば追加不要）。zoxide/fzf両方のフォルダーをPATHから見つけられることが前提。

```powershell
if (Get-Command zoxide -ErrorAction SilentlyContinue) {
    (& zoxide init powershell | Out-String) | Invoke-Expression
}
```

PowerShell側の `z` / `zi` はShellの現在位置を変更し、既に開いているアプリのペインは移動しない。DBは同じユーザー・同じ `_ZO_DATA_DIR` の設定で共有する。

## 実装・参考
- Waydir `lib/core/terminal/terminal.dart`: `openInDirectory` → `_launch` が対象ディレクトリで外部端末を起動。
- Waydir `lib/features/panes/shell_store.dart`: `openTerminal` はPTYを使用する内蔵端末。本実装は外部PowerShell方式で、新しいネイティブ依存を追加していない。
- 本実装は `ShellLauncher` / `AddressCommand` / `ZoxideService.ResolveAsync`。ソースコピーなし。
- パスはPowerShellの単一引用符をエスケープして固定の初期化スクリプトへ渡す。アドレス欄の文字列をShellコードとして実行しない。
- 詳細表示の基本列順を Files `Views/Layouts/DetailsLayoutPage.xaml` と同じ「名前・更新日時・種類・サイズ」に変更。

自動検証: 実zoxideの独立DB、直接移動・0件、引用符付き入力、通常パスとの区別、PowerShell初期化と特殊文字を含む起動先。GUIの外部ウィンドウ表示・fzfの対話操作は実機確認が必要。
