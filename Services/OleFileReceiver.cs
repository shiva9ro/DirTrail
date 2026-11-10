using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;

namespace DirTrail.Services;

internal sealed class NativeDropTargetData
{
    public string[] Paths { get; }
    public VirtualFileDropService.VirtualFileDescriptor[] VirtualDescriptors { get; }
    public IDataObject? VirtualDataObject { get; }
    public bool IsDelayedDrop { get; }

    public bool IsVirtual => VirtualDescriptors.Length > 0;
    public int Count => IsDelayedDrop ? 1 : (IsVirtual ? VirtualDescriptors.Length : Paths.Length);

    public NativeDropTargetData(string[] paths)
    {
        Paths = paths ?? Array.Empty<string>();
        VirtualDescriptors = Array.Empty<VirtualFileDropService.VirtualFileDescriptor>();
        VirtualDataObject = null;
        IsDelayedDrop = false;
    }

    public NativeDropTargetData(VirtualFileDropService.VirtualFileDescriptor[] descriptors, IDataObject dataObject)
    {
        Paths = Array.Empty<string>();
        VirtualDescriptors = descriptors ?? Array.Empty<VirtualFileDropService.VirtualFileDescriptor>();
        VirtualDataObject = dataObject;
        IsDelayedDrop = false;
    }

    public static NativeDropTargetData CreateDelayed(IDataObject data) => new(data);

    private NativeDropTargetData(IDataObject data)
    {
        Paths = Array.Empty<string>();
        VirtualDescriptors = Array.Empty<VirtualFileDropService.VirtualFileDescriptor>();
        VirtualDataObject = data;
        IsDelayedDrop = true;
    }

    public static readonly NativeDropTargetData Empty = new(Array.Empty<string>());
}

internal sealed class OleFileReceiver : IDisposable
{
    private readonly List<IntPtr> _registered = new();
    private readonly Target _target;
    private bool _initialized;
    internal static void Log(string text) => AppLog.Write("native-drop", text);

