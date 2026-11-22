using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static partial class LegacyContextMenu
{
    // Transient IDs are valid only for this menu and must never be persisted as pinned verbs.
    internal sealed class Session : IDisposable
    {
        private static readonly SemaphoreSlim Slots = new(2, 2);
        private readonly BlockingCollection<(Entry Entry, TaskCompletionSource<bool> Done)> _commands = new();
        private readonly TaskCompletionSource<Entry[]> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _closed;
        internal Task<Entry[]> EntriesAsync() => _ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
        internal Session(string[] paths)
        {
            var snapshot = (string[])paths.Clone();
            if (!Slots.Wait(0)) throw new InvalidOperationException(UiText.Get("ShellExWaiting"));
            try
            {
                _ = OleStaWork.RunAsync(() =>
                {
                    IntPtr owner = IntPtr.Zero;
                    try
                    {
                        owner = CreateWindowEx(0x80, "STATIC", "DirTrail Shell", 0x80000000,
                            0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                        if (owner == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
                        Show(snapshot, owner, false, session: this);
                    }
                    catch (Exception ex) { _ready.TrySetException(ex); AppLog.Write("legacy-menu-detail", "session failed", ex); }
                    finally
                    {
                        Dispose();
                        while (_commands.TryTake(out var pending)) pending.Done.TrySetException(new InvalidOperationException(UiText.Get("MenuClosed")));
                        _ready.TrySetException(new InvalidOperationException(UiText.Get("MenuLoadFailed")));
                        if (owner != IntPtr.Zero) DestroyWindow(owner);
                        _commands.Dispose();
                        Slots.Release();
                    }
                    return true;
                });
            }
            catch { Slots.Release(); _commands.Dispose(); throw; }
        }
        internal Task InvokeAsync(Entry entry)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                if (Volatile.Read(ref _closed) != 0 || !_commands.TryAdd((entry, done)))
                    throw new InvalidOperationException(UiText.Get("ReopenMenu"));
            }
            catch (InvalidOperationException ex) { done.TrySetException(ex); }
            return done.Task;
        }
        internal void Run(object menuObject, Entry[] entries, IntPtr owner)
        {
            var menu = (IContextMenu)menuObject;
            _ready.TrySetResult(entries);
            while (!_commands.IsCompleted)
            {
                if (_commands.TryTake(out var request, 30))
                {
                    try
                    {
                        if (!Array.Exists(entries, e => e == request.Entry && e.Enabled && e.CommandId > 0))
                            throw new InvalidOperationException(UiText.Get("CommandUnavailable"));
                        var info = new InvokeInfo { Size = Marshal.SizeOf<InvokeInfo>(), Mask = 0x00004000 | 0x100,
                            Window = owner, Verb = (IntPtr)(request.Entry.CommandId - 1), VerbW = (IntPtr)(request.Entry.CommandId - 1), Show = 1 };
                        Marshal.ThrowExceptionForHR(menu.InvokeCommand(ref info));
                        PumpOwnedWindows(owner);
                        request.Done.TrySetResult(true);
                    }
                    catch (Exception ex) { request.Done.TrySetException(ex); }
                }
                while (PeekMessage(out var message, IntPtr.Zero, 0, 0, 1))
                { TranslateMessage(ref message); DispatchMessage(ref message); }
            }
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0) _commands.CompleteAdding();
        }
    }

    private static bool TryCreateDefaultMenu(System.Collections.Generic.List<IntPtr> pidls, IntPtr owner, ref Guid iid, out IntPtr result)
    {
        result = IntPtr.Zero;
        IntPtr parent = IntPtr.Zero, folder = IntPtr.Zero, children = IntPtr.Zero;
        try
        {
            parent = ILClone(pidls[0]);
            if (parent == IntPtr.Zero || !ILRemoveLastID(parent)) return false;
            Guid folderIid = new("000214E6-0000-0000-C000-000000000046");
            Marshal.ThrowExceptionForHR(SHBindToParent(pidls[0], ref folderIid, out folder, out _));
            children = Marshal.AllocCoTaskMem(checked(pidls.Count * IntPtr.Size));
            for (int i = 0; i < pidls.Count; i++) Marshal.WriteIntPtr(children, i * IntPtr.Size, ILFindLastID(pidls[i]));
            var info = new DefaultContextMenu { Window = owner, FolderPidl = parent, Folder = folder, Count = (uint)pidls.Count, Children = children };
            Marshal.ThrowExceptionForHR(SHCreateDefaultContextMenu(ref info, ref iid, out result));
            return true;
        }
        finally
        {
            if (children != IntPtr.Zero) Marshal.FreeCoTaskMem(children);
            if (folder != IntPtr.Zero) Marshal.Release(folder);
            if (parent != IntPtr.Zero) Marshal.FreeCoTaskMem(parent);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct DefaultContextMenu
    { public IntPtr Window, Callback, FolderPidl, Folder; public uint Count; public IntPtr Children, AssociationInfo; public uint KeyCount; public IntPtr Keys; }
    [DllImport("shell32.dll")] private static extern IntPtr ILClone(IntPtr pidl);
    [DllImport("shell32.dll")] private static extern bool ILRemoveLastID(IntPtr pidl);
    [DllImport("shell32.dll")] private static extern IntPtr ILFindLastID(IntPtr pidl);
    [DllImport("shell32.dll")] private static extern int SHBindToParent(IntPtr pidl, ref Guid iid, out IntPtr parent, out IntPtr child);
    [DllImport("shell32.dll")] private static extern int SHCreateDefaultContextMenu(ref DefaultContextMenu info, ref Guid iid, out IntPtr menu);
}
