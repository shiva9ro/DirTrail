param(
    [string]$RuntimeIdentifier,
    [switch]$BuildOnly,
    [string]$NuGetSource,
    [string]$BenchmarkRoot,
    [ValidateSet('Legacy','Names','Contents')][string]$SpeedMode = 'Legacy',
    [string]$SpeedResults,
    [string]$ExpectedHitsFile,
    [switch]$CompareSearchAllocation,
    [switch]$FixedRipgrep4,
    [string]$Query = 'DIRTRAIL_BENCH_TARGET_2026',
    [ValidateRange(1, 100)][int]$Repeats = 3,
    [string]$BaselineRef,
    [string]$Office = "$env:USERPROFILE/.cargo/bin/office-oxide.exe",
    [string]$Pdf = 'C:/Program Files/poppler-24.08.0/Library/bin/pdftotext.exe',
    [string]$WorkRoot = ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads/DirTrail-TestResults'))
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot/..").Path
$files = 'Services/FileSearch.cs','Services/FileSearch.Coordinator.cs','Services/SearchProcess.cs','Services/SearchTools.cs','Models/FileItem.cs'
if (!$BaselineRef) { $files += 'Services/PdfSearchWorkers.cs','Services/PdfSearchProtocol.cs' }
if ($BaselineRef -and !$BenchmarkRoot) { throw '-BaselineRef requires -BenchmarkRoot' }
if ($SpeedMode -ne 'Legacy' -and (!$BenchmarkRoot -or !$SpeedResults -or !$ExpectedHitsFile -or $BaselineRef -or $CompareSearchAllocation -or $FixedRipgrep4)) {
    throw 'SpeedMode requires BenchmarkRoot, SpeedResults and ExpectedHitsFile, and the current default engine.'
}
if ($CompareSearchAllocation -and (!$BenchmarkRoot -or $BaselineRef)) {
    throw '-CompareSearchAllocation requires -BenchmarkRoot and the current implementation.'
}
if ($FixedRipgrep4 -and (!$BenchmarkRoot -or $BaselineRef -or $CompareSearchAllocation)) {
    throw '-FixedRipgrep4 requires -BenchmarkRoot and cannot be combined with -BaselineRef or -CompareSearchAllocation.'
}
if ($BenchmarkRoot) {
    $benchmarkPath = (Resolve-Path -LiteralPath $BenchmarkRoot).ProviderPath
    if (![IO.Path]::IsPathFullyQualified($benchmarkPath) -or ![IO.Directory]::Exists($benchmarkPath)) {
        throw "BenchmarkRoot must resolve to a file system directory: $BenchmarkRoot"
    }
}
if (!$BaselineRef) {
    $files += 'Services/NetworkLocation.cs'
} elseif (& git -C $repo ls-tree --name-only $BaselineRef -- Services/NetworkLocation.cs) {
    $files += 'Services/NetworkLocation.cs'
}
$source = ($files | ForEach-Object {
    if ($BaselineRef) {
        $s = (& git -C $repo show "${BaselineRef}:$_") -join "`n"
        if ($LASTEXITCODE -ne 0) { throw "Could not read $_ from $BaselineRef" }
    } else { $s = Get-Content -LiteralPath (Join-Path $repo $_) -Raw }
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
internal static class AppLog {
 public static bool DetailedLogging { get; set; }
 public static bool Benchmark;
 public static string? LastBenchmark;
 public static int TimingRecords;
 public static void Write(string category, string message) {
  if (category=="search-benchmark") LastBenchmark=message;
  if (category=="search-timing") System.Threading.Interlocked.Increment(ref TimingRecords);
  if(Benchmark && (category=="search-benchmark" || category=="search-timing" ||
    (category=="search" && message.StartsWith("completed ")))) Console.WriteLine(message);
 }
}
public static class FullTextChecks {
static void Check(bool condition,string message) { if(!condition) throw new Exception(message); }
public static Task Main(string[] args) {
#if LEGACY
 return Bench(args);
#else
 return args[0]=="speed" ? Speed(args) : args[0]=="bench" ? Bench(args) : Run(args[1],args[2],args[3]);
#endif
}
#if !LEGACY
static async Task Speed(string[] args) {
 string root=args[1], query=args[2], mode=args[4], resultFile=args[5];
 var expected=File.ReadAllLines(args[6]).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
 var options=new SearchOptions { Mode=mode=="Names" ? SearchMode.Names : SearchMode.Contents, Target=SearchTarget.Files, MaxResults=1000 };
 var rows=new List<object>();
 for(int i=0;i<=int.Parse(args[3]);i++) {
  SearchReport? report=null;
  var metrics=await global::BenchSample.Measure(async ()=> {
   using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(5));
   report=await FileSearch.SearchAsync(root,query,options,null,stop.Token);
   stop.Token.ThrowIfCancellationRequested();
  });
  var actual=report!.Results.Select(row=>Path.GetRelativePath(root,row.Path)).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
  bool pass=expected.SequenceEqual(actual,StringComparer.OrdinalIgnoreCase) && report.FailedFiles==0 && report.SkippedDirectories==0 && !report.Limited && report.MissingTools.Length==0;
  rows.Add(new { Mode=mode, Repetition=i, Warmup=i==0, Metrics=metrics, Hits=actual.Length, ExpectedHits=expected.Length,
   report.FilesFound, report.ScannedFiles, report.TextCandidates, report.DocumentCandidates, report.FailedFiles, report.SkippedDirectories,
   report.Limited, report.MissingTools, report.Warning, Status=pass?"PASS":"FAIL",
   Missing=expected.Except(actual,StringComparer.OrdinalIgnoreCase).ToArray(), Unexpected=actual.Except(expected,StringComparer.OrdinalIgnoreCase).ToArray() });
  File.WriteAllText(resultFile,System.Text.Json.JsonSerializer.Serialize(rows,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
  Console.WriteLine($"{mode} repetition={i} elapsedMs={metrics.ElapsedMs:F1} hits={actual.Length} expected={expected.Length} status={(pass?"PASS":"FAIL")}");
  Check(pass,"Search inventory mismatch or incomplete search: "+resultFile);
 }
}
#endif
static async Task Bench(string[] args) {
 AppLog.Benchmark=true;
 AppLog.DetailedLogging=true;
 string root=args[1], query=args[2];
 var options=new SearchOptions { Mode=SearchMode.Contents, MaxResults=10000,
#if LEGACY
 Parallelism=8, EnumerationParallelism=4, Office=args[4], Pdf=args[5]
#endif
 };
#if !LEGACY
 if(args.Length>7 && args[7]=="pdf-only") options=options with { Extensions="pdf" };
 bool fixedRipgrep4=args.Length>6 && args[6]=="fixed-rg4";
 if(fixedRipgrep4 || (args.Length>6 && args[6]=="compare-allocation")) {
  options=options with { EnumerationParallelism=3 };
  string? expectedHash=null;
  for(int i=0;i<int.Parse(args[3]);i++) {
   foreach(int threads in fixedRipgrep4 ? new[]{4} : i%2==0 ? new[]{4,8} : new[]{8,4}) {
    var sw=System.Diagnostics.Stopwatch.StartNew();
    var report=await FileSearch.SearchAsync(root,query,options with { RipgrepThreads=threads },null,CancellationToken.None);
    sw.Stop();
    var paths=report.Results.Select(row=>Path.GetRelativePath(root,row.Path)).OrderBy(path=>path,StringComparer.Ordinal);
    string hitHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",paths))));
    Console.WriteLine($"benchmark repetition={i+1} rgThreads={threads} elapsedMs={sw.ElapsedMilliseconds} hits={report.Results.Count} hitHash={hitHash} failed={report.FailedFiles}");
    Check(report.MissingTools.Length==0,report.Warning);
    Check(report.FailedFiles==0 && report.SkippedDirectories==0 && !report.Limited,"Comparison requires a complete search");
    expectedHash ??= hitHash;
    Check(expectedHash==hitHash,"Search results changed between runs");
   }
  }
  return;
 }
#endif
 for(int i=0;i<int.Parse(args[3]);i++) {
  foreach(string extensions in new[]{"docx;xlsx;pptx;pdf","docx;xlsx;pptx","pdf"}) {
   Console.WriteLine($"benchmark repetition={i+1} extensions={extensions}");
   var sw=System.Diagnostics.Stopwatch.StartNew();
   var report=await FileSearch.SearchAsync(root,query,options with {Extensions=extensions},null,CancellationToken.None);
   sw.Stop();
   var paths=report.Results.Select(row=>Path.GetRelativePath(root,row.Path)).OrderBy(path=>path,StringComparer.Ordinal);
   string hitHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",paths))));
   Console.WriteLine($"benchmark elapsedMs={sw.ElapsedMilliseconds} hits={report.Results.Count} hitHash={hitHash} failed={report.FailedFiles}");
   Check(report.FailedFiles==0,report.Warning);
  }
 }
}
#if !LEGACY
public static async Task Run(string root,string rg,string pwsh) {
Directory.CreateDirectory(root);
Directory.CreateDirectory(Path.Combine(root,"日本語 folder"));
await File.WriteAllTextAsync(Path.Combine(root,"日本語 folder","literal [1].csv"),"needle.* 日本語\nvalue");
await File.WriteAllTextAsync(Path.Combine(root,"literal.txt"),"needle.* needle.*");
await File.WriteAllTextAsync(Path.Combine(root,".hidden"),"needle.*");
await File.WriteAllTextAsync(Path.Combine(root,".gitignore"),"literal.txt");
var options = new SearchOptions { Mode=SearchMode.Both,Ripgrep=rg,Parallelism=2 };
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
 var pdfOptions=options with {Mode=SearchMode.Contents,Extensions="pdf"};
 result=await FileSearch.SearchAsync(fixture,"DirTrailNeedle",pdfOptions with {MaxResults=1},null,CancellationToken.None);
 Check(result.Limited && result.Results.Count==1,"PDF worker stops at result limit");
 var concurrent=await Task.WhenAll(
  FileSearch.SearchAsync(fixture,"DirTrailNeedle",pdfOptions,null,CancellationToken.None),
  FileSearch.SearchAsync(fixture,"日本語",options with {Mode=SearchMode.Contents,Extensions="docx;xlsx;xlsm"},null,CancellationToken.None));
 Check(concurrent[0].Results.Count==1 && concurrent[1].Results.Count==3 &&
       concurrent.All(report=>report.FailedFiles==0),"Concurrent Office/PDF searches after worker cancellation");
 await File.WriteAllTextAsync(Path.Combine(fixture,"broken.pdf"),"not PDF");
 result=await FileSearch.SearchAsync(fixture,"DirTrailNeedle",options with {Mode=SearchMode.Contents},null,CancellationToken.None);
 Check(result.Results.Count==4 && result.FailedFiles==1,"Extraction failure isolation");
 string lockedOffice=Path.Combine(fixture,"locked.xlsx");
 string lockedPdf=Path.Combine(fixture,"locked.pdf");
 File.Copy(Path.Combine(fixture,"test.xlsx"),lockedOffice);
 File.Copy(Path.Combine(fixture,"test.pdf"),lockedPdf);
 using var officeLock=File.Open(lockedOffice,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
 using var pdfLock=File.Open(lockedPdf,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
 var noHits=await FileSearch.SearchAsync(fixture,"not-in-the-documents",options with {Mode=SearchMode.Contents},null,CancellationToken.None);
 Check(noHits.Results.Count==0 && noHits.FailedFiles==3,"Locked Office/PDF fail independently during a no-hit search");
}
string bulk = Path.Combine(root,"bulk-text");
Directory.CreateDirectory(bulk);
for (int i=0;i<120;i++) await File.WriteAllTextAsync(Path.Combine(bulk,"item-"+i+".txt"),"BatchNeedle");
await File.WriteAllTextAsync(Path.Combine(bulk,"bad.pdf"),"not PDF");
SearchProgress? lastProgress=null;
result=await FileSearch.SearchAsync(bulk,"BatchNeedle",options with {Mode=SearchMode.Contents,EnumerationParallelism=4},null,CancellationToken.None,p=>lastProgress=p);
Check(AppLog.LastBenchmark is null && AppLog.TimingRecords==0,"Default search emits no benchmark or stage timings");
AppLog.DetailedLogging=true;
foreach (int budget in new[]{1,4,8}) {
 var mixed=await FileSearch.SearchAsync(bulk,"BatchNeedle",options with {Mode=SearchMode.Contents,Parallelism=budget},null,CancellationToken.None);
 Check(mixed.Results.Count==120 && mixed.FailedFiles==1,"Mixed search completes within the configured worker budget");
 using var metrics=System.Text.Json.JsonDocument.Parse(AppLog.LastBenchmark!);
 var summary=metrics.RootElement;
 Check(summary.GetProperty("contentParallelism").GetInt32()==budget &&
       summary.GetProperty("phase1PeakWorkers").GetInt32()<=budget &&
       summary.GetProperty("rgThreads").GetInt32()==Math.Clamp(4,1,Math.Max(1,budget-1)) &&
       summary.GetProperty("initialPhase1Slots").GetInt32()==(budget==1 ? 1 : budget-Math.Min(4,budget-1)) &&
       summary.GetProperty("rgExitCode").GetInt32()==0,
       "Discovery and document work stays within the requested budget");
}
var standard=await FileSearch.SearchAsync(bulk,"BatchNeedle",new SearchOptions {Mode=SearchMode.Contents,Ripgrep=rg},null,CancellationToken.None);
Check(standard.Results.Count==120 && standard.FailedFiles==1,"Standard search completes all mixed work");
using (var metrics=System.Text.Json.JsonDocument.Parse(AppLog.LastBenchmark!)) {
 var summary=metrics.RootElement;
 Check(summary.GetProperty("enumerationParallelism").GetInt32()==7 &&
       summary.GetProperty("initialPhase1Slots").GetInt32()==8 &&
       summary.GetProperty("contentParallelism").GetInt32()==12 && summary.GetProperty("rgThreads").GetInt32()==4 &&
       summary.GetProperty("phase1PeakWorkers").GetInt32()<=12 && summary.GetProperty("pdfProcesses").GetInt32()==6 &&
       summary.GetProperty("pdfLanes").GetInt32()==2,"Standard starts with 8 shared slots and can expand to 12");
}
string dense = Path.Combine(root,"dense-pdfs");
Directory.CreateDirectory(dense);
for(int i=0;i<270;i++) File.Copy(Path.Combine(root,"documents","test.pdf"),Path.Combine(dense,"item-"+i+".pdf"));
await File.WriteAllTextAsync(Path.Combine(dense,"result.txt"),"DirTrailNeedle");
var denseOptions = options with {Mode=SearchMode.Contents,Parallelism=1};
var published=new List<SearchResult>();
var denseReport=await FileSearch.SearchAsync(dense,"DirTrailNeedle",denseOptions,published.AddRange,CancellationToken.None);
Check(denseReport.Results.Count==271 && denseReport.FailedFiles==0 && published.Count==271,
      "A full bounded queue drains with one slot and publishes all results");
using (var metrics=System.Text.Json.JsonDocument.Parse(AppLog.LastBenchmark!)) {
 var summary=metrics.RootElement;
 Check(summary.GetProperty("stages").GetProperty("pdfWorkerStart").GetProperty("lastEndMs").GetDouble()
       < summary.GetProperty("enumerationEndMs").GetDouble(),"PDF work starts before file discovery ends");
 Check(summary.GetProperty("phase1EndMs").GetInt64()>=0 &&
       summary.GetProperty("phase2StartMs").GetInt64()>=summary.GetProperty("phase1EndMs").GetInt64(),
       "With one slot rg starts after document work ends");
}
var capped=await FileSearch.SearchAsync(dense,"DirTrailNeedle",denseOptions with {MaxResults=1},null,CancellationToken.None);
Check(capped.Limited && capped.Results.Count==1,"Result limit stops concurrent stages");
using (var cancel = new CancellationTokenSource()) {
 try {
  await FileSearch.SearchAsync(dense,"DirTrailNeedle",denseOptions,batch=>cancel.Cancel(),cancel.Token);
  throw new Exception("Concurrent search ignored cancellation");
 } catch (OperationCanceledException) { }
}
var firstPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
using (var release = new ManualResetEventSlim()) {
 var first=FileSearch.SearchAsync(dense,"DirTrailNeedle",denseOptions,batch=>{
  if(firstPublished.TrySetResult()) Check(release.Wait(TimeSpan.FromSeconds(10)),"Timed out waiting to release first search");
 },CancellationToken.None);
 try {
  await firstPublished.Task.WaitAsync(TimeSpan.FromSeconds(10));
  using var queuedCancel = new CancellationTokenSource(200);
  bool secondPublished=false;
  try {
   await FileSearch.SearchAsync(bulk,"BatchNeedle",options,batch=>secondPublished=true,queuedCancel.Token);
   throw new Exception("Queued search ran before the active search ended");
  } catch (OperationCanceledException) { }
  Check(!secondPublished,"Cancelled queued search published results");
 } finally { release.Set(); }
 Check((await first).Results.Count==271,"Active search completes after queued cancellation");
}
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
using(var cancel=new CancellationTokenSource(1000)) {
 bool exited=false;
 try { await SearchProcess.MatchAsync(pwsh,sleep,"x",true,true,0,cancel.Token,exited: _=>exited=true); throw new Exception("Unlimited directory search ignored cancellation"); }
 catch(OperationCanceledException) { }
 Check(exited,"Budget is retained until the cancelled child process exits");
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
#endif
}
}
"@
$work = Join-Path $WorkRoot ('DirTrail-TestRun-FullTextSearch-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$worker = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot '../PdfWorker/DirTrail.PdfWorker.csproj'))
$references = if ($BaselineRef) {
    '<PropertyGroup><DefineConstants>LEGACY</DefineConstants></PropertyGroup>'
} else {
    "<ItemGroup><ProjectReference Include=`"$worker`" /><PackageReference Include=`"OfficeOxide`" Version=`"0.1.15`" /></ItemGroup>"
}
$project = Join-Path $work 'FullTextChecks.csproj'
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup>
  $references
</Project>
"@ | Set-Content -LiteralPath $project
Set-Content -LiteralPath (Join-Path $work 'FullTextChecks.cs') -Value ($source + "`n" + $checks)
if (!$BaselineRef) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'DirTrail.CopyBench/BenchSample.cs') -Destination $work }
$build = @('build', $project, '-c', 'Release', '-p:NuGetAudit=false', '-o', (Join-Path $work 'output'))
if ($RuntimeIdentifier) { $build += @('-r', $RuntimeIdentifier) }
if ($NuGetSource) { $build += @('--source', $NuGetSource) }
& dotnet @build
if ($LASTEXITCODE -ne 0) { throw "Search test build failed ($LASTEXITCODE)" }
$runner = Join-Path $work 'output/FullTextChecks.exe'
if ($BuildOnly) { return $runner }
if ($SpeedMode -ne 'Legacy') {
    & $runner speed $benchmarkPath $Query $Repeats $SpeedMode ([IO.Path]::GetFullPath($SpeedResults)) (Resolve-Path -LiteralPath $ExpectedHitsFile).ProviderPath
} elseif ($BenchmarkRoot) {
    $benchmarkArgs = @('bench', $benchmarkPath, $Query, $Repeats, $Office, $Pdf)
    if ($CompareSearchAllocation) { $benchmarkArgs += 'compare-allocation' }
    if ($FixedRipgrep4) { $benchmarkArgs += 'fixed-rg4' }
    & $runner @benchmarkArgs
} else {
    $root = Join-Path $work 'fixtures'
    $python = Get-Command python.exe -ErrorAction Stop
    & $python.Source "$PSScriptRoot/New-SearchFixtures.py" $root
    if ($LASTEXITCODE -ne 0) { throw 'Fixture generation failed' }
    & $runner check $root (Get-Command rg.exe).Source (Get-Command pwsh.exe).Source
}
if ($LASTEXITCODE -ne 0) { throw "Search checks failed ($LASTEXITCODE)" }
"Test files retained: $work"
