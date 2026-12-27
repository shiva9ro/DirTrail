using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public sealed class ExplorerEarlyRequestTests
{
    private const string Exe = @"C:\Windows\explorer.exe";

    [Theory]
    [InlineData("/n,\"C:\\Users\\Test User\\Documents\"", @"C:\Users\Test User\Documents")]
    [InlineData("\"D:\\A,B\"", @"D:\A,B")]
    public void AcceptsSingleLocalFolderArgument(string arguments, string path)
    {
        var request = ExplorerEarlyRequest.Parse($"\"{Exe}\" {arguments}", Exe);
        Assert.NotNull(request);
        Assert.Equal(path, request.Path);
        Assert.Null(request.SelectedPath);
        Assert.Equal(arguments, request.Arguments);
    }

    [Theory]
    [InlineData("\"C:\\Users\\ribra\\Desktop\\Project\\DIrTrail\\AppPackages\\\"", @"C:\Users\ribra\Desktop\Project\DIrTrail\AppPackages")]
    [InlineData("\"C:\\Test User\\\"", @"C:\Test User")]
    [InlineData("/n,\"Z:\\mapped\\\"", @"Z:\mapped")]
    [InlineData("\"C:\\\"", @"C:\")]
    [InlineData("\"\\\\server\\share\\\"", @"\\server\share")]
    [InlineData("/n,\"\\\\server\\\"", @"\\server")]
    [InlineData("\"C:\\Test\\\"   ", @"C:\Test")]
    public void AcceptsExplorerQuotedFolderWithTrailingSeparator(string arguments, string path)
    {
        var request = ExplorerEarlyRequest.Parse($"\"{Exe}\" {arguments}", Exe);
        Assert.NotNull(request);
        Assert.Equal(path, request.Path);
        Assert.Null(request.SelectedPath);
        Assert.Equal(arguments, request.Arguments);
    }

    [Theory]
    [InlineData(@"\\server", @"\\server")]
    [InlineData(@"\\server\", @"\\server")]
    [InlineData(@"\\server\share", @"\\server\share")]
    [InlineData(@"\\wsl$\Ubuntu\home", @"\\wsl$\Ubuntu\home")]
    public void AcceptsNetworkWithoutTouchingServer(string argument, string path)
    {
        var request = ExplorerEarlyRequest.Parse($"\"{Exe}\" /n,{argument}", Exe);
        Assert.NotNull(request);
        Assert.Equal(path, request.Path);
        Assert.True(request.CanTakeEarly());
    }

    [Theory]
    [InlineData(@"\\server\share\a.txt", @"\\server\share")]
    [InlineData(@"\\server\share", @"\\server")]
    public void NetworkSelectionUsesParent(string selection, string parent)
    {
        var request = ExplorerEarlyRequest.Parse($"\"{Exe}\" /select,{selection}", Exe);
        Assert.NotNull(request);
        Assert.Equal(parent, request.Path);
        Assert.Equal(selection, request.SelectedPath);
    }

    [Theory]
    [InlineData("shell:RecycleBinFolder")]
    [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}")]
    [InlineData("shell:::{645FF040-5081-101B-9F08-00AA002F954E}")]
    public void RecycleBinMapsToExistingView(string argument)
    {
        var request = ExplorerEarlyRequest.Parse($"\"{Exe}\" /n,{argument}", Exe);
        Assert.NotNull(request);
        Assert.Equal("--recycle", request.Path);
        Assert.True(request.CanTakeEarly());
        Assert.Null(ExplorerEarlyRequest.Parse($"\"{Exe}\" /select,{argument}", Exe));
    }

    [Fact]
    public void SelectionUsesParentAndPreservesOriginalArguments()
    {
        const string arguments = "/select,\"C:\\試験 フォルダー\\a,b.txt\"";
        var request = ExplorerEarlyRequest.Parse($"\"{Exe}\" {arguments}", Exe);
        Assert.NotNull(request);
        Assert.Equal(@"C:\試験 フォルダー", request.Path);
        Assert.Equal(@"C:\試験 フォルダー\a,b.txt", request.SelectedPath);
        Assert.Equal(arguments, request.Arguments);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/e,\"C:\\Test\"")]
    [InlineData("/select,\"C:\\Test\\a.txt\" /root,C:\\Other")]
    [InlineData("/n,\"C:relative\"")]
    [InlineData("/n,\"C:\\Test:stream\"")]
    [InlineData("/n,\"C:\\Test\\..\\Other\"")]
    [InlineData("/n,\"C:\\Test\\item.\"")]
    [InlineData("/n,\"C:\\Test\\*\"")]
    [InlineData(@"/n,\\?\UNC\server\share")]
    [InlineData(@"/n,\\.\device")]
    [InlineData(@"/n,\\server\share\..\other")]
    [InlineData("/n,shell:MyComputerFolder")]
    [InlineData("/n,shell:NetworkPlacesFolder")]
    [InlineData("/n,::{26EE0668-A00A-44D7-9371-BEB064C98683}")]
    [InlineData("/n,\"file:///C:/Test\"")]
    [InlineData("\"C:\\Test\\..\\Other\\\"")]
    [InlineData("\"C:\\Test:stream\\\"")]
    [InlineData("\"\\\\?\\UNC\\server\\share\\\"")]
    [InlineData("\"C:\\Test\\\" /root,C:\\Other")]
    [InlineData("\"C:\\Test\"bad\\\"")]
    [InlineData("/select,\"C:\\Test\\\"")]
    [InlineData("/factory,{75dff2b7-6936-4c06-a8bb-676a7b00b24b} -Embedding")]
    public void RejectsUnsupportedOrAmbiguousRequests(string arguments)
    {
        Assert.Null(ExplorerEarlyRequest.Parse($"\"{Exe}\" {arguments}", Exe));
    }

    [Fact]
    public void RejectsDifferentImageAndMissingPath()
    {
        Assert.Null(ExplorerEarlyRequest.Parse("other.exe /n,C:\\Test", Exe));
        var missing = ExplorerEarlyRequest.Parse($"\"{Exe}\" /n,\"C:\\{Guid.NewGuid():N}\"", Exe);
        Assert.NotNull(missing);
        Assert.False(missing.IsExistingFixedLocalPath());
    }
}
