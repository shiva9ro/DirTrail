using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace DirTrail.Services;

[StructLayout(LayoutKind.Sequential)]
internal struct DropPoint { public int X, Y; }

[ComVisible(true), Guid("00000122-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface INativeDropTarget
{
    [PreserveSig] int DragEnter([MarshalAs(UnmanagedType.Interface)] IDataObject data, uint keys, DropPoint point, ref uint effect);
    [PreserveSig] int DragOver(uint keys, DropPoint point, ref uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int Drop([MarshalAs(UnmanagedType.Interface)] IDataObject data, uint keys, DropPoint point, ref uint effect);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class NativeOleDropTarget : INativeDropTarget
{
    private readonly Action<string> _log;
    private bool _hasFiles;
    private long _lastHoverLog;
    public NativeOleDropTarget(Action<string> log) => _log = log;

    public int DragEnter(IDataObject data, uint keys, DropPoint point, ref uint effect)
    {
        _log($"OLE.DragEnter entry offered=0x{effect:X} keys=0x{keys:X}");
        _hasFiles = false;
        try
        {
            LogHit(point);
            var format = FileFormat();
            int hr = data.QueryGetData(ref format);
            _hasFiles = hr == 0;
            _log($"QueryGetData CF_HDROP HRESULT=0x{hr:X8}");
            effect = _hasFiles ? effect & 1u : 0;
        }
        catch (Exception ex) { _log($"DragEnter ERROR {ex}"); effect = 0; }
        return 0;
    }

    public int DragOver(uint keys, DropPoint point, ref uint effect)
    {
        effect = _hasFiles ? effect & 1u : 0;
        try
        {
            if (Environment.TickCount64 - _lastHoverLog >= 1000)
            {
                _lastHoverLog = Environment.TickCount64;
                LogHit(point);
            }
        }
        catch (Exception ex) { _log($"DragOver ERROR {ex}"); effect = 0; }
        return 0;
    }

    public int DragLeave() { _log("OLE.DragLeave"); _hasFiles = false; return 0; }

    public int Drop(IDataObject data, uint keys, DropPoint point, ref uint effect)
    {
        _log("OLE.Drop entry");
        effect = 0; // Inspection is not a completed file operation.
        try
        {
            LogHit(point);
            var format = FileFormat();
            data.GetData(ref format, out STGMEDIUM medium);
            try
            {
                if (medium.tymed != TYMED.TYMED_HGLOBAL) return 0;
                uint count = DragQueryFileW(medium.unionmember, uint.MaxValue, null, 0);
                _log($"Received count={count}");
                for (uint i = 0; i < count; i++)
                {
                    uint length = DragQueryFileW(medium.unionmember, i, null, 0);
                    var path = new StringBuilder(checked((int)length + 1));
                    DragQueryFileW(medium.unionmember, i, path, (uint)path.Capacity);
                    _log($"Received {path}");
                }
            }
            finally { ReleaseStgMedium(ref medium); }
        }
        catch (Exception ex) { _log($"Drop ERROR {ex}"); }
        finally { _hasFiles = false; }
        return 0;
    }

    private void LogHit(DropPoint point)
    {
        var hwnd = WindowFromPoint(point);
        var name = new StringBuilder(256);
        GetClassNameW(hwnd, name, name.Capacity);
        uint thread = GetWindowThreadProcessId(hwnd, out uint process);
        _log($"Hit ({point.X},{point.Y}) HWND=0x{hwnd.ToInt64():X} class={name} PID={process} thread={thread}");
    }

    private static FORMATETC FileFormat() => new()
    {
        cfFormat = 15, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL
    };
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr WindowFromPoint(DropPoint point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int length);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint DragQueryFileW(IntPtr drop, uint index, StringBuilder? name, uint length);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
}
