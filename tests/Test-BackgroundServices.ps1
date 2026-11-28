$ErrorActionPreference = 'Stop'
# Compile the actual tray interop without creating an icon/window.
$tray = Get-Content (Join-Path $PSScriptRoot '../Services/TrayIcon.cs') -Raw
$tray = $tray.Replace('namespace DirTrail.Services;', 'namespace DirTrail.Services {') + "`n}"
$catalog = Get-Content (Join-Path $PSScriptRoot '../Services/ExplorerCommands.cs') -Raw
$start = $catalog.IndexOf('    private static Task<ExplorerCommandRegistration[]>? _catalog;')
$end = $catalog.IndexOf('    private static Task<ExplorerCommandRegistration[]> ScanCatalogAsync()')
$catalog = $catalog.Substring($start, $end-$start).Replace('Environment.TickCount64','Now')
$checks = @"
namespace DirTrail.Services {
internal static class AppLog { internal static void Write(string a,string b,System.Exception e) {} }
internal static class UiText { internal static string Get(string key) => key; }
internal sealed record ExplorerCommandRegistration();
public static class BackgroundChecks {
$catalog
private static long Now;
private static int scans;
private static System.Threading.Tasks.TaskCompletionSource<ExplorerCommandRegistration[]> next = new();
private static System.Threading.Tasks.Task<ExplorerCommandRegistration[]> ScanCatalogAsync() { scans++; return next.Task; }
public static async System.Threading.Tasks.Task Run() {
 var a=CatalogAsync(); var b=CatalogAsync();
 if(!object.ReferenceEquals(a,b) || scans!=1) throw new System.Exception("Concurrent scan duplicated");
 next.SetResult(System.Array.Empty<ExplorerCommandRegistration>()); await a;
 Now=29999; if(!object.ReferenceEquals(a,CatalogAsync()))throw new System.Exception("Cache expired early");
 next=new(); Now=30000; var c=CatalogAsync(); if(object.ReferenceEquals(a,c)||scans!=2)throw new System.Exception("Cache did not refresh");
 next.SetException(new System.Exception("test")); try{await c;}catch{}
 next=new(); var d=CatalogAsync(); if(scans!=3)throw new System.Exception("Failed catalog not retried");
 next.SetResult(System.Array.Empty<ExplorerCommandRegistration>()); await d;
 var type=typeof(TrayIcon).GetNestedType("NotifyIconData",System.Reflection.BindingFlags.NonPublic)!;
 if(System.IntPtr.Size==8 && System.Runtime.InteropServices.Marshal.SizeOf(type)!=976)throw new System.Exception("Invalid NOTIFYICONDATA layout");
 System.Console.WriteLine("PASS: shared scan, 30s expiry, failed scan retry, tray interop compilation/layout");
}
}
}
"@
Add-Type -TypeDefinition ("#nullable enable`nusing System.Threading.Tasks;`n" + $tray + $checks)
[DirTrail.Services.BackgroundChecks]::Run().GetAwaiter().GetResult()
