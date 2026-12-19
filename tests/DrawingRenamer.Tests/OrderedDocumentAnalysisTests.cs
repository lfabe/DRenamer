namespace DrawingRenamer.Tests;

public sealed class OrderedDocumentAnalysisTests
{
    // Deliberately hold reads open without native I/O, timers or processor-count assumptions.
    private static TaskCompletionSource<int> Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task OutOfOrderReadPublishesInOrderAndDoesNotLaunchTheWholeBatch()
    {
        var batch = Enumerable.Range(0, 5).Select(_ => Signal()).ToArray();
        var starts = batch.Select(_ => Signal()).ToArray();
        var published = new List<(int, int)>();
        var current = new List<int>();
        var task = OrderedDocumentAnalysis.RunAsync(batch.Length,
            (index, _) => { starts[index].SetResult(index); return batch[index].Task; },
            (index, result) => { published.Add((index, result)); return Task.CompletedTask; }, default, current.Add);
        Assert.True(starts[0].Task.IsCompleted && starts[1].Task.IsCompleted);
        batch[1].SetResult(101);
        Assert.False(starts[2].Task.IsCompleted);
        Assert.Empty(published);
        batch[0].SetResult(100);
        await starts[3].Task.WaitAsync(Timeout);
        Assert.False(starts[4].Task.IsCompleted);
        batch[3].SetResult(103); batch[2].SetResult(102); batch[4].SetResult(104);
        await task.WaitAsync(Timeout);
        Assert.Equal(Enumerable.Range(0, 5).Select(i => (i, i + 100)), published);
        Assert.Equal(Enumerable.Range(0, 5), current);
    }

    [Fact]
    public async Task CancellationDrainsNativeSiblingBeforeReturningAndNeverPublishesIt()
    {
        using var cancel = new CancellationTokenSource();
        var first = Signal(); var waitingNativeRead = Signal(); var notified = Signal();
        var started = 0;
        var commits = new List<int>();
        var task = OrderedDocumentAnalysis.RunAsync(4, (index, token) =>
        {
            started++;
            if (index == 0) { token.Register(() => first.TrySetCanceled(token)); return first.Task; }
            token.Register(() => notified.TrySetResult(1));
            return waitingNativeRead.Task;
        }, (i, _) => { commits.Add(i); return Task.CompletedTask; }, cancel.Token);
        cancel.Cancel();
        await notified.Task.WaitAsync(Timeout);
        Assert.False(task.IsCompleted);
        waitingNativeRead.SetResult(1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(Timeout));
        Assert.Equal(2, started);
        Assert.Empty(commits);
    }

    [Fact]
    public async Task CancellingAfterFirstCommitKeepsOnlyThatPrefixEvenIfThirdReadFinished()
    {
        using var cancel = new CancellationTokenSource();
        var first = Signal(); var second = Signal(); var thirdStarted = Signal();
        var published = new List<int>();
        var task = OrderedDocumentAnalysis.RunAsync(4, (index, token) =>
        {
            if (index == 0) return first.Task;
            if (index == 1) { token.Register(() => second.TrySetCanceled(token)); return second.Task; }
            Assert.Equal(2, index);
            thirdStarted.SetResult(1);
            return Task.FromResult(2);
        }, (index, _) => { published.Add(index); return Task.CompletedTask; }, cancel.Token);
        first.SetResult(0);
        await thirdStarted.Task.WaitAsync(Timeout);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(Timeout));
        Assert.Equal(new[] { 0 }, published);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailureDrainsSiblingAndKeepsOriginalException(bool workerFails)
    {
        var sibling = Signal(); var stopped = Signal();
        var exception = new InvalidDataException("original");
        var started = 0;
        var task = OrderedDocumentAnalysis.RunAsync(6, (index, token) =>
        {
            started++;
            if (index == 0) return workerFails ? Task.FromException<int>(exception) : Task.FromResult(0);
            token.Register(() => stopped.TrySetResult(1));
            return sibling.Task;
        }, (_, _) => throw exception, default);
        await stopped.Task.WaitAsync(Timeout);
        Assert.False(task.IsCompleted);
        sibling.SetException(new IOException("sibling"));
        Assert.Same(exception, await Assert.ThrowsAsync<InvalidDataException>(() => task.WaitAsync(Timeout)));
        Assert.Equal(2, started);
    }

    [Fact]
    public async Task AlreadyCancelledDoesNotTouchAnyDocument()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OrderedDocumentAnalysis.RunAsync<int>(50,
            (_, _) => throw new InvalidOperationException("scheduled"), (_, _) => throw new Exception("published"),
            new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FasterDocumentChangedOrRemovedWhileWaitingCannotPublishItsPreviousReadyResult(bool removed)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "initial content");
            var original = new RecognitionResult(RecognitionStatus.Ready, 1, [], "original")
                { SourceHash = RenameService.Hash(path) };
            var first = new TaskCompletionSource<RecognitionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var results = new List<RecognitionResult>();
            var task = OrderedDocumentAnalysis.RunAsync(2, (index, _) => index == 0 ? first.Task : Task.FromResult(original),
                (i, result) => i == 0 ? Task.CompletedTask :
                    OrderedDocumentAnalysis.PublishCurrentAsync(path, result, results.Add, default), default);
            if (removed) File.Delete(path);
            else File.WriteAllText(path, "entirely different drawing");
            first.SetResult(original);
            await task.WaitAsync(Timeout);
            var delivered = Assert.Single(results);
            Assert.Equal(RecognitionStatus.Review, delivered.Status);
            Assert.Null(delivered.SourceHash);
            Assert.Empty(delivered.Candidates);
            Assert.Null(delivered.PageTurns);
            Assert.Null(delivered.PageAlignments);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task UnchangedReadIsPublishedWithItsValidatedHandleAndOriginalEvidence()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "unchanged");
            var original = new RecognitionResult(RecognitionStatus.Missing, 1, [], "original")
                { SourceHash = RenameService.Hash(path) };
            var results = new List<RecognitionResult>();
            await OrderedDocumentAnalysis.PublishCurrentAsync(path, original, result =>
            {
                if (OperatingSystem.IsWindows())
                    Assert.Throws<IOException>(() => { using var writer = File.OpenWrite(path); });
                results.Add(result);
            }, default);
            Assert.Same(original, Assert.Single(results));
            // The read guard must not survive the callback.
            File.WriteAllText(path, "editable again");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ParallelPathOnlyAdmitsIndependentFreshRowsWithoutAutoPreparation()
    {
        var first = new DocumentRow("first.pdf");
        var other = new DocumentRow("other.pdf");
        Assert.True(Eligible(first, other));
        Assert.False(Eligible(first));
        Assert.False(Eligible(first, new DocumentRow("FIRST.pdf")));
        Assert.False(MainViewModel.CanOverlapFreshRows([first, other], force: false, prepareScans: true));
        Assert.False(MainViewModel.CanOverlapFreshRows([first, other], force: true, prepareScans: false));
        other.Confirmed = true;
        Assert.False(Eligible(first, other));
        other.Confirmed = false;
        other.PageRotations[1] = 1;
        Assert.False(Eligible(first, other));
        other.PageRotations.Clear();
        other.DocumentName = "Ручной ввод";
        Assert.False(Eligible(first, other));
        other = new DocumentRow("other.pdf");
        other.Apply(new(RecognitionStatus.Review, 1, [], "review") { SourceHash = "examined" });
        Assert.False(Eligible(first, other));

        static bool Eligible(params DocumentRow[] rows) =>
            MainViewModel.CanOverlapFreshRows(rows, force: false, prepareScans: false);
    }
}
