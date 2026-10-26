using System;
using System.Linq;
using System.Threading.Tasks;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FolderTree
{
    internal string[] FavoritePaths => _favorites.ToArray();
    private bool _importingFavorites;
    internal async Task<int> ImportExplorerFavoritesAsync()
    {
        if (_importingFavorites) throw new InvalidOperationException("取り込み中です。");
        _importingFavorites = true;
        try
        {
            var paths = await ExplorerFavorites.ReadAsync();
            var merged = _favorites.ToList();
            foreach (var path in paths)
                if (!merged.Any(existing => SamePath(existing, path))) merged.Add(path);
            int added = merged.Count - _favorites.Count;
            if (added > 0)
            {
                SaveFavorites(merged);
                if (_favorites.Count != merged.Count) throw new InvalidOperationException("お気に入りを保存できませんでした。");
            }
            return added;
        }
        finally { _importingFavorites = false; }
    }
}
