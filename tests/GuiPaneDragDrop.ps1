using namespace System.Windows.Automation

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class DirTrailTestDragInput
{
    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

    public static void Control(bool down) => keybd_event(0xA2, 0, down ? 0u : 2u, UIntPtr.Zero);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    public static bool InputBusy() =>
        GetAsyncKeyState(1) < 0 || GetAsyncKeyState(0x10) < 0 ||
        GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0;
}
'@

function Invoke-PaneCopyDrag([AutomationElement]$SourceRow, [AutomationElement]$TargetRow) {
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle -or
        [DirTrailTestDragInput]::InputBusy()) {
        throw 'Blocked: DirTrail must be in the foreground and the mouse and modifiers must be released.'
    }
    Select-Row $SourceRow
    $sourceId = $SourceRow.Current.AutomationId
    $targetId = $TargetRow.Current.AutomationId
    if ($sourceId -cnotmatch '^Pane\.Left\.FileItem\.[A-F0-9]{64}$' -or
        $targetId -cnotmatch '^Pane\.Right\.FileItem\.[A-F0-9]{64}$') {
        throw 'Blocked: stable WinApp drag endpoints were not found.'
    }
    Write-Step "Starting WinApp Ctrl+drag from $sourceId to $targetId."
    # WinApp CLI 0.8.0 drag has no --modifiers option.
    try {
        [DirTrailTestDragInput]::Control($true)
        [void](Invoke-WinAppWindow @('drag', $sourceId, $targetId, '--dwell-ms', '350', '--json'))
    } finally { [DirTrailTestDragInput]::Control($false) }
}
