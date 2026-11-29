# [C#] PdfDocument.Open(string) leaks native document memory after Dispose in 0.3.78

English | [日本語](pdfoxide-dotnet-native-document-leak.ja.md)

## Bug description

Repeatedly opening a PDF by path and disposing it leaves native memory allocated. This reproduces in a single-threaded .NET console process, even after forcing GC and waiting for finalizers.

- Package: `PdfOxide` 0.3.78 from NuGet
- Runtime and platform: .NET 11 on Windows 11 ARM64 (`win-arm64`)
- API: `PdfDocument.Open(string)`, `ExtractAllText()`, and `Dispose()`

## Steps to reproduce

Create a console project and add PdfOxide:

```powershell
dotnet new console -n PdfOxideRepro -f net11.0
Set-Location PdfOxideRepro
dotnet add package PdfOxide --version 0.3.78
```

Create the synthetic one-page fixture in the project directory:

```powershell
$pdf = 'JVBERi0xLjQKMSAwIG9iago8PCAvVHlwZSAvQ2F0YWxvZyAvUGFnZXMgMiAwIFIgPj4KZW5kb2JqCjIgMCBvYmoKPDwgL1R5cGUgL1BhZ2VzIC9LaWRzIFszIDAgUl0gL0NvdW50IDEgPj4KZW5kb2JqCjMgMCBvYmoKPDwgL1R5cGUgL1BhZ2UgL1BhcmVudCAyIDAgUiAvTWVkaWFCb3ggWzAgMCAyMDAgMjAwXSAvUmVzb3VyY2VzIDw8IC9Gb250IDw8IC9GMSA0IDAgUiA+PiA+PiAvQ29udGVudHMgNSAwIFIgPj4KZW5kb2JqCjQgMCBvYmoKPDwgL1R5cGUgL0ZvbnQgL1N1YnR5cGUgL1R5cGUxIC9CYXNlRm9udCAvSGVsdmV0aWNhID4+CmVuZG9iago1IDAgb2JqCjw8IC9MZW5ndGggNDUgPj4Kc3RyZWFtCkJUIC9GMSAxMiBUZiAyMCAxMDAgVGQgKERpclRyYWlsTmVlZGxlKSBUaiBFVAplbmRzdHJlYW0KZW5kb2JqCnhyZWYKMCA2CjAwMDAwMDAwMDAgNjU1MzUgZiAKMDAwMDAwMDAwOSAwMDAwMCBuIAowMDAwMDAwMDU4IDAwMDAwIG4gCjAwMDAwMDAxMTUgMDAwMDAgbiAKMDAwMDAwMDI0MSAwMDAwMCBuIAowMDAwMDAwMzExIDAwMDAwIG4gCnRyYWlsZXIKPDwgL1NpemUgNiAvUm9vdCAxIDAgUiA+PgpzdGFydHhyZWYKNDA2CiUlRU9GCg=='
[IO.File]::WriteAllBytes((Join-Path (Get-Location).Path 'test.pdf'), [Convert]::FromBase64String($pdf))
```

Replace `Program.cs` with:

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

Run `dotnet run -c Release -r win-arm64 -- ./test.pdf`.

## Expected and actual behavior

After disposing each document, private memory should settle after warmup. With the supplied fixture, private memory rose from 7.3 MiB to 10.3 MiB at iteration 100, 13.2 MiB at 200, and 16.1 MiB at 300. The managed heap stayed at 0.2 MiB at every sample.

In a separate single-worker test with a larger synthetic PDF (76,028 bytes), 300 sequential requests reached 1,868 MiB of private memory. With the same DLL and workload, calling the C API and explicitly freeing the returned string and document ended at 31 MiB.

## Suspected cause

In the shipped binding, the source-generated `PdfDocumentOpen` returns a valid `NativeHandle` whose `_finalizer` field is null. `PdfDocument.Dispose()` disposes the handle. `NativeHandle.ReleaseHandle()` requires a callback to call the native free function, so the path never calls `pdf_document_free`. In a diagnostic test, supplying the missing callback kept memory bounded and preserved the extracted text.

The same Open/Dispose path is visible in [PdfDocument.cs on main](https://github.com/yfedoseev/pdf_oxide/blob/main/csharp/PdfOxide/Core/PdfDocument.cs) and [NativeHandle.cs on main](https://github.com/yfedoseev/pdf_oxide/blob/main/csharp/PdfOxide/Internal/NativeHandle.cs). The runtime measurements above are from NuGet 0.3.78. I have not tested an unreleased build.

The related image-buffer report #1580 concerns `ExtractImages` and `free_bytes`. This reproduction only opens and extracts text, and the missing release is for the document handle itself. Is this path already fixed on the release branch?
