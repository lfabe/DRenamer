using System.Security.Cryptography;

namespace DrawingRenamer;

/// <summary>Reads a bounded number of independent documents on the CPU; callbacks run in input order on the caller's context.</summary>
public static class OrderedDocumentAnalysis
{
    internal static ReadOnlySpan<int> WorkerLimits => [1, 2, 4, 8, 16];

    public static Task AnalyzeAsync(IReadOnlyList<string> paths, DrawingAnalyzer analyzer, RecognitionOptions options,
        Action<int, RecognitionResult> publish, CancellationToken token, Action<int>? current = null) =>
        AnalyzeAsync(paths, analyzer, options, publish, token, 2, current);

    public static Task AnalyzeAsync(IReadOnlyList<string> paths, DrawingAnalyzer analyzer, RecognitionOptions options,
        Action<int, RecognitionResult> publish, CancellationToken token, int capacity, Action<int>? current = null)
    {
        // Workers only receive a stable path and the read-only options for this batch, never a UI row.
        var sources = paths.ToArray();
        return RunAsync(sources.Length, (index, stop) =>
            Task.Run(() => analyzer.Analyze(sources[index], options, stop), stop),
            (index, result) => PublishCurrentAsync(sources[index], result, value => publish(index, value), token),
            token, current, capacity);
    }

    // A faster file can wait behind a slower one after Analyze releases its read handle. Revalidate at
    // ordered delivery and hold the read handle through the UI commit so a replaced drawing is never marked Ready.
    internal static Task PublishCurrentAsync(string path, RecognitionResult result,
        Action<RecognitionResult> publish, CancellationToken token) =>
        WithSourceVersionAsync(path, result.SourceHash, verified =>
            publish(result.SourceHash is not null && !verified ? SourceChanged() : result), token);

    internal static RecognitionResult SourceChanged() =>
        new(RecognitionStatus.Review, 0, [], "Исходный PDF изменился или недоступен. Распознайте его повторно.");

    internal static async Task WithSourceVersionAsync(string path, string? expectedHash, Action<bool> publish,
        CancellationToken token)
    {
        using var handle = expectedHash is not null ? await OpenVerifiedAsync(path, expectedHash, token) : null;
        token.ThrowIfCancellationRequested();
        publish(handle is not null);
    }

    private static async Task<FileStream?> OpenVerifiedAsync(string path, string expectedHash, CancellationToken token)
    {
        FileStream? stream = null;
        try
        {
            // File.Open can block on network paths. Both opening and hashing stay off the UI thread;
            // cancellation can interrupt a large file read, not only the gap between documents.
            stream = await Task.Run(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan), token).ConfigureAwait(false);
            var bytes = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
            if (Convert.ToHexString(bytes) == expectedHash)
            {
                var verified = stream;
                stream = null;
                return verified;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { stream?.Dispose(); }
        return null;
    }

    internal static async Task RunAsync<T>(int count, Func<int, CancellationToken, Task<T>> start,
        Func<int, T, Task> publish, CancellationToken token, Action<int>? current = null, int capacity = 2)
    {
        if (!WorkerLimits.Contains(capacity)) throw new ArgumentOutOfRangeException(nameof(capacity));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = new Queue<Task<T>>(capacity);
        var next = 0;
        try
        {
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                current?.Invoke(index);
                while (pending.Count < capacity && next < count)
                {
                    token.ThrowIfCancellationRequested();
                    pending.Enqueue(start(next++, lifetime.Token));
                }
                // Do not ConfigureAwait(false): UI state is committed only on its owning context.
                var result = await pending.Peek();
                _ = pending.Dequeue();
                token.ThrowIfCancellationRequested();
                await publish(index, result);
            }
        }
        catch
        {
            // Keep Busy true until even an uninterruptible native Run has exited.
            lifetime.Cancel();
            try { await Task.WhenAll(pending); }
            catch { /* The first failure/explicit cancellation remains the operation result. */ }
            throw;
        }
    }
}
