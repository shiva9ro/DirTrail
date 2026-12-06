param([string]$WorkRoot = (Join-Path $env:USERPROFILE 'Downloads'))
$ErrorActionPreference = 'Stop'
$sources = 'ZoxideService.cs','SearchTools.cs','WindowPlacementSettings.cs','AppPreferences.cs','SearchConditions.cs','ContextMenuLayout.cs','AddressCommand.cs','ShellLauncher.cs' | ForEach-Object { Get-Content (Join-Path $PSScriptRoot "../Services/$_") -Raw }
$usings = [regex]::Matches(($sources -join "`n"), '(?m)^using .*;') | ForEach-Object Value | Sort-Object -Unique
$body = ($sources | ForEach-Object { $_ -replace '(?m)^using .*;\r?\n','' -replace 'namespace DirTrail.Services;','' }) -join "`n"
$searchSource = Get-Content -LiteralPath "$PSScriptRoot/../Services/FileSearch.Coordinator.cs" -Raw
$body += "`n" + [regex]::Match($searchSource, '(?ms)^internal enum SearchMode\b.*?(?=^internal static partial class FileSearch\b)').Value
$checks = @'
internal static class AppLog
{
    public static string DirectoryPath => Path.GetTempPath();
    public static readonly System.Collections.Concurrent.ConcurrentQueue<(string Category, string Message)> Entries = new();
    public static void Write(string category, string message) => Entries.Enqueue((category, message));
}

public static class ZoxideChecks
{
    public static async Task Run(string root, string executable)
    {
        Directory.CreateDirectory(root);
        string data = Path.Combine(root, "isolated-db");
        Directory.CreateDirectory(data);
        var service = new ZoxideService(executable, data);
        if ((await service.QueryAsync()).Length != 0) throw new Exception("Empty database failed");
        string first = Path.Combine(root, "日本語 space & literal");
        string second = Path.Combine(root, "second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        await service.AddAsync(first);
        await service.AddAsync(second);
        await service.AddAsync(first);
        await service.RemoveAsync(second);
        if ((await service.QueryAsync()).Contains(second)) throw new Exception("Shared history removal failed");
        await service.AddAsync(second);
        var paths = await service.QueryAsync();
        if (paths.Length != 2 || !paths.Contains(first) || !paths.Contains(second)) throw new Exception("Unicode paths/duplicates failed");
        if (await service.ResolveAsync(new[] { "second" }, first) != second) throw new Exception("Direct jump failed");
        if (await service.ResolveAsync(new[] { "not-found-unique" }, first) is not null) throw new Exception("No match failed");
        if (!AppLog.Entries.Any(entry => entry.Category == "zoxide-detail" &&
                                        entry.Message.Contains("not-found-unique")) ||
             AppLog.Entries.Any(entry => entry.Category == "zoxide" &&
                                        (entry.Message.Contains("not-found-unique") || entry.Message.Contains(first))))
            throw new Exception("Private zoxide arguments must only reach the detailed log");
        var command = AddressCommand.Parse("zi \"日本語 space\" work");
        if (command is null || !command.Interactive || command.Words.Length != 2 || command.Words[0] != "日本語 space")
            throw new Exception("Command parsing failed");
        if (AddressCommand.Parse(@"C:\z\folder") is not null || AddressCommand.Parse("zebra") is not null)
            throw new Exception("Ordinary path treated as command");
        string quoted = Path.Combine(root, "quote' dollar$ & test");
        Directory.CreateDirectory(quoted);
        string cache = Path.Combine(root, "cache");
        string staged = ShellLauncher.StageZoxide(executable, cache);
        if (staged == executable || staged != ShellLauncher.StageZoxide(executable, cache))
            throw new Exception("Staged executable was not reused");
        File.WriteAllText(staged, "corrupted");
        if (staged != ShellLauncher.StageZoxide(executable, cache) ||
            !File.ReadAllBytes(staged).SequenceEqual(File.ReadAllBytes(executable)))
            throw new Exception("Staged executable was not repaired");
        string script = ShellLauncher.StartupScript(quoted, staged)
            + "[Console]::WriteLine((Get-Location).Path); [Console]::WriteLine((Get-Command z).Definition); [Console]::WriteLine((Get-Command zi).Definition);"
            + "[Console]::WriteLine((Get-Command zoxide.exe).Source); z second; [Console]::WriteLine((Get-Location).Path);";
        var start = new System.Diagnostics.ProcessStartInfo(ShellLauncher.FindPowerShell()!)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["_ZO_DATA_DIR"] = data;
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        using var process = System.Diagnostics.Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string shellOutput = await stdout;
        if (process.ExitCode != 0 || (await stderr).Length > 0 || !shellOutput.Contains(quoted, StringComparison.OrdinalIgnoreCase)
            || !shellOutput.Contains("__zoxide_z") || !shellOutput.Contains("__zoxide_zi")
            || !shellOutput.Contains(staged, StringComparison.OrdinalIgnoreCase)
            || !shellOutput.TrimEnd().EndsWith(second, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Shell startup/location/z aliases failed: " + shellOutput);
        string failureLog = Path.Combine(quoted, "logs", "startup.log");
        script = ShellLauncher.StartupScript(quoted, Path.Combine(cache, "missing.exe"), failureLog)
            + "[Console]::WriteLine((Get-Location).Path);";
        start.ArgumentList[2] = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var failedInit = System.Diagnostics.Process.Start(start)!;
        stdout = failedInit.StandardOutput.ReadToEndAsync();
        stderr = failedInit.StandardError.ReadToEndAsync();
        await failedInit.WaitForExitAsync();
        if (failedInit.ExitCode != 0 || (await stderr).Length > 0 ||
            !(await stdout).Contains(quoted, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(failureLog) || !File.ReadAllText(failureLog).Contains("stage=init failed"))
            throw new Exception("Shell startup did not recover and log the failed initialization: " + await stderr);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try { await service.QueryAsync(cancellation.Token); throw new Exception("Cancellation failed"); }
        catch (OperationCanceledException) { }
        try { await new ZoxideService(Path.Combine(root, "missing.exe"), data).QueryAsync(); throw new Exception("Missing exe accepted"); }
        catch (FileNotFoundException) { }
        var store = new AppPreferencesStore(Path.Combine(root, "settings.json"));
        var defaults = await store.LoadAsync();
        if (defaults.ZoxideEnabled || defaults.ZoxideRecordVisits) throw new Exception("Opt-in defaults failed");
        var settings = defaults with { ZoxideEnabled = true, ZoxideRecordVisits = false, ZoxidePath = executable };
        await store.SaveAsync(settings);
        var loaded = await store.LoadAsync();
        if (!loaded.ZoxideEnabled || loaded.ZoxideRecordVisits || loaded.ZoxidePath != executable)
            throw new Exception("Independent preferences failed");
        Console.WriteLine("PASS: isolated zoxide database, Unicode paths, cache reuse/repair, shell startup and initialization failure, cancellation, independent saved settings.");
    }
}
'@
Add-Type -TypeDefinition (($usings -join "`n") + "`nnamespace DirTrail.Services;`n" + $body + $checks) -CompilerOptions '/nullable:enable'
$root = Join-Path $WorkRoot ('DirTrail-ZoxideTest-' + [Guid]::NewGuid().ToString('N'))
$null = [DirTrail.Services.ZoxideChecks]::Run($root, (Get-Command zoxide.exe -ErrorAction Stop).Source).GetAwaiter().GetResult()
Write-Output "Harness retained at $root (personal zoxide database untouched)"
