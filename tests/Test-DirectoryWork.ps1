$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/DirectoryWork.cs') -Raw
$checks = @"
public static class DirectoryWorkChecks {
 public static async Task Run() {
  using var entered = new CountdownEvent(4);
  using var release = new ManualResetEventSlim();
  using var cancel = new CancellationTokenSource();
  var work = new Task<int>[4];
  for(int i=0;i<4;i++)
   work[i]=DirectoryWork.RunAsync(() => { entered.Signal(); release.Wait(); return 1; }, cancel.Token, network: true);
  try {
   if(!entered.Wait(TimeSpan.FromSeconds(5))) throw new Exception("Workers did not start");
   if(await DirectoryWork.RunAsync(() => 7).WaitAsync(TimeSpan.FromSeconds(2))!=7)
    throw new Exception("Network workers blocked local reads");
   cancel.Cancel();
   foreach(var task in work) {
    try { await task.WaitAsync(TimeSpan.FromSeconds(2)); throw new Exception("Cancellation ignored"); }
    catch(OperationCanceledException) {}
   }
   using var queuedCancel = new CancellationTokenSource();
   bool ran = false;
   var queued = DirectoryWork.RunAsync(() => { ran=true; return 2; }, queuedCancel.Token, network: true);
   await Task.Delay(100);
   if(queued.IsCompleted || ran) throw new Exception("Occupied slots released before native work ended");
   queuedCancel.Cancel();
   try { await queued; throw new Exception("Queued cancellation ignored"); }
   catch(OperationCanceledException) {}
  } finally { release.Set(); }
  if(await DirectoryWork.RunAsync(() => 9, network: true).WaitAsync(TimeSpan.FromSeconds(5))!=9)
   throw new Exception("Slots did not recover");
  Console.WriteLine("PASS: network workers do not block local reads; canceled callers return, occupied workers remain bounded, queued cancellation, recovery. No network access.");
 }
}
"@
Add-Type -TypeDefinition ($source + $checks)
[DirTrail.Services.DirectoryWorkChecks]::Run().GetAwaiter().GetResult()
