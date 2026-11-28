param([string]$ParentDirectory = ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads')))

$ErrorActionPreference = 'Stop'
# Compile the real name validator and creation service, without COM/Shell mutation tests.
$shell = Get-Content (Join-Path $PSScriptRoot '../Services/ShellCopyService.cs') -Raw
$start = $shell.IndexOf('    internal static void ValidateName(')
$end = $shell.IndexOf('    private static Task<bool> RunAsync', $start)
if($start -lt 0 -or $end -lt 0) { throw 'Name validator not found' }
$create = 'internal static System.Threading.Tasks.Task<string> CreateWithHistoryAsync(string path, bool folder, byte[]? contents) => System.Threading.Tasks.Task.Run(() => NewItemService.CreateExact(path, folder, contents));'
$validator = 'namespace DirTrail.Services { using System; using System.IO; using System.Linq; internal static class ShellCopyService {' + $shell.Substring($start,$end-$start) + $create + '} }'
$service = Get-Content (Join-Path $PSScriptRoot '../Services/NewItemService.cs') -Raw
$service = 'namespace DirTrail.Services {' + $service.Replace('namespace DirTrail.Services;', '') + '}'
$office = Get-Content (Join-Path $PSScriptRoot '../Services/BlankOfficeDocument.cs') -Raw
$office = 'namespace DirTrail.Services {' + $office.Replace('namespace DirTrail.Services;', '') + '}'
$checks = @'
namespace DirTrail.Services {
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
public static class NewItemChecks {
    public static async Task Run(string root) {
        Directory.CreateDirectory(root);
        var folder = await NewItemService.CreateAsync(root,"日本語 folder",true);
        var file = await NewItemService.CreateAsync(folder,"文書.txt",false);
        File.WriteAllText(file,"preserve contents");
        foreach(var isFolder in new[]{false,true}) {
            bool rejected=false;
            try { await NewItemService.CreateAsync(folder,"文書.txt",isFolder); } catch(Exception) { rejected=true; }
            if(!rejected || File.ReadAllText(file)!="preserve contents") throw new Exception("Collision overwrote existing content");
        }
        foreach(var name in new[]{"../escape","CON","a.","","a\\b"}) {
            bool rejected=false;
            try { await NewItemService.CreateAsync(root,name,false); } catch(ArgumentException) { rejected=true; }
            if(!rejected) throw new Exception("Invalid name accepted");
        }
        File.WriteAllText(Path.Combine(root,"新しいフォルダー"),"keep");
        var created = await Task.WhenAll(Enumerable.Range(0,5).Select(_=>NewItemService.CreateUniqueAsync(root,true)));
        if(created.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=5 || created.Any(p=>!Directory.Exists(p)))
            throw new Exception("Concurrent unique folder creation failed");
        if(File.ReadAllText(Path.Combine(root,"新しいフォルダー"))!="keep") throw new Exception("Existing file changed");
        Directory.CreateDirectory(Path.Combine(root,"新しいテキスト文書.txt"));
        var text = await NewItemService.CreateUniqueAsync(root,false);
        if(Path.GetFileName(text)!="新しいテキスト文書 (2).txt" || !File.Exists(text)) throw new Exception("Cross-type collision failed");
        Directory.CreateDirectory(Path.Combine(root,"New folder"));
        var englishFolder = await NewItemService.CreateUniqueAsync(root,true,"New folder");
        if(Path.GetFileName(englishFolder)!="New folder (2)") throw new Exception("Localized folder collision failed");
        var englishText = await NewItemService.CreateUniqueAsync(root,false,"New text document");
        if(Path.GetFileName(englishText)!="New text document.txt") throw new Exception("Localized file name failed");
        foreach (var (extension, part) in new[]{(".xlsx", "xl/worksheets/sheet1.xml"), (".docx", "word/document.xml")}) {
            string existing = Path.Combine(root, "Office" + extension);
            File.WriteAllText(existing, "keep");
            string path = await NewItemService.CreateUniqueAsync(root, false, "Office", extension);
            if (Path.GetFileName(path) != "Office (2)" + extension || File.ReadAllText(existing) != "keep")
                throw new Exception("Office collision overwrote existing content");
            using var package = ZipFile.OpenRead(path);
            if (package.GetEntry(part) is null || package.GetEntry("_rels/.rels") is null)
                throw new Exception("Missing Office document part");
        }
        Console.WriteLine("PASS: Unicode, invalid names, concurrent creation, collision preservation and Office packages.");
    }
}}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $validator + $service + $office + $checks)
$root = Join-Path $ParentDirectory ('DirTrail-NewItemTest-' + [guid]::NewGuid().ToString('N'))
[DirTrail.Services.NewItemChecks]::Run($root).GetAwaiter().GetResult()
Write-Output "Test data retained at $root"
