using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace DirTrail.Services;

// Experimental: only our process/owner's native property sheets. Registry and Explorer are untouched.
internal static class SignaturePropertyFilter
{
    private static readonly object Gate = new();
    private static readonly Dictionary<uint, IntPtr> Hooks = new();
    private static readonly Dictionary<IntPtr, (uint Thread, IntPtr Owner)> Pending = new();
    private static readonly HashSet<IntPtr> Inspected = new();
    private static readonly EventProc EventCallback = OnEvent;
    private static readonly HookProc MessageCallback = OnMessage;
    private static readonly uint InspectMessage = RegisterWindowMessage("DirTrail.InspectPropertySignature.v1");
    private static IntPtr _eventHook, _owner;
    private sealed record Launch(IntPtr Owner, HashSet<IntPtr> Existing, long Expires);
    private static readonly List<Launch> Launches = new();

    // Called on the persistent Shell STA, which pumps WinEvents and owns this event hook.
    internal static void Track(IntPtr owner)
    {
        _owner = owner;
        var existing = new HashSet<IntPtr>();
        EnumWindows((window, _) => {
            GetWindowThreadProcessId(window, out uint process);
            if (process == (uint)Environment.ProcessId) existing.Add(window);
            return true;
        }, IntPtr.Zero);
        lock (Gate)
        {
            Launches.RemoveAll(x => x.Expires < Environment.TickCount64);
            if (Launches.Count >= 8) Launches.RemoveAt(0);
            Launches.Add(new(owner, existing, Environment.TickCount64 + 5000));
        }
        if (_eventHook != IntPtr.Zero) return;
        _eventHook = SetWinEventHook(0x8001, 0x8002, IntPtr.Zero, EventCallback,
            (uint)Environment.ProcessId, 0, 0); // DESTROY / SHOW, out-of-context, own process only
        AppLog.Write("property-filter", $"event hook installed={_eventHook != IntPtr.Zero} error={Marshal.GetLastWin32Error()}");
    }

    internal static void Stop()
    {
        if (_eventHook != IntPtr.Zero) { UnhookWinEvent(_eventHook); _eventHook = IntPtr.Zero; }
        lock (Gate)
        {
            foreach (var hook in Hooks.Values) UnhookWindowsHookEx(hook);
            Hooks.Clear(); Pending.Clear(); Inspected.Clear(); Launches.Clear();
        }
        _owner = IntPtr.Zero;
    }

    private static string ClassName(IntPtr window)
    {
        var text = new StringBuilder(128);
        GetClassName(window, text, text.Capacity);
        return text.ToString();
    }

    private static bool Related(IntPtr sheet, IntPtr owner)
    {
        GetWindowThreadProcessId(sheet, out uint process);
        if (owner == IntPtr.Zero || process != (uint)Environment.ProcessId || ClassName(sheet) != "#32770") return false;
        for (int depth = 0; sheet != IntPtr.Zero && depth < 16; depth++)
        {
            sheet = GetWindow(sheet, 4); // GW_OWNER
            if (sheet == owner) return true;
        }
        return false;
    }

    internal static bool MatchesProxy(bool ownSheet, bool ownProxy, string sheetClass, string proxyClass, bool existed, bool inTime)
        => ownSheet && ownProxy && sheetClass == "#32770" && proxyClass == "StubWindow32" && !existed && inTime;

    private static void ReleasePending(IntPtr window)
    {
        lock (Gate)
        {
            if (!Pending.Remove(window, out var request)) return;
            foreach (var remaining in Pending.Values) if (remaining.Thread == request.Thread) return;
            if (Hooks.Remove(request.Thread, out var hook)) UnhookWindowsHookEx(hook);
        }
    }

    private static void OnEvent(IntPtr hook, uint evt, IntPtr window, int objectId, int child, uint thread, uint time)
    {
        try
        {
            if (window == IntPtr.Zero || objectId != 0 || child != 0) return;
            if (evt == 0x8001)
            {
                ReleasePending(window);
                lock (Gate) Inspected.Remove(window);
                return;
            }
            if (FindWindowEx(window, IntPtr.Zero, "SysTabControl32", null) == IntPtr.Zero) return;
            IntPtr matchedOwner = _owner;
            if (!Related(window, matchedOwner))
            {
                var proxy = GetWindow(window, 4);
                GetWindowThreadProcessId(window, out uint sheetProcess);
                GetWindowThreadProcessId(proxy, out uint proxyProcess);
                lock (Gate)
                {
                    Launches.RemoveAll(x => x.Expires < Environment.TickCount64);
                    var launch = Launches.Find(x => MatchesProxy(sheetProcess == (uint)Environment.ProcessId,
                        proxyProcess == (uint)Environment.ProcessId, ClassName(window), ClassName(proxy),
                        x.Existing.Contains(window), x.Expires >= Environment.TickCount64) && IsWindow(x.Owner));
                    if (launch is null) return;
                    matchedOwner = proxy;
                    Launches.Remove(launch);
                    AppLog.Write("property-filter", $"proxy matched hwnd=0x{window.ToInt64():X} proxy=0x{proxy.ToInt64():X} requestedOwner=0x{launch.Owner.ToInt64():X}");
                }
            }
            else
            {
                lock (Gate)
                {
                    var launch = Launches.Find(x => x.Owner == matchedOwner && !x.Existing.Contains(window));
                    if (launch is not null) Launches.Remove(launch);
                }
            }
            uint targetThread = GetWindowThreadProcessId(window, out uint process);
            if (targetThread == 0 || process != (uint)Environment.ProcessId || InspectMessage == 0) return;
            lock (Gate)
            {
                if (Inspected.Contains(window) || Pending.ContainsKey(window)) return;
                if (!Hooks.ContainsKey(targetThread))
                {
                    var messageHook = SetWindowsHookEx(3, MessageCallback, IntPtr.Zero, targetThread); // WH_GETMESSAGE
                    if (messageHook == IntPtr.Zero)
                    {
                        AppLog.Write("property-filter", $"thread hook failed error={Marshal.GetLastWin32Error()}");
                        return;
                    }
                    Hooks[targetThread] = messageHook;
                }
                Pending[window] = (targetThread, matchedOwner);
            }
            // Never modify pages during WM_INITDIALOG or a property-sheet notification.
            AppLog.Write("property-filter", $"queued hwnd=0x{window.ToInt64():X} nativeThread={targetThread}");
            if (!PostMessage(window, InspectMessage, UIntPtr.Zero, IntPtr.Zero))
            {
                AppLog.Write("property-filter", $"post failed error={Marshal.GetLastWin32Error()}");
                ReleasePending(window);
            }
        }
        catch (Exception ex) { AppLog.Write("property-filter", "event failed", ex); }
    }

