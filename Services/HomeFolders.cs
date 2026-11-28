using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
namespace DirTrail.Services;
internal static class HomeFolders
{
    internal sealed record Entry(int Flag, string Path, string Glyph)
    {
        public string Name => FolderName(Path);
    }
    internal static string FolderName(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }
    private static readonly Lazy<Entry[]> Entries = new(() => new[] {
        new Entry(1, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "\uE77B"),
        new Entry(2, Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "\uE7F4"),
        new Entry(4, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "\uE8A5"),
        new Entry(8, DownloadDateGroups.DownloadsPath, "\uE896"),
        new Entry(16, Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "\uEB9F"),
        new Entry(32, Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "\uE8D6"),
        new Entry(64, Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "\uE714") });
    internal static Entry[] Get() => Entries.Value;
    internal static string? IconFor(string? path) => string.IsNullOrWhiteSpace(path) ? null :
        Get().FirstOrDefault(entry => !string.IsNullOrWhiteSpace(entry.Path) &&
            string.Equals(Path.TrimEndingDirectorySeparator(entry.Path), Path.TrimEndingDirectorySeparator(path),
                StringComparison.OrdinalIgnoreCase))?.Glyph;
    internal static string[] Merge(IEnumerable<string> existing, IEnumerable<string> incoming, IEnumerable<string> home)
    {
        var result = existing.ToList();
        var seen = new HashSet<string>(existing.Concat(home).Select(Path.TrimEndingDirectorySeparator), StringComparer.OrdinalIgnoreCase);
        foreach (var path in incoming)
            if (seen.Add(Path.TrimEndingDirectorySeparator(path))) result.Add(path);
        return result.ToArray();
    }
}
