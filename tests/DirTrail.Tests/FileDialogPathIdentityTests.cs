using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public class FileDialogPathIdentityTests
{
    private const string Downloads = @"C:\Users\Person\Downloads";
    private static FileDialogPathIdentity.ShellFolder? KnownFolder(string path) => path == Downloads
        ? new("ダウンロード", Downloads, FileDialogPathIdentity.MatchKind.KnownFolder) : null;
    private static string? MappedRoot(string drive) => drive is "Z:" or "Y:" ? @"\\server\share" : null;

    [Theory]
    [InlineData(@"C:\Project", @"c:\project\", "Path")]
    [InlineData(@"\\server\share", @"\\SERVER\share\", "Path")]
    [InlineData(@"C:\Project", @"C:\Other\Project", "None")]
    [InlineData("ダウンロード", Downloads, "KnownFolder")]
    [InlineData("ダウンロード", @"C:\Other\Downloads", "None")]
    [InlineData("Downloads", @"C:\Other\Downloads", "None")]
    [InlineData("ごみ箱", Downloads, "None")]
    [InlineData("shell:Downloads", Downloads, "None")]
    [InlineData(@"Z:\Folder", @"\\server\share\Folder", "NetworkMapping")]
    [InlineData(@"\\server\share\Folder", @"Z:\Folder", "NetworkMapping")]
    [InlineData(@"Y:\Folder", @"Z:\Folder", "NetworkMapping")]
    [InlineData(@"Z:\", @"\\server\share", "NetworkMapping")]
    [InlineData(@"Z:\Folder", @"\\server\share\Other", "None")]
    [InlineData(@"Z:\Folder", @"\\another\share\Folder", "None")]
    [InlineData(@"X:\Folder", @"\\server\share\Folder", "None")]
    public void MatchesOnlyVerifiedLocations(string observed, string requested, string expected)
        => Assert.Equal(expected, FileDialogPathIdentity.MatchObserved(observed, requested, MappedRoot, KnownFolder).ToString());

    [Theory]
    [InlineData(@"\\server")]
    [InlineData(@"\\server\")]
    [InlineData("shell:RecycleBinFolder")]
    [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}")]
    [InlineData(@"..\Folder")]
    public void ExcludesNonFilesystemLocations(string path) => Assert.Null(FileDialogPathIdentity.Normalize(path));

    [Fact]
    public void ShellNameMustResolveToTheRequestedFilesystemPath()
        => Assert.Equal(FileDialogPathIdentity.MatchKind.None,
            FileDialogPathIdentity.MatchObserved("ダウンロード", @"C:\Other\Downloads", MappedRoot, _ => KnownFolder(Downloads)));

    [Fact]
    public void DriveDisplayNameMustIncludeTheCorrectDriveLetter()
    {
        FileDialogPathIdentity.ShellFolder Root(string path) => new("Windows (C:)", path, FileDialogPathIdentity.MatchKind.DriveRoot);
        Assert.Equal(FileDialogPathIdentity.MatchKind.DriveRoot, FileDialogPathIdentity.MatchObserved("Windows (C:)", @"C:\", MappedRoot, Root));
        Assert.Equal(FileDialogPathIdentity.MatchKind.None, FileDialogPathIdentity.MatchObserved("Windows (C:)", @"D:\", MappedRoot, Root));
        Assert.Equal(FileDialogPathIdentity.MatchKind.None, FileDialogPathIdentity.MatchObserved("Windows (C:)", @"C:\Folder", MappedRoot, Root));
    }

    [Fact]
    public void WindowsDownloadsIdentityUsesTheActualLocalizedName()
    {
        string path = DownloadDateGroups.DownloadsPath;
        var identity = FileDialogPathIdentity.ReadShellFolder(path);
        Assert.NotNull(identity);
        Assert.Equal(FileDialogPathIdentity.MatchKind.KnownFolder, identity.Kind);
        Assert.True(FileDialogPathIdentity.SamePath(path, identity.FileSystemPath));
        Assert.Equal(FileDialogPathIdentity.MatchKind.KnownFolder, FileDialogPathIdentity.MatchObserved(identity.DisplayName, path));
    }
}
