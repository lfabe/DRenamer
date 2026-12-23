using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DrawingRenamer;

internal sealed record AutoPdfProfile([property: JsonRequired] int Processors, [property: JsonRequired] int ResourceCap,
    [property: JsonRequired] bool Ocr, [property: JsonRequired] string Languages, [property: JsonRequired] bool AutoPrepare,
    [property: JsonRequired] string TemplateId, [property: JsonRequired] int QueueBand,
    [property: JsonRequired] int SizeClass, [property: JsonRequired] string RuntimeId);
internal sealed record AutoPdfCacheEntry([property: JsonRequired] AutoPdfProfile Profile, [property: JsonRequired] int Workers,
    [property: JsonRequired] string Kind);

internal static class AutoPdfCache
{
    internal const int Version = 3;
    private const int MaxBytes = 16 * 1024, MaxEntries = 16;
    private sealed record Store([property: JsonRequired] int Version, [property: JsonRequired] AutoPdfCacheEntry[] Entries);
    internal static string PathFor(string settingsPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "auto-pdf-workers.json");
    internal static int QueueBand(int n) => n < 16 ? 0 : n < 64 ? 1 : n < 256 ? 2 : 3;

    // Only sizes/hashes below participate; never persist file names, paths, drawing hashes, or raw templates.
    internal static long[] ReadSizes(IEnumerable<string> paths, CancellationToken token)
    {
        return paths.Select(path =>
        {
            token.ThrowIfCancellationRequested();
            try { return new FileInfo(path).Length; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return -1L; }
        }).ToArray();
    }
    internal static AutoPdfProfile? MakeProfile(AutoPdfResources r, RecognitionOptions opts, bool prepare, long[] sizes)
    {
        if (sizes.Length == 0 || sizes.Any(n => n < 0)) return null;
        static int bucket(long bytes) => bytes <= 128*1024 ? 0 : bytes <= 1024*1024 ? 1 : bytes <= 8L*1024*1024 ? 2 : 3;
        var sorted = sizes.Order().ToArray(); int sizeClass = bucket(sorted[sorted.Length/4])*16 +
            bucket(sorted[sorted.Length/2])*4 + bucket(sorted[3*sorted.Length/4]);
        var templates = opts.Templates is null ? "builtin" :
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(opts.Templates)));
        var key = new StringBuilder().Append("AutoPdf/").Append(Version).Append('|').Append(typeof(AutoPdfCache).Assembly.ManifestModule.ModuleVersionId).Append('|')
            .Append(System.Reflection.Assembly.GetEntryAssembly()?.ManifestModule.ModuleVersionId).Append('|')
            .Append(typeof(Microsoft.ML.OnnxRuntime.InferenceSession).Assembly.ManifestModule.ModuleVersionId).Append('|')
            .Append(Environment.Version).Append('|').Append(RuntimeInformation.ProcessArchitecture).Append('|')
            .Append(Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")).Append('|');
        // Validate model bytes, not timestamps: a replaced ONNX cannot inherit a different model's speed result.
        if (opts.OcrEnabled)
        {
            try
            {
                foreach (var lang in opts.Languages switch { "rus" => new[] { "eslav" }, "eng" => ["en"], _ => ["eslav","en"] })
                {
                    using var model = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "ppocr", lang + "_PP-OCRv5_rec_mobile.onnx"));
                    var digest = Convert.ToHexString(SHA256.HashData(model));
                    if (!PpOcrReader.CacheModelMatches(lang, model.Length, digest)) return null;
                    key.Append(digest).Append('|');
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
        return new(r.Processors, r.Cap, opts.OcrEnabled, opts.Languages, prepare, templates, QueueBand(sizes.Length),
            sizeClass, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString()))));
    }

    internal static AutoPdfDecision? Find(string path, AutoPdfProfile profile) =>
        Read(path).FirstOrDefault(e => e.Profile == profile) is { } e ? new(e.Workers, e.Kind) : null;

    internal static bool Save(string path, AutoPdfProfile profile, AutoPdfDecision decision)
    {
        var entry = new AutoPdfCacheEntry(profile, decision.Workers, decision.Kind);
        if (!Valid(entry)) return false;
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            // Do not wait on another instance or lose its read/modify/write update. Only this small cache is locked.
            using var guard = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                1, FileOptions.DeleteOnClose);
            var entries = Read(path).Where(e => e.Profile != profile).Prepend(entry)
                .Take(MaxEntries).ToArray();
            var data = JsonSerializer.SerializeToUtf8Bytes(new Store(Version, entries));
            if (data.Length > MaxBytes) return false;
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { return false; }
        finally
        {
            if (temporary is not null)
                try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static AutoPdfCacheEntry[] Read(string path)
    {
        try
        {
            // Share delete so a concurrent atomic replacement doesn't interfere with recognition or cache reads.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is 0 or > MaxBytes) return [];
            var state = JsonSerializer.Deserialize<Store>(stream);
            return state is { Version: Version, Entries.Length: <= MaxEntries }
                ? state.Entries.Where(Valid).ToArray() : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { return []; }
    }

    private static bool HashId(string? s) => s?.Length == 64 && s.All(Uri.IsHexDigit);
    private static bool Valid(AutoPdfCacheEntry? e) => e?.Profile is { } p &&
        p.Processors > 0 && p.ResourceCap <= p.Processors && p.QueueBand is >= 0 and <= 3 && p.SizeClass is >= 0 and <= 63 &&
        p.Languages is "rus" or "rus+eng" or "eng" && (p.TemplateId == "builtin" || HashId(p.TemplateId)) && HashId(p.RuntimeId) &&
        OrderedDocumentAnalysis.WorkerLimits.Contains(p.ResourceCap) &&
        new AutoPdfDecision(e.Workers, e.Kind).IsValidFor(p.ResourceCap);
}
