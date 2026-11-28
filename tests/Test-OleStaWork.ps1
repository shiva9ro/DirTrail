$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/OleStaWork.cs') -Raw
$source = $source.Replace('namespace DirTrail.Services;', 'namespace DirTrail.Services {')
$checks = @"
public static class StaChecks {
 public static void Run() {
  int caller = Environment.CurrentManagedThreadId;
  using var entered = new ManualResetEventSlim();
  using var release = new ManualResetEventSlim();
  var task = OleStaWork.RunAsync(() => {
   if (Environment.CurrentManagedThreadId == caller || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
    throw new Exception("Not isolated on STA");
   entered.Set();
   if (!release.Wait(TimeSpan.FromSeconds(5))) throw new Exception("Test release timeout");
   return 42;
  });
  try {
   if (!entered.Wait(TimeSpan.FromSeconds(5)) || task.IsCompleted)
    throw new Exception("Worker did not wait independently");
  } finally { release.Set(); }
  if (task.GetAwaiter().GetResult() != 42) throw new Exception("Result lost");
  var failed = OleStaWork.RunAsync<int>(() => throw new InvalidOperationException("expected"));
  try { failed.GetAwaiter().GetResult(); throw new Exception("Failure lost"); }
  catch (InvalidOperationException ex) when (ex.Message == "expected") {}
  Console.WriteLine("PASS: separate STA; caller remains free while work waits; result and exception propagation.");
 }
}
}
"@
Add-Type -TypeDefinition ($source + $checks)
[DirTrail.Services.StaChecks]::Run()