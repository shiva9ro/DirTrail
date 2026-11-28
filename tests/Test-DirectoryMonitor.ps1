$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/DirectoryChangeMonitor.cs') -Raw
$checks = @'
public static class MonitorChecks {
    public static async Task Run(string root) {
        Directory.CreateDirectory(root);
        using var signal = new ManualResetEventSlim();
        int notifications = 0;
        Exception? failure = null;
        using var monitor = new DirectoryChangeMonitor(root, () => { Interlocked.Increment(ref notifications); signal.Set(); }, ex => failure = ex);
        await monitor.StartAsync();
        if(!signal.Wait(5000)) throw new Exception("Monitor did not activate");
        signal.Reset(); Interlocked.Exchange(ref notifications,0);
        for(int i=0;i<20;i++) File.WriteAllText(Path.Combine(root,i+".txt"),"test");
        if(!signal.Wait(5000)) throw new Exception("Creation was not detected");
        await Task.Delay(700);
        if(notifications>4 || failure!=null) throw new Exception("Notifications were not coalesced or watcher failed");
        signal.Reset(); File.Move(Path.Combine(root,"0.txt"),Path.Combine(root,"renamed.txt"));
        if(!signal.Wait(5000)) throw new Exception("Rename was not detected");
        signal.Reset(); File.Delete(Path.Combine(root,"renamed.txt"));
        if(!signal.Wait(5000)) throw new Exception("Delete was not detected");
        await Task.Delay(1000); signal.Reset(); Interlocked.Exchange(ref notifications,0);
        // An uninterrupted writer must not postpone all updates until it stops.
        var continuous = System.Diagnostics.Stopwatch.StartNew();
        while(continuous.ElapsedMilliseconds<4200) {
            File.AppendAllText(Path.Combine(root,"continuous.tmp"),"x");
            await Task.Delay(70);
        }
        if(notifications<1) throw new Exception("Continuous writes starved the view");
        await Task.Delay(1400);
        if(notifications>4) throw new Exception("Continuous writes caused excessive refreshes");
        // A short-lived temporary file must be gone by the next batched notification.
        signal.Reset();
        string temporary=Path.Combine(root,"transient.tmp");
        File.WriteAllText(temporary,"x"); await Task.Delay(100); File.Delete(temporary);
        if(!signal.Wait(5000) || File.Exists(temporary)) throw new Exception("Transient batch failed");
        monitor.Dispose(); await Task.Delay(500); signal.Reset();
        File.WriteAllText(Path.Combine(root,"after-stop.txt"),"test");
        if(signal.Wait(900)) throw new Exception("Disposed watcher emitted changes");
        Console.WriteLine("PASS: creation bursts, rename/delete, coalescing and disposal.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n"+$source+$checks)
$testRoot = Join-Path ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads')) ('DirTrail-WatcherTest-' + [guid]::NewGuid().ToString('N'))
[DirTrail.Services.MonitorChecks]::Run($testRoot).GetAwaiter().GetResult()
