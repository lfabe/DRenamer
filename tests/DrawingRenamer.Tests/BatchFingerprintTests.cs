namespace DrawingRenamer.Tests;

public sealed class BatchFingerprintTests
{
    private static readonly BatchFingerprintRow First =
        new(new string('a', 64), "АБ8.01", "Патрубок", "1", "Проверить", false, 1)
        { CandidateName = "Патрубок сборочный", CandidatePage = 1 };
    private static readonly BatchFingerprintRow Second =
        new(new string('b', 64), "АБ.02", "Кронштейн", "2", "Готово", true, 1);

    [Fact]
    public void RepeatedSummaryReusesLocalKeyWithoutRawPdfHashOrFields()
    {
        using var profile = new TempProfile();
        string log = BatchFingerprint.Summarize(profile.Folder, [First, Second]);
        Assert.Contains("FingerprintStatus=Complete", log);
        Assert.Equal(log, BatchFingerprint.Summarize(profile.Folder, [First with
        { VerifiedSourceHash = First.VerifiedSourceHash!.ToUpperInvariant() }, Second]));
        Assert.All(new[] { First.VerifiedSourceHash!, First.Designation, First.Name, First.CandidateName!, First.Status, profile.Folder },
            value => Assert.DoesNotContain(value, log, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Convert.ToHexString(File.ReadAllBytes(profile.KeyPath)), log, StringComparison.OrdinalIgnoreCase);
        Assert.Single(Directory.GetFiles(profile.Folder));
    }

    [Fact]
    public void AnyCorpusChangeIncludingOrderAndDuplicateChangesIdentity()
    {
        using var profile = new TempProfile();
        string original = GetId(profile, [First, Second], "CorpusId");
        Assert.NotEqual(original, GetId(profile, [Second, First], "CorpusId"));
        Assert.NotEqual(original, GetId(profile, [First, First], "CorpusId"));
        Assert.NotEqual(original, GetId(profile, [First, Second, Second], "CorpusId"));
        Assert.NotEqual(original, GetId(profile, [First, Second with { VerifiedSourceHash = new string('c', 64) }], "CorpusId"));
    }

    [Fact]
    public void ChangingEachReportedFieldChangesOnlyFieldIdentity()
    {
        using var profile = new TempProfile();
        string original = BatchFingerprint.Summarize(profile.Folder, [First]);
        BatchFingerprintRow[] changed =
        [
            First with { Designation = "АБВ.01" },
            First with { Name = "Отвод" },
            First with { Sheet = "" },
            First with { Status = "Готово" },
            First with { Confirmed = true },
            First with { PageCount = 2 },
            First with { CandidateName = null },
        ];
        foreach (var row in changed)
        {
            string log = BatchFingerprint.Summarize(profile.Folder, [row]);
            Assert.Equal(GetId(original, "CorpusId"), GetId(log, "CorpusId"));
            Assert.Equal(GetId(original, "GeometryId"), GetId(log, "GeometryId"));
            Assert.NotEqual(GetId(original, "FieldsId"), GetId(log, "FieldsId"));
        }
        Assert.NotEqual(
            GetId(profile, [First with { Designation = "A", Name = "BC" }], "FieldsId"),
            GetId(profile, [First with { Designation = "AB", Name = "C" }], "FieldsId"));
    }

    [Fact]
    public void GeometryIsIndependentAndIgnoresDictionaryEnumerationOrder()
    {
        using var profile = new TempProfile();
        var crop = new PageCrop("A4", 210, 297, new(.01, .02, .97, .96), 1, false);
        var original = First with
        {
            Rotations = new Dictionary<int, int> { [1] = 1, [2] = 2 },
            Alignments = new Dictionary<int, PageAlignment> { [1] = new(0.1, 0.99) },
            PendingCrops = new Dictionary<int, PageCrop> { [1] = crop }
        };
        var equivalent = original with { Rotations = new Dictionary<int, int> { [2] = 2, [1] = 1 } };
        string log = BatchFingerprint.Summarize(profile.Folder, [original]);
        Assert.Equal(log, BatchFingerprint.Summarize(profile.Folder, [equivalent]));
        BatchFingerprintRow[] changed =
        [
            original with { Rotations = null },
            original with { CandidatePage = 2 },
            original with { Alignments = null },
            original with { PendingCrops = new Dictionary<int, PageCrop> { [1] = crop with { Turns = 3 } } },
        ];
        foreach (var row in changed)
        {
            string another = BatchFingerprint.Summarize(profile.Folder, [row]);
            Assert.Equal(GetId(log, "CorpusId"), GetId(another, "CorpusId"));
            Assert.Equal(GetId(log, "FieldsId"), GetId(another, "FieldsId"));
            Assert.NotEqual(GetId(log, "GeometryId"), GetId(another, "GeometryId"));
        }
    }

    [Fact]
    public void IncompleteBatchesAndMissingOrInvalidHashesAreNotComparable()
    {
        using var profile = new TempProfile();
        Assert.Equal(BatchFingerprint.Unavailable, BatchFingerprint.Summarize(profile.Folder, []));
        Assert.Equal(BatchFingerprint.Unavailable, BatchFingerprint.Summarize(profile.Folder,
            [First, Second with { VerifiedSourceHash = null }]));
        Assert.Equal(BatchFingerprint.Unavailable, BatchFingerprint.Summarize(profile.Folder,
            [First with { VerifiedSourceHash = new string('x', 64) }]));
        Assert.False(File.Exists(profile.KeyPath));
    }

    [Fact]
    public void CorruptOrUnreadableKeyIsNotReplacedOrGivenFalseMatches()
    {
        using var profile = new TempProfile();
        Directory.CreateDirectory(profile.Folder);
        foreach (int length in new[] { 8, 33 })
        {
            File.WriteAllBytes(profile.KeyPath, new byte[length]);
            Assert.Equal(BatchFingerprint.Unavailable, BatchFingerprint.Summarize(profile.Folder, [First]));
            Assert.Equal(length, new FileInfo(profile.KeyPath).Length);
        }
        Assert.Equal(BatchFingerprint.Unavailable, BatchFingerprint.Summarize(profile.KeyPath, [First]));
    }

    [Fact]
    public async Task SimultaneousRunsUseSameKeyAndDifferentProfilesDoNot()
    {
        using var profile = new TempProfile();
        using var other = new TempProfile();
        var logs = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => BatchFingerprint.Summarize(profile.Folder, [First]))));
        Assert.All(logs, log => Assert.Equal(logs[0], log));
        Assert.Contains("FingerprintStatus=Complete", logs[0]);
        Assert.Single(Directory.GetFiles(profile.Folder));
        string otherLog = BatchFingerprint.Summarize(other.Folder, [First]);
        Assert.NotEqual(GetId(logs[0], "KeyId"), GetId(otherLog, "KeyId"));
        Assert.NotEqual(GetId(logs[0], "CorpusId"), GetId(otherLog, "CorpusId"));
        Assert.NotEqual(GetId(logs[0], "FieldsId"), GetId(otherLog, "FieldsId"));
    }

    private static string GetId(TempProfile profile, BatchFingerprintRow[] rows, string key) =>
        GetId(BatchFingerprint.Summarize(profile.Folder, rows), key);
    private static string GetId(string log, string key) =>
        log.Split("; ").Single(field => field.StartsWith(key + "=", StringComparison.Ordinal))[(key.Length + 1)..];

    private sealed class TempProfile : IDisposable
    {
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"DRenamer-Fingerprint-{Guid.NewGuid():N}");
        public string KeyPath => Path.Combine(Folder, BatchFingerprint.KeyFileName);
        public void Dispose()
        {
            if (!Directory.Exists(Folder)) return;
            File.Delete(KeyPath);
            Directory.Delete(Folder);
        }
    }
}
