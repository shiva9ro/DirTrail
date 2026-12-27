using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.Win32.SafeHandles;

namespace DirTrail.Services;

// Observe the launcher's first COM window on a dedicated message-pumping STA.
// No injection, elevation, shell replacement or process enumeration polling.
internal sealed class ExplorerEarlyTakeover : IDisposable
{
    private const uint Create = 0x8000, Quit = 0x0012;
    private const uint Query = 0x1000, Synchronize = 0x00100000, Terminate = 1;
    // The live ARM64 probe succeeded in 32–39 ms with this conservative limit.
    private const double MaxLauncherAgeMs = 200;
    private readonly DispatcherQueue _dispatcher;
    private readonly Action<Candidate> _accept;
    private readonly string _explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    private readonly HashSet<uint> _judged = new();
    private readonly HashSet<(uint Pid, string Stage)> _diagnosticSeen = new();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WinEventProc _callback;
    private readonly Thread _thread;
    private volatile bool _disposed;
    private uint _threadId;
    private long _started;
    private (string User, string Integrity)? _identity;
    private Candidate? _queued;

    internal sealed class Candidate(SafeProcessHandle handle, uint pid, long created, string image,
        string commandLine, ExplorerEarlyRequest request) : IDisposable
    {
        internal uint Pid { get; } = pid;
        internal ExplorerEarlyRequest Request { get; } = request;
        internal double AgeMs => LauncherAge(created);

        // Only the UI coordinator calls this, after it has reserved an actual route
        // for the request. A retained process handle and creation time protect PID reuse.
        internal bool TryTerminate(out string reason)
        {
            reason = "identity-or-deadline";
            if (AgeMs > MaxLauncherAgeMs || AgeMs < 0 || !IsLauncher(handle, Pid, created, image) ||
                !string.Equals(ReadCommandLine(handle), commandLine, StringComparison.Ordinal)) return false;
            using var terminator = OpenProcess(Query | Synchronize | Terminate, false, Pid);
            if (terminator.IsInvalid) { reason = $"open-terminate error={Marshal.GetLastWin32Error()}"; return false; }
            if (!IsLauncher(terminator, Pid, created, image) || AgeMs > MaxLauncherAgeMs || AgeMs < 0) return false;
            if (!TerminateProcess(terminator, 1)) { reason = $"terminate error={Marshal.GetLastWin32Error()}"; return false; }
            reason = "accepted";
            return true;
        }

        public void Dispose() => handle.Dispose();
    }

