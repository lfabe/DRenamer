namespace DrawingRenamer.Tests;

public sealed class AutoPdfIntegrationTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("dr-auto-e2e-").FullName;
    private readonly string[] files;
    private string SettingsPath => Path.Combine(folder, "settings.json");
    private string CachePath => AutoPdfCache.PathFor(SettingsPath);
    public AutoPdfIntegrationTests()
    {
        files = Enumerable.Range(0, 18).Select(i => Path.Combine(folder, $"{i:D2}.pdf")).ToArray();
        for (int i = 0; i < files.Length; i++) File.WriteAllBytes(files[i], [(byte)i]);
    }
    public void Dispose() => Directory.Delete(folder, recursive:true);

    // Time only the deterministic experiment windows; real tasks, file handles, source verification,
    // cache serialization and view-model publication still run end-to-end.
    private sealed class WindowClock(params double[] seconds) : TimeProvider
    {
        public int Reads { get; private set; }
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp()
        {
            var n = Reads++;
            if (n / 2 >= seconds.Length) throw new InvalidOperationException("Unexpected trial timer on cache hit.");
            if ((n & 1) != 0) ticks += TimeSpan.FromSeconds(seconds[n / 2]).Ticks;
            return ticks;
        }
    }

    private MainViewModel Model(DiagnosticLog log, TimeProvider clock, int failedPages = 0,
        Func<string, AutoPdfProfile, AutoPdfDecision, bool>? store = null, Action<string, CancellationToken>? beforeRead = null,
        bool wrongHash = false, bool fallback = false, string? lateFailurePath = null)
    {
        var model = new MainViewModel(SettingsPath, log)
        {
            PdfWorkerLimit = 0, OcrEnabled = false, AutoPrepareScans = false,
            Renamer = new RenameService(Path.Combine(folder, "synthetic-history.json")),
            AutoWorkerResources = () => new(8,4), WorkerClock = clock, StoreAutoLimit = store ?? AutoPdfCache.Save,
            ReadForBatch = (path, _, token) =>
            {
                beforeRead?.Invoke(path, token);
                return new RecognitionResult(RecognitionStatus.Missing, 2, [], "synthetic")
                {
                    SourceHash = wrongHash && path == files[0] ? new string('0',64) : RenameService.Hash(path),
                    FailedPageCount = path == lateFailurePath ? 1 : path == files[0] ? failedPages : 0, HadTimingFallback = path == files[0] && fallback
                };
            }
        };
        foreach (var f in files) model.Rows.Add(new(f));
        return model;
    }

    [Theory]
    [InlineData(false,4,AutoPdfDecision.Preferred)]
    [InlineData(true,2,AutoPdfDecision.Fallback)]
    public async Task DifferentDecisionKindsPersistAndReloadWithoutTrialTimersOrWrites(bool disagree,int expected,string kind)
    {
        var firstLog = new DiagnosticLog(Path.Combine(folder, "logs"));
        var firstClock = disagree ? new WindowClock(4,2,1.6,1.91,2) : new WindowClock(4,2,1,1,2);
        var first = Model(firstLog, firstClock);
        await first.AnalyzeCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(10, firstClock.Reads);
        Assert.True(File.Exists(CachePath));
        var firstTrace=File.ReadAllText(firstLog.FilePath);
        Assert.Contains("CacheSaved=True", firstTrace);Assert.Contains($"CacheDecision={kind}",firstTrace);
        Assert.Contains((disagree ? "FallbackWorkers=" : "LearnedWorkers=")+expected,firstTrace);
        if (disagree) { Assert.Contains("безопасный лимит сохранён",first.Message);Assert.DoesNotContain("LearnedWorkers=",firstTrace); }
        byte[] stored = File.ReadAllBytes(CachePath);
        var secondLog = new DiagnosticLog(Path.Combine(folder, "logs"));
        var secondClock = new WindowClock();
        var second = Model(secondLog, secondClock, store: (_,_,_)=>throw new InvalidOperationException("Cache hit rewrote the cache."));
        await second.AnalyzeCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(0, secondClock.Reads);
        Assert.Equal(stored, File.ReadAllBytes(CachePath));
        var trace = File.ReadAllText(secondLog.FilePath);
        Assert.Contains("CacheHit=True", trace); Assert.Contains($"FinalLimit={expected}",trace);Assert.Contains($"CacheDecision={kind}",trace);
        if (disagree) Assert.Contains("сохранённый безопасный лимит",second.Message);
        Assert.DoesNotContain("CacheSaved=", trace); Assert.DoesNotContain("WindowWorkers=", trace);
        Assert.Equal(files,second.Rows.Select(r=>r.Source));Assert.Equal(100d,second.Progress);
        Assert.Equal(first.Rows.Select(r=>(r.Designation,r.DocumentName,r.Status)),second.Rows.Select(r=>(r.Designation,r.DocumentName,r.Status)));
    }

    [Fact]
    public async Task FailureInTailAfterFullDisagreementCancelsPendingFallback()
    {
        var late=Path.Combine(folder,"18.pdf");File.WriteAllBytes(late,[18]);
        var log=new DiagnosticLog(Path.Combine(folder,"logs"));
        var vm=Model(log,new WindowClock(1,2,1.6,1.91,2),lateFailurePath:late);
        vm.Rows.Add(new(late));
        await vm.AnalyzeCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(20));
        var trace=File.ReadAllText(log.FilePath);
        Assert.Contains("opposite-order trials disagree",trace);Assert.Contains("Processed=19",trace);
        Assert.Contains("failed, partial, preserved or source changed",trace);
        Assert.DoesNotContain("CacheSaved=",trace);Assert.False(File.Exists(CachePath));
    }

    [Theory]
    [InlineData(1,false,false)]
    [InlineData(0,true,false)]
    [InlineData(0,false,true)]
    public async Task PartialFailureOrChangedSourceDisablesFurtherTrialsAndCache(int failedPages,bool wrongHash,bool fallback)
    {
        var log = new DiagnosticLog(Path.Combine(folder, "logs"));
        var clock = new WindowClock(1);
        var vm = Model(log,clock,failedPages,wrongHash:wrongHash,fallback:fallback);
        await vm.AnalyzeCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(20));
        var trace=File.ReadAllText(log.FilePath);
        Assert.Contains("Outcome=Completed",trace);Assert.Contains("Processed=18",trace);
        Assert.DoesNotContain("CacheSaved=",trace);Assert.DoesNotContain("WorkerLimit=4",trace);
        Assert.False(File.Exists(CachePath));Assert.Equal(2,clock.Reads);
    }

    [Fact]
    public async Task CancellationAfterCommitCannotRelabelCompletedAnalysisDuringCacheIo()
    {
        var log = new DiagnosticLog(Path.Combine(folder, "logs"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var vm = Model(log,new WindowClock(2,2,1,1,2),store:(path,p,k)=>
        {
            entered.TrySetResult();if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            return AutoPdfCache.Save(path,p,k);
        });
        var complete=vm.AnalyzeCommand.ExecuteAsync(null);
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(15)); Assert.True(vm.Busy);
            Assert.False(vm.IsAnalyzing); vm.CancelCommand.Execute(null); }
        finally { release.Set(); }
        await complete.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(File.Exists(CachePath));Assert.Contains("Outcome=Completed",File.ReadAllText(log.FilePath));
    }

    [Fact]
    public async Task CancellationBeforeCommitDoesNotTeachTheCache()
    {
        var log=new DiagnosticLog(Path.Combine(folder,"logs"));
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm=Model(log,new WindowClock(2,2,1,1,2),beforeRead:(path,token)=>
        {
            if (path!=files[^1]) return;
            started.TrySetResult(); if (!token.WaitHandle.WaitOne(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            token.ThrowIfCancellationRequested();
        });
        var complete=vm.AnalyzeCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15)); vm.CancelCommand.Execute(null);
        await complete.WaitAsync(TimeSpan.FromSeconds(20));Assert.False(File.Exists(CachePath));
        Assert.Contains("Outcome=Cancelled",File.ReadAllText(log.FilePath));
    }
}
