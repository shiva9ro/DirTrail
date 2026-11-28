using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Threading;

namespace DirTrail.Services;

// Consumes registered packaged ExplorerCommand extensions, not Explorer's private menu UI.
internal static class ExplorerCommands
{
    private static void Log(string message) => AppLog.Write("shell-menu", message);
    internal sealed record Entry(Guid ClassId, int[] Route, string Title, bool Enabled, Entry[] Children, string? IconLocation = null);
    private static Task<ExplorerCommandRegistration[]>? _catalog;
    private static readonly object CatalogGate = new();
    private static long _catalogCompletedAt;
    private static Task<ExplorerCommandRegistration[]> CatalogAsync()
    {
        lock (CatalogGate)
        {
            if (_catalog is null || (_catalog.IsCompleted &&
                (!_catalog.IsCompletedSuccessfully || Environment.TickCount64 - _catalogCompletedAt >= 30_000)))
                _catalog = ReadCatalogAsync();
            return _catalog;
        }
    }
    private static async Task<ExplorerCommandRegistration[]> ReadCatalogAsync()
    {
        var result = await ScanCatalogAsync().ConfigureAwait(false);
        lock (CatalogGate) _catalogCompletedAt = Environment.TickCount64;
        return result;
    }

    private static Task<ExplorerCommandRegistration[]> ScanCatalogAsync() => Task.Run(() =>
    {
        var result = new List<ExplorerCommandRegistration>();
        var packages = new Windows.Management.Deployment.PackageManager().FindPackagesForUser("");
        foreach (var package in packages)
        {
            try
            {
                string manifest = Path.Combine(package.InstalledLocation.Path, "AppxManifest.xml");
                result.AddRange(ExplorerCommandCatalog.ParseManifest(File.ReadAllText(manifest)));
            }
            catch (Exception ex) { Log($"Manifest {package.Id.Name}: {ex.Message}"); }
        }
        return result.Distinct().ToArray();
    });

