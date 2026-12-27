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
$open = $open.Replace('Registry.ClassesRoot.OpenSubKey(path.Substring(@"Software\Classes\".Length))', 'Registry.CurrentUser.OpenSubKey(path)')
$launcher = Get-Content "$PSScriptRoot/../Services/ShellRegistration.Launcher.cs" -Raw
$launcher = $launcher.Replace('Path.Combine(Path.GetDirectoryName(SearchTools.UserToolsDirectory)!, "ShellIntegration")', 'Path.GetFullPath(Path.Combine(AppLog.DirectoryPath, "..", "ShellIntegration"))')
$start = $launcher.IndexOf('    private static string PrepareLauncher()')
$end = $launcher.IndexOf('    private static void WriteRecoveryState', $start)
$launcher = $launcher.Substring(0,$start) + '    private static string PrepareLauncher() { Directory.CreateDirectory(IntegrationDirectory); return @"C:\DirTrail-Test\DirTrail.FolderLauncher.exe"; }' + "`n" + $launcher.Substring($end)
$registry = Get-Content "$PSScriptRoot/../Services/ShellRegistration.Registry.cs" -Raw
$source = $source.Replace('ApplyRegistryChanges(changes, installLauncher: true)', 'ApplyRegistryChanges(changes)')
$source = $source.Replace('RemoveExternalLauncherFiles();', '').Replace('ApplyRegistryChanges([], installLauncher: true);', '')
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
$parts = @($source,$open,$launcher,$registry) | ForEach-Object { 'namespace DirTrail.Services {' + $_.Replace('Software\Classes\',"$testKey\").Replace('namespace DirTrail.Services;','') + '}' }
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
  // A legacy empty verb is just as disruptive as a newly created empty verb.
  using(var empty=root.CreateSubKey(@"explore\command")) {}
  Check(ShellRegistration.ReadStatus().Menu=="インストール版で利用できます","Unpackaged availability");
  foreach(bool enabled in new[]{true,false}) {
   bool rejected=false;
   try { ShellRegistration.SetMenuEnabled(enabled); } catch(System.InvalidOperationException) { rejected=true; }
   Check(rejected,"Unpackaged registration accepted");
  }
  Check(root.OpenSubKey("OpenInDirTrail")==null,"Unpackaged menu wrote registry");
  Check(!System.IO.File.Exists(System.IO.Path.Combine(folder,"shell-menu.disabled")),"Unpackaged menu wrote flag");
  string recycleKey=testKey+@"\CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\shell\open\command";
  using(var recycle=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(recycleKey)) recycle.SetValue("","prior-recycle");
  ShellRegistration.SetDefaultEnabled(true);
  Check(ShellRegistration.ReadStatus().Default=="DirTrail","Default setting regression");
  using(var recycle=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(recycleKey))
   Check(recycle?.GetValue("") is string recycleCommand && recycleCommand.EndsWith(" --open \"shell:RecycleBinFolder\""),"Recycle registration absent");
  foreach(string type in new[]{"Directory","Folder"})
   foreach(string verb in new[]{"open","explore"})
    using(var command=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testKey+"\\"+type+"\\shell\\"+verb+"\\command"))
     Check(command?.GetValue("") is string cmd && cmd.Contains("--open"),"Folder registration absent");
  using(var reader = new System.IO.BinaryReader(System.IO.File.OpenRead(System.IO.Path.Combine(folder,"ShellIntegration","recovery.bin")),System.Text.Encoding.Unicode)) {
   string Text() => System.Text.Encoding.Unicode.GetString(reader.ReadBytes(checked((int)reader.ReadUInt32()*2)));
   Check(reader.ReadUInt32()==0x34525444u,"Recovery format");
   Check(Text()=="DirTrail_TestFamily" && Text()=="DirTrail_TestFamily!App","Recovery identity");
   Check(Text().Contains("DirTrail.FolderLauncher.exe"),"Recovery command");
   Check(reader.ReadUInt32()==1 && Text()=="previous","Recovery original default");
   for(int i=0;i<5;i++) {
    Check(reader.ReadUInt32()==1,"Folder recovery entry absent");
    uint existed=reader.ReadUInt32(), commandType=reader.ReadUInt32(); string command=Text();
    uint delegateType=reader.ReadUInt32(); string previousDelegate=Text();
    if(i==0) Check(existed==1 && commandType==1 && command=="prior-open","Recovery original command");
    if(i==4) Check(existed==1 && commandType==1 && command=="prior-recycle","Recovery original recycle command");
    Check(delegateType==0 && previousDelegate=="","Recovery previous delegate");
   }
   Check(reader.BaseStream.Position==reader.BaseStream.Length,"Unexpected extra recovery entry");
  }
  // A third party can remove the Recycle Bin verb or its delegate without changing other folder commands.
  using(var recycle=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(recycleKey,true)) recycle!.DeleteValue("");
  var partial=ShellRegistration.ReadStatus();
  Check(partial.Incomplete && partial.Default!="DirTrail","Missing recycle command reported as complete");
  ShellRegistration.SetDefaultEnabled(true);
  Check(!ShellRegistration.ReadStatus().Incomplete && ShellRegistration.ReadStatus().Default=="DirTrail","Partial registration not repaired");
  using(var open=root.OpenSubKey(@"open\command",true)) open!.DeleteValue("DelegateExecute");
  Check(ShellRegistration.ReadStatus().Incomplete && ShellRegistration.ReadStatus().Default!="DirTrail","Missing delegate reported as complete");
  string folderOpen=testKey+@"\Folder\shell\open";
  string folderExplore=testKey+@"\Folder\shell\explore";
  // External additions at either level must survive removal of DirTrail's values.
  using(var verb=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(folderOpen,true)) verb!.SetValue("Extra","foreign-parent");
  using(var command=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(folderExplore+@"\command",true)) {
   command!.SetValue("Extra","foreign-command");
   using var child=command.CreateSubKey("ExtraChild"); child.SetValue("","foreign-child");
  }
  ShellRegistration.SetDefaultEnabled(false);
  Check((string?)root.GetValue("")=="previous","Original default lost");
  using(var recycle=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(recycleKey)) Check((string?)recycle!.GetValue("")=="prior-recycle","Original recycle command lost");
  using(var open=root.OpenSubKey(@"open\command")) Check((string?)open!.GetValue("")=="prior-open","Original command lost");
  using(var explore=root.OpenSubKey("explore")) Check(explore==null,"Empty Directory verb left behind");
  using(var verb=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(folderOpen)) {
   Check((string?)verb!.GetValue("Extra")=="foreign-parent","Foreign verb value removed");
   using var command=verb.OpenSubKey("command"); Check(command==null,"Empty command left under foreign verb");
  }
  using(var command=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(folderExplore+@"\command")) {
   Check((string?)command!.GetValue("Extra")=="foreign-command","Foreign command value removed");
   using var child=command.OpenSubKey("ExtraChild"); Check((string?)child!.GetValue("")=="foreign-child","Foreign command subkey removed");
  }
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
