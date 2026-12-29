$ErrorActionPreference = 'Stop'
$code = "#nullable enable`n"
foreach ($file in @('Models/FileItem.cs','Services/NetworkShares.cs','Services/FileSystemService.cs','Services/DirectoryWork.cs','Services/StartupDirectoryRead.cs')) {
    $source = Get-Content (Join-Path $PSScriptRoot "../$file") -Raw
    $match = [regex]::Match($source, 'namespace ([^;]+);')
    if (!$match.Success) { throw "File-scoped namespace missing: $file" }
    $code += 'namespace ' + $match.Groups[1].Value + " {`n" + $source.Remove($match.Index, $match.Length) + "`n}`n"
}
$code += @'
namespace DirTrail.Services {
    using System;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    public static class StartupDirectoryReadChecks {
        public static async Task Run(string directory) {
            if (StartupDirectoryRead.Start(@"\\server\share") != null ||
                StartupDirectoryRead.Start("portable://device") != null ||
                StartupDirectoryRead.Start("--recycle") != null ||
                StartupDirectoryRead.Start("relative") != null)
                throw new Exception("Non-local path was prefetched");
            if (new DriveInfo(Path.GetPathRoot(directory)!).DriveType != DriveType.Fixed)
                throw new Exception("Run this read-only test from a fixed local drive");
            using var left = StartupDirectoryRead.Start(directory + Path.DirectorySeparatorChar) ?? throw new Exception("No left prefetch");
            using var right = StartupDirectoryRead.Start(directory) ?? throw new Exception("No right prefetch");
            if (await left.TryTakeAsync(Path.Combine(directory, "different"), CancellationToken.None) != null)
                throw new Exception("Mismatched path reused a listing");
            var a = await left.TryTakeAsync(directory, CancellationToken.None) ?? throw new Exception("No left listing");
            var b = await right.TryTakeAsync(directory, CancellationToken.None) ?? throw new Exception("No right listing");
            var expected = new FileInfo(Path.Combine(directory, "AGENTS.md"));
            var entry = a.Single(x => x.Name == expected.Name);
            var other = b.Single(x => x.Name == expected.Name);
            if (entry.IsDirectory || entry.FullPath != expected.FullName || entry.Size != expected.Length ||
                entry.Modified != expected.LastWriteTime || ReferenceEquals(entry, other))
                throw new Exception("Prefetched metadata or pane isolation is incorrect");
            if (await left.TryTakeAsync(directory, CancellationToken.None) != null)
                throw new Exception("Listing was reusable after consumption");
            using var canceled = StartupDirectoryRead.Start(directory)!;
            try { await canceled.TryTakeAsync(directory, new CancellationToken(true)); throw new Exception("Canceled read completed"); }
            catch (OperationCanceledException) { }
            string missing = Path.Combine(directory, Guid.NewGuid().ToString("N"));
            using var failed = StartupDirectoryRead.Start(missing)!;
            try { await failed.TryTakeAsync(missing, CancellationToken.None); throw new Exception("Missing directory did not fail"); }
            catch (DirectoryNotFoundException) { }
            Console.WriteLine("PASS: local listing, path matching, independent pane rows, one-shot use, cancellation, missing folder, UNC/virtual/relative exclusion.");
        }
    }
}
'@
Add-Type -TypeDefinition $code
[DirTrail.Services.StartupDirectoryReadChecks]::Run((Resolve-Path (Join-Path $PSScriptRoot '..')).Path).GetAwaiter().GetResult()
