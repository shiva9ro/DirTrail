$ErrorActionPreference = 'Stop'
$monitor = Get-Content "$PSScriptRoot/../Services/SessionEndMonitor.cs" -Raw
$monitor = $monitor.Replace('namespace DirTrail.Services;', 'namespace DirTrail.Services {') + "}"
$window = Get-Content "$PSScriptRoot/../MainWindow.Background.cs" -Raw
$start = $window.IndexOf('    private void OnSessionEnd(')
$end = $window.IndexOf('    private async System.Threading.Tasks.Task<bool> ConfirmExitAsync()', $start)
if ($start -lt 0 -or $end -lt 0) { throw 'Session handler missing' }
$handler = $window.Substring($start, $end-$start)
$checks = @"
namespace DirTrail.Services {
 internal static class AppLog { internal static void Write(string a,string b,System.Exception? e=null) {} }
}
namespace Microsoft.UI.Xaml {
 public class Application {
  public static Application Current = new();
  public int Exits;
  public void Exit() { Exits++; }
 }
}
namespace DirTrail {
 using System;
 using System.Threading.Tasks;
 using DirTrail.Services;
 public class SessionChecks {
  bool _background, _endingSession, _forceExit, _allowClose, _closing;
  Task _lastSave = new TaskCompletionSource().Task;
  int saves, placements, takeoverDisposals;
  void SaveSession() { saves++; }
  void SaveWindowPlacement() { placements++; }
  void DisposeExplorerTakeover() { takeoverDisposals++; }
$handler
  public static void Run() {
   foreach(bool background in new[]{false,true}) {
    var window = new SessionChecks { _background=background };
    int before = Microsoft.UI.Xaml.Application.Current.Exits;
    if(SessionEndMonitor.Dispatch(0x10,IntPtr.Zero,IntPtr.Zero,window.OnSessionEnd,out _))
     throw new Exception("Normal close intercepted");
    if(!SessionEndMonitor.Dispatch(0x11,IntPtr.Zero,new IntPtr(1),window.OnSessionEnd,out var result) || result!=new IntPtr(1))
     throw new Exception("Query did not consent");
    if(!window._endingSession || window._closing || window.takeoverDisposals!=0 || Microsoft.UI.Xaml.Application.Current.Exits!=before)
     throw new Exception("Exited before confirmation");
    SessionEndMonitor.Dispatch(0x16,IntPtr.Zero,new IntPtr(1),window.OnSessionEnd,out _);
    if(window._endingSession || window._forceExit || window.takeoverDisposals!=0) throw new Exception("Cancellation did not restore state");
    SessionEndMonitor.Dispatch(0x11,IntPtr.Zero,new IntPtr(1),window.OnSessionEnd,out _);
    SessionEndMonitor.Dispatch(0x16,new IntPtr(1),new IntPtr(1),window.OnSessionEnd,out result);
    if(result!=IntPtr.Zero || !window._closing || !window._allowClose || !window._forceExit ||
       window.takeoverDisposals!=1 || Microsoft.UI.Xaml.Application.Current.Exits!=before+1)
      throw new Exception("Confirmed update did not exit");
    if(window.saves!=2 || window.placements!=(background?0:2)) throw new Exception("Snapshot policy");
   }
   Console.WriteLine("PASS: normal close ignored; query/cancel/confirmed update; visible/background; takeover disposed only at confirmed exit; pending save does not block exit. No HWND or session changes.");
  }
 }
}
"@
Add-Type -TypeDefinition ("#nullable enable" + [Environment]::NewLine + $monitor + $checks)
[DirTrail.SessionChecks]::Run()
