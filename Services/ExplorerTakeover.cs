using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace DirTrail.Services;

// Observe new Explorer windows, not shell processes or existing Explorer tabs.
// The hook is installed and removed on the UI thread; COM work stays on an STA.
internal sealed class ExplorerTakeover : IDisposable
{
    private const uint Destroy = 0x8001, Show = 0x8002;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<bool> _canAccept;
    private readonly Func<ExternalOpenRequest, CancellationToken, Task<bool>> _transfer;
    private readonly Func<ExternalOpenRequest, bool> _isCommitted;
    private readonly WinEventProc _callback;
    private readonly HashSet<IntPtr> _seen = new();
    private IntPtr _hook;
    private Capture? _pending;
    private ExplorerEarlyTakeover? _earlyWatcher;
    private EarlyReceipt? _earlyPending;
    private readonly List<EarlyReceipt> _earlyReceipts = new();
    private bool _disposed;
    private static long _quietUntil;

    private sealed record Snapshot(string Path, string[] Selection);
    private sealed class EarlyReceipt(ExplorerEarlyRequest source, uint pid)
    {
        public ExplorerEarlyRequest Source { get; } = source;
        public uint Pid { get; } = pid;
        public ExternalOpenRequest Request { get; } = new(source.Path, Guid.NewGuid(), source.SelectedPath is { } path ? [path] : []);
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public CancellationTokenSource Cancellation { get; } = new();
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool LateWindowClaimed;
        public void Log(string message) => AppLog.Write("explorer-takeover",
            $"id={Request.Id} launcher={Pid} ms={Clock.ElapsedMilliseconds} early {message}");
    }

    private sealed class Capture(IntPtr hwnd, uint pid, EarlyReceipt[] earlyReceipts)
    {
        public IntPtr Hwnd { get; } = hwnd;
        public uint Pid { get; } = pid;
        public EarlyReceipt[] EarlyReceipts { get; } = earlyReceipts;
        public Guid Id { get; } = Guid.NewGuid();
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public CancellationTokenSource Cancellation { get; } = new(TimeSpan.FromSeconds(5));
        public bool Hidden;
        public CancellationTokenRegistration RestoreOnTimeout;
        public volatile bool Destroyed;
        public void Log(string message) => AppLog.Write("explorer-takeover",
            $"id={Id} hwnd=0x{Hwnd.ToInt64():X} pid={Pid} ms={Clock.ElapsedMilliseconds} {message}");
    }

