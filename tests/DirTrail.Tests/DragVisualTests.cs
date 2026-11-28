using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public class DragVisualTests
{
    [Fact]
    public void DownsamplingPreservesCoverageAndSeparatePixels()
    {
        int white = unchecked((int)0xFFFFFFFF);
        var pixels = DragVisual.DownsampleCursor(new[] { white, 0, white, white, 0, white, white, white }, 2, 1, 2);
        Assert.Equal(unchecked((int)0x80808080), pixels[0]);
        Assert.Equal(white, pixels[1]);
    }

    [Theory]
    [InlineData(0x000000, 0xFFFFFF, 0x00000000u)]
    [InlineData(0x000000, 0x000000, 0xFF000000u)]
    [InlineData(0xFFFFFF, 0xFFFFFF, 0xFFFFFFFFu)]
    [InlineData(0x000000, 0x7F7F7F, 0x80000000u)]
    [InlineData(0x808080, 0xFFFFFF, 0x80808080u)]
    public void CursorEdgesKeepPremultipliedAlpha(int black, int white, uint expected)
    {
        Assert.Equal(expected, unchecked((uint)DragVisual.RestoreCursorAlpha(black, white)));
    }

    [Theory]
    [InlineData(100, 100, 0, 0, 1920, 1080, 240, 40, 16, 116, 116)]
    [InlineData(1910, 1070, 0, 0, 1920, 1080, 240, 40, 16, 1654, 1014)]
    [InlineData(-10, 100, -1920, 0, 0, 1080, 240, 40, 16, -266, 116)]
    [InlineData(1900, 1050, 0, 0, 1920, 1080, 360, 60, 24, 1516, 966)]
    [InlineData(10, 10, 0, 0, 200, 30, 240, 40, 16, 0, 0)]
    public void CardStaysWithinMonitorWorkArea(int x, int y, int left, int top, int right, int bottom,
        int width, int height, int offset, int expectedX, int expectedY)
    {
        var result = DragVisual.PositionNearCursor(new DragVisual.Point { X=x, Y=y },
            new DragVisual.Rect { Left=left, Top=top, Right=right, Bottom=bottom }, width, height, offset);
        Assert.Equal(expectedX, result.X);
        Assert.Equal(expectedY, result.Y);
    }
}
