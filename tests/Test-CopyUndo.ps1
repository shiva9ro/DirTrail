[CmdletBinding(DefaultParameterSetName = 'Full')]
param(
    [string]$ParentDirectory = ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads/DirTrail-TestResults')),
    [Parameter(ParameterSetName = 'Full')][switch]$TestRecycle,
    [Parameter(Mandatory, ParameterSetName = 'Robocopy')][switch]$RobocopyOnly,
    [Parameter(Mandatory, ParameterSetName = 'Network')][switch]$TestNetworkCopy,
    [Parameter(Mandatory, ParameterSetName = 'NonInteractive')][switch]$NonInteractiveUndo,
    [Parameter(Mandatory, ParameterSetName = 'SharedNormal')][switch]$SharedNormal
)

$ErrorActionPreference = 'Stop'
if ($PSCmdlet.ParameterSetName -eq 'Full') {
    Write-Warning 'The full undo test may show Windows Shell deletion confirmations for files in its test folder.'
}
[xml]$appProject = Get-Content -LiteralPath "$PSScriptRoot/../DirTrail.csproj" -Raw
$robosharpVersion = $appProject.SelectSingleNode("//PackageReference[@Include='RoboSharp']").GetAttribute('Version')
$sources = @('ShellCopyService.cs','ShellCopyService.History.cs','ShellCopyService.RoboSharp.cs','NetworkLocation.cs','NewItemService.cs','BlankOfficeDocument.cs','OperationCenter.cs') | ForEach-Object {
    $text = Get-Content (Join-Path $PSScriptRoot "../Services/$_") -Raw
    if ($TestNetworkCopy -and $_ -eq 'ShellCopyService.RoboSharp.cs') {
        # Exercise the network planning branch even when the test host has no SMB share.
        $text = $text.Replace('NetworkLocation.IsNetwork(target)', 'true')
    }
    "namespace DirTrail.Services {`n" + $text.Replace('namespace DirTrail.Services;','') + "`n}"
}
$checks = @'
public static class UndoChecks {
    public static void Main(string[] args)
    {
        string root = args[0];
        Console.WriteLine($"Copy tests: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; fixtures: {root}");
        switch (args[1])
        {
            case "noninteractive":
                RunNonInteractiveUndo(root);
                break;
            case "shared-normal":
                RunSharedNormal(root, args[2], args[3], args[4]);
                break;
            case "network":
                RunNetworkCopy(root);
                break;
            case "robocopy":
                RunRobocopy(root, replay: false);
                CheckReadOnlyDeletion(root);
                break;
            case "full":
            case "recycle":
                Run(root, testRecycle: args[1] == "recycle");
                RunRobocopy(root, replay: true);
                break;
            default:
                throw new ArgumentException($"Unknown copy test mode: {args[1]}");
        }
    }

