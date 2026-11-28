using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

// Publish materialized CF_HDROP paths. No StorageItem creation or network access.
internal static class NativeFileClipboard
{
    internal static Task SetAsync(string[] paths, bool cut, IntPtr owner) => Task.Run(() =>
    {
        if (owner == IntPtr.Zero) throw new ArgumentException("Clipboard owner is required.");
        IntPtr files = Allocate(FileDropPayload.Create(paths));
        IntPtr effect = IntPtr.Zero;
        bool opened = false;
        try
        {
            effect = Allocate(BitConverter.GetBytes(cut ? 2u : 1u));
            uint format = RegisterClipboardFormat("Preferred DropEffect");
            if (format == 0) throw new Win32Exception();
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (OpenClipboard(owner)) { opened = true; break; }
                Thread.Sleep(30);
            }
            if (!opened) throw new Win32Exception();
            if (!EmptyClipboard()) throw new Win32Exception();
            if (SetClipboardData(15, files) == IntPtr.Zero) throw new Win32Exception();
            files = IntPtr.Zero; // Windows owns successful transfers.
            if (SetClipboardData(format, effect) == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                EmptyClipboard(); // Never publish a cut operation with a missing effect.
                throw new Win32Exception(error);
            }
            effect = IntPtr.Zero;
        }
        finally
        {
            if (opened) CloseClipboard();
            if (files != IntPtr.Zero) GlobalFree(files);
            if (effect != IntPtr.Zero) GlobalFree(effect);
        }
    });
    private static IntPtr Allocate(byte[] bytes)
    {
        IntPtr memory = GlobalAlloc(0x42, (UIntPtr)bytes.Length);
        if (memory == IntPtr.Zero) throw new Win32Exception();
        IntPtr pointer = GlobalLock(memory);
        if (pointer == IntPtr.Zero) { GlobalFree(memory); throw new Win32Exception(); }
        try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
        catch { GlobalUnlock(memory); GlobalFree(memory); throw; }
        GlobalUnlock(memory);
        return memory;
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint RegisterClipboardFormat(string format);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
}
