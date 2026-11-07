using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public class HomeFoldersTests
{
    [Fact]
    public void ImportExcludesVisibleHomeAndExistingFavoritesIgnoringCaseAndTrailingSlash()
    {
        var result = HomeFolders.Merge(
            new[] { @"C:\Work" },
            new[] { @"c:\work\", @"C:\Users\Person\Pictures\", @"\\server\share\Team", @"\\SERVER\share\Team\" },
            new[] { @"C:\Users\Person\Pictures" });
        Assert.Equal(new[] { @"C:\Work", @"\\server\share\Team" }, result);
    }

    [Fact]
    public void HiddenHomeCanBeImportedAndExistingFavoritesArePreserved()
    {
        var result = HomeFolders.Merge(new[] { @"C:\Users\Person\Documents" },
            new[] { @"C:\Users\Person\Pictures" }, new[] { @"C:\Users\Person\Documents" });
        Assert.Equal(new[] { @"C:\Users\Person\Documents", @"C:\Users\Person\Pictures" }, result);
    }
}
