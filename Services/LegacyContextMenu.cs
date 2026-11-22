using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

// Native classic Shell menu; this is not Windows 11's packaged ExplorerCommand menu.
internal static partial class LegacyContextMenu
{
    internal sealed record Entry(string Verb, string Title, bool Enabled, uint CommandId = 0);
    // Registry catalog names and IContextMenu canonical verbs can differ.
    // Only bridge the observed shortcut alias; never guess by a translated title.
    internal static Entry? FindPinnedEntry(Entry[] entries, string verb, string[] paths)
    {
        var exact = Array.Find(entries, entry => entry.Verb.Equals(verb, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        if (!verb.Equals("OpenFileLocation", StringComparison.OrdinalIgnoreCase) || paths.Length == 0 ||
            !Array.TrueForAll(paths, path => System.IO.Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase)))
            return null;
        return Array.Find(entries, entry => entry.Verb.Equals("opencontaining", StringComparison.OrdinalIgnoreCase));
    }
    internal static async System.Threading.Tasks.Task<Entry[]> GetEntriesAsync(string[] paths, bool backgroundSubmenu = false)
    {
        var snapshot = (string[])paths.Clone();
        Entry[] Query()
        {
            var entries = new List<Entry>();
            Show(snapshot, IntPtr.Zero, false, collected: entries);
            return entries.ToArray();
        }
        var found = await (backgroundSubmenu ? ShellWorkLimits.SubmenuQueryAsync(Query) : ShellWorkLimits.QueryAsync(Query));
        await MenuDiscoveryStore.RememberAsync(false,
            System.Linq.Enumerable.Select(found, entry => new MenuCandidate(entry.Verb, entry.Title)));
        return found;
    }
    internal static System.Threading.Tasks.Task InvokePinnedAsync(string[] paths, IntPtr owner, string verb)
    {
        var snapshot = (string[])paths.Clone();
        if (verb.Equals("properties", StringComparison.OrdinalIgnoreCase))
            return ShellProperties.ShowAsync(snapshot, owner);
        return ShowAsync(snapshot, verb, validateVerb: true);
    }

    internal static System.Threading.Tasks.Task ShowAsync(string[] paths, string? verb = null, bool validateVerb = false, IntPtr applicationOwner = default)
    {
        var snapshot = (string[])paths.Clone();
        return ShowCommandAsync(snapshot, verb, validateVerb, applicationOwner);
    }
    internal static System.Threading.Tasks.Task InvokeRecycleItemsAsync(byte[][] itemIds, string verb, IntPtr owner, string? restoreTraceId = null)
        => ShowCommandAsync(Array.Empty<string>(), verb, verb != "undelete", owner, itemIds, restoreTraceId);

    private static System.Threading.Tasks.Task ShowCommandAsync(string[] paths, string? verb, bool validateVerb,
        IntPtr applicationOwner, byte[][]? itemIds = null, string? restoreTraceId = null)
    {
        GetCursorPos(out Point location);
        return ShellWorkLimits.CommandAsync(() =>
        {
            // Never subclass the WinUI HWND from another thread.
            IntPtr window = CreateWindowEx(0x80, "STATIC", "DirTrail Shell", 0x80000000,
                location.X, location.Y, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (window == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            try { Show(paths, window, true, verb, validateVerb: validateVerb, position: location, applicationOwner: applicationOwner, itemIds: itemIds, restoreTraceId: restoreTraceId); return true; }
            finally { DestroyWindow(window); }
        });
    }
    internal static void ShowPropertiesCore(string[] paths, IntPtr owner)
        => Show(paths, owner, verb: "properties", retainApartment: true);

    private static void Show(string[] paths, IntPtr owner, bool display = true, string? verb = null,
        List<Entry>? collected = null, bool validateVerb = false, Point? position = null, IntPtr applicationOwner = default, bool retainApartment = false, Session? session = null,
        byte[][]? itemIds = null, string? restoreTraceId = null)
    {
        if (paths.Length == 0 && (itemIds is null || itemIds.Length == 0)) return;
        // Properties diagnostics are deliberately normal logs: a Shell error dialog
        // can be displayed even when InvokeCommand returns successfully.
        bool traceProperties = string.Equals(verb, "properties", StringComparison.OrdinalIgnoreCase);
        string traceId = traceProperties ? Guid.NewGuid().ToString("N")[..8] : "";
        var timer = traceProperties ? System.Diagnostics.Stopwatch.StartNew() : null;
        string stage = "begin";
        void Trace(string message)
        {
            if (traceProperties) AppLog.Write("shell-properties",
                $"id={traceId} elapsedMs={timer!.ElapsedMilliseconds} thread={GetCurrentThreadId()} stage={stage} {message}");
        }
        Trace($"count={paths.Length} owner=0x{owner.ToInt64():X} apartment={System.Threading.Thread.CurrentThread.GetApartmentState()}");
        var pidls = new List<IntPtr>();
        IShellItemArray? array = null;
        object? menuObject = null;
        IntPtr popup = IntPtr.Zero;
        bool subclassed = false;
        SubclassProc? handler = null;
        try
        {
            if (itemIds is not null)
                foreach (var id in itemIds)
                {
                    IntPtr pidl = Marshal.AllocCoTaskMem(id.Length);
                    pidls.Add(pidl);
                    Marshal.Copy(id, 0, pidl, id.Length);
                }
            foreach (string path in paths)
            {
                stage = "parse";
                Trace($"input={path}");
                int parseHr = SHParseDisplayName(path, IntPtr.Zero, out IntPtr pidl, 0, out _);
                Trace($"hr=0x{parseHr:X8} pidlNonNull={pidl != IntPtr.Zero}");
                Marshal.ThrowExceptionForHR(parseHr);
                pidls.Add(pidl);
                if (traceProperties)
                {
                    // SIGDN_DESKTOPABSOLUTEPARSING: inspect the already-created PIDL,
                    // without an extra File.Exists/Directory.Exists network probe.
                    IntPtr parsedName = IntPtr.Zero;
                    try
                    {
                        int nameHr = SHGetNameFromIDList(pidl, 0x80028000, out parsedName);
                        Trace($"resolvedHr=0x{nameHr:X8} resolved={Marshal.PtrToStringUni(parsedName)}");
                    }
                    catch (Exception ex) { Trace($"resolve-diagnostic-failed hr=0x{ex.HResult:X8}"); }
                    finally { if (parsedName != IntPtr.Zero) Marshal.FreeCoTaskMem(parsedName); }
                }
            }
            Guid iid = typeof(IContextMenu).GUID;
            IntPtr pointer;
            Guid bhid = new("3981E225-F559-11D3-8E3A-00C04F6837D5");
            // Keep the existing property-sheet route and mixed-parent selection support.
            bool commonParent = itemIds is null && !traceProperties && Array.TrueForAll(paths, path =>
                string.Equals(System.IO.Path.GetDirectoryName(path), System.IO.Path.GetDirectoryName(paths[0]), StringComparison.OrdinalIgnoreCase));
            if (itemIds is not null && verb == "undelete")
            {
                Guid itemIid = typeof(IRecycleShellItem).GUID;
                for (int i = 0; i < pidls.Count; i++)
                {
                    AppLog.Write("recycle-restore", $"id={restoreTraceId} stage=bind item={i + 1}/{pidls.Count}");
                    Marshal.ThrowExceptionForHR(SHCreateItemFromIDList(pidls[i], ref itemIid, out var item));
                    try { item.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out pointer); }
                    finally { Marshal.ReleaseComObject(item); }
                    try { menuObject = Marshal.GetObjectForIUnknown(pointer); }
                    finally { Marshal.Release(pointer); }
                    IntPtr restoreVerb = Marshal.StringToCoTaskMemAnsi(verb);
                    try
                    {
                        var info = new InvokeInfo { Size = Marshal.SizeOf<InvokeInfo>(), Window = owner, Verb = restoreVerb, Show = 1 };
                        var restoreTimer = System.Diagnostics.Stopwatch.StartNew();
                        AppLog.Write("recycle-restore", $"id={restoreTraceId} stage=invoke item={i + 1}/{pidls.Count} verb={verb}");
                        using var dialogTrace = new RestoreDialogTrace(owner, restoreTraceId, i + 1, pidls.Count);
                        int hr = ((IContextMenu)menuObject).InvokeCommand(ref info);
                        AppLog.Write("recycle-restore", $"id={restoreTraceId} stage=invoke-return item={i + 1}/{pidls.Count} hr=0x{hr:X8} elapsedMs={restoreTimer.ElapsedMilliseconds}");
                        Marshal.ThrowExceptionForHR(hr);
                        PumpOwnedWindows(owner);
                        AppLog.Write("recycle-restore", $"id={restoreTraceId} stage=dialog-pump-ended item={i + 1}/{pidls.Count} elapsedMs={restoreTimer.ElapsedMilliseconds}");
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(restoreVerb);
                        Marshal.ReleaseComObject(menuObject);
                        menuObject = null;
                    }
                }
                return;
            }
            if (commonParent && TryCreateDefaultMenu(pidls, owner, ref iid, out pointer))
                Trace("created-default-context-menu");
            else
            {
                Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out array));
                array.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out pointer);
            }
            try { menuObject = Marshal.GetObjectForIUnknown(pointer); }
            finally { Marshal.Release(pointer); }
            var menu = (IContextMenu)menuObject;
            popup = CreatePopupMenu();
            if (popup == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            stage = "query-context-menu";
            int queryHr = menu.QueryContextMenu(popup, 0, 1, 0x7FFF, 0);
            Trace($"hr=0x{queryHr:X8} menuItems={GetMenuItemCount(popup)}");
            if (AppLog.DetailedLogging && (collected is not null || session is not null))
                AppLog.Write("legacy-menu-detail", $"Query popup=0x{popup:X} selectedCount={paths.Length} hr=0x{queryHr:X8} items={GetMenuItemCount(popup)}");
            Marshal.ThrowExceptionForHR(queryHr);
            if (collected is not null || validateVerb || session is not null)
            {
                var available = collected ?? new List<Entry>();
                CollectEntries(menu, menuObject, popup, "", available, true, 0, session is not null);
                if (session is not null) { session.Run(menu, available.ToArray(), owner); return; }
                if (validateVerb && !available.Exists(entry => entry.Enabled &&
                    entry.Verb.Equals(verb, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(UiText.Get("SelectionCommandUnavailable"));
            }
            if (!display) return;
            if (verb is not null)
            {
                IntPtr ansi = Marshal.StringToCoTaskMemAnsi(verb), unicode = Marshal.StringToCoTaskMemUni(verb);
                try
                {
                    var info = new InvokeInfo { Size = Marshal.SizeOf<InvokeInfo>(), Mask = 0x00004000 | 0x100,
                        Window = owner, Verb = ansi, VerbW = unicode, Show = 1 };
                    stage = "invoke";
                    Trace($"begin verb={verb} mask=0x{info.Mask:X8} structSize={info.Size}");
                    Marshal.ThrowExceptionForHR(menu.InvokeCommand(ref info));
                    Trace("returned-without-COM-error (does-not-confirm-property-dialog)");
                    stage = "pump";
                    Trace("begin");
                    if (!retainApartment) PumpOwnedWindows(owner);
                    Trace(retainApartment ? "persistent-apartment" : "end");
                }
                finally { Marshal.FreeCoTaskMem(ansi); Marshal.FreeCoTaskMem(unicode); }
                return;
            }
            var menu3 = menuObject as IContextMenu3;
            var menu2 = menuObject as IContextMenu2;
            handler = (hwnd, message, wparam, lparam, id, data) =>
            {
                if (message is 0x117 or 0x120 || ((message is 0x2B or 0x2C) && wparam == IntPtr.Zero))
                {
                    try
                    {
                        if (menu3 is not null && menu3.HandleMenuMsg2(message, wparam, lparam, out IntPtr result) >= 0) return result;
                        if (menu2 is not null && menu2.HandleMenuMsg(message, wparam, lparam) >= 0) return IntPtr.Zero;
                    }
                    catch (Exception) { }
                }
                return DefSubclassProc(hwnd, message, wparam, lparam);
            };
            subclassed = SetWindowSubclass(owner, handler, 0x4D464D, UIntPtr.Zero);
            if (!subclassed) throw new InvalidOperationException(UiText.Get("WindowsMenuUnavailable"));
            Point point = position ?? default;
            ShowWindow(owner, 4);
            SetForegroundWindow(owner);
            uint command = TrackPopupMenuEx(popup, 0x0100 | 0x0002, point.X, point.Y, owner, IntPtr.Zero);
            ShowWindow(owner, 0);
            if (command == 0) return;
            // The native menu's Properties entry uses the same dedicated route.
            if (applicationOwner != IntPtr.Zero)
            {
                IntPtr verbText = Marshal.AllocCoTaskMem(2048);
                try
                {
                    Marshal.WriteInt16(verbText, 0);
                    if (menu.GetCommandString((UIntPtr)(command - 1), 4, IntPtr.Zero, verbText, 1024) >= 0 &&
                        string.Equals(Marshal.PtrToStringUni(verbText), "properties", StringComparison.OrdinalIgnoreCase))
                    {
                        _ = ShellProperties.ShowAsync(paths, applicationOwner).ContinueWith(done =>
                        {
                            if (done.Exception is { } error) AppLog.Write("shell-properties", "native-menu launch failed", error);
                        }, System.Threading.Tasks.TaskScheduler.Default);
                        return;
                    }
                }
                finally { Marshal.FreeCoTaskMem(verbText); }
            }
            var invoke = new InvokeInfo { Size = Marshal.SizeOf<InvokeInfo>(), Mask = 0x00004000 | 0x20000000 | 0x100,
                Window = owner, Verb = (IntPtr)(command - 1), VerbW = (IntPtr)(command - 1), Show = 1, Point = point };
            Marshal.ThrowExceptionForHR(menu.InvokeCommand(ref invoke));
            PumpOwnedWindows(owner);
        }
        catch (Exception ex)
        {
            if (traceProperties) AppLog.Write("shell-properties",
                $"id={traceId} stage={stage} elapsedMs={timer!.ElapsedMilliseconds} hr=0x{ex.HResult:X8}", ex);
            throw;
        }
        finally
        {
            Trace("cleanup");
            if (subclassed && handler is not null) RemoveWindowSubclass(owner, handler, 0x4D464D);
            if (popup != IntPtr.Zero) DestroyMenu(popup);
            if (menuObject is not null) Marshal.FinalReleaseComObject(menuObject);
            if (array is not null) Marshal.FinalReleaseComObject(array);
            foreach (var pidl in pidls) Marshal.FreeCoTaskMem(pidl);
            GC.KeepAlive(handler);
        }
    }

    private static void CollectEntries(IContextMenu menu, object owner, IntPtr popup, string prefix,
        List<Entry> entries, bool parentEnabled, int depth, bool includeTransient = false)
    {
        void Log(string message)
        {
            if (AppLog.DetailedLogging)
                AppLog.Write("legacy-menu-detail", $"popup=0x{popup:X} depth={depth} {message}");
        }
        if (depth > 4) { Log("skip=depth-limit"); return; }
        int rawCount = GetMenuItemCount(popup);
        Log($"Begin items={rawCount} collected={entries.Count}");
        int count = Math.Min(rawCount, 256);
        for (uint index = 0; index < count && entries.Count < 512; index++)
        {
            IntPtr text = Marshal.AllocCoTaskMem(2048);
            try
            {
                Marshal.WriteInt16(text, 0);
                var item = new MenuItemInfo { Size = (uint)Marshal.SizeOf<MenuItemInfo>(),
                    Mask = 0x147, Text = text, TextLength = 1023 };
                if (!GetMenuItemInfo(popup, index, true, ref item))
                { Log($"index={index} skip=item-info-failed"); continue; }
                if ((item.Type & 0x800) != 0) continue; // Separator, not a command.
                string title = (Marshal.PtrToStringUni(text) ?? "").Split('\t')[0]
                    .Replace("&&", "\0").Replace("&", "").Replace("\0", "&");
                Log($"index={index} id={item.Id} title={prefix + title} state=0x{item.State:X} submenu={item.SubMenu != IntPtr.Zero}");
                if (title.Length == 0) { Log($"index={index} skip=empty-title"); continue; }
                bool enabled = parentEnabled && (item.State & 3) == 0;
                if (item.SubMenu != IntPtr.Zero)
                {
                    // Populate lazily-created submenus before collecting stable verbs.
                    if (owner is IContextMenu3 menu3) menu3.HandleMenuMsg2(0x117, item.SubMenu, (IntPtr)index, out _);
                    else if (owner is IContextMenu2 menu2) menu2.HandleMenuMsg(0x117, item.SubMenu, (IntPtr)index);
                    CollectEntries(menu, owner, item.SubMenu, prefix + title + " › ", entries, enabled, depth + 1, includeTransient);
                    continue;
                }
                if (item.Id is 0 or > 0x7FFF) { Log($"index={index} skip=command-id-range"); continue; }
                Marshal.WriteInt16(text, 0);
                try
                {
                    int hr = menu.GetCommandString((UIntPtr)(item.Id - 1), 4, IntPtr.Zero, text, 1024);
                    if (hr < 0) { Log($"index={index} verb-failed hr=0x{hr:X8}"); Marshal.WriteInt16(text, 0); if (!includeTransient) continue; }
                }
                catch (COMException ex) { Log($"index={index} verb-exception hr=0x{ex.HResult:X8}"); Marshal.WriteInt16(text, 0); if (!includeTransient) continue; }
                string verb = Marshal.PtrToStringUni(text) ?? "";
                if (verb.Length == 0)
                {
                    if (!includeTransient) { Log($"index={index} skip=empty-verb"); continue; }
                    verb = "session-command:" + item.Id;
                }
                if (entries.Exists(e => e.Verb.Equals(verb, StringComparison.OrdinalIgnoreCase)))
                { Log($"index={index} skip=duplicate-verb verb={verb}"); continue; }
                entries.Add(new(verb, prefix + title, enabled, item.Id));
                Log($"index={index} accepted verb={verb} enabled={enabled}");
            }
            finally { Marshal.FreeCoTaskMem(text); }
        }
        Log($"End collected={entries.Count} itemLimit={rawCount > 256} entryLimit={entries.Count >= 512}");
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MenuItemInfo
    {
        public uint Size, Mask, Type, State, Id;
        public IntPtr SubMenu, CheckedBitmap, UncheckedBitmap, ItemData, Text;
        public uint TextLength;
        public IntPtr Bitmap;
    }
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMenuItemInfoW")]
    private static extern bool GetMenuItemInfo(IntPtr menu, uint item, bool byPosition, ref MenuItemInfo info);

    // Some handlers return with a modeless property window. Keep its STA alive and pumping.
    private static void PumpOwnedWindows(IntPtr owner)
    {
        bool HasWindow()
        {
            bool found = false;
            EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
            { if (window != owner && IsWindowVisible(window)) found = true; return true; }, IntPtr.Zero);
            return found;
        }
        while (HasWindow())
        {
            while (PeekMessage(out var message, IntPtr.Zero, 0, 0, 1))
            {
                if (message.Id == 0x12) return;
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
            MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, 100, 0x04FF, 0x0004);
        }
    }
    private delegate bool EnumProc(IntPtr window, IntPtr parameter);
    [StructLayout(LayoutKind.Sequential)] private struct Message
    { public IntPtr Window; public uint Id; public UIntPtr WParam; public IntPtr LParam; public uint Time; public Point Position; public uint Private; }
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out Message message, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern IntPtr DispatchMessage(ref Message message);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr handles, uint timeout, uint mask, uint flags);

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct InvokeInfo
    {
        public int Size; public uint Mask; public IntPtr Window, Verb, Parameters, Directory;
        public int Show; public uint HotKey; public IntPtr Icon, Title, VerbW, ParametersW, DirectoryW, TitleW; public Point Point;
    }
    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray { void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result); }
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRecycleShellItem { void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result); }
    [DllImport("shell32.dll")] private static extern int SHCreateItemFromIDList(IntPtr pidl, ref Guid iid, out IRecycleShellItem item);
    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(UIntPtr id, uint flags, IntPtr reserved, IntPtr text, uint max);
    }
    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        void InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(UIntPtr id, uint flags, IntPtr reserved, IntPtr text, uint max);
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr wparam, IntPtr lparam);
    }
    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        void InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(UIntPtr id, uint flags, IntPtr reserved, IntPtr text, uint max);
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr wparam, IntPtr lparam);
        [PreserveSig] int HandleMenuMsg2(uint message, IntPtr wparam, IntPtr lparam, out IntPtr result);
    }
    private delegate IntPtr SubclassProc(IntPtr window, uint message, IntPtr wparam, IntPtr lparam, UIntPtr id, UIntPtr data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint nameType, out IntPtr name);
    [DllImport("shell32.dll")] private static extern int SHCreateShellItemArrayFromIDLists(uint count, [In] IntPtr[] pidls, out IShellItemArray array);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner, IntPtr parameters);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint extended, string className, string title, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr window, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr window, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
}
