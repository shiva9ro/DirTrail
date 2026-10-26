using System;
using System.Collections.Generic;
using System.Linq;
using DirTrail.Models;

namespace DirTrail.Services;

internal static class FolderComparison
{
    internal sealed record Result(string[] Left, string[] Right, int MatchingFiles, int UncheckedFolders);

    // Metadata comparison only. Matching directory names never prove matching contents.
    internal static Result Compare(FileItem[] left, FileItem[] right)
    {
        var l = left.Where(x => x.Name != "..").ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        var r = right.Where(x => x.Name != "..").ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        var leftPaths = new List<string>();
        var rightPaths = new List<string>();
        int same = 0, folders = 0;
        foreach (string name in l.Keys.Union(r.Keys, StringComparer.OrdinalIgnoreCase))
        {
            l.TryGetValue(name, out var a);
            r.TryGetValue(name, out var b);
            if (a is null) { rightPaths.Add(b!.FullPath); continue; }
            if (b is null) { leftPaths.Add(a.FullPath); continue; }
            if (a.IsDirectory && b.IsDirectory) { folders++; continue; }
            if (!a.IsDirectory && !b.IsDirectory && a.Size == b.Size &&
                a.Modified != default && b.Modified != default &&
                Math.Abs((a.Modified - b.Modified).TotalSeconds) <= 2)
            { same++; continue; }
            leftPaths.Add(a.FullPath);
            rightPaths.Add(b.FullPath);
        }
        return new(leftPaths.ToArray(), rightPaths.ToArray(), same, folders);
    }
}
