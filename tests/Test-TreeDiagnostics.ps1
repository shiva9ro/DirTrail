$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/AppLog.cs') -Raw
$pathsSource = Get-Content (Join-Path $PSScriptRoot '../Services/AppDataPaths.cs') -Raw
$pathsType = $pathsSource.Substring($pathsSource.IndexOf('internal static class AppDataPaths'))
$source = $source.Replace('namespace DirTrail.Services;', 'namespace DirTrail.Services {') + $pathsType + '}'
$stub = @"
namespace Windows.Storage {
 public sealed class ApplicationData {
  public static ApplicationData Current { get; } = new();
  public Folder LocalFolder { get; } = new();
  public sealed class Folder { public string Path { get; } = System.IO.Path.Combine(
      System.Environment.GetEnvironmentVariable("DIRTRAIL_TEST_FIXTURE_ROOT") ??
      System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), "Downloads"),
      "DirTrail-TreeLogTest-" + System.Guid.NewGuid().ToString("N")); }
 }
}
namespace DirTrail.Services {
 public static class TreeLogChecks {
  private static void Check(bool condition, string description) {
   if (!condition) throw new System.Exception(description);
  }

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
   string largeMessage = new('x', 2 * 1024 * 1024);
   for (int i = 0; i < 3; i++) AppLog.Checkpoint(largeMessage, new System.InvalidOperationException("rotation"));
   string[] parts = System.IO.Directory.GetFiles(AppLog.DirectoryPath, "DirTrail-tree-*.log");
   System.Array.Sort(parts, System.StringComparer.Ordinal);
   Check(parts.Length == 2 && parts[0].EndsWith("-02.log") && parts[1].EndsWith("-03.log") &&
      !System.IO.File.Exists(path), "Rotation retains the latest files in filename order");

   string expired = System.IO.Path.Combine(AppLog.DirectoryPath, "DirTrail-20201128-42.log.1");
   System.IO.File.WriteAllText(expired, "expired");
   System.IO.File.SetLastWriteTimeUtc(expired, System.DateTime.UtcNow.AddDays(-8));
   AppLog.Configure(7, false);
   Check(System.Threading.SpinWait.SpinUntil(() => !System.IO.File.Exists(expired), 5000), "Startup cleanup deletes legacy rotated log");
   System.IO.File.SetLastWriteTimeUtc(parts[0], System.DateTime.UtcNow.AddDays(-8));
   AppLog.PruneExpiredLogs();
   Check(!System.IO.File.Exists(parts[0]) && System.IO.File.Exists(parts[1]), "Cleanup removes expired files and keeps recent files");

   AppLog.Write("zoxide-detail", "hidden-argument");
   AppLog.Write("test", "normal-error", new System.InvalidOperationException("hidden-message"));
   AppLog.Configure(7, true);
   AppLog.Write("zoxide-detail", "visible-argument");
   string log = "";
   Check(System.Threading.SpinWait.SpinUntil(() => {
     foreach (string file in System.IO.Directory.GetFiles(AppLog.DirectoryPath, "DirTrail-????-*.log")) {
      try {
       using var stream = System.IO.File.Open(file, System.IO.FileMode.Open, System.IO.FileAccess.Read,
          System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
       using var reader = new System.IO.StreamReader(stream);
       log = reader.ReadToEnd();
      }
      catch (System.IO.IOException) { continue; }
      if (log.Contains("visible-argument")) return true;
     }
     return false;
   }, 5000), "Detailed log entry reaches disk");
   Check(log.Contains("normal-error") && log.Contains("InvalidOperationException") && log.Contains("hresult")
      && !log.Contains("hidden-message") && !log.Contains("hidden-argument"), "Default logging preserves failure codes without detailed arguments");
   System.Console.WriteLine("PASS: synchronous tree checkpoint, rotation, retention, and default/detailed output. " + AppLog.DirectoryPath);
  }
 }
}
"@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $stub)
[DirTrail.Services.TreeLogChecks]::Run()
