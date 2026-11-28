using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DirTrail.Services;

// Read-only, bounded probes. Never subclass a Shell window or send pointer-bearing
// messages: a timeout could otherwise leave the handler using freed memory.
internal static class PropertySheetDiagnostics
{
    private sealed class State
    {
        internal uint Thread;
        internal int Tab = -1;
        internal bool? Responsive;
        internal long StalledAt;
    }
    private static readonly object Gate = new();
    private static readonly Dictionary<IntPtr, State> Sheets = new();
    private static Timer? _timer;
    private static IntPtr _owner;
    private static long _discoverUntil;
    private static int _sampling;
    private static bool _stopped;
    private static int _requestId, _candidateRequest;
    private static readonly HashSet<string> CandidateRecords = new();

    internal static void Track(IntPtr owner)
    {
        lock (Gate)
        {
            if (_stopped) return;
            _owner = owner;
            _discoverUntil = Environment.TickCount64 + 15000;
            ++_requestId;
            AppLog.Write("property-discovery", $"start request={_requestId} appPid={Environment.ProcessId} owner=0x{owner.ToInt64():X} durationMs=15000");
            _timer ??= new Timer(Sample, null, 0, 500);
        }
    }

    internal static void Stop()
    {
        lock (Gate) { _stopped = true; _timer?.Dispose(); _timer = null; }
    }

    private static bool Responds(IntPtr window, uint message, out UIntPtr result)
        => SendMessageTimeout(window, message, UIntPtr.Zero, IntPtr.Zero,
            0x0001 | 0x0002, 75, out result) != IntPtr.Zero; // BLOCK | ABORTIFHUNG

    private static string Class(IntPtr window)
    {
        var text = new StringBuilder(128);
        GetClassName(window, text, text.Capacity);
        return text.ToString();
    }

    private static void Sample(object? unused)
    {
        if (Interlocked.Exchange(ref _sampling, 1) != 0) return;
        try
        {
            IntPtr owner; int request; bool discover;
            lock (Gate) { if (_stopped) return; owner = _owner; request = _requestId; discover = Environment.TickCount64 <= _discoverUntil; }
            if (discover) LogCandidates(owner, request);
            var found = new Dictionary<IntPtr, IntPtr>();
            EnumWindows((window, _) => {
                GetWindowThreadProcessId(window, out uint pid);
                if (pid != (uint)Environment.ProcessId || Class(window) != "#32770") return true;
                // Restrict to native sheets related to this main window; ignore other apps.
                bool related = false;
                IntPtr parent = GetWindow(window, 4);
                for (int depth = 0; parent != IntPtr.Zero && depth < 16; depth++, parent = GetWindow(parent, 4))
                    if (parent == owner) { related = true; break; }
                if (!related) return true;
                IntPtr tab = IntPtr.Zero;
                EnumChildWindows(window, (child, parameter) => {
                    if (Class(child) == "SysTabControl32") { tab = child; return false; }
                    return true;
                }, IntPtr.Zero);
                if (tab != IntPtr.Zero && found.Count < 8) found[window] = tab;
                return true;
            }, IntPtr.Zero);
            foreach (var pair in found)
            {
                if (!Sheets.TryGetValue(pair.Key, out var state))
                {
                    state = new State { Thread = GetWindowThreadProcessId(pair.Key, out _) };
                    Sheets[pair.Key] = state;
                    AppLog.Write("property-sheet", $"observed hwnd=0x{pair.Key.ToInt64():X} nativeThread={state.Thread} owner=0x{GetWindow(pair.Key, 4).ToInt64():X}");
                }
                bool responsive = Responds(pair.Key, 0, out _); // WM_NULL
                int tab = state.Tab;
                if (responsive && Responds(pair.Value, 0x130B, out var index)) // TCM_GETCURSEL
                    tab = unchecked((int)index.ToUInt64());
                else responsive = false;
                long now = Environment.TickCount64;
                if (state.Responsive != responsive || (responsive && tab != state.Tab))
                {
                    bool mainResponsive = Responds(owner, 0, out _);
                    long stalledMs = state.StalledAt == 0 ? 0 : now - state.StalledAt;
                    if (!responsive && state.StalledAt == 0) state.StalledAt = now;
                    AppLog.Write("property-sheet", $"hwnd=0x{pair.Key.ToInt64():X} nativeThread={state.Thread} responsive={responsive} lastTabIndex={state.Tab} tabIndex={tab} stalledMs={stalledMs} mainResponsive={mainResponsive} mainEnabled={IsWindowEnabled(owner)}");
                    if (responsive) state.StalledAt = 0;
                    state.Responsive = responsive;
                    state.Tab = tab;
                }
            }
            foreach (var window in new List<IntPtr>(Sheets.Keys))
                if (!found.ContainsKey(window) && !IsWindow(window))
                {
                    AppLog.Write("property-sheet", $"closed hwnd=0x{window.ToInt64():X}");
                    Sheets.Remove(window);
                }
            lock (Gate)
            {
                if (Sheets.Count == 0 && Environment.TickCount64 > _discoverUntil)
                {
                    AppLog.Write("property-sheet", "monitor idle; no matching property sheet");
                    _timer?.Dispose(); _timer = null;
                }
            }
        }
        catch (Exception ex) { AppLog.Write("property-sheet", "diagnostic probe failed", ex); }
        finally { Volatile.Write(ref _sampling, 0); }
    }

