using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public class SearchToolRequirementsTests
{
    [Fact]
    public void NamesNeedNoExternalTools()
        => Assert.Empty(FileSearch.RequiredTools(new SearchOptions { Mode = SearchMode.Names }));

    [Fact]
    public void PdfAndOfficeDoNotRequireRipgrep()
    {
        Assert.Equal(new[] { "pdftotext" }, FileSearch.RequiredTools(new SearchOptions { Mode = SearchMode.Both, Extensions = "pdf" }));
        Assert.Equal(new[] { "office-oxide" }, FileSearch.RequiredTools(new SearchOptions { Mode = SearchMode.Both, Extensions = "xlsx;docx" }));
    }

    [Fact]
    public void ExcludedAndUnsupportedFormatsDoNotRequestTools()
        => Assert.Empty(FileSearch.RequiredTools(new SearchOptions { Mode = SearchMode.Both, Extensions = "jpg;docm" }));
}