    internal ExplorerTakeover(DispatcherQueue dispatcher, Func<bool> canAccept,
        Func<ExternalOpenRequest, CancellationToken, Task<bool>> transfer, Func<ExternalOpenRequest, bool> isCommitted)
    {
        _dispatcher = dispatcher; _canAccept = canAccept; _transfer = transfer; _isCommitted = isCommitted;
        _callback = OnEvent;
        _hook = SetWinEventHook(Destroy, Show, IntPtr.Zero, _callback, 0, 0, 2); // OUTOFCONTEXT | SKIPOWNPROCESS
        if (_hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        EnumWindows((hwnd, _) => { if (IsCabinet(hwnd)) _seen.Add(hwnd); return true; }, IntPtr.Zero);
        AppLog.Write("explorer-takeover", $"enabled baseline={_seen.Count}");
    }

    // The explicit Open in Explorer command must not immediately be intercepted.
    internal static void AllowExplicitExplorerLaunch() =>
        Interlocked.Exchange(ref _quietUntil, Environment.TickCount64 + 5000);

    internal static bool IsQuiet => Environment.TickCount64 < Interlocked.Read(ref _quietUntil);

    // Called on the UI thread. The existing window hook remains active regardless
    // of the optional early watcher setting.
    internal void SetEarlyEnabled(bool enabled)
    {
        if (_disposed) return;
        if (enabled) _earlyWatcher ??= new ExplorerEarlyTakeover(_dispatcher, AcceptEarly);
        else
        {
            _earlyWatcher?.Dispose();
            _earlyWatcher = null;
            CancelEarly();
        }
    }

    private void AcceptEarly(ExplorerEarlyTakeover.Candidate candidate)
    {
        if (_disposed || IsQuiet || _earlyWatcher is null || _pending is not null || _earlyPending is not null || !_canAccept())
        {
            if (AppLog.DetailedLogging) AppLog.Write("explorer-takeover",
                $"early diagnostic pid={candidate.Pid} stage=ui-reservation-rejected disposed={_disposed} quiet={IsQuiet} watcher={_earlyWatcher is not null} pending={_pending is not null} earlyPending={_earlyPending is not null} ageMs={candidate.AgeMs:F1} command={candidate.Request.Arguments}");
            return;
        }

        var receipt = new EarlyReceipt(candidate.Request, candidate.Pid);
        _earlyPending = receipt; // reserve UI acceptance before touching the launcher
        try
        {
            if (!candidate.TryTerminate(out string reason))
            {
                receipt.Log($"skipped reason={reason}");
                if (AppLog.DetailedLogging) receipt.Log($"diagnostic class=OleMainThreadWndClass stage=termination-rejected ageMs={candidate.AgeMs:F1} command={candidate.Request.Arguments}");
                _earlyPending = null;
                receipt.Cancellation.Dispose();
                return;
            }
        }
        catch
        {
            _earlyPending = null;
            receipt.Cancellation.Dispose();
            throw;
        }
        _earlyReceipts.RemoveAll(item => item.Clock.ElapsedMilliseconds > 5000);
        _earlyReceipts.Add(receipt);
        receipt.Log($"terminated accepted=True ageMs={candidate.AgeMs:F1} path={receipt.Request.Path} selection={receipt.Request.Selection.Length}");
        if (AppLog.DetailedLogging) receipt.Log($"diagnostic class=OleMainThreadWndClass stage=termination-accepted command={candidate.Request.Arguments}");
        _ = TransferEarlyAsync(receipt);
    }

    private async Task TransferEarlyAsync(EarlyReceipt receipt)
    {
        var token = receipt.Cancellation.Token;
        // Once a launcher is ended, fail open even if the UI dispatcher stalls.
        // Completion arbitrates the one permitted recovery and success paths.
        using var recovery = token.Register(() => RecoverEarly(receipt));
        receipt.Cancellation.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            if (await _transfer(receipt.Request, token).WaitAsync(token))
            {
                if (receipt.Completion.TrySetResult(true)) receipt.Log("committed");
            }
        }
        catch (OperationCanceledException) { receipt.Log("cancelled or timed out"); }
        catch (Exception ex) { AppLog.Write("explorer-takeover", $"id={receipt.Request.Id} early transfer failed", ex); }
        finally
        {
            RecoverEarly(receipt);
            if (ReferenceEquals(_earlyPending, receipt)) _earlyPending = null;
            recovery.Dispose();
            receipt.Cancellation.Dispose();
        }
    }

    private static void RecoverEarly(EarlyReceipt receipt)
    {
        if (!receipt.Completion.TrySetResult(false)) return;
        try
        {
            AllowExplicitExplorerLaunch();
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using var process = Process.Start(new ProcessStartInfo(exe, receipt.Source.Arguments) { UseShellExecute = false });
            receipt.Log($"fallback launched={process is not null}");
        }
        catch (Exception ex) { AppLog.Write("explorer-takeover", $"id={receipt.Request.Id} early fallback failed", ex); }
    }

    private void CancelEarly()
    {
        if (_earlyPending is { } receipt)
        {
            if (_isCommitted(receipt.Request)) receipt.Completion.TrySetResult(true);
            else RecoverEarly(receipt);
            receipt.Cancellation.Cancel();
        }
        _earlyReceipts.Clear();
    }

