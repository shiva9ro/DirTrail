using namespace System.Windows.Automation

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class DirTrailFullScreenTest
{
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int L,T,R,B; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rect Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out Rect rect, int size);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
    static int[] Values(Rect r) => new[] { r.L,r.T,r.R,r.B };
    public static int[][] Bounds(IntPtr window)
    {
        // Compare native physical pixels even on monitors with different DPI.
        IntPtr old = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try {
            if (!GetWindowRect(window, out Rect raw)) throw new InvalidOperationException("GetWindowRect failed.");
            var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromWindow(window, 2), ref monitor)) throw new InvalidOperationException("GetMonitorInfo failed.");
            if (DwmGetWindowAttribute(window, 9, out Rect visible, Marshal.SizeOf<Rect>()) != 0) visible = raw;
            return new[] { Values(raw), Values(visible), Values(monitor.Monitor) };
        }
        finally { if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }
}
'@

function Get-FullScreenSnapshot {
    $bounds = [DirTrailFullScreenTest]::Bounds($windowHandle)
    [pscustomobject]@{
        Window = $bounds[0]; Frame = $bounds[1]; Monitor = $bounds[2]
        Maximized = [DirTrailFullScreenTest]::IsZoomed($windowHandle)
    }
}

function Test-FullScreenBounds($Actual, $Expected) {
    for ($i=0; $i -lt 4; $i++) {
        if ([Math]::Abs($Actual[$i] - $Expected[$i]) -gt 2) { return $false }
    }
    return $true
}

function Wait-FullScreenWindow([string]$Stage, $Expected = $null) {
    try {
        $result = Wait-Step $Stage {
            $state = Get-FullScreenSnapshot
            if ($null -eq $Expected) {
                if (Test-FullScreenBounds $state.Frame $state.Monitor) { $state }
            } elseif ($state.Maximized -eq $Expected.Maximized -and (Test-FullScreenBounds $state.Window $Expected.Window)) {
                $state
            }
        } 5
        Write-Step "$Stage bounds: $($result | ConvertTo-Json -Compress)"
        return $result
    } catch {
        Write-Step "$Stage observed: $(Get-FullScreenSnapshot | ConvertTo-Json -Compress)"
        throw
    }
}

function Invoke-FullScreenMenu {
    [void](Invoke-WinAppWindow @('click','ViewCommand'))
    [void](Wait-Step 'Full screen menu item visible' {
        $item = Find-ShortcutElement ([ControlType]::MenuItem) @(Get-ShortcutNames 'FullScreen')
        if ($item -and $item.Current.AutomationId -eq 'View.FullScreen') { $item }
    } 5)
    [void](Invoke-WinAppWindow @('click','View.FullScreen'))
}

function Confirm-FullScreenContent {
    foreach ($id in 'ViewCommand','SidebarCommand','Sidebar.Places.Heading','Pane.Left.FileList','Pane.Right.FileList') {
        if (!(Get-Control $id)) { throw "Fullscreen lost visible control: $id" }
    }
}

function Confirm-FullScreen {
    $normal = Get-FullScreenSnapshot
    if ($normal.Maximized) { throw 'Fresh isolated profile unexpectedly started maximized.' }
    Send-Shortcut 'F11 from normal window' @(0x7A)
    $fullNormal = Wait-FullScreenWindow 'Normal to fullscreen'
    Confirm-FullScreenContent
    Invoke-FullScreenMenu
    $restored = Wait-FullScreenWindow 'Menu restored normal window' $normal

    [void][DirTrailFullScreenTest]::ShowWindow($windowHandle, 3)
    $maximized = Wait-Step 'Window maximized' {
        $state = Get-FullScreenSnapshot
        if ($state.Maximized) { $state }
    } 5
    Invoke-FullScreenMenu
    $fullMax = Wait-FullScreenWindow 'Maximized to fullscreen from menu'
    Confirm-FullScreenContent
    Send-Shortcut 'F11 from fullscreen' @(0x7A)
    $restoredMax = Wait-FullScreenWindow 'F11 restored maximized window' $maximized
    Send-Shortcut 'F11 before closing fullscreen' @(0x7A)
    [void](Wait-FullScreenWindow 'Fullscreen before exit')
    Stop-GuiRegressionApp
    $saved = (Get-Content -LiteralPath (Join-Path $profileDirectory 'settings.json') -Raw | ConvertFrom-Json).WindowPlacement
    if (!$saved -or !$saved.Maximized) { throw 'Fullscreen exit lost the previous maximized placement.' }
    Start-GuiRegressionApp
    $restarted = Wait-FullScreenWindow 'Restart restored maximized window, not fullscreen' $maximized
    [void][DirTrailFullScreenTest]::ShowWindow($windowHandle, 9)
    $restartedNormal = Wait-FullScreenWindow 'Unmaximize after restart restored original normal bounds' $normal
    Confirm-FullScreenContent
    Write-TestEvidence (Join-Path $workspace.Evidence 'fullscreen.json') @{
        Normal=$normal; FullNormal=$fullNormal; Restored=$restored; Maximized=$maximized
        FullMax=$fullMax; RestoredMax=$restoredMax; Saved=$saved; Restarted=$restarted; RestartedNormal=$restartedNormal
    }
}
