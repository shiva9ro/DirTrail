using DirTrail.Models;
using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

[Trait("Category", "Safe")]
public class CutSelectionTests
{
    [Fact]
    public void CutStateSurvivesRefreshAndClearsOnClipboardReplacement()
    {
        try {
            CutSelection.Set(["C:/a", "//server/share/b"], 10);
            Assert.True(CutSelection.Contains("c:/A"));
            Assert.True(CutSelection.Contains("//SERVER/share/b"));
            CutSelection.Invalidate(10);
            Assert.True(CutSelection.Contains("C:/a"));
            CutSelection.Invalidate(11);
            Assert.False(CutSelection.Contains("C:/a"));
            CutSelection.Set(["C:/b"], 12);
            Assert.False(CutSelection.Contains("C:/a"));
            CutSelection.Set([], 13);
            Assert.False(CutSelection.Contains("C:/b"));
        } finally { CutSelection.Set([], 0); }
    }
    [Fact]
    public void OpacityOnlyNotifiesWhenCutChanges()
    {
        var item = new FileItem();
        int changes = 0;
        item.PropertyChanged += (_, e) => { Assert.Equal("CutOpacity", e.PropertyName); changes++; };
        Assert.Equal(1.0, item.CutOpacity);
        item.SetCut(true); item.SetCut(true);
        Assert.Equal(0.4, item.CutOpacity);
        Assert.Equal(1, changes);
        item.SetCut(false);
        Assert.Equal(1.0, item.CutOpacity);
        Assert.Equal(2, changes);
    }
}
