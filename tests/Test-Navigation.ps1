$ErrorActionPreference = 'Stop'
$files = @('Models/NavigationHistory.cs', 'Models/FileItem.cs', 'Services/FileSystemService.cs', 'Services/DirectoryWork.cs', 'Services/NetworkShares.cs')
$parts = foreach ($file in $files) {
    $source = Get-Content -LiteralPath (Join-Path $PSScriptRoot "../$file") -Raw
    $match = [regex]::Match($source, 'namespace ([\w.]+);')
    'namespace ' + $match.Groups[1].Value + ' {' + [Environment]::NewLine +
        $source.Substring(0, $match.Index) + $source.Substring($match.Index + $match.Length) + '}'
}
$checks = @'
namespace NavigationTests {
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
public static class Checks {
    public static async Task Run(string root) {
        var history = new NavigationHistory();
        history.Navigate("A", "B");
        history.Navigate("B", "C");
        if (history.BackTarget != "B" || history.BackTarget != "B") throw new Exception("Peek mutated history.");
        if (history.Back("C") != "B" || history.ForwardTarget != "C") throw new Exception("Back failed.");
        var moved = history.Clone();
        if (moved.BackTarget != history.BackTarget || moved.ForwardTarget != "C") throw new Exception("Tab clone lost history");
        if (moved.Forward("B") != "C" || history.ForwardTarget != "C") throw new Exception("Tab histories share mutable stacks");
        if (moved.Back("C") != "B" || moved.Back("B") != "A") throw new Exception("Tab clone reversed stack order");
        history.Navigate("B", "B");
        if (history.ForwardTarget != "C") throw new Exception("Refresh cleared forward history.");
        if (history.Forward("B") != "C") throw new Exception("Forward failed.");
        history.Back("C"); history.Navigate("B", "D");
        if (history.ForwardTarget != null || history.BackTarget != "B") throw new Exception("New branch failed.");
        var service = new FileSystemService();
        var files = await DirectoryWork.RunAsync(() => service.GetEntries(root).ToArray());
        if (files.Length == 0) throw new Exception("Existing project listing was empty.");
        bool missingRejected = false;
        try { await DirectoryWork.RunAsync(() => service.GetEntries(Path.Combine(root, Guid.NewGuid().ToString())).ToArray()); }
        catch (DirectoryNotFoundException) { missingRejected = true; }
        if (!missingRejected) throw new Exception("Missing directory silently succeeded.");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var blocked = DirectoryWork.RunAsync(() => { entered.Set(); release.Wait(); finished.Set(); return 1; }, cancellation.Token);
        if (!entered.Wait(5000)) throw new Exception("Worker did not start.");
        try {
            cancellation.Cancel();
            bool cancelled = false;
            try { await blocked; } catch (OperationCanceledException) { cancelled = true; }
            if (!cancelled) throw new Exception("Cancelled navigation completed normally.");
            if (await DirectoryWork.RunAsync(() => 2) != 2) throw new Exception("New request was blocked.");
        } finally { release.Set(); finished.Wait(5000); }
    }
}}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + ($parts -join "`n") + $checks)
$null = [NavigationTests.Checks]::Run((Resolve-Path (Join-Path $PSScriptRoot '..')).Path).GetAwaiter().GetResult()
Write-Output 'PASS: history peek/commit, back/forward, same-path refresh, branching, directory errors, cancelled slow request, independent new request.'
