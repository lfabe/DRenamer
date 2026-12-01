using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.CrossReference;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace DrawingRenamer;

internal static class PdfImageInterpolation
{
    // Only process PDFium's complete saves: one ordinary xref table, no compressed objects or old revisions.
    internal static void Write(Stream saved, Stream output)
    {
        saved.Position = 0;
        using var document = PdfDocument.Open(saved);
        var structure = document.Structure;
        var table = structure.CrossReferenceTable;
        // shortcut: preserve encrypted PDFs unchanged until interpolation has an encryption-aware writer.
        if (structure.Trailer.EncryptionToken is not null)
        {
            saved.Position = 0;
            saved.CopyTo(output);
            return;
        }
        var entries = table.ObjectOffsets.OrderBy(entry => entry.Value.Value1).ToArray();
        if (table.Parts.Count != 1 || table.Parts[0].Type != CrossReferenceType.Table ||
            structure.Trailer.PreviousCrossReferenceOffset is not null ||
            entries.Any(entry => entry.Value.Type != XrefEntryType.File || entry.Value.Value1 <= 0 ||
                entry.Value.Value1 >= structure.XrefOffset))
            throw new InvalidDataException("Неожиданный формат сохранения PDF при включении интерполяции.");

        var images = new Dictionary<IndirectReference, ObjectToken>();
        foreach (var (reference, _) in entries)
        {
            var item = structure.GetObject(reference);
            if (item.Data is not StreamToken stream ||
                !stream.StreamDictionary.TryGet(NameToken.Subtype, out NameToken subtype) || subtype != NameToken.Image ||
                stream.StreamDictionary.TryGet(NameToken.Interpolate, out BooleanToken flag) && flag.Data) continue;
            var dictionary = stream.StreamDictionary.With(NameToken.Interpolate, BooleanToken.True);
            images.Add(reference, new(item.Position, reference, new StreamToken(dictionary, stream.Data)));
        }
        saved.Position = 0;
        if (images.Count == 0)
        {
            saved.CopyTo(output);
            return;
        }

        var buffer = new byte[65536];
        Copy(entries[0].Value.Value1);
        var offsets = new Dictionary<IndirectReference, long>();
        for (var i = 0; i < entries.Length; i++)
        {
            var (reference, location) = entries[i];
            var end = i + 1 < entries.Length ? entries[i + 1].Value.Value1 : structure.XrefOffset;
            saved.Position = location.Value1;
            offsets.Add(reference, output.Position);
            if (images.TryGetValue(reference, out var image)) TokenWriter.Instance.WriteToken(image, output);
            else Copy(end - location.Value1);
        }
        var xref = output.Position;
        Text("xref\n0 1\n0000000000 65535 f \n");
        foreach (var (reference, offset) in offsets.OrderBy(entry => entry.Key.ObjectNumber))
            Text(FormattableString.Invariant($"{reference.ObjectNumber} 1\n{offset:D10} {reference.Generation:D5} n \n"));
        Text("trailer\n");
        TokenWriter.Instance.WriteToken(table.Parts[0].Dictionary.With(NameToken.Size,
            new NumericToken(offsets.Keys.Max(reference => reference.ObjectNumber) + 1)), output);
        Text(FormattableString.Invariant($"\nstartxref\n{xref}\n%%EOF\n"));

        void Text(string text) => output.Write(Encoding.ASCII.GetBytes(text));
        void Copy(long remaining)
        {
            while (remaining > 0)
            {
                var size = (int)Math.Min(remaining, buffer.Length);
                saved.ReadExactly(buffer.AsSpan(0, size));
                output.Write(buffer, 0, size);
                remaining -= size;
            }
        }
    }
}
