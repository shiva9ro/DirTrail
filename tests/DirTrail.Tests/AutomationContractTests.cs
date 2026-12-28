using System.Globalization;
using DirTrail.Views;
using Xunit;

namespace DirTrail.Tests;

public class AutomationContractTests
{
    private const string PathWithJapaneseName = @"C:\Trial\日本語.txt";
    private const string ExpectedDigest = "FF22111373BA3898FD54D99A8CAF3E6831998861A3B0EF18E266269943C4A03A";

    [Theory]
    [InlineData("Pane.Left.FileItem", "ja-JP")]
    [InlineData("Pane.Left.FileItem", "en-US")]
    [InlineData("Pane.Right.FileItem", "ja-JP")]
    [InlineData("Pane.Right.FileItem", "en-US")]
    public void PathIdMatchesTheUtf8Sha256Contract(string prefix, string language)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            string expected = prefix + "." + ExpectedDigest;
            Assert.Equal(expected, AutomationPathId.Create(prefix, PathWithJapaneseName));
            Assert.Equal(expected, AutomationPathId.Create(prefix, PathWithJapaneseName));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Theory]
    [InlineData(@"C:\Other\日本語.txt")]
    [InlineData(@"C:\Trial\改名.txt")]
    [InlineData(@"c:\Trial\日本語.txt")]
    [InlineData(@"\\?\C:\Trial\日本語.txt")]
    public void ChangingTheLiteralPathChangesTheId(string otherPath)
    {
        Assert.NotEqual(AutomationPathId.Create("Pane.Left.FileItem", PathWithJapaneseName),
            AutomationPathId.Create("Pane.Left.FileItem", otherPath));
    }

    [Fact]
    public void RefreshNotifiesThePathAndDisplayNameBindings()
    {
        var item = new DirTrail.Models.FileItem { Name = "before.txt", FullPath = @"C:\Trial\before.txt" };
        var changes = new List<string?>();
        item.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        item.UpdateFrom(new DirTrail.Models.FileItem { Name = "after.txt", FullPath = @"C:\Trial\after.txt" });
        Assert.Contains(nameof(item.FullPath), changes);
        Assert.Contains(nameof(item.DisplayName), changes);
    }

    [Fact]
    public void CardAndPaneIdsUseTheDeclaredSourceContract()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "DirTrail.csproj")))
            root = root.Parent;
        Assert.NotNull(root);

        string status = File.ReadAllText(Path.Combine(root.FullName, "MainWindow.StatusCenter.cs"));
        Assert.Contains("string cardId = $\"StatusCenter.Operation.{id:N}\";", status);
        foreach (string suffix in new[] { "Title", "State", "Summary", "Progress", "Details", "ToggleDetails", "Cancel", "Dismiss" })
            Assert.Contains($"$\"{{cardId}}.{suffix}\"", status);

        string main = File.ReadAllText(Path.Combine(root.FullName, "MainWindow.xaml"));
        Assert.Contains("AutomationProperties.AutomationId=\"Pane.Left\"", main);
        Assert.Contains("AutomationProperties.AutomationId=\"Pane.Right\"", main);
        string pane = File.ReadAllText(Path.Combine(root.FullName, "Views", "FilePane.xaml.cs"));
        foreach (string suffix in new[] {
            "FileList", "AddressCrumbs", "EditAddress", "AddressEditor", "PaneTabs", "BackButton", "ForwardButton",
            "ParentButton", "RefreshButton", "ToggleFilterButton", "FilterBox", "PaneStatus", "SelectionStatus",
            "LoadingIndicator", "LocationWarning", "LocationRetry", "ClosePaneButton", "FileItem" })
            Assert.Contains($"$\"{{paneId}}.{suffix}\"", pane);
    }
}
