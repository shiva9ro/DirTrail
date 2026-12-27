#requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidateSet('Normal','Open','Save')][string]$Mode,
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][string]$InitialDirectory
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class DialogFixtureNative {
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,StringBuilder s,int n);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h,uint cmd);
 [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
 private delegate bool EnumWindow(IntPtr h,IntPtr state);
 [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread,EnumWindow callback,IntPtr state);
 [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
 public static IntPtr FindDialog(IntPtr owner){
    IntPtr found=IntPtr.Zero;
    EnumThreadWindows(GetCurrentThreadId(),(h,_)=>{
        var s=new StringBuilder(256);GetClassName(h,s,256);
        if(s.ToString()!="#32770"||GetWindow(h,4)!=owner||!IsWindowVisible(h))return true;
        found=h;return false;
    },IntPtr.Zero);
    return found;
 }
}
'@
function Publish-Ready([IntPtr]$Handle) {
    $path=Join-Path $Root 'ready.json'
    @{Pid=$PID; Handle=$Handle.ToInt64(); Mode=$Mode} | ConvertTo-Json | Set-Content "$path.tmp"
    [IO.File]::Move("$path.tmp",$path)
}
$form=[Windows.Forms.Form]::new()
$form.Text="DirTrail regression fixture $Mode"
$form.Width=420; $form.Height=180; $form.StartPosition='CenterScreen'
$form.KeyPreview=$true
$input=[Windows.Forms.TextBox]::new()
$input.Dock=[Windows.Forms.DockStyle]::Top
$form.Controls.Add($input)
$form.Add_KeyDown({
    param($sender,$e)
    if($e.Control -and $e.KeyCode -eq [Windows.Forms.Keys]::G){
        [IO.File]::WriteAllText((Join-Path $Root 'ctrl-g.received'),'Ctrl+G')
        $e.SuppressKeyPress=$true
    }
})
$timer=$null; $dialog=$null
try {
    $form.Show(); $form.Activate(); [void]$input.Focus()
    $activationRequested=[DialogFixtureNative]::SetForegroundWindow($form.Handle)
    @{Requested=$activationRequested; Target=$form.Handle.ToInt64()
        Foreground=[DialogFixtureNative]::GetForegroundWindow().ToInt64()
        Pid=$PID; Time=[datetimeoffset]::Now.ToString('o')} |
        ConvertTo-Json | Set-Content (Join-Path $Root 'host-activation.json')
    if($Mode -eq 'Normal'){
        Publish-Ready $form.Handle
        [Windows.Forms.Application]::Run($form)
    } else {
        if($Mode -eq 'Open'){ $dialog=[Windows.Forms.OpenFileDialog]::new() }
        else { $dialog=[Windows.Forms.SaveFileDialog]::new() }
        $dialog.Title="DirTrail regression fixture $Mode dialog"
        $dialog.InitialDirectory=$InitialDirectory
        $dialog.AutoUpgradeEnabled=$true
        $dialog.Filter='All files (*.*)|*.*'
        $dialog.FileName='fixture-name.txt'
        $timer=[Windows.Forms.Timer]::new(); $timer.Interval=50
        $timer.Add_Tick({
            if(Test-Path (Join-Path $Root 'ready.json')) { return }
            $fg=[DialogFixtureNative]::GetForegroundWindow(); [uint32]$owner=0
            [void][DialogFixtureNative]::GetWindowThreadProcessId($fg,[ref]$owner)
            $cls=[Text.StringBuilder]::new(256)
            [void][DialogFixtureNative]::GetClassName($fg,$cls,256)
            if($owner -eq $PID -and $cls.ToString() -eq '#32770'){Publish-Ready $fg; return}
            $h=[DialogFixtureNative]::FindDialog($form.Handle)
            if($h -ne [IntPtr]::Zero){Publish-Ready $h}
        })
        $timer.Start()
        $result=$dialog.ShowDialog($form)
        [IO.File]::WriteAllText((Join-Path $Root 'dialog-result.txt'),$result.ToString())
        if($result -ne [Windows.Forms.DialogResult]::Cancel){throw "Unexpected dialog result: $result"}
    }
} catch {
    $_ | Out-String | Set-Content (Join-Path $Root 'host-error.log')
    throw
} finally {
    if($timer){$timer.Stop();$timer.Dispose()}
    if($dialog){$dialog.Dispose()}
    $form.Close();$form.Dispose()
}
