$ErrorActionPreference = 'Stop'
$files = @('OleStaWork.cs', 'ShellWorkLimits.cs', 'LegacyContextMenu.cs', 'LegacyContextMenu.Session.cs', 'LegacyContextMenu.RestoreDialog.cs')
$usings = [Collections.Generic.HashSet[string]]::new()
$parts = foreach ($file in $files) {
    $text = Get-Content (Join-Path $PSScriptRoot "../Services/$file") -Raw
    foreach ($m in [regex]::Matches($text, '(?m)^using [^\r\n]+;')) { [void]$usings.Add($m.Value) }
    $text = [regex]::Replace($text, '(?m)^using [^\r\n]+;', '')
    $text.Replace('namespace DirTrail.Services;', 'namespace DirTrail.Services {') + "`n}"
}
$checks = @"
namespace DirTrail.Services {
// Native property windows are outside this worker-limit test.
internal static class ShellProperties {
 internal static Task ShowAsync(string[] paths, IntPtr owner) => throw new InvalidOperationException("Unexpected property window");
}
internal static class AppLog {
 internal static bool DetailedLogging => false;
 internal static void Write(string category, string message, Exception? error = null) {}
}
internal static class UiText { internal static string Get(string key) => key; }
internal sealed record MenuCandidate(string Id, string Title);
internal static class MenuDiscoveryStore {
 internal static Task RememberAsync(bool modern, System.Collections.Generic.IEnumerable<MenuCandidate> items) => Task.CompletedTask;
}
public static class LimitChecks {
 public static void Run() {
  var canonical = new LegacyContextMenu.Entry("opencontaining", "Location", true);
  var exact = new LegacyContextMenu.Entry("OpenFileLocation", "Registered", false);
  var entries = new[] { canonical };
  if (LegacyContextMenu.FindPinnedEntry(entries, "OpenFileLocation", new[] { "C:\\test.LNK" }) != canonical)
   throw new Exception("Shortcut alias not resolved");
  if (LegacyContextMenu.FindPinnedEntry(new[] { canonical, exact }, "OpenFileLocation", new[] { "C:\\test.lnk" }) != exact)
   throw new Exception("Exact verb must take precedence");
  foreach (var paths in new[] { Array.Empty<string>(), new[] { "C:\\test.pdf" }, new[] { "C:\\test.lnk", "C:\\test.txt" } })
   if (LegacyContextMenu.FindPinnedEntry(entries, "OpenFileLocation", paths) != null)
    throw new Exception("Alias escaped shortcut scope");
  if (LegacyContextMenu.FindPinnedEntry(Array.Empty<LegacyContextMenu.Entry>(), "OpenFileLocation", new[] { "C:\\test.lnk" }) != null)
   throw new Exception("Must not fabricate a missing command");
  Console.WriteLine("PASS: shortcut alias, exact precedence, non-shortcut/mixed/empty selection, missing command.");
  if (ShellWorkLimits.SubmenuQueryAsync(() => { Thread.Sleep(1400); return 7; }).GetAwaiter().GetResult() != 7)
   throw new Exception("Submenu result lost after old deadline");
  Console.WriteLine("PASS: submenu result survives the former 1200ms deadline.");
  using var release = new ManualResetEventSlim();
  using var entered = new CountdownEvent(2);
  Func<int> held = () => { entered.Signal(); release.Wait(TimeSpan.FromSeconds(8)); return 42; };
  var a = ShellWorkLimits.QueryAsync(held);
  var b = ShellWorkLimits.QueryAsync(held);
  try {
   if (!entered.Wait(TimeSpan.FromSeconds(5))) throw new Exception("Workers not entered");
   foreach (var task in new[] { a, b }) {
    try { task.GetAwaiter().GetResult(); throw new Exception("No timeout"); }
    catch (TimeoutException) { }
   }
   try { ShellWorkLimits.QueryAsync(() => 1).GetAwaiter().GetResult(); throw new Exception("Leaked slot after timeout"); }
   catch (InvalidOperationException) { }
  } finally { release.Set(); }
  bool recovered = false;
  for (int i = 0; i < 100 && !recovered; i++) {
   try { recovered = ShellWorkLimits.QueryAsync(() => 9).GetAwaiter().GetResult() == 9; }
   catch (InvalidOperationException) { Thread.Sleep(10); }
  }
  if (!recovered) throw new Exception("Slot not returned");
  Console.WriteLine("PASS: native menu source compiles; queries time out; occupied slots retained; slots recover after native completion.");
 }
}
}
"@
Add-Type -TypeDefinition ("#nullable enable`n" + ($usings -join "`n") + "`n" + ($parts -join "`n") + "`n" + $checks)
[DirTrail.Services.LimitChecks]::Run()
