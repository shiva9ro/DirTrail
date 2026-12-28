using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal sealed record FolderViewSettings(int ViewMode = 0, string SortColumn = "Name", bool SortDescending = false, bool ShowHidden = false, bool ShowSystem = false, string ColumnWidths = "4,1.8,1.2,1", bool? GroupByCreated = null, string VisibleColumns = "Name,Modified,Type,Size")
{
    public FolderViewSettings Normalize() => new(
        ViewMode is >= 0 and <= 4 ? ViewMode : 0,
        SortColumn is "Name" or "Type" or "Size" or "Modified" or "Created" or "Extension" or "Attributes" ? SortColumn : "Name",
        SortDescending, ShowHidden, ShowSystem, ColumnWidths, GroupByCreated, VisibleColumns);
}

// Shared persistence, but no change notifications: open panes keep their own snapshot.
internal sealed class FolderViewSettingsStore
{
    public static FolderViewSettingsStore Shared { get; } = new(Path.Combine(AppDataPaths.DirectoryPath, "folder-views.json"));
    internal static bool Remember { get; set; } = true;
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1);
    private Dictionary<string, FolderViewSettings>? _settings;
    public FolderViewSettingsStore(string file) => _file = file;
    private static string Key(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private async Task EnsureLoadedAsync()
    {
        if (_settings is not null) return;
        var loaded = File.Exists(_file)
            ? JsonSerializer.Deserialize<Dictionary<string, FolderViewSettings>>(await File.ReadAllTextAsync(_file))
            : null;
        var settings = new Dictionary<string, FolderViewSettings>(StringComparer.OrdinalIgnoreCase);
        if (loaded is not null)
            foreach (var pair in loaded)
                if (pair.Value is not null) settings[Key(pair.Key)] = pair.Value.Normalize();
        _settings = settings;
    }

    public async Task<FolderViewSettings> LoadAsync(string path)
    {
        await _gate.WaitAsync();
        try
        {
            if (!Remember) return new();
            await EnsureLoadedAsync();
            return _settings!.TryGetValue(Key(path), out var value) ? value : new();
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(string path, FolderViewSettings value)
    {
        await _gate.WaitAsync();
        try
        {
            if (!Remember) return;
            await EnsureLoadedAsync();
            var next = new Dictionary<string, FolderViewSettings>(_settings!, StringComparer.OrdinalIgnoreCase)
            { [Key(path)] = value.Normalize() };
            await Task.Run(async () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(next));
                    // Windows can reject replacement while another process briefly reads
                    // the existing file, even with delete sharing. Retry only the move.
                    for (int attempt = 0; ; attempt++)
                    {
                        try { File.Move(temporary, _file, true); break; }
                        catch (Exception ex) when (attempt < 4 &&
                            (ex is IOException or UnauthorizedAccessException) &&
                            ex.HResult is unchecked((int)0x80070005) or unchecked((int)0x80070020) or unchecked((int)0x80070021))
                        {
                            await Task.Delay(50 << attempt);
                        }
                    }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            });
            _settings = next;
        }
        finally { _gate.Release(); }
    }
}
