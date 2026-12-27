using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DirTrail.Services;

internal static class FileDialogNavigation
{
    internal sealed record Target(IntPtr Window, uint Process, uint Thread, IntPtr Owner);
    internal sealed record Candidate(string Path, string Group)
    {
        public string Name => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
    }

    internal static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
        catch (IOException) { return null; }
    }

    internal static Candidate[] Deduplicate(IEnumerable<Candidate> values)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<Candidate>();
        foreach (var value in values)
            if (Normalize(value.Path) is { } path && seen.Add(path)) result.Add(value with { Path = path });
        return result.ToArray();
    }

    internal static bool SamePath(string? a, string? b) => Normalize(a) is { } first && Normalize(b) is { } second &&
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    internal static Target? CaptureForeground()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || ClassName(hwnd) != "#32770") return null;
        uint thread = GetWindowThreadProcessId(hwnd, out uint process);
        if (thread == 0 || process == Environment.ProcessId) return null;
        return new(hwnd, process, thread, GetWindow(hwnd, 4)); // GW_OWNER
    }

    internal static bool IsCurrent(Target target)
    {
        uint thread = GetWindowThreadProcessId(target.Window, out uint process);
        return thread == target.Thread && process == target.Process && ClassName(target.Window) == "#32770" &&
            GetWindow(target.Window, 4) == target.Owner && IsWindowVisible(target.Window) && IsWindowEnabled(target.Window);
    }

    internal static bool IsForeground(Target target) => IsCurrent(target) && GetForegroundWindow() == target.Window;
    internal static bool RestoreForeground(Target target) => IsCurrent(target) &&
        (IsForeground(target) || (SetForegroundWindow(target.Window) && IsForeground(target)));

    internal static bool IsSupported(Target target)
    {
        if (!IsCurrent(target)) return false;
        var children = Children(target.Window);
        return children.Any(hwnd => ClassName(hwnd) == "Address Band Root") &&
            FilenameEdit(target, children) != IntPtr.Zero;
    }

    // Runs on a worker only, with the original dialog verified before every input.
    // No clipboard, file-dialog COM replacement, or Open/Save button invocation.
    internal static void Transfer(Target target, string path, CancellationToken token, Guid request)
    {
        string destination = Normalize(path) ?? throw new ArgumentException("Invalid filesystem path.");
        var elapsed = Stopwatch.StartNew();
        void Log(string stage) => AppLog.Write("file-dialog", $"request={request:N} stage={stage} elapsedMs={elapsed.ElapsedMilliseconds}");
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (!IsForeground(target)) throw new InvalidOperationException("File dialog is no longer in the foreground.");
        }
        Check();
        IntPtr filename = FilenameEdit(target, Children(target.Window));
        if (filename == IntPtr.Zero) throw new InvalidOperationException("File name editor could not be identified.");
        string before = ReadEdit(filename);
        WaitFor(() => new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x0D, 0x47 }.All(key => (GetAsyncKeyState(key) & 0x8000) == 0), Check, "key release");

        bool AddressReady(IntPtr edit) => IsAddressEdit(target.Window, edit) && Writable(edit);
        string AddressState(IntPtr edit) => $"hwnd=0x{edit.ToInt64():X} class={ClassName(edit)} " +
            $"address={IsAddressEdit(target.Window, edit)} enabled={IsWindowEnabled(edit)} " +
            $"visible={IsWindowVisible(edit)} readOnly={(GetWindowLong(edit, -16) & 0x800) != 0}";

        IntPtr OpenAddress()
        {
            Check();
            IntPtr edit = Focused(target);
            // Returning from the picker can leave focus on an address editor
            // that is not yet visible or writable. Request edit mode again.
            if (!AddressReady(edit))
            {
                Log($"address-edit-request {AddressState(edit)}");
                SendKeys(target, new[] { Key(0x12), Key(0x44), Key(0x44, true), Key(0x12, true) }); // Alt+D
                try
                {
                    WaitFor(() => AddressReady(Focused(target)), Check, "writable address editor focus");
                }
                catch (TimeoutException)
                {
                    Log($"address-edit-timeout {AddressState(Focused(target))}");
                    throw;
                }
            }
            Check();
            edit = Focused(target);
            if (!AddressReady(edit)) throw new InvalidOperationException($"Address editor is not writable. {AddressState(edit)}");
            return edit;
        }

        IntPtr address = OpenAddress();
        Log("address-ready");
        if (!SamePath(ReadEdit(address), destination))
        {
            Check();
            if (Focused(target) != address || !AddressReady(address)) throw new InvalidOperationException($"Address focus or writability changed. {AddressState(Focused(target))}");
            if (SendWrite(address, 0x000C, UIntPtr.Zero, destination, 3, 1000, out UIntPtr result) == IntPtr.Zero || result == UIntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Address write failed.");
            if (!SamePath(ReadEdit(address), destination)) throw new InvalidOperationException("Address editor did not accept the folder.");
            Check();
            if (Focused(target) != address || !AddressReady(address)) throw new InvalidOperationException($"Address focus or writability changed before navigation. {AddressState(Focused(target))}");
            SendKeys(target, new[] { Key(0x0D), Key(0x0D, true) });
            Log("navigation-requested");
            WaitFor(() => !IsAddressEdit(target.Window, Focused(target)), Check, "navigation completion");
            address = OpenAddress();
            if (!SamePath(ReadEdit(address), destination)) throw new InvalidOperationException("Observed destination does not match the selected folder.");
        }
        Check();
        Log("destination-verified");
        IntPtr after = FilenameEdit(target, Children(target.Window));
        if (after == IntPtr.Zero || !string.Equals(before, ReadEdit(after), StringComparison.Ordinal))
            throw new InvalidOperationException("File name changed during navigation.");
        Check();
        // Restore focus to the verified filename control without pressing Enter/Escape again.
        // WM_NEXTDLGCTL only changes focus; it never invokes the default button.
        if (IsChild(target.Window, after) && ClassName(after) == "Edit")
            SendNative(target.Window, 0x0028, (UIntPtr)(ulong)after.ToInt64(), new IntPtr(1), 3, 1000, out _);
        Log("complete");
    }

    private static void WaitFor(Func<bool> condition, Action check, string stage)
    {
        var clock = Stopwatch.StartNew();
        do { check(); if (condition()) return; Thread.Sleep(40); } while (clock.ElapsedMilliseconds < 5000);
        throw new TimeoutException(stage);
    }

    private static IntPtr[] Children(IntPtr hwnd)
    {
        var children = new List<IntPtr>();
        EnumChildWindows(hwnd, (child, _) => { children.Add(child); return true; }, IntPtr.Zero);
        return children.ToArray();
    }

    private static IntPtr FilenameEdit(Target target, IntPtr[] children)
    {
        var found = new HashSet<IntPtr>();
        foreach (IntPtr edit in children)
        {
            if (ClassName(edit) != "Edit" || !IsWindowVisible(edit) || IsAddressEdit(target.Window, edit)) continue;
            bool legacy = false;
            for (IntPtr parent = edit; parent != IntPtr.Zero && parent != target.Window; parent = GetParent(parent))
            {
                string cls = ClassName(parent);
                if (GetDlgCtrlID(parent) == 1148 && cls is "Edit" or "ComboBox" or "ComboBoxEx32") { legacy = true; break; }
            }
            // On the tested save dialogs the native chain is Edit(1001) >
            // ComboBox > FloatNotifySink, NOT AppControlHost. FileNameControlHost
            // is its UIA ancestor. Use UIA rather than guessing by edit ID alone.
            if (legacy || (GetDlgCtrlID(edit) == 1001 && HasFilenameHost(edit)))
            {
                found.Add(edit);
                AppLog.Write("file-dialog", $"filename layout={(legacy ? "Combo1148" : "FileNameControlHost1001")} hwnd=0x{edit.ToInt64():X}");
            }
        }
        AppLog.Write("file-dialog", $"filename candidates={found.Count} pid={target.Process}");
        return found.Count == 1 ? found.Single() : IntPtr.Zero;
    }

    private static bool IsAddressEdit(IntPtr dialog, IntPtr hwnd)
    {
        if (ClassName(hwnd) != "Edit" || !IsChild(dialog, hwnd)) return false;
        for (int i = 0; i < 24 && hwnd != IntPtr.Zero && hwnd != dialog; i++, hwnd = GetParent(hwnd))
            if (ClassName(hwnd) is "Address Band Root" or "Breadcrumb Parent") return true;
        return false;
    }
    private static bool Writable(IntPtr hwnd) => IsWindowEnabled(hwnd) && IsWindowVisible(hwnd) && (GetWindowLong(hwnd, -16) & 0x800) == 0;
    private static string ClassName(IntPtr hwnd)
    {
        var text = new StringBuilder(256);
        return hwnd != IntPtr.Zero && GetClassName(hwnd, text, text.Capacity) > 0 ? text.ToString() : "";
    }
    private static IntPtr Focused(Target target)
    {
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(target.Thread, ref info) ? info.Focus : IntPtr.Zero;
    }
    private static string ReadEdit(IntPtr hwnd)
    {
        if (ClassName(hwnd) != "Edit") throw new InvalidOperationException("Not an Edit control.");
        var text = new StringBuilder(32768);
        if (SendRead(hwnd, 0x000D, (UIntPtr)(uint)text.Capacity, text, 3, 1000, out UIntPtr result) == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Reading edit failed.");
        if (result.ToUInt64() >= (ulong)text.Capacity - 1) throw new InvalidOperationException("Edit text may be truncated.");
        return text.ToString();
    }

    // UIAutomationClient.h: partial IUIAutomation/IUIAutomationElement vtables,
    // using only ElementFromHandle, raw parent traversal, and property reads.
    private static bool HasFilenameHost(IntPtr hwnd)
    {
        object? instance = null; IAutomationElement? element = null; IAutomationWalker? walker = null;
        try
        {
            instance = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"))!);
            if (instance is not IAutomation automation) return false;
            automation.ElementFromHandle(hwnd, out element);
            automation.GetRawViewWalker(out walker);
            for (int i = 0; i < 24 && element is not null; i++)
            {
                if (element.GetCurrentPropertyValue(30011) as string == "FileNameControlHost" &&
                    element.GetCurrentPropertyValue(30012) as string == "AppControlHost") return true;
                walker.GetParentElement(element, out IAutomationElement? parent);
                Marshal.ReleaseComObject(element);
                element = parent;
            }
            return false;
        }
        catch (COMException ex) { AppLog.Write("file-dialog", "filename host UIA lookup failed", ex); return false; }
        finally
        {
            if (element is not null) Marshal.ReleaseComObject(element);
            if (walker is not null) Marshal.ReleaseComObject(walker);
            if (instance is not null) Marshal.ReleaseComObject(instance);
        }
    }
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAutomation
    {
        void Slot0(); void Slot1(); void Slot2();
        void ElementFromHandle(IntPtr hwnd, [MarshalAs(UnmanagedType.Interface)] out IAutomationElement element);
        void Slot4(); void Slot5(); void Slot6(); void Slot7(); void Slot8(); void Slot9(); void Slot10(); void Slot11(); void Slot12();
        void GetRawViewWalker([MarshalAs(UnmanagedType.Interface)] out IAutomationWalker walker);
    }
    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAutomationElement
    {
        void Slot0(); void Slot1(); void Slot2(); void Slot3(); void Slot4(); void Slot5(); void Slot6();
        [return: MarshalAs(UnmanagedType.Struct)] object GetCurrentPropertyValue(int propertyId);
    }
    [ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAutomationWalker
    {
        void GetParentElement([MarshalAs(UnmanagedType.Interface)] IAutomationElement element,
            [MarshalAs(UnmanagedType.Interface)] out IAutomationElement? parent);
    }

    private static Input Key(ushort key, bool up = false) => new() { Type = 1, Data = new() { Keyboard = new() { VirtualKey = key, Flags = up ? 2u : 0u } } };
    private static void SendKeys(Target target, Input[] items)
    {
        if (!IsForeground(target)) throw new InvalidOperationException("File dialog lost foreground.");
        if (SendInput((uint)items.Length, items, Marshal.SizeOf<Input>()) != items.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Input could not be delivered.");
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo { public uint Size, Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public Rect CaretRect; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputUnion Data; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public KeyboardInput Keyboard; [FieldOffset(0)] public MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput { public ushort VirtualKey, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y; public uint MouseData, Flags, Time; public UIntPtr Extra; }
    private delegate bool EnumProc(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hwnd, EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] input, int size);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SendRead(IntPtr hwnd, uint message, UIntPtr wparam, StringBuilder text, uint flags, uint timeout, out UIntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SendWrite(IntPtr hwnd, uint message, UIntPtr wparam, string text, uint flags, uint timeout, out UIntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)] private static extern IntPtr SendNative(IntPtr hwnd, uint message, UIntPtr wparam, IntPtr lparam, uint flags, uint timeout, out UIntPtr result);
}
