namespace DrawingRenamer.Tests;

public sealed class PrintLayoutTests
{
    [Theory]
    [InlineData(2, false, false, new[] { 1, 1, 2, 2 })]
    [InlineData(3, false, false, new[] { 1, 1, 2, 2, 3, 3 })]
    [InlineData(2, true, false, new[] { 1, 2, 1, 2 })]
    [InlineData(3, true, false, new[] { 1, 2, 3, 1, 2, 3 })]
    [InlineData(2, false, true, new[] { 1, 2, 1, 2 })]
    [InlineData(3, false, true, new[] { 1, 2, 1, 2, 3, 0, 3, 0 })]
    [InlineData(2, true, true, new[] { 1, 2, 1, 2 })]
    [InlineData(3, true, true, new[] { 1, 2, 3, 0, 1, 2, 3, 0 })]
    [InlineData(1, false, true, new[] { 1, 0, 1, 0 })]
    [InlineData(1, true, true, new[] { 1, 0, 1, 0 })]
    public void CopiesKeepDuplexPairsAndBlankBacksTogether(int count, bool collate, bool duplex, int[] expected)
    {
        var plan = Build(Enumerable.Range(1, count).ToArray(), Sizes(count), Options(0));
        var actual = PrintLayout.Copies(plan, 2, collate, duplex).ToArray();
        Assert.Equal(expected, actual.Select(side => side.Placements.FirstOrDefault()?.Page ?? 0));
        foreach (var blank in actual.Where(side => side.Placements.Length == 0)) Assert.Empty(blank.Label);
    }

    [Fact]
    public void DuplexCopiesPreserveAnExistingBlankBookletSide()
    {
        var plan = Build([1], Sizes(1), Options(3));
        Assert.Equal(2, plan.Length);
        Assert.Equal(new[] { 1, 0, 1, 0 }, PrintLayout.Copies(plan, 2, false, true)
            .Select(side => side.Placements.FirstOrDefault()?.Page ?? 0));
    }

    private static PrintLayoutOptions Options(int mode) => new(mode, 2, 1, 2, 2, false, false, 10, false, 0, false);
    private static Dictionary<int, (double Width, double Height)> Sizes(int count, double width = 100, double height = 200) =>
        Enumerable.Range(1, count).ToDictionary(n => n, _ => (width, height));
    private static PrintSheet[] Build(int[] pages, Dictionary<int, (double Width, double Height)> sizes, PrintLayoutOptions options) =>
        PrintLayout.Build(pages, sizes, 220, 320, 10, 10, 200, 300, options);

    [Fact]
    public void ShrinkDoesNotEnlargeSmallPagesAndCustomScaleIsExact()
    {
        var source = Sizes(1);
        Assert.Equal(100, Build([1], source, Options(0))[0].Placements[0].Width);
        Assert.Equal(150, Build([1], source, Options(0) with { ScaleMode = 3, Scale = 1.5 })[0].Placements[0].Width);
        Assert.Equal(150, Build([1], source, Options(0) with { ScaleMode = 0 })[0].Placements[0].Width);
    }

    [Fact]
    public void NupOrdersRowsOrColumnsAndPreservesTheLastPartialSheet()
    {
        var sheets = Build([1, 2, 3, 4, 5], Sizes(5), Options(2));
        Assert.Equal(2, sheets.Length);
        Assert.Equal(new[] { 1, 2, 3, 4 }, sheets[0].Placements.Select(p => p.Page));
        Assert.True(sheets[0].Placements[1].X > sheets[0].Placements[0].X);
        var vertical = Build([1, 2, 3, 4], Sizes(4), Options(2) with { VerticalOrder = true });
        Assert.True(vertical[0].Placements[1].Y > vertical[0].Placements[0].Y);
        Assert.Single(sheets[1].Placements);
    }

    [Fact]
    public void BookletPadsToFourAndImposesFrontAndBackForFolding()
    {
        var sheets = Build([1, 2, 3, 4, 5], Sizes(5), Options(3));
        Assert.Equal(4, sheets.Length);
        Assert.Equal(new[] { 1 }, sheets[0].Placements.Select(p => p.Page));
        Assert.Equal(new[] { 2 }, sheets[1].Placements.Select(p => p.Page));
        Assert.Equal(new[] { 3 }, sheets[2].Placements.Select(p => p.Page));
        Assert.Equal(new[] { 4, 5 }, sheets[3].Placements.Select(p => p.Page));
        Assert.True(sheets[0].Placements[0].X > 100);
        var right = Build([1, 2, 3, 4], Sizes(4), Options(3) with { RightBinding = true });
        Assert.Equal(new[] { 1, 4 }, right[0].Placements.Select(p => p.Page));
        Assert.Equal(2, Build([1, 2, 3, 4, 5], Sizes(5), Options(3) with { BookletSide = 1 }).Length);
        Assert.Equal(2, Build([1, 2, 3, 4, 5], Sizes(5), Options(3) with { FromSheet = 2, ToSheet = 2 }).Length);
    }

    [Fact]
    public void PosterTilesCoverThePageAndShareTheRequestedOverlap()
    {
        var sheets = Build([1], Sizes(1, 390, 590), Options(1));
        Assert.Equal(4, sheets.Length);
        var a = sheets[0].Placements[0];
        var b = sheets[1].Placements[0];
        Assert.Equal(190, a.X - b.X);
        Assert.Equal(4, Build([1], Sizes(1, 400, 600), Options(1) with { Overlap = 0 }).Length);
        Assert.Throws<ArgumentException>(() => Build([1], Sizes(1), Options(1) with { Overlap = 120 }));
    }
}
