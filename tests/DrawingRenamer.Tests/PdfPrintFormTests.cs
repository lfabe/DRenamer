using System.Runtime.InteropServices;
using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace DrawingRenamer.Tests;

public sealed class PdfPrintFormTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PrintPreviewIncludesSavedFieldsAndOnlyRequestedComments(bool annotations, bool inheritedBounds)
    {
        using var input = Document(inheritedBounds);
        var original = input.ToArray();
        var raster = new PdfRenderer().RenderPrintPreview(input, 1, 200, default, annotations: annotations);
        Assert.Equal((200, 200), (raster.Width, raster.Height));
        Check(raster.Pixels, annotations);
        Assert.Equal(original, input.ToArray());
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(150, false)]
    [InlineData(150, true)]
    public void GdiAndRasterPrintingIncludeSavedFieldsWithoutChangingTheSource(int dpi, bool annotations)
    {
        using var input = Document();
        var original = input.ToArray();
        Check(PrintToBitmap(input, dpi, annotations), annotations);
        Assert.Equal(original, input.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(150)]
    public void EnlargedScanHasSmoothTransitionsAndKeepsTheOriginalFile(int dpi)
    {
        using var input = PdfImageInterpolationTests.Document(false, nested: false);
        var original = input.ToArray();
        var pixels = PrintToBitmap(input, dpi, false);
        // A 2x2 source enlarged without interpolation has only four shades.
        var shades = Enumerable.Range(30, 120).Select(x => pixels[(100 * 200 + x) * 4]).Distinct().ToArray();
        Assert.True(shades.Length > 30, $"Unexpected shades: {string.Join(',', shades)}");
        Assert.Equal(original, input.ToArray());
    }

    private static byte[] PrintToBitmap(Stream input, int dpi, bool annotations)
    {
        var dc = CreateCompatibleDC(IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, dc);
        var info = new BitmapInfo(40, 200, -200, 1, 32, 0, 0, 0, 0, 0, 0);
        var bitmap = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
        Assert.NotEqual(IntPtr.Zero, bitmap);
        var previous = WindowsPrinter.Native.SelectObject(dc, bitmap);
        try
        {
            var pixels = Enumerable.Repeat((byte)255, 200 * 200 * 4).ToArray();
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            new PdfRenderer().PrintPage(input, 1, dc, 0, 0, 200, 200, default, annotations: annotations, rasterDpi: dpi);
            GdiFlush();
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return pixels;
        }
        finally
        {
            WindowsPrinter.Native.SelectObject(dc, previous);
            WindowsPrinter.Native.DeleteObject(bitmap);
            WindowsPrinter.Native.DeleteDC(dc);
        }
    }

    private static void Check(byte[] pixels, bool annotations)
    {
        byte[] At(int x, int y) => pixels.Skip((y * 200 + x) * 4).Take(3).ToArray();
        Assert.Equal(new byte[] { 0, 0, 255 }, At(25, 45)); // Saved field appearance, BGRA.
        Assert.Equal(annotations ? new byte[] { 0, 255, 0 } : new byte[] { 255, 255, 255 }, At(25, 105));
        Assert.Equal(new byte[] { 255, 255, 255 }, At(25, 165)); // Hidden printable field.
        Assert.Equal(new byte[] { 255, 255, 255 }, At(25, 190)); // Non-printing field.
        Assert.Equal(annotations ? new byte[] { 255, 0, 0 } : new byte[] { 255, 255, 255 }, At(190, 110));
        Assert.True(Enumerable.Range(0, 160 * 40).Count(p =>
        {
            var offset = ((40 + p / 160) * 200 + 20 + p % 160) * 4;
            return pixels[offset] < 80 && pixels[offset + 1] < 80 && pixels[offset + 2] < 80;
        }) > 40, "The saved text must be visible inside the field.");
    }

    private static MemoryStream Document(bool inheritedBounds = false)
    {
        var objects = new Dictionary<int, IToken>
        {
            [1] = Dictionary(("Type", NameToken.Catalog), ("Pages", Reference(2)),
                ("AcroForm", Dictionary(("Fields", new ArrayToken([Reference(5), Reference(9), Reference(10)]))))),
            [2] = Dictionary(("Type", NameToken.Pages), ("Count", new NumericToken(1)), ("Kids", new ArrayToken([Reference(3)]))),
            [3] = Dictionary(("Type", NameToken.Page), ("Parent", Reference(2)), ("MediaBox", Box(0, 0, 200, 200)),
                ("Resources", Dictionary()), ("Contents", Reference(4)),
                ("Annots", new ArrayToken([Reference(5), Reference(7), Reference(9), Reference(10), Reference(12)]))),
            [4] = Stream(Dictionary(), ""),
            [5] = Field("saved", 4, Box(20, 120, 180, 160)),
            [6] = Stream(Dictionary(("Type", NameToken.Xobject), ("Subtype", NameToken.Form), ("BBox", Box(0, 0, 160, 40)),
                ("Resources", Dictionary(("Font", Dictionary(("F1", Reference(11))))))),
                "1 0 0 rg 0 0 160 40 re f 0 g BT /F1 20 Tf 10 10 Td (Saved value) Tj ET"),
            [7] = Dictionary(("Type", NameToken.Annot), ("Subtype", NameToken.Create("Stamp")), ("Rect", Box(20, 60, 180, 100)),
                ("F", new NumericToken(4)), ("AP", Dictionary(("N", Reference(8))))),
            [8] = Stream(Dictionary(("Type", NameToken.Xobject), ("Subtype", NameToken.Form), ("BBox", Box(0, 0, 160, 40)),
                ("Resources", Dictionary())), "0 1 0 rg 0 0 160 40 re f"),
            [9] = Field("hidden", 6, Box(20, 10, 180, 40)),
            [10] = Field("screen-only", 0, Box(20, 0, 180, 10)),
            [11] = Dictionary(("Type", NameToken.Font), ("Subtype", NameToken.Type1), ("BaseFont", NameToken.Create("Helvetica"))),
            [12] = Dictionary(("Type", NameToken.Annot), ("Subtype", NameToken.Create("Square")),
                ("Rect", Box(185, 80, 195, 100)), ("C", Box(0, 0, 1)), ("IC", Box(0, 0, 1)), ("F", new NumericToken(4)))
        };
        if (inheritedBounds)
        {
            objects[2] = ((DictionaryToken)objects[2]).With(NameToken.Create("MediaBox"), Box(0, 0, 200, 200));
            objects[3] = new DictionaryToken(((DictionaryToken)objects[3]).Data
                .Where(entry => entry.Key != "MediaBox").ToDictionary(entry => NameToken.Create(entry.Key), entry => entry.Value));
        }
        var result = new MemoryStream();
        result.Write("%PDF-1.7\n"u8);
        var offsets = new Dictionary<IndirectReference, long>();
        foreach (var (number, token) in objects)
        {
            var reference = new IndirectReference(number, 0);
            offsets.Add(reference, result.Position);
            TokenWriter.Instance.WriteToken(new ObjectToken(XrefLocation.File(result.Position), reference, token), result);
        }
        TokenWriter.Instance.WriteCrossReferenceTable(offsets, new(1, 0), result, null, null);
        result.Position = 0;
        return result;
    }

    private static DictionaryToken Field(string name, int flags, ArrayToken rect) => Dictionary(
        ("Type", NameToken.Annot), ("Subtype", NameToken.Create("Widget")), ("FT", NameToken.Create("Tx")),
        ("T", new StringToken(name)), ("V", new StringToken("Saved value")), ("Rect", rect),
        ("F", new NumericToken(flags)), ("AP", Dictionary(("N", Reference(6)))));
    private static ArrayToken Box(params int[] values) => new(values.Select(value => (IToken)new NumericToken(value)).ToArray());
    private static IndirectReferenceToken Reference(int number) => new(new(number, 0));
    private static DictionaryToken Dictionary(params (string Key, IToken Value)[] entries) =>
        new(entries.ToDictionary(entry => NameToken.Create(entry.Key), entry => entry.Value));
    private static StreamToken Stream(DictionaryToken dictionary, string contents)
    {
        var bytes = Encoding.ASCII.GetBytes(contents);
        return new(dictionary.With(NameToken.Length, new NumericToken(bytes.Length)), bytes);
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct BitmapInfo(uint Size, int Width, int Height, ushort Planes, ushort Bits,
        uint Compression, uint ImageSize, int XResolution, int YResolution, uint Colors, uint Important);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info,
        uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
}
