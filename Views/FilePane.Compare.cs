using System;
using System.Linq;
using DirTrail.Models;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    internal FileItem[] ComparisonSnapshot() => _items.Where(x => x.Name != "..").ToArray();

    internal void SelectComparisonPaths(string[] paths)
    {
        var selected = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        FileList.SelectedItems.Clear();
        foreach (var item in _items)
            if (selected.Contains(item.FullPath)) FileList.SelectedItems.Add(item);
    }
}
