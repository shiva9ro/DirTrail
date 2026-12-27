using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace DirTrail.Services;

// All hook callbacks, registration changes and WM_HOTKEY handling run on the
// main HWND's thread. Only external dialog recognition runs on a worker.
internal sealed class GlobalHotkey : IDisposable
{
    private const int HotkeyId = 0x4454;
    private const uint ForegroundEvent = 3;
    private static readonly UIntPtr SubclassId = new(0x4454484B);
    private readonly SubclassProc _callback;
    private readonly WinEventProc _foregroundCallback;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _registeredForegroundGuard;
    private readonly Action<FileDialogNavigation.Target> _pressed;
    private readonly Action<string?> _error;
    private readonly Action<FileDialogNavigation.Target?> _dialogChanged;
    private readonly Func<IntPtr, bool> _isPickerWindow;
    private IntPtr _window, _hook, _observed;
    private FileDialogNavigation.Target? _target;
    private int _generation;
    private bool _registered, _suspended;

    internal GlobalHotkey(IntPtr window, DispatcherQueue dispatcher,
        Action<FileDialogNavigation.Target> pressed, Action<string?> error,
        Action<FileDialogNavigation.Target?> dialogChanged, Func<IntPtr, bool> isPickerWindow)
    {
        _window = window;
        _dispatcher = dispatcher;
        _pressed = pressed;
        _error = error;
        _dialogChanged = dialogChanged;
        _isPickerWindow = isPickerWindow;
        _callback = Handle;
        _foregroundCallback = ForegroundChanged;
        _registeredForegroundGuard = dispatcher.CreateTimer();
        _registeredForegroundGuard.Interval = TimeSpan.FromMilliseconds(100);
        _registeredForegroundGuard.IsRepeating = true;
        _registeredForegroundGuard.Tick += CheckRegisteredForeground;
        if (!SetWindowSubclass(window, _callback, SubclassId, UIntPtr.Zero))
            throw new InvalidOperationException("Could not install hotkey message handler.");
        // OUTOFCONTEXT: delivered on this thread, no DLL injection or keyboard hook.
        _hook = SetWinEventHook(ForegroundEvent, ForegroundEvent, IntPtr.Zero, _foregroundCallback, 0, 0, 0);
        if (_hook == IntPtr.Zero)
        {
            int errorCode = Marshal.GetLastWin32Error();
            RemoveWindowSubclass(window, _callback, SubclassId);
            throw new Win32Exception(errorCode);
        }
        try { Refresh(); }
        catch { Dispose(); throw; }
    }

