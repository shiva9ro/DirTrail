$ErrorActionPreference = 'Stop'
$id = [guid]::NewGuid().ToString('N')
$testKey = 'Software\DirTrail\Tests\' + $id
$testFolder = Join-Path $env:USERPROFILE ('Downloads/DirTrail-RegistrationTest-' + $id)
$source = Get-Content "$PSScriptRoot/../Services/ShellRegistration.cs" -Raw
$start = $source.IndexOf('    private static string Executable()')
$end = $source.IndexOf('    internal sealed record RegistrationStatus', $start)
$source = $source.Substring(0,$start) + '    private static string Executable() => @"C:\DirTrail-Test\DirTrail.exe";' + "`n" + $source.Substring($end)
$source = $source.Replace('Registry.ClassesRoot.OpenSubKey(@"Directory\shell")','Registry.CurrentUser.OpenSubKey(ShellKey)')
$source = $source.Replace('[DllImport("shell32.dll")] private static extern void SHChangeNotify(uint id, uint flags, IntPtr item1, IntPtr item2);','private static void SHChangeNotify(uint id, uint flags, IntPtr item1, IntPtr item2) {}')
$open = Get-Content "$PSScriptRoot/../Services/ShellRegistration.Open.cs" -Raw
$parts = @($source,$open) | ForEach-Object { 'namespace DirTrail.Services {' + $_.Replace('Software\Classes\Directory',"$testKey\Directory").Replace('namespace DirTrail.Services;','') + '}' }
$checks = @'
namespace DirTrail.Services {
internal static class AppLog { public static string DirectoryPath=""; public static void Write(string c,string m) {} }
public static class RegistrationChecks {
 static void Check(bool yes,string message) { if(!yes) throw new System.Exception(message); }
 public static void Run(string testKey,string folder) {
  AppLog.DirectoryPath=System.IO.Path.Combine(folder,"Logs");
  using var root=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(testKey+@"\Directory\shell");
  root.SetValue("","previous");
  using(var open=root.CreateSubKey(@"open\command")) open.SetValue("","prior-open");
  ShellRegistration.SetDefaultEnabled(true);
  Check(ShellRegistration.ReadStatus().Menu=="未登録" && ShellRegistration.ReadStatus().Default=="DirTrail","Default enabled menu");
  ShellRegistration.SetMenuEnabled(true);
  ShellRegistration.SetDefaultEnabled(false);
  Check(ShellRegistration.ReadStatus().Menu=="登録済み" && (string?)root.GetValue("")=="previous","Default off lost menu or original default");
  using(var open=root.OpenSubKey(@"open\command")) Check((string?)open!.GetValue("")=="prior-open","Original command lost");
  ShellRegistration.SetDefaultEnabled(true);
  ShellRegistration.SetMenuEnabled(false);
  Check(ShellRegistration.ReadStatus().Menu=="未登録" && ShellRegistration.ReadStatus().Default=="DirTrail","Menu off lost default");
  ShellRegistration.SetDefaultEnabled(false);
  ShellRegistration.Register(true); root.SetValue("","OpenInDirTrail");
  ShellRegistration.SetMenuEnabled(false);
  Check(ShellRegistration.ReadStatus().Default=="DirTrail","Legacy menu off lost default");
  ShellRegistration.SetDefaultEnabled(false);
  Check((string?)root.GetValue("")=="previous","Legacy original default lost");
  ShellRegistration.SetDefaultEnabled(true); root.SetValue("","other");
  using(var open=root.CreateSubKey(@"open\command")) open.SetValue("","another-app");
  ShellRegistration.SetDefaultEnabled(false);
  Check((string?)root.GetValue("")=="other","External default overwritten");
  using(var open=root.OpenSubKey(@"open\command")) Check((string?)open!.GetValue("")=="another-app","External command overwritten");
  using(var verb=root.CreateSubKey("OpenInDirTrail")) verb.SetValue("","manual");
  bool rejected=false; try { ShellRegistration.SetMenuEnabled(false); } catch(System.InvalidOperationException) { rejected=true; }
  Check(rejected,"Manual entry removed");
  System.Console.WriteLine("PASS: independent toggles, legacy migration, restore and foreign/manual preservation.");
 }
}
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + ($parts -join "`n") + $checks)
try { [DirTrail.Services.RegistrationChecks]::Run($testKey,$testFolder) }
finally {
 if ($testKey -notmatch '^Software\\DirTrail\\Tests\\[a-f0-9]{32}$') { throw 'Unexpected test key' }
 [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($testKey,$false)
}
"Test backups: $testFolder"
