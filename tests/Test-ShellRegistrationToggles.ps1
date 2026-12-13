param([string]$WorkRoot = (Join-Path $env:USERPROFILE 'Downloads'))
$ErrorActionPreference = 'Stop'
$id = [guid]::NewGuid().ToString('N')
$testKey = 'Software\DirTrail\Tests\' + $id
$testFolder = Join-Path $WorkRoot ('DirTrail-RegistrationTest-' + $id)
$source = Get-Content "$PSScriptRoot/../Services/ShellRegistration.cs" -Raw
$start = $source.IndexOf('    internal static bool SupportsMenu')
$end = $source.IndexOf('    internal sealed record RegistrationStatus', $start)
$source = $source.Substring(0,$start) + '    internal static bool SupportsMenu { get; set; } private static string MenuDisabledFlag => System.IO.Path.Combine(AppLog.DirectoryPath, "..", "shell-menu.disabled"); private static string Executable() => @"C:\DirTrail-Test\DirTrail.exe";' + "`n" + $source.Substring($end)
$source = $source.Replace('Registry.ClassesRoot.OpenSubKey(@"Directory\shell")','Registry.CurrentUser.OpenSubKey(ShellKey)')
$source = $source.Replace('[DllImport("shell32.dll")] private static extern void SHChangeNotify(uint id, uint flags, IntPtr item1, IntPtr item2);','private static void SHChangeNotify(uint id, uint flags, IntPtr item1, IntPtr item2) {}')
$open = Get-Content "$PSScriptRoot/../Services/ShellRegistration.Open.cs" -Raw
$launcher = Get-Content "$PSScriptRoot/../Services/ShellRegistration.Launcher.cs" -Raw
$launcher = $launcher.Replace('Path.Combine(Path.GetDirectoryName(SearchTools.UserToolsDirectory)!, "ShellIntegration")', 'Path.GetFullPath(Path.Combine(AppLog.DirectoryPath, "..", "ShellIntegration"))')
$start = $launcher.IndexOf('    private static string PrepareLauncher()')
$end = $launcher.IndexOf('    private static void WriteRecoveryState', $start)
$launcher = $launcher.Substring(0,$start) + '    private static string PrepareLauncher() => @"C:\DirTrail-Test\DirTrail.FolderLauncher.exe";' + "`n" + $launcher.Substring($end)
$registry = Get-Content "$PSScriptRoot/../Services/ShellRegistration.Registry.cs" -Raw
$source = $source.Replace('ApplyRegistryChanges(changes, installLauncher: true)', 'ApplyRegistryChanges(changes)')
$source = $source.Replace('RemoveExternalLauncherFiles();', '')
$start = $registry.IndexOf('    private static void RunRegistryImport')
$end = $registry.IndexOf('    private static readonly string[] LauncherFiles', $start)
$registry = $registry.Substring(0,$start) + @"
    private static void RunRegistryImport(string path)
    {
        using var process = System.Diagnostics.Process.Start("reg.exe", "import \"" + path + "\"");
        process!.WaitForExit();
        if (process.ExitCode != 0) throw new System.InvalidOperationException("Test registry import failed.");
    }
"@ + "`n" + $registry.Substring($end)
$parts = @($source,$open,$launcher,$registry) | ForEach-Object { 'namespace DirTrail.Services {' + $_.Replace('Software\Classes\Directory',"$testKey\Directory").Replace('namespace DirTrail.Services;','') + '}' }
$checks = @'
namespace Windows.ApplicationModel { public class Package { public static Package Current => new(); public Package Id => this; public string FamilyName => "DirTrail_TestFamily"; } }
namespace DirTrail.Services {
internal static class AppLog { public static string DirectoryPath=""; public static void Write(string c,string m,System.Exception? ex=null) {} }
public static class RegistrationChecks {
 static void Check(bool yes,string message) { if(!yes) throw new System.Exception(message); }
 public static void Run(string testKey,string folder) {
  AppLog.DirectoryPath=System.IO.Path.Combine(folder,"Logs");
  using var root=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(testKey+@"\Directory\shell");
  root.SetValue("","previous");
  using(var open=root.CreateSubKey(@"open\command")) open.SetValue("","prior-open");
  Check(ShellRegistration.ReadStatus().Menu=="インストール版で利用できます","Unpackaged availability");
  foreach(bool enabled in new[]{true,false}) {
   bool rejected=false;
   try { ShellRegistration.SetMenuEnabled(enabled); } catch(System.InvalidOperationException) { rejected=true; }
   Check(rejected,"Unpackaged registration accepted");
  }
  Check(root.OpenSubKey("OpenInDirTrail")==null,"Unpackaged menu wrote registry");
  Check(!System.IO.File.Exists(System.IO.Path.Combine(folder,"shell-menu.disabled")),"Unpackaged menu wrote flag");
  ShellRegistration.SetDefaultEnabled(true);
  Check(ShellRegistration.ReadStatus().Default=="DirTrail","Default setting regression");
  using(var reader = new System.IO.BinaryReader(System.IO.File.OpenRead(System.IO.Path.Combine(folder,"ShellIntegration","recovery.bin")),System.Text.Encoding.Unicode)) {
   string Text() => System.Text.Encoding.Unicode.GetString(reader.ReadBytes(checked((int)reader.ReadUInt32()*2)));
   Check(reader.ReadUInt32()==0x31525444u,"Recovery format");
   Check(Text()=="DirTrail_TestFamily" && Text()=="DirTrail_TestFamily!App","Recovery identity");
   Check(Text().Contains("DirTrail.FolderLauncher.exe"),"Recovery command");
   Check(reader.ReadUInt32()==1 && Text()=="previous","Recovery original default");
   Check(reader.ReadUInt32()==1 && reader.ReadUInt32()==1 && Text()=="prior-open","Recovery original command");
  }
  ShellRegistration.SetDefaultEnabled(false);
  Check((string?)root.GetValue("")=="previous","Original default lost");
  using(var open=root.OpenSubKey(@"open\command")) Check((string?)open!.GetValue("")=="prior-open","Original command lost");
  ShellRegistration.SupportsMenu=true;
  Check(ShellRegistration.ReadStatus().Menu=="登録済み","Packaged initial visibility");
  using(var verb=root.CreateSubKey("OpenInDirTrail")) verb.SetValue("","manual");
  ShellRegistration.SetDefaultEnabled(true);
  ShellRegistration.SetMenuEnabled(false);
  Check(ShellRegistration.ReadStatus().Menu=="未登録" && ShellRegistration.ReadStatus().Default=="DirTrail","Menu off changed default");
  ShellRegistration.SetMenuEnabled(true);
  ShellRegistration.SetDefaultEnabled(false);
  Check(ShellRegistration.ReadStatus().Menu=="登録済み" && (string?)root.GetValue("")=="previous","Default off changed menu");
  using(var verb=root.OpenSubKey("OpenInDirTrail")) Check((string?)verb!.GetValue("")=="manual","Packaged menu changed registry");
  ShellRegistration.SetDefaultEnabled(true); root.SetValue("","other");
  using(var open=root.CreateSubKey(@"open\command")) open.SetValue("","another-app");
  ShellRegistration.SetDefaultEnabled(false);
  Check((string?)root.GetValue("")=="other","External default overwritten");
  using(var open=root.OpenSubKey(@"open\command")) Check((string?)open!.GetValue("")=="another-app","External command overwritten");
  System.Console.WriteLine("PASS: MSIX-only menu; unpackaged rejected without writes; independent default and visibility; foreign registration preserved.");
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
