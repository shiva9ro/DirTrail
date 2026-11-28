$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/FolderAppLauncher.cs') -Raw
$source = $source.Replace('namespace DirTrail.Services;', 'namespace DirTrail.Services {') + "`n}"
$checks = @"
namespace DirTrail.Services {
public static class FolderAppChecks {
 public static void Run() {
  foreach (string folder in new[] { @"C:\", @"C:\日本語 folder\", @"\\server\share\A & B", @"C:\{folder}" }) {
   foreach (string template in new[] { "", "{folder}", "\"{folder}\"" }) {
    var args = FolderAppLauncher.ExpandArguments(template, folder);
    if(args.Length != 1 || args[0] != folder) throw new Exception("Folder corrupted");
   }
   var start = FolderAppLauncher.CreateStartInfo(@"C:\Program Files\Editor\editor.exe", "--new-window {folder}", folder);
   if(start.UseShellExecute || start.ArgumentList.Count != 2 || start.ArgumentList[1] != folder || start.WorkingDirectory != folder)
    throw new Exception("Invalid launch arguments");
  }
  bool rejected = false;
  try { FolderAppLauncher.ExpandArguments("--new-window", @"C:\"); } catch(ArgumentException) { rejected = true; }
  if(!rejected) throw new Exception("Missing placeholder accepted");
  rejected = false;
  try { FolderAppLauncher.CreateStartInfo(@"C:\code.cmd", "", @"C:\"); } catch(ArgumentException) { rejected = true; }
  if(!rejected) throw new Exception("Shell script accepted");
  Console.WriteLine("PASS: root, UNC, spaces, Unicode, literal placeholder, argument boundaries and validation. No app launched.");
 }
}
}
"@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
[DirTrail.Services.FolderAppChecks]::Run()
