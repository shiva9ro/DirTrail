param([Parameter(Mandatory)][string]$Path, [int]$Iterations = 6)
$ErrorActionPreference = 'Stop'
$sources = 'Models/FileItem.cs','Services/NetworkShares.cs','Services/FileSystemService.cs' | ForEach-Object {
    $text = Get-Content (Join-Path $PSScriptRoot "../$_") -Raw
    $ns = [regex]::Match($text, 'namespace ([\w.]+);')
    'namespace ' + $ns.Groups[1].Value + ' {' + $text.Replace($ns.Value, '') + '}'
}
$probe = @'
namespace DirTrail.Services {
public static class MetadataStrategies {
    public static DirTrail.Models.FileItem[] Read(string path, bool cached) {
        if(cached) return System.Linq.Enumerable.ToArray(new FileSystemService().GetEntries(path));
        // Frozen pre-optimization baseline; compare against the production service above.
        var result=new System.Collections.Generic.List<DirTrail.Models.FileItem>();
        foreach(var dir in System.Linq.Enumerable.OrderBy(System.IO.Directory.EnumerateDirectories(path), x=>x)) {
            var info=new System.IO.DirectoryInfo(dir);
            result.Add(new(){Name=info.Name,FullPath=info.FullName,IsDirectory=true,Attributes=info.Attributes,Modified=info.LastWriteTime});
        }
        foreach(var file in System.Linq.Enumerable.OrderBy(System.IO.Directory.EnumerateFiles(path), x=>x)) {
            var info=new System.IO.FileInfo(file);
            result.Add(new(){Name=info.Name,FullPath=info.FullName,Size=info.Length,Attributes=info.Attributes,Modified=info.LastWriteTime});
        }
        return result.ToArray();
    }
    public static void Validate(string path) {
        // Enumeration order is intentionally unspecified; the pane sorts once.
        var a=System.Linq.Enumerable.ToArray(System.Linq.Enumerable.OrderBy(Read(path,false), x=>x.FullPath));
        var b=System.Linq.Enumerable.ToArray(System.Linq.Enumerable.OrderBy(Read(path,true), x=>x.FullPath));
        if(a.Length!=b.Length) throw new System.Exception("Count mismatch");
        for(int i=0;i<a.Length;i++)
            if(a[i].Name!=b[i].Name || a[i].FullPath!=b[i].FullPath || a[i].Size!=b[i].Size || a[i].Attributes!=b[i].Attributes || a[i].Modified!=b[i].Modified || a[i].IsDirectory!=b[i].IsDirectory)
                throw new System.Exception("Metadata/order mismatch");
    }
}}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + ($sources -join "`n") + $probe)
[DirTrail.Services.MetadataStrategies]::Validate($Path)
for($i=1;$i -le $Iterations;$i++) {
    $order=if($i % 2){@($false,$true)}else{@($true,$false)}
    foreach($cached in $order) {
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $items=[DirTrail.Services.MetadataStrategies]::Read($Path,$cached)
        $watch.Stop()
        [pscustomobject]@{Run=$i;Strategy=$(if($cached){'Production'}else{'Previous'});Items=$items.Length;Ms=[math]::Round($watch.Elapsed.TotalMilliseconds,1)}
    }
}
