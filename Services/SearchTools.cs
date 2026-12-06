using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

internal static class SearchTools
{
    public static string UserToolsDirectory
    {
        get
        {
            // Do not place user-managed tools inside MSIX's protected or virtualized directories.
            Guid localAppData = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
            Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(ref localAppData, 0x00010000, IntPtr.Zero, out IntPtr path));
            try { return Path.Combine(Marshal.PtrToStringUni(path)!, "DirTrail", "Tools"); }
            finally { Marshal.FreeCoTaskMem(path); }
        }
    }
    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    internal static string? FindInFolder(string root, string tool)
    {
        if (!Directory.Exists(root)) return null;
        string name = tool + ".exe";
        string arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        foreach (string relative in new[] { Path.Combine(arch, tool, name), Path.Combine(tool, name), name,
            Path.Combine("poppler", "Library", "bin", name), Path.Combine(tool, "Library", "bin", name) })
        {
            string candidate = Path.Combine(root, relative);
            if (File.Exists(candidate)) return candidate;
        }
        // Search only this dedicated folder, including upstream archive layouts. Never follow junctions.
        try
        {
            return Directory.EnumerateFiles(root, name, new EnumerationOptions {
                RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint, MatchCasing = MatchCasing.CaseInsensitive
            }).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static string? Resolve(string tool, string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.IsPathFullyQualified(configured) && File.Exists(configured) ? configured : null;
        return ResolveBundled(tool, "");
    }

    internal static string BundledExecutablePath(string tool)
    {
        string architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        return Path.Combine(AppContext.BaseDirectory, "Tools", architecture, tool == "rg" ? "ripgrep" : tool, tool + ".exe");
    }

    public static string? ResolveBundled(string tool, string legacyPath)
    {
        string name = tool + ".exe";
        if (tool is "rg" or "zoxide")
        {
            string bundled = BundledExecutablePath(tool);
            if (File.Exists(bundled)) return bundled;
        }
        if (Path.IsPathFullyQualified(legacyPath) && File.Exists(legacyPath)) return legacyPath;
        string? userTool = FindInFolder(UserToolsDirectory, tool);
        if (userTool is not null) return userTool;
        // Developer installations remain usable before the audited redistributables are staged.
        if (tool is "office-oxide" or "zoxide" or "rg")
        {
            string cargo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cargo", "bin", name);
            if (File.Exists(cargo)) return cargo;
        }
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                string path = Path.Combine(directory.Trim('"'), name);
                if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
            }
            catch (ArgumentException) { }
        }
        return null;
    }
}
