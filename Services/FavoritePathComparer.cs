using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

// Compare components so a parent and its descendants stay together. No network access.
internal sealed class FavoritePathComparer : IComparer<string>
{
    public static FavoritePathComparer Instance { get; } = new();
    public int Compare(string? x, string? y)
    {
        if (x is null || y is null) return StringComparer.OrdinalIgnoreCase.Compare(x, y);
        bool networkX = x.StartsWith(@"\\"), networkY = y.StartsWith(@"\\");
        if (networkX != networkY) return networkX ? 1 : -1;
        var left = x.TrimEnd('\\').Split('\\');
        var right = y.TrimEnd('\\').Split('\\');
        for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            int result = StrCmpLogicalW(left[i], right[i]);
            if (result != 0) return result;
        }
        return left.Length.CompareTo(right.Length);
    }
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string left, string right);
}
