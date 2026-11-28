$ErrorActionPreference = 'Stop'
$source = Get-Content "$PSScriptRoot/../Services/ExplorerFavorites.cs" -Raw
$source = 'namespace DirTrail.Services {' + $source.Replace('namespace DirTrail.Services;','') + '}'
$checks = @'
namespace DirTrail.Services {
internal static class OleStaWork { public static System.Threading.Tasks.Task<T> RunAsync<T>(System.Func<T> work) => System.Threading.Tasks.Task.FromResult(work()); }
internal static class AppLog { public static void Write(string c,string m,System.Exception? e=null) {} }
public static class FavoriteChecks {
 public static void Run() {
  var pinned=new System.Collections.Generic.List<string>{@"C:\existing"};
  int invokes=0;
  void Pin(string p) { invokes++; if(p.EndsWith("bad")) throw new System.IO.IOException("simulated"); pinned.Add(p); }
  var result=ExplorerFavorites.AddCore(new[]{@"C:\existing",@"c:\EXISTING\",@"C:\new",@"C:\bad"},()=>pinned.ToArray(),Pin);
  if(result.Added!=1 || result.Existing!=1 || result.Failed.Length!=1 || invokes!=2 || pinned.Count!=2)
    throw new System.Exception("Duplicate prevention or failure isolation failed");
  result=ExplorerFavorites.AddCore(new[]{@"C:\existing",@"C:\new"},()=>pinned.ToArray(),Pin);
  if(result.Existing!=2 || invokes!=2) throw new System.Exception("Repeated add invoked toggle verb");
  result=ExplorerFavorites.AddCore(new[]{@"C:\absent"},()=>pinned.ToArray(),_=>{});
  if(result.Added!=0 || result.Failed.Length!=1) throw new System.Exception("Unconfirmed pin reported success");
  System.Console.WriteLine("PASS: duplicate/repeated add prevention, existing pins retained, failure isolation and post-verification.");
 }
}
}
'@
Add-Type -TypeDefinition ("#nullable enable`n"+$source+$checks)
[DirTrail.Services.FavoriteChecks]::Run()
