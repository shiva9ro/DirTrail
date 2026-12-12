$ErrorActionPreference='Stop'
$source=(@('OperationCenter.cs','ShellCopyService.cs','ShellCopyService.History.cs', 'NewItemService.cs','BlankOfficeDocument.cs') | ForEach-Object {
'namespace DirTrail.Services {'+(Get-Content (Join-Path $PSScriptRoot "../Services/$_") -Raw).Replace('namespace DirTrail.Services;','')+'}'
}) -join "`n"
$copyEngine = Get-Content -LiteralPath "$PSScriptRoot/../Services/ShellCopyService.RoboSharp.cs" -Raw
$stagingPath = [regex]::Match($copyEngine, 'private static string CopyStagingPath\([^\r\n]+\)\s*=>[^;]+;')
if (!$stagingPath.Success) { throw 'Could not locate the copy staging path helper.' }
$source += "`nnamespace DirTrail.Services { using System; using System.IO; public static partial class ShellCopyService { $($stagingPath.Value) } }"
$checks=@'
namespace DirTrail.Services {
using System;
using System.Collections.Generic;
using System.Linq;
internal static class AppLog { public static string DirectoryPath => System.IO.Path.GetTempPath(); public static bool DetailedLogging => false; public static void Write(string category,string message,Exception? error=null) {} }
internal static class UiText { internal static string Get(string key) => key; }
public static class StatusChecks {
public static void Run() {
if (ShellCopyService.DeleteOperationFlags != 0x00084004u)
    throw new Exception("Deletion must request recycling, suppress progress, and allow Shell confirmation");
OperationCenter.ClearCompleted();
var reviewed = OperationCenter.Begin("delete", Array.Empty<string>(), null);
OperationCenter.Issue(reviewed, "already shown", reviewed: true);
OperationCenter.Issue(reviewed, "not shown");
OperationCenter.Complete(reviewed, false);
if (!OperationCenter.Snapshot().Single().HasUnreviewedProblems)
    throw new Exception("A separately unreviewed failure was hidden");
OperationCenter.Review(reviewed);
var reviewedResult = OperationCenter.Snapshot().Single();
if (reviewedResult.HasUnreviewedProblems || !reviewedResult.HasProblems || reviewedResult.Issues?.Length != 2)
    throw new Exception("Review must clear the warning and retain failure details");
OperationCenter.ClearCompleted();
var id=OperationCenter.Begin("コピー",new[]{@"\\offline\share\a.txt"},@"C:\target");
if(OperationCenter.Snapshot().Single().State!="待機中") throw new Exception("Queue");
OperationCenter.Dismiss(id);
if(OperationCenter.Snapshot().Length!=1) throw new Exception("Dismiss removed active work");
OperationCenter.Start(id);
var sink=new ShellCopyService.CopySink(Array.Empty<string>(),null,id);
sink.UpdateProgress(100,25);
if(OperationCenter.Snapshot().Single().Percent!=25) throw new Exception("Progress callback");
sink.UpdateProgress(0,0);
if(OperationCenter.Snapshot().Single().Percent!=null) throw new Exception("Unknown progress");
OperationCenter.Issue(id,"test error");
OperationCenter.Complete(id,true);
if(OperationCenter.Snapshot().Single().State!="一部失敗") throw new Exception("Partial failure");
sink.UpdateProgress(100,50);
if(OperationCenter.Snapshot().Single().Active) throw new Exception("Late callback reactivated task");
var running=OperationCenter.Begin("移動",Array.Empty<string>(),null);
for(int i=0;i<30;i++) {
var done=OperationCenter.Begin("コピー",Array.Empty<string>(),null);
OperationCenter.Complete(done,true);
}
if(OperationCenter.Snapshot().Count(x=>!x.Active)!=20) throw new Exception("Retention");
OperationCenter.ClearCompleted();
if(OperationCenter.Snapshot().Length!=1 || OperationCenter.Snapshot()[0].Id!=running) throw new Exception("Active operation cleared");
OperationCenter.Complete(running,false);
if(OperationCenter.Snapshot().Single().State!="中断") throw new Exception("Cancellation");
OperationCenter.Dismiss(running);
if(OperationCenter.Snapshot().Length!=0) throw new Exception("Dismiss failed");
OperationCenter.ClearCompleted();
var fast=OperationCenter.Begin("fast",Array.Empty<string>(),null);
OperationCenter.Complete(fast,true);
if(OperationCenter.Snapshot().Single().Id!=fast) throw new Exception("Fast completion was not retained");
var next=OperationCenter.Begin("next",Array.Empty<string>(),null);
OperationCenter.Issue(next,"first");
OperationCenter.Issue(next,"second");
OperationCenter.ItemCompleted(next);
OperationCenter.Complete(next,false,"failure");
OperationCenter.DismissDisplayed(new HashSet<Guid>{fast});
var remaining=OperationCenter.Snapshot().Single();
if(remaining.Id!=next || remaining.State!="一部失敗" ||
    remaining.Issues is null || !remaining.Issues.Select(issue=>issue.Message).SequenceEqual(new[]{"first","second","failure"}))
    throw new Exception("Unseen result or one of its issues was removed");
OperationCenter.ClearCompleted();
var cancelable=OperationCenter.Begin("copy",Array.Empty<string>(),null,canCancel:true);
OperationCenter.Start(cancelable);
var cancelSink=new ShellCopyService.CopySink(Array.Empty<string>(),null,cancelable);
ShellCopyService.Cancel(cancelable);
if(!OperationCenter.Snapshot().Single().CancellationRequested ||
   !OperationCenter.Snapshot().Single().Active ||
   cancelSink.UpdateProgress(100,25)>=0 ||
   cancelSink.PreCopyItem(0,IntPtr.Zero,IntPtr.Zero,"")>=0)
    throw new Exception("Running cancellation did not reach the Shell callbacks");
OperationCenter.Complete(cancelable,false);
OperationCenter.ClearCompleted();
var undoRunning=typeof(ShellCopyService).GetField("_undoRunning",
    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
undoRunning.SetValue(null,true);
try {
    var queued=ShellCopyService.CopyAsync(new[]{@"C:\queued-test-source"},@"C:\queued-test-target",IntPtr.Zero);
    var pending=OperationCenter.Snapshot().Single();
    if(pending.State!="待機中" || queued.IsCompleted) throw new Exception("Copy should be queued");
    ShellCopyService.Cancel(pending.Id);
    if(!queued.IsCompletedSuccessfully || queued.Result ||
       OperationCenter.Snapshot().Single().State!="中断")
        throw new Exception("Queued cancellation did not complete the pending copy");
} finally {
    undoRunning.SetValue(null,false);
}
OperationCenter.ClearCompleted();
var confirmId = OperationCenter.Begin("copy", Array.Empty<string>(), null, canCancel: true);
OperationCenter.Start(confirmId);
var prompt = new OperationPrompt("CopyConflictPrompt", "OperationReplace", new[] { "a", "b" }, CanSkip: true);
var confirm = System.Threading.Tasks.Task.Run(() => OperationCenter.Confirm(confirmId, prompt));
if (!System.Threading.SpinWait.SpinUntil(() => OperationCenter.Snapshot().Single().Prompt is not null, 5000))
    throw new Exception("Confirmation did not become visible");
OperationCenter.Decide(confirmId, OperationDecision.Proceed, prompt with { });
if (!ReferenceEquals(OperationCenter.Snapshot().Single().Prompt, prompt))
    throw new Exception("A stale confirmation dialog must not answer the current prompt");
OperationCenter.Decide(confirmId, OperationDecision.Skip, prompt);
if (!confirm.Wait(5000) || confirm.Result != OperationDecision.Skip || OperationCenter.Snapshot().Single().Prompt is not null)
    throw new Exception("Confirmation decision did not resume the operation");
OperationCenter.Complete(confirmId, true);
var skipped = OperationCenter.Snapshot().Single();
if (skipped.HasProblems || skipped.Issues is null || skipped.Issues.Length != 2 ||
    skipped.Issues.Any(issue => issue.Kind != OperationIssueKind.UserSkipped))
    throw new Exception("User skips must remain separate from failures");
OperationCenter.ClearCompleted();
Console.WriteLine("PASS: queue, real Shell sink progress callback, unknown progress, partial failure, late callback, retention, clear, interruption");
}
}
}
'@
Add-Type -TypeDefinition ("#nullable enable`n"+$source+$checks)
[DirTrail.Services.StatusChecks]::Run()
