using System;
using System.Linq;
namespace DirTrail.Services;
internal static class PortableLocation
{
    internal const string Root = "portable://";
    // StorageDevice's selector also returns mounted volumes; those belong in the drive tree.
    internal static bool IsMountedVolumeDevice(string id) =>
        id.StartsWith(@"\\?\STORAGE#Volume#", StringComparison.OrdinalIgnoreCase);
    internal static bool IsPortable(string path) => path.StartsWith(Root, StringComparison.OrdinalIgnoreCase);
    internal static string Child(string parent, string name) => (parent == Root ? Root : parent.TrimEnd('/') + "/") + Uri.EscapeDataString(name);
    internal static string Device(string id) => Root + Uri.EscapeDataString(id);
    internal static string[] Parts(string path)
    {
        if (!IsPortable(path)) throw new ArgumentException("端末のパスではありません。");
        var parts = path[Root.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        if (parts.Skip(1).Any(part => part is "." or ".." || part.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0))
            throw new ArgumentException("端末のパスが不正です。");
        return parts;
    }
    internal static bool CanWriteTo(string path) => IsPortable(path) && Parts(path).Length >= 2;
    internal static bool CanModify(string path) => IsPortable(path) && Parts(path).Length >= 3;
    internal static bool IsValid(string path)
    {
        try { _ = Parts(path); return true; }
        catch (ArgumentException) { return false; }
        catch (UriFormatException) { return false; }
    }
    internal static string? Parent(string path)
    {
        if (path == Root) return null;
        int cut = path.LastIndexOf('/');
        return cut < Root.Length ? Root : path[..cut];
    }
}