    private static IntPtr OnMessage(int code, IntPtr wparam, IntPtr lparam)
    {
        try
        {
            if (code >= 0 && wparam == new IntPtr(1)) // PM_REMOVE, not a PeekMessage probe
            {
                var message = Marshal.PtrToStructure<Message>(lparam);
                if (message.Id == InspectMessage)
                {
                    (uint Thread, IntPtr Owner) request;
                    bool found;
                    lock (Gate) found = Pending.TryGetValue(message.Window, out request);
                    if (found && request.Thread == GetCurrentThreadId() && Related(message.Window, request.Owner))
                    {
                        lock (Gate) Inspected.Add(message.Window);
                        try { RemoveSignaturePage(message.Window); }
                        finally { ReleasePending(message.Window); }
                    }
                }
            }
        }
        catch (Exception ex) { AppLog.Write("property-filter", "inspection failed", ex); }
        return CallNextHookEx(IntPtr.Zero, code, wparam, lparam);
    }

    // shortcut: recognize ja/en only; unknown locales are logged and left unchanged.
    internal static bool IsSignatureTitle(string title)
        => title.Trim().Equals("Digital Signatures", StringComparison.OrdinalIgnoreCase) || title.Trim() == "デジタル署名";

    private static void RemoveSignaturePage(IntPtr sheet)
    {
        var tab = FindWindowEx(sheet, IntPtr.Zero, "SysTabControl32", null);
        if (tab == IntPtr.Zero || SendMessage(sheet, 0x0400 + 116, IntPtr.Zero, IntPtr.Zero) != tab) return; // PSM_GETTABCONTROL
        int count = (int)SendMessage(sheet: tab, message: 0x1304, wparam: IntPtr.Zero, lparam: IntPtr.Zero); // TCM_GETITEMCOUNT
        if (count < 1 || count > 64) return;
        var titles = new List<string>(); int match = -1, matches = 0;
        IntPtr buffer = Marshal.AllocHGlobal(1024);
        IntPtr itemMemory = Marshal.AllocHGlobal(Marshal.SizeOf<TabItem>());
        try
        {
            for (int i = 0; i < count; i++)
            {
                Marshal.WriteInt16(buffer, 0);
                var item = new TabItem { Mask = 1, Text = buffer, TextMax = 512 };
                Marshal.StructureToPtr(item, itemMemory, false);
                // Pointer-bearing messages stay on the owning thread; no timeout/free race.
                if (SendMessage(tab, 0x133C, new IntPtr(i), itemMemory) == IntPtr.Zero) return; // TCM_GETITEMW
                string title = Marshal.PtrToStringUni(buffer) ?? "";
                titles.Add(title);
                if (IsSignatureTitle(title)) { match = i; matches++; }
            }
        }
        finally { Marshal.FreeHGlobal(itemMemory); Marshal.FreeHGlobal(buffer); }
        if (matches != 1)
        {
            AppLog.Write("property-filter", $"unchanged matches={matches} tabs={string.Join("|", titles)}");
            return;
        }
        int active = (int)SendMessage(tab, 0x130B, IntPtr.Zero, IntPtr.Zero);
        if (active == match)
        {
            AppLog.Write("property-filter", "unchanged: signature page already active");
            return;
        }
        SendMessage(sheet, 0x0400 + 102, new IntPtr(match), IntPtr.Zero); // PSM_REMOVEPAGE, not TCM_DELETEITEM
        int after = (int)SendMessage(tab, 0x1304, IntPtr.Zero, IntPtr.Zero);
        AppLog.Write("property-filter", $"removed={after == count - 1} index={match} before={count} after={after} tabs={string.Join("|", titles)}");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TabItem { public uint Mask, State, StateMask; public IntPtr Text; public int TextMax, Image; public IntPtr Param; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public IntPtr Window; public uint Id; public UIntPtr WParam; public IntPtr LParam; public uint Time; public int X, Y; public uint Private; }
    private delegate bool EnumProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    private delegate void EventProc(IntPtr hook, uint evt, IntPtr window, int objectId, int child, uint thread, uint time);
    private delegate IntPtr HookProc(int code, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, EventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string text);
    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)] private static extern bool PostMessage(IntPtr window, uint message, UIntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessage(IntPtr sheet, uint message, IntPtr wparam, IntPtr lparam);
}
