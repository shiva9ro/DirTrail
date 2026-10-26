using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;

namespace DirTrail.Services;

[ComVisible(true), Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface INativeDropSource
{
    [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);
    [PreserveSig] int GiveFeedback(uint effect);
}

internal static class OleFileSender
{
    private static int _running;
    internal static bool IsRunning => Volatile.Read(ref _running) != 0;

    internal static uint Send(string[] paths)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return 0;
        try { return SendCore(paths); }
        finally { Volatile.Write(ref _running, 0); }
    }
    private static uint SendCore(string[] paths)
    {
        OleFileReceiver.Log($"Source UI managedThread={Environment.CurrentManagedThreadId} apartment={Thread.CurrentThread.GetApartmentState()}");
        Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
        try
        {
            var data = new FileData(paths);
            var source = new Source();
            using var input = new OleDragInputBridge();
            OleFileReceiver.Log("Source entering DoDragDrop");
            int hr = DoDragDrop(data, source, 3, out uint effect);
            GC.KeepAlive(data); GC.KeepAlive(source);
            uint actualEffect = data.PerformedEffect ?? effect;
            OleFileReceiver.Log($"Source completed hr=0x{hr:X8} effect={effect} performed={data.PerformedEffect?.ToString() ?? "none"}");
            Marshal.ThrowExceptionForHR(hr);
            return hr == 0x40100 ? actualEffect : 0;
        }
        finally { OleUninitialize(); }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Source : INativeDropSource
    {
        private uint? _lastKeys;
        public int QueryContinueDrag(bool escape, uint keys)
        {
            if (_lastKeys != keys || escape)
            {
                _lastKeys = keys;
                OleFileReceiver.Log($"Source QueryContinue keys={keys} escape={escape} physicalLeft={(GetAsyncKeyState(1) & 0x8000) != 0}");
            }
            return escape || (GetAsyncKeyState(0x1B) & 0x8000) != 0 ? 0x40101 : (keys & 1) == 0 ? 0x40100 : 0;
        }
        public int GiveFeedback(uint effect) => 0x40102;
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class FileData : IDataObject
    {
        private readonly System.Collections.Generic.HashSet<short> _loggedFormats = new();
        private readonly byte[] _payload;
        private readonly short _performedFormat = unchecked((short)RegisterClipboardFormat("Performed DropEffect"));
        private readonly short _logicalFormat = unchecked((short)RegisterClipboardFormat("Logical Performed DropEffect"));
        private uint? _performed, _logical;
        internal uint? PerformedEffect => _logical ?? _performed;
        internal FileData(string[] paths) => _payload = FileDropPayload.Create(paths);
        private static FORMATETC Format => new() { cfFormat = 15, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        public int QueryGetData(ref FORMATETC format) => format.cfFormat == 15 && format.dwAspect == DVASPECT.DVASPECT_CONTENT &&
            format.lindex == -1 && (format.tymed & TYMED.TYMED_HGLOBAL) != 0 ? 0 : unchecked((int)0x80040064);
        public void GetData(ref FORMATETC format, out STGMEDIUM medium)
        {
            if (_loggedFormats.Add(format.cfFormat)) OleFileReceiver.Log($"Source GetData format={format.cfFormat}");
            medium = default;
            Marshal.ThrowExceptionForHR(QueryGetData(ref format));
            IntPtr memory = GlobalAlloc(0x42, (UIntPtr)_payload.Length);
            if (memory == IntPtr.Zero) throw new OutOfMemoryException();
            IntPtr address = GlobalLock(memory);
            if (address == IntPtr.Zero) { GlobalFree(memory); throw new OutOfMemoryException(); }
            try { Marshal.Copy(_payload, 0, address, _payload.Length); }
            catch { GlobalUnlock(memory); GlobalFree(memory); throw; }
            GlobalUnlock(memory);
            medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = memory };
        }
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
        {
            OleFileReceiver.Log($"Source EnumFormatEtc direction={direction}");
            if (direction != DATADIR.DATADIR_GET) throw new COMException("Unsupported direction", unchecked((int)0x80004001));
            Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc(1, new[] { Format }, out var enumerator));
            OleFileReceiver.Log("Source EnumFormatEtc returning");
            return enumerator;
        }
        public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new COMException("Unsupported", unchecked((int)0x80040069));
        public int GetCanonicalFormatEtc(ref FORMATETC input, out FORMATETC output) { output = input; output.ptd = IntPtr.Zero; return 0x40130; }
        // Retain Shell's actual result. Never delete the source again: Shell owns Move.
        public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release)
        {
            try
            {
                if (format.cfFormat != _performedFormat && format.cfFormat != _logicalFormat) return;
                if (medium.tymed != TYMED.TYMED_HGLOBAL || medium.unionmember == IntPtr.Zero || GlobalSize(medium.unionmember).ToUInt64() < 4) return;
                IntPtr address = GlobalLock(medium.unionmember);
                if (address == IntPtr.Zero) return;
                uint value;
                try { value = unchecked((uint)Marshal.ReadInt32(address)); }
                finally { GlobalUnlock(medium.unionmember); }
                if ((value & ~7u) != 0) return;
                if (format.cfFormat == _logicalFormat) _logical = value;
                else _performed = value;
                OleFileReceiver.Log($"Source SetData result logical={format.cfFormat == _logicalFormat} effect={value}");
            }
            finally { if (release) ReleaseStgMedium(ref medium); }
        }
        public int DAdvise(ref FORMATETC format, ADVF flags, IAdviseSink sink, out int connection)
        { connection = 0; return unchecked((int)0x80040003); }
        public void DUnadvise(int connection) => throw new COMException("Unsupported", unchecked((int)0x80040003));
        public int EnumDAdvise(out IEnumSTATDATA enumerator) { enumerator = null!; return unchecked((int)0x80040003); }
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("ole32.dll")] private static extern int DoDragDrop([MarshalAs(UnmanagedType.Interface)] IDataObject data,
        [MarshalAs(UnmanagedType.Interface)] INativeDropSource source, uint allowed, out uint effect);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("shell32.dll")] private static extern int SHCreateStdEnumFmtEtc(uint count, FORMATETC[] formats, out IEnumFORMATETC enumerator);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr memory);
    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);
}