    internal ExplorerEarlyTakeover(DispatcherQueue dispatcher, Action<Candidate> accept)
    {
        _dispatcher = dispatcher;
        _accept = accept;
        _callback = OnCreate;
        _thread = new Thread(Run) { IsBackground = true, Name = "DirTrail Explorer early takeover" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        try
        {
            if (!_ready.Task.Wait(TimeSpan.FromSeconds(1))) throw new TimeoutException("Explorer early hook startup timed out.");
            _ready.Task.GetAwaiter().GetResult();
        }
        catch { Dispose(); throw; }
    }

    private void Run()
    {
        IntPtr hook = IntPtr.Zero;
        try
        {
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // Create the thread's message queue.
            Volatile.Write(ref _threadId, GetCurrentThreadId());
            using var self = Process.GetCurrentProcess();
            _identity = Identity(self.SafeHandle);
            if (_identity is null) throw new InvalidOperationException("Cannot establish Explorer early takeover token identity.");
            _started = NowFileTime();
            if (_disposed) return;
            hook = SetWinEventHook(Create, Create, IntPtr.Zero, _callback, 0, 0, 2);
            if (hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            AppLog.Write("explorer-takeover", "early enabled");
            _ready.TrySetResult(true);
            while (!_disposed && GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        catch (Exception ex)
        {
            _ready.TrySetException(ex);
            AppLog.Write("explorer-takeover", "early watcher failed", ex);
        }
        finally
        {
            if (hook != IntPtr.Zero) UnhookWinEvent(hook);
            _ready.TrySetCanceled();
            Interlocked.Exchange(ref _queued, null)?.Dispose();
            AppLog.Write("explorer-takeover", "early disabled");
        }
    }

    private void OnCreate(IntPtr hook, uint evt, IntPtr hwnd, int objectId, int childId, uint thread, uint time)
    {
        if (_disposed || hwnd == IntPtr.Zero || objectId != 0 || childId != 0) return;
        bool queued = Volatile.Read(ref _queued) is not null;
        bool quiet = ExplorerTakeover.IsQuiet;
        if (queued || quiet)
        {
            if (AppLog.DetailedLogging) TraceObservedWindow(hwnd, queued ? "candidate-pending" : "quiet");
            return;
        }
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || _judged.Contains(pid)) return;
            var name = new StringBuilder(64);
            GetClassName(hwnd, name, name.Capacity);
            string windowClass = name.ToString();
            if (windowClass != "OleMainThreadWndClass")
            {
                if (AppLog.DetailedLogging) TraceObservedWindow(hwnd, windowClass == "CabinetWClass" ? "cabinet-class" : "other-class");
                return;
            }
            if (_judged.Count >= 4096) _judged.Clear();
            _judged.Add(pid);

            var process = OpenProcess(Query | Synchronize, false, pid);
            bool handedOff = false;
            try
            {
                if (process.IsInvalid) { TraceDecision(pid, windowClass, "open-process-failed", process); return; }
                if (!GetProcessTimes(process, out long created, out _, out _, out _))
                { TraceDecision(pid, windowClass, "creation-time-unavailable", process); return; }
                if (created <= _started)
                { TraceDecision(pid, windowClass, "predates-hook", process, created); return; }
                if (LauncherAge(created) is < 0 or > MaxLauncherAgeMs)
                { TraceDecision(pid, windowClass, "initial-age-limit", process, created); return; }
                if (!IsLauncher(process, pid, created, _explorerExe))
                { TraceDecision(pid, windowClass, "launcher-verification-failed", process, created); return; }
                if (Identity(process) != _identity)
                { TraceDecision(pid, windowClass, "token-identity-mismatch-or-unavailable", process, created); return; }
                string? command = ReadCommandLine(process);
                if (command is null)
                { TraceDecision(pid, windowClass, "command-line-unavailable", process, created); return; }
                if (ExplorerEarlyRequest.Parse(command, _explorerExe) is not { } request)
                { TraceDecision(pid, windowClass, "unsupported-arguments", process, created, command); return; }
                if (!request.CanTakeEarly())
                { TraceDecision(pid, windowClass, "path-or-drive-not-eligible", process, created, command); return; }
                if (LauncherAge(created) > MaxLauncherAgeMs)
                { TraceDecision(pid, windowClass, "post-validation-age-limit", process, created, command); return; }
                var candidate = new Candidate(process, pid, created, _explorerExe, command, request);
                if (Interlocked.CompareExchange(ref _queued, candidate, null) is not null)
                { TraceDecision(pid, windowClass, "queue-busy", process, created, command); return; }
                handedOff = true;
                if (_disposed || !_dispatcher.TryEnqueue(() => Deliver(candidate)))
                {
                    TraceDecision(pid, windowClass, "dispatch-unavailable", process, created, command);
                    if (Interlocked.CompareExchange(ref _queued, null, candidate) == candidate) candidate.Dispose();
                }
            }
            finally { if (!handedOff) process.Dispose(); }
        }
        catch (Exception ex) { AppLog.Write("explorer-takeover", "early candidate inspection failed", ex); }
    }

    // The additional inspection is opt-in and never authorizes a takeover. Limit it to
    // the first event per PID/stage; command lines are read only for verified Explorer images.
    private void TraceObservedWindow(IntPtr hwnd, string stage)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return;
            if (_diagnosticSeen.Count >= 4096) _diagnosticSeen.Clear();
            if (!_diagnosticSeen.Add((pid, stage))) return;
            using var process = OpenProcess(Query | Synchronize, false, pid);
            if (process.IsInvalid) return;
            var name = new StringBuilder(64);
            GetClassName(hwnd, name, name.Capacity);
            long? created = GetProcessTimes(process, out long when, out _, out _, out _) ? when : null;
            TraceDecision(pid, name.ToString(), stage, process, created);
        }
        catch (Exception ex) { AppLog.Write("explorer-takeover", "early diagnostic observation failed", ex); }
    }

