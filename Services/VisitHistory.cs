using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal sealed record FolderVisit(string Path, DateTimeOffset LastVisited, long Count);

internal sealed class HistoryBranch
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public FolderVisit? Visit { get; init; }
    public List<string> Segments { get; init; } = new();
    public List<HistoryBranch> Children { get; init; } = new();
    public string Description => Path + (Visit is null ? "\n訪問先の親フォルダー" : Visit.Count == 0 ? "\nzoxideの履歴" : $"\n最終訪問: {Visit.LastVisited.ToLocalTime():yyyy/MM/dd HH:mm} · {Visit.Count}回");
}

// Stores path strings only. Rendering history never probes local or network folders.
internal sealed class VisitHistory
{
    public const int Capacity = 100;
    public int RetentionLimit { get; set; } = Capacity;
    public Task ClearAsync() => ChangeAsync(copy => { copy.Visits.Clear(); copy.Expansion.Clear(); });
    public Task TrimAsync() => ChangeAsync(copy => {
        int limit = Math.Clamp(RetentionLimit, 100, 10000);
        if (copy.Visits.Count > limit) copy.Visits.RemoveRange(limit, copy.Visits.Count - limit);
    }, skipUnchangedTrim: true);
    internal async Task<bool> TrySetRetentionLimitAsync(int limit, int allowedRemovals)
    {
        limit = Math.Clamp(limit, 100, 10000);
        bool applied = false;
        await ChangeAsync(copy => {
            if (copy.Visits.Count > limit) copy.Visits.RemoveRange(limit, copy.Visits.Count - limit);
        }, canChange: copy => Math.Max(0, copy.Visits.Count - limit) <= allowedRemovals,
        onChanged: () => { RetentionLimit = limit; applied = true; });
        return applied;
    }

