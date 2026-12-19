using DrawingRenamer;

namespace DrawingRenamer.Tests;

public sealed class RasterShearTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(-4)]
    [InlineData(5)]
    public void OrientationAndShearMatchAnInversePixelMap(int turn)
    {
        foreach (var (w, h) in new[] { (1, 1), (1, 6), (9, 1), (6, 9), (17, 12), (321, 65) })
        foreach (var shear in new[] { 0d, .20, .27, .35, .5, 1.5 })
        {
            var pixels = new byte[4 * w * h];
            new Random(41 * w + h).NextBytes(pixels); // Include alpha and non-monochrome bytes.
            var before = pixels.ToArray();
            var source = new Raster(w, h, pixels);
            var actual = source.Orient(turn, shear);
            var rotation = turn & 3;
            var rw = (rotation & 1) == 0 ? w : h;
            var rh = (rotation & 1) == 0 ? h : w;
            var outputWidth = rw + (int)Math.Round((rh - 1) * shear);
            var expected = new byte[4 * outputWidth * rh];
            Array.Fill(expected, byte.MaxValue);
            for (var y = 0; y < rh; y++)
            for (var x = 0; x < outputWidth; x++)
            {
                var u = x - (int)Math.Round(y * shear);
                if (u < 0 || u >= rw) continue;
                var (sx, sy) = rotation switch
                {
                    1 => (y, h - 1 - u),
                    2 => (w - 1 - u, h - 1 - y),
                    3 => (w - 1 - y, u),
                    _ => (u, y)
                };
                Array.Copy(before, 4 * (sy * w + sx), expected, 4 * (y * outputWidth + x), 4);
            }
            Assert.Equal((outputWidth, rh), (actual.Width, actual.Height));
            Assert.Equal(expected, actual.Pixels);
            Assert.Equal(before, source.Pixels);
            if (rotation == 0 && shear == 0) Assert.Same(source, actual);
        }
    }

    [Fact]
    public void CancelledOcrDoesNotStartPreparingARaster()
    {
        var reader = new PpOcrReader("rus+eng");
        var image = new Raster(10, 10, new byte[400]);
        Assert.Throws<OperationCanceledException>(() => reader.Read(image, 0, new CancellationToken(true)));
    }
}
