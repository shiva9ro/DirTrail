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
        if (_importingFavorites) throw new InvalidOperationException(UiText.Get("ImportBusy"));
        _importingFavorites = true;
        try
        {
            var paths = await ExplorerFavorites.ReadAsync();
            var home = _homeFolders.Where(entry => (_homeMask & entry.Flag) != 0).Select(entry => entry.Path);
            var merged = HomeFolders.Merge(_favorites, paths, home).ToList();
            int added = merged.Count - _favorites.Count;
            if (added > 0)
            {
                SaveFavorites(merged);
                if (_favorites.Count != merged.Count) throw new InvalidOperationException(UiText.Get("FavoritesSaveFailed"));
            }
            return added;
        }
        finally { _importingFavorites = false; }
    }
}
