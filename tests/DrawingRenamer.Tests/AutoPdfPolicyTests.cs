namespace DrawingRenamer.Tests;

public sealed class AutoPdfPolicyTests
{
    [Theory]
    [InlineData(2, 20000L, 1)]
    [InlineData(4, 1100L, 1)]
    [InlineData(4, 1800L, 2)]
    [InlineData(8, 3200L, 4)]
    [InlineData(12, 10000L, 8)]
    [InlineData(32, 50000L, 16)]
    [InlineData(32, null, 1)]
    [InlineData(32, -1L, 1)]
    public void ResourcesAreConservative(int processors, long? memory, int expected)
        => Assert.Equal(expected, AutoPdfPolicy.ResourceCap(processors, memory));

    private static void Window(AutoPdfPolicy p, double seconds, int remaining, int? pages = null, long size = 8192)
    {
        int n = p.NextWindow(1000);
        var w = new AutoPdfWindow(n, pages ?? n, n * Math.Log2(size));
        p.Observe(w, TimeSpan.FromSeconds(seconds), remaining);
    }

    [Fact]
    public void WarmupAndOppositeOrderTrialsConfirmAndThenRollback()
    {
        var p = new AutoPdfPolicy(() => 8); p.Prepare(50, true);
        Assert.Equal(2, p.LimitNow()); Assert.Equal(2, p.NextWindow(50));
        Window(p, 90, 48); // Discard artificially slow first wave.
        var observed = new List<int>();
        foreach (var (secs, rem) in new[] { (2d,44),(1d,40),(1d,36),(2d,32),(2d,24),(2d,16),(2d,8),(2d,0) })
        { observed.Add(p.LimitNow()); Window(p, secs, rem); }
        Assert.Equal(new[]{2,4,4,2,4,8,8,4}, observed);
        Assert.Equal(4, p.LearnedLimit); Assert.Equal(4, p.LimitNow()); Assert.False(p.IsExploring);
    }

    [Theory]
    [InlineData(2,1)]
    [InlineData(4,1)]
    [InlineData(8,2)]
    public void WeakProcessStartsLowAndCanSelectSerialWithoutPressure(int processors, int first)
    {
        int cap = Math.Min(4, processors); var r = new AutoPdfResources(processors, cap);
        var p = new AutoPdfPolicy(() => r, r); p.Prepare(40,true); Assert.Equal(first,p.LimitNow());
        Window(p,.1,39);
        foreach (double secs in new[]{1d,1.3,1.3,1d}) Window(p,secs,20);
        Assert.Equal(first,p.LearnedLimit);
    }