    public sealed class Document
    {
        public List<FolderVisit> Visits { get; set; } = new();
        public List<string> HiddenPaths { get; set; } = new();
        public Dictionary<string, bool> Expansion { get; set; } = new();
    }
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1);
    private Document _data = new();
    private bool _loaded;
    private bool _needsPersistence;
    public VisitHistory(string file) => _file = file;
    public IReadOnlyList<FolderVisit> Visits => _data.Visits;
    public bool IsHidden(string path) => _data.HiddenPaths.Contains(path, StringComparer.OrdinalIgnoreCase);
    public bool IsExpanded(string path) => !_data.Expansion.TryGetValue(path, out bool expanded) || expanded;

    public static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("絶対パスが必要です。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Replace('/', '\\')));
    }

    public async Task LoadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_loaded) return;
            if (File.Exists(_file))
            {
                var document = JsonSerializer.Deserialize<Document>(await File.ReadAllTextAsync(_file))
                    ?? throw new InvalidDataException("履歴ファイルを読み取れません。");
                var visits = new Dictionary<string, FolderVisit>(StringComparer.OrdinalIgnoreCase);
                foreach (var visit in document.Visits ?? new())
                {
                    try
                    {
                        string path = Normalize(visit.Path);
                        if (!visits.TryGetValue(path, out var old) || old.LastVisited < visit.LastVisited)
                            visits[path] = visit with { Path = path, Count = Math.Max(1, visit.Count) };
                    }
                    catch (ArgumentException) { }
                }
                _data = new Document { Visits = visits.Values.OrderByDescending(v => v.LastVisited).Take(10000).ToList(),
                    HiddenPaths = document.HiddenPaths ?? new(),
                    Expansion = new Dictionary<string, bool>(document.Expansion ?? new(), StringComparer.OrdinalIgnoreCase) };
                // Startup trimming must still persist any repairs performed by LoadAsync.
                _needsPersistence = document.Visits is null || !_data.Visits.SequenceEqual(document.Visits)
                    || document.HiddenPaths is null || document.Expansion is null;
            }
            _loaded = true;
        }
        finally { _gate.Release(); }
    }

    public Task RecordAsync(string path) => ChangeAsync(copy =>
    {
        path = Normalize(path);
        copy.HiddenPaths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        var old = copy.Visits.FirstOrDefault(v => string.Equals(v.Path, path, StringComparison.OrdinalIgnoreCase));
        copy.Visits.RemoveAll(v => string.Equals(v.Path, path, StringComparison.OrdinalIgnoreCase));
        copy.Visits.Insert(0, new FolderVisit(path, DateTimeOffset.UtcNow, (old?.Count ?? 0) + 1));
        int limit = Math.Clamp(RetentionLimit, 100, 10000); if (copy.Visits.Count > limit) copy.Visits.RemoveRange(limit, copy.Visits.Count - limit);
    });

    public Task RemoveAsync(string path) => ChangeAsync(copy =>
        copy.Visits.RemoveAll(v => string.Equals(v.Path, path, StringComparison.OrdinalIgnoreCase)));

    public Task RemoveManyAsync(IEnumerable<string> paths) => ChangeAsync(copy =>
    {
        var removed = paths.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        copy.Visits.RemoveAll(v => removed.Contains(v.Path));
        copy.HiddenPaths = copy.HiddenPaths.Concat(removed).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    });

    public Task SetExpandedAsync(string path, bool expanded) => ChangeAsync(copy => copy.Expansion[path] = expanded);
    public Task SetExpansionsAsync(IReadOnlyDictionary<string, bool> states) => ChangeAsync(copy =>
    {
        foreach (var pair in states) copy.Expansion[pair.Key] = pair.Value;
    });

    private async Task ChangeAsync(Action<Document> change, Func<Document, bool>? canChange = null, Action? onChanged = null,
        bool skipUnchangedTrim = false)
    {
        await LoadAsync();
        await _gate.WaitAsync();
        try
        {
            var copy = new Document { Visits = _data.Visits.ToList(),
                HiddenPaths = _data.HiddenPaths.ToList(),
                Expansion = new Dictionary<string, bool>(_data.Expansion, StringComparer.OrdinalIgnoreCase) };
            if (canChange is not null && !canChange(copy)) return;
            change(copy);
            // Discard obsolete expansion state, including paths removed by retention.
            var ancestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var visit in copy.Visits)
                for (string? path = visit.Path; path is not null; path = TreeParent(path)) ancestors.Add(path);
            foreach (string key in copy.Expansion.Keys.Where(k => !ancestors.Contains(k)).ToArray()) copy.Expansion.Remove(key);
            // Trim and obsolete-expansion pruning can only remove entries. Equal
            // counts therefore mean no changes, unless loading repaired the document.
            if (skipUnchangedTrim && !_needsPersistence && copy.Visits.Count == _data.Visits.Count
                && copy.Expansion.Count == _data.Expansion.Count) return;
            string json = JsonSerializer.Serialize(copy);
            await Task.Run(async () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllTextAsync(temporary, json);
                    File.Move(temporary, _file, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            });
            _data = copy;
            _needsPersistence = false;
            onChanged?.Invoke();
        }
        finally { _gate.Release(); }
    }

    // A UNC share is a filesystem root, but history groups shares under their server.
    private static string TreeRoot(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) &&
            !path.StartsWith(@"\\?\", StringComparison.Ordinal) &&
            !path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            int separator = path.IndexOf('\\', 2);
            return separator < 0 ? path : path[..separator];
        }
        return Path.GetPathRoot(path)!;
    }

    private static string? TreeParent(string path)
    {
        string root = TreeRoot(path);
        if (string.Equals(path.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return null;
        string? parent = Path.GetDirectoryName(path);
        return string.IsNullOrEmpty(parent) ? root : parent;
    }

    private sealed class Node
    {
        public string Name = "", Path = "";
        public FolderVisit? Visit;
        public Dictionary<string, Node> Children = new(StringComparer.OrdinalIgnoreCase);
    }

    public static List<HistoryBranch> Build(IEnumerable<FolderVisit> visits, string query = "", int limit = 100)
    {
        var all = visits.ToDictionary(v => v.Path, StringComparer.OrdinalIgnoreCase);
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var selected = all.Values.Where(v => terms.All(t => v.Path.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(v => v.LastVisited).Take(limit);
        var roots = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var visit in selected)
        {
            string root = TreeRoot(visit.Path);
            if (!roots.TryGetValue(root, out var node)) roots[root] = node = new Node { Name = root, Path = Normalize(root) };
            foreach (string part in visit.Path.Substring(root.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!node.Children.TryGetValue(part, out var next))
                    node.Children[part] = next = new Node { Name = part, Path = Path.Combine(node.Path, part) };
                node = next;
            }
        }
        void Mark(Node node)
        {
            all.TryGetValue(node.Path, out node.Visit);
            foreach (var child in node.Children.Values) Mark(child);
        }
        HistoryBranch Compact(Node first)
        {
            var node = first;
            string name = first.Name;
            var segments = new List<string> { first.Path };
            while (node.Visit is null && node.Children.Count == 1)
            {
                node = node.Children.Values.First();
                name = name.TrimEnd('\\') + "\\" + node.Name;
                segments.Add(node.Path);
            }
            return new HistoryBranch { Name = name, Path = node.Path, Visit = node.Visit, Segments = segments,
                Children = node.Children.Values.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).Select(Compact).ToList() };
        }
        foreach (var root in roots.Values) Mark(root);
        return roots.Values.OrderBy(n => n.Path, StringComparer.OrdinalIgnoreCase).Select(Compact).ToList();
    }
}