    private void ForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        try
        {
            if (_window == IntPtr.Zero || hwnd != FileDialogNavigation.GetForegroundWindow() || hwnd == _observed) return;
            // The unified picker and its original dialog form one foreground session.
            // Keep tracking the original target while the user types in the picker.
            if (!_suspended && _target is { } target && FileDialogNavigation.IsCurrent(target) &&
                (hwnd == target.Window || _isPickerWindow(hwnd)))
            {
                _observed = hwnd;
                _dialogChanged(target);
                return;
            }
            Refresh();
        }
        catch (Exception ex) { AppLog.Write("file-dialog", "foreground notification failed", ex); }
    }

    // A foreground event can be missed or delivered during a transient HWND
    // change. Check only while a supported dialog is observed, not while idle.
    private void CheckRegisteredForeground(DispatcherQueueTimer sender, object args)
    {
        try
        {
            if (_window == IntPtr.Zero || _target is null) { sender.Stop(); return; }
            IntPtr actual = FileDialogNavigation.GetForegroundWindow();
            if (!_suspended && _target is { } target && FileDialogNavigation.IsCurrent(target) &&
                (actual == target.Window || _isPickerWindow(actual)))
            {
                _dialogChanged(target);
                return;
            }
            AppLog.Write("file-dialog", $"hotkey foreground guard target=0x{_target?.Window.ToInt64() ?? 0:X} actual=0x{actual.ToInt64():X}");
            Refresh();
        }
        catch (Exception ex) { AppLog.Write("file-dialog", "hotkey foreground guard failed", ex); }
    }

    private void Refresh()
    {
        int generation = Interlocked.Increment(ref _generation);
        _observed = FileDialogNavigation.GetForegroundWindow();
        Release();
        if (_suspended || _registered) return;
        var target = FileDialogNavigation.CaptureForeground();
        if (target is null || target.Window != _observed) return;
        IntPtr hwnd = target.Window;
        var watch = Stopwatch.StartNew();
        _ = Task.Run(async () =>
        {
            try
            {
                // Measurements showed that foreground notification precedes the
                // dialog becoming visible/enabled and creating its controls.
                // Retry only this candidate, never poll the desktop continuously.
                int attempts = 0;
                do
                {
                    if (generation != Volatile.Read(ref _generation) ||
                        FileDialogNavigation.GetForegroundWindow() != hwnd) return;
                    attempts++;
                    var current = FileDialogNavigation.CaptureForeground();
                    if (current is not null && current.Window == hwnd && FileDialogNavigation.IsSupported(current))
                    {
                        _dispatcher.TryEnqueue(() => Register(generation, current, watch.ElapsedMilliseconds, attempts));
                        return;
                    }
                    await Task.Delay(10).ConfigureAwait(false);
                } while (watch.ElapsedMilliseconds < 1200);
                if (generation == Volatile.Read(ref _generation))
                    AppLog.Write("file-dialog", $"hotkey unsupported or not ready target=0x{hwnd.ToInt64():X} attempts={attempts} elapsedMs={watch.ElapsedMilliseconds}");
            }
            catch (Exception ex) { AppLog.Write("file-dialog", $"hotkey recognition failed target=0x{hwnd.ToInt64():X}", ex); }
        });
    }

    private void Register(int generation, FileDialogNavigation.Target target, long elapsedMs, int attempts)
    {
        if (_window == IntPtr.Zero || _suspended || _registered || generation != _generation ||
            !FileDialogNavigation.IsForeground(target)) return;
        _target = target;
        _registeredForegroundGuard.Start();
        if (!RegisterHotKey(_window, HotkeyId, 0x0002 | 0x4000, 0x47)) // Ctrl+G, no repeat
        {
            var ex = new Win32Exception(Marshal.GetLastWin32Error());
            _error(ex.Message);
            AppLog.Write("file-dialog", $"hotkey registration failed target=0x{target.Window.ToInt64():X}", ex);
            _dialogChanged(target);
            return;
        }
        _registered = true;
        _error(null);
        AppLog.Write("file-dialog", $"hotkey registered Ctrl+G target=0x{target.Window.ToInt64():X} attempts={attempts} elapsedMs={elapsedMs}");
        _dialogChanged(target);
    }

    private void Release()
    {
        var previous = _target;
        _target = null;
        _registeredForegroundGuard.Stop();
        if (_registered)
        {
            if (!UnregisterHotKey(_window, HotkeyId))
                AppLog.Write("file-dialog", "hotkey release failed", new Win32Exception(Marshal.GetLastWin32Error()));
            else
            {
                _registered = false;
                AppLog.Write("file-dialog", $"hotkey released Ctrl+G target=0x{previous?.Window.ToInt64() ?? 0:X}");
            }
        }
        if (previous is not null) _dialogChanged(null);
    }

    private IntPtr Handle(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam, UIntPtr id, UIntPtr data)
    {
        if (message == 0x0312 && wparam.ToInt64() == HotkeyId)
        {
            try
            {
                if (!_suspended && _target is { } target && FileDialogNavigation.IsForeground(target))
                    _pressed(target);
                else if (!_isPickerWindow(FileDialogNavigation.GetForegroundWindow())) Refresh();
            }
            catch (Exception ex) { AppLog.Write("file-dialog", "hotkey failed", ex); }
            return IntPtr.Zero;
        }
        return DefSubclassProc(hwnd, message, wparam, lparam);
    }

    public void Dispose()
    {
        if (_window == IntPtr.Zero) return;
        Interlocked.Increment(ref _generation);
        _suspended = true;
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
        Release();
        _registeredForegroundGuard.Stop();
        _registeredForegroundGuard.Tick -= CheckRegisteredForeground;
        RemoveWindowSubclass(_window, _callback, SubclassId);
        _window = IntPtr.Zero;
    }

    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time);
    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam, UIntPtr id, UIntPtr data);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
}
