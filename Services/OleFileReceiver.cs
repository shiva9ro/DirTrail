using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;

namespace DirTrail.Services;

internal sealed class OleFileReceiver : IDisposable
{
    private readonly List<IntPtr> _registered = new();
    private readonly Target _target;
    private bool _initialized;
    internal static void Log(string text) => AppLog.Write("native-drop", text);

    internal OleFileReceiver(IntPtr owner, Func<DropPoint, string[], uint, uint, uint> hover,
        Func<DropPoint, string[], uint, uint, bool> drop, Action leave)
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
        private readonly Func<DropPoint, string[], uint, uint, uint> _hover;
        private readonly Func<DropPoint, string[], uint, uint, bool> _drop;
        private string[] _paths = Array.Empty<string>();
        private uint _allowed;
        private readonly Action _leave;
        internal Target(Func<DropPoint, string[], uint, uint, uint> hover, Func<DropPoint, string[], uint, uint, bool> drop, Action leave)
        { _hover = hover; _drop = drop; _leave = leave; }
        public int DragEnter(IDataObject data, uint keys, DropPoint point, ref uint effect)
        {
            _paths = Array.Empty<string>(); _allowed = effect;
            try
            {
                _paths = ReadPaths(data, "DragEnter");
                effect = _hover(point, _paths, keys, _allowed);
                Log($"DragEnter count={_paths.Length} offered={_allowed} accepted={effect}");
            }
            catch (Exception ex) { effect = 0; Log("DragEnter " + ex); }
            return 0;
        }
        public int DragOver(uint keys, DropPoint point, ref uint effect)
        {
            try { effect = _hover(point, _paths, keys, _allowed); }
            catch (Exception ex) { effect = 0; Log("DragOver " + ex.Message); }
            return 0;
        }
        public int DragLeave()
        {
            _paths = Array.Empty<string>();
            try { _leave(); } catch (Exception ex) { Log("DragLeave " + ex.Message); }
            Log("DragLeave"); return 0;
        }
        public int Drop(IDataObject data, uint keys, DropPoint point, ref uint effect)
        {
            effect = 0;
            try
            {
                var paths = ReadPaths(data, "Drop");
                uint chosen = _hover(point, paths, keys, _allowed);
                if (chosen != 0 && _drop(point, paths, keys, chosen)) effect = chosen;
                Log($"Drop count={paths.Length} completedEffect={effect}");
            }
            catch (Exception ex) { Log("Drop " + ex); }
            finally
            {
                _paths = Array.Empty<string>();
                try { _leave(); } catch (Exception ex) { Log("Drop cleanup " + ex.Message); }
            }
            return 0;
        }
    }

    private static string[] ReadPaths(IDataObject data, string phase)
    {
        var format = new FORMATETC { cfFormat = 15, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Log($"Receive {phase} QueryGetData begin format=15 tymed=1 aspect=1 index=-1");
        int hr = data.QueryGetData(ref format);
        Log($"Receive {phase} QueryGetData end hr=0x{hr:X8} elapsedMs={watch.ElapsedMilliseconds}");
        if (hr != 0) return Array.Empty<string>();
        Log($"Receive {phase} GetData begin");
        STGMEDIUM medium;
        try { data.GetData(ref format, out medium); }
        catch (Exception ex)
        {
            Log($"Receive {phase} GetData failed hr=0x{ex.HResult:X8} elapsedMs={watch.ElapsedMilliseconds}");
            throw;
        }
        Log($"Receive {phase} GetData end tymed={medium.tymed} elapsedMs={watch.ElapsedMilliseconds}");
        try
        {
            if (medium.tymed != TYMED.TYMED_HGLOBAL || medium.unionmember == IntPtr.Zero) return Array.Empty<string>();
            uint count = DragQueryFile(medium.unionmember, uint.MaxValue, null, 0);
            if (count > 100000) throw new InvalidDataException("Too many dropped paths.");
            var paths = new string[count];
            for (uint i = 0; i < count; i++)
            {
                uint length = DragQueryFile(medium.unionmember, i, null, 0);
                if (length == 0 || length > 32768) throw new InvalidDataException("Invalid dropped path.");
                var text = new StringBuilder((int)length + 1);
                if (DragQueryFile(medium.unionmember, i, text, (uint)text.Capacity) != length) throw new InvalidDataException("Incomplete dropped path.");
                paths[i] = text.ToString();
                if (!Path.IsPathFullyQualified(paths[i])) throw new InvalidDataException("Dropped path is not absolute.");
            }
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
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")] private static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder? name, uint length);
}
