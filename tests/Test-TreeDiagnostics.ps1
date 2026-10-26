$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/AppLog.cs') -Raw
$source = $source.Replace('namespace DirTrail.Services;', 'namespace DirTrail.Services {') + '}'
$stub = @"
namespace Windows.Storage {
 public sealed class ApplicationData {
  public static ApplicationData Current { get; } = new();
  public Folder LocalFolder { get; } = new();
  public sealed class Folder { public string Path { get; } = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), "Downloads", "DirTrail-TreeLogTest-" + System.Guid.NewGuid().ToString("N")); }
 }
}
namespace DirTrail.Services {
 public static class TreeLogChecks {
  public static void Run() {
   AppLog.TreeStep = "selection-set";
   AppLog.Checkpoint("before");
   AppLog.Checkpoint("failure", new System.InvalidOperationException("test"));
   string path = System.IO.Directory.GetFiles(AppLog.DirectoryPath, "DirTrail-tree-*.log")[0];
   var lines = System.IO.File.ReadAllLines(path);
   if(lines.Length != 1) throw new System.Exception("Synchronous records missing");
   using var record = System.Text.Json.JsonDocument.Parse(lines[0]);
   if(record.RootElement.GetProperty("step").GetString() != "selection-set" ||
      !record.RootElement.GetProperty("error").GetString()!.Contains("InvalidOperationException") ||
      record.RootElement.GetProperty("sequence").GetInt64() != 1)
      throw new System.Exception("Diagnostic context missing");
   System.Console.WriteLine("PASS: normal checkpoints suppressed, exception checkpoint synchronous with step and sequence. " + path);
  }
 }
}
"@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $stub)
[DirTrail.Services.TreeLogChecks]::Run()
