namespace DrawingRenamer.Tests;

public sealed class PreviewNavigationTests
{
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
