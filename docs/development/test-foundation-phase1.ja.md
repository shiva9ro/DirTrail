# 共通試験基盤 第1次

基本設計で承認したH01～H11の方針を適用する。経路別の公開原子性、宛先の属性・時刻・ACL、上書き前内容のUndo復元、部分完了時の履歴詳細、履歴上限20件、強制終了後の自動回収、同サイズ・同時刻の外部変更への対処は未確定。Undo・Redoの保証対象は同一プロセス内。

## 実行経路

| ID | 実行方式 | 実行例・備考 |
|---|---|---|
| FOUNDATION-001 | PowerShell、検証機構の試験 | `pwsh -NoProfile -File tests/foundation/Test-FileOperationSupport.ps1`。ビルドなし。ジャンクション作成が拒否される環境では他の判定を続行し、終了コード2で部分Blockedを報告 |
| PS-007 | CUI、本番サービス直接呼出し | `pwsh -NoProfile -File tests/Test-CopyUndo.ps1 -SharedNormal`。既存ハーネスで.NET試験コンソールをビルドする明示経路。その他のモードは従来どおり |
| PS-024 | GUI、WinApp CLI操作 | `pwsh -NoProfile -STA -File tests/Test-InstalledAppSmoke.ps1 -RunInteractive`。インストール済みの候補版を使用 |
| PS-024 | GUI、Windows UIA操作 | `pwsh -NoProfile -STA -File tests/Test-InstalledAppSmoke.ps1 -RunInteractive`。既存操作を保持。いずれのGUI経路も `-ExecutablePath` で開発用EXEを指定可能。対象のパッケージ又はEXEを起動する前に既存DirTrailを終了する |

WinAppの操作は現在の公式資料にあるウィンドウHWNDとAutomationId、`invoke`、`click`、`set-value`、`send-keys` を使う。値・一覧・選択・ファイル状態の検証は既存UIAと共通検証を併用。既存ドライバーへ自動切替しない。

## 証跡と判定

ランナーと、コピー／Undo・全文検索・GUIスモーク・共通検証基盤の単独試験は、既定で `Downloads/DirTrail-TestResults` に出力する。実行フォルダー名は `DirTrail-TestRun-<試験またはスイート>-<GUID>` とし、必要に応じて実行モードやGUIドライバーを含める。ランナー配下で実行する場合は、その実行フォルダーを子試験の出力先として渡す。個別コマンドの `-ResultsRoot`、`-ParentDirectory`、`-WorkRoot` で出力先を指定できる。

- 共通の専用ルートに所有マーカーと `data`、`evidence` を作る。進行中や失敗時はデータを保持。成功時は所有マーカーと許可親・再解析ポイントを確認し、深い項目から削除する。証跡は残す。共有や第三者が同時に変更する領域は試験領域に使わない。
- 入力と期待値は同じ決定的フィクスチャを使用。GUIDは外側の実行ディレクトリだけ。各段階の `Initial/Copy/Undo/Redo.json` に独立取得と差分を残す。属性・UTC・必要に応じたACLやリンク情報を採取できるが、正常系の比較対象は相対パス・種別・サイズ・SHA-256。比較と取得エラーを区別する。
- 操作の証跡は `*-operations.json`。CopyとRedoは新規のコピーGUIDと宛先、Undoは元のコピー先にあったファイルに対する削除GUIDを照合。ステータスセンターを閉じると確認済み結果が消え得るので、閉じる前に保存する。対象の終端カードを特定できない場合はInconclusiveにし、以後のキー操作を進めない。
- `run.json` にケース、経路、実行ID、環境、実行ファイルとDLL識別、操作・独立検証・後片付けを記録。GUIの過去のMSIX合格は新経路へ継承しない。既存ランナーと台帳の原本は継続使用する。

## H10 調査条件

通常ファイルの先頭1バイトを反転し、バイト数と保存前の更新UTC、元の属性を復元してから取得する。独立ハッシュでは内容差を検出する試験を用意した。製品Undoで調べる際は、コピー確定後の宛先に同じ変更を入れ、テスト専用領域でUndo前後のパス・バイト列・操作結果を保存する。現行のメタデータ指紋はこの差異を識別できない。製品上の再現結果、修正要否、SHA-256の性能影響は別の調査と承認に回す。

## 初回環境での制約

`winapp --version` と `winapp ui --help` は、現環境ではWindowsAppsの実行エイリアスを起動する段階でアクセス拒否。UIA JSONは取得できなかった。通常の対話PowerShellで当該コマンドの結果を確認し、WinApp版のPS-024を実行するとコマンド・標準出力・エラー・各段階のツリーが証跡側に残る。既存のWindows UIAを明示選択でき、どちらの選択も共通のファイル検証を使用する。

## 2026-12-07 リリース試験の基準点

Windows ARM64の対話PowerShellで実施。

| 項目 | 結果 | 実行 |
|---|---|---|
| xUnit | 115件合格、失敗・スキップ0件 | リリース一括 |
| 全文検索 | 合格 | リリース一括 |
| コピー・移動・Undo履歴 | 合格 | リリース一括 |
| ネットワークコピーの転送計画 | 合格 | 起動検出修正後に単独再試験 |
| Robocopyの競合・キャンセル | 合格 | 起動検出修正後に単独再試験 |

一括実行の証跡は `DirTrail-TestRun-9256170b31d54942ba533cb6f58aec92`。修正後の単独再試験のフィクスチャは、ネットワークコピーが `DirTrail-UndoTest-617f328d7c97438691b60d19fed2a4e3`、Robocopyが `DirTrail-UndoTest-150da9b419d34deda2dade757e683ab2`。Robocopy試験の `ERROR 32` は、意図的にコピー元をロックしてCopyFile2へのフォールバックを確認した際の出力。
