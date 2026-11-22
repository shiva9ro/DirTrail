using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DirTrail.Services;

internal static partial class LegacyContextMenu
{
    private sealed class RestoreDialogTrace : IDisposable
    {
        private readonly Timer _timer;
        private readonly IntPtr _owner;
        private readonly uint _shellThread = GetCurrentThreadId();
        private readonly string _trace;
        private readonly HashSet<string> _logged = new(StringComparer.Ordinal);
        private int _sampling;
        private volatile bool _stopped;

        internal RestoreDialogTrace(IntPtr owner, string? id, int item, int count)
        {
            _owner = owner;
            _trace = $"id={id} item={item}/{count}";
            // InvokeCommand can block in a modal dialog. Read UI Automation on a separate thread.
            _timer = new Timer(Sample, null, 0, 250);
        }

        public void Dispose()
        {
            _stopped = true;
            _timer.Dispose();
        }

        private void Sample(object? state)
        {
            if (_stopped || Interlocked.Exchange(ref _sampling, 1) != 0) return;
            try
            {
                EnumWindows((window, _) =>
                {
                    if (!_stopped && window != _owner && IsWindowVisible(window) && BelongsToRestore(window))
                    {
                        try { Capture(window); }
                        catch (Exception ex) { LogOnce($"stage=dialog-scan-error hr=0x{ex.HResult:X8}"); }
                    }
                    return !_stopped;
                }, IntPtr.Zero);
            }
            catch (Exception ex) { LogOnce($"stage=dialog-scan-error hr=0x{ex.HResult:X8}"); }
            finally { Volatile.Write(ref _sampling, 0); }
        }

        private bool BelongsToRestore(IntPtr window)
        {
            if (GetWindowThreadProcessId(window, out _) == _shellThread) return true;
            IntPtr parent = GetWindow(window, 4); // GW_OWNER
            for (int depth = 0; parent != IntPtr.Zero && depth < 16; depth++, parent = GetWindow(parent, 4))
                if (parent == _owner) return true;
            return false;
        }

        private void Capture(IntPtr window)
        {
            string tag = $"hwnd=0x{window.ToInt64():X}";
            var className = new StringBuilder(128);
            GetClassName(window, className, className.Capacity);
            LogOnce($"stage=dialog-seen {tag} class={className}");
            try
            {
                var names = ReadVisibleNames(window);
                if (names.Count == 0)
                    LogOnce($"stage=dialog-text-unavailable {tag}");
                else
                    LogOnce($"stage=dialog-text {tag} text={System.Text.Json.JsonSerializer.Serialize(names)}");
            }
            catch (Exception ex) { LogOnce($"stage=dialog-text-error {tag} hr=0x{ex.HResult:X8}"); }
        }

        private void LogOnce(string message)
        {
            if (_logged.Count < 32 && _logged.Add(message))
                AppLog.Write("recycle-restore", $"{_trace} {message}");
        }

        private static List<string> ReadVisibleNames(IntPtr window)
        {
            const int nameProperty = 30005, offscreenProperty = 30022;
            IntPtr automation = IntPtr.Zero, root = IntPtr.Zero, cache = IntPtr.Zero;
            IntPtr condition = IntPtr.Zero, rawView = IntPtr.Zero, elements = IntPtr.Zero;
            Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, 0)); // COINIT_MULTITHREADED
            try
            {
                var clsid = new Guid("E22AD333-B25F-460C-83D0-0581107395C9"); // CUIAutomation8
                var iid = new Guid("34723AFF-0C9D-49D0-9896-7AB52DF8CD8A"); // IUIAutomation2
                Marshal.ThrowExceptionForHR(CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out automation));
                Marshal.ThrowExceptionForHR(Method<SetInt>(automation, 61)(automation, 400)); // ConnectionTimeout
                Marshal.ThrowExceptionForHR(Method<SetInt>(automation, 63)(automation, 500)); // TransactionTimeout
                Marshal.ThrowExceptionForHR(Method<GetElement>(automation, 6)(automation, window, out root)); // ElementFromHandle
                Marshal.ThrowExceptionForHR(Method<GetObject>(automation, 20)(automation, out cache)); // CreateCacheRequest
                Marshal.ThrowExceptionForHR(Method<SetInt>(cache, 3)(cache, nameProperty)); // AddProperty
                Marshal.ThrowExceptionForHR(Method<SetInt>(cache, 3)(cache, offscreenProperty));
                Marshal.ThrowExceptionForHR(Method<GetObject>(automation, 17)(automation, out rawView)); // RawViewCondition
                Marshal.ThrowExceptionForHR(Method<SetObject>(cache, 9)(cache, rawView)); // TreeFilter
                Marshal.ThrowExceptionForHR(Method<SetInt>(cache, 11)(cache, 0)); // AutomationElementMode_None
                Marshal.ThrowExceptionForHR(Method<GetObject>(automation, 21)(automation, out condition)); // CreateTrueCondition
                Marshal.ThrowExceptionForHR(Method<FindCached>(root, 8)(root, 7, condition, cache, out elements)); // FindAllBuildCache, Subtree
                Marshal.ThrowExceptionForHR(Method<GetInt>(elements, 3)(elements, out int count));
                var names = new List<string>();
                for (int i = 0; i < Math.Min(count, 128); i++)
                {
                    Marshal.ThrowExceptionForHR(Method<GetIndexed>(elements, 4)(elements, i, out var element));
                    try
                    {
                        var property = Method<GetProperty>(element, 12); // GetCachedPropertyValue
                        Marshal.ThrowExceptionForHR(property(element, offscreenProperty, out var offscreen));
                        if (offscreen is true) continue;
                        Marshal.ThrowExceptionForHR(property(element, nameProperty, out var name));
                        if (name is string label && !string.IsNullOrWhiteSpace(label) && !names.Contains(label))
                            names.Add(label.Length <= 1024 ? label : label[..1024]);
                    }
                    finally { Release(element); }
                }
                return names;
            }
            finally
            {
                Release(elements);
                Release(condition);
                Release(rawView);
                Release(cache);
                Release(root);
                Release(automation);
                CoUninitialize();
            }
        }

        private static T Method<T>(IntPtr instance, int slot) where T : Delegate
        {
            if (instance == IntPtr.Zero) throw new InvalidOperationException("UI Automation returned a null interface.");
            return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));
        }
        private static void Release(IntPtr instance)
        {
            if (instance != IntPtr.Zero) Marshal.Release(instance);
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetInt(IntPtr self, int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetObject(IntPtr self, IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetInt(IntPtr self, out int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetObject(IntPtr self, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetElement(IntPtr self, IntPtr window, out IntPtr element);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetIndexed(IntPtr self, int index, out IntPtr element);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FindCached(IntPtr self, int scope, IntPtr condition, IntPtr cache, out IntPtr elements);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetProperty(IntPtr self, int property, [MarshalAs(UnmanagedType.Struct)] out object? value);
        [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr instance);
        [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint mode);
        [DllImport("ole32.dll")] private static extern void CoUninitialize();
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    }
}
