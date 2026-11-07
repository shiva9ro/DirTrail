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
string bulk = Path.Combine(root,"bulk-text");
Directory.CreateDirectory(bulk);
for (int i=0;i<120;i++) await File.WriteAllTextAsync(Path.Combine(bulk,"item-"+i+".txt"),"BatchNeedle");
await File.WriteAllTextAsync(Path.Combine(bulk,"bad.pdf"),"not PDF");
SearchProgress? lastProgress=null;
result=await FileSearch.SearchAsync(bulk,"BatchNeedle",options with {Mode=SearchMode.Contents,EnumerationParallelism=4},null,CancellationToken.None,p=>lastProgress=p);
Check(result.Results.Count==120 && result.FailedFiles==1,"Separated text and PDF queues retain all text hits");
Check(lastProgress!=null && lastProgress.EnumerationComplete && lastProgress.ContentTotal==1 && lastProgress.ContentCompleted==1 && lastProgress.TextStatus=="完了","Progress separates document counts from rg completion");
foreach(int workers in new[]{1,4}) {
 result=await FileSearch.SearchAsync(bulk,"BatchNeedle",options with {Mode=SearchMode.Contents,Extensions="txt",Parallelism=workers},null,CancellationToken.None);
 Check(result.Results.Count==120 && result.FailedFiles==0,"rg directory search preserves all hits with parallelism="+workers);
}
string enc = Path.Combine(root,"encoding-exclusion");
Directory.CreateDirectory(enc);
foreach(var name in new[]{"fixed-le", "fixed-be", "record.dat", "drawing.svg", "excluded.JPG", "excluded.zip"}) {
 var encoding = name=="fixed-be" ? System.Text.Encoding.BigEndianUnicode : name=="fixed-le" ? System.Text.Encoding.Unicode : new System.Text.UTF8Encoding(false);
 await File.WriteAllTextAsync(Path.Combine(enc,name),"固定長検索語ABC000123",encoding);
}
await File.WriteAllBytesAsync(Path.Combine(enc,"unknown.bin"),new byte[]{0,1,2,3,0});
result=await FileSearch.SearchAsync(enc,"固定長検索語",options with {Mode=SearchMode.Contents},null,CancellationToken.None);
Check(result.Results.Count==4 && result.FailedFiles==0,"BOM UTF16 LE/BE extensionless, unknown text and SVG retained; known binaries excluded");
result=await FileSearch.SearchAsync(enc,"固定長検索語",options with {Mode=SearchMode.Contents,UseRegex=true},null,CancellationToken.None);
Check(result.Results.Count==4,"Regex preserves BOM UTF16 and extensionless text");
result=await FileSearch.SearchAsync(enc,"excluded",options with {Mode=SearchMode.Names},null,CancellationToken.None);
Check(result.Results.Count==2,"Content exclusions never hide name hits");
result=await FileSearch.SearchAsync(enc,"固定長検索語",options with {Mode=SearchMode.Contents,ContentExcludedExtensions=""},null,CancellationToken.None);
Check(result.Results.Count==6,"Clearing content exclusions searches text with excluded extensions");
string typeFolder=Path.Combine(root,"archive.pdf");
Directory.CreateDirectory(typeFolder);
await File.WriteAllTextAsync(Path.Combine(typeFolder,"inside.TXT"),"FolderTypeNeedle");
result=await FileSearch.SearchAsync(typeFolder,"FolderTypeNeedle",options with {Mode=SearchMode.Contents, Extensions="txt"},null,CancellationToken.None);
Check(result.Results.Count==1,"File types match uppercase extensions");
result=await FileSearch.SearchAsync(root,"FolderTypeNeedle",options with {Mode=SearchMode.Contents, Extensions="txt"},null,CancellationToken.None);
Check(result.Results.Count==1,"Office/PDF exclusions must not prune similarly named directories");
// A direct-file rg invocation incorrectly finds this needle past the first NUL.
string binary=Path.Combine(root,"binary-regression");
Directory.CreateDirectory(binary);
await File.WriteAllBytesAsync(Path.Combine(binary,"unknown.dat"),new byte[]{0}.Concat(System.Text.Encoding.UTF8.GetBytes(new string('x',1024*1024)+"\nBinaryNeedle")).ToArray());
await File.WriteAllTextAsync(Path.Combine(binary,"plain.txt"),"BinaryNeedle");
await File.WriteAllTextAsync(Path.Combine(binary,"raw.docm"),"BinaryNeedle");
foreach(bool regexMode in new[]{false,true}) {
 result=await FileSearch.SearchAsync(binary,"BinaryNeedle",options with {Mode=SearchMode.Contents, UseRegex=regexMode},null,CancellationToken.None);
 Check(result.Results.Count==1 && result.Results[0].Path.EndsWith("plain.txt") && result.FailedFiles==0,"Directory rg must reject NUL binary and deferred Office formats");
}
result=await FileSearch.SearchAsync(root,"needle",options with {Mode=SearchMode.Contents, Extensions="CSV"},null,CancellationToken.None);
Check(result.Results.Count==1 && result.Results[0].Path.EndsWith(".csv"),"rg case insensitive extension filter traverses subfolders");
result=await FileSearch.SearchAsync(bulk,"BatchNeedle",options with {Mode=SearchMode.Contents,MaxResults=1},null,CancellationToken.None);
Check(result.Limited && result.Results.Count==1,"rg directory process stops at result limit");
result=await FileSearch.SearchAsync(binary,"BinaryNeedle",options with {Mode=SearchMode.Contents,Parallelism=1},null,CancellationToken.None);
Check(result.Results.Count==1,"Single worker search after limit does not hang");
using(var cancel=new CancellationTokenSource(200)) {
 try { await SearchProcess.MatchAsync(pwsh,sleep,"x",true,false,0,cancel.Token); throw new Exception("Unlimited directory search ignored cancellation"); }
 catch(OperationCanceledException) { }
}
string[] errorArgs={"-NoProfile","-Command","[Console]::Error.Write('DiagnosticMarker' + ('x' * 20000)); exit 2"};
try { await SearchProcess.MatchAsync(pwsh,errorArgs,"x",true,true,10,CancellationToken.None); throw new Exception("Exit 2 ignored"); }
catch(IOException ex) { Check(ex.Message.Contains("DiagnosticMarker") && ex.Message.Contains("truncated=True") && ex.Message.Length<8400,"rg stderr is retained, capped and drained without deadlock"); }
try { await SearchProcess.MatchAsync(rg,new[]{"--no-config","--","needle",Path.Combine(root,"missing-file")},"needle",true,true,10,CancellationToken.None); throw new Exception("Missing path ignored"); }
catch(IOException ex) { Check(ex.Message.Contains("終了コード: 2") && ex.Message.Contains("missing-file"),"Real rg exit 2 identifies failed path"); }
string lockedRoot=Path.Combine(root,"locked-errors");
Directory.CreateDirectory(lockedRoot);
await File.WriteAllTextAsync(Path.Combine(lockedRoot,"readable.txt"),"LockedTestNeedle");
var locks=new List<FileStream>();
try {
 for(int i=0;i<5;i++) locks.Add(new FileStream(Path.Combine(lockedRoot,"locked-"+i+".txt"),FileMode.Create,FileAccess.ReadWrite,FileShare.None));
 result=await FileSearch.SearchAsync(lockedRoot,"LockedTestNeedle",options with {Mode=SearchMode.Contents},null,CancellationToken.None);
 Check(result.FailedFiles==5 && result.Results.Count==1,"Five locked files count as five failures while readable matches are preserved; actual="+result.FailedFiles);
} finally { foreach(var stream in locks) stream.Dispose(); }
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
