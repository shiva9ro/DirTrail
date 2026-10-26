$ErrorActionPreference = 'Stop'
$source = (@('OfficeTextPreview.cs','SearchTools.cs') | ForEach-Object {
 'namespace DirTrail.Services {' + (Get-Content (Join-Path $PSScriptRoot "../Services/$_") -Raw).Replace('namespace DirTrail.Services;', '') + '}'
}) -join "`n"
$checks = @'
namespace DirTrail.Services {
public static class OfficePreviewChecks {
 public static async System.Threading.Tasks.Task Run() {
  string input = "見出し\r\n\r\n段落\nA\tB\n";
  var result = await OfficeTextPreview.ReadLimitedAsync(new System.IO.StringReader(input),100,System.Threading.CancellationToken.None);
  if(result.Text != input || result.Truncated) throw new System.Exception("Line breaks or tabs changed");
  var exact = await OfficeTextPreview.ReadLimitedAsync(new System.IO.StringReader("12345"),5,System.Threading.CancellationToken.None);
  if(exact.Truncated || exact.Text != "12345") throw new System.Exception("Exact boundary");
  var longer = await OfficeTextPreview.ReadLimitedAsync(new System.IO.StringReader("123456"),5,System.Threading.CancellationToken.None);
  if(!longer.Truncated || longer.Text != "12345") throw new System.Exception("Truncation");
  var unicode = await OfficeTextPreview.ReadLimitedAsync(new System.IO.StringReader("a\U0001F600b"),2,System.Threading.CancellationToken.None);
  if(!unicode.Truncated || unicode.Text != "a") throw new System.Exception("Surrogate split");
  var empty = await OfficeTextPreview.ReadLimitedAsync(new System.IO.StringReader(""),100,System.Threading.CancellationToken.None);
  if(empty.Text.Length != 0 || empty.Truncated) throw new System.Exception("Empty document");
  System.Console.WriteLine("PASS: line breaks, tabs, exact limit, truncation, Unicode and empty text");
 }
}
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
[DirTrail.Services.OfficePreviewChecks]::Run().GetAwaiter().GetResult()
