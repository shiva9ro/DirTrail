using System.Globalization;
using DirTrail.Models;
using Xunit;

namespace DirTrail.Tests;

public class FileSizeTests
{
    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1024L, "1.0 KB")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(1048576L, "1.0 MB")]
    [InlineData(3040870L, "2.9 MB")]
    [InlineData(1073741824L, "1.0 GB")]
    [InlineData(3113851289L, "2.9 GB")]
    [InlineData(1099511627776L, "1.0 TB")]
    [InlineData(3188583720550L, "2.9 TB")]
    public void FileAndFolderPreserveFractionalSizes(long bytes, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var file = new FileItem { Size = bytes };
            var folder = new FileItem { IsDirectory = true };
            folder.SetFolderSize(bytes);
            Assert.Equal(expected, file.SizeText);
            Assert.Equal(expected, folder.SizeText);
            Assert.Equal(bytes, file.Size);
            Assert.Equal(bytes, folder.FolderBytes);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}
