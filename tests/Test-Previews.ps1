$ErrorActionPreference = 'Stop'
$files = @('Services/PreviewCache.cs', 'Services/DirectoryWork.cs', 'Services/AvailableDrives.cs', 'Models/FileItem.cs')
$parts = foreach ($file in $files) {
    $source = Get-Content -LiteralPath (Join-Path $PSScriptRoot "../$file") -Raw
    $match = [regex]::Match($source, 'namespace ([\w.]+);')
    'namespace ' + $match.Groups[1].Value + ' {' + [Environment]::NewLine +
        $source.Substring(0, $match.Index) + $source.Substring($match.Index + $match.Length) + '}'
}
$checks = @'
namespace PreviewTests {
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Services;
using DirTrail.Models;
public static class Checks {
    static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }
    public static async Task Run() {
        var cache = new PreviewCache(workers: 1, capacity: 2, maximumBytes: 4, maximumPending: 3);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int loads = 0;
        async Task<byte[]?> Loader() { Interlocked.Increment(ref loads); entered.TrySetResult(); await release.Task; return new byte[] { 1, 2 }; }
        using var cancellation = new CancellationTokenSource();
        var first = cache.GetAsync("shared", Loader, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = cache.GetAsync("shared", Loader, CancellationToken.None);
        bool staleRan = false;
        using var stale = new CancellationTokenSource();
        var queued = cache.GetAsync("stale", () => { staleRan = true; return Task.FromResult<byte[]?>(new byte[2]); }, stale.Token);
        stale.Cancel(); cancellation.Cancel();
        try { await first; throw new Exception("Cancellation ignored"); } catch (OperationCanceledException) { }
        try { await queued; throw new Exception("Queued cancellation ignored"); } catch (OperationCanceledException) { }
        release.SetResult();
        Assert((await second)!.Length == 2 && loads == 1, "Shared work was duplicated/cancelled");
        await cache.GetAsync("shared", Loader, CancellationToken.None);
        Assert(loads == 1, "Cache miss on repeat");
        int freshLoads = 0;
        Task<byte[]?> Fresh() { ++freshLoads; return Task.FromResult<byte[]?>(new byte[3]); }
        await cache.GetAsync("new", Fresh, CancellationToken.None);
        Assert(!staleRan, "Cancelled queued work executed");
        await cache.GetAsync("shared", Loader, CancellationToken.None);
        Assert(loads == 2, "Byte budget did not evict oldest entry");
        int failures = 0;
        Task<byte[]?> Fail() { ++failures; throw new IOException("test failure"); }
        await cache.GetAsync("bad", Fail, CancellationToken.None);
        await cache.GetAsync("bad", Fail, CancellationToken.None);
        Assert(failures == 1, "Failed preview retried immediately");
        var recovered = await cache.GetAsync("bad", () => Task.FromResult<byte[]?>(new byte[] { 9 }), CancellationToken.None, retryFailed: true);
        Assert(recovered is not null && recovered[0] == 9, "Targeted retry did not bypass negative cache");
        await cache.GetAsync("bad", () => throw new Exception("Successful icon unnecessarily reloaded"), CancellationToken.None, retryFailed: true);
        var bounded = new PreviewCache(workers: 2);
        int active = 0, peak = 0;
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => bounded.GetAsync(i.ToString(), async () => {
            int count = Interlocked.Increment(ref active);
            int previous; do { previous = peak; } while (count > previous && Interlocked.CompareExchange(ref peak, count, previous) != previous);
            await Task.Delay(15); Interlocked.Decrement(ref active); return new byte[1];
        }, CancellationToken.None)));
        Assert(peak <= 2 && peak > 0, "Worker limit exceeded");
        var saturated = new PreviewCache(workers: 1, maximumPending: 1);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = saturated.GetAsync("busy", async () => { started.SetResult(); await held.Task; return new byte[] { 1 }; }, CancellationToken.None);
        await started.Task;
        var waiting = saturated.GetAsync("visible", () => Task.FromResult<byte[]?>(new byte[] { 2 }), CancellationToken.None);
        Assert(!waiting.IsCompleted, "Saturated queue dropped visible request");
        using var cancelledWait = new CancellationTokenSource();
        var abandoned = saturated.GetAsync("offscreen", () => throw new Exception("Offscreen loader ran"), cancelledWait.Token);
        cancelledWait.Cancel();
        try { await abandoned; throw new Exception("Waiting cancellation ignored"); } catch (OperationCanceledException) { }
        held.SetResult(); await busy;
        Assert((await waiting.WaitAsync(TimeSpan.FromSeconds(5)))![0] == 2, "Visible request not retried after capacity returned");
        // Separate preview budgets isolate a stalled remote provider even after its caller cancels.
        var localThumbs = new PreviewCache(workers: 2);
        var networkThumbs = new PreviewCache(workers: 1);
        var remoteStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remoteRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var remoteCancellation = new CancellationTokenSource();
        var remoteFirst = networkThumbs.GetAsync("remote-first", async () => {
            remoteStarted.SetResult();
            await remoteRelease.Task;
            return new byte[] { 1 };
        }, remoteCancellation.Token);
        await remoteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var nextStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remoteNext = networkThumbs.GetAsync("remote-next", () => {
            nextStarted.SetResult();
            return Task.FromResult<byte[]?>(new byte[] { 2 });
        }, CancellationToken.None);
        try {
            remoteCancellation.Cancel();
            try { await remoteFirst; throw new Exception("Remote caller cancellation ignored"); } catch (OperationCanceledException) { }
            Assert((await localThumbs.GetAsync("local", () => Task.FromResult<byte[]?>(new byte[] { 3 }),
                CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)))![0] == 3, "Network provider blocked local preview");
            Assert(!nextStarted.Task.IsCompleted, "Cancelled running remote provider released its slot prematurely");
        }
        finally { remoteRelease.TrySetResult(); }
        Assert((await remoteNext.WaitAsync(TimeSpan.FromSeconds(5)))![0] == 2, "Next remote request did not resume");
        var expiring = new PreviewCache(lifetime: TimeSpan.FromMilliseconds(150));
        int versions = 0;
        Task<byte[]?> Version() => Task.FromResult<byte[]?>(new byte[] { (byte)++versions });
        await expiring.GetAsync("portable", Version, CancellationToken.None);
        await expiring.GetAsync("portable", Version, CancellationToken.None);
        Assert(versions == 1, "Portable thumbnail cache not reused");
        await Task.Delay(200);
        Assert((await expiring.GetAsync("portable", Version, CancellationToken.None))![0] == 2, "Expired thumbnail retained");
        var drives = await AvailableDrives.ReadAsync();
        Assert(drives.All(path => new DriveInfo(path).IsReady), "Not-ready drive returned");
        Console.WriteLine("Available drives: " + string.Join(", ", drives));
        Assert(new FileItem { Name = "a.JPG" }.IconGlyph == new FileItem { Name = "b.jpg" }.IconGlyph, "Case-sensitive icon");
        Assert(new FileItem { Name = "a.jpg" }.IconGlyph != new FileItem { Name = "b.zip" }.IconGlyph, "Types have same icon");
    }
}}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + ($parts -join "`n") + $checks)
$null = [PreviewTests.Checks]::Run().GetAwaiter().GetResult()
Write-Output 'PASS: deduplication, caller cancellation, stale queue skip, byte-limit eviction, negative cache, two-worker limit, isolated remote budget, ready drives, file-type icons.'
