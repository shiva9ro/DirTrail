using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DirTrail.Services;

// Address editors may return a localized Shell name rather than the filesystem
// path. Only accept that name for an exact, verified known folder or drive root.
internal static class FileDialogPathIdentity
{
    internal enum MatchKind { None, Path, NetworkMapping, KnownFolder, DriveRoot }
    internal sealed record ShellFolder(string DisplayName, string FileSystemPath, MatchKind Kind);

    internal static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            // A bare server is a Shell namespace location, not a save folder.
            if (full.StartsWith(@"\\", StringComparison.Ordinal) &&
                full[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 2) return null;
            return full;
        }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
        catch (IOException) { return null; }
    }

    internal static bool SamePath(string? a, string? b) => Normalize(a) is { } first && Normalize(b) is { } second &&
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    internal static MatchKind MatchObserved(string? observed, string requested)
        => MatchObserved(observed, requested, GetMappedRoot, ReadShellFolder);

    internal static MatchKind MatchObserved(string? observed, string requested,
        Func<string, string?> getMappedRoot, Func<string, ShellFolder?> readShellFolder)
    {
        if (Normalize(requested) is not { } destination || string.IsNullOrWhiteSpace(observed)) return MatchKind.None;
        if (Normalize(observed) is { } actual)
        {
            if (SamePath(actual, destination)) return MatchKind.Path;
            if (string.Equals(Path.GetPathRoot(actual), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase)) return MatchKind.None;
            string first = ExpandMappedPath(actual, getMappedRoot);
            string second = ExpandMappedPath(destination, getMappedRoot);
            return SamePath(first, second) ? MatchKind.NetworkMapping : MatchKind.None;
        }
        // Never resolve an arbitrary relative path or a Shell namespace URI.
        if (observed.Contains('\\') || observed.Contains('/')) return MatchKind.None;
        bool driveRoot = IsDriveRoot(destination);
        if (observed.Contains(':') && (!driveRoot || !observed.EndsWith($"({destination[..2]})", StringComparison.OrdinalIgnoreCase)))
            return MatchKind.None;
        var identity = readShellFolder(destination);
        if (identity is null || !SamePath(identity.FileSystemPath, destination) ||
            !string.Equals(identity.DisplayName, observed, StringComparison.OrdinalIgnoreCase)) return MatchKind.None;
        if (identity.Kind == MatchKind.DriveRoot && (!driveRoot ||
            !observed.EndsWith($"({destination[..2]})", StringComparison.OrdinalIgnoreCase))) return MatchKind.None;
        return identity.Kind is MatchKind.KnownFolder or MatchKind.DriveRoot ? identity.Kind : MatchKind.None;
    }

    private static bool IsDriveRoot(string path) => path.Length == 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    private static string ExpandMappedPath(string path, Func<string, string?> getMappedRoot)
    {
        string? root = Path.GetPathRoot(path);
        if (root is null || !IsDriveRoot(root)) return path;
        if (Normalize(getMappedRoot(root[..2])) is not { } remote || !remote.StartsWith(@"\\", StringComparison.Ordinal)) return path;
        return Normalize(Path.Combine(remote, path[root.Length..])) ?? path;
    }

    private static string? GetMappedRoot(string drive)
    {
        int size = 1024;
        var buffer = new StringBuilder(size);
        int result = WNetGetConnection(drive, buffer, ref size);
        if (result == 234 && size > buffer.Capacity && size <= 32768) // ERROR_MORE_DATA
        {
            buffer = new StringBuilder(size);
            result = WNetGetConnection(drive, buffer, ref size);
        }
        return result == 0 ? buffer.ToString() : null;
    }

    internal static ShellFolder? ReadShellFolder(string path)
    {
        IntPtr pidl = IntPtr.Zero;
        object? manager = null;
        IKnownFolder? folder = null;
        try
        {
            MatchKind kind;
            if (IsDriveRoot(path))
            {
                if (SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out _) < 0) return null;
                kind = MatchKind.DriveRoot;
            }
            else
            {
                manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("4df0c730-df9d-4ae3-9153-aa6b82e9795a"))!);
                if (manager is not IKnownFolderManager known ||
                    known.FindFolderFromPath(path, 0, out folder) < 0 || folder is null || // FFFP_EXACTMATCH
                    folder.GetId(out Guid id) < 0 ||
                    SHGetKnownFolderIDList(ref id, 0x4000, IntPtr.Zero, out pidl) < 0) return null; // KF_FLAG_DONT_VERIFY
                kind = MatchKind.KnownFolder;
            }
            if (pidl == IntPtr.Zero) return null;
            string? display = ReadName(pidl, 0); // SIGDN_NORMALDISPLAY
            string? filesystem = ReadName(pidl, 0x80058000); // SIGDN_FILESYSPATH
            return !string.IsNullOrEmpty(display) && Normalize(filesystem) is { } full && SamePath(full, path)
                ? new ShellFolder(display, full, kind) : null;
        }
        catch (COMException) { return null; }
        catch (InvalidCastException) { return null; }
        finally
        {
            if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
            if (folder is not null) Marshal.ReleaseComObject(folder);
            if (manager is not null) Marshal.ReleaseComObject(manager);
        }
    }

    private static string? ReadName(IntPtr pidl, uint kind)
    {
        IntPtr name = IntPtr.Zero;
        try { return SHGetNameFromIDList(pidl, kind, out name) >= 0 ? Marshal.PtrToStringUni(name) : null; }
        finally { if (name != IntPtr.Zero) Marshal.FreeCoTaskMem(name); }
    }

    [ComImport, Guid("8be2d872-86aa-4d47-b776-32cca40c7018"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKnownFolderManager
    {
        void Slot0(); void Slot1(); void Slot2(); void Slot3(); void Slot4(); void Slot5(); void Slot6();
        [PreserveSig] int FindFolderFromPath([MarshalAs(UnmanagedType.LPWStr)] string path, int flags,
            [MarshalAs(UnmanagedType.Interface)] out IKnownFolder? folder);
    }
    [ComImport, Guid("3aa7af7e-9b36-420c-a8e3-f77d4674a488"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKnownFolder
    {
        [PreserveSig] int GetId(out Guid id);
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetGetConnection(string drive, StringBuilder remote, ref int length);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderIDList(ref Guid id, uint flags, IntPtr token, out IntPtr pidl);
    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint kind, out IntPtr name);
}
