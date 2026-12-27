using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Xaml;
using DirTrail.Services;

namespace DirTrail;

public sealed partial class MainWindow
{
    private readonly Queue<ExternalOpenRequest> _externalFolders = new();
    private readonly Dictionary<Guid, ExternalOpenRequest> _earlySelections = new();
    private DispatcherTimer? _externalOpenTimer;
    private bool _externalOpenRunning;
    private int _foregroundFallbackRunning;
    internal void QueueExternalOpen(string? path) => QueueExternalRequest(path is null ? null : new(path, null, []));
    internal void QueueExternalRequest(ExternalOpenRequest? request)
    {
        if (_closing) return;
        if (request is not null) _externalFolders.Enqueue(request);
        if (request?.SelectionUpdate != true) ShowForExternalActivation();
        if (_externalFolders.Count == 0) return;
        if (_externalOpenTimer is null)
        {
            _externalOpenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _externalOpenTimer.Tick += OpenExternalFolder_Tick;
            Closed += (_, _) => _externalOpenTimer.Stop();
        }
        _externalOpenTimer.Start();
    }
    private void ShowForExternalActivation()
    {
        bool wasBackground = _background;
        bool wasMinimized = AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter current &&
            current.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized;
        ResumeBackground();
        if (wasMinimized && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            presenter.Restore();
        AppWindow.Show();
        base.Activate();
        // AppInstance transfers foreground permission during redirection.
        // Request it immediately, before folder loading can wait on a network.
        IntPtr window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        bool requested = SetForegroundWindow(window);
        IntPtr foreground = GetForegroundWindow();
        AppLog.Write("activation", $"foreground background={wasBackground} minimized={wasMinimized} requested={requested} active={foreground == window}");
        if (foreground != window) RequestForegroundFallback(window, foreground);
    }

    // Shared by direct activation and both Explorer takeover paths. Only use the
    // input-queue fallback when the ordinary activation did not take effect.
    private void RequestForegroundFallback(IntPtr window, IntPtr observedForeground)
    {
        if (Interlocked.CompareExchange(ref _foregroundFallbackRunning, 1, 0) != 0) return;
        var clock = Stopwatch.StartNew();
        try
        {
            // A separate short-lived thread avoids waiting for window activation
            // messages on the UI thread itself. Never synthesize keyboard input.
            new Thread(() =>
            {
                try { TryForegroundFallback(window, observedForeground, clock); }
                catch (Exception ex) { AppLog.Write("activation", "foreground fallback failed", ex); }
                finally { Interlocked.Exchange(ref _foregroundFallbackRunning, 0); }
            }) { IsBackground = true, Name = "DirTrail foreground activation" }.Start();
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _foregroundFallbackRunning, 0);
            AppLog.Write("activation", "foreground fallback start failed", ex);
        }
    }

    private static void TryForegroundFallback(IntPtr window, IntPtr observedForeground, Stopwatch clock)
    {
        // Do not take focus away from another window the user switched to since
        // the request, or restore a window the user has since minimized or closed.
        if (GetForegroundWindow() != observedForeground || !IsWindowVisible(window) || IsIconic(window) ||
            GetWindowThreadProcessId(window, out uint targetPid) == 0 || targetPid != (uint)Environment.ProcessId)
        {
            AppLog.Write("activation", $"foreground fallback skipped active={GetForegroundWindow() == window} ms={clock.ElapsedMilliseconds}");
            return;
        }
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // Ensure the worker has a Win32 input queue.
        uint mine = GetCurrentThreadId();
        uint theirs = observedForeground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(observedForeground, out _);
        bool attached = false, raised = false, requested = false;
        int attachError = 0;
        try
        {
            if (theirs != 0 && theirs != mine)
            {
                attached = AttachThreadInput(mine, theirs, true);
                if (!attached) attachError = Marshal.GetLastWin32Error();
            }
            if (GetForegroundWindow() == observedForeground && IsWindowVisible(window) && !IsIconic(window))
            {
                raised = BringWindowToTop(window);
                requested = SetForegroundWindow(window);
            }
        }
        finally
        {
            if (attached && !AttachThreadInput(mine, theirs, false))
                AppLog.Write("activation", $"foreground fallback detach failed error={Marshal.GetLastWin32Error()}");
        }
        IntPtr actual = GetForegroundWindow();
        AppLog.Write("activation", $"foreground fallback attached={attached} attachError={attachError} raised={raised} requested={requested} active={actual == window} foreground=0x{actual.ToInt64():X} ms={clock.ElapsedMilliseconds}");
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool enable);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out ForegroundMessage message, IntPtr window, uint min, uint max, uint remove);
    [StructLayout(LayoutKind.Sequential)]
    private struct ForegroundMessage { public IntPtr Hwnd; public uint Id; public UIntPtr WParam; public IntPtr LParam; public uint Time; public int X, Y; public uint Private; }

    private async void OpenExternalFolder_Tick(object? sender, object e)
    {
        if (_closing) { _externalOpenTimer?.Stop(); return; }
        if (_externalOpenRunning || !_sessionReady || _dialogOpen || !ActivePane.CanAcceptExternalOpen) return;
        if (_externalFolders.Count == 0) { _externalOpenTimer?.Stop(); return; }
        _externalOpenRunning = true;
        var request = _externalFolders.Dequeue();
        string path = request.Path;
        var pane = ActivePane;
        try
        {
            AppLog.Write("activation", $"open-tab id={request.Id} pane={pane.Name} path={path} update={request.SelectionUpdate}");
            if (request.Id is not null &&
                (LeftPane.TryApplyExternalSelection(request) || RightPane.TryApplyExternalSelection(request))) return;
            if (request.SelectionUpdate)
            {
                if (request.Id is Guid pendingId)
                {
                    if (_earlySelections.Count >= 64) _earlySelections.Clear();
                    _earlySelections[pendingId] = request;
                }
                AppLog.Write("activation", $"selection arrived without matching tab id={request.Id}");
                return;
            }
            if (request.Id is Guid id && _earlySelections.Remove(id, out var early) &&
                string.Equals(early.Path, path, StringComparison.OrdinalIgnoreCase))
                request = request with { Selection = early.Selection };
            if (path == "--recycle") await pane.OpenRecycleBinAsync(request);
            else if (!await pane.OpenLocationTabAsync(path, external: request))
            {
                AppLog.Write("activation", $"open-tab deferred id={request.Id}");
                _externalFolders.Enqueue(request);
                return;
            }
            // Do not steal the foreground again after a slow folder load.
            if (GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(this))
                pane.FocusFileList();
        }
        catch (Exception ex) { AppLog.Write("activation", "open-tab failed", ex); ReportError(UiText.Get("FolderOpenFailed"), ex); }
        finally { _externalOpenRunning = false; }
    }
}
