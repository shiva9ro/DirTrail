using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static class HistoryCleanup
{
    internal readonly record struct ScanProgress(int Checked, int Total, int Missing, int Unknown);
    internal sealed record ScanResult(string[] MissingPaths, ScanProgress Progress);

    internal static async Task<ScanResult> ScanAsync(string[] all, CancellationToken token, Action<ScanProgress>? report = null)
    {
        var missing = new List<string>();
        var unavailableRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int checkedCount = 0, unknown = 0;
        ScanProgress Progress() => new(checkedCount, all.Length, missing.Count, unknown);
        report?.Invoke(Progress());
        try
        {
            foreach (string path in all.Take(1000))
            {
                token.ThrowIfCancellationRequested();
                string root = Path.GetPathRoot(path) ?? path;
                try
                {
                    if (unavailableRoots.Contains(root)) unknown++;
                    else if (await DirectoryWork.RunAsync(() => IsMissing(path), token,
                        network: path.StartsWith(@"\\", StringComparison.Ordinal))) missing.Add(path);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { unknown++; unavailableRoots.Add(root); }
                checkedCount++;
                report?.Invoke(Progress());
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        return new(missing.ToArray(), Progress());
    }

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
