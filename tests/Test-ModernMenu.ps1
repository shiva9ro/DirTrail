param([string]$Target = (Join-Path $PSScriptRoot '../DirTrail.csproj'))
$ErrorActionPreference = 'Stop'
$catalog = Get-Content (Join-Path $PSScriptRoot '../Services/ExplorerCommandCatalog.cs') -Raw
$commands = Get-Content (Join-Path $PSScriptRoot '../Services/ExplorerCommands.cs') -Raw
$registrations = @(Get-AppxPackage | ForEach-Object {
    $manifestPath = Join-Path $_.InstallLocation AppxManifest.xml
    if (Test-Path -LiteralPath $manifestPath) {
        $xml = [xml](Get-Content -LiteralPath $manifestPath -Raw)
        foreach ($type in $xml.SelectNodes("//*[local-name()='FileExplorerContextMenus']/*[local-name()='ItemType']")) {
            foreach ($verb in $type.ChildNodes) {
                $id = [guid]::Empty
                if ([guid]::TryParse([string]$verb.Clsid, [ref]$id)) { @{ClassId=$id.ToString(); ItemType=[string]$type.Type} }
            }
        }
    }
})
$json = ConvertTo-Json -InputObject $registrations -Compress
$begin = $commands.IndexOf('    private static Task<ExplorerCommandRegistration[]> CatalogAsync()')
$end = $commands.IndexOf('    public static async Task<Entry[]> GetAsync')
$replacement = '    private static Task<ExplorerCommandRegistration[]> CatalogAsync() => Task.FromResult(System.Text.Json.JsonSerializer.Deserialize<ExplorerCommandRegistration[]>(@"' + $json.Replace('"','""') + '")!);' + "`n"
$commands = $commands.Substring(0,$begin) + $replacement + $commands.Substring($end)
$wrapped = @($catalog,$commands) | ForEach-Object { "namespace DirTrail.Services {`n" + $_.Replace('namespace DirTrail.Services;','') + "`n}" }
$test = @'
public static class ModernMenuProbe {
    public static void Run(string path) {
        var entries = ExplorerCommands.GetAsync(new[] { path }, new[] { System.IO.Directory.Exists(path) }).GetAwaiter().GetResult();
        foreach (var entry in entries) System.Console.WriteLine(entry.ClassId + " " + entry.Title);
        System.Console.WriteLine("Visible entries: " + entries.Length);
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + ($wrapped -join "`n") + "`nnamespace DirTrail.Services {" + $test + '}') -IgnoreWarnings
[DirTrail.Services.ModernMenuProbe]::Run([IO.Path]::GetFullPath($Target))
