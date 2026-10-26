$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/ExplorerCommandCatalog.cs') -Raw
$checks = @'
public static class ExplorerCommandCatalogChecks
{
    public static void Run()
    {
        const string xml = "<Package xmlns:d='http://schemas.microsoft.com/appx/manifest/desktop/windows10/5'><d:FileExplorerContextMenus><d:ItemType Type='*'><d:Verb Clsid='11111111-1111-1111-1111-111111111111'/></d:ItemType><d:ItemType Type='Directory'><d:Verb Clsid='22222222-2222-2222-2222-222222222222'/></d:ItemType><d:ItemType Type='.txt'><d:Verb Clsid='bad'/></d:ItemType></d:FileExplorerContextMenus></Package>";
        var items = ExplorerCommandCatalog.ParseManifest(xml);
        if (items.Length != 2) throw new Exception("Registration extraction/invalid CLSID failed");
        if (!ExplorerCommandCatalog.Matches("*", @"C:\file.txt", false) || ExplorerCommandCatalog.Matches("*", @"C:\folder", true)) throw new Exception("File wildcard failed");
        if (!ExplorerCommandCatalog.Matches("Directory", @"C:\folder", true) || ExplorerCommandCatalog.Matches("Directory", @"C:\file.txt", false)) throw new Exception("Folder matching failed");
        if (!ExplorerCommandCatalog.Matches(".txt", @"C:\FILE.TXT", false) || ExplorerCommandCatalog.Matches(".txt", @"C:\file.pdf", false)) throw new Exception("Extension matching failed");
        if (ExplorerCommandCatalog.ParseManifest("<Package/>").Length != 0) throw new Exception("Empty manifest failed");
        Console.WriteLine("PASS: packaged menu registration parsing, invalid entries, file/folder/extension applicability.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
[DirTrail.Services.ExplorerCommandCatalogChecks]::Run()
