using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

internal static class SearchTools
{
    public static string? Resolve(string tool, string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.IsPathFullyQualified(configured) && File.Exists(configured) ? configured : null;
        string name = tool + ".exe";
        string arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        string bundled = Path.Combine(AppContext.BaseDirectory, "Tools", arch, tool, name);
        if (File.Exists(bundled)) return bundled;
        // Preserve upstream Poppler's Library/bin + share/poppler layout when staging it.
        string upstream = Path.Combine(AppContext.BaseDirectory, "Tools", arch, tool, "Library", "bin", name);
        if (File.Exists(upstream)) return upstream;
        // Developer installations remain usable before the audited redistributables are staged.
        if (tool == "office-oxide")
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
