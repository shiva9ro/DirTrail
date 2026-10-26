using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal sealed record SidebarLayout(double PlacesRatio = 0.5, bool PlacesCollapsed = false, bool HistoryCollapsed = false)
{
    public SidebarLayout Normalize() => this with { PlacesRatio = double.IsFinite(PlacesRatio) ? Math.Clamp(PlacesRatio, 0.15, 0.85) : 0.5 };
}

internal sealed class SidebarLayoutStore
{
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1);
    public SidebarLayoutStore(string file) => _file = file;

    public async Task<SidebarLayout> LoadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!File.Exists(_file)) return new();
            return (JsonSerializer.Deserialize<SidebarLayout>(await File.ReadAllTextAsync(_file)) ?? new()).Normalize();
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(SidebarLayout layout)
    {
        await _gate.WaitAsync();
        try
        {
            await Task.Run(async () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(layout.Normalize()));
                    File.Move(temporary, _file, true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            });
        }
        finally { _gate.Release(); }
    }
}
