using System;
using System.Collections.Generic;

namespace DirTrail.Services;

// UI-thread state; clipboard replacement invalidates pending cut visuals.
internal static class CutSelection
{
    private static readonly HashSet<string> Paths = new(StringComparer.OrdinalIgnoreCase);
    private static uint _sequence;
    internal static event Action? Changed;
    internal static bool Contains(string path) => Paths.Contains(path);
    internal static void Set(IEnumerable<string> paths, uint sequence)
    {
        Paths.Clear();
        Paths.UnionWith(paths);
        _sequence = sequence;
        Changed?.Invoke();
    }
    internal static void Invalidate(uint sequence)
    {
        if (_sequence == sequence || Paths.Count == 0) return;
        Paths.Clear();
        _sequence = sequence;
        Changed?.Invoke();
    }
}
