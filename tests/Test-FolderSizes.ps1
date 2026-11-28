$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/FolderSizeService.cs') -Raw
$checks = @'
public static class FolderSizeChecks {
    public static async Task Run(string root) {
        Directory.CreateDirectory(Path.Combine(root,"child","deep"));
        File.WriteAllBytes(Path.Combine(root,"a.bin"),new byte[123]);
        File.WriteAllBytes(Path.Combine(root,"child","b.bin"),new byte[456]);
        File.WriteAllBytes(Path.Combine(root,"child","deep","c.bin"),new byte[1000]);
        Directory.CreateDirectory(Path.Combine(root,"empty"));
        var value = await FolderSizeService.CalculateAsync(root,CancellationToken.None);
        if(value.Bytes!=1579 || value.Files!=3 || value.Skipped!=1) throw new Exception("Size/count/link exclusion failed: "+value);
        var empty = await FolderSizeService.CalculateAsync(Path.Combine(root,"empty"),CancellationToken.None);
        if(empty.Bytes!=0 || empty.Skipped!=0) throw new Exception("Empty directory failed");
        var missing = await FolderSizeService.CalculateAsync(Path.Combine(root,"missing"),CancellationToken.None);
        if(missing.Skipped==0) throw new Exception("Missing directory reported as complete");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { await FolderSizeService.CalculateAsync(root,cancelled.Token); throw new Exception("Cancellation ignored"); }
        catch(OperationCanceledException) { }
        File.WriteAllBytes(Path.Combine(root,"a.bin"),new byte[200]);
        var again = await FolderSizeService.CalculateAsync(root,CancellationToken.None);
        if(again.Bytes!=1656) throw new Exception("Recalculation failed");
        Console.WriteLine("PASS: recursive sizes, empty/missing folders, junction exclusion, cancellation and recalculation.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
$root = Join-Path ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads')) ('DirTrail-FolderSizeTest-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
$null = New-Item -ItemType Junction -Path (Join-Path $root 'loop') -Target $root
[DirTrail.Services.FolderSizeChecks]::Run($root).GetAwaiter().GetResult()
Write-Output "Test data retained at $root"
