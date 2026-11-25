param([string]$ParentDirectory = (Join-Path $env:USERPROFILE 'Downloads'), [switch]$TestRecycle, [switch]$RobocopyOnly)

$ErrorActionPreference = 'Stop'
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget/packages' }
$framework = if ([Environment]::Version.Major -ge 10) { 'net10.0' } else { 'net8.0' }
$robosharp = Join-Path $packages "robosharp/1.6.3/lib/$framework/RoboSharp.dll"
if (-not (Test-Path -LiteralPath $robosharp)) { throw 'Run dotnet restore DirTrail.csproj before this test.' }
[void][Reflection.Assembly]::LoadFrom($robosharp)
$references = @(Get-ChildItem (Join-Path $PSHOME 'ref') -Filter '*.dll' | Select-Object -ExpandProperty FullName) + $robosharp
$sources = @('ShellCopyService.cs','ShellCopyService.History.cs','ShellCopyService.RoboSharp.cs','NewItemService.cs','BlankOfficeDocument.cs','OperationCenter.cs') | ForEach-Object {
    $text = Get-Content (Join-Path $PSScriptRoot "../Services/$_") -Raw
    "namespace DirTrail.Services {`n" + $text.Replace('namespace DirTrail.Services;','') + "`n}"
}
$checks = @'
public static class UndoChecks {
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
        if (!ShellCopyService.CopyAsync(inputs, target, IntPtr.Zero).GetAwaiter().GetResult() ||
            !AppLog.SawTransferProgress || File.ReadAllText(outputs[0]) != "first" || File.ReadAllText(outputs[1]) != "second" ||
            Directory.GetFileSystemEntries(target).Length != 2)
            throw new Exception("Robocopy copy or staging cleanup failed");
        if (ShellCopyService.HistoryAction(false, out _) != "コピー")
            throw new Exception("Robocopy batch was not recorded");

        string cancelledTarget = Path.Combine(root, "fast-cancel");
        Directory.CreateDirectory(cancelledTarget);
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
        };
        try {
            if (ShellCopyService.CopyAsync(inputs, cancelledTarget, IntPtr.Zero).GetAwaiter().GetResult() ||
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
        var mixed = ShellCopyService.CopyAsync(new[] { nested, inputs[0] }, folderTarget, IntPtr.Zero);
        if (!System.Threading.SpinWait.SpinUntil(() => mixed.IsCompleted ||
            OperationCenter.Snapshot().Any(item => item.Prompt is not null), 10000) ||
            !mixed.IsCompleted || !mixed.GetAwaiter().GetResult() ||
            File.ReadAllText(Path.Combine(folderTarget, "folder", "nested.txt")) != "preserve destination" ||
            File.ReadAllText(Path.Combine(folderTarget, "日本語.txt")) != "first" ||
            !OperationCenter.Snapshot().Any(item => item.Issues?.Any(issue => issue.Kind == OperationIssueKind.Unsupported &&
                issue.Message.Contains("CopyUnsupportedConflict")) == true))
            throw new Exception("Folder conflict should be skipped while the unrelated file is copied");
        Console.WriteLine("PASS: RoboSharp and CopyFile2 copy, progress, cleanup, and batch conflict decisions.");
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
        string movedTo = Path.Combine(root,"moved"); Directory.CreateDirectory(movedTo);
        ShellCopyService.MoveAsync(new[]{file,folder},movedTo,IntPtr.Zero).GetAwaiter().GetResult();
        if(ShellCopyService.HistoryAction(false, out _)!="移動") throw new Exception("Move history missing");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if(!File.Exists(file) || !Directory.Exists(folder) || File.Exists(Path.Combine(movedTo,"sample.txt"))) throw new Exception("Move undo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
        if(File.Exists(file) || !File.Exists(Path.Combine(movedTo,"sample.txt"))) throw new Exception("Move redo failed");
        File.WriteAllText(file,"new occupant");
        refused=false;
        try { ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult(); } catch(IOException) { refused=true; }
        if(!refused || File.ReadAllText(file)!="new occupant") throw new Exception("Move undo overwrote new file");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if(!Directory.Exists(folder)) throw new Exception("Remaining move history was lost");
        if(ShellCopyService.HistoryAction(false, out _)!=null) throw new Exception("Unavailable history must not prompt");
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
        Console.WriteLine("PASS: file/folder move undo/redo, occupied-origin protection, history availability.");
        Console.WriteLine("PASS: copy undo, redo, changed-target refusal, collision-renamed duplicate undo.");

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
        File.WriteAllText(Path.Combine(created, "keep.txt"), "keep");
        refused = false;
        try { ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult(); } catch (IOException) { refused = true; }
        if (!refused || !File.Exists(Path.Combine(created, "keep.txt"))) throw new Exception("Create undo removed user data");
        string text = NewItemService.CreateAsync(source, "undo-create.txt", false).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if (File.Exists(text)) throw new Exception("Text creation undo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero, true).GetAwaiter().GetResult();
        if (new FileInfo(text).Length != 0) throw new Exception("Text creation redo failed");
        Console.WriteLine("PASS: creation undo/redo, rename undo and nonempty folder protection.");
        if (!testRecycle) return;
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
        refused=false;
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
internal static class UiText {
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
        if (message.Contains("engine=RoboSharp count=")) OnRobocopy?.Invoke();
        if (message.Contains("engine=RoboSharp fallback=CopyFile2")) OnRoboFallback?.Invoke();
        if (message.Contains("engine=CopyFile2 source=")) CopyFile2Files++;
        if (message.Contains("engine=RoboSharp phase=transferred"))
            SawTransferProgress |= OperationCenter.Snapshot().Any(item => item.Active && item.Percent is > 0 and < 100);
        if (error != null) Console.WriteLine(error);
    }
}
'@
Add-Type -ReferencedAssemblies $references -TypeDefinition ("#pragma warning disable CS1701`n#nullable enable`n" + ($sources -join "`n") + $log + $checks + '}')
$testRoot = Join-Path $ParentDirectory ('DirTrail-UndoTest-' + [guid]::NewGuid().ToString('N'))
if (-not $RobocopyOnly) { [DirTrail.Services.UndoChecks]::Run($testRoot, [bool]$TestRecycle) }
[DirTrail.Services.UndoChecks]::RunRobocopy($testRoot, -not $RobocopyOnly)
Write-Output $testRoot
