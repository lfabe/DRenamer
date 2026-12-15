using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace DrawingRenamer.Tests;

public sealed class PdfImageInterpolationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NestedImagesKeepTheirBytesAndAllOtherObjectsAndTrailerEntriesStayIntact(bool interpolate)
    {
        using var source = Document(interpolate);
        using var output = new MemoryStream();
        PdfImageInterpolation.Write(source, output);
        using var before = PdfDocument.Open(source.ToArray());
        using var after = PdfDocument.Open(output.ToArray(), new ParsingOptions { UseLenientParsing = false });
        var image = Assert.Single(after.GetPage(1).GetImages());
        Assert.True(image.Interpolate);
        Assert.Equal(Assert.Single(before.GetPage(1).GetImages()).RawMemory.ToArray(), image.RawMemory.ToArray());
        Assert.Equal(before.Information.Title, after.Information.Title);
        foreach (var reference in before.Structure.CrossReferenceTable.ObjectOffsets.Keys.Where(reference => reference.ObjectNumber != 6))
        {
            using var originalObject = new MemoryStream();
            using var savedObject = new MemoryStream();
            TokenWriter.Instance.WriteToken(before.Structure.GetObject(reference).Data, originalObject);
            TokenWriter.Instance.WriteToken(after.Structure.GetObject(reference).Data, savedObject);
            Assert.Equal(originalObject.ToArray(), savedObject.ToArray());
        }
        Assert.Equal(before.Structure.Trailer.Identifier.Select(id => id.Data),
            after.Structure.Trailer.Identifier.Select(id => id.Data));
        if (interpolate) Assert.Equal(source.ToArray(), output.ToArray());
    }

    internal static MemoryStream Document(bool interpolate, bool nested = true)
    {
        var objects = new Dictionary<int, IToken>
        {
            [1] = Dictionary(("Type", NameToken.Catalog), ("Pages", Reference(2)), ("Metadata", Reference(8))),
            [2] = Dictionary(("Type", NameToken.Pages), ("Count", new NumericToken(1)),
                ("Kids", new ArrayToken([Reference(3)]))),
            [3] = Dictionary(("Type", NameToken.Page), ("Parent", Reference(2)),
                ("MediaBox", new ArrayToken(new[] { 0, 0, 595, 842 }.Select(value => (IToken)new NumericToken(value)).ToArray())),
                ("Contents", Reference(4)), ("Annots", new ArrayToken([Reference(9)])),
                ("Resources", Dictionary(("XObject", Dictionary(("Scan", Reference(nested ? 5 : 6))))))),
            [4] = Stream(Dictionary(), "q 500 0 0 700 20 20 cm /Scan Do Q\n% /Interpolate false\n"),
            [5] = Stream(Dictionary(("Type", NameToken.Xobject), ("Subtype", NameToken.Form),
                ("BBox", new ArrayToken(new[] { 0, 0, 1, 1 }.Select(value => (IToken)new NumericToken(value)).ToArray())),
                ("Resources", Dictionary(("XObject", Dictionary(("Image", Reference(6))))))), "/Image Do"),
            [6] = new StreamToken(Dictionary(("Type", NameToken.Xobject), ("Subtype", NameToken.Image),
                ("Width", new NumericToken(2)), ("Height", new NumericToken(2)),
                ("BitsPerComponent", new NumericToken(8)), ("ColorSpace", NameToken.Devicegray),
                ("Interpolate", interpolate ? BooleanToken.True : BooleanToken.False), ("Length", new NumericToken(4))), new byte[] { 0, 80, 160, 255 }),
            [7] = Dictionary(("Title", new StringToken("Scan (original) /Interpolate false"))),
            [8] = Stream(Dictionary(("Type", NameToken.Metadata), ("Subtype", NameToken.Xml)), "<scan>original metadata</scan>"),
            [9] = Dictionary(("Type", NameToken.Annot), ("Subtype", NameToken.Text),
                ("Rect", new ArrayToken(new[] { 10, 10, 30, 30 }.Select(value => (IToken)new NumericToken(value)).ToArray())),
                ("Contents", new StringToken("Keep this annotation")))
        };
        var result = new MemoryStream();
        result.Write("%PDF-1.7\n"u8);
        var offsets = new Dictionary<IndirectReference, long>();
        foreach (var (number, token) in objects)
        {
            var reference = new IndirectReference(number, 0);
            offsets.Add(reference, result.Position);
            TokenWriter.Instance.WriteToken(new ObjectToken(XrefLocation.File(result.Position), reference, token), result);
        }
        TokenWriter.Instance.WriteCrossReferenceTable(offsets, new(1, 0), result, new(7, 0), null);
        result.Position = 0;
        return result;
    }

    private static IndirectReferenceToken Reference(int number) => new(new(number, 0));
    private static DictionaryToken Dictionary(params (string Key, IToken Value)[] entries) =>
        new(entries.ToDictionary(entry => NameToken.Create(entry.Key), entry => entry.Value));
    private static StreamToken Stream(DictionaryToken dictionary, string contents)
    {
        var bytes = Encoding.ASCII.GetBytes(contents);
        return new(dictionary.With(NameToken.Length, new NumericToken(bytes.Length)), bytes);
    }
}
