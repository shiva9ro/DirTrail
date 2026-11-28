$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/SignaturePropertyFilter.cs') -Raw
$source = $source.Replace('namespace DirTrail.Services;', 'namespace DirTrail.Services {') + "`n}"
$checks = @"
namespace DirTrail.Services {
internal static class AppLog { internal static void Write(string category, string message, Exception? error = null) {} }
public static class SignatureFilterChecks {
 public static void Run() {
  foreach (string title in new[] { "Digital Signatures", "デジタル署名", " digital signatures " })
   if(!SignaturePropertyFilter.IsSignatureTitle(title)) throw new Exception("Known title rejected");
  foreach (string title in new[] { "全般", "セキュリティ", "詳細", "Security", "Digital Signature Settings", "", "Signatures numériques" })
   if(SignaturePropertyFilter.IsSignatureTitle(title)) throw new Exception("Unrelated title matched");
  if(!SignaturePropertyFilter.MatchesProxy(true,true,"#32770","StubWindow32",false,true)) throw new Exception("New proxy-owned sheet rejected");
  for(int test=0;test<6;test++) {
   if(SignaturePropertyFilter.MatchesProxy(test!=0,test!=1,test==2?"Other":"#32770",test==3?"Other":"StubWindow32",test==4,test!=5))
    throw new Exception("Unrelated/old/expired proxy sheet accepted");
  }
  var flags=System.Reflection.BindingFlags.NonPublic;
  var type=typeof(SignaturePropertyFilter);
  int tabSize=Marshal.SizeOf(type.GetNestedType("TabItem",flags)!);
  int msgSize=Marshal.SizeOf(type.GetNestedType("Message",flags)!);
  if(tabSize!=(IntPtr.Size==8?40:28) || msgSize!=(IntPtr.Size==8?48:32)) throw new Exception("Invalid native layout");
  Console.WriteLine("PASS: proxy matching/exclusions, native declarations compile, ja/en matching, unrelated/unknown titles retained, TCITEM and MSG layout. No hooks or windows created.");
 }
}
}
"@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
[DirTrail.Services.SignatureFilterChecks]::Run()
