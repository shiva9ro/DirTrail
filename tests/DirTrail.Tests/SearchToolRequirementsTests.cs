using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public class SearchToolRequirementsTests
{
    [Fact]
    public void NamesNeedNoExternalTools()
        => Assert.Empty(FileSearch.RequiredTools(new SearchOptions { Mode = SearchMode.Names }));

    [Fact]
    public void PdfAndOfficeDoNotRequireExternalTools()
    {
        Assert.Empty(FileSearch.RequiredTools(new SearchOptions { Mode = SearchMode.Both, Extensions = "pdf" }));
        Assert.Empty(FileSearch.RequiredTools(new SearchOptions { Mode = SearchMode.Both, Extensions = "xlsx;docx" }));
        Assert.Equal(new[] { "rg" }, FileSearch.RequiredTools(new SearchOptions { Mode = SearchMode.Contents, Extensions = "pdf;txt" }));
    }

    [Fact]
    public void ExcludedAndUnsupportedFormatsDoNotRequestTools()
        => Assert.Empty(FileSearch.RequiredTools(new SearchOptions { Mode = SearchMode.Both, Extensions = "jpg;docm" }));
}
