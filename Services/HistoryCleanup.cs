using System;
using System.IO;

namespace DirTrail.Services;

internal static class HistoryCleanup
{
    internal static bool IsWithin(string path, string parent) =>
        path.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    // Only a missing-path error on an accessible volume/share is a deletion candidate.
    // Directory.Exists also returns false for access denied and unavailable devices.
    internal static bool IsMissing(string path)
    {
        string root = Path.GetPathRoot(path) ?? throw new ArgumentException("Absolute path required.");
        if ((File.GetAttributes(root) & FileAttributes.Directory) == 0) throw new IOException("Root unavailable.");
        try { File.GetAttributes(path); return false; }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 2 or 3)
        {
            File.GetAttributes(root); // A drive/share may have disconnected during the probe.
            return true;
        }
    }
}