    internal static async Task ResolveSavedTitlesAsync(System.Collections.Generic.IEnumerable<string> ids)
    {
        var known = await MenuDiscoveryStore.ReadAsync();
        var missing = ids.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(id => !known.Modern.Any(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase) &&
                !item.Title.Equals(item.Id, StringComparison.OrdinalIgnoreCase)))
            .Where(id => Guid.TryParse(id, out _)).ToArray();
        if (missing.Length == 0) return;
        var titles = await ShellWorkLimits.QueryAsync(() =>
        {
            var result = new List<MenuCandidate>();
            foreach (string id in missing)
            {
                IExplorerCommand? command = null;
                IntPtr text = IntPtr.Zero;
                try
                {
                    command = Create(Guid.Parse(id));
                    // Titles may be available independently of a file selection.
                    if (command.GetTitle(IntPtr.Zero, out text) >= 0 &&
                        Marshal.PtrToStringUni(text) is { Length: > 0 } title)
                        result.Add(new(id, title));
                }
                catch (Exception ex) { Log($"Saved title {id}: {ex.Message}"); }
                finally { Marshal.FreeCoTaskMem(text); Release(command); }
            }
            return result;
        });
        await MenuDiscoveryStore.RememberModernAsync(titles);
    }
    public static async Task<Entry[]> GetAsync(string[] paths, bool[] directories, string[]? hiddenCommands = null, bool backgroundSubmenu = false)
    {
        if (paths.Length == 0 || paths.Length != directories.Length)
            throw new ArgumentException(UiText.Get("SelectionCountMismatch"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Log($"Catalog begin backgroundSubmenu={backgroundSubmenu}");
        var catalog = await CatalogAsync().WaitAsync(backgroundSubmenu ? TimeSpan.FromSeconds(15) : TimeSpan.FromMilliseconds(1200));
        Log($"Catalog ready elapsedMs={clock.ElapsedMilliseconds} registrations={catalog.Length}");
        // Hidden commands must not activate their COM servers or evaluate selection state.
        var hidden = new HashSet<Guid>((hiddenCommands ?? Array.Empty<string>())
            .Select(id => Guid.TryParse(id, out var value) ? value : Guid.Empty));
        catalog = catalog.Where(registration => !hidden.Contains(registration.ClassId)).ToArray();
        var pathSnapshot = (string[])paths.Clone();
        var directorySnapshot = (bool[])directories.Clone();
        var entries = await (backgroundSubmenu
            ? ShellWorkLimits.SubmenuQueryAsync(() => DescribeAll(catalog, pathSnapshot, directorySnapshot))
            : ShellWorkLimits.QueryAsync(() => DescribeAll(catalog, pathSnapshot, directorySnapshot)));
        Log($"Query ready elapsedMs={clock.ElapsedMilliseconds} entries={entries.Length}");
        await MenuDiscoveryStore.RememberModernAsync(
            entries.Select(entry => new MenuCandidate(entry.ClassId.ToString("D"), entry.Title)));
        return entries;
    }

    private static Entry[] DescribeAll(ExplorerCommandRegistration[] catalog, string[] paths, bool[] directories)
    {
        Log($"Query architecture={RuntimeInformation.ProcessArchitecture} osArchitecture={RuntimeInformation.OSArchitecture} registrations={catalog.Length} selection={paths.Length}");
        Log("Selection types=" + string.Join(",", paths.Select((path, i) => directories[i] ? "Directory" : Path.GetExtension(path)).Distinct(StringComparer.OrdinalIgnoreCase)));
        var candidates = catalog.GroupBy(r => r.ClassId).Where(group => paths.Select((p, i) => group.Any(r => ExplorerCommandCatalog.Matches(r.ItemType, p, directories[i]))).All(x => x)).ToArray();
        Log($"Applicable classes={candidates.Length}; source=package-manifests-only");
        var entries = new List<Entry>();
        if (candidates.Length == 0) return Array.Empty<Entry>();
        IntPtr selection = CreateSelection(paths);
        try
        {
            foreach (var registration in candidates.Select(group => group.First()))
            {
                IExplorerCommand? command = null;
                try
                {
                    command = Create(registration.ClassId);
                    var entry = Describe(command, selection, registration.ClassId, Array.Empty<int>());
                    if (entry is not null) { entries.Add(entry); Log($"Visible {registration.ClassId} {entry.Title}"); }
                }
                catch (Exception ex) { Log($"Command {registration.ClassId} HRESULT=0x{ex.HResult:X8}: {ex.Message}"); }
                finally { Release(command); }
            }
        }
        finally { Marshal.Release(selection); }
        return entries.ToArray();
    }

    private static Entry? Describe(IExplorerCommand command, IntPtr selection, Guid id, int[] route)
    {
        if (route.Length > 6) return null;
        int hr = command.GetState(selection, false, out uint state);
        if (hr == unchecked((int)0x8000000A)) hr = command.GetState(selection, true, out state); // E_PENDING requires slow evaluation off the UI thread.
        if (hr < 0 || (state & 2) != 0) { Log($"State {id} HRESULT=0x{hr:X8} state={state}"); return null; }
        hr = command.GetTitle(selection, out IntPtr text);
        if (hr < 0) { Log($"Title {id} HRESULT=0x{hr:X8}"); return null; }
        string title;
        try { title = Marshal.PtrToStringUni(text) ?? ""; } finally { Marshal.FreeCoTaskMem(text); }
        if (string.IsNullOrWhiteSpace(title)) return null;
        var children = new List<Entry>();
        command.GetFlags(out uint flags);
        if ((flags & 1) != 0 && command.EnumSubCommands(out var enumerator) >= 0)
        {
            try
            {
                for (int i = 0; i < 128; i++)
                {
                    if (enumerator.Next(1, out var child, out uint fetched) != 0 || fetched == 0) break;
                    try
                    {
                        var entry = Describe(child, selection, id, route.Append(i).ToArray());
                        if (entry is not null) children.Add(entry);
                    }
                    finally { Release(child); }
                }
            }
            finally { Release(enumerator); }
        }
        string? iconLocation = null;
        IntPtr iconText = IntPtr.Zero;
        try
        {
            if (command.GetIcon(selection, out iconText) >= 0)
                iconLocation = Marshal.PtrToStringUni(iconText);
        }
        catch (Exception ex) { Log($"Icon {id}: {ex.Message}"); }
        finally { Marshal.FreeCoTaskMem(iconText); }
        return new(id, route, title, (state & 1) == 0, children.ToArray(), iconLocation);
    }

    public static Task InvokeAsync(Entry entry, string[] paths)
    {
        var snapshot = (string[])paths.Clone();
        var command = entry with { Route = (int[])entry.Route.Clone() };
        return ShellWorkLimits.CommandAsync(() =>
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Log($"Invoke begin class={command.ClassId} thread={Environment.CurrentManagedThreadId} apartment={Thread.CurrentThread.GetApartmentState()}");
            try { InvokeCore(command, snapshot); return true; }
            finally { Log($"Invoke end class={command.ClassId} elapsedMs={timer.ElapsedMilliseconds}"); }
        });
    }

    private static void InvokeCore(Entry entry, string[] paths)
    {
        IntPtr selection = CreateSelection(paths);
        IExplorerCommand? command = null;
        try
        {
            command = Create(entry.ClassId);
            foreach (int index in entry.Route)
            {
                Marshal.ThrowExceptionForHR(command!.EnumSubCommands(out var enumerator));
                IExplorerCommand? next = null;
                try
                {
                    for (int i = 0; i <= index; i++)
                    {
                        Release(next); next = null;
                        if (enumerator.Next(1, out next, out uint fetched) != 0 || fetched == 0) throw new InvalidOperationException(UiText.Get("MenuChanged"));
                    }
                    Release(command); command = next; next = null;
                }
                finally { Release(next); Release(enumerator); }
            }
            Marshal.ThrowExceptionForHR(command!.GetState(selection, true, out uint state));
            if ((state & 3) != 0) return;
            Marshal.ThrowExceptionForHR(command.Invoke(selection, IntPtr.Zero));
        }
        finally { Release(command); Marshal.Release(selection); }
    }
    private static IExplorerCommand Create(Guid id)
    {
        // Packaged surrogate commands must be activated out of process, as in Files.
        var iid = typeof(IExplorerCommand).GUID;
        int hr = CoCreateInstance(ref id, IntPtr.Zero, 4, ref iid, out var command);
        if (hr < 0)
            Log($"Activation {id} HRESULT=0x{hr:X8} process={RuntimeInformation.ProcessArchitecture} os={RuntimeInformation.OSArchitecture}");
        Marshal.ThrowExceptionForHR(hr);
        return command;
    }
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context,
        ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IExplorerCommand command);
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    private static void Release(object? value) { if (value is not null) Marshal.ReleaseComObject(value); }
    private static IntPtr CreateSelection(string[] paths)
    {
        var pidls = new List<IntPtr>();
        try
        {
            foreach (string path in paths)
            {
                Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out IntPtr pidl, 0, out _));
                pidls.Add(pidl);
            }
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out IntPtr array));
            return array;
        }
        finally { foreach (var pidl in pidls) Marshal.FreeCoTaskMem(pidl); }
    }
    [ComImport, Guid("A08CE4D0-FA25-44AB-B57C-C7B1C323E0B9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IExplorerCommand
    {
        [PreserveSig] int GetTitle(IntPtr items, out IntPtr title);
        [PreserveSig] int GetIcon(IntPtr items, out IntPtr icon);
        [PreserveSig] int GetToolTip(IntPtr items, out IntPtr tip);
        [PreserveSig] int GetCanonicalName(out Guid name);
        [PreserveSig] int GetState(IntPtr items, [MarshalAs(UnmanagedType.Bool)] bool slow, out uint state);
        [PreserveSig] int Invoke(IntPtr items, IntPtr bindContext);
        [PreserveSig] int GetFlags(out uint flags);
        [PreserveSig] int EnumSubCommands(out IEnumExplorerCommand commands);
    }
    [ComImport, Guid("A88826F8-186F-4987-AADE-EA0CEF8FBFE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumExplorerCommand { [PreserveSig] int Next(uint count, out IExplorerCommand command, out uint fetched); }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll")] private static extern int SHCreateShellItemArrayFromIDLists(uint count, [In] IntPtr[] pidls, out IntPtr array);
}