    private static void RunSharedNormal(string root, string evidence, string checkpoint, string pwsh)
    {
        string selected = Path.Combine(root, "Smoke source", "日本語 copy.txt");
        string target = Path.Combine(root, "Smoke destination");
        string assembly = typeof(UndoChecks).Assembly.Location;
        string? executable = Environment.ProcessPath;
        string Digest(string path) => Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        File.WriteAllText(Path.Combine(evidence, "build.json"), System.Text.Json.JsonSerializer.Serialize(new {
            executable, executableSha256 = executable is null ? null : Digest(executable),
            assembly, assemblySha256 = Digest(assembly), pid = Environment.ProcessId,
            architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString()
        }));

        var previous = OperationCenter.Snapshot().Select(item => item.Id).ToHashSet();
        void Confirm(string stage)
        {
            var current = OperationCenter.Snapshot();
            File.WriteAllText(Path.Combine(evidence, stage + "-operations.json"),
                System.Text.Json.JsonSerializer.Serialize(current));
            if (stage != "Initial")
            {
                string title = stage == "Undo" ? "削除" : "コピー";
                string subject = stage == "Undo" ? Path.Combine(target, Path.GetFileName(selected)) : target;
                var matching = current.Where(item => !previous.Contains(item.Id) && item.Title == title &&
                    (stage == "Undo" ? item.Source : item.Destination) == subject).ToArray();
                if (matching.Length != 1)
                    throw new IOException($"Inconclusive: no unique operation status for {stage}.");
                if (matching[0].Active || matching[0].State != "完了")
                    throw new IOException($"Fail: {stage} operation status was {matching[0].State}.");
                previous.Add(matching[0].Id);
            }
            var start = new System.Diagnostics.ProcessStartInfo(pwsh) { UseShellExecute = false };
            foreach (string argument in new[] { "-NoProfile", "-File", checkpoint, root, evidence, stage })
                start.ArgumentList.Add(argument);
            using var verification = System.Diagnostics.Process.Start(start)
                ?? throw new IOException("Error: could not start the independent verifier.");
            if (!verification.WaitForExit(30000))
            {
                verification.Kill();
                throw new IOException("Error: independent verifier timed out.");
            }
            if (verification.ExitCode != 0)
                throw new IOException($"Independent verification failed at {stage}.");
        }

        Confirm("Initial");
        if (!ShellCopyService.CopyAsync(new[] { selected }, target, IntPtr.Zero).GetAwaiter().GetResult())
            throw new IOException("Fail: copy did not report success.");
        Confirm("Copy");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        Confirm("Undo");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero, true).GetAwaiter().GetResult();
        Confirm("Redo");
    }

    public static void RunNetworkCopy(string root) {
        string source = Path.Combine(root, "source", "folder"), target = Path.Combine(root, "target");
        string excluded = Path.Combine(source, "left", "同名 file.txt");
        string included = Path.Combine(source, "right", "同名 file.txt");
        string left = Path.Combine(target, "folder", "left");
        string right = Path.Combine(target, "folder", "right");
        Directory.CreateDirectory(Path.GetDirectoryName(excluded)!);
        Directory.CreateDirectory(Path.GetDirectoryName(included)!);
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        File.WriteAllText(excluded, "skip me");
        File.WriteAllText(included, "copy me");
        string old = Path.Combine(left, Path.GetFileName(excluded));
        File.WriteAllText(old, "preserve me");
        File.WriteAllText(Path.Combine(left, "destination-only.txt"), "destination only");
        for (int i = 0; i < 20; i++)
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(excluded)!, $"f{i}.txt"), i.ToString());
        int started = 0;
        AppLog.OnRobocopy = () => started++;
        AppLog.OnRoboFallback = () => throw new Exception("The filtered Robocopy job unexpectedly fell back.");
        try {
            using var locked = File.Open(excluded, FileMode.Open, FileAccess.Read, FileShare.None);
            var copy = ShellCopyService.CopyAsync(new[] { source }, target, IntPtr.Zero);
            OperationSnapshot? prompt = null;
            if (!System.Threading.SpinWait.SpinUntil(() => copy.IsCompleted ||
                (prompt = OperationCenter.Snapshot().FirstOrDefault(item => item.Prompt is not null)) is not null, 10000) ||
                prompt?.Prompt?.Paths.SingleOrDefault() != old)
                throw new Exception("Expected exactly one conflict from the destination listing.");
            OperationCenter.Decide(prompt.Id, OperationDecision.Skip);
            bool copied = copy.GetAwaiter().GetResult();
            if (started != 1)
                throw new Exception($"Expected one RoboSharp start-begin event for the filtered copy; observed {started}.");
            if (!copied || AppLog.CopyFile2Files != 0 ||
                File.ReadAllText(old) != "preserve me" ||
                File.ReadAllText(Path.Combine(right, Path.GetFileName(included))) != "copy me" ||
                File.ReadAllText(Path.Combine(left, "destination-only.txt")) != "destination only" ||
                Directory.GetFiles(left).Length != 22)
                throw new Exception("Filtered network copy did not preserve the exact transfer plan.");
        } finally { AppLog.OnRobocopy = AppLog.OnRoboFallback = null; }
        Console.WriteLine("PASS: bulk destination lookup, exact full-path exclusions, same basename in another directory and locked skipped source.");
    }
    private static void CheckReadOnlyDeletion(string root) {
        string parent = Path.Combine(root, "permanent-readonly");
        string child = Directory.CreateDirectory(Path.Combine(parent, "0")).FullName;
        File.SetAttributes(child, File.GetAttributes(child) | FileAttributes.ReadOnly);
        ShellCopyService.PermanentFixture = parent;
        try {
            bool Delete() {
                var task = ShellCopyService.DeleteAsync(new[] { parent }, IntPtr.Zero);
                OperationSnapshot? prompt = null;
                if (!System.Threading.SpinWait.SpinUntil(() =>
                    (prompt = OperationCenter.Snapshot().FirstOrDefault(x => x.Prompt?.Paths.Contains(parent) == true)) != null, 5000))
                    throw new Exception("Expected permanent delete confirmation");
                OperationCenter.Decide(prompt!.Id, OperationDecision.Proceed, prompt.Prompt);
                if (!task.Wait(10000)) throw new Exception("Delete timeout");
                return task.Result;
            }
            string file = Path.Combine(child, "protected.txt");
            File.WriteAllText(file, "keep");
            File.SetAttributes(file, FileAttributes.ReadOnly);
            if (Delete() || File.ReadAllText(file) != "keep" || !File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly))
                throw new Exception("Read-only file was not protected");
            File.SetAttributes(file, FileAttributes.Normal);
            if (!Delete() || Directory.Exists(parent) || Directory.Exists(child))
                throw new Exception("Failed to remove read-only directory");
            Console.WriteLine("Read-only directory and file checks passed");
        } finally { ShellCopyService.PermanentFixture = null; }
    }

    public static void RunRobocopy(string root, bool replay) {
        var failure = new IOException("reported by service");
        Guid failed = OperationCenter.Begin("コピー", Array.Empty<string>(), null);
        OperationCenter.CompleteFailure(failed, failure);
        OperationCenter.ReportFailure("Paste failed", failure.Message, failure);
        if (OperationCenter.Snapshot().Count(item => item.State == "失敗") != 1)
            throw new Exception("Service failure was recorded twice");
        OperationCenter.Dismiss(failed);
        string source = Path.Combine(root, "fast-source"), target = Path.Combine(root, "fast-target");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(target);
        var inputs = new[] { Path.Combine(source, "日本語.txt"), Path.Combine(source, "with space.txt") };
        File.WriteAllText(inputs[0], "first");
        File.WriteAllText(inputs[1], "second");
        File.WriteAllText(Path.Combine(source, "unselected.txt"), "do not copy");
        var outputs = inputs.Select(path => Path.Combine(target, Path.GetFileName(path))).ToArray();
        var original = File.GetAttributes(source);
        File.SetAttributes(source, original | FileAttributes.ReadOnly);
        try {
            if (!ShellCopyService.CopyAsync(inputs, target, IntPtr.Zero).GetAwaiter().GetResult() ||
                !File.GetAttributes(source).HasFlag(FileAttributes.ReadOnly) ||
                !AppLog.SawTransferProgress || File.ReadAllText(outputs[0]) != "first" || File.ReadAllText(outputs[1]) != "second" ||
                Directory.GetFileSystemEntries(target).Length != 2)
                throw new Exception("Robocopy copy or staging cleanup failed");
        } finally { File.SetAttributes(source, original); }
        if (ShellCopyService.HistoryAction(false, out _) != "コピー")
            throw new Exception("Robocopy batch was not recorded");

        string cancelledTarget = Path.Combine(root, "fast-cancel");
        Directory.CreateDirectory(cancelledTarget);
        bool cancellationRequested = false;
        AppLog.OnRobocopy = () => {
            var operation = OperationCenter.Snapshot().Single(item => item.Active && item.Destination == cancelledTarget);
            string staging = Path.Combine(cancelledTarget, $".DirTrail-copy-{operation.Id:N}");
            if (!Directory.Exists(staging)) throw new Exception("Copy staging was not found");
            var deletion = ShellCopyService.DeleteAsync(new[] { staging }, IntPtr.Zero);
            var queued = OperationCenter.Snapshot().Single(item => item.Active && item.Source == staging);
            if (queued.State != "待機中") throw new Exception("Delete of active copy staging did not wait");
            ShellCopyService.Cancel(queued.Id);
            if (deletion.GetAwaiter().GetResult() || !Directory.Exists(staging))
                throw new Exception("Cancelling the queued delete mutated copy staging");
            ShellCopyService.Cancel(operation.Id);
            cancellationRequested = true;
        };
        try {
            bool copied = ShellCopyService.CopyAsync(inputs, cancelledTarget, IntPtr.Zero).GetAwaiter().GetResult();
            if (!cancellationRequested)
                throw new Exception("The RoboSharp start-begin callback did not request cancellation.");
            if (copied ||
                Directory.GetFileSystemEntries(cancelledTarget).Length != 0 || !inputs.All(File.Exists))
                throw new Exception("Cancelled Robocopy published a file or left staging behind");
        } finally { AppLog.OnRobocopy = null; }

        string fallbackTarget = Path.Combine(root, "fast-fallback");
        Directory.CreateDirectory(fallbackTarget);
        using (var locked = File.Open(inputs[1], FileMode.Open, FileAccess.Read, FileShare.None)) {
            bool fallback = false;
            AppLog.CopyFile2Files = 0;
            AppLog.OnRoboFallback = () => { fallback = true; locked.Dispose(); };
            try {
                if (!ShellCopyService.CopyAsync(inputs, fallbackTarget, IntPtr.Zero).GetAwaiter().GetResult() ||
                    !fallback || AppLog.CopyFile2Files != 1 ||
                    File.ReadAllText(Path.Combine(fallbackTarget, "日本語.txt")) != "first" ||
                    File.ReadAllText(Path.Combine(fallbackTarget, "with space.txt")) != "second" ||
                    Directory.GetFileSystemEntries(fallbackTarget).Length != 2)
                    throw new Exception("CopyFile2 fallback did not complete the RoboSharp batch");
            } finally { AppLog.OnRoboFallback = null; }
        }
        if (replay) {
            ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
            ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
            if (outputs.Any(File.Exists) || !inputs.All(File.Exists))
                throw new Exception("Robocopy batch undo failed");
            ShellCopyService.UndoCopyAsync(IntPtr.Zero, true).GetAwaiter().GetResult();
            if (File.ReadAllText(outputs[0]) != "first" || File.ReadAllText(outputs[1]) != "second")
                throw new Exception("Robocopy batch redo failed");
        }
        string nested = Path.Combine(source, "folder");
        Directory.CreateDirectory(Path.Combine(nested, "empty"));
        File.WriteAllText(Path.Combine(nested, "nested.txt"), "nested");
        string folderTarget = Path.Combine(root, "folder-target");
        string singleTarget = Path.Combine(root, "single-target");
        Directory.CreateDirectory(folderTarget);
        Directory.CreateDirectory(singleTarget);
        if (!ShellCopyService.CopyAsync(new[] { nested }, folderTarget, IntPtr.Zero).GetAwaiter().GetResult() ||
            !Directory.Exists(Path.Combine(folderTarget, "folder", "empty")) ||
            File.ReadAllText(Path.Combine(folderTarget, "folder", "nested.txt")) != "nested")
            throw new Exception("Recursive RoboSharp copy failed");
        if (!ShellCopyService.CopyAsync(new[] { inputs[0] }, singleTarget, IntPtr.Zero).GetAwaiter().GetResult() ||
            File.ReadAllText(Path.Combine(singleTarget, "日本語.txt")) != "first")
            throw new Exception("Single-file CopyFile2 copy failed");
        foreach (var decision in new[] { OperationDecision.Cancel, OperationDecision.Skip, OperationDecision.Proceed })
        {
            foreach (string input in inputs)
                File.WriteAllText(Path.Combine(target, Path.GetFileName(input)), "old");
            var copy = ShellCopyService.CopyAsync(inputs, target, IntPtr.Zero);
            OperationSnapshot? confirmation = null;
            if (!System.Threading.SpinWait.SpinUntil(() => copy.IsCompleted ||
                (confirmation = OperationCenter.Snapshot().FirstOrDefault(item => item.Prompt is not null)) is not null, 10000) ||
                confirmation?.Prompt?.Paths.Length != inputs.Length || !confirmation.Prompt.CanSkip)
                throw new Exception("Expected one confirmation for every conflicting file");
            OperationCenter.Decide(confirmation.Id, decision);
            if (!copy.Wait(10000) || copy.Result != (decision != OperationDecision.Cancel))
                throw new Exception("Unexpected conflict operation result");
            foreach (string input in inputs)
                if (File.ReadAllText(Path.Combine(target, Path.GetFileName(input))) !=
                    (decision == OperationDecision.Proceed ? File.ReadAllText(input) : "old"))
                    throw new Exception("Destination did not respect the confirmation decision");
        }
        File.WriteAllText(Path.Combine(folderTarget, "folder", "nested.txt"), "preserve destination");
        string destinationOnly = Path.Combine(folderTarget, "folder", "destination-only.txt");
        File.WriteAllText(destinationOnly, "keep");
        Directory.CreateDirectory(Path.Combine(nested, "new-empty"));
        var mixed = ShellCopyService.CopyAsync(new[] { nested, inputs[0] }, folderTarget, IntPtr.Zero);
        OperationSnapshot? mergePrompt = null;
        if (!System.Threading.SpinWait.SpinUntil(() => mixed.IsCompleted ||
            (mergePrompt = OperationCenter.Snapshot().FirstOrDefault(item => item.Prompt is not null)) is not null, 10000) ||
            mergePrompt?.Prompt?.Paths.SingleOrDefault() != Path.Combine(folderTarget, "folder", "nested.txt"))
            throw new Exception("Folder merge must prompt for the conflicting child file");
        OperationCenter.Decide(mergePrompt!.Id, OperationDecision.Proceed);
        if (!mixed.GetAwaiter().GetResult() ||
            File.ReadAllText(Path.Combine(folderTarget, "folder", "nested.txt")) != "nested" ||
            File.ReadAllText(destinationOnly) != "keep" ||
            !Directory.Exists(Path.Combine(folderTarget, "folder", "new-empty")) ||
            File.ReadAllText(Path.Combine(folderTarget, "日本語.txt")) != "first" ||
            !Directory.Exists(Path.Combine(folderTarget, "folder", "empty")))
            throw new Exception("Folder merge must replace approved files and preserve the destination tree");
        if (replay) {
            ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
            if (File.ReadAllText(Path.Combine(folderTarget, "folder", "nested.txt")) != "nested" ||
                File.ReadAllText(destinationOnly) != "keep" ||
                Directory.Exists(Path.Combine(folderTarget, "folder", "new-empty")) ||
                File.Exists(Path.Combine(folderTarget, "日本語.txt")))
                throw new Exception("Undo must only remove new items from the merged destination");
        }
        string skipTarget = Path.Combine(root, "skip-merge");
        string skipFolder = Path.Combine(skipTarget, "folder");
        Directory.CreateDirectory(skipFolder);
        string oldChild = Path.Combine(skipFolder, "nested.txt");
        File.WriteAllText(oldChild, "keep on skip");
        using (File.Open(Path.Combine(nested, "nested.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var merge = ShellCopyService.CopyAsync(new[] { nested }, skipTarget, IntPtr.Zero);
            mergePrompt = null;
            if (!System.Threading.SpinWait.SpinUntil(() => merge.IsCompleted ||
                (mergePrompt = OperationCenter.Snapshot().FirstOrDefault(item => item.Prompt is not null)) is not null, 10000) ||
                mergePrompt?.Prompt?.Paths.SingleOrDefault() != oldChild)
                throw new Exception("Expected an overwrite prompt for the nested file");
            OperationCenter.Decide(mergePrompt!.Id, OperationDecision.Skip);
            if (!merge.GetAwaiter().GetResult() || File.ReadAllText(oldChild) != "keep on skip" ||
                !Directory.Exists(Path.Combine(skipFolder, "new-empty")))
                throw new Exception("Skipping a nested conflict must not read that file or skip unrelated items");
        }
        Console.WriteLine("PASS: RoboSharp and CopyFile2 copy, progress, cleanup, and batch conflict decisions.");
        CheckLockedCopy(root, inputs);
    }
    private static void CheckLockedCopy(string root, string[] inputs) {
        OperationSnapshot WaitForLock(System.Threading.Tasks.Task<bool> copy, string target) {
            OperationSnapshot? current = null;
            if (!System.Threading.SpinWait.SpinUntil(() => copy.IsCompleted ||
                (current = OperationCenter.Snapshot().FirstOrDefault(item =>
                    item.Destination == target && item.Prompt is not null)) is not null, 10000) ||
                current?.Prompt is not { Message: "OperationLockedCopyPrompt", Action: "OperationRetry",
                    CanSkip: false, CanProceed: true } prompt || prompt.Paths.Single() != inputs[1])
                throw new Exception("Missing locked copy retry prompt or incorrect file path", copy.Exception);
            if (inputs.Any(path => File.Exists(Path.Combine(target, Path.GetFileName(path)))))
                throw new Exception("A copy was published before the locked file was resolved");
            return current;
        }

        string retryTarget = Directory.CreateDirectory(Path.Combine(root, "locked-retry")).FullName;
        int starts = 0;
        AppLog.OnRobocopy = () => starts++;
        AppLog.OnRoboFallback = () => { };
        AppLog.CopyFile2Files = 0;
        try {
            using var locked = File.Open(inputs[1], FileMode.Open, FileAccess.Read, FileShare.None);
            var copy = ShellCopyService.CopyAsync(inputs, retryTarget, IntPtr.Zero);
            var first = WaitForLock(copy, retryTarget);
            OperationCenter.Decide(first.Id, OperationDecision.Proceed, first.Prompt);
            var second = WaitForLock(copy, retryTarget);
            if (first.Id != second.Id || ReferenceEquals(first.Prompt, second.Prompt))
                throw new Exception("Retry did not prompt again for the same operation");
            locked.Dispose();
            OperationCenter.Decide(second.Id, OperationDecision.Proceed, second.Prompt);
            if (!copy.Wait(10000) || !copy.Result || starts != 1 || AppLog.CopyFile2Files != 3 ||
                Directory.GetFileSystemEntries(retryTarget).Length != 2 ||
                inputs.Any(path => File.ReadAllText(Path.Combine(retryTarget, Path.GetFileName(path))) != File.ReadAllText(path)))
                throw new Exception("Retry repeated the batch, lost data or left staging behind");
        } finally { AppLog.OnRobocopy = null; AppLog.OnRoboFallback = null; }

        string cancelTarget = Directory.CreateDirectory(Path.Combine(root, "locked-cancel")).FullName;
        using (File.Open(inputs[1], FileMode.Open, FileAccess.Read, FileShare.None)) {
            var copy = ShellCopyService.CopyAsync(new[] { inputs[1] }, cancelTarget, IntPtr.Zero);
            var pending = WaitForLock(copy, cancelTarget);
            OperationCenter.Decide(pending.Id, OperationDecision.Cancel, pending.Prompt);
            if (!copy.Wait(10000) || copy.Result || Directory.GetFileSystemEntries(cancelTarget).Length != 0)
                throw new Exception("Cancelled locked copy published a file or left staging behind");
            var final = OperationCenter.Snapshot().Single(item => item.Id == pending.Id);
            if (final.State != "中断" || final.Issues?.Single().Path != inputs[1] ||
                final.Issues.Single().ErrorCode != unchecked((int)0x80070020))
                throw new Exception("Cancelled copy lost its locked file detail");
        }
        Console.WriteLine("PASS: locked copy retry, repeated lock, cancellation and cleanup.");
    }
    private static System.Threading.Tasks.Task Restore(string recyclePath, IntPtr owner) {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
        dynamic items = shell.NameSpace(10).Items();
        for (int i=0; i<(int)items.Count; i++) {
            dynamic item = items.Item(i);
            if (!string.Equals((string)item.Path, recyclePath, StringComparison.OrdinalIgnoreCase)) continue;
            item.InvokeVerb("undelete");
            return System.Threading.Tasks.Task.CompletedTask;
        }
        throw new IOException("Exact recycled item not found");
    }
    public static void Run(string root, bool testRecycle) {
        string source = Path.Combine(root, "source"), target = Path.Combine(root, "target");
        Directory.CreateDirectory(source); Directory.CreateDirectory(target);
        string file = Path.Combine(source, "sample.txt"); File.WriteAllText(file,"test");
        string copied = Path.Combine(target,"sample.txt");
        string independent = NewItemService.CreateAsync(root, "independent", true).GetAwaiter().GetResult();
        string folder = Path.Combine(source,"folder"); Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder,"child.txt"),"child");
        ShellCopyService.CopyAsync(new[]{file,folder},target,IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if (File.Exists(copied) || !File.Exists(file)) throw new Exception("Undo damaged source or left target");
        if(Directory.Exists(Path.Combine(target,"folder")) || !Directory.Exists(folder)) throw new Exception("Folder undo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
        if (File.ReadAllText(copied)!="test") throw new Exception("Redo failed");
        if(File.ReadAllText(Path.Combine(target,"folder","child.txt"))!="child") throw new Exception("Folder redo failed");
        File.AppendAllText(copied,"changed");
        bool refused=false;
        try { ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult(); } catch(IOException) { refused=true; }
        if(!refused || !File.Exists(copied)) throw new Exception("Changed copy must be preserved");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if(Directory.Exists(Path.Combine(target,"folder"))) throw new Exception("Remaining item in the failed batch was lost");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if(Directory.Exists(independent)) throw new Exception("Unrelated older history was lost");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
        if(!Directory.Exists(independent) || !Directory.Exists(Path.Combine(target,"folder")) || File.ReadAllText(copied)!="testchanged")
            throw new Exception("Redo did not preserve the valid remainder and the modified copy");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.CopyAsync(new[]{file},source,IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if(Directory.GetFiles(source).Length!=1 || !File.Exists(file)) throw new Exception("Duplicate undo failed");
        string movedTo = Path.Combine(root, "moved");
        CheckMoveHistory(file, folder, movedTo);
        string stackSource = Path.Combine(root,"stack-source"), stackTarget = Path.Combine(root,"stack-target");
        Directory.CreateDirectory(stackSource); Directory.CreateDirectory(stackTarget);
        for(int i=0;i<21;i++) {
            string path=Path.Combine(stackSource,i+".txt"); File.WriteAllText(path,"batch"+i);
            ShellCopyService.CopyAsync(new[]{path},stackTarget,IntPtr.Zero).GetAwaiter().GetResult();
        }
        for(int i=20;i>=1;i--) {
            ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
            if(File.Exists(Path.Combine(stackTarget,i+".txt"))) throw new Exception("Undo stack order failed");
        }
        if(ShellCopyService.HistoryAction(false, out _)!=null || !File.Exists(Path.Combine(stackTarget,"0.txt"))) throw new Exception("20-operation limit failed");
        for(int i=1;i<=20;i++) {
            ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
            if(!File.Exists(Path.Combine(stackTarget,i+".txt"))) throw new Exception("Redo stack order failed");
        }
        if(ShellCopyService.HistoryAction(true, out _)!=null) throw new Exception("Redo not exhausted");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        string branch=Path.Combine(stackSource,"branch.txt"); File.WriteAllText(branch,"branch");
        ShellCopyService.CopyAsync(new[]{branch},stackTarget,IntPtr.Zero).GetAwaiter().GetResult();
        if(ShellCopyService.HistoryAction(true, out _)!=null) throw new Exception("New operation must clear redo");
        string branchCopy=Path.Combine(stackTarget,"branch.txt");
        ShellCopyService.MoveAsync(new[]{branchCopy},movedTo,IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if(File.Exists(branchCopy) || !File.Exists(branch)) throw new Exception("Copy/move chain undo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
        if(!File.Exists(Path.Combine(movedTo,"branch.txt")) || File.Exists(branchCopy)) throw new Exception("Copy/move chain redo failed");
        Console.WriteLine("PASS: 20-level cap, LIFO undo/redo, redo branch invalidation, copy/move chain.");
        Console.WriteLine("PASS: copy undo, redo, changed-target refusal, collision-renamed duplicate undo.");

        CheckDirectoryHistory(source);
        string text = NewItemService.CreateAsync(source, "undo-create.txt", false).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if (File.Exists(text)) throw new Exception("Text creation undo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero, true).GetAwaiter().GetResult();
        if (new FileInfo(text).Length != 0) throw new Exception("Text creation redo failed");
        Console.WriteLine("PASS: file creation undo/redo.");
        if (testRecycle) CheckRecycleHistory(source);
    }

    public static void RunNonInteractiveUndo(string root)
    {
        string source = Path.Combine(root, "source");
        string folder = Path.Combine(source, "folder");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(source, "sample.txt");
        File.WriteAllText(file, "test");
        File.WriteAllText(Path.Combine(folder, "child.txt"), "child");
        CheckMoveHistory(file, folder, Path.Combine(root, "moved"));
        CheckDirectoryHistory(source);

        string copyTarget = Path.Combine(root, "copied");
        Directory.CreateDirectory(copyTarget);
        if (!ShellCopyService.CopyAsync(new[] { file }, copyTarget, IntPtr.Zero).GetAwaiter().GetResult() ||
            ShellCopyService.HistoryAction(false, out _) != "コピー")
            throw new Exception("Copy history missing.");
        string copiedFile = Path.Combine(copyTarget, Path.GetFileName(file));
        File.WriteAllText(copiedFile, "copy changed after the operation");
        bool refused = false;
        try { ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult(); }
        catch (IOException) { refused = true; }
        if (!refused || File.ReadAllText(file) != "new occupant" ||
            File.ReadAllText(copiedFile) != "copy changed after the operation" ||
            ShellCopyService.HistoryAction(true, out _) is not null)
            throw new Exception("Undo changed a modified copy or the source, or added redo history.");
        Console.WriteLine("PASS: copy undo refused a modified destination and preserved both files.");
    }

    private static void CheckMoveHistory(string file, string folder, string movedTo)
    {
        Directory.CreateDirectory(movedTo);
        string marker = Path.Combine(movedTo, "destination-marker.txt");
        File.WriteAllText(marker, "unrelated content");
        string movedFile = Path.Combine(movedTo, Path.GetFileName(file));
        string movedFolder = Path.Combine(movedTo, Path.GetFileName(folder));
        byte[] fileBytes = File.ReadAllBytes(file);
        byte[] childBytes = File.ReadAllBytes(Path.Combine(folder, "child.txt"));
        void CheckMoved()
        {
            if (File.Exists(file) || Directory.Exists(folder) ||
                !File.ReadAllBytes(movedFile).SequenceEqual(fileBytes) ||
                !File.ReadAllBytes(Path.Combine(movedFolder, "child.txt")).SequenceEqual(childBytes))
                throw new Exception("Move/redo did not transfer the original file and folder contents.");
        }

        if (!ShellCopyService.MoveAsync(new[] { file, folder }, movedTo, IntPtr.Zero).GetAwaiter().GetResult() ||
            ShellCopyService.HistoryAction(false, out _) != "移動")
            throw new Exception("Move history missing.");
        CheckMoved();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if (File.Exists(movedFile) || Directory.Exists(movedFolder) ||
            !File.ReadAllBytes(file).SequenceEqual(fileBytes) ||
            !File.ReadAllBytes(Path.Combine(folder, "child.txt")).SequenceEqual(childBytes))
            throw new Exception("Move undo did not restore the original file and folder contents.");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero, true).GetAwaiter().GetResult();
        CheckMoved();

        File.WriteAllText(file, "new occupant");
        bool refused = false;
        try { ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult(); }
        catch (IOException) { refused = true; }
        if (!refused || File.ReadAllText(file) != "new occupant" ||
            !File.ReadAllBytes(movedFile).SequenceEqual(fileBytes))
            throw new Exception("Conflicting move undo changed either file.");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if (Directory.Exists(movedFolder) || !File.ReadAllBytes(Path.Combine(folder, "child.txt")).SequenceEqual(childBytes) ||
            File.ReadAllText(marker) != "unrelated content" || ShellCopyService.HistoryAction(false, out _) is not null)
            throw new Exception("Move undo lost the remaining history or changed unrelated content.");
        Console.WriteLine("PASS: move/undo/redo, file contents, occupied-origin protection and remaining history.");
    }

    private static void CheckDirectoryHistory(string source)
    {
        string created = NewItemService.CreateAsync(source, "undo-create", true).GetAwaiter().GetResult();
        string renamed = Path.Combine(source, "undo-rename");
        ShellCopyService.RenameAsync(created, Path.GetFileName(renamed), IntPtr.Zero).GetAwaiter().GetResult();
        if (ShellCopyService.HistoryAction(false, out _) != "名前の変更") throw new Exception("Rename history missing");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if (Directory.Exists(created) || Directory.Exists(renamed)) throw new Exception("Undo rename then create failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero, true).GetAwaiter().GetResult();
        if (!Directory.Exists(created)) throw new Exception("Create redo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero, true).GetAwaiter().GetResult();
        if (!Directory.Exists(renamed)) throw new Exception("Rename redo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if (!Directory.Exists(created) || Directory.Exists(renamed) ||
            ShellCopyService.HistoryAction(false, out _) != "新規作成")
            throw new Exception("Rename undo did not restore the created folder and its history.");
        File.WriteAllText(Path.Combine(created, "keep.txt"), "keep");
        bool refused = false;
        try { ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult(); } catch (IOException) { refused = true; }
        if (!refused || File.ReadAllText(Path.Combine(created, "keep.txt")) != "keep" || Directory.Exists(renamed))
            throw new Exception("Create undo changed a nonempty folder.");
        Console.WriteLine("PASS: directory creation and rename undo/redo; nonempty folder protection.");
    }

    private static void CheckRecycleHistory(string source)
    {
        string deleted = Path.Combine(source, "delete-undo.txt");
        string second = Path.Combine(source, "delete-undo-second.txt");
        File.WriteAllText(deleted, "first");
        File.WriteAllText(second, "second");
        var deletion = ShellCopyService.DeleteAsync(new[]{deleted, second},IntPtr.Zero);
        Guid? approval = null;
        if (!System.Threading.SpinWait.SpinUntil(() => deletion.IsCompleted ||
            (approval = OperationCenter.Snapshot().FirstOrDefault(item =>
                item.Prompt?.Action == "OperationRecycle")?.Id) is not null, 5000))
            throw new Exception("Recycle confirmation did not appear");
        if (approval is { } id) OperationCenter.Decide(id, OperationDecision.Proceed);
        if (!deletion.GetAwaiter().GetResult() ||
            ShellCopyService.HistoryAction(false, out _)!="削除" || File.Exists(deleted) || File.Exists(second))
            throw new Exception("Delete batch not recorded");
        File.WriteAllText(deleted,"new occupant");
        bool refused=false;
        try { ShellCopyService.UndoCopyAsync(IntPtr.Zero, false, Restore).GetAwaiter().GetResult(); }
        catch(IOException) { refused=true; }
        if (!refused || File.ReadAllText(deleted)!="new occupant" || File.Exists(second))
            throw new Exception("Delete undo failed collision preflight");
        File.Move(deleted,deleted+".collision");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero, false, Restore).GetAwaiter().GetResult();
        if (File.ReadAllText(deleted)!="first" || File.ReadAllText(second)!="second" ||
            ShellCopyService.HistoryAction(false, out _)!="新規作成" || ShellCopyService.HistoryAction(true, out _)!="削除")
            throw new Exception("Delete undo did not restore the batch or preserve history order");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero, true).GetAwaiter().GetResult();
        if (File.Exists(deleted) || File.Exists(second)) throw new Exception("Delete redo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero, false, Restore).GetAwaiter().GetResult();
        if (File.ReadAllText(deleted)!="first" || File.ReadAllText(second)!="second")
            throw new Exception("Delete undo after redo did not use the new recycle entries");
        Console.WriteLine("PASS: exact recycle item, delete batch undo, collision protection and history order.");
    }
}
'@
$log = @'
namespace DirTrail.Services {
using System;
using System.IO;
using System.Linq;
public static partial class ShellCopyService {
    internal static string? PermanentFixture;
    static partial void CheckRecyclingDisabled(string path, ref bool disabled) {
        disabled = path == PermanentFixture;
    }
}
internal static class UiText {
    internal static string Get(string key) => key;
    internal static string Format(string key, params object[] values) => key + ": " + string.Join(", ", values);
}
internal static class AppLog {
    public static string DirectoryPath => Path.GetTempPath();
    public static bool DetailedLogging => OnRoboFallback != null;
    public static bool SawTransferProgress;
    public static Action? OnRobocopy;
    public static Action? OnRoboFallback;
    public static int CopyFile2Files;
    public static void Write(string category, string message, Exception? error = null) {
        if (message.StartsWith("kind=Copy engine=RoboSharp phase=start-begin count=", StringComparison.Ordinal))
            OnRobocopy?.Invoke();
        if (message.Contains("engine=RoboSharp fallback=CopyFile2")) OnRoboFallback?.Invoke();
        if (message.Contains("engine=CopyFile2 source=")) CopyFile2Files++;
        if (message.Contains("engine=RoboSharp phase=transferred"))
            SawTransferProgress |= OperationCenter.Snapshot().Any(item => item.Active && item.Percent is > 0 and < 100);
        if (error != null) Console.WriteLine(error);
    }
}
'@
$mode = if ($SharedNormal) { 'shared-normal' }
elseif ($NonInteractiveUndo) { 'noninteractive' }
elseif ($TestNetworkCopy) { 'network' }
elseif ($RobocopyOnly) { 'robocopy' }
elseif ($TestRecycle) { 'recycle' }
else { 'full' }
$runPrefix = "DirTrail-TestRun-CopyUndo-$mode"
$runName = "$runPrefix-" + [guid]::NewGuid().ToString('N')
$testDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ParentDirectory)
$testRoot = Join-Path $testDirectory $runName
# Keep generated C# outside the app project's source glob.
$buildRoot = Join-Path ([IO.Path]::GetTempPath()) $runName
[void][IO.Directory]::CreateDirectory($buildRoot)
$project = Join-Path $buildRoot 'CopyUndoChecks.csproj'
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0-windows</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="RoboSharp" Version="$robosharpVersion" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $project -Encoding utf8
(($sources -join "`n") + "`n" + $log + $checks + '}') |
    Set-Content -LiteralPath (Join-Path $buildRoot 'CopyUndoChecks.cs') -Encoding utf8
if ($SharedNormal) {
    Import-Module (Join-Path $PSScriptRoot 'FileOperationTestSupport.psm1')
    [void][IO.Directory]::CreateDirectory($testDirectory)
    $ws = New-TestWorkspace $testDirectory $runPrefix
    Write-Host "Results: $($ws.Root)"
    [void](New-CopyTestFixture $ws)
    $run = [ordered]@{
        CaseId='PS-007'; Variant='shared-normal'; RunId=$ws.Id; Mode='CUI'
        Requirements=@('FILE-01-01','FILE-01-03','FILE-06-01','FILE-06-02')
        Time=(Get-Date -Format o); OS=[Environment]::OSVersion.VersionString
        PowerShell=$PSVersionTable.PSVersion.ToString(); Evidence=$ws.Evidence
        Architecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
        Operation='NotRun'; Verification='NotRun'; Result='Error'; Cleanup='Retained'; Build=$null
        SourceRevision=(& git -C (Join-Path $PSScriptRoot '..') rev-parse HEAD 2>$null)
    }
    try {
        $probe = Join-Path $PSScriptRoot 'foundation/Confirm-CopyFixture.ps1'
        & dotnet run --project $project -c Release -- $ws.Data $mode $ws.Evidence $probe (Join-Path $PSHOME 'pwsh.exe') 2>&1 |
            Tee-Object -FilePath (Join-Path $ws.Evidence 'console.log') | Out-Host
        if ($LASTEXITCODE -ne 0) {
            $failure = Get-Content -LiteralPath (Join-Path $ws.Evidence 'console.log') -Raw
            if ($failure -match 'Inconclusive:') { $run.Result = 'Inconclusive'; $run.Operation = 'Inconclusive' }
            elseif ($failure -match 'Fail:') { $run.Result = 'Fail' }
            if ($failure -match 'Fail: (copy|\w+ operation status)') { $run.Operation = 'Fail' }
            elseif ($run.Operation -eq 'NotRun' -and $failure -match 'snapshot differs') { $run.Verification = $run.Result }
            throw "Shared copy test failed. See $($ws.Evidence)."
        }
        $run.Operation = $run.Verification = 'Pass'
        $run.Cleanup = 'CleanupFailed'
        $run.Cleanup = Remove-TestWorkspaceData $ws $testDirectory
        $run.Result = 'Pass'
        Write-Output $ws.Root
    } finally {
        $identity = Join-Path $ws.Evidence 'build.json'
        if (Test-Path -LiteralPath $identity) { $run.Build = Get-Content -LiteralPath $identity -Raw | ConvertFrom-Json }
        Write-TestEvidence (Join-Path $ws.Evidence 'run.json') $run
    }
    return
}
Write-Host "Results: $testRoot"
& dotnet run --project $project -c Release -- $testRoot $mode
if ($LASTEXITCODE -ne 0) { throw "Copy tests failed with exit code $LASTEXITCODE. Test build: $buildRoot" }
Write-Output $testRoot
