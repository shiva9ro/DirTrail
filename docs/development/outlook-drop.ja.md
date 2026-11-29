# Outlookからのドラッグ＆ドロップ

[English](outlook-drop.md) | 日本語

## 確認状況（2026-11-09）

- 新Outlookのeml保存：利用者がビルド・実機操作で成功確認済み。
- その後の変更：COM解放中に例外が発生しても、残りの解放とTaskの完了通知が抜けないよう補強。
- この補強後のビルド・自動テスト・実機操作：未実施。ビルドは利用者が担当。
- Classic Outlook、複数メール、添付、UNC、競合・キャンセル：実機確認待ち。

## 実装

- `Services/OleFileReceiver.cs`：通常のCF_HDROPは従来のコピー・移動経路へ。取得失敗だけで非同期と決めず、正しいIIDのQueryInterfaceとGetAsyncModeで対応を確認。
- `Services/OleDropTransfer.cs`：StartOperation後、COMを別STAへマーシャリング。非同期の場合はDrop復帰後にGetDataを実行し、ShellCopyServiceで保存してからEndOperation。結果・effect・HRESULTをnative-dropログへ出す。
- `Services/VirtualFileDropService.cs`：W/ANSIのFileGroupDescriptorと各lindexのFileContentsを読む。IStorageはCopyTo/Commitで構造を保持。IStream/HGLOBALは小分けに書き込む。拡張子を勝手に追加しない。
- `Views/FilePane.NativeDrop.cs`：既存のコピー表示へ接続。同期ソースはメッセージを処理しながら完了を待つ。非同期ソースは受理と完了を区別。

Outlook用経路はコピーのみ。保存先の同名確認・UNCコピーは既存のShellコピーに委譲する。抽出途中で失敗した場合は保存先へのコピーを開始せず、専用一時フォルダーを削除する。保存先コピー中のキャンセルは、既にコピー済みの項目を自動削除しない（通常コピーと同じ）。

Package.appxmanifestの既存差分はバージョン更新のみで、今回の対応に権限追加は不要。

## 自動テスト（追加済み・未実行）

`tests/DirTrail.Tests/VirtualFileDropTests.cs`：W/ANSI記述子、切れた記述子、拡張子維持・不正名、空データ、分割コピー、同名複数項目とlindex、サイズ不一致時の不完全ファイル削除、一部失敗の伝播、IStorage内部ストリームの保存内容を確認する。

利用者側で実行する場合：

```powershell
dotnet test .\tests\DirTrail.Tests\DirTrail.Tests.csproj -c Release --filter FullyQualifiedName~VirtualFileDropTests
```

テストは通常のテストビルドを伴う。実OutlookのCOMマーシャリング・寿命はこの単体テストでは検証しない。

## 次の実機確認

1. 新Outlookのメール複数・添付を左右へ保存し、保存したファイルを開いて内容を確認。
2. Classic Outlookのメール・添付、複数選択。同じく内容を確認。
3. 同名がある保存先、UNC、コピーキャンセルを確認。完了表示が失敗を隠さないこと。
4. Explorerの通常ファイルとフォルダー、左右間のコピー・移動を確認。

新Outlookの単一emlは既に成功しているため、未確認項目から進める。

## 制約

- ソース側GetDataなどのCOM呼び出しを強制中断する機能はない。取得待ちのタイムアウトや強制終了は今回追加しない。
- Outlook等の一時コピー元は転送後に消える。通常コピーと異なり、Undo後のRedoが元データ不在でできない場合がある。永続的な再実行用データ保管は未実装。
- プロセス強制終了時の一時ファイル回収は保証しない。通常の終了・失敗経路では削除し、削除失敗はログへ記録する。

## 根拠

- Windows SDK `ShlDisp.h` のIDataObjectAsyncCapability IID/ABIと `objidl.h` のIStorage。
- [Microsoft：非同期Shellデータ転送](https://learn.microsoft.com/en-us/windows/win32/shell/datascenarios#dragging-and-dropping-shell-objects-asynchronously)
- [Microsoft：EndOperation](https://learn.microsoft.com/en-us/windows/win32/api/shldisp/nf-shldisp-idataobjectasynccapability-endoperation)
- [Microsoft：IStorage.CopyTo](https://learn.microsoft.com/en-us/windows/win32/api/objidl/nf-objidl-istorage-copyto)

公開PoCは動作調査に参照し、コードの転記は行っていない。
