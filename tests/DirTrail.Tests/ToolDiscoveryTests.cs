using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public class ToolDiscoveryTests
{
    [Fact]
    public void FindsExtractedToolsAndPreservesExplicitPaths()
    {
        string root = Path.Combine(Path.GetTempPath(), "DirTrail-ToolTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Assert.Null(SearchTools.FindInFolder(root, "rg"));
            string rg = Path.Combine(root, "ripgrep-version", "rg.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(rg)!);
            File.WriteAllText(rg, "fixture");
            Assert.Equal(rg, SearchTools.FindInFolder(root, "rg"));
            string pdf = Path.Combine(root, "poppler-version", "Library", "bin", "pdftotext.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(pdf)!);
            File.WriteAllText(pdf, "fixture");
            Assert.Equal(pdf, SearchTools.FindInFolder(root, "pdftotext"));
            string preferred = Path.Combine(root, "rg.exe");
            File.WriteAllText(preferred, "fixture");
            Assert.Equal(preferred, SearchTools.FindInFolder(root, "rg"));
            Assert.Equal(rg, SearchTools.Resolve("rg", rg));
            Assert.Null(SearchTools.Resolve("rg", Path.Combine(root, "missing.exe")));
            Assert.EndsWith(Path.Combine("DirTrail", "Tools"), SearchTools.UserToolsDirectory);
            Assert.DoesNotContain("WindowsApps", SearchTools.UserToolsDirectory);
        }
        finally { Directory.Delete(root, true); }
    }
}
