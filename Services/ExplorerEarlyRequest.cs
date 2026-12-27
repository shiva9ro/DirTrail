using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

// Accept only unambiguous filesystem requests and the Recycle Bin. Other Explorer
// command lines continue through Windows and the existing window takeover path.
internal sealed record ExplorerEarlyRequest(string Path, string? SelectedPath, string Arguments)
{
    internal static ExplorerEarlyRequest? Parse(string commandLine, string explorerExe)
    {
        if (string.IsNullOrWhiteSpace(commandLine) || commandLine.Length > 32767) return null;
        IntPtr argv = CommandLineToArgvW(commandLine, out int count);
        if (argv == IntPtr.Zero) return null;
        try
        {
            if (count != 2) return null;
            string image = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv)) ?? "";
            if (!image.Equals(explorerExe, StringComparison.OrdinalIgnoreCase) &&
                !image.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return null;
            // Preserve the original argument spelling for a real Explorer retry.
            int end = commandLine[0] == '"' ? commandLine.IndexOf('"', 1) + 1 : commandLine.IndexOfAny([' ', '\t']);
            if (end <= 0 || end >= commandLine.Length) return null;
            string arguments = commandLine[end..].TrimStart();
            if (arguments.Length == 0) return null;
            string value = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, IntPtr.Size)) ?? "";
            bool select = value.StartsWith("/select,", StringComparison.OrdinalIgnoreCase);
            if (select) value = value[8..];
            else if (value.StartsWith("/n,", StringComparison.OrdinalIgnoreCase)) value = value[3..];

            // Explorer accepts a quoted folder ending in a single backslash, but
            // CommandLineToArgvW consumes that backslash as a quote escape. Recover
            // only this exact single-folder form; all normal path validation still applies.
            if (!select && value.TrimEnd().EndsWith('"') && TryReadQuotedTrailingSeparator(arguments) is { } folder)
                value = folder;
            bool recycle = IsRecycleBin(value);
            if (recycle && select) return null;
            string? path = recycle ? "--recycle" : NormalizeFileSystemPath(value);
            if (path is null) return null;
            string? parent = path;
            if (select)
            {
                parent = System.IO.Path.GetDirectoryName(path);
                if (parent is null && path.StartsWith(@"\\", StringComparison.Ordinal))
                {
                    int separator = path.LastIndexOf('\\');
                    if (separator > 1) parent = path[..separator];
                }
                if (parent is null) return null;
                parent = NormalizeFileSystemPath(parent);
                if (parent is null) return null;
            }
            return new(parent, select ? path : null, arguments);
        }
        catch (ArgumentException) { return null; }
        catch (IOException) { return null; }
        finally { LocalFree(argv); }
    }

    private static string? TryReadQuotedTrailingSeparator(string arguments)
    {
        ReadOnlySpan<char> quoted = arguments.AsSpan().TrimEnd();
        if (quoted.StartsWith("/n,", StringComparison.OrdinalIgnoreCase)) quoted = quoted[3..];
        if (quoted.Length < 3 || quoted[0] != '"' || quoted[^1] != '"' || quoted[^2] != '\\') return null;
        var path = quoted[1..^1];
        return path.IndexOf('"') >= 0 ? null : path.ToString();
    }

    internal static bool IsRecycleBin(string value) =>
        value.Equals("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("::{645FF040-5081-101B-9F08-00AA002F954E}", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("shell:::{645FF040-5081-101B-9F08-00AA002F954E}", StringComparison.OrdinalIgnoreCase);

    internal static string? NormalizeFileSystemPath(string value)
    {
        bool unc = value.StartsWith(@"\\", StringComparison.Ordinal);
        if (unc && (value.Length < 3 || value[2] is '?' or '.')) return null;
        if (!unc && (value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] != '\\')) return null;
        int start = unc ? 2 : 3;
        if (value.AsSpan(start).IndexOfAny(':', '"', '\0') >= 0 || value.IndexOfAny(['*', '?', '<', '>', '|', '/']) >= 0) return null;
        foreach (string part in value[start..].TrimEnd('\\').Split('\\'))
            if ((unc && part.Length == 0) || part.EndsWith('.') || part.EndsWith(' ') || part.AsSpan().IndexOfAnyInRange('\u0001', '\u001f') >= 0) return null;
        return unc ? value.TrimEnd('\\') : System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(value));
    }

    internal bool CanTakeEarly()
    {
        if (Path == "--recycle" || Path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        // GetDriveType only classifies the drive; do not query remote file attributes.
        string? root = System.IO.Path.GetPathRoot(Path);
        return root is not null && (GetDriveType(root) == 4 || IsExistingFixedLocalPath());
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveType(string rootPathName);
    internal bool IsExistingFixedLocalPath()
    {
        try
        {
            string target = SelectedPath ?? Path;
            string? root = System.IO.Path.GetPathRoot(target);
            if (root is null || new DriveInfo(root).DriveType != DriveType.Fixed) return false;
            // Do not follow junctions, symlinks, cloud placeholders or remote mounts
            // on the early path. Let Explorer handle these normally.
            const FileAttributes excluded = FileAttributes.ReparsePoint | FileAttributes.Offline;
            string current = target;
            while (true)
            {
                FileAttributes attributes = File.GetAttributes(current);
                if ((attributes & excluded) != 0) return false;
                if ((SelectedPath is null || !current.Equals(target, StringComparison.OrdinalIgnoreCase)) &&
                    (attributes & FileAttributes.Directory) == 0) return false;
                if (current.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
                string? parent = System.IO.Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || parent == current) return false;
                current = parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { return false; }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
