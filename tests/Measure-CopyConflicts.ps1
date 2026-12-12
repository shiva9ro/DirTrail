#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('local-local','local-unc','unc-local','unc-unc')]
    [string[]]$Scenario = @('local-local'),
    [string]$UncRoot,
    [string]$LocalRoot = $env:TEMP,
    [ValidateRange(20,1000000)][int]$FileCount = 1000,
    [ValidateRange(1,100000)][int]$ConflictCount = 50,
    [ValidateRange(1,20)][int]$Rounds = 1,
    [string]$ResultsDirectory = (Join-Path $HOME 'Downloads'),
    [switch]$TransferCandidates,
    [switch]$PromptOnly,
    [switch]$PrepareGui,
    [switch]$WatchGui,
    [switch]$PhaseProfile,
    [Parameter(DontShow)][switch]$PhaseWorker
)
$ErrorActionPreference = 'Stop'
if ((!$WatchGui -and ($Scenario -match 'unc' -or ($PhaseProfile -and !$PSBoundParameters.ContainsKey('Scenario')))) -and
    $UncRoot -notmatch '^\\\\[^\\]+\\[^\\]+') {
    throw '-UncRoot にUNC共有パスを指定してください。'
}
if ($PhaseProfile) {
    if ($PromptOnly -or $PrepareGui -or $WatchGui -or $TransferCandidates -or $Rounds -ne 1) {
        throw '-PhaseProfile は1ケース専用です。他の計測モードとの同時指定はできません。'
    }
    if (!$PSBoundParameters.ContainsKey('Scenario')) { $Scenario = @('local-unc') }
    if (!$PSBoundParameters.ContainsKey('FileCount')) { $FileCount = 200 }
    if (!$PSBoundParameters.ContainsKey('ConflictCount')) { $ConflictCount = [Math]::Min(10, [int][Math]::Floor($FileCount / 20)) }
    if ($Scenario.Count -ne 1) { throw '-PhaseProfile ではコピー方向を1つ指定してください。' }
    if (!$PhaseWorker) {
        $startInfo = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME 'pwsh.exe'))
        $startInfo.UseShellExecute = $false
        foreach ($arg in @(
            '-NoProfile','-File',$PSCommandPath,'-PhaseProfile','-PhaseWorker',
            '-Scenario',$Scenario[0],'-FileCount',"$FileCount",'-ConflictCount',"$ConflictCount",
            '-LocalRoot',$LocalRoot,'-ResultsDirectory',$ResultsDirectory
        )) { $startInfo.ArgumentList.Add($arg) }
        if ($UncRoot) {
            $startInfo.ArgumentList.Add('-UncRoot')
            $startInfo.ArgumentList.Add($UncRoot)
        }
        Write-Host "Phase profile: $($Scenario[0]), $FileCount files, $ConflictCount conflicts, all skipped. Timeout: 150 seconds."
        $worker = [Diagnostics.Process]::Start($startInfo)
        try {
            if (!$worker.WaitForExit(150000)) {
                try { $worker.Kill($true) }
                catch [InvalidOperationException] { if (!$worker.HasExited) { throw } }
                [void]$worker.WaitForExit(2000)
                throw '150秒で計測を中止しました。表示済みの工程時間とテストフォルダーは確認できます。'
            }
            if ($worker.ExitCode -ne 0) { throw "工程計測が失敗しました。終了コード: $($worker.ExitCode)" }
        } finally {
            $worker.Dispose()
        }
        return
    }
}
if ($WatchGui) {
    $watch = @'
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class BenchKeys {
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
}
"@
$automation = [System.Windows.Automation.AutomationElement]
$ja = [System.Windows.Automation.PropertyCondition]::new($automation::NameProperty, '同名の項目があります')
$en = [System.Windows.Automation.PropertyCondition]::new($automation::NameProperty, 'Items with the same name')
$title = [System.Windows.Automation.OrCondition]::new($ja, $en)
$scope = [System.Windows.Automation.TreeScope]::Descendants
Write-Host 'DirTrailのテスト用コピー先で Ctrl+V を押してください。待ち受けは5分です。'
$deadline = [DateTime]::UtcNow.AddMinutes(5)
$wasDown = $false
$timer = $null
while ([DateTime]::UtcNow -lt $deadline) {
    if ($null -eq $timer) {
        $down = [BenchKeys]::GetAsyncKeyState(0x11) -lt 0 -and [BenchKeys]::GetAsyncKeyState(0x56) -lt 0
        if ($down -and !$wasDown) {
            $hwnd = [BenchKeys]::GetForegroundWindow()
            [uint32]$ownerPid = 0
            [void][BenchKeys]::GetWindowThreadProcessId($hwnd, [ref]$ownerPid)
            if ((Get-Process -Id $ownerPid -ErrorAction SilentlyContinue).ProcessName -eq 'DirTrail') {
                $timer = [Diagnostics.Stopwatch]::StartNew()
                $deadline = [DateTime]::UtcNow.AddMinutes(10)
                $window = $automation::FromHandle($hwnd)
            }
        }
        $wasDown = $down
    } else {
        try {
            $dialog = $window.FindFirst($scope, $title)
            if ($null -ne $dialog -and !$dialog.Current.IsOffscreen) {
                'DirTrail UI | Ctrl+V → confirmation visible: {0:N0} ms' -f $timer.Elapsed.TotalMilliseconds
                exit 0
            }
        } catch [System.Windows.Automation.ElementNotAvailableException] {}
    }
    Start-Sleep -Milliseconds 25
}
throw '入力または確認画面を検出できませんでした。'
'@
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($watch))
    & powershell.exe -NoProfile -EncodedCommand $encoded
    if ($LASTEXITCODE -ne 0) { throw 'DirTrailの確認画面を計測できませんでした。' }
    return
}
if ($ConflictCount -gt [Math]::Floor($FileCount / 20)) { throw '-ConflictCount は FileCount ÷ 20 以下にしてください。' }
if ($PromptOnly -and ($TransferCandidates -or $PrepareGui)) {
    throw '-PromptOnly は -TransferCandidates や -PrepareGui と同時に指定できません。'
}