    private void TraceDecision(uint pid, string windowClass, string stage, SafeProcessHandle process,
        long? created = null, string? command = null)
    {
        if (!AppLog.DetailedLogging) return;
        try
        {
            if (process.IsInvalid)
            {
                AppLog.Write("explorer-takeover", $"early diagnostic pid={pid} class={windowClass} stage={stage} image=unverified");
                return;
            }
            var image = new StringBuilder(1024);
            int length = image.Capacity;
            if (!QueryFullProcessImageName(process, 0, image, ref length))
            {
                AppLog.Write("explorer-takeover", $"early diagnostic pid={pid} class={windowClass} stage={stage} image=unavailable");
                return;
            }
            if (!string.Equals(image.ToString(), _explorerExe, StringComparison.OrdinalIgnoreCase)) return;
            string age = created is long creation ? $"{LauncherAge(creation):F1}" : "unknown";
            command ??= ReadCommandLine(process);
            AppLog.Write("explorer-takeover", $"early diagnostic pid={pid} class={windowClass} stage={stage} ageMs={age} command={command ?? "<unavailable>"}");
        }
        catch (Exception ex) { AppLog.Write("explorer-takeover", "early diagnostic inspection failed", ex); }
    }

    private void Deliver(Candidate candidate)
    {
        if (Interlocked.CompareExchange(ref _queued, null, candidate) != candidate) return;
        using (candidate)
        {
            if (_disposed || ExplorerTakeover.IsQuiet || candidate.AgeMs > MaxLauncherAgeMs)
            {
                if (AppLog.DetailedLogging) AppLog.Write("explorer-takeover",
                    $"early diagnostic pid={candidate.Pid} stage=ui-delivery-rejected disposed={_disposed} quiet={ExplorerTakeover.IsQuiet} ageMs={candidate.AgeMs:F1} command={candidate.Request.Arguments}");
                return;
            }
            try { _accept(candidate); }
            catch (Exception ex) { AppLog.Write("explorer-takeover", "early dispatch failed", ex); }
        }
    }

    private static bool IsLauncher(SafeProcessHandle handle, uint pid, long created, string image)
    {
        GetWindowThreadProcessId(GetShellWindow(), out uint shell);
        if (shell == 0 || pid == shell || GetProcessId(handle) != pid || WaitForSingleObject(handle, 0) != 258 ||
            !GetProcessTimes(handle, out long actual, out _, out _, out _) || actual != created) return false;
        var path = new StringBuilder(1024);
        int size = path.Capacity;
        return QueryFullProcessImageName(handle, 0, path, ref size) &&
            string.Equals(path.ToString(), image, StringComparison.OrdinalIgnoreCase);
    }

    private static long NowFileTime() { GetSystemTimePreciseAsFileTime(out long time); return time; }
    private static double LauncherAge(long created) => (NowFileTime() - created) / 10000d;

    private static string? ReadCommandLine(SafeProcessHandle handle)
    {
        const int size = 65536;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(handle, 60, buffer, size, out _) < 0) return null;
            int length = (ushort)Marshal.ReadInt16(buffer);
            IntPtr data = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            long offset = data.ToInt64() - buffer.ToInt64();
            if (offset < 2 * IntPtr.Size || offset > size || (length & 1) != 0 || length > size - offset) return null;
            return Marshal.PtrToStringUni(data, length / 2);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static (string User, string Integrity)? Identity(SafeProcessHandle process)
    {
        if (!OpenProcessToken(process, 8, out var token)) { token?.Dispose(); return null; }
        using (token)
        {
            string? user = TokenSid(token, 1), integrity = TokenSid(token, 25);
            return user is null || integrity is null ? null : (user, integrity);
        }
    }

    private static string? TokenSid(SafeAccessTokenHandle token, int infoClass)
    {
        GetTokenInformation(token, infoClass, IntPtr.Zero, 0, out int size);
        if (size <= IntPtr.Size || size > 65536) return null;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(token, infoClass, buffer, size, out _)) return null;
            IntPtr sid = Marshal.ReadIntPtr(buffer);
            long offset = sid.ToInt64() - buffer.ToInt64();
            if (offset < IntPtr.Size || offset > size - 8) return null;
            return new SecurityIdentifier(sid).Value;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Exchange(ref _queued, null)?.Dispose();
        uint tid = Volatile.Read(ref _threadId);
        if (tid != 0) PostThreadMessage(tid, Quit, IntPtr.Zero, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public IntPtr Hwnd; public uint Id; public UIntPtr WParam; public IntPtr LParam; public uint Time; public int X, Y; public uint Private; }
    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc callback, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Message message);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern uint GetProcessId(SafeProcessHandle handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(SafeProcessHandle handle, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern void GetSystemTimePreciseAsFileTime(out long time);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(SafeProcessHandle handle, int flags, StringBuilder image, ref int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(SafeProcessHandle handle, uint exitCode);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(SafeProcessHandle handle, int infoClass, IntPtr buffer, int size, out int needed);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass, IntPtr buffer, int size, out int needed);
}
