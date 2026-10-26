param([string]$Office = "$env:USERPROFILE/.cargo/bin/office-oxide.exe", [string]$Pdf = 'C:/Program Files/poppler-24.08.0/Library/bin/pdftotext.exe')
$ErrorActionPreference = 'Stop'
$files = 'Services/FileSearch.cs','Services/FileSearch.Coordinator.cs','Services/SearchProcess.cs','Services/SearchTools.cs','Models/FileItem.cs'
$source = ($files | ForEach-Object {
    $s = Get-Content (Join-Path $PSScriptRoot "../$_") -Raw
    $m = [regex]::Match($s,'namespace ([\w.]+);')
    'namespace ' + $m.Groups[1].Value + ' {' + $s.Remove($m.Index,$m.Length) + '}'
}) -join "`n"
$checks = @"
namespace DirTrail.Services {
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
internal static class AppLog { public static void Write(string category, string message) { } }
public static class FullTextChecks {
static void Check(bool condition,string message) { if(!condition) throw new Exception(message); }
public static async Task Run(string root,string rg,string office,string pdf,string pwsh) {
Directory.CreateDirectory(root);
Directory.CreateDirectory(Path.Combine(root,"日本語 folder"));
await File.WriteAllTextAsync(Path.Combine(root,"日本語 folder","literal [1].csv"),"needle.* 日本語\nvalue");
await File.WriteAllTextAsync(Path.Combine(root,"literal.txt"),"needle.* needle.*");
await File.WriteAllTextAsync(Path.Combine(root,".hidden"),"needle.*");
await File.WriteAllTextAsync(Path.Combine(root,".gitignore"),"literal.txt");
var options = new SearchOptions { Mode=SearchMode.Both,Ripgrep=rg,Office=office,Pdf=pdf,Parallelism=2 };
var chunks=new List<SearchResult>();
var result=await FileSearch.SearchAsync(root,"needle.*",options,batch=>chunks.AddRange(batch),CancellationToken.None);
Check(result.Results.Count==3 && chunks.Count>=3,"Literal, hidden/ignore, recursive and progressive results");
result=await FileSearch.SearchAsync(root,"日本語",options with {Mode=SearchMode.Names},null,CancellationToken.None);
Check(result.Results.Count(x => x.IsDirectory)==1,"Directory name search preserved");
result=await FileSearch.SearchAsync(root,"NEEDLE.*",options with {Recursive=false},null,CancellationToken.None);
Check(result.Results.Count==2,"Nonrecursive / case insensitive");
result=await FileSearch.SearchAsync(root,"NEEDLE.*",options with {IgnoreCase=false},null,CancellationToken.None);
Check(result.Results.Count==0,"Case sensitive");
result=await FileSearch.SearchAsync(root,"literal",options,null,CancellationToken.None);
Check(result.Results.Select(x=>x.Path).Distinct().Count()==result.Results.Count,"Deduplication");
Check(await SearchProcess.ContainsAsync(new StringReader(new string('x',8191)+"日本語.*"),"日本語.*",true,CancellationToken.None),"Chunk boundary");
Check(!await SearchProcess.ContainsAsync(new StringReader("日本\n語"),"日本語",true,CancellationToken.None),"Preserve delimiters");
using(var cancel=new CancellationTokenSource()) {
 cancel.Cancel();
 try { await FileSearch.SearchAsync(root,"needle",options,null,cancel.Token); throw new Exception("Cancelled search completed"); }
 catch(OperationCanceledException) { }
}
string[] sleep={"-NoProfile","-Command","Start-Sleep -Seconds 15"};
try { await SearchProcess.MatchAsync(pwsh,sleep,"x",true,false,1,CancellationToken.None); throw new Exception("Timeout ignored"); }
catch(TimeoutException) { }
using(var cancel=new CancellationTokenSource(200)) {
 try { await SearchProcess.MatchAsync(pwsh,sleep,"x",true,false,30,cancel.Token); throw new Exception("Process cancellation ignored"); }
 catch(OperationCanceledException) { }
}

result=await FileSearch.SearchAsync(root,"literal",options with {Mode=SearchMode.Names, Extensions="*.CSV"},null,CancellationToken.None);
Check(result.Results.Count==1 && result.Results[0].Path.EndsWith(".csv"),"Extension filter traverses unmatched directories");
result=await FileSearch.SearchAsync(root,"literal",options with {Mode=SearchMode.Names, MaxResults=1},null,CancellationToken.None);
Check(result.Results.Count==1 && result.Limited,"Configurable limit");
result=await FileSearch.SearchAsync(root,@"^literal.*\.csv$",options with {Mode=SearchMode.Names, UseRegex=true},null,CancellationToken.None);
Check(result.Results.Count==1,"Regex names");
result=await FileSearch.SearchAsync(root,@"^needle\.\*",options with {Mode=SearchMode.Contents, UseRegex=true},null,CancellationToken.None);
Check(result.Results.Count==3,"Regex text shared matcher");
try { await FileSearch.SearchAsync(root,"[",options with {UseRegex=true},null,CancellationToken.None); throw new Exception("Invalid regex accepted"); }
catch(System.Text.RegularExpressions.RegexParseException) { }
Check(!await SearchProcess.RegexContainsAsync(new StringReader("a\r\nb\r\n"),FileSearch.CreatePattern("^$",true),CancellationToken.None),"CRLF is one delimiter");
Check(await SearchProcess.RegexContainsAsync(new StringReader(new string('x',8191)+"NEEDLE123\n"),FileSearch.CreatePattern("needle[0-9]+$",true),CancellationToken.None),"Regex chunk boundary");
Check(!await SearchProcess.RegexContainsAsync(new StringReader("abc\ndef"),FileSearch.CreatePattern("abc.*def",true),CancellationToken.None),"Regex line scope");
string csv=Path.Combine(root,"export.csv");
await FileSearch.ExportCsvAsync(csv,new[]{new SearchResult("C:/a,quoted.txt",false){Item=new DirTrail.Models.FileItem{Name="=1+1",FullPath="C:/a,quoted.txt"},NameMatched=true}},root,"x\"y","regex","上限到達");
string csvText=await File.ReadAllTextAsync(csv);
Check(csvText.Contains("\"'=1+1\"") && csvText.Contains("\"x\"\"y\"") && csvText.Contains("上限到達"),"CSV escaping, formula protection and incomplete status");
File.Delete(csv);

string fixture=Path.Combine(root,"documents");
if(Directory.Exists(fixture)) {
 result=await FileSearch.SearchAsync(fixture,"DirTrailNeedle",options with {Mode=SearchMode.Contents},null,CancellationToken.None);
 Check(result.Results.Count==4,"Real extractors: DOCX/XLSX/XLSM/PDF expected 4; actual="+result.Results.Count+" "+result.Warning);
 result=await FileSearch.SearchAsync(fixture,"日本語",options with {Mode=SearchMode.Contents},null,CancellationToken.None);
 Check(result.Results.Count==3,"Japanese Office extraction");
 result=await FileSearch.SearchAsync(fixture,"DirTrail[Nn]eedle",options with {Mode=SearchMode.Contents, UseRegex=true},null,CancellationToken.None);
 Check(result.Results.Count==4,"Shared regex Office/PDF extraction");
 await File.WriteAllTextAsync(Path.Combine(fixture,"broken.pdf"),"not PDF");
 result=await FileSearch.SearchAsync(fixture,"DirTrailNeedle",options with {Mode=SearchMode.Contents},null,CancellationToken.None);
 Check(result.Results.Count==4 && result.FailedFiles==1,"Extraction failure isolation");
}
Console.WriteLine("PASS: full-text coordination, literal/regex/Unicode, extension filters, limits, CSV, real extractors, streaming, errors, timeout, cancellation");
}
}
}
"@
Add-Type -TypeDefinition ("#nullable enable`n"+$source+$checks)
$root = Join-Path $env:USERPROFILE ('Downloads/DirTrail-FullTextTest-'+[guid]::NewGuid().ToString('N'))
if (Test-Path "$PSScriptRoot/New-SearchFixtures.py") {
 $python=Join-Path $env:USERPROFILE '.cache/codex-runtimes/codex-primary-runtime/dependencies/python/python.exe'
 & $python "$PSScriptRoot/New-SearchFixtures.py" $root
 if($LASTEXITCODE -ne 0) { throw 'Fixture generation failed' }
}
[DirTrail.Services.FullTextChecks]::Run($root,(Get-Command rg.exe).Source,$Office,$Pdf,(Get-Command pwsh.exe).Source).GetAwaiter().GetResult()
"Fixtures retained: $root"
