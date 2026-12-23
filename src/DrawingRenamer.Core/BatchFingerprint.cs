using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace DrawingRenamer;

internal readonly record struct BatchFingerprintRow(string? VerifiedSourceHash, string Designation,
    string Name, string Sheet, string Status, bool Confirmed, int PageCount)
{
    internal string? CandidateName { get; init; }
    internal int? CandidatePage { get; init; }
    internal IReadOnlyDictionary<int, int>? Rotations { get; init; }
    internal IReadOnlyDictionary<int, PageAlignment>? Alignments { get; init; }
    internal IReadOnlyDictionary<int, PageCrop>? PendingCrops { get; init; }
}

/// <summary>Compares completed batches within one local profile without exposing document data or raw hashes.</summary>
internal static class BatchFingerprint
{
    internal const string KeyFileName = ".batch-fingerprint.key";
    public const string Unavailable =
        "FingerprintVersion=1; FingerprintStatus=Unavailable; KeyId=NA; CorpusId=NA; FieldsId=NA; GeometryId=NA";
    private const int KeyBytes = 32;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Caller supplies hashes confirmed against the read PDF before each committed result, in original input order.
    // The local key is stored outside Logs in the per-user settings directory. Never include it in a test bundle.
    public static string Summarize(string profileDirectory, IEnumerable<BatchFingerprintRow> rows)
    {
        Span<byte> key = stackalloc byte[KeyBytes];
        try
        {
            var ordered = rows.ToArray();
            if (ordered.Length == 0 || ordered.Any(row => row.VerifiedSourceHash is not { Length: 64 } hash ||
                !hash.All(Uri.IsHexDigit)))
                return Unavailable;

            LoadOrCreateKey(profileDirectory, key);
            using var corpus = Start(key, "DRenamer:batch-fingerprint:v1:corpus"u8, ordered.Length);
            using var fields = Start(key, "DRenamer:batch-fingerprint:v1:fields"u8, ordered.Length);
            using var geometry = Start(key, "DRenamer:batch-fingerprint:v1:geometry"u8, ordered.Length);
            foreach (var row in ordered)
            {
                var source = Convert.FromHexString(row.VerifiedSourceHash!);
                corpus.AppendData(source);
                fields.AppendData(source);
                geometry.AppendData(source);
                Append(fields, row.Designation);
                Append(fields, row.Name);
                Append(fields, row.CandidateName);
                Append(fields, row.Sheet);
                Append(fields, row.Status);
                Append(fields, row.Confirmed ? 1 : 0);
                Append(fields, row.PageCount);
                AddGeometry(geometry, row);
            }

            return "FingerprintVersion=1; FingerprintStatus=Complete" +
                $"; KeyId={Convert.ToHexString(HMACSHA256.HashData(key, "DRenamer:batch-fingerprint:v1:key-id"u8))}" +
                $"; CorpusId={Convert.ToHexString(corpus.GetHashAndReset())}" +
                $"; FieldsId={Convert.ToHexString(fields.GetHashAndReset())}" +
                $"; GeometryId={Convert.ToHexString(geometry.GetHashAndReset())}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or System.Security.SecurityException or CryptographicException)
        {
            // Diagnostics must not change behavior when the profile/key is unavailable.
            return Unavailable;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static void LoadOrCreateKey(string profileDirectory, Span<byte> key)
    {
        var path = Path.Combine(profileDirectory, KeyFileName);
        try { ReadKey(path, key); return; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }

        Directory.CreateDirectory(profileDirectory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            RandomNumberGenerator.Fill(key);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(key);
            try { File.Move(temporary, path); } // No overwrite, including concurrent application launches.
            catch (IOException) when (File.Exists(path)) { ReadKey(path, key); }
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void ReadKey(string path, Span<byte> key)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        file.ReadExactly(key);
        if (file.ReadByte() != -1) throw new IOException("Invalid batch fingerprint key length.");
    }

    private static IncrementalHash Start(ReadOnlySpan<byte> key, ReadOnlySpan<byte> domain, int count)
    {
        var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        hmac.AppendData(domain);
        Append(hmac, count);
        return hmac;
    }

    private static void AddGeometry(IncrementalHash hmac, BatchFingerprintRow row)
    {
        Append(hmac, row.CandidatePage ?? 0);
        Append(hmac, row.Rotations?.Count ?? 0);
        if (row.Rotations is { } rotations)
            foreach (var (page, turn) in rotations.OrderBy(pair => pair.Key))
            {
                Append(hmac, page);
                Append(hmac, turn);
            }
        Append(hmac, row.Alignments?.Count ?? 0);
        if (row.Alignments is { } alignments)
            foreach (var (page, align) in alignments.OrderBy(pair => pair.Key))
            {
                Append(hmac, page);
                Append(hmac, align.Angle);
                Append(hmac, align.Scale);
                Append(hmac, align.IsEstimated ? 1 : 0);
                Append(hmac, align.Crop);
            }
        Append(hmac, row.PendingCrops?.Count ?? 0);
        if (row.PendingCrops is { } crops)
            foreach (var (page, crop) in crops.OrderBy(pair => pair.Key))
            {
                Append(hmac, page);
                Append(hmac, crop);
            }
    }

    private static void Append(IncrementalHash hmac, PageCrop? crop)
    {
        Append(hmac, crop is null ? 0 : 1);
        if (crop is null) return;
        Append(hmac, crop.Format);
        Append(hmac, crop.WidthMm);
        Append(hmac, crop.HeightMm);
        Append(hmac, crop.Bounds.X);
        Append(hmac, crop.Bounds.Y);
        Append(hmac, crop.Bounds.Width);
        Append(hmac, crop.Bounds.Height);
        Append(hmac, crop.Turns);
        Append(hmac, crop.HasOutsideInk ? 1 : 0);
        Append(hmac, crop.RequiresReview ? 1 : 0);
        Append(hmac, crop.FormatInferred ? 1 : 0);
        Append(hmac, crop.Horizontal ? 1 : 0);
    }

    // Length-prefixed text and fixed-width numbers avoid conflating e.g. ["A", "BC"] with ["AB", "C"].
    private static void Append(IncrementalHash hmac, string? text)
    {
        if (text is null) { Append(hmac, -1); return; }
        byte[] bytes = Utf8.GetBytes(text);
        Append(hmac, bytes.Length);
        hmac.AppendData(bytes);
    }

    private static void Append(IncrementalHash hmac, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        hmac.AppendData(bytes);
    }

    private static void Append(IncrementalHash hmac, double value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(double)];
        BinaryPrimitives.WriteDoubleLittleEndian(bytes, value);
        hmac.AppendData(bytes);
    }
}
