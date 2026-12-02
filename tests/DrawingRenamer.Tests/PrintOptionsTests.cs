namespace DrawingRenamer.Tests;

public sealed class PrintOptionsTests
{
    [Fact]
    public void RangesAreValidatedAndOverlapsPrintOnce()
    {
        Assert.Equal(new[] { 1, 2, 3, 5 }, PrintOptions.Pages("1-3, 2, 5", 5));
        Assert.Equal(new[] { 1, 2 }, PrintOptions.Pages("", 2));
        foreach (var range in new[] { "0", "2-1", "1-6", "1,", "-1", "1-2-3", "abc" })
            Assert.Throws<ArgumentException>(() => PrintOptions.Pages(range, 5));
    }

    [Fact]
    public void ActualSizeAndFitUseThePrintersPhysicalMargins()
    {
        var actual = PrintOptions.Place(100, 200, 200, 300, 10, 20, 180, 260, false);
        Assert.Equal((50d, 50d, 100d, 200d), actual);
        var fit = PrintOptions.Place(100, 200, 200, 300, 10, 20, 180, 260, true);
        Assert.Equal((35d, 20d, 130d, 260d), fit);
    }

    [Fact]
    public void InstalledDriverAcceptsPaperAndOrientationWithoutPrinting()
    {
        foreach (var name in WindowsPrinter.Names())
        {
            using var printer = new WindowsPrinter(name);
            var paper = printer.Papers.First(p => p.Id == printer.DefaultPaper);
            var dc = printer.CreateContext(paper, false, false, 0);
            try { Assert.True(WindowsPrinter.Native.GetDeviceCaps(dc, 8) > 0); }
            finally { WindowsPrinter.Native.DeleteDC(dc); }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(150)]
    public void PdfPageRendersToAnEnhancedMetafileWithoutSendingAPrintJob(int rasterDpi)
    {
        var dc = CreateEnhMetaFile(IntPtr.Zero, null, IntPtr.Zero, null);
        Assert.NotEqual(IntPtr.Zero, dc);
        IntPtr metafile;
        try
        {
            using var input = File.OpenRead("scan-form1.pdf");
            new PdfRenderer().PrintPage(input, 1, dc, 0, 0, 800, 1100, default, rasterDpi: rasterDpi);
        }
        finally { metafile = CloseEnhMetaFile(dc); }
        try { Assert.True(GetEnhMetaFileBits(metafile, 0, IntPtr.Zero) > 100); }
        finally { DeleteEnhMetaFile(metafile); }
    }

    [Fact]
    public async Task VirtualPdfPrinterProducesTheRequestedTwoPages()
    {
        const string name = "Microsoft Print to PDF";
        if (!WindowsPrinter.Names().Contains(name)) return;
        var path = Path.Combine(Path.GetTempPath(), $"drawing-renamer-print-test-{Guid.NewGuid():N}.pdf");
        try
        {
            using var printer = new WindowsPrinter(name);
            var paper = printer.Papers.First(p => p.Id == printer.DefaultPaper);
            var dc = printer.CreateContext(paper, false, false, 0);
            var started = false;
            try
            {
                var info = new WindowsPrinter.DocumentInfo
                {
                    Size = System.Runtime.InteropServices.Marshal.SizeOf<WindowsPrinter.DocumentInfo>(),
                    Name = "Drawing Renamer test", Output = path
                };
                Assert.True(WindowsPrinter.Native.StartDoc(dc, ref info) > 0);
                started = true;
                using var input = File.OpenRead("scan-form1.pdf");
                for (var copy = 0; copy < 2; copy++)
                {
                    Assert.True(WindowsPrinter.Native.StartPage(dc) > 0);
                    new PdfRenderer().PrintPage(input, 1, dc, 0, 0,
                        WindowsPrinter.Native.GetDeviceCaps(dc, 8), WindowsPrinter.Native.GetDeviceCaps(dc, 10), default);
                    Assert.True(WindowsPrinter.Native.EndPage(dc) > 0);
                }
                Assert.True(WindowsPrinter.Native.EndDoc(dc) > 0);
                started = false;
            }
            finally
            {
                if (started) WindowsPrinter.Native.AbortDoc(dc);
                WindowsPrinter.Native.DeleteDC(dc);
            }
            for (var attempt = 0; attempt < 50 && !File.Exists(path); attempt++) await Task.Delay(100);
            using var output = File.OpenRead(path);
            Assert.Equal(2, new PdfRenderer().CountPages(output, default));
            var raster = new PdfRenderer().RenderPrintPreview(output, 1, 800, default);
            Assert.True(Enumerable.Range(0, raster.Width * raster.Height).Count(p => raster.Pixels[p * 4] < 180) > 100);
        }
        finally { File.Delete(path); }
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr CreateEnhMetaFile(IntPtr reference, string? file, IntPtr bounds, string? description);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern IntPtr CloseEnhMetaFile(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern uint GetEnhMetaFileBits(IntPtr metafile, uint size, IntPtr buffer);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool DeleteEnhMetaFile(IntPtr metafile);
}
