namespace DrawingRenamer;

internal static class PreviewNavigation
{
    public static double? VerticalOffsetAfterWheel(double offset, double scrollableHeight, int delta) =>
        scrollableHeight > 0 ? Math.Clamp(offset - delta * .8, 0, scrollableHeight) : null;

    public static int PageAfterWheel(int page, int pageCount, int delta) =>
        pageCount > 0 ? Math.Clamp(page - Math.Sign(delta), 1, pageCount) : page;
}
