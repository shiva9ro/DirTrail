$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/LegacyContextMenu.cs') -Raw
$worker = Get-Content (Join-Path $PSScriptRoot '../Services/OleStaWork.cs') -Raw
$discovery = Get-Content (Join-Path $PSScriptRoot '../Services/MenuDiscoveryStore.cs') -Raw
$source = "using System.Threading; using System.Threading.Tasks; using System.IO; using System.Linq; using System.Text.Json;" + $source + $worker.Substring($worker.IndexOf('internal static class OleStaWork')) + $discovery.Substring($discovery.IndexOf('internal sealed record MenuCandidate'))
$pathsSource = Get-Content (Join-Path $PSScriptRoot '../Services/AppDataPaths.cs') -Raw
$pathsType = $pathsSource.Substring($pathsSource.IndexOf('internal static class AppDataPaths'))
$source += "`n" + $pathsType
$checks = @'
public static class LegacyMenuChecks
{
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr value);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    public static void Run(string root)
    {
        System.IO.Directory.CreateDirectory(root);
        string first = System.IO.Path.Combine(root, "first.txt"), second = System.IO.Path.Combine(root, "日本語.txt");
        System.IO.File.WriteAllText(first, "test"); System.IO.File.WriteAllText(second, "test");
        Exception? error = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
                try
                {
                    LegacyContextMenu.Show(new[] { first }, IntPtr.Zero, display: false);
                    var entries = LegacyContextMenu.GetEntriesAsync(new[] { first }).GetAwaiter().GetResult();
                    if (entries.Length == 0) throw new Exception("No pinnable legacy commands");
                    var verbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in entries)
                        if (string.IsNullOrWhiteSpace(entry.Verb) || string.IsNullOrWhiteSpace(entry.Title) || !verbs.Add(entry.Verb))
                            throw new Exception("Invalid legacy identity");
                    Console.WriteLine($"PASS: {entries.Length} stable legacy verbs with labels; no command invoked.");
                    LegacyContextMenu.Show(new[] { first, second }, IntPtr.Zero, display: false);
                    LegacyContextMenu.Show(new[] { root }, IntPtr.Zero, display: false);
                }
                finally { OleUninitialize(); }
            }
            catch (Exception ex) { Console.WriteLine(ex.ToString()); error = ex; }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start(); thread.Join();
        if (error is not null) throw error;
        Console.WriteLine("PASS: native classic Shell menu binding/query for single, multiple Unicode files and folder; no menu displayed or command invoked.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
$root = Join-Path $env:USERPROFILE ('Downloads/DirTrail-MenuTest-' + [Guid]::NewGuid().ToString('N'))
[DirTrail.Services.LegacyMenuChecks]::Run($root)
