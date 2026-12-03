namespace DrawingRenamer;

internal static class PreviewNavigation
{
    public static int PageAfterWheel(int page, int pageCount, int delta) =>
        pageCount > 0 ? Math.Clamp(page - Math.Sign(delta), 1, pageCount) : page;
}