    [Theory]
    [InlineData(.001,.0005,.0005,.001)] // Too short to treat as durable evidence.
    [InlineData(2,1,2.1,2)] // Forward improved, reverse did not.
    [InlineData(4,2,.75,1.5)] // Same-arm rate dispersion too high.
    public void TinyOrNoncomparableTrialsGiveNeitherPreferredNorFallback(double a,double b,double b2,double a2)
    {
        var p=new AutoPdfPolicy(() => 4);p.Prepare(40,true);Window(p,3,38);
        foreach (double x in new[]{a,b,b2,a2}) if(p.IsExploring) Window(p,x,20);
        Assert.Null(p.LearnedLimit); Assert.Null(p.DecisionToSave); Assert.Equal(2,p.LimitNow());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EqualFilesWithUnequalPagesOrBytesDoNotTeach(bool varyPages)
    {
        var p=new AutoPdfPolicy(() => 4);p.Prepare(40,true);Window(p,10,38);
        for(int i=0;i<4;i++){ bool slow=i is 0 or 3; Window(p,slow?3:1,20,
            varyPages && slow ? 32:4, !varyPages && slow ? 128*1024:8*1024); }
        Assert.Null(p.LearnedLimit);Assert.Null(p.DecisionToSave);Assert.Equal(2,p.LimitNow());
    }

    [Theory]
    [InlineData(8,4,2,1.6,1.91)] // forward estimates >=10% gain, reverse does not
    [InlineData(4,2,1,1.91,1.6)] // reverse estimates >=10% gain; weak process retains 1
    public void CompleteDisagreementRejectsUpperButMayRememberSafeLower(int cpus,int cap,int expected,double b,double b2)
    {
        var r = new AutoPdfResources(cpus,cap);
        var p = new AutoPdfPolicy(()=>r,r);
        p.Prepare(50,true);Window(p,1,48);
        foreach (double secs in new[]{2d,b,b2}) Window(p,secs,20);
        Assert.Null(p.DecisionToSave);  // no cache after just three windows
        Window(p,2,16);
        Assert.False(p.IsExploring); Assert.Null(p.LearnedLimit);
        Assert.Equal(new AutoPdfDecision(expected,AutoPdfDecision.Fallback),p.DecisionToSave);
        Assert.Equal(expected,p.LimitNow());
        r=new(cpus,1);Assert.Null(p.DecisionToSave);Assert.Equal(1,p.LimitNow());
    }

    [Fact]
    public void LaterDisagreementRetainsPreviouslyProvedTierNotFirstOrExperimentalTier()
    {
        var p=new AutoPdfPolicy(()=>8);p.Prepare(50,true);Window(p,1,48);
        foreach(var (sec,rem) in new[]{(2d,44),(1d,40),(1d,36),(2d,32)}) Window(p,sec,rem);
        Assert.Equal(4,p.LimitNow());Assert.Null(p.DecisionToSave);
        foreach(var (sec,rem) in new[]{(2d,24),(1.6,16),(1.91,8),(2d,0)}) Window(p,sec,rem);
        Assert.Null(p.LearnedLimit);Assert.Equal(new AutoPdfDecision(4,AutoPdfDecision.Fallback),p.DecisionToSave);
    }

    [Fact]
    public void ExactTenPercentGainInBothDirectionsIsEnough()
    {
        var p=new AutoPdfPolicy(() => 4);p.Prepare(18,true);Window(p,.1,16);
        foreach(double secs in new[]{1.1,1,1,1.1}) Window(p,secs,0);
        Assert.Equal(4,p.LearnedLimit);
    }

    [Fact]
    public void ResourceClassDriftAboveCurrentLimitInvalidatesEvidencePermanently()
    {
        var resources=new AutoPdfResources(8,8);
        var p=new AutoPdfPolicy(()=>resources,resources);p.Prepare(50,true);Window(p,1,48);
        resources=new(8,4);Assert.Equal(2,p.LimitNow());resources=new(8,8);
        Assert.False(p.IsExploring);Assert.Null(p.LearnedLimit);Assert.Equal(2,p.LimitNow());
        var q=new AutoPdfPolicy(()=>resources,resources);q.Prepare(50,true);
        resources=new(12,8);q.LimitNow();Assert.False(q.IsExploring); // Same cap, different effective CPU.
    }

    [Fact]
    public void SavedLimitSkipsTrialsAndPressureStillDrains()
    {
        int cap = 8; var p=new AutoPdfPolicy(()=>cap,saved:8);p.Prepare(90,true);
        Assert.Equal(8,p.LimitNow());Assert.Equal(90,p.NextWindow(90));Assert.True(p.IsCached);
        cap=1;Assert.Equal(1,p.LimitNow());cap=8;Assert.Equal(1,p.LimitNow());Assert.Null(p.LearnedLimit);
    }

    [Fact]
    public void GrowthNeverThrottlesASavedLimitButALowerCeilingIsSticky()
    {
        int cap=8;var p=new AutoPdfPolicy(()=>cap,8);p.Prepare(80,true);
        cap=16;Assert.Equal(8,p.LimitNow());
        cap=4;Assert.Equal(4,p.LimitNow());
        cap=8;Assert.Equal(4,p.LimitNow());
        Assert.False(p.IsExploring);Assert.Null(p.LearnedLimit);
    }

    [Fact]
    public void CacheTracksTheVerifiedInMemorySessionNotOnlyTheCurrentFile()
    {
        const string english="C3461ADD59BB4323ECBA96A492AB75E06DDA42467C9E3D0C18DB5D1D21924BE8";
        Assert.True(PpOcrReader.CacheModelMatches("en",7872351,english,null));
        Assert.True(PpOcrReader.CacheModelMatches("en",7872351,english,true));
        Assert.False(PpOcrReader.CacheModelMatches("en",7872351,english,false)); // A custom B is still loaded.
        Assert.False(PpOcrReader.CacheModelMatches("en",7872351,new string('0',64),true)); // Disk replaced.
        Assert.False(PpOcrReader.CacheModelMatches("en",99,english,null));
        Assert.False(PpOcrReader.CacheModelMatches("eslav",7872351,english,null));
    }

    [Fact]
    public void ShortInvalidSavedOrKnownPreservedDoesNotTeach()
    {
        var a=new AutoPdfPolicy(()=>8,3);a.Prepare(6,true);Assert.False(a.IsCached);
        Assert.False(a.IsExploring);Assert.Null(a.LearnedLimit);
        var b=new AutoPdfPolicy(()=>8);b.Prepare(40,false);Assert.False(b.IsExploring);Assert.Null(b.LearnedLimit);
    }

    [Fact]
    public void VersionedCacheMatchesActualProfileAndIgnoresIncompleteOversizeOrLegacyEntries()
    {
        var root=Directory.CreateTempSubdirectory("dr-auto-").FullName;
        try
        {
            var path=AutoPdfCache.PathFor(Path.Combine(root,"settings.json"));
            var p=AutoPdfCache.MakeProfile(new(8,8),new(false,"rus"),true,Enumerable.Repeat(14000L,32).ToArray())!;
            Assert.False(AutoPdfCache.Save(path,p,new(8,AutoPdfDecision.Fallback)));
            Assert.False(AutoPdfCache.Save(path,p,new(2,"Unknown")));
            Assert.True(AutoPdfCache.Save(path,p,new(4,AutoPdfDecision.Preferred)));Assert.Equal(new AutoPdfDecision(4,AutoPdfDecision.Preferred),AutoPdfCache.Find(path,p));
            foreach(var other in new[]{p with { Processors=6, ResourceCap=4 },p with { AutoPrepare=false },
                p with { Languages="eng" },p with { TemplateId=new string('A',64) },p with { RuntimeId=new string('7',64) },
                p with { QueueBand=3 },p with { SizeClass=3 }})Assert.Null(AutoPdfCache.Find(path,other));
            Assert.False(AutoPdfCache.Save(path,p,new(16,AutoPdfDecision.Preferred)));Assert.False(AutoPdfCache.Save(path,p,new(3,AutoPdfDecision.Preferred)));
            string original=File.ReadAllText(path);
            foreach(string malformed in new[]{original.Replace("\"Version\":3","\"Version\":2"),
                original.Replace(",\"Kind\":\"MeasuredPreferred\"",""),original.Replace("MeasuredPreferred","Unknown"),
                original.Replace("\"Ocr\":false,",""),"[{\"Workers\":4}]","{}",new string('x',17*1024)})
            {File.WriteAllText(path,malformed);Assert.Null(AutoPdfCache.Find(path,p));}
            for(int i=0;i<17;i++)Assert.True(AutoPdfCache.Save(path,p with { SizeClass=i },new(2,AutoPdfDecision.Preferred)));
            Assert.Null(AutoPdfCache.Find(path,p with { SizeClass=0 }));Assert.Equal(new AutoPdfDecision(2,AutoPdfDecision.Preferred),AutoPdfCache.Find(path,p with { SizeClass=16 }));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public void ChangingLoadedTemplateAndBatchShapeChangesCacheKeyWithoutSavingNames()
    {
        var r=new AutoPdfResources(8,8);var a=TitleTemplate.Defaults[0] with { Name="private-template-name" };
        var b=a with{ HeightMm=a.HeightMm+1 };
        AutoPdfProfile Key(TitleTemplate t,int n,long bytes) => AutoPdfCache.MakeProfile(r,new(false,"rus",[t]),true,Enumerable.Repeat(bytes,n).ToArray())!;
        Assert.NotEqual(Key(a,32,2200),Key(b,32,2200));Assert.NotEqual(Key(a,32,2200),Key(a,100,2200));
        Assert.NotEqual(Key(a,32,2200),Key(a,32,6_000_000));
        Assert.DoesNotContain("private-template-name", System.Text.Json.JsonSerializer.Serialize(Key(a,32,2200)));
    }

    [Fact]
    public async Task PressureDoesNotCancelAdmittedReadsAndPublishesOnlyInOrder()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        int cap = 8;
        var signals = Enumerable.Range(0, 12).Select(_ => new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var starts = signals.Select(_ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var commits = new List<int>();
        var widths = new List<int>();
        var run = OrderedDocumentAnalysis.RunBatchAsync(signals.Length,
            (i, _) => { starts[i].SetResult(true); return signals[i].Task; },
            (i, v) => { Assert.Equal(i, v); commits.Add(i); return Task.CompletedTask; },
            cts.Token, null, AutoPdfPolicy.Auto, widths.Add, auto: new AutoPdfPolicy(() => cap));
        await starts[1].Task.WaitAsync(cts.Token);
        cap = 1;
        signals[0].SetResult(0);
        // Second admitted worker completes in place; no third work before draining it.
        await Task.Delay(50, cts.Token);
        Assert.False(starts[2].Task.IsCompleted);
        signals[1].SetResult(1);
        for (int i = 2; i < signals.Length; i++)
        {
            await starts[i].Task.WaitAsync(cts.Token);
            if (i + 1 < signals.Length) Assert.False(starts[i + 1].Task.IsCompleted);
            signals[i].SetResult(i);
        }
        await run.WaitAsync(cts.Token);
        Assert.Equal(Enumerable.Range(0, signals.Length), commits);
        Assert.Contains(1, widths);
        Assert.Equal(2, widths[0]);
    }

    [Fact]
    public async Task AutoCancelDrainsAlreadyAdmittedSibling()
    {
        using var cancel = new CancellationTokenSource();
        var first = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sibling = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var commits = new List<int>();
        var starts = 0;
        var task = OrderedDocumentAnalysis.RunBatchAsync(50, (i, token) =>
        {
            starts++;
            if (i == 0) { token.Register(() => first.TrySetCanceled(token)); return first.Task; }
            token.Register(() => stopped.TrySetResult(true));
            return sibling.Task;
        }, (i, _) => { commits.Add(i); return Task.CompletedTask; }, cancel.Token, null,
            AutoPdfPolicy.Auto, _ => { }, auto: new AutoPdfPolicy(() => 8));
        cancel.Cancel();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(task.IsCompleted);
        sibling.TrySetResult(1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Empty(commits);
        Assert.Equal(2, starts);
    }

    [Fact]
    public async Task AutoAcrossWindowsPreservesEveryIndexAndCurrentCallback()
    {
        var reads = new List<int>(); var commits = new List<int>(); var current = new List<int>();
        await OrderedDocumentAnalysis.RunBatchAsync(21, (i, _) => { reads.Add(i); return Task.FromResult(i); },
            (i, v) => { Assert.Equal(i,v); commits.Add(i); return Task.CompletedTask; },
            default, current.Add, AutoPdfPolicy.Auto, _ => { }, auto:new AutoPdfPolicy(() => 1));
        Assert.Equal(Enumerable.Range(0,21), reads);
        Assert.Equal(reads, commits);
        Assert.Equal(reads, current);
    }
}
