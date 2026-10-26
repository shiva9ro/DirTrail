$ErrorActionPreference = 'Stop'
$sources = foreach ($file in @('Models/FileItem.cs','Services/FolderComparison.cs')) {
    $source = Get-Content (Join-Path $PSScriptRoot "../$file") -Raw
    $namespace = if ($file.StartsWith('Models')) {'DirTrail.Models'} else {'DirTrail.Services'}
    "namespace $namespace {`n" + $source.Replace("namespace $namespace;",'') + "`n}"
}
$checks = @'
namespace DirTrail.Services {
public static class ComparisonChecks {
    public static void Run() {
        var date = new System.DateTime(2025,1,1);
        DirTrail.Models.FileItem Item(string name, long size=1, int seconds=0, bool folder=false) =>
            new() { Name=name, FullPath=name, Size=size, Modified=date.AddSeconds(seconds), IsDirectory=folder };
        var a = new[]{Item("same"),Item("size"),Item("time"),Item("left"),Item("folder",folder:true),Item("type",folder:true)};
        var b = new[]{Item("SAME",seconds:2),Item("size",size:2),Item("time",seconds:3),Item("right"),Item("folder",folder:true),Item("type")};
        var result = FolderComparison.Compare(a,b);
        if(result.MatchingFiles!=1 || result.UncheckedFolders!=1 || result.Left.Length!=4 || result.Right.Length!=4)
            throw new System.Exception("Mismatch, case, tolerance or directory handling failed.");
        if(FolderComparison.Compare(a,System.Array.Empty<DirTrail.Models.FileItem>()).Left.Length!=6)
            throw new System.Exception("Unique items lost.");
        var unknown = Item("unknown"); unknown.Modified=default;
        if(FolderComparison.Compare(new[]{unknown},new[]{unknown}).MatchingFiles!=0)
            throw new System.Exception("Unknown dates must not match.");
        System.Console.WriteLine("PASS: comparison matches, unique items, timestamp tolerance, type conflicts, unknown dates, unchecked folders.");
    }
}}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + ($sources -join "`n") + $checks)
[DirTrail.Services.ComparisonChecks]::Run()