    // Read-only cross-process discovery: never read tab captions or send pointer-bearing messages.
    // Runs only for 15 seconds after a request, with bounded, deduplicated output.
    private static void LogCandidates(IntPtr expectedOwner, int request)
    {
        if (_candidateRequest != request) { _candidateRequest = request; CandidateRecords.Clear(); }
        if (CandidateRecords.Count >= 64) return;
        int candidates = 0;
        IntPtr foreground = GetForegroundWindow();
        EnumWindows((window, _) =>
        {
            if (candidates >= 24 || CandidateRecords.Count >= 64) return false;
            if (!IsWindowVisible(window)) return true;
            uint thread = GetWindowThreadProcessId(window, out uint pid);
            string kind = Class(window);
            IntPtr tab = IntPtr.Zero;
            int children = 0;
            EnumChildWindows(window, (child, parameter) =>
            {
                if (++children > 128) return false;
                if (Class(child) == "SysTabControl32") { tab = child; return false; }
                return true;
            }, IntPtr.Zero);
            if (kind != "#32770" && tab == IntPtr.Zero) return true;
            ++candidates;
            bool related = false;
            var chain = new List<string>();
            for (IntPtr current = GetWindow(window, 4); current != IntPtr.Zero && chain.Count < 8; current = GetWindow(current, 4))
            {
                GetWindowThreadProcessId(current, out uint ownerPid);
                chain.Add($"0x{current.ToInt64():X}/pid={ownerPid}/class={Class(current)}");
                if (current == expectedOwner) { related = true; break; }
            }
            bool ownProcess = pid == (uint)Environment.ProcessId;
            bool directTab = FindWindowEx(window, IntPtr.Zero, "SysTabControl32", null) != IntPtr.Zero;
            string reason = !ownProcess ? "different-process" : kind != "#32770" ? "different-class"
                : !related ? "owner-not-matched" : tab == IntPtr.Zero ? "no-tab" : !directTab ? "tab-not-direct-child" : "eligible";
            string record = $"hwnd=0x{window.ToInt64():X} pid={pid} nativeThread={thread} class={kind} foreground={window == foreground} ownProcess={ownProcess} related={related} tab=0x{tab.ToInt64():X} directTab={directTab} reason={reason} owners=[{string.Join(" -> ", chain)}]";
            if (CandidateRecords.Add(record))
            {
                string processName;
                try { using var process = System.Diagnostics.Process.GetProcessById((int)pid); processName = process.ProcessName; }
                catch { processName = "unavailable"; }
                AppLog.Write("property-discovery", $"request={request} process={processName} {record}");
            }
            return true;
        }, IntPtr.Zero);
    }

    private delegate bool EnumProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window, EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string? title);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wparam, IntPtr lparam, uint flags, uint timeout, out UIntPtr result);
}
