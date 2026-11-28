using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal sealed record MenuCandidate(string Id, string Title);
internal sealed record MenuCandidates(MenuCandidate[] Legacy, MenuCandidate[] Modern);

// Discovery metadata is separate from the user's checked/hidden/order preferences.
internal static class MenuDiscoveryStore
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static MenuCandidates? _known;
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DirTrail", "menu-candidates.json");
    internal static MenuCandidate[] Merge(IEnumerable<MenuCandidate>? previous, IEnumerable<MenuCandidate> discovered) =>
        (previous ?? Array.Empty<MenuCandidate>()).Concat(discovered)
        .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Id) && !string.IsNullOrWhiteSpace(item.Title))
        .GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.Last()).ToArray();

    private static async Task LoadAsync()
    {
        if (_known is not null) return;
        try
        {
            _known = JsonSerializer.Deserialize<MenuCandidates>(await File.ReadAllTextAsync(FilePath));
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        _known ??= new(Array.Empty<MenuCandidate>(), Array.Empty<MenuCandidate>());
        _known = new(Merge(_known.Legacy, Array.Empty<MenuCandidate>()), Merge(_known.Modern, Array.Empty<MenuCandidate>()));
    }
    internal static async Task<MenuCandidates> ReadAsync()
    {
        await Gate.WaitAsync();
        try { await LoadAsync(); return new((MenuCandidate[])_known!.Legacy.Clone(), (MenuCandidate[])_known.Modern.Clone()); }
        finally { Gate.Release(); }
    }
    internal static Task RememberModernAsync(IEnumerable<MenuCandidate> entries) => RememberAsync(entries, modern: true);
    internal static Task RememberLegacyAsync(IEnumerable<MenuCandidate> entries) => RememberAsync(entries, modern: false);

    private static async Task RememberAsync(IEnumerable<MenuCandidate> entries, bool modern)
    {
        var candidates = entries.ToArray();
        if (candidates.Length == 0) return;
        await Gate.WaitAsync();
        try
        {
            await LoadAsync();
            var previous = modern ? _known!.Modern : _known!.Legacy;
            var merged = Merge(previous, candidates);
            if (previous.SequenceEqual(merged)) return;
            _known = modern ? _known! with { Modern = merged } : _known! with { Legacy = merged };
            await PersistAsync();
        }
        finally { Gate.Release(); }
    }

    private static async Task PersistAsync()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temporary = FilePath + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(_known));
            File.Move(temporary, FilePath, true);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }
}
