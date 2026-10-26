using System;
using System.IO;
namespace DirTrail.Services;
internal static class HistoryPreferences
{
    internal static bool IsExcluded(string path, string exclusions)
    {
        foreach (var line in exclusions.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Path.IsPathFullyQualified(line) || !Path.IsPathFullyQualified(path)) continue;
            string prefix, candidate;
            try {
                prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(line)).Replace('/', '\\');
                candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Replace('/', '\\');
            } catch (ArgumentException) { continue; }
              catch (NotSupportedException) { continue; }
            if (candidate.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith(prefix.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