$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
$framework = if ([Environment]::Version.Major -ge 10) { 'net10.0' } else { 'net8.0' }
$robo = Join-Path $packages "robosharp/1.6.3/lib/$framework/RoboSharp.dll"
if (!(Test-Path -LiteralPath $robo)) { throw "RoboSharpが見つかりません。DirTrail.csprojをrestoreしてください。 $robo" }
$refs = @(Get-ChildItem (Join-Path $PSHOME 'ref') -Filter '*.dll' | Select-Object -ExpandProperty FullName) + $robo
$nl = [Environment]::NewLine
$source = foreach ($name in 'ShellCopyService.cs','ShellCopyService.History.cs','ShellCopyService.RoboSharp.cs','NetworkLocation.cs','NewItemService.cs','BlankOfficeDocument.cs','OperationCenter.cs') {
    $body = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot "../Services/$name")
    if ($PhaseProfile -and $name -eq 'ShellCopyService.RoboSharp.cs') {
        # Insert timers only in the source compiled by this test.
        $markers = [ordered]@{
            'OperationCenter.Progress(status, 0, 0);' = 'AppLog.Phase("Staging");'
            'OperationCenter.Progress(status, 100, 99);' = 'AppLog.Phase("Publish");'
            'if (!_replaying) RecordCopies(copied, move: false, paths, target);' = 'AppLog.Phase("History");'
            'if (Directory.Exists(staging))' = 'AppLog.Phase("Cleanup");'
        }
        foreach ($anchor in $markers.Keys) {
            if ([regex]::Matches($body, [regex]::Escape($anchor)).Count -ne 1) {
                throw "工程計測の挿入位置が変わりました: $anchor"
            }
            $body = $body.Replace($anchor, $markers[$anchor] + $nl + $anchor)
        }
        foreach ($call in 'RunRoboSharp(job, status, bytes => Report(doneBytes + bytes))','CopyWithCopyFile2(file, Cancelled, bytes => Report(doneBytes + bytes))') {
            if ([regex]::Matches($body, [regex]::Escape($call)).Count -ne 1) {
                throw "転送計測の挿入位置が変わりました: $call"
            }
            $body = $body.Replace($call, 'AppLog.TimeTransfer(() => ' + $call + ')')
        }
        $checkPoints = [ordered]@{
            'var stamp = new FileInfo(file.Source);' = 'long fileCheck = System.Diagnostics.Stopwatch.GetTimestamp();'
            '(complete || SameStagedContents(file, staged, Cancelled));' = 'AppLog.FinishCheck(fileCheck);'
            'stamp.Refresh();' = 'fileCheck = System.Diagnostics.Stopwatch.GetTimestamp();'
            'var expected = new HashSet<string>(job.Files.Select(file => file.Staged)' = 'long treeCheck = System.Diagnostics.Stopwatch.GetTimestamp();'
            'foreach (var directory in job.Directories.AsEnumerable().Reverse())' = 'AppLog.FinishCheck(treeCheck);'
        }
        foreach ($anchor in $checkPoints.Keys) {
            if ([regex]::Matches($body, [regex]::Escape($anchor)).Count -ne 1) {
                throw "検証計測の挿入位置が変わりました: $anchor"
            }
            $insertion = $checkPoints[$anchor]
            $body = if ($anchor.StartsWith('(complete')) {
                $body.Replace($anchor, $anchor + $nl + $insertion)
            } else {
                $body.Replace($anchor, $insertion + $nl + $anchor)
            }
        }
        $verifyAnchor = 'stamp\.Refresh\(\);\s*VerifyCopySource\(stamp, file\);'
        if ([regex]::Matches($body, $verifyAnchor).Count -ne 1) { throw '転送後検証の挿入位置が変わりました。' }
        $body = [regex]::Replace($body, $verifyAnchor, { param($m) $m.Value + $nl + 'AppLog.FinishCheck(fileCheck);' })

        $publishBegin = $body.IndexOf('OperationCenter.Progress(status, 100, 99);', [StringComparison]::Ordinal)
        $publishEnd = $body.IndexOf('AppLog.Phase("History");', $publishBegin, [StringComparison]::Ordinal)
        $publishBody = $body.Substring($publishBegin, $publishEnd - $publishBegin)
        foreach ($call in 'MergeParentsAreCurrent(item.Target)','ReadCopyDestination(item.Target)') {
            if (!$publishBody.Contains($call)) { throw "反映時の照会計測の挿入位置が変わりました: $call" }
            $publishBody = $publishBody.Replace($call, 'AppLog.TimePublishCheck(() => ' + $call + ')')
        }
        foreach ($call in 'Directory.Move(item.Staged, item.Target)','File.Move(item.Staged, item.Target, overwrite: false)','File.Move(item.Staged, item.Target, overwrite: true)') {
            if (!$publishBody.Contains($call)) { throw "反映時の移動計測の挿入位置が変わりました: $call" }
            $publishBody = $publishBody.Replace($call, 'AppLog.TimePublishMove(() => ' + $call + ')')
        }
        $body = $body.Substring(0, $publishBegin) + $publishBody + $body.Substring($publishEnd)
    }
    "namespace DirTrail.Services {" + $body.Replace('namespace DirTrail.Services;','') + "}"
}
$bench = @'
namespace DirTrail.Services {
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
internal static class UiText {
    internal static string Get(string key) => key;
    internal static string Format(string key, params object[] args) => key + " " + string.Join(", ", args);
}
internal static class AppLog {
    internal static string DirectoryPath => Path.GetTempPath();
    internal static bool DetailedLogging => true;
    internal static int Robo, Fallback, File2;
    internal static bool Profile;
    internal static readonly Dictionary<string, double> PhaseTimes = new();
    internal static double TransferMs;
    internal static double VerificationMs;
    internal static double PublishCheckMs;
    internal static double PublishMoveMs;
    private static string? currentPhase;
    private static long phaseStarted;
    internal static void Phase(string? next) {
        long now = Stopwatch.GetTimestamp();
        if (currentPhase is not null) {
            double ms = Stopwatch.GetElapsedTime(phaseStarted, now).TotalMilliseconds;
            PhaseTimes[currentPhase] = ms;
            Console.WriteLine($"DirTrail | {currentPhase}: {ms:N0} ms");
            if (currentPhase == "Staging") {
                Console.WriteLine($"DirTrail | Transfer: {TransferMs:N0} ms");
                Console.WriteLine($"DirTrail | Verification: {VerificationMs:N0} ms");
                Console.WriteLine($"DirTrail | Staging setup and other work: {Math.Max(0, ms - TransferMs - VerificationMs):N0} ms");
            }
            if (currentPhase == "Publish") {
                Console.WriteLine($"DirTrail | Publish checks: {PublishCheckMs:N0} ms");
                Console.WriteLine($"DirTrail | Publish moves: {PublishMoveMs:N0} ms");
            }
        }
        currentPhase = next;
        phaseStarted = now;
        if (next is not null) Console.WriteLine($"DirTrail | {next} started");
    }
    internal static bool TimeTransfer(Func<bool> transfer) {
        long start = Stopwatch.GetTimestamp();
        try { return transfer(); }
        finally { TransferMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
    }
    internal static void FinishCheck(long start) => VerificationMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    internal static T TimePublishCheck<T>(Func<T> check) {
        long start = Stopwatch.GetTimestamp();
        try { return check(); }
        finally { PublishCheckMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
    }
    internal static void TimePublishMove(Action move) {
        long start = Stopwatch.GetTimestamp();
        try { move(); }
        finally { PublishMoveMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
    }
    internal static void Write(string category, string message, Exception? error = null) {
        if (message.Contains("engine=RoboSharp count=")) Interlocked.Increment(ref Robo);
        if (message.Contains("engine=RoboSharp fallback=CopyFile2")) Interlocked.Increment(ref Fallback);
        if (message.Contains("engine=CopyFile2 source=")) Interlocked.Increment(ref File2);
    }
}
public static class CopyConflictBenchmark {
    public static double? PhaseMs(string name) => AppLog.PhaseTimes.TryGetValue(name, out double time) ? time : null;
    public static double TransferMs => AppLog.TransferMs;
    public static double VerificationMs => AppLog.VerificationMs;
    public static double PublishCheckMs => AppLog.PublishCheckMs;
    public static double PublishMoveMs => AppLog.PublishMoveMs;
    private const int Groups = 20;
    private static readonly byte[] Incoming = Enumerable.Repeat((byte)1, 512).ToArray();
    private static readonly byte[] Existing = Enumerable.Repeat((byte)2, 512).ToArray();
    private static string Folder(int i) => $"d{i:D2}";
    private static string Name(int i) => $"f{i:D6}.bin";
    private static int Size(int count, int group) => count / Groups + (group < count % Groups ? 1 : 0);
    private static int Collisions(int count, int group, string layout) => layout switch {
        "concentrated" => group == 0 ? count : 0,
        "distributed" => Size(count, group),
        _ => 0
    };
    public static string MakeSource(string root, int count) {
        string source = Path.Combine(root, "payload");
        for (int g = 0; g < Groups; g++) {
            string folder = Directory.CreateDirectory(Path.Combine(source, Folder(g))).FullName;
            for (int i = 0; i < Size(count, g); i++) File.WriteAllBytes(Path.Combine(folder, Name(i)), Incoming);
        }
        return source;
    }
    public static void Prepare(string target, int conflicts, string layout) {
        for (int g = 0; g < Groups; g++) {
            string folder = Directory.CreateDirectory(Path.Combine(target, "payload", Folder(g))).FullName;
            File.WriteAllBytes(Path.Combine(folder, "destination-only.bin"), Existing);
            for (int i = 0; i < Collisions(conflicts, g, layout); i++) File.WriteAllBytes(Path.Combine(folder, Name(i)), Existing);
        }
    }
    public static double Scan(string target, int count, int conflicts, bool enumerate) {
        var elapsed = Stopwatch.StartNew();
        int found = 0;
        for (int g = 0; g < Groups; g++) {
            string folder = Path.Combine(target, "payload", Folder(g));
            var entries = enumerate
                ? new DirectoryInfo(folder).EnumerateFiles().ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase)
                : null;
            for (int i = 0; i < Size(count, g); i++) {
                string name = Name(i);
                FileInfo file;
                if (entries is not null) {
                    if (!entries.TryGetValue(name, out var match)) continue;
                    file = match;
                } else {
                    string path = Path.Combine(folder, name);
                    try { _ = File.GetAttributes(path); }
                    catch (FileNotFoundException) { continue; }
                    file = new FileInfo(path);
                }
                if (file.Length != 512 || file.LastWriteTimeUtc == default) throw new IOException(file.FullName);
                found++;
            }
        }
        elapsed.Stop();
        if (found != conflicts) throw new IOException($"Unexpected scan count: {found}, expected {conflicts}.");
        return elapsed.Elapsed.TotalMilliseconds;
    }
    public static (double? Prompt, double Total, int Robo, int Fallback, int File2) Current(
        string source, string target, int count, int conflicts, string layout, string decision, bool profile) {
        AppLog.Profile = profile;
        AppLog.Robo = AppLog.Fallback = AppLog.File2 = 0;
        var timer = Stopwatch.StartNew();
        var task = ShellCopyService.CopyAsync(new[] { source }, target, IntPtr.Zero);
        double? promptMs = null;
        while (!task.IsCompleted) {
            var state = OperationCenter.Snapshot().FirstOrDefault(item => item.Active && item.Destination == target);
            if (state?.Prompt is { } prompt) {
                if (promptMs is not null || prompt.Paths.Length != conflicts || prompt.Message != "CopyConflictPrompt") {
                    OperationCenter.Decide(state.Id, OperationDecision.Cancel, prompt);
                    throw new IOException("Unexpected DirTrail copy prompt.");
                }
                promptMs = timer.Elapsed.TotalMilliseconds;
                if (AppLog.Profile) Console.WriteLine($"DirTrail | Prompt: {promptMs:N0} ms");
                OperationCenter.Decide(state.Id, decision switch {
                    "cancel" => OperationDecision.Cancel,
                    "skip" => OperationDecision.Skip,
                    _ => OperationDecision.Proceed
                }, prompt);
            }
            if (timer.Elapsed.TotalMinutes > 20) {
                if (state is not null) OperationCenter.RequestCancellation(state.Id);
                throw new TimeoutException("DirTrail copy exceeded 20 minutes.");
            }
            Thread.Sleep(5);
        }
        double total = timer.Elapsed.TotalMilliseconds;
        if (AppLog.Profile) AppLog.Phase(null);
        bool cancelled = decision == "cancel";
        if (task.GetAwaiter().GetResult() == cancelled || (promptMs is null) != (conflicts == 0))
            throw new IOException("Unexpected DirTrail copy result.");
        if (cancelled && (AppLog.Robo != 0 || AppLog.File2 != 0))
            throw new IOException("DirTrail transferred files before confirmation.");
        Validate(target, count, conflicts, layout, decision);
        return (promptMs, total, AppLog.Robo, AppLog.Fallback, AppLog.File2);
    }
    public static void RemoveTarget(string root, string target) {
        string full = Path.GetFullPath(target);
        if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(full).StartsWith("target-", StringComparison.Ordinal)
            || File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Unsafe benchmark cleanup path.");
        Directory.Delete(full, recursive: true);
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CopyFile2(string source, string target, IntPtr options);

    public static double Transfer(string source, string stage, int count, int conflicts, string layout, string method) {
        var elapsed = Stopwatch.StartNew();
        for (int g = 0; g < Groups; g++) {
            string from = Path.Combine(source, Folder(g));
            string to = Directory.CreateDirectory(Path.Combine(stage, Folder(g))).FullName;
            int excluded = Collisions(conflicts, g, layout);
            int files = Size(count, g);
            if (excluded == files) continue;
            if (method == "hybrid" && excluded == 0 || method == "robocopy-filter" && excluded <= 1000) {
                var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "robocopy.exe")) {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                foreach (string arg in new[] { from, to, "/MT:8", "/R:0", "/W:0", "/COPY:DAT", "/NFL", "/NDL", "/NJH", "/NJS", "/NP" })
                    info.ArgumentList.Add(arg);
                if (excluded > 0) {
                    info.ArgumentList.Add("/XF");
                    for (int i = 0; i < excluded; i++) info.ArgumentList.Add(Name(i));
                }
                using var process = Process.Start(info) ?? throw new IOException("Robocopy did not start.");
                var output = process.StandardOutput.ReadToEndAsync();
                var errors = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                if (process.ExitCode >= 8) throw new IOException($"Robocopy {process.ExitCode}: {output.Result} {errors.Result}");
            } else {
                for (int i = excluded; i < files; i++)
                    Marshal.ThrowExceptionForHR(CopyFile2(Path.Combine(from, Name(i)), Path.Combine(to, Name(i)), IntPtr.Zero));
            }
        }
        elapsed.Stop();
        for (int g = 0; g < Groups; g++) {
            string folder = Path.Combine(stage, Folder(g));
            int excluded = Collisions(conflicts, g, layout);
            var files = new DirectoryInfo(folder).EnumerateFiles().ToDictionary(file => file.Name, StringComparer.OrdinalIgnoreCase);
            if (files.Count != Size(count, g) - excluded ||
                Enumerable.Range(excluded, Size(count, g) - excluded).Any(i => !files.TryGetValue(Name(i), out var file) || file.Length != Incoming.Length))
                throw new IOException("Candidate copied the wrong set of files: " + folder);
        }
        return elapsed.Elapsed.TotalMilliseconds;
    }
    private static void Validate(string target, int count, int conflicts, string layout, string decision) {
        bool cancelled = decision == "cancel";
        for (int g = 0; g < Groups; g++) {
            string folder = Path.Combine(target, "payload", Folder(g));
            int affected = Collisions(conflicts, g, layout);
            int files = cancelled ? affected : Size(count, g);
            if (Directory.EnumerateFiles(folder).Count() != files + 1) throw new IOException("Unexpected file count: " + folder);
            if (!File.ReadAllBytes(Path.Combine(folder, "destination-only.bin")).SequenceEqual(Existing))
                throw new IOException("Destination-only file changed: " + folder);
            for (int i = 0; i < files; i++) {
                string path = Path.Combine(folder, Name(i));
                var expected = (cancelled || decision == "skip") && i < affected ? Existing : Incoming;
                if (!File.ReadAllBytes(path).SequenceEqual(expected)) throw new IOException("Unexpected contents: " + path);
            }
        }
    }
}
}
'@
[void][Reflection.Assembly]::LoadFrom($robo)
# CS1701 is a compilation-wide assembly reference diagnostic. Suppress only
# that warning when RoboSharp targets an earlier .NET version than this host.
Add-Type -ReferencedAssemblies $refs -CompilerOptions '/nowarn:1701' -TypeDefinition ("#nullable enable" + $nl + ($source -join $nl) + $nl + $bench)

$run = 'DirTrail-ConflictBench-' + [guid]::NewGuid().ToString('N')
if (!$PrepareGui) { [void][IO.Directory]::CreateDirectory($ResultsDirectory) }
$resultPath = Join-Path $ResultsDirectory ($run + '.csv')
$failures = 0
foreach ($case in $Scenario) {
    try {
        $sourceBase = if ($case.StartsWith('unc-')) { $UncRoot } else { $LocalRoot }
        $targetBase = if ($case.EndsWith('-unc')) { $UncRoot } else { $LocalRoot }
        $srcRoot = Join-Path $sourceBase "$run-$case-source"
        $dstRoot = Join-Path $targetBase "$run-$case-destination"
        [void][IO.Directory]::CreateDirectory($dstRoot)
        Write-Host "Preparing $case ($FileCount files) $srcRoot"
        if ($PhaseProfile) { Write-Host "Test destination: $dstRoot" }
        $src = [DirTrail.Services.CopyConflictBenchmark]::MakeSource($srcRoot, $FileCount)
        if ($PrepareGui) {
            $dst = Join-Path $dstRoot 'target-gui'
            [DirTrail.Services.CopyConflictBenchmark]::Prepare($dst, $ConflictCount, 'distributed')
            Write-Host "Copy this folder in DirTrail: $src"
            Write-Host "Paste into this folder:       $dst"
            continue
        }
        $layouts = if ($PhaseProfile) { @('concentrated') } elseif ($PromptOnly) { @('concentrated','distributed') } else { @('none','concentrated','distributed') }
        for ($round = 1; $round -le $Rounds; $round++) {
            foreach ($layout in $layouts) {
                $count = if ($layout -eq 'none') { 0 } else { $ConflictCount }
                $decisions = if ($PhaseProfile) { @('skip') } elseif ($PromptOnly) { @('cancel') } elseif ($count -eq 0) { @('none') } else { @('replace','skip') }
                foreach ($decision in $decisions) {
                    $dst = Join-Path $dstRoot "target-$round-$layout-$decision"
                    Write-Host "Measuring $case round $round, $layout / $decision"
                    [DirTrail.Services.CopyConflictBenchmark]::Prepare($dst, $count, $layout)
                    $actual = [DirTrail.Services.CopyConflictBenchmark]::Current($src, $dst, $FileCount, $count, $layout, $decision, $PhaseProfile.IsPresent)
                    if ($PhaseProfile) {
                        $stage = [DirTrail.Services.CopyConflictBenchmark]::PhaseMs('Staging')
                        $transfer = [DirTrail.Services.CopyConflictBenchmark]::TransferMs
                        $verification = [DirTrail.Services.CopyConflictBenchmark]::VerificationMs
                        $profileRow = [pscustomobject]@{
                            Scenario = $case; Decision = $decision; Files = $FileCount; Conflicts = $count
                            PromptMs = $actual.Item1; TotalMs = $actual.Item2
                            StagingMs = $stage; TransferMs = $transfer
                            VerificationMs = $verification; StagingOtherMs = $stage - $transfer - $verification
                            PublishMs = [DirTrail.Services.CopyConflictBenchmark]::PhaseMs('Publish')
                            PublishCheckMs = [DirTrail.Services.CopyConflictBenchmark]::PublishCheckMs
                            PublishMoveMs = [DirTrail.Services.CopyConflictBenchmark]::PublishMoveMs
                            HistoryMs = [DirTrail.Services.CopyConflictBenchmark]::PhaseMs('History')
                            CleanupMs = [DirTrail.Services.CopyConflictBenchmark]::PhaseMs('Cleanup')
                            RoboSharpJobs = $actual.Item3; RoboFallbacks = $actual.Item4; CopyFile2Files = $actual.Item5
                        }
                        $profileRow | Export-Csv -LiteralPath $resultPath -NoTypeInformation -Encoding utf8
                        $profileRow | Format-List | Out-Host
                        continue
                    }
                    if (!$PromptOnly) {
                        [DirTrail.Services.CopyConflictBenchmark]::RemoveTarget($dstRoot, $dst)
                        [DirTrail.Services.CopyConflictBenchmark]::Prepare($dst, $count, $layout)
                    }
                    if ($round % 2 -eq 1) {
                        $probe = [DirTrail.Services.CopyConflictBenchmark]::Scan($dst, $FileCount, $count, $false)
                        $listed = [DirTrail.Services.CopyConflictBenchmark]::Scan($dst, $FileCount, $count, $true)
                    } else {
                        $listed = [DirTrail.Services.CopyConflictBenchmark]::Scan($dst, $FileCount, $count, $true)
                        $probe = [DirTrail.Services.CopyConflictBenchmark]::Scan($dst, $FileCount, $count, $false)
                    }
                    $candidate = @{}
                    if ($TransferCandidates -and $decision -eq 'skip') {
                        $methods = if ($round % 2 -eq 1) { 'file2','hybrid','robocopy-filter' } else { 'robocopy-filter','hybrid','file2' }
                        foreach ($method in $methods) {
                            $stage = Join-Path $dstRoot "target-stage-$round-$layout-$method"
                            $candidate[$method] = [DirTrail.Services.CopyConflictBenchmark]::Transfer($src, $stage, $FileCount, $count, $layout, $method)
                            [DirTrail.Services.CopyConflictBenchmark]::RemoveTarget($dstRoot, $stage)
                        }
                    }
                    $row = [pscustomobject]@{
                        Scenario = $case; Round = $round; Layout = $layout; Decision = $decision
                        Files = $FileCount; Conflicts = $count
                        DirTrailPromptMs = $actual.Item1; DirTrailAfterDecisionMs = $(if ($count -and !$PromptOnly) {$actual.Item2 - $actual.Item1})
                        DirTrailTotalMs = $actual.Item2
                        DirTrailRoboSharpJobs = $actual.Item3; DirTrailRoboFallbacks = $actual.Item4
                        DirTrailCopyFile2Files = $actual.Item5
                        ProbePathsMs = $probe; EnumerateFoldersMs = $listed
                        StageCopyFile2Ms = $candidate['file2']; StageHybridMs = $candidate['hybrid']
                        StageRobocopyFilterMs = $candidate['robocopy-filter']
                    }
                    $row | Export-Csv -LiteralPath $resultPath -Append -NoTypeInformation -Encoding utf8
                    $row | Format-List | Out-Host
                    [DirTrail.Services.CopyConflictBenchmark]::RemoveTarget($dstRoot, $dst)
                }
            }
        }
    } catch {
        $failures++
        Write-Warning ("{0} stopped: {1}" -f $case, $_.Exception.GetBaseException().Message)
    }
}
if (!$PrepareGui -and (Test-Path -LiteralPath $resultPath)) { Write-Host "CSV: $resultPath" }
Write-Host "Retained test directories use prefix: $run"
if ($failures) { throw "$failures benchmark scenario(s) failed. See the warnings and any CSV results above." }
