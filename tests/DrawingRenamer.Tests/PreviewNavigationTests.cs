namespace DrawingRenamer.Tests;

public sealed class PreviewNavigationTests
{
    [Theory]
    [InlineData(0, 0, -120, null)]
    [InlineData(0, 400, -120, 96d)]
    [InlineData(200, 400, 120, 104d)]
    [InlineData(0, 400, 120, 0d)]
    [InlineData(400, 400, -120, 400d)]
    [InlineData(399, 400, -15, 400d)]
    public void TallSheetsScrollWithoutTurningPagesEvenAtTheEdges(double offset, double height, int delta, double? expected)
    {
        Assert.Equal(expected, PreviewNavigation.VerticalOffsetAfterWheel(offset, height, delta));
    }

    [Theory]
    [InlineData(2, 3, -120, 3)]
    [InlineData(2, 3, 120, 1)]
    [InlineData(1, 3, 120, 1)]
    [InlineData(3, 3, -120, 3)]
    [InlineData(1, 1, -120, 1)]
    [InlineData(2, 3, 0, 2)]
    [InlineData(2, 3, -360, 3)]
    [InlineData(2, 3, 15, 1)]
    public void WheelMovesOnePageWithoutPassingTheFirstOrLastPage(int page, int count, int delta, int expected)
    {
        Assert.Equal(expected, PreviewNavigation.PageAfterWheel(page, count, delta));
    }
}
