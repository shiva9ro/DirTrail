using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;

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

    internal static uint Send(string[] paths, Action? feedback = null, Action? finishing = null, Func<uint, bool>? effectChanged = null)
        => Send(new FileData(paths), 3, feedback, finishing, effectChanged);

    internal static uint SendPortable((string Name, StorageFile? File)[] entries, Action? feedback, Action? finishing,
        Func<uint, bool>? effectChanged) => Send(new FileData(entries), 1, feedback, finishing, effectChanged);

    private static uint Send(FileData data, uint allowed, Action? feedback, Action? finishing, Func<uint, bool>? effectChanged)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return 0;
        try { return SendCore(data, allowed, feedback, finishing, effectChanged); }
        finally { Volatile.Write(ref _running, 0); }
    }
    private static uint SendCore(FileData data, uint allowed, Action? feedback, Action? finishing, Func<uint, bool>? effectChanged)
    {
        OleFileReceiver.Log($"Source UI managedThread={Environment.CurrentManagedThreadId} apartment={Thread.CurrentThread.GetApartmentState()}");
        Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
        try
        {
            var source = new Source(feedback, finishing, effectChanged);
            using var input = new OleDragInputBridge(source.DiagnosticSnapshot);
            OleFileReceiver.Log("Source entering DoDragDrop");
            int hr = DoDragDrop(data, source, allowed, out uint effect);
            GC.KeepAlive(data); GC.KeepAlive(source);
            if (AppLog.DetailedLogging) OleFileReceiver.Log("Source final " + source.DiagnosticSnapshot());
            uint actualEffect = data.PerformedEffect ?? effect;
            OleFileReceiver.Log($"Source completed hr=0x{hr:X8} effect={effect} performed={data.PerformedEffect?.ToString() ?? "none"}");
            Marshal.ThrowExceptionForHR(hr);
            return hr == 0x40100 ? actualEffect & allowed : 0;
        }
        finally { OleUninitialize(); }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Source : INativeDropSource
    {
        private uint? _lastKeys;
        private long _lastQueryTick, _lastFeedbackTick;
        private int _queryCount, _feedbackCount, _feedbackEffect = -1;
        private int _feedbackActive, _feedbackCompleted;
        private long _feedbackCompletedTick;
        internal string DiagnosticSnapshot()
        {
            long now = Environment.TickCount64;
            long query = Interlocked.Read(ref _lastQueryTick), feedback = Interlocked.Read(ref _lastFeedbackTick);
            return $"queryCount={Volatile.Read(ref _queryCount)} queryAgeMs={(query == 0 ? -1 : now - query)} " +
                $"feedbackCount={Volatile.Read(ref _feedbackCount)} feedbackAgeMs={(feedback == 0 ? -1 : now - feedback)} effect={Volatile.Read(ref _feedbackEffect)} " +
                $"imageCallbackActive={Volatile.Read(ref _feedbackActive)} imageCallbackCompleted={Volatile.Read(ref _feedbackCompleted)} " +
                $"imageCallbackEndTick={Interlocked.Read(ref _feedbackCompletedTick)}";
        }
        private readonly Action? _feedback;
        private readonly Action? _finishing;
        private readonly Func<uint, bool>? _effectChanged;
        private bool _finished;
        internal Source(Action? feedback, Action? finishing, Func<uint, bool>? effectChanged)
        { _feedback = feedback; _finishing = finishing; _effectChanged = effectChanged; }
        public int QueryContinueDrag(bool escape, uint keys)
        {
            Interlocked.Exchange(ref _lastQueryTick, Environment.TickCount64);
            Interlocked.Increment(ref _queryCount);
            if (_lastKeys != keys || escape)
            {
                _lastKeys = keys;
                OleFileReceiver.Log($"Source QueryContinue keys={keys} escape={escape} physicalLeft={(GetAsyncKeyState(1) & 0x8000) != 0}");
            }
            int result = escape || (GetAsyncKeyState(0x1B) & 0x8000) != 0 ? 0x40101 : (keys & 1) == 0 ? 0x40100 : 0;
            if (result != 0 && !_finished)
            {
                _finished = true;
                try { _finishing?.Invoke(); }
                catch (Exception ex) { OleFileReceiver.Log("Drag image cleanup failed: " + ex.Message); }
            }
            // GiveFeedback can stop on a rejecting WinUI target; QueryContinueDrag still runs.
            if (result == 0)
            {
                int effect = Volatile.Read(ref _feedbackEffect);
                // Reapply the cursor even when the rejecting target stops GiveFeedback callbacks.
                if (effect >= 0 && !_finished)
                {
                    try { _effectChanged?.Invoke((uint)effect); }
                    catch (Exception ex) { OleFileReceiver.Log("Drag effect display failed: " + ex.Message); }
                }
                UpdateDragImage();
            }
            return result;
        }
        public int GiveFeedback(uint effect)
        {
            Interlocked.Exchange(ref _lastFeedbackTick, Environment.TickCount64);
            Interlocked.Increment(ref _feedbackCount);
            int previous = Interlocked.Exchange(ref _feedbackEffect, (int)effect);
            if (previous != (int)effect)
            {
                OleFileReceiver.Log($"Source GiveFeedback effect={effect}");
            }
            try
            {
                if (!_finished && _effectChanged?.Invoke(effect) == true)
                    return 0; // The callback has explicitly set the neutral or prohibited cursor.
            }
            catch (Exception ex) { OleFileReceiver.Log("Drag effect display failed: " + ex.Message); }
            return 0x40102;
        }
        private void UpdateDragImage()
        {
            try
            {
                if (!_finished && _feedback is not null)
                {
                    Interlocked.Increment(ref _feedbackActive);
                    try { _feedback.Invoke(); }
                    finally
                    {
                        Interlocked.Exchange(ref _feedbackCompletedTick, Environment.TickCount64);
                        Interlocked.Increment(ref _feedbackCompleted);
                        Interlocked.Decrement(ref _feedbackActive);
                    }
                }
            }
            catch (Exception ex) { OleFileReceiver.Log("Drag image update failed: " + ex.Message); }
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class FileData : IDataObject
    {
        private readonly System.Collections.Generic.HashSet<short> _loggedFormats = new();
        private readonly byte[] _payload;
        private readonly (string Name, StorageFile? File)[]? _portable;
        private readonly short _performedFormat = unchecked((short)RegisterClipboardFormat("Performed DropEffect"));
        private readonly short _logicalFormat = unchecked((short)RegisterClipboardFormat("Logical Performed DropEffect"));
        private uint? _performed, _logical;
        internal uint? PerformedEffect => _logical ?? _performed;
        internal FileData(string[] paths) => _payload = FileDropPayload.Create(paths);
        internal FileData((string Name, StorageFile? File)[] entries)
        {
            _portable = entries;
            _payload = VirtualFileDropService.CreateDescriptors(entries.Select(entry => (entry.Name, entry.File is null)).ToArray());
        }
        private FORMATETC DescriptorFormat => new() { cfFormat = _portable is null ? (short)15 : VirtualFileDropService.FormatDescriptorW,
            dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        private static FORMATETC ContentsFormat => new() { cfFormat = VirtualFileDropService.FormatContents,
            dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_ISTREAM };
        private bool HasContents(FORMATETC format) => _portable is not null &&
            format.cfFormat == VirtualFileDropService.FormatContents && (format.tymed & TYMED.TYMED_ISTREAM) != 0 &&
            (uint)format.lindex < (uint)_portable.Length && _portable[format.lindex].File is not null;
        public int QueryGetData(ref FORMATETC format)
        {
            int hr = format.dwAspect == DVASPECT.DVASPECT_CONTENT &&
                (HasContents(format) || format.cfFormat == DescriptorFormat.cfFormat &&
                format.lindex == -1 && (format.tymed & TYMED.TYMED_HGLOBAL) != 0) ? 0 : unchecked((int)0x80040064);
            if (AppLog.DetailedLogging)
                OleFileReceiver.Log($"Source QueryGetData format={format.cfFormat} tymed={format.tymed} aspect={format.dwAspect} index={format.lindex} hr=0x{hr:X8}");
            return hr;
        }
        public void GetData(ref FORMATETC format, out STGMEDIUM medium)
        {
            if (_loggedFormats.Add(format.cfFormat)) OleFileReceiver.Log($"Source GetData format={format.cfFormat}");
            medium = default;
            Marshal.ThrowExceptionForHR(QueryGetData(ref format));
            if (HasContents(format))
            {
                var file = _portable![format.lindex].File!;
                var stream = Task.Run(async () => await file.OpenReadAsync()).GetAwaiter().GetResult();
                try
                {
                    IntPtr native = WinRT.MarshalInspectable<IRandomAccessStreamWithContentType>.FromManaged(stream);
                    try
                    {
                        Guid iid = typeof(IStream).GUID;
                        Marshal.ThrowExceptionForHR(CreateStreamOverRandomAccessStream(native, in iid, out IntPtr pointer));
                        medium = new STGMEDIUM { tymed = TYMED.TYMED_ISTREAM, unionmember = pointer };
                    }
                    finally { Marshal.Release(native); }
                }
                catch { stream.Dispose(); throw; }
                return;
            }
            IntPtr memory = GlobalAlloc(0x42, (UIntPtr)_payload.Length);
            if (memory == IntPtr.Zero) throw new OutOfMemoryException();
            IntPtr address = GlobalLock(memory);
            if (address == IntPtr.Zero) { GlobalFree(memory); throw new OutOfMemoryException(); }
            try { Marshal.Copy(_payload, 0, address, _payload.Length); }
            catch { GlobalUnlock(memory); GlobalFree(memory); throw; }
            GlobalUnlock(memory);
            medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = memory };
            OleFileReceiver.Log($"Source GetData returned format={format.cfFormat} bytes={_payload.Length}");
        }
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
        {
            OleFileReceiver.Log($"Source EnumFormatEtc direction={direction}");
            if (direction != DATADIR.DATADIR_GET) throw new COMException("Unsupported direction", unchecked((int)0x80004001));
            var formats = _portable is null ? new[] { DescriptorFormat } : new[] { DescriptorFormat, ContentsFormat };
            Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc((uint)formats.Length, formats, out var enumerator));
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
    [DllImport("shcore.dll")] private static extern int CreateStreamOverRandomAccessStream(IntPtr stream, in Guid iid, out IntPtr result);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr memory);
    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);
}
