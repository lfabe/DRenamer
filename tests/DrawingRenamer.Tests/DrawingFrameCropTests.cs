namespace DrawingRenamer.Tests;

public sealed class DrawingFrameCropTests
{
    [Fact]
    public void GeometryOnlyCropPreservesBoundsAndSkipsContentChecks()
    {
        const int width = 750, height = 990;
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, byte.MaxValue);

        // A4 at 3 px/mm, with white space outside the paper and 20/5 mm frame margins.
        Ink(119, 59, 3, 864);
        Ink(674, 59, 3, 864);
        Ink(119, 59, 558, 3);
        Ink(119, 920, 558, 3);
        var raster = new Raster(width, height, pixels);

        var clean = Assert.IsType<PageCrop>(Find(checkContent: false));
        Assert.Equal((210, 297), (clean.WidthMm, clean.HeightMm));
        Assert.Equal(clean, Find(checkContent: true));

        Ink(12, 12, 6, 6);
        Assert.Equal(clean, Find(checkContent: false));
        Assert.Equal(clean with { HasOutsideInk = true }, Find(checkContent: true));

        Ink(12, 12, 30, 30);
        Assert.Equal(clean, Find(checkContent: false));
        Assert.Null(Find(checkContent: true));

        PageCrop? Find(bool checkContent) => DrawingFrameCrop.Find(raster, 250 * PageCrop.PointsPerMm,
            330 * PageCrop.PointsPerMm, 0, null, default, checkContent: checkContent);

        void Ink(int x, int y, int w, int h)
        {
            for (var row = y; row < y + h; row++)
                pixels.AsSpan(4 * (row * width + x), 4 * w).Clear();
        }
    }
}
