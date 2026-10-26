$ErrorActionPreference='Stop'
$source=(@('OperationCenter.cs','ShellCopyService.cs','ShellCopyService.History.cs') | ForEach-Object {
'namespace DirTrail.Services {'+(Get-Content (Join-Path $PSScriptRoot "../Services/$_") -Raw).Replace('namespace DirTrail.Services;','')+'}'
}) -join "`n"
$checks=@'
namespace DirTrail.Services {
using System;
using System.Linq;
internal static class AppLog { public static void Write(string category,string message,Exception? error=null) {} }
public static class StatusChecks {
public static void Run() {
uint deleteFlags = ShellCopyService.DeleteOperationFlags;
if ((deleteFlags & 0x00080000u)==0 || (deleteFlags & 0x0010u)==0 || (deleteFlags & 0x4000u)==0)
    throw new Exception("Recycle or irreversible-deletion warning disabled");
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
if(OperationCenter.Snapshot().Single().Acknowledged) throw new Exception("Fast completion was not retained");
OperationCenter.AcknowledgeCompleted();
if(!OperationCenter.Snapshot().Single().Acknowledged) throw new Exception("Result not acknowledged");
var next=OperationCenter.Begin("next",Array.Empty<string>(),null);
OperationCenter.AcknowledgeCompleted();
OperationCenter.Complete(next,false,"failure");
if(OperationCenter.Snapshot().First(x=>x.Id==next).Acknowledged) throw new Exception("Active operation acknowledged before completion");
OperationCenter.ClearCompleted();
Console.WriteLine("PASS: queue, real Shell sink progress callback, unknown progress, partial failure, late callback, retention, clear, interruption");
}
}
}
'@
Add-Type -TypeDefinition ("#nullable enable`n"+$source+$checks)
[DirTrail.Services.StatusChecks]::Run()
