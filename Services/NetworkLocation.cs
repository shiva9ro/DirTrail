using System;
using System.IO;

namespace DirTrail.Services;

internal static class NetworkLocation
{
    public static bool IsNetwork(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;

        try
        {
            string? root = Path.GetPathRoot(path);
            return root is { Length: 3 } && new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