    private void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int objectId, int childId, uint thread, uint time)
    {
        if (_disposed || hwnd == IntPtr.Zero || objectId != 0 || childId != 0) return;
        try
        {
            if (evt == Destroy)
            {
                _seen.Remove(hwnd);
                if (_pending is { } capture && capture.Hwnd == hwnd)
                { capture.Destroyed = true; }
                return;
            }
            if (evt != Show || !IsCabinet(hwnd) || !_seen.Add(hwnd)) return;
            _earlyReceipts.RemoveAll(item => item.Clock.ElapsedMilliseconds > 5000);
            if (IsQuiet || _pending is not null ||
                (!_canAccept() && _earlyPending is null) || !IsWindowVisible(hwnd) || TabCount(hwnd) > 1) return;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return;
            using var owner = Process.GetProcessById((int)pid);
            if (!string.Equals(owner.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase)) return;
            var pending = new Capture(hwnd, pid, _earlyReceipts.ToArray());
            _pending = pending;
            // Request the hide in the SHOW callback, before another UI dispatch.
            // Arm restoration first, since the UI dispatcher may be delayed.
            bool dispatched = false;
            try
            {
                pending.RestoreOnTimeout = pending.Cancellation.Token.Register(() => Restore(pending));
                lock (pending)
                {
                    pending.Cancellation.Token.ThrowIfCancellationRequested();
                    pending.Hidden = ShowWindowAsync(hwnd, 0);
                }
                uint eventToHideMs = unchecked((uint)Environment.TickCount - time);
                pending.Log($"hide requested={pending.Hidden} eventToHideRequestMs={eventToHideMs}");
                if (pending.Hidden)
                    dispatched = _dispatcher.TryEnqueue(() => _ = CatchAsync(pending));
            }
            finally
            {
                if (!dispatched)
                {
                    Restore(pending);
                    _pending = null;
                    pending.RestoreOnTimeout.Dispose();
                    pending.Cancellation.Dispose();
                }
            }
        }
        catch (Exception ex) { AppLog.Write("explorer-takeover", "event failed", ex); }
    }

    private async Task CatchAsync(Capture capture)
    {
        var token = capture.Cancellation.Token;
        bool closed = false;
        try
        {
            if (_disposed || (!_canAccept() && capture.EarlyReceipts.Length == 0) || !SameWindow(capture)) return;
            token.ThrowIfCancellationRequested();
            capture.Log("detected");
            // Explorer may only register its Shell view several hundred ms after SHOW.
            await Task.Delay(600, token);
            Snapshot? snapshot = null, previous = null;
            while (capture.Clock.ElapsedMilliseconds < 4000 && SameWindow(capture))
            {
                var current = await OleStaWork.RunAsync(() => ReadSnapshot(capture)).WaitAsync(token);
                if (current is not null && previous is not null && Equal(current, previous))
                { snapshot = current; break; }
                previous = current;
                await Task.Delay(150, token);
            }
            if (snapshot is null || !SameWindow(capture) || IsWindowVisible(capture.Hwnd))
            { capture.Log("no stable supported hidden view"); return; }
            capture.Log($"snapshot path={snapshot.Path} selection={snapshot.Selection.Length}");
            var request = new ExternalOpenRequest(snapshot.Path, capture.Id, snapshot.Selection);
            // An early launcher can already have handed off to Explorer before it
            // exits. Reuse its confirmed tab, never create a second tab for a match.
            var matches = Array.FindAll(capture.EarlyReceipts, item =>
                string.Equals(item.Request.Path, snapshot.Path, StringComparison.OrdinalIgnoreCase) &&
                new HashSet<string>(item.Request.Selection, StringComparer.OrdinalIgnoreCase).SetEquals(snapshot.Selection));
            EarlyReceipt? late = null;
            if (matches.Length != 0)
            {
                if (matches.Length != 1 || matches[0].LateWindowClaimed)
                { capture.Log("ambiguous early match; keeping Explorer"); return; }
                late = matches[0];
                late.LateWindowClaimed = true;
                if (!await late.Completion.Task.WaitAsync(token) || !_isCommitted(late.Request))
                { capture.Log("early tab not confirmed; keeping Explorer"); return; }
                capture.Log($"reused early tab id={late.Request.Id}");
            }
            else if (!_canAccept() || !await _transfer(request, token).WaitAsync(token))
            { capture.Log("transfer not confirmed"); return; }
            var final = await OleStaWork.RunAsync(() => ReadSnapshot(capture)).WaitAsync(token);
            if (final is null || !Equal(snapshot, final) || !SameWindow(capture) ||
                IsWindowVisible(capture.Hwnd) || TabCount(capture.Hwnd) > 1 ||
                !_isCommitted(late?.Request ?? request))
            { capture.Log("source changed; keeping Explorer"); return; }
            lock (capture)
            {
                token.ThrowIfCancellationRequested();
                if (!capture.Hidden || !SameWindow(capture) || IsWindowVisible(capture.Hwnd)) return;
                if (!PostMessage(capture.Hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero))
                { capture.Log("WM_CLOSE failed"); return; }
            }
            capture.Log("close requested after confirmed transfer");
            while (SameWindow(capture)) await Task.Delay(50, token);
            closed = true;
            capture.Log("closed");
        }
        catch (OperationCanceledException) { capture.Log("cancelled or timed out"); }
        catch (Exception ex) { AppLog.Write("explorer-takeover", $"id={capture.Id} transfer failed", ex); }
        finally
        {
            if (!closed) Restore(capture);
            if (ReferenceEquals(_pending, capture)) _pending = null;
            capture.RestoreOnTimeout.Dispose();
            capture.Cancellation.Dispose();
        }
    }

    private static void Restore(Capture capture)
    {
        lock (capture)
        {
            if (!capture.Hidden || !SameWindow(capture)) return;
            // Queue a show even when a prior asynchronous hide is still pending.
            bool requested = ShowWindowAsync(capture.Hwnd, 5);
            if (requested) capture.Hidden = false;
            capture.Log($"restore requested={requested}");
        }
    }

    private static bool Equal(Snapshot a, Snapshot b) =>
        string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase) &&
        new HashSet<string>(a.Selection, StringComparer.OrdinalIgnoreCase).SetEquals(b.Selection);

    private static Snapshot? ReadSnapshot(Capture capture)
    {
        if (!SameWindow(capture) || TabCount(capture.Hwnd) > 1) return null;
        object? shell = null, windows = null;
        Snapshot? result = null;
        int matches = 0;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            windows = ((dynamic)shell!).Windows();
            int count = ((dynamic)windows!).Count;
            for (int i = 0; i < count; i++)
            {
                object? browser = null, document = null, folder = null, self = null, selected = null;
                try
                {
                    browser = ((dynamic)windows!).Item(i);
                    if (browser is null || new IntPtr(Convert.ToInt64(((dynamic)browser).HWND)) != capture.Hwnd) continue;
                    if (++matches > 1) return null;
                    if ((bool)((dynamic)browser).Busy) return null;
                    document = ((dynamic)browser).Document;
                    folder = ((dynamic)document!).Folder;
                    self = ((dynamic)folder!).Self;
                    string path = ((dynamic)self!).Path;
                    bool recycle = ExplorerEarlyRequest.IsRecycleBin(path);
                    bool server = NetworkShares.IsServer(path);
                    if (!recycle && (!(bool)((dynamic)self!).IsFolder ||
                        (!server && !(bool)((dynamic)self!).IsFileSystem))) return null;
                    if (!recycle && !Path.IsPathFullyQualified(path)) return null;
                    selected = ((dynamic)document!).SelectedItems();
                    int n = ((dynamic)selected!).Count;
                    if (recycle && n != 0) return null; // No stable cross-app recycle item identity.
                    var selection = new List<string>();
                    for (int j = 0; j < n; j++)
                    {
                        object? item = null;
                        try
                        {
                            item = ((dynamic)selected!).Item(j);
                            if (item is null || (!server && !(bool)((dynamic)item).IsFileSystem)) return null;
                            string itemPath = ((dynamic)item).Path;
                            if (!Path.IsPathFullyQualified(itemPath)) return null;
                            if (server && (ExplorerEarlyRequest.NormalizeFileSystemPath(itemPath) is not { } share ||
                                !share.StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))) return null;
                            selection.Add(itemPath.StartsWith(@"\\", StringComparison.Ordinal) ? itemPath.TrimEnd('\\') : itemPath);
                        }
                        finally { Release(item); }
                    }
                    result = new(recycle ? "--recycle" : path.StartsWith(@"\\", StringComparison.Ordinal) ? path.TrimEnd('\\') : Path.TrimEndingDirectorySeparator(path), selection.ToArray());
                }
                finally { Release(selected); Release(self); Release(folder); Release(document); Release(browser); }
            }
            return matches == 1 && SameWindow(capture) && TabCount(capture.Hwnd) <= 1 ? result : null;
        }
        catch (Exception ex) { capture.Log($"Shell view not ready HRESULT=0x{ex.HResult:X8}"); return null; }
        finally { Release(windows); Release(shell); }
    }

    private static void Release(object? value)
    { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    private static bool SameWindow(Capture capture) => !capture.Destroyed && IsCabinet(capture.Hwnd) &&
        GetWindowThreadProcessId(capture.Hwnd, out uint pid) != 0 && pid == capture.Pid;

    private static string ClassName(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }
    private static bool IsCabinet(IntPtr hwnd) => IsWindow(hwnd) &&
        GetAncestor(hwnd, 2) == hwnd && ClassName(hwnd) == "CabinetWClass";
    private static int TabCount(IntPtr hwnd)
    {
        int count = 0;
        EnumChildWindows(hwnd, (child, _) => { if (ClassName(child) == "ShellTabWindowClass") count++; return count < 2; }, IntPtr.Zero);
        return count;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _earlyWatcher?.Dispose();
        _earlyWatcher = null;
        CancelEarly();
        if (_hook != IntPtr.Zero) { UnhookWinEvent(_hook); _hook = IntPtr.Zero; }
        if (_pending is { } capture) { capture.Cancellation.Cancel(); Restore(capture); }
        _seen.Clear();
        AppLog.Write("explorer-takeover", "disabled");
    }

    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int objectId, int childId, uint thread, uint time);
    private delegate bool EnumProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc callback, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr param);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hwnd, EnumProc callback, IntPtr param);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