    internal OleFileReceiver(IntPtr owner, Func<DropPoint, NativeDropTargetData, uint, uint, uint> hover,
        Func<DropPoint, NativeDropTargetData, uint, uint, bool> drop, Action leave)
    {
        _target = new Target(hover, drop, leave);
        int hr = OleInitialize(IntPtr.Zero);
        Log($"Init PID={Environment.ProcessId} apartment={Thread.CurrentThread.GetApartmentState()} OleInitialize=0x{hr:X8}");
        Marshal.ThrowExceptionForHR(hr);
        _initialized = true;
        try
        {
            var handles = new List<IntPtr> { owner };
            uint ownerThread = GetWindowThreadProcessId(owner, out _);
            EnumChildWindows(owner, (window, parameter) =>
            {
                var name = new StringBuilder(256);
                GetClassName(window, name, name.Capacity);
                string type = name.ToString();
                Log($"Child hwnd=0x{window.ToInt64():X} class={type}");
                if (GetWindowThreadProcessId(window, out _) == ownerThread &&
                    (type.Contains("InputSite") || type.Contains("DesktopChildSiteBridge"))) handles.Add(window);
                return true;
            }, IntPtr.Zero);
            foreach (var window in handles)
            {
                hr = RegisterDragDrop(window, _target);
                // Only replace registrations on this window's known input hosts.
                // XAML AllowDrop is disabled before this takeover.
                if (hr == unchecked((int)0x80040101))
                {
                    int revoked = RevokeDragDrop(window);
                    Log($"Revoke WinUI hwnd=0x{window.ToInt64():X} hr=0x{revoked:X8}");
                    Marshal.ThrowExceptionForHR(revoked);
                    hr = RegisterDragDrop(window, _target);
                }
                Log($"Register hwnd=0x{window.ToInt64():X} hr=0x{hr:X8}");
                Marshal.ThrowExceptionForHR(hr);
                _registered.Add(window);
            }
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        foreach (var window in _registered) RevokeDragDrop(window);
        _registered.Clear();
        if (_initialized) { OleUninitialize(); _initialized = false; }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Target : INativeDropTarget
    {
        private readonly Func<DropPoint, NativeDropTargetData, uint, uint, uint> _hover;
        private readonly Func<DropPoint, NativeDropTargetData, uint, uint, bool> _drop;
        private NativeDropTargetData _data = NativeDropTargetData.Empty;
        private uint _allowed;
        private readonly Action _leave;
        internal Target(Func<DropPoint, NativeDropTargetData, uint, uint, uint> hover,
            Func<DropPoint, NativeDropTargetData, uint, uint, bool> drop, Action leave)
        { _hover = hover; _drop = drop; _leave = leave; }

        public int DragEnter(IDataObject data, uint keys, DropPoint point, ref uint effect)
        {
            _data = NativeDropTargetData.Empty; _allowed = effect;
            try
            {
                _data = ReadDropData(data, "DragEnter");
                effect = _hover(point, _data, keys, _allowed);
                Log($"DragEnter count={_data.Count} virtual={_data.IsVirtual} delayed={_data.IsDelayedDrop} offered={_allowed} accepted={effect}");
            }
            catch (Exception ex) { effect = 0; Log("DragEnter " + ex); }
            return 0;
        }

        public int DragOver(uint keys, DropPoint point, ref uint effect)
        {
            try { effect = _hover(point, _data, keys, _allowed); }
            catch (Exception ex) { effect = 0; Log("DragOver " + ex.Message); }
            return 0;
        }

        public int DragLeave()
        {
            _data = NativeDropTargetData.Empty;
            try { _leave(); } catch (Exception ex) { Log("DragLeave " + ex.Message); }
            Log("DragLeave"); return 0;
        }

        public int Drop(IDataObject data, uint keys, DropPoint point, ref uint effect)
        {
            effect = 0;
            try
            {
                var dropData = _data.IsDelayedDrop ? NativeDropTargetData.CreateDelayed(data) :
                    _data.IsVirtual ? new NativeDropTargetData(_data.VirtualDescriptors, data) : ReadDropData(data, "Drop");
                uint chosen = _hover(point, dropData, keys, _allowed);
                if (chosen != 0 && _drop(point, dropData, keys, chosen)) effect = chosen;
                Log($"Drop count={dropData.Count} virtual={dropData.IsVirtual} delayed={dropData.IsDelayedDrop} completedEffect={effect}");
            }
            catch (Exception ex) { Log("Drop " + ex); }
            finally
            {
                _data = NativeDropTargetData.Empty;
                try { _leave(); } catch (Exception ex) { Log("Drop cleanup " + ex.Message); }
            }
            return 0;
        }
    }

    private static NativeDropTargetData ReadDropData(IDataObject data, string phase)
    {
        LogAvailableFormats(data, phase);

        bool hasHDropSupport = false;
        var paths = ReadPaths(data, phase, out hasHDropSupport);
        if (paths.Length > 0) return new NativeDropTargetData(paths);

        try
        {
            var descriptors = VirtualFileDropService.ReadDescriptors(data);
            if (descriptors.Length > 0)
            {
                Log($"Receive {phase} VirtualDescriptors count={descriptors.Length}");
                return new NativeDropTargetData(descriptors, data);
            }
        }
        catch (Exception ex)
        {
            Log($"Receive {phase} ReadDescriptors failed: {ex.Message}");
        }

        // A failed GetData alone is not evidence of asynchronous support.
        if (hasHDropSupport && OleDropTransfer.GetAsyncCapability(data) is not null)
            return NativeDropTargetData.CreateDelayed(data);

        return NativeDropTargetData.Empty;
    }

    private static void LogAvailableFormats(IDataObject data, string phase)
    {
        try
        {
            var enumerator = data.EnumFormatEtc(DATADIR.DATADIR_GET);
            if (enumerator is null) return;
            try
            {
                var formats = new FORMATETC[1];
                int[] fetched = new int[1];
                var list = new List<string>();
                while (list.Count < 256 && enumerator.Next(1, formats, fetched) == 0 && fetched[0] == 1)
                {
                    try { list.Add($"{FormatName(formats[0].cfFormat)}[tymed={(int)formats[0].tymed},index={formats[0].lindex},aspect={formats[0].dwAspect}]"); }
                    finally { if (formats[0].ptd != IntPtr.Zero) Marshal.FreeCoTaskMem(formats[0].ptd); }
                }
                Log($"AvailableFormats {phase}: {string.Join(", ", list)}");
            }
            finally { if (Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator); }
        }
        catch (Exception ex)
        {
            Log($"AvailableFormats {phase} enum failed: {ex.Message}");
        }
    }

    private static string FormatName(short cfFormat)
    {
        if (cfFormat == 15) return "CF_HDROP(15)";
        if (cfFormat == 1) return "CF_TEXT(1)";
        if (cfFormat == 13) return "CF_UNICODETEXT(13)";
        var sb = new StringBuilder(256);
        if (GetClipboardFormatName((ushort)cfFormat, sb, sb.Capacity) > 0)
            return $"{sb}({cfFormat})";
        return $"Unknown({cfFormat})";
    }

    internal static string[] ReadPaths(IDataObject data, string phase, out bool hasHDropSupport)
    {
        var format = new FORMATETC { cfFormat = 15, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        int hr = data.QueryGetData(ref format);
        hasHDropSupport = hr == 0;
        Log($"Receive {phase} QueryGetData format=CF_HDROP hr=0x{hr:X8}");
        if (!hasHDropSupport) return Array.Empty<string>();
        STGMEDIUM medium;
        try { data.GetData(ref format, out medium); }
        catch (COMException ex)
        {
            Log($"Receive {phase} GetData failed hr=0x{ex.HResult:X8}");
            return Array.Empty<string>();
        }
        try
        {
            if (medium.tymed != TYMED.TYMED_HGLOBAL || medium.unionmember == IntPtr.Zero)
                throw new InvalidDataException("Invalid CF_HDROP storage medium.");
            uint count = DragQueryFile(medium.unionmember, uint.MaxValue, null, 0);
            if (count > 100000) throw new InvalidDataException("Too many dropped paths.");
            var paths = new string[count];
            for (uint i = 0; i < count; i++)
            {
                uint length = DragQueryFile(medium.unionmember, i, null, 0);
                if (length == 0 || length > 32768) throw new InvalidDataException("Invalid dropped path.");
                var text = new StringBuilder((int)length + 1);
                if (DragQueryFile(medium.unionmember, i, text, (uint)text.Capacity) != length)
                    throw new InvalidDataException("Incomplete dropped path.");
                paths[i] = text.ToString();
                if (!Path.IsPathFullyQualified(paths[i])) throw new InvalidDataException("Dropped path is not absolute.");
            }
            Log($"Receive {phase} CF_HDROP count={paths.Length}");
            return paths;
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    private delegate bool EnumWindow(IntPtr window, IntPtr parameter);
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("ole32.dll")] private static extern int RegisterDragDrop(IntPtr window, [MarshalAs(UnmanagedType.Interface)] INativeDropTarget target);
    [DllImport("ole32.dll")] private static extern int RevokeDragDrop(IntPtr window);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindow callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClipboardFormatNameW")] private static extern int GetClipboardFormatName(uint format, StringBuilder lpszFormatName, int cchMaxCount);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")] private static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder? name, uint length);
}
