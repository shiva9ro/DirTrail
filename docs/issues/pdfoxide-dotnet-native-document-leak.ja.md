# [C#] PdfOxide 0.3.78で PdfDocument.Open(string) を使うと Dispose 後もネイティブメモリが解放されない

[English](pdfoxide-dotnet-native-document-leak.md) | 日本語

## 不具合の概要

PDFをファイルパスで開いて破棄する処理を繰り返すと、ネイティブメモリが解放されずに残ります。シングルスレッドの .NET コンソールアプリで再現し、ガベージコレクション（GC）を強制実行してファイナライザーの完了を待っても、メモリは解放されません。

- パッケージは NuGet の `PdfOxide` 0.3.78
- 実行環境は Windows 11 ARM64（`win-arm64`）、.NET 11
- 対象APIは `PdfDocument.Open(string)`、`ExtractAllText()`、`Dispose()`

## 再現手順

コンソールプロジェクトを作成し、PdfOxideを追加します。

```powershell
dotnet new console -n PdfOxideRepro -f net11.0
Set-Location PdfOxideRepro
dotnet add package PdfOxide --version 0.3.78
```

プロジェクトのディレクトリに、再現用の1ページの合成PDFを作成します。

```powershell
$pdf = 'JVBERi0xLjQKMSAwIG9iago8PCAvVHlwZSAvQ2F0YWxvZyAvUGFnZXMgMiAwIFIgPj4KZW5kb2JqCjIgMCBvYmoKPDwgL1R5cGUgL1BhZ2VzIC9LaWRzIFszIDAgUl0gL0NvdW50IDEgPj4KZW5kb2JqCjMgMCBvYmoKPDwgL1R5cGUgL1BhZ2UgL1BhcmVudCAyIDAgUiAvTWVkaWFCb3ggWzAgMCAyMDAgMjAwXSAvUmVzb3VyY2VzIDw8IC9Gb250IDw8IC9GMSA0IDAgUiA+PiA+PiAvQ29udGVudHMgNSAwIFIgPj4KZW5kb2JqCjQgMCBvYmoKPDwgL1R5cGUgL0ZvbnQgL1N1YnR5cGUgL1R5cGUxIC9CYXNlRm9udCAvSGVsdmV0aWNhID4+CmVuZG9iago1IDAgb2JqCjw8IC9MZW5ndGggNDUgPj4Kc3RyZWFtCkJUIC9GMSAxMiBUZiAyMCAxMDAgVGQgKERpclRyYWlsTmVlZGxlKSBUaiBFVAplbmRzdHJlYW0KZW5kb2JqCnhyZWYKMCA2CjAwMDAwMDAwMDAgNjU1MzUgZiAKMDAwMDAwMDAwOSAwMDAwMCBuIAowMDAwMDAwMDU4IDAwMDAwIG4gCjAwMDAwMDAxMTUgMDAwMDAgbiAKMDAwMDAwMDI0MSAwMDAwMCBuIAowMDAwMDAwMzExIDAwMDAwIG4gCnRyYWlsZXIKPDwgL1NpemUgNiAvUm9vdCAxIDAgUiA+PgpzdGFydHhyZWYKNDA2CiUlRU9GCg=='
[IO.File]::WriteAllBytes((Join-Path (Get-Location).Path 'test.pdf'), [Convert]::FromBase64String($pdf))
```

`Program.cs` を以下の内容に置き換えます。

```csharp
using System.Diagnostics;
using PdfOxide.Core;

using var process = Process.GetCurrentProcess();
Sample(0);
for (int i = 1; i <= 300; i++)
{
    using (var pdf = PdfDocument.Open(args[0]))
        _ = pdf.ExtractAllText();

    if (i % 50 == 0)
        Sample(i);
}

void Sample(int iteration)
{
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    process.Refresh();
    Console.WriteLine($"{iteration,3}: private={process.PrivateMemorySize64 / 1048576.0:F1} MiB, managed={GC.GetTotalMemory(false) / 1048576.0:F1} MiB");
}
```

`dotnet run -c Release -r win-arm64 -- ./test.pdf` を実行します。

## 期待する動作と実際の動作

文書を処理するたびに `Dispose()` しているため、初期化が一段落すれば、プライベートメモリはおおむね一定になるはずです。上記の再現用PDFでは、プライベートメモリが開始時の7.3 MiBから、100回で10.3 MiB、200回で13.2 MiB、300回で16.1 MiBまで増えました。マネージドヒープは全測定点で0.2 MiBでした。

別の試験では、1ワーカーでより大きい合成PDF（76,028バイト）を順に300回処理し、プライベートメモリが1,868 MiBに達しました。同じDLLと処理条件で、C APIを直接呼び出して返された文字列と文書を明示的に解放すると、処理終了時点では31 MiBでした。

## 推定原因

配布版の .NET バインディングでは、ソースジェネレーターで生成された `PdfDocumentOpen` が有効な `NativeHandle` を返しますが、その `_finalizer` フィールドは `null` です。`PdfDocument.Dispose()` はこのハンドルを破棄します。`NativeHandle.ReleaseHandle()` がネイティブの解放関数を呼ぶにはコールバックが必要なため、この経路では `pdf_document_free` が呼ばれません。診断用の試験でコールバックを設定したところ、メモリの増加が収まり、抽出テキストも一致しました。

同じ `Open`／`Dispose` の処理経路は、公開 `main` の [PdfDocument.cs](https://github.com/yfedoseev/pdf_oxide/blob/main/csharp/PdfOxide/Core/PdfDocument.cs) と [NativeHandle.cs](https://github.com/yfedoseev/pdf_oxide/blob/main/csharp/PdfOxide/Internal/NativeHandle.cs) でも確認できます。上記の実測にはNuGet版の0.3.78を使いました。未リリース版での動作は未検証です。

関連する画像バッファの報告 #1580 は `ExtractImages` と `free_bytes` に関するものです。今回の再現手順では、PDFを開いてテキストを抽出するだけで、文書ハンドル自体の解放が漏れます。この処理経路はリリースブランチで修正済みでしょうか。

