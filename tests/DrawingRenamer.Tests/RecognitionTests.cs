using System.Text;

namespace DrawingRenamer.Tests;

public sealed class RecognitionTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("drawing-renamer-").FullName;

    [Theory]
    [InlineData(595, 842, 0)]
    [InlineData(842, 595, 90)]
    [InlineData(1191, 842, 180)]
    [InlineData(1684, 1191, 270)]
    [InlineData(2384, 1684, 0)]
    [InlineData(3370, 2384, 0)]
    [InlineData(900, 700, 90)]
    public void FindsFormOneOnDifferentSheets(int width, int height, int rotation)
    {
        var path = Pdf(Sheet(width, height, rotation));
        var result = new DrawingAnalyzer().Analyze(path, new(OcrEnabled: false), default);
        Assert.Equal(RenameService.Hash(path), result.SourceHash);
        Assert.Equal(RecognitionStatus.Ready, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("ABCD.123456.001", candidate.Designation);
        Assert.Equal("MAIN HOUSING", candidate.Name);
        var manual = new DrawingAnalyzer().ReadRegions(path, 1, candidate.Regions, candidate.Turn,
            new(OcrEnabled: false), default);
        Assert.Equal(candidate.Name, manual.Name);
        var preview = new PdfRenderer().Render(path, 1, Area.Full, 640, default);
        Assert.Equal(rotation is 90 or 270 ? height > width : width > height, preview.Width > preview.Height);
    }

    [Fact]
    public void UnreadableMetadataFallsBackToRecognitionOfTheRenderedPage()
    {
        var path = WritePdf(metadataAsStream: true, Sheet(595, 842, 0));
        var analyzer = new DrawingAnalyzer();
        Assert.Equal(RecognitionStatus.Error, analyzer.Analyze(path, new(OcrEnabled: false), default).Status);

        var options = new RecognitionOptions(Languages: "eng");
        var result = analyzer.Analyze(path, options, default);
        Assert.Equal(1, result.PageCount);
        Assert.Equal(RecognitionStatus.Review, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("ABCD.123456.001", candidate.Designation);
        Assert.Equal("MAIN HOUSING", candidate.Name, ignoreCase: true);
        var manual = analyzer.ReadRegions(path, 1, candidate.Regions, candidate.Turn, options, default);
        Assert.Equal(candidate.Designation, manual.Designation);
        Assert.Equal(candidate.Name, manual.Name, ignoreCase: true);
    }

    [Theory]
    [InlineData(2, "два")]
    [InlineData(4, "4")]
    [InlineData(8, "8")]
    [InlineData(16, "16")]
    [InlineData(0, "Авто")]
    public async Task OrderedBatchUiPublishesTheSameFreshVectorRowsAsSingleDocumentCommands(int limit, string label)
    {
        var paths = new[] { Pdf(NumberedSheet("ABCD.123456.010", 1)), Pdf(NumberedSheet("ABCD.123456.011", 2)) };
        var serialLog = new DiagnosticLog(Path.Combine(folder, "logs"));
        var batchLog = new DiagnosticLog(Path.Combine(folder, "logs"));
        var serial = new MainViewModel(Path.Combine(folder, "serial.json"), serialLog) { OcrEnabled = false, ParallelPdfAnalysis = false };
        var batch = new MainViewModel(Path.Combine(folder, "batch.json"), batchLog) { OcrEnabled = false, PdfWorkerLimit = limit };
        foreach (var path in paths) { serial.Rows.Add(new(path)); batch.Rows.Add(new(path)); }
        await serial.AnalyzeCommand.ExecuteAsync(null);
        await batch.AnalyzeCommand.ExecuteAsync(null);
        Assert.Contains("CPU, по одному PDF", serial.Message);
        Assert.Contains(limit == 0 ? "CPU, Авто" : $"CPU, по {label} PDF", batch.Message);
        Assert.Equal(100d, batch.Progress);
        Assert.False(batch.Busy);
        Assert.Equal(paths, batch.Rows.Select(row => row.Source));
        Assert.Equal(new[] { "ABCD.123456.010", "ABCD.123456.011" }, batch.Rows.Select(row => row.Designation));
        Assert.Equal(serial.Rows.Select(Visible), batch.Rows.Select(Visible));
        foreach (var key in new[] { "KeyId", "CorpusId", "FieldsId", "GeometryId" })
        {
            var value = LastBatchField(serialLog, key);
            Assert.NotEqual("NA", value);
            Assert.NotEmpty(value);
            Assert.Equal(value, LastBatchField(batchLog, key));
        }
        Assert.Equal("2", LastBatchField(batchLog, "Processed"));
        Assert.Equal("0", LastBatchField(batchLog, "Preserved"));
        await batch.AnalyzeCommand.ExecuteAsync(null);
        Assert.Contains(limit == 0 ? "CPU, Авто" : $"CPU, по {label} PDF", batch.Message);
        Assert.Equal(serial.Rows.Select(Visible), batch.Rows.Select(Visible));
        Assert.Equal("2", LastBatchField(batchLog, "Preserved"));
        Assert.Equal("NA", LastBatchField(batchLog, "FieldsId")); // Cached confirmations are not fresh OCR.

        static (string Designation, string Name, string Sheet, string Status, bool Confirmed, int Pages, string? Hash) Visible(DocumentRow row) =>
            (row.Designation, row.DocumentName, row.SheetNumberText, row.Status, row.Confirmed, row.AnalyzedPageCount, row.SourceHash);
    }

    [Fact]
    public async Task AutoScannedBatchMatchesManualAndKeepsSources()
    {
        var inputs = new[] { "scan-form1.pdf", "scan-gasket.pdf", "scan-rotated.pdf" }
            .Select(name => Path.Combine(AppContext.BaseDirectory, name)).ToArray();
        var original = inputs.Select(RenameService.Hash).ToArray();
        var aLog = new DiagnosticLog(Path.Combine(folder, "manual"));
        var bLog = new DiagnosticLog(Path.Combine(folder, "auto"));
        var a = new MainViewModel(Path.Combine(folder, "manual.json"), aLog) { PdfWorkerLimit = 1, AutoPrepareScans = true };
        var b = new MainViewModel(Path.Combine(folder, "auto.json"), bLog) { PdfWorkerLimit = 0, AutoPrepareScans = true };
        foreach (var path in inputs) { a.Rows.Add(new(path)); b.Rows.Add(new(path)); }
        await a.AnalyzeCommand.ExecuteAsync(null);
        await b.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal("3", LastBatchField(aLog, "Processed"));
        Assert.Equal("3", LastBatchField(bLog, "Processed"));
        Assert.Equal("True", LastBatchField(bLog, "Auto"));
        foreach (var key in new[] { "CorpusId", "FieldsId", "GeometryId" })
        {
            var value = LastBatchField(aLog, key);
            Assert.NotEqual("NA", value);
            Assert.Equal(value, LastBatchField(bLog, key));
        }
        Assert.Equal(original, inputs.Select(RenameService.Hash));
        Assert.False(b.Busy);
        Assert.Contains("Авто", b.Message);
    }

    [Fact]
    public async Task AutoModeReusesStoredLimitWithoutAnotherTrial()
    {
        var settings = Path.Combine(folder, "cached-auto.json");
        var path = AutoPdfCache.PathFor(settings);
        var log = new DiagnosticLog(Path.Combine(folder, "cached-auto-logs"));
        var model = new MainViewModel(settings, log) { PdfWorkerLimit = 0, OcrEnabled = false, AutoWorkerResources=()=>new(8,8) };
        model.Rows.Add(new(Pdf(NumberedSheet("ABCD.123456.010", 1))));
        model.Rows.Add(new(Pdf(NumberedSheet("ABCD.123456.011", 2))));
        var profile = AutoPdfCache.MakeProfile(new(8,8),new(false,"rus"),false,
            model.Rows.Select(r=>new FileInfo(r.Source).Length).ToArray())!;
        Assert.True(AutoPdfCache.Save(path, profile, new(1,AutoPdfDecision.Preferred)));
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Contains("сохранённый режим", model.Message);
        Assert.Equal("1", LastBatchField(log, "WorkerLimit"));
        Assert.Equal("2", LastBatchField(log, "Processed"));
        var lines = File.ReadAllLines(log.FilePath);
        Assert.Contains(lines, line => line.Contains("CacheHit=True"));
        Assert.DoesNotContain(lines, line => line.Contains("CacheSaved=") || line.Contains("WindowWorkers="));
    }

    private static string LastBatchField(DiagnosticLog log, string name)
    {
        var line = File.ReadLines(log.FilePath).Last(line => line.Contains("\"BatchLoad\""));
        using var entry = System.Text.Json.JsonDocument.Parse(line);
        var fields = entry.RootElement.GetProperty("Message").GetString()!.Split("; ");
        return Assert.Single(fields, s => s.StartsWith(name + "=", StringComparison.Ordinal))[(name.Length + 1)..];
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(8, false)]
    [InlineData(16, false)]
    [InlineData(16, true)]
    public async Task HighWorkerCommandsReportActualOverlapAndBoundReadsUntilOrderedPublication(int limit, bool cancel)
    {
        var log = new DiagnosticLog(Path.Combine(folder, "logs"));
        var timeout = TimeSpan.FromSeconds(45);
        var firstWave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        var starts = 0;
        var model = new MainViewModel(Path.Combine(folder, "batch-limit.json"), log)
        {
            PdfWorkerLimit = limit, OcrEnabled = false, AutoPrepareScans = limit == 16,
            ReadForBatch = (path, _, stop) =>
            {
                if (Interlocked.Increment(ref starts) == limit) firstWave.TrySetResult();
                if (!release.Wait(timeout, stop)) throw new TimeoutException();
                return new RecognitionResult(RecognitionStatus.Missing, 1, [], "test read")
                    { SourceHash = RenameService.Hash(path) };
            }
        };
        var inputs = Enumerable.Range(0, limit + 2).Select(i => Pdf(NumberedSheet($"ABCD.123456.{i:000}", 1))).ToArray();
        foreach (var path in inputs) model.Rows.Add(new(path));
        var run = model.AnalyzeCommand.ExecuteAsync(null);
        try
        {
            await firstWave.Task.WaitAsync(timeout);
            Assert.Equal(limit, Volatile.Read(ref starts));
            Assert.Contains($"В работе: {limit}/{limit}", model.BatchModeStatus);
            Assert.Equal(0d, model.Progress);
            if (cancel) model.CancelCommand.Execute(null);
        }
        finally { release.Set(); }
        await run.WaitAsync(timeout);
        Assert.False(model.Busy);
        Assert.Contains($"Прошлый пик: {limit}/{limit}", model.BatchModeStatus);
        Assert.Equal(cancel ? limit : inputs.Length, starts);
        Assert.Equal(cancel ? 0d : 100d, model.Progress);
        Assert.Equal(inputs, model.Rows.Select(row => row.Source));
        Assert.All(model.Rows, row => Assert.Equal(cancel ? null : RenameService.Hash(row.Source), row.SourceHash));
        var loadLine = Assert.Single(File.ReadLines(log.FilePath), line => line.Contains("\"BatchLoad\""));
        Assert.Contains($"WorkerLimit={limit}; PeakWorkers={limit};", loadLine);
        Assert.Contains(cancel ? "Outcome=Cancelled" : "Outcome=Completed", loadLine);
        Assert.Equal(cancel ? "0" : inputs.Length.ToString(), LastBatchField(log, "Processed"));
        Assert.Equal("0", LastBatchField(log, "Preserved"));
        Assert.Equal((limit == 16).ToString(), LastBatchField(log, "AutoPrepare"));
        if (cancel) Assert.Equal("NA", LastBatchField(log, "FieldsId"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoPdfCommandOverlapsPreviouslyExaminedRowsWithPreparationAndRetainsConfirmedRows(bool cancel)
    {
        var held = Pdf(NumberedSheet("ABCD.123456.010", 1));
        var paths = new[] { Pdf(ReducedDrawing(297, 420, false)), Pdf(ReducedDrawing(420, 297, false)) };
        var analyzer = new DrawingAnalyzer();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        var count = 0;
        var model = new MainViewModel(Path.Combine(folder, "batch-live.json"))
        {
            AutoPrepareScans = true, OcrEnabled = false, ParallelPdfAnalysis = true,
            ReadForBatch = (path, options, token) =>
            {
                Assert.Contains(path, paths); // Unchanged confirmed row with cached alignments is skipped.
                if (Interlocked.Increment(ref count) == 2) entered.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(15), token)) throw new TimeoutException();
                return analyzer.Analyze(path, options, token);
            }
        };
        var retained = new DocumentRow(held) { Designation = "MANUAL.001", DocumentName = "Ручной ввод" };
        retained.Confirm(RenameService.Hash(held));
        retained.SetAvailableAlignments(new Dictionary<int, PageAlignment>());
        model.Rows.Add(retained);
        var hashes = paths.Select(RenameService.Hash).ToArray();
        foreach (var path in paths)
        {
            var row = new DocumentRow(path);
            row.Apply(analyzer.Analyze(path, new(OcrEnabled: false), default));
            row.Confirmed = false;
            row.DocumentName = "На проверку";
            model.Rows.Add(row);
        }
        var run = model.AnalyzeCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Contains("В работе: 2/2", model.BatchModeStatus);
            Assert.True(model.Busy);
            if (cancel) model.CancelCommand.Execute(null);
        }
        finally { release.Set(); }
        await run.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(model.Busy);
        Assert.Contains("Ожидание", model.BatchModeStatus);
        Assert.Equal(("MANUAL.001", "Ручной ввод", true), (retained.Designation, retained.DocumentName, retained.Confirmed));
        Assert.Equal(hashes, paths.Select(RenameService.Hash));
        Assert.All(model.Rows.Skip(1), row =>
        {
            if (cancel) Assert.Equal("На проверку", row.DocumentName);
            else { Assert.Equal("А3", Assert.Single(row.PendingPageCrops).Value.Format); Assert.False(row.Confirmed); }
        });
        if (!cancel) Assert.Contains("пик: 2", model.Message);
    }

    [Fact]
    public async Task ChangedConfirmedDocumentDropsOldFieldsAndPreparedCropsBeforeUiCommit()
    {
        var first = Pdf(ReducedDrawing(297, 420, false));
        var second = Pdf(ReducedDrawing(420, 297, false));
        var analyzer = new DrawingAnalyzer();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        var model = new MainViewModel(Path.Combine(folder, "batch-stale.json"))
        {
            AutoPrepareScans = true, OcrEnabled = false, ParallelPdfAnalysis = true,
            ReadForBatch = (path, options, token) =>
            {
                if (path == first)
                {
                    firstEntered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(15), token)) throw new TimeoutException();
                }
                var result = analyzer.Analyze(path, options, token);
                if (path == second) read.TrySetResult();
                return result;
            }
        };
        var manual = new DocumentRow(second) { Designation = "MANUAL.002", DocumentName = "Ручной ввод" };
        manual.Confirm(RenameService.Hash(second)); // No cached layout: still examined, with confirmation protection.
        model.Rows.Add(new(first));
        model.Rows.Add(manual);
        var run = model.AnalyzeCommand.ExecuteAsync(null);
        try
        {
            await Task.WhenAll(read.Task, firstEntered.Task).WaitAsync(TimeSpan.FromSeconds(15));
            // First read is blocked. Wait for the second's read + crop preflight to exit and queue for ordered publication.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!model.BatchModeStatus.Contains("В работе: 1/2")) await Task.Delay(10, timeout.Token);
            File.WriteAllText(second, "changed before publication");
        }
        finally { release.Set(); }
        await run.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(manual.Confirmed);
        Assert.Empty(manual.Designation);
        Assert.Empty(manual.DocumentName);
        Assert.Null(manual.SourceHash);
        Assert.Empty(manual.PendingPageCrops);
        Assert.Contains("изменился", manual.Diagnostic);
    }

    [Fact]
    public async Task ScannerWaitsForTheWriterAndRequiresOperatorConfirmation()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(folder, "scanner")).FullName;
        var path = Path.Combine(inbox, "incoming.pdf");
        var bytes = File.ReadAllBytes(Pdf(Sheet(595, 842, 0)));
        var model = new MainViewModel(Path.Combine(folder, "settings.json"));
        model.SetScannerFolder(inbox);
        using (var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
        {
            writer.Write(bytes[..32]);
            writer.Flush();
            await model.CheckScannerFolderAsync(() => true);
            Assert.Empty(model.Rows);

            model.ScannerWatchEnabled = true;
            model.ScannerCreatedAfter = DateTimeOffset.MinValue;
            await model.CheckScannerFolderAsync(() => true);
            await model.CheckScannerFolderAsync(() => true);
            Assert.Empty(model.Rows);
            writer.Write(bytes[32..]);
        }

        await model.CheckScannerFolderAsync(() => true);
        Assert.Empty(model.Rows);
        await model.CheckScannerFolderAsync(() => true);
        var row = Assert.Single(model.Rows);
        Assert.Equal("ABCD.123456.001", row.Designation);
        Assert.Equal("MAIN HOUSING", row.DocumentName);
        Assert.Equal("Проверить", row.Status);
        Assert.False(row.Confirmed);
        await model.ConfirmAsync(row);
        Assert.True(row.Confirmed);
    }

    [Fact]
    public async Task ScannerProcessesArrivalsAfterReenablingAndRespectsRemoval()
    {
        var model = new MainViewModel(Path.Combine(folder, "settings.json"));
        model.SetScannerFolder(folder);
        var path = Path.Combine(folder, "new.pdf");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "scan-form1.pdf"), path);
        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Empty(model.Rows);

        model.ScannerWatchEnabled = true;
        model.ScannerCreatedAfter = DateTimeOffset.MinValue;
        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => false);
        Assert.Empty(model.Rows);
        await model.CheckScannerFolderAsync(() => true);
        var row = Assert.Single(model.Rows);
        Assert.Equal("АБВГ.123456.001", row.Designation);
        Assert.Equal("Проверить", row.Status);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Same(row, Assert.Single(model.Rows));

        model.RemoveDocuments([row]);
        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Empty(model.Rows);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task ScannerRecognizesASecondFileWithTheSameNameAfterRenaming()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(folder, "scanner")).FullName;
        var path = Path.Combine(inbox, "incoming.pdf");
        File.Copy(Pdf(Sheet(595, 842, 0)), path);
        var lastWrite = File.GetLastWriteTimeUtc(path);
        var model = new MainViewModel { ScannerWatchEnabled = true, ScannerCreatedAfter = DateTimeOffset.MinValue,
            Renamer = new(Path.Combine(folder, "history.json")) };
        model.SetScannerFolder(inbox);
        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        var first = Assert.Single(model.Rows);
        Assert.Equal("ABCD.123456.001", first.Designation);
        await model.ConfirmAsync(first);
        await model.MoveAsync([first.Request]);
        Assert.Equal("Переименован", first.Status);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(first.Source));

        File.Copy(Pdf(Sheet(595, 842, 0, "ABCD.123456.002")), path);
        File.SetLastWriteTimeUtc(path, lastWrite);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Single(model.Rows);
        await model.CheckScannerFolderAsync(() => true);
        var second = Assert.Single(model.Rows, row => row.Source == path);
        Assert.Equal("ABCD.123456.002", second.Designation);
        Assert.Equal("Проверить", second.Status);
        Assert.Equal("Переименован", first.Status);
    }

    [Fact]
    public async Task ScannerRetriesQueuedPdfAfterMissingTemplateIsReset()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(folder, "scanner")).FullName;
        File.Copy(Pdf(Sheet(595, 842, 0)), Path.Combine(inbox, "incoming.pdf"));
        var model = new MainViewModel { ScannerWatchEnabled = true, ScannerCreatedAfter = DateTimeOffset.MinValue };
        model.SetScannerFolder(inbox);
        var templates = Path.Combine(folder, "templates.json");
        TitleTemplate.Defaults[0].Save(templates, newFile: true);
        model.SetTemplates(templates);
        File.Delete(templates);

        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        var row = Assert.Single(model.Rows);
        Assert.Equal("В очереди", row.Status);
        Assert.Null(row.Result);
        Assert.Contains("не удалось загрузить выбранный JSON", model.Message, StringComparison.OrdinalIgnoreCase);

        model.SetTemplates(null);
        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Same(row, Assert.Single(model.Rows));
        Assert.Equal("ABCD.123456.001", row.Designation);
        Assert.Equal("Проверить", row.Status);
    }

    [Fact]
    public async Task ScannerRetriesOnlyUnfinishedFilesAfterCancellation()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(folder, "scanner")).FullName;
        var firstPath = Path.Combine(inbox, "a.pdf");
        var secondPath = Path.Combine(inbox, "b.pdf");
        File.Copy(Pdf(Sheet(595, 842, 0)), firstPath);
        File.Copy(Pdf(Sheet(595, 842, 0, "ABCD.123456.002")), secondPath);
        var model = new MainViewModel { ScannerWatchEnabled = true, ScannerCreatedAfter = DateTimeOffset.MinValue };
        model.SetScannerFolder(inbox);
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.Progress) && model.Progress == 50)
                model.CancelCommand.Execute(null);
        };

        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        var first = Assert.Single(model.Rows, row => row.Source == firstPath);
        var completed = Assert.IsType<RecognitionResult>(first.Result);
        var second = Assert.Single(model.Rows, row => row.Source == secondPath);
        Assert.Equal("В очереди", second.Status);
        Assert.Null(second.Result);
        Assert.Contains("Анализ отменён", model.Message);

        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Same(completed, first.Result);
        Assert.Equal("ABCD.123456.002", second.Designation);
        Assert.Equal("Проверить", second.Status);
    }

    [Fact]
    public async Task ScannerSplitsBeforeManualRecognitionAndMergesInStampOrder()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(folder, "scanner")).FullName;
        var source = Path.Combine(inbox, "Пачка.pdf");
        var continuation = ContinuationSheet(595, 842, 0, left: false);
        continuation = continuation with { Content = continuation.Content.Replace("Group A", "ABCD.123456.001") };
        var firstSheet = NumberedSheet("ABCD.123456.001", 1);
        File.Copy(Pdf(continuation, firstSheet, NumberedSheet("ABCD.123456.002", 1)), source);
        var original = RenameService.Hash(source);
        var model = new MainViewModel(Path.Combine(folder, "settings.json"))
        {
            OcrEnabled = false, SplitScanBatches = true, ScannerWatchEnabled = true,
            ScannerCreatedAfter = DateTimeOffset.MinValue
        };
        model.SetScannerFolder(inbox);

        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Equal(new[] { "Пачка_1.pdf", "Пачка_2.pdf", "Пачка_3.pdf" }, model.Rows.Select(row => row.OriginalName));
        Assert.All(model.Rows, row => { Assert.Null(row.Result); Assert.True(File.Exists(row.Source)); });
        Assert.Empty(model.MergeProposals);
        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Equal(3, model.Rows.Count);

        await model.AnalyzeCommand.ExecuteAsync(null);
        var proposal = Assert.Single(model.MergeProposals);
        Assert.Equal(new[] { "Пачка_2.pdf", "Пачка_1.pdf" }, proposal.Ordered.Select(row => row.OriginalName));
        Assert.True(proposal.CanMerge);
        Assert.False(model.Rows[2].InMergeProposal);
        var second = proposal.Ordered[1];
        second.SheetNumberText = "1";
        Assert.False(proposal.CanMerge);
        var result = Path.Combine(inbox, "ABCD.123456.001_MAIN HOUSING.pdf");
        await model.MergeAsync(proposal);
        Assert.False(File.Exists(result));
        second.SheetNumberText = "2";
        await model.MergeAsync(proposal);

        using var merged = UglyToad.PdfPig.PdfDocument.Open(result);
        Assert.Equal(2, merged.NumberOfPages);
        Assert.Contains("HOUSING", merged.GetPage(1).Text);
        Assert.DoesNotContain("HOUSING", merged.GetPage(2).Text);
        Assert.Equal(original, RenameService.Hash(source));
        Assert.All(proposal.Pages, row => Assert.True(File.Exists(row.Source)));
        Assert.Empty(model.MergeProposals);

        var restarted = new MainViewModel(Path.Combine(folder, "settings.json"))
        {
            OcrEnabled = false, SplitScanBatches = true, ScannerWatchEnabled = true,
            ScannerCreatedAfter = DateTimeOffset.MinValue
        };
        restarted.SetScannerFolder(inbox);
        await restarted.CheckScannerFolderAsync(() => true);
        await restarted.CheckScannerFolderAsync(() => true);
        Assert.Equal(new[] { "Пачка_1.pdf", "Пачка_2.pdf", "Пачка_3.pdf" }, restarted.Rows.Select(row => row.OriginalName));
        Assert.Empty(restarted.MergeProposals);
        Assert.Equal(5, Directory.GetFiles(inbox, "*.pdf").Length);
    }

    [Fact]
    public async Task ScannerIdentifiesSheetNumbersOnRasterScans()
    {
        var batch = Path.Combine(folder, "raster.pdf");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "scan-numbered-batch.pdf"), batch);
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { SplitScanBatches = true };
        await model.AddDocumentsAsync([batch]);
        Assert.Empty(model.MergeProposals);
        await model.AnalyzeCommand.ExecuteAsync(null);
        var proposal = Assert.Single(model.MergeProposals);
        Assert.Equal(new int?[] { 2, 1 }, proposal.Pages.Select(row => row.SheetNumber));
        Assert.True(proposal.CanMerge);
        Assert.Equal(new[] { "raster_2.pdf", "raster_1.pdf" }, proposal.Ordered.Select(row => row.OriginalName));
    }

    [Fact]
    public async Task ManualSplitWorksWithAutomaticSplittingOffAndKeepsTheSource()
    {
        var model = new MainViewModel(Path.Combine(folder, "settings.json"));
        var path = Pdf(NumberedSheet("ABCD.123456.001", 1), NumberedSheet("ABCD.123456.001", 2));
        var hash = RenameService.Hash(path);
        await model.AddDocumentsAsync([path]);
        var original = Assert.Single(model.Rows);
        original.Included = false;

        await model.SplitDocumentAsync(original);

        Assert.Equal(new[] { "1", "2" }, model.Rows.Select(row => Path.GetFileNameWithoutExtension(row.Source).Split('_')[^1]));
        Assert.All(model.Rows, row => { Assert.False(row.Included); Assert.True(File.Exists(row.Source)); });
        Assert.Equal(hash, RenameService.Hash(path));
        var single = model.Rows[0];
        await model.SplitDocumentAsync(single);
        Assert.Contains(single, model.Rows);
        Assert.Contains("одна страница", model.Message);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExplicitlyAddingAnAlreadySplitPdfOpensTheOriginal(bool hasReceipt, bool withFolder)
    {
        var source = Pdf(NumberedSheet("ABCD.123456.001", 1), NumberedSheet("ABCD.123456.001", 2));
        var settings = Path.Combine(folder, "settings.json");
        if (hasReceipt)
            await new MainViewModel(settings) { SplitScanBatches = true }.AddDocumentsAsync([source]);
        else
            PdfRenderer.SplitPages(source);
        var hashes = Directory.GetFiles(folder, "*.pdf").ToDictionary(path => path, RenameService.Hash);
        var model = new MainViewModel(settings) { SplitScanBatches = true };

        await model.AddDocumentsAsync([source], withFolder ? [folder] : []);
        await model.RefreshDocumentsAsync();

        Assert.Single(model.Rows, row => row.Source == source);
        using var input = File.OpenRead(source);
        Assert.Equal(2, new PdfRenderer().CountPages(input, default));
        Assert.All(hashes, file => Assert.Equal(file.Value, RenameService.Hash(file.Key)));
    }

    [Fact]
    public async Task RemovingGroupHeaderRemovesEverySheetOnlyFromTheQueue()
    {
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { OcrEnabled = false, SplitScanBatches = true };
        var first = Pdf(NumberedSheet("ABCD.123456.001", 1));
        var second = Pdf(NumberedSheet("ABCD.123456.001", 2));
        var third = Pdf(NumberedSheet("ABCD.123456.002", 1));
        await model.AddDocumentsAsync([first, second, third]);
        await model.AnalyzeCommand.ExecuteAsync(null);
        var group = Assert.Single(model.MergeProposals);
        var header = new DocumentRow(group.Label) { MergeProposal = group };
        model.RemoveDocuments([header, group.Pages[0]]);

        Assert.Equal(third, Assert.Single(model.Rows).Source);
        Assert.Empty(model.MergeProposals);
        Assert.True(File.Exists(first) && File.Exists(second));
    }

    [Fact]
    public async Task BatchConfirmationUsesChecksAndAnalysisReportsElapsedTime()
    {
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { OcrEnabled = false };
        await model.AddDocumentsAsync([Pdf(NumberedSheet("ABCD.123456.001", 1)), Pdf(NumberedSheet("ABCD.123456.002", 1))]);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Matches(@"Распознано: 2 · Потраченное время \d{2,}:\d{2}", model.Message);
        Assert.Equal("62:03", MainViewModel.FormatAnalysisTime(new TimeSpan(1, 2, 3)));
        foreach (var row in model.Rows) row.DocumentName = "NEW NAME";
        model.Rows[1].Included = false;
        model.Selected = model.Rows[1];

        await model.ConfirmIncludedAsync();

        Assert.True(model.Rows[0].Confirmed);
        Assert.False(model.Rows[1].Confirmed);
    }

    [Fact]
    public async Task AttachAndDetachKeepOriginalRecognitionAndMergeInTheTargetFolder()
    {
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { OcrEnabled = false, SplitScanBatches = true };
        var first = Pdf(NumberedSheet("ABCD.123456.001", 1));
        var second = Pdf(NumberedSheet("ABCD.123456.001", 2));
        var otherFolder = Directory.CreateDirectory(Path.Combine(folder, "different-folder"));
        var third = Path.Combine(otherFolder.FullName, "лист.pdf");
        File.Copy(Pdf(NumberedSheet("ABCD.123456.999", 3)), third);
        await model.AddDocumentsAsync([first, second, third]);
        await model.AnalyzeCommand.ExecuteAsync(null);
        var page = Assert.Single(model.Rows, row => row.Source == third);
        Assert.False(page.InMergeProposal);
        var original = Assert.Single(model.MergeProposals);
        await model.AttachMergePagesAsync(original, [page]);
        Assert.True(page.ManuallyAssigned);
        Assert.Equal("ABCD.123456.999", page.Designation);
        Assert.Equal(new[] { first, second, third }, Assert.Single(model.MergeProposals).Ordered.Select(row => row.Source));

        model.DetachMergePage(page);
        Assert.False(page.InMergeProposal);
        Assert.False(page.ManuallyAssigned);
        await model.AttachMergePagesAsync(Assert.Single(model.MergeProposals), [page]);
        await model.MergeAsync(Assert.Single(model.MergeProposals));

        var output = Path.Combine(folder, "ABCD.123456.001_MAIN HOUSING.pdf");
        using var result = UglyToad.PdfPig.PdfDocument.Open(output);
        Assert.Equal(3, result.NumberOfPages);
        Assert.True(File.Exists(third));
        Assert.Empty(model.MergeProposals);
    }

    [Fact]
    public async Task AGroupDropRejectsAllItemsIfOneIsNotASinglePage()
    {
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { OcrEnabled = false, SplitScanBatches = true };
        Page First(int number) => NumberedSheet("ABCD.123456.001", number);
        await model.AddDocumentsAsync([Pdf(First(1)), Pdf(First(2))]);
        await model.AnalyzeCommand.ExecuteAsync(null);
        var proposal = Assert.Single(model.MergeProposals);
        var single = new DocumentRow(Pdf(First(3)));
        var multiple = new DocumentRow(Pdf(First(3), First(4)));
        model.Rows.Add(single);
        model.Rows.Add(multiple);

        await model.AttachMergePagesAsync(proposal, [single, multiple]);

        Assert.Same(proposal, Assert.Single(model.MergeProposals));
        Assert.False(single.ManuallyAssigned);
        Assert.False(multiple.ManuallyAssigned);
        Assert.Contains("несколько страниц", model.Message);
    }

    [Fact]
    public void RasterNameCropKeepsAThinConnectedDescender()
    {
        const int width = 1650, height = 2340;
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, byte.MaxValue);
        Ink(158, 1868, 1612, 1872);
        Ink(158, 2297, 1612, 2301);
        Ink(158, 1868, 162, 2301);
        Ink(1608, 1868, 1612, 2301);
        Ink(668, 1868, 672, 2301);
        Ink(668, 1986, 1612, 1990);
        Ink(1218, 1986, 1222, 2301);
        Ink(1218, 2143, 1612, 2147);
        Ink(668, 2182, 1222, 2186);
        Ink(780, 1900, 1100, 1940);
        Ink(738, 2010, 774, 2050);
        Ink(805, 2010, 835, 2050);
        Ink(805, 2049, 811, 2060);
        Ink(960, 2061, 966, 2072);

        var scan = new Raster(width, height, pixels);
        var stamp = Assert.Single(ScanTitleLocator.Find(scan, 595, 842, [TitleTemplate.Defaults[0]], _ => scan, default),
            stamp => stamp.Turn == 0);
        Assert.NotNull(stamp.NameWithDescenders);
        Assert.True(stamp.Regions.Name.Bottom * height < 2060);
        Assert.InRange(stamp.NameWithDescenders.Value.Bottom * height, 2060, 2071);

        void Ink(int left, int top, int right, int bottom)
        {
            for (var y = top; y < bottom; y++)
                for (var x = left; x < right; x++) pixels.AsSpan(4 * (y * width + x), 3).Clear();
        }
    }

    [Theory]
    [InlineData("Певеход", "Переход", true)]
    [InlineData("Ось поиводная", "Ось приводная", true)]
    [InlineData("Переход", "с Переход", false)]
    [InlineData("Переход Сборочный чертеж", "Переход Сборочный черте", false)]
    [InlineData("Опора", "Опова", false)]
    public void ExtraPixelsCanRestoreRWithoutAcceptingOtherChanges(string initial, string extended, bool expected) =>
        Assert.Equal(expected, DrawingAnalyzer.RestoresCyrillicR(initial, extended));

    [Fact]
    public async Task ScannerUsesCreationTimeAndUpdatesCutoffWhenReenabled()
    {
        var input = Pdf(Sheet(595, 842, 0));
        var inbox = Directory.CreateDirectory(Path.Combine(folder, "scanner")).FullName;
        var oldFile = Path.Combine(inbox, "old.pdf");
        var newFile = Path.Combine(inbox, "new.pdf");
        var model = new MainViewModel { OcrEnabled = false, SplitScanBatches = true };
        model.SetScannerFolder(inbox);
        var before = DateTimeOffset.Now;
        model.ScannerWatchEnabled = true;
        Assert.InRange(model.ScannerCreatedAfter!.Value, before, DateTimeOffset.Now);
        var old = DateTimeOffset.Now.AddDays(-2);
        File.Copy(input, oldFile);
        File.SetCreationTimeUtc(oldFile, old.UtcDateTime);
        File.Copy(input, newFile);
        File.SetLastWriteTimeUtc(newFile, old.UtcDateTime);
        File.SetCreationTimeUtc(newFile, model.ScannerCreatedAfter.Value.AddMinutes(1).UtcDateTime);

        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Equal(newFile, Assert.Single(model.Rows).Source);
        model.ScannerCreatedAfter = old.AddMinutes(-1);
        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Contains(model.Rows, row => row.Source == oldFile);

        model.ScannerWatchEnabled = false;
        model.ScannerWatchEnabled = true;
        Assert.True(model.ScannerCreatedAfter > old);
    }

    [Fact]
    public void SplittingWithANameCollisionPreservesEveryExistingFile()
    {
        var source = Pdf(NumberedSheet("ABCD.123456.001", 1), NumberedSheet("ABCD.123456.001", 2));
        var first = Path.ChangeExtension(source, null) + "_1.pdf";
        var collision = Path.ChangeExtension(source, null) + "_2.pdf";
        var original = RenameService.Hash(source);
        File.WriteAllText(collision, "existing file");

        Assert.Throws<IOException>(() => PdfRenderer.SplitPages(source));
        Assert.False(File.Exists(first));
        Assert.Equal("existing file", File.ReadAllText(collision));
        Assert.Equal(original, RenameService.Hash(source));
    }

    private static Page NumberedSheet(string designation, int number)
    {
        var sheet = Sheet(595, 842, 0, designation);
        return sheet with { Content = sheet.Content + $"\nBT /F1 8 Tf 455 62 Td ({number}) Tj ET\n" };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeparatePagesMergeWithoutBatchSplittingAndKeepAnAlreadyRenamedFirstPage(bool figureDash)
    {
        const string designation = "ABCD-123456.001";
        using var renamer = new RenameService(Path.Combine(folder, "merge-history.json"));
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { OcrEnabled = false, Renamer = renamer };
        var first = Pdf(NumberedSheet(designation, 1));
        await model.AddDocumentsAsync([first]);
        await model.AnalyzeCommand.ExecuteAsync(null);
        var firstRow = Assert.Single(model.Rows);
        await model.MoveAsync([firstRow.Request]);
        var firstHash = RenameService.Hash(firstRow.Source);
        var firstPath = firstRow.Source;
        Assert.False(firstRow.Included);

        var continuation = ContinuationSheet(595, 842, 0, left: false);
        continuation = continuation with { Content = continuation.Content.Replace("Group A", designation) };
        var second = Pdf(continuation);
        var third = Pdf(continuation with { Content = continuation.Content.Replace("(2) Tj", "(3) Tj") });
        await model.AddDocumentsAsync([second, third]);
        await model.AnalyzeCommand.ExecuteAsync(null);
        if (figureDash)
        {
            foreach (var row in model.Rows.Where(row => row != firstRow)) row.Designation = row.Designation.Replace('-', '‒');
            model.RefreshMergeProposals();
        }
        Assert.False(model.SplitScanBatches);
        var group = Assert.Single(model.MergeProposals);
        Assert.Equal(new int?[] { 1, 2, 3 }, group.Ordered.Select(row => row.SheetNumber));
        Assert.True(group.CanMerge);
        Assert.Same(firstRow, group.NamedSheet);
        Assert.EndsWith("_объединено.pdf", group.FileName);
        model.SplitScanBatches = true;
        model.SplitScanBatches = false;
        Assert.Single(model.MergeProposals);
        await model.ConfirmIncludedAsync();
        Assert.All(group.Pages, row => Assert.True(row.Confirmed));
        Assert.All(group.Ordered.Skip(1), row => Assert.Empty(row.DocumentName));
        var target = Path.Combine(folder, group.FileName!);
        await model.MergeAsync(group);
        using var merged = UglyToad.PdfPig.PdfDocument.Open(target);
        Assert.Equal(3, merged.NumberOfPages);
        Assert.Equal(firstHash, RenameService.Hash(firstPath));
        Assert.True(File.Exists(second));
        Assert.True(File.Exists(third));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManuallyConfirmedPagesBeforeFirstAnalysisKeepTheirFieldsAndFormAGroup(bool numbered)
    {
        const string designation = "ПЭ.ВР-0711.300.00.000";
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { OcrEnabled = false };
        var files = Enumerable.Range(1, 3).Select(number => Pdf(numbered
            ? NumberedSheet("ABCD.123456.001", number) : Sheet(595, 842, 0))).ToArray();
        await model.AddDocumentsAsync(files);
        var names = new[] { "Набор вытяжных коробов", "2", "3" };
        for (var i = 0; i < model.Rows.Count; i++)
        {
            model.Rows[i].Designation = designation;
            model.Rows[i].DocumentName = names[i];
        }
        await model.ConfirmIncludedAsync();
        Assert.All(model.Rows, row => { Assert.True(row.Confirmed); Assert.Null(row.Result); });

        await model.AnalyzeCommand.ExecuteAsync(null);
        await model.AnalyzeCommand.ExecuteAsync(null);

        var group = Assert.Single(model.MergeProposals);
        Assert.Equal(3, group.Pages.Length);
        Assert.Equal(names, model.Rows.Select(row => row.DocumentName));
        Assert.All(model.Rows, row => { Assert.True(row.Confirmed); Assert.Equal(designation, row.Designation); });
        if (numbered) Assert.True(group.CanMerge);
        else
        {
            Assert.False(group.CanMerge);
            Assert.All(model.Rows, row => Assert.Empty(row.SheetNumberText));
            foreach (var row in model.Rows) Assert.Contains(row.OriginalName, group.OrderDiagnostic);
            await model.MergeAsync(group);
            Assert.All(files, file => Assert.True(File.Exists(file)));
            Assert.Equal(3, model.Rows.Count);
            for (var i = 0; i < model.Rows.Count; i++) model.Rows[i].SheetNumberText = (i + 1).ToString();
            model.RefreshMergeProposals();
            group = Assert.Single(model.MergeProposals);
            Assert.True(group.CanMerge);
        }
        var output = Path.Combine(folder, group.FileName!);
        Assert.False(File.Exists(output));
        await model.MergeAsync(group);
        using var merged = File.OpenRead(output);
        Assert.Equal(3, new PdfRenderer().CountPages(merged, default));
    }

    [Fact]
    public async Task CancellingAnalysisGroupsCompletedPagesAndRetryAddsTheRemainingPage()
    {
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { OcrEnabled = false };
        var files = Enumerable.Range(1, 3).Select(number => Pdf(NumberedSheet("ABCD.123456.001", number))).ToArray();
        await model.AddDocumentsAsync(files);
        void CancelAfterTwoPages(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(model.Progress) && model.Rows.Count(row => row.AnalyzedPageCount == 1) == 2)
                model.CancelCommand.Execute(null);
        }
        model.PropertyChanged += CancelAfterTwoPages;
        await model.AnalyzeCommand.ExecuteAsync(null);
        model.PropertyChanged -= CancelAfterTwoPages;

        var completed = model.Rows.Take(2).ToArray();
        Assert.Equal(completed, Assert.Single(model.MergeProposals).Pages);
        Assert.False(model.Rows[2].MergeEligible);

        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal(model.Rows.ToArray(), Assert.Single(model.MergeProposals).Pages);
    }

    [Fact]
    public async Task AutomaticMergeCanBeDeclinedAndThePagesRenamedSeparately()
    {
        using var renamer = new RenameService(Path.Combine(folder, "declined-history.json"));
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { OcrEnabled = false, Renamer = renamer };
        await model.AddDocumentsAsync([Pdf(NumberedSheet("ABCD.123456.001", 1)), Pdf(NumberedSheet("ABCD.123456.001", 2))]);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Single(model.MergeProposals);
        var excluded = model.Rows[1];
        model.DetachMergePage(excluded);
        model.RefreshMergeProposals();
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Empty(model.MergeProposals);
        Assert.All(model.Rows, row => Assert.False(row.InMergeProposal));
        model.Rows[0].DocumentName = "Деталь 1";
        model.Rows[1].DocumentName = "Деталь 2";
        await model.ConfirmIncludedAsync();
        var requests = model.Rows.Select(row => row.Request).ToArray();
        Assert.All(RenameService.Preview(requests), result => Assert.Equal(MoveStatus.Pending, result.Status));
        await model.MoveAsync(requests);
        Assert.All(model.Rows, row => Assert.Equal("Переименован", row.Status));
        Assert.Empty(model.MergeProposals);
        excluded.Designation = "ABCD.123456.002";
        model.RefreshMergeProposals();
        excluded.Designation = model.Rows[0].Designation;
        model.RefreshMergeProposals();
        Assert.Single(model.MergeProposals);
        model.DetachMergePage(excluded);
        File.AppendAllText(excluded.Source, "\n% changed PDF version\n");
        excluded.Included = true;
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Single(model.MergeProposals);
    }

    [Fact]
    public void LaterTitleSheetsAreFoundAndDifferentPairsRequireReview()
    {
        var analyzer = new DrawingAnalyzer();
        var path = Pdf(new(595, 842, 0, ""), Sheet(595, 842, 0));
        Assert.Equal(2, Assert.Single(analyzer.Analyze(path, new(false), default).Candidates).Page);
        path = Pdf(Sheet(595, 842, 0), Sheet(595, 842, 0, "ABCD.123456.002"));
        var ambiguous = analyzer.Analyze(path, new(false), default);
        Assert.Equal(RecognitionStatus.Review, ambiguous.Status);
        Assert.Equal(2, ambiguous.Candidates.Count);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void RecognizedOrientationIsSavedAndUndoRestoresTheOriginalPdf(int rotation)
    {
        var path = Pdf(Sheet(595, 842, rotation));
        var original = File.ReadAllBytes(path);
        var row = new DocumentRow(path);
        row.Apply(new DrawingAnalyzer().Analyze(path, new(OcrEnabled: false), default));
        Assert.True(row.Confirmed);
        var service = new RenameService(Path.Combine(folder, "auto-rotation.json"));
        var renamed = Assert.Single(service.Execute([row.Request]));
        Assert.Equal(MoveStatus.Moved, renamed.Status);
        using (var document = UglyToad.PdfPig.PdfDocument.Open(renamed.Target!))
            Assert.Equal(0, document.GetPage(1).Rotation.Value);
        Assert.Equal(MoveStatus.Undone, Assert.Single(service.Undo()).Status);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SavesSelectedPageRotationsAndUndoesTheOperation(bool chooseFolder, bool copy)
    {
        var source = Pdf(Sheet(595, 842, 90), Sheet(595, 842, 180), Sheet(595, 842, 270));
        var original = File.ReadAllBytes(source);
        var destination = chooseFolder ? Directory.CreateDirectory(Path.Combine(folder, "output")).FullName : null;
        var journal = Path.Combine(folder, "history.json");
        var request = new RenameRequest(source, "A", "COVER")
        {
            PageRotations = new Dictionary<int, int> { [1] = 3, [2] = 1 }
        };

        var service = new RenameService(journal);
        var result = Assert.Single(service.Execute([request], destination: destination,
            removeOriginals: !copy));
        Assert.True(result.Status == (copy ? MoveStatus.Copied : MoveStatus.Moved), result.Message);
        Assert.Equal(copy, File.Exists(source));
        if (copy) Assert.Equal(original, File.ReadAllBytes(source));
        using (var saved = UglyToad.PdfPig.PdfDocument.Open(result.Target!))
        {
            Assert.Equal(new[] { 0, 270, 270 }, saved.GetPages().Select(page => page.Rotation.Value));
            Assert.Contains("MAIN", saved.GetPage(1).Text);
        }

        var rotated = File.ReadAllBytes(result.Target!);
        File.AppendAllText(result.Target!, "\n% Edited after saving");
        Assert.Equal(MoveStatus.Skipped, Assert.Single(service.Undo()).Status);
        Assert.Equal(copy, File.Exists(source));
        File.WriteAllBytes(result.Target!, rotated);

        var undo = Assert.Single(service.Undo());
        Assert.True(undo.Status == (copy ? MoveStatus.CopyRemoved : MoveStatus.Undone), undo.Message);
        if (!copy) Assert.Equal(1, undo.PageRotations![1]);
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.False(File.Exists(result.Target));
    }

    [Fact]
    public void PageEditsSaveACompactScanAndUndoRestoresExactBytes()
    {
        var source = Path.Combine(folder, "original.pdf");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "scan-form1.pdf"), source);
        var original = File.ReadAllBytes(source);
        var service = new RenameService(Path.Combine(folder, "history.json"));
        var request = new RenameRequest(source, "A", "COVER")
        {
            PageAlignments = new Dictionary<int, PageAlignment> { [1] = new(2.5, .98) }
        };

        var result = Assert.Single(service.Execute([request]));
        Assert.Equal(MoveStatus.Moved, result.Status);
        Assert.True(new FileInfo(result.Target!).Length < original.Length * 1.1,
            "Saving a geometric edit must not embed the original PDF revision in the result.");
        Assert.Equal(MoveStatus.Undone, Assert.Single(service.Undo()).Status);
        Assert.Equal(original, File.ReadAllBytes(source));
    }

    [Fact]
    public void InvalidPageRotationLeavesTheSourceInPlace()
    {
        var source = Pdf(Sheet(595, 842, 0));
        var original = File.ReadAllBytes(source);
        var request = new RenameRequest(source, "A", "COVER")
        {
            PageRotations = new Dictionary<int, int> { [1] = 1, [2] = 2 }
        };

        var result = Assert.Single(new RenameService(Path.Combine(folder, "history.json")).Execute([request]));
        Assert.Equal(MoveStatus.Failed, result.Status);
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.False(File.Exists(result.Target));
    }

    [Theory]
    [InlineData("scan-form1.pdf")]
    [InlineData("scan-rotated.pdf")]
    public void ScanUsesOfflineRussianOcrAndRequiresReview(string file)
    {
        var path = Path.Combine(AppContext.BaseDirectory, file);
        var result = new DrawingAnalyzer().Analyze(path, new(), default);
        Assert.True(result.Status == RecognitionStatus.Review, result.Diagnostic);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("OCR", candidate.Method);
        Assert.Equal("АБВГ.123456.001", candidate.Designation);
        Assert.Equal("Корпус основной", candidate.Name, ignoreCase: true);
    }

    [Fact]
    public void CustomScanTemplateTakesPrecedenceOverBuiltInFields()
    {
        var custom = TitleTemplate.Defaults[0] with { Name = "Top line", Title = new(65d / 185, 15d / 55, 70d / 185, 12d / 55) };
        var result = new DrawingAnalyzer().Analyze(Path.Combine(AppContext.BaseDirectory, "scan-form1.pdf"),
            new(Languages: "rus", Templates: [.. TitleTemplate.Defaults, custom]), default);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("Корпус", candidate.Name, ignoreCase: true);
        Assert.False(candidate.Verified);
    }

    [Fact]
    public void ReadsDesignationSeparatorsWithoutFrameStrokes()
    {
        var result = new DrawingAnalyzer().Analyze(Path.Combine(AppContext.BaseDirectory, "scan-nut.pdf"),
            new(Languages: "rus"), default);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("КК ВМ 01.02.03.01.002", candidate.Designation);
        Assert.Equal("Гайка", candidate.Name);
    }

    [Theory]
    [InlineData("scan-assembly.pdf", "Соединитель", 0)]
    [InlineData("scan-specification.pdf", "Соединитель", 0)]
    [InlineData("scan-sideways.pdf", "компрессора", 3)]
    public void ReadsTheBottomStampAndItsOrientation(string file, string name, int turn)
    {
        var result = new DrawingAnalyzer().Analyze(Path.Combine(AppContext.BaseDirectory, file),
            new(Languages: "rus"), default);
        Assert.Equal(RecognitionStatus.Review, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Contains(name, candidate.Name);
        Assert.Equal(turn, candidate.Turn);
        Assert.NotNull(RenameService.FileName(candidate.Designation, candidate.Name));
    }

    [Fact]
    public void ReadsSingleStoreyALettersInAnInclinedScanTitle()
    {
        var result = new DrawingAnalyzer().Analyze(Path.Combine(AppContext.BaseDirectory, "scan-gasket.pdf"),
            new(Languages: "rus"), default);

        Assert.Equal(RecognitionStatus.Review, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Contains("Прокладка", candidate.Name);
        Assert.Equal("КК ВМ 01.02.03.01.001", candidate.Designation);
        Assert.NotNull(RenameService.FileName(candidate.Designation, candidate.Name));
        Assert.Equal("OCR", candidate.Method);
        Assert.False(candidate.Verified);
    }

    [Theory]
    [InlineData("rus")]
    [InlineData("rus+eng")]
    public void FindsAndReadsAnInclinedConnectorScanAutomatically(string languages)
    {
        var result = new DrawingAnalyzer().Analyze(Path.Combine(AppContext.BaseDirectory, "scan-connector.pdf"),
            new(Languages: languages), default);

        Assert.Equal(RecognitionStatus.Review, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("Соединитель", candidate.Name);
        Assert.Equal(0, candidate.Turn);
        Assert.True(candidate.Regions.Designation.IsValid && candidate.Regions.Name.IsValid);
        Assert.False(candidate.Verified);
    }

    [Theory]
    [InlineData("rus")]
    [InlineData("rus+eng")]
    public void ReadsManuallySelectedFieldsInAnInclinedConnectorScan(string languages)
    {
        var regions = new FieldRegions(new(.391, .840, .513, .049), new(.405, .895, .305, .073));
        var candidate = new DrawingAnalyzer().ReadRegions(Path.Combine(AppContext.BaseDirectory, "scan-connector.pdf"),
            1, regions, 0, new(Languages: languages), default);

        Assert.Equal("Соединитель", candidate.Name);
        Assert.Equal("OCR", candidate.Method);
        Assert.False(candidate.Verified);
    }

    [Fact]
    public void TiltedSidewaysScanWithClippedBorderOffersAUsableName()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "scan-skewed.pdf");
        var analyzer = new DrawingAnalyzer();
        Assert.Empty(analyzer.Analyze(path, new(OcrEnabled: false), default).Candidates);
        var result = analyzer.Analyze(path, new(Languages: "rus"), default);

        Assert.Equal(RecognitionStatus.Review, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.False(candidate.Verified);
        Assert.Equal("АБВГ.123456-02", candidate.Designation);
        Assert.Equal("Корпус основной", candidate.Name, ignoreCase: true);
        Assert.NotNull(RenameService.FileName(candidate.Designation, candidate.Name));
        Assert.True(candidate.Regions.Designation.IsValid && candidate.Regions.Name.IsValid);
    }

    [Theory]
    [InlineData(-2.5)]
    [InlineData(0)]
    [InlineData(2.5)]
    public void DeskewFindsTheDrawingFrameDespiteLongLinesInsideIt(double degrees)
    {
        using var input = File.OpenRead(Pdf(TiltedDrawingFrame(degrees)));
        var alignment = Assert.IsType<PageAlignment>(new PdfRenderer().FindPageAlignment(input, 1, null, default));
        Assert.InRange(alignment.Angle, degrees - .15, degrees + .15);
    }

    [Theory]
    [InlineData(-1.2, 0)]
    [InlineData(0, 0)]
    [InlineData(1.2, 90)]
    public void DamagedMainFrameOffersEstimatedAlignmentAndACropForReview(double degrees, int rotation)
    {
        using var input = File.OpenRead(Pdf(DamagedDrawingFrame(degrees) with { Rotation = rotation }));
        var renderer = new PdfRenderer();
        var alignment = Assert.IsType<PageAlignment>(renderer.FindPageAlignment(input, 1, null, default));
        Assert.Equal(degrees != 0, alignment.IsEstimated);
        Assert.InRange(alignment.Angle, degrees - .15, degrees + .15);
        var crop = Assert.IsType<PageCrop>(renderer.FindPageCrop(input, 1, (4 - rotation / 90) & 3, alignment, null, default));
        Assert.True(crop.RequiresReview);
        Assert.Equal(("А4", 297, 210), (crop.Format, crop.WidthMm, crop.HeightMm));
    }

    [Fact]
    public void MainFrameAlignmentDoesNotRequireAFittingPaperFormat()
    {
        using var input = File.OpenRead(Pdf(DamagedDrawingFrame(1.2, 470)));
        var renderer = new PdfRenderer();
        var alignment = Assert.IsType<PageAlignment>(renderer.FindPageAlignment(input, 1, null, default));
        Assert.True(alignment.IsEstimated);
        Assert.InRange(alignment.Angle, 1.05, 1.35);
        Assert.Null(renderer.FindPageCrop(input, 1, 0, alignment, null, default));
    }

    [Fact]
    public void EstimatedAlignmentKeepsOcrOnTheOriginalImage()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "scan-recovered-frame.pdf");
        var analyzer = new DrawingAnalyzer();
        var options = new RecognitionOptions(true, "rus") { DetectPageAlignment = true };
        var recovered = analyzer.Analyze(path, options, default);
        Assert.True(recovered.PageAlignments![1].IsEstimated);
        Assert.InRange(recovered.PageAlignments[1].Angle, 1.05, 1.35);
        var original = analyzer.Analyze(path, options with
        {
            SavedPageAlignments = new Dictionary<string, IReadOnlySet<int>> { [recovered.SourceHash!] = new HashSet<int> { 1 } }
        }, default);
        var candidate = Assert.Single(recovered.Candidates);
        Assert.Equal("АБВГ.123456.001", candidate.Designation);
        Assert.Equal("Корпус основной", candidate.Name, ignoreCase: true);
        Assert.Equal(original.Candidates, recovered.Candidates);
    }

    [Fact]
    public async Task RecoveredCropIsOnlyAppliedAfterOperatorConfirmation()
    {
        var path = Pdf(DamagedDrawingFrame(1.2));
        var hash = RenameService.Hash(path);
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { AutoPrepareScans = true, OcrEnabled = false };
        var row = new DocumentRow(path);
        model.Rows.Add(row);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(row.PendingPageCrops).Value.RequiresReview);
        Assert.Null(row.PageAlignments[1].Crop);
        Assert.False(row.Confirmed);
        Assert.Contains("Восстановленные рамки: 1", row.Diagnostic);
        row.Designation = "ABCD.123456.001";
        await model.ConfirmAsync(row);
        Assert.True(row.Confirmed);
        Assert.Empty(row.PendingPageCrops);
        Assert.True(row.PageAlignments[1].Crop!.RequiresReview);
        Assert.Equal(hash, RenameService.Hash(path));
    }

    private static Page DamagedDrawingFrame(double degrees, double height = 534)
    {
        FormattableString content = $"""
            q 1 0 0 1 421 297.5 cm
            {Math.Cos(degrees * Math.PI / 180):0.000000} {Math.Sin(degrees * Math.PI / 180):0.000000} {-Math.Sin(degrees * Math.PI / 180):0.000000} {Math.Cos(degrees * Math.PI / 180):0.000000} -421 -297.5 cm
            1.4 w 9 12 814 {height + 30} re S
            1.4 w 24 27 784 {height} re S
            1 g 18 20 30 20 re f 18 {height + 16} 30 30 re f Q
            """;
        return new(842, 595, 0, FormattableString.Invariant(content));
    }

    private static Page TiltedDrawingFrame(double degrees, int rotation = 0)
    {
        FormattableString transform = $"""
            q 1 0 0 1 297.5 421 cm
            q {Math.Cos(degrees * Math.PI / 180):0.000000} {Math.Sin(degrees * Math.PI / 180):0.000000} {-Math.Sin(degrees * Math.PI / 180):0.000000} {Math.Cos(degrees * Math.PI / 180):0.000000} 0 0 cm
            1 w -240.81 -406.83 524.41 813.65 re S Q Q
            1 w 130 350 m 465 350 l S 310 170 m 310 660 l S
            """;
        return new Page(595, 842, rotation, FormattableString.Invariant(transform));
    }

    [Fact]
    public void DeskewDoesNotUseTheStampWhenTheMainFrameIsMissing()
    {
        using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "scan-skewed.pdf"));
        Assert.Null(new PdfRenderer().FindPageAlignment(input, 1, null, default));
    }

    [Theory]
    [InlineData(-2.5)]
    [InlineData(2.5)]
    public void DeskewIgnoresAStrongerOuterFrameAtAnotherAngle(double degrees)
    {
        var sheet = TiltedDrawingFrame(degrees);
        var source = Pdf(sheet with { Content = sheet.Content + "\n3 w 1 1 593 840 re S" });
        using var input = File.OpenRead(source);
        var alignment = Assert.IsType<PageAlignment>(new PdfRenderer().FindPageAlignment(input, 1, null, default));
        Assert.InRange(alignment.Angle, degrees - .15, degrees + .15);
    }

    [Fact]
    public void DeskewRejectsAnOuterPaperOutlineWithoutTheMainFrame()
    {
        using var input = File.OpenRead(Pdf(new Page(595, 842, 0, "2 w 5 5 585 832 re S")));
        Assert.Null(new PdfRenderer().FindPageAlignment(input, 1, null, default));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task RecognitionLevelsTheMainFrameBeforeReadingAndStagesCropAfterward(int turn)
    {
        var path = Path.Combine(folder, "tilted.pdf");
        using (var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "scan-framed-skewed.pdf")))
        using (var output = File.Create(path))
            PdfRenderer.SavePageEdits(input, output, new Dictionary<int, int> { [1] = turn }, null);
        var hash = RenameService.Hash(path);
        var analyzer = new DrawingAnalyzer();
        var result = analyzer.Analyze(path, new(true, "rus") { DetectPageAlignment = true }, default);
        var candidate = Assert.Single(result.Candidates);
        Assert.InRange(result.PageAlignments![1].Angle, 2.3, 2.7);
        Assert.Equal("АБВГ.123456.001", candidate.Designation);
        Assert.Equal("Корпус основной", candidate.Name, ignoreCase: true);
        Assert.True(candidate.Regions.Designation.IsValid && candidate.Regions.Name.IsValid);
        Assert.True(candidate.Regions.TitleBlock?.IsValid);

        using var renamer = new RenameService(Path.Combine(folder, "history.json"));
        var model = new MainViewModel(Path.Combine(folder, "settings.json"))
            { Renamer = renamer, AutoPrepareScans = true, Languages = "rus" };
        var row = new DocumentRow(path);
        model.Rows.Add(row);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.False(row.Confirmed);
        Assert.InRange(row.PageAlignments[1].Angle, 2.3, 2.7);
        Assert.Null(row.PageAlignments[1].Crop);
        Assert.Single(row.PendingPageCrops);
        await model.ConfirmAsync(row);
        Assert.True(row.Confirmed);
        Assert.NotNull(row.PageAlignments[1].Crop);
        Assert.Empty(row.PendingPageCrops);
        Assert.Equal(hash, RenameService.Hash(path));
        var saved = Assert.Single(renamer.Execute([row.Request]));
        Assert.Equal(MoveStatus.Moved, saved.Status);
        using (var input = File.OpenRead(saved.Target!))
            Assert.Equal(PageAlignment.Original, new PdfRenderer().FindPageAlignment(input, 1, null, default));
        Assert.Equal(MoveStatus.Undone, Assert.Single(renamer.Undo()).Status);
        Assert.Equal(hash, RenameService.Hash(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecognitionRequiresFrameReviewOnlyWhenScanPreparationIsEnabled(bool prepare)
    {
        var path = Pdf(Sheet(595, 842, 0));
        var result = new DrawingAnalyzer().Analyze(path, new(false) { DetectPageAlignment = true }, default);
        Assert.Equal(RecognitionStatus.Ready, result.Status);
        Assert.Single(result.Candidates);
        Assert.Empty(result.PageAlignments!);
        Assert.Contains("Основная рамка", result.Diagnostic);

        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { AutoPrepareScans = prepare, OcrEnabled = false };
        var row = new DocumentRow(path);
        model.Rows.Add(row);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal(prepare ? "Проверить" : "Готово", row.Status);
        Assert.Equal(!prepare, row.Confirmed);
        Assert.Empty(row.PageAlignments);
        Assert.Empty(row.PendingPageCrops);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" 35 15 m 35 820 l S")]
    public void DeskewRequiresAgreementBetweenFrameLines(string otherLine)
    {
        using var input = File.OpenRead(Pdf(new Page(595, 842, 0, "1 w 35 47 m 547 65 l S" + otherLine)));
        Assert.Null(new PdfRenderer().FindPageAlignment(input, 1, null, default));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(90, false)]
    [InlineData(0, true)]
    public void RenameSavesAlignmentAndUndoRestoresUnmodifiedPdf(int rotation, bool sameName)
    {
        var renderer = new PdfRenderer();
        var source = Pdf(TiltedDrawingFrame(2.5, rotation), Sheet(842, 595, 0));
        if (sameName)
        {
            var named = Path.Combine(folder, "ABCD.123456.001_Рама.pdf");
            File.Move(source, named);
            source = named;
        }
        var destination = Path.Combine(folder, "ABCD.123456.001_Рама.pdf");
        var original = File.ReadAllBytes(source);
        var hash = RenameService.Hash(source);
        var otherPage = renderer.Render(source, 2, Area.Full, 640, default);
        PageAlignment alignment;
        (double Width, double Height) originalSize;
        using (var input = File.OpenRead(source))
        {
            alignment = Assert.IsType<PageAlignment>(renderer.FindPageAlignment(input, 1, null, default));
            originalSize = renderer.PageSize(input, 1, default);
        }
        Assert.InRange(alignment.Angle, 2.35, 2.65);

        var service = new RenameService(Path.Combine(folder, "history.json"));
        var request = new RenameRequest(source, "ABCD.123456.001", "Рама")
            { ExpectedHash = hash, PageAlignments = new Dictionary<int, PageAlignment> { [1] = alignment } };
        var moved = Assert.Single(service.Execute([request]));
        Assert.True(moved.Status == MoveStatus.Moved, moved.Message);
        Assert.Equal(sameName, File.Exists(source));
        using (var output = File.OpenRead(destination))
        {
            Assert.Equal(2, renderer.CountPages(output, default));
            Assert.Equal(originalSize, renderer.PageSize(output, 1, default));
            Assert.Equal(PageAlignment.Original, renderer.FindPageAlignment(output, 1, null, default));
        }
        Assert.Equal(otherPage.Pixels, renderer.Render(destination, 2, Area.Full, 640, default).Pixels);
        var recorded = service.SavedPageAlignments();
        Assert.Equal(new[] { 1 }, recorded[RenameService.Hash(destination)]);
        Assert.False(recorded.ContainsKey(hash));
        var reviewed = new DrawingAnalyzer().Analyze(destination,
            new(false) { DetectPageAlignment = true, SavedPageAlignments = recorded }, default);
        Assert.Equal(PageAlignment.Original, reviewed.PageAlignments![1]);
        Assert.Equal(MoveStatus.Undone, Assert.Single(service.Undo()).Status);
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.Equal(sameName, File.Exists(destination));
    }

    [Fact]
    public void SavingAlignmentSkipsAnExternalReplacementAfterRecordingIntent()
    {
        var source = NamedAlignmentSource();
        var original = File.ReadAllBytes(source);
        var replacement = Pdf(TiltedDrawingFrame(-2));
        var external = File.ReadAllBytes(replacement);
        var backup = Path.Combine(folder, "backup.pdf");
        var service = new RenameService(Path.Combine(folder, "history.json"), (temporary, journal) =>
        {
            if (!File.Exists(journal))
            {
                File.Move(source, backup);
                File.Move(replacement, source);
            }
            File.Move(temporary, journal, overwrite: true);
        });

        var result = Assert.Single(service.Execute([AlignmentRequest(source)]));

        Assert.Equal(MoveStatus.Skipped, result.Status);
        Assert.True(result.SourceChanged);
        Assert.Equal(external, File.ReadAllBytes(source));
        Assert.Equal(original, File.ReadAllBytes(backup));
        Assert.False(service.HasUndoableOperations());
    }

    [Fact]
    public void UndoOfInPlaceAlignmentPreservesAnExternalReplacement()
    {
        var source = NamedAlignmentSource();
        var service = new RenameService(Path.Combine(folder, "history.json"));
        Assert.Equal(MoveStatus.Moved, Assert.Single(service.Execute([AlignmentRequest(source)])).Status);
        var replacement = Pdf(TiltedDrawingFrame(-2));
        var external = File.ReadAllBytes(replacement);
        File.Move(replacement, source, overwrite: true);

        Assert.Equal(MoveStatus.Skipped, Assert.Single(service.Undo()).Status);
        Assert.Equal(external, File.ReadAllBytes(source));
    }

    [Fact]
    public void InPlaceEditHandleBlocksReplacementAfterVerification()
    {
        var source = NamedAlignmentSource();
        var original = File.ReadAllBytes(source);
        var replacement = Pdf(TiltedDrawingFrame(-2));
        var external = File.ReadAllBytes(replacement);
        Assert.True(RenameService.EditVerifiedFile(source, RenameService.Hash(source), _ =>
        {
            var denied = Record.Exception(() => File.Move(replacement, source, overwrite: true));
            Assert.True(denied is IOException or UnauthorizedAccessException);
        }));
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.Equal(external, File.ReadAllBytes(replacement));
    }

    private string NamedAlignmentSource()
    {
        var source = Path.Combine(folder, "ABCD.123456.001_Рама.pdf");
        File.Move(Pdf(TiltedDrawingFrame(2.5)), source);
        return source;
    }

    private static RenameRequest AlignmentRequest(string source) =>
        new(source, "ABCD.123456.001", "Рама")
        {
            ExpectedHash = RenameService.Hash(source),
            PageAlignments = new Dictionary<int, PageAlignment> { [1] = new(2.5, 1) }
        };

    private static Page ReducedDrawing(int paperWidth, int paperHeight, bool topBinding)
    {
        var (width, height) = paperWidth > paperHeight ? (842, 595) : (595, 842);
        var scale = .96 * width / paperWidth;
        var x = (width - paperWidth * scale) / 2;
        var y = (height - paperHeight * scale) / 2;
        var left = topBinding ? 5 : 20;
        var top = topBinding ? 20 : 5;
        return new Page(width, height, 0, FormattableString.Invariant($"""
            1 w {x:F3} {y:F3} {paperWidth * scale:F3} {paperHeight * scale:F3} re S
            {x + left * scale:F3} {y + 5 * scale:F3} {(paperWidth - left - 5) * scale:F3} {(paperHeight - top - 5) * scale:F3} re S
            """));
    }

    [Theory]
    [InlineData(297, 420, false)]
    [InlineData(420, 297, false)]
    [InlineData(420, 297, true)]
    [InlineData(420, 594, false)]
    [InlineData(841, 594, false)]
    [InlineData(841, 1189, false)]
    public void CropInfersReducedDrawingFromFrameMarginsWithoutStamp(int width, int height, bool topBinding)
    {
        using var input = File.OpenRead(Pdf(ReducedDrawing(width, height, topBinding)));
        var crop = Assert.IsType<PageCrop>(new PdfRenderer().FindPageCrop(input, 1, 0,
            PageAlignment.Original, null, default, topBinding));
        Assert.True(crop.FormatInferred);
        Assert.True(crop.RequiresReview);
        Assert.Equal((width, height, topBinding), (crop.WidthMm, crop.HeightMm, crop.Horizontal));
        Assert.InRange(crop.Bounds.X, .018, .022);
        Assert.InRange(crop.Bounds.Y, .017, .023);
        Assert.InRange(crop.Bounds.Right, .978, .982);
        Assert.InRange(crop.Bounds.Bottom, .977, .983);
    }

    [Theory]
    [InlineData(297, 420)]
    [InlineData(420, 297)]
    public async Task ReducedDrawingRequiresReviewBeforeChangingPaperSize(int width, int height)
    {
        var row = new DocumentRow(Pdf(ReducedDrawing(width, height, false)));
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { AutoPrepareScans = true, OcrEnabled = false };
        model.Rows.Add(row);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal("А3", Assert.Single(row.PendingPageCrops).Value.Format);
        Assert.Contains("по рамке", row.Diagnostic, StringComparison.OrdinalIgnoreCase);
        Assert.False(row.PageAlignments.TryGetValue(1, out var edit) && edit.Crop is not null);
        Assert.False(row.Confirmed);
    }

    [Fact]
    public void CropUsesTheInnerDrawingFrameAndReportsMarksOutsidePaper()
    {
        var path = Pdf(new Page(650, 900, 0, """
            2 w 30 24 590 850 re S
            1.4 w 86.19 38.31 519.76 821.38 re S
            0 0 1 rg 13 459 7 7 re f
            """));
        using var input = File.OpenRead(path);
        var crop = Assert.IsType<PageCrop>(new PdfRenderer().FindPageCrop(input, 1, 0, PageAlignment.Original, null, default));
        Assert.Equal(("А4", 210, 297), (crop.Format, crop.WidthMm, crop.HeightMm));
        Assert.False(crop.FormatInferred);
        Assert.InRange(crop.Bounds.X * 650, 27, 33);
        Assert.InRange(crop.Bounds.Y * 900, 23, 29);
        Assert.InRange(crop.Bounds.Width * 650, 587, 593);
        Assert.True(crop.HasOutsideInk);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(270)]
    public void CropDoesNotMixMainFrameSidesWithTheOuterBottomRuleInADenseTable(int rotation)
    {
        var rows = string.Join("\n", Enumerable.Range(0, 15).Select(i =>
            FormattableString.Invariant($"86.19 {70 + 11 * i} m 605.95 {70 + 11 * i} l S")));
        var path = Pdf(new Page(650, 900, rotation, """
            2 w 30 24 590 850 re S
            1.4 w 86.19 38.31 m 86.19 859.69 l 605.95 859.69 l 605.95 38.31 l S
            .7 w .5 G 86.19 38.31 m 605.95 38.31 l S
            0 G 2 w
            """ + "\n" + rows));
        using var input = File.OpenRead(path);
        var crop = Assert.IsType<PageCrop>(new PdfRenderer().FindPageCrop(input, 1, (4 - rotation / 90) & 3,
            PageAlignment.Original, null, default));
        Assert.Equal(("А4", 210, 297), (crop.Format, crop.WidthMm, crop.HeightMm));
        Assert.InRange(crop.Bounds.X * 650, 27, 33);
        Assert.InRange(crop.Bounds.Y * 900, 23, 29);
        Assert.InRange(crop.Bounds.Bottom * 900, 874, 878);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(270)]
    public void CropUsesTheMainLeftFrameInsteadOfASpecificationColumn(int rotation)
    {
        var rows = string.Join("\n", Enumerable.Range(0, 55).Select(i =>
            FormattableString.Invariant($"86.19 {65 + 13 * i} m 605.95 {65 + 13 * i} l S")));
        var path = Pdf(new Page(650, 900, rotation, """
            1.4 w 30 24.26 590 834.44 re S
            1.4 w 86.19 38.31 519.76 806.34 re S
            1 g 84 400 4 60 re f 0 g
            1.4 w 103.2 38.31 m 103.2 844.65 l S
            1.4 w 142.38 38.31 m 142.38 844.65 l S
            1.4 w 86.19 150 m 605.95 150 l S
            """ + "\n" + rows));
        using var input = File.OpenRead(path);
        var crop = Assert.IsType<PageCrop>(new PdfRenderer().FindPageCrop(input, 1, (4 - rotation / 90) & 3,
            PageAlignment.Original, null, default));
        Assert.Equal(("А4", 210, 297), (crop.Format, crop.WidthMm, crop.HeightMm));
        Assert.InRange(crop.Bounds.X * 650, 27, 33);
        Assert.InRange(crop.Bounds.Right * 650, 618, 623);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(90, false)]
    [InlineData(0, true)]
    [InlineData(90, true)]
    public void CropDoesNotTreatRegularSpecificationRowsAsEvidenceForAnInnerColumn(int rotation, bool withStamp)
    {
        var rows = string.Join("\n", Enumerable.Range(1, 57).Select(i =>
            FormattableString.Invariant($"56.7 {14.2 + 14.17 * i} m 581.1 {14.2 + 14.17 * i} l S")));
        var path = Pdf(new Page(595, 842, rotation, """
            1 w 0 2.2 m 595 2.2 l S 0 839.8 m 595 839.8 l S
            56.7 14.2 524.4 813.6 re S
            73.7 14.2 m 73.7 827.8 l S
            90.7 14.2 m 90.7 827.8 l S
            113.4 14.2 m 113.4 827.8 l S
            22.7 65 m 22.7 827.8 l S
            """ + "\n" + rows));
        using var input = File.OpenRead(path);
        var turn = (4 - rotation / 90) & 3;
        Area? stamp = withStamp ? new Area(56.7 / 595, (842 - 170d) / 842, 524.4 / 595, 155.8 / 842).Rotate(rotation / 90) : null;
        var crop = Assert.IsType<PageCrop>(new PdfRenderer().FindPageCrop(input, 1, turn,
            PageAlignment.Original, stamp, default));

        Assert.Equal(("А4", 210, 297), (crop.Format, crop.WidthMm, crop.HeightMm));
        var mainLeft = (56.7 - crop.Bounds.X * 595) / (crop.Bounds.Width * 595) * crop.WidthMm;
        Assert.InRange(mainLeft, 19.7, 20.3);
        Assert.InRange(crop.Bounds.Y * 842, -1, 1);
        Assert.InRange(crop.Bounds.Bottom * 842, 841, 843);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void HorizontalCropMeasuresTheTopMarginFromTheMainFrameBelowAuxiliaryBoxes(int rotation)
    {
        var path = Pdf(new Page(842, 595, rotation, """
            1 w 10 13 811 570 re S
            1 w 24 27 m 807 27 l 807 563 l S
            24 42 m 24 514 l S
            180 529 m 180 563 l 419 563 l 419 529 l S
            478 529 m 478 563 l 807 563 l S
            .3 w 24 531 m 807 527 l S
            """));
        using var input = File.OpenRead(path);
        var crop = Assert.IsType<PageCrop>(new PdfRenderer().FindPageCrop(input, 1, (4 - rotation / 90) & 3,
            PageAlignment.Original, null, default, horizontal: true));

        Assert.Equal(("А4", 297, 210), (crop.Format, crop.WidthMm, crop.HeightMm));
        // The main frame is at y=66 from the top; the service boxes start at y=32.
        var mainTop = (66 - crop.Bounds.Y * 595) / (crop.Bounds.Height * 595) * crop.HeightMm;
        Assert.InRange(mainTop, 19.7, 20.3);
        Assert.True(crop.RequiresReview);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(90, 3, false)]
    [InlineData(0, 0, true)]
    [InlineData(90, 3, true)]
    public void CropNormalizesPdfPaperAndMarginsAndUndoRestoresOriginal(int rotation, int turn, bool horizontal)
    {
        var frame = horizontal ? "1.4 w 44.05 38.31 561.90 778.45 re S" : "1.4 w 86.19 38.31 519.76 821.38 re S";
        var source = Pdf(new Page(650, 900, rotation, frame + "\n0 0 1 rg 13 459 7 7 re f"));
        var renderer = new PdfRenderer();
        PageCrop crop;
        using (var input = File.OpenRead(source))
            crop = Assert.IsType<PageCrop>(renderer.FindPageCrop(input, 1, turn, PageAlignment.Original, null, default, horizontal));
        Assert.Equal(horizontal, crop.Horizontal);
        var original = RenameService.Hash(source);
        var service = new RenameService(Path.Combine(folder, "history.json"));
        var request = new RenameRequest(source, "ABCD.123456.001", "Рама")
        {
            ExpectedHash = original,
            PageAlignments = new Dictionary<int, PageAlignment> { [1] = PageAlignment.Original with { Crop = crop } }
        };

        var result = Assert.Single(service.Execute([request]));
        Assert.True(result.Status == MoveStatus.Moved, result.Message);
        using (var output = File.OpenRead(result.Target!))
        {
            var (w, h) = renderer.PageSize(output, 1, default);
            Assert.Equal(210, w / PageCrop.PointsPerMm, 2);
            Assert.Equal(297, h / PageCrop.PointsPerMm, 2);
        }
        var raster = renderer.Render(result.Target!, 1, Area.Full, 1700, default);
        var across = Enumerable.Range(0, raster.Width).Where(x => Ink(x, raster.Height / 2)).ToArray();
        var down = Enumerable.Range(0, raster.Height).Where(y => Ink(raster.Width / 2, y)).ToArray();
        var left = Center(across, across[0]);
        var right = Center(across, across[^1]);
        var top = Center(down, down[0]);
        var bottom = Center(down, down[^1]);
        Assert.InRange(left * 210d / raster.Width, (horizontal ? 5 : 20) - .3, (horizontal ? 5 : 20) + .3);
        Assert.InRange((raster.Width - right) * 210d / raster.Width, 4.7, 5.3);
        Assert.InRange(top * 297d / raster.Height, (horizontal ? 20 : 5) - .3, (horizontal ? 20 : 5) + .3);
        Assert.InRange((raster.Height - bottom) * 297d / raster.Height, 4.7, 5.3);
        Assert.Equal(MoveStatus.Undone, Assert.Single(service.Undo()).Status);
        Assert.Equal(original, RenameService.Hash(source));

        bool Ink(int x, int y) => raster.Pixels[4 * (x + y * raster.Width)] < 128;
        static double Center(int[] samples, int edge) => samples.Where(value => Math.Abs(value - edge) <= 5).Average() + .5;
    }

    [Fact]
    public async Task AutomaticPreparationRespectsTheSelectedCropOrientation()
    {
        var source = Pdf(new Page(650, 900, 0, "1.4 w 44.05 38.31 561.90 778.45 re S"));
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { AutoPrepareScans = true, OcrEnabled = false };
        var row = new DocumentRow(source);
        row.SetCropOrientation(1, horizontal: true);
        model.Rows.Add(row);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Contains(1, row.HorizontalCropPages);
        Assert.True(Assert.Single(row.PendingPageCrops).Value.Horizontal);
        Assert.Null(row.PageAlignments.GetValueOrDefault(1).Crop);
        Assert.False(row.Confirmed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CropRejectsAnIncompleteDrawingFrame(bool horizontal)
    {
        var path = Pdf(new Page(650, 900, 0, """
            1 w 86 38 m 606 38 l 606 860 l 86 860 l S
            """));
        using var input = File.OpenRead(path);
        Assert.Null(new PdfRenderer().FindPageCrop(input, 1, 0, PageAlignment.Original, null, default, horizontal));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ScannerAutomaticallyPreparesEveryPageForOperatorReview(bool split, bool tilted)
    {
        var inbox = Directory.CreateDirectory(Path.Combine(folder, "scanner")).FullName;
        var source = Path.Combine(inbox, "batch.pdf");
        var framed = new Page(650, 900, 0, "1.4 w 86.19 38.31 519.76 821.38 re S");
        var first = tilted ? framed with
        {
            Content = "q .999962 .008727 -.008727 .999962 3.94 -2.82 cm " + framed.Content + " Q"
        } : framed;
        File.Copy(Pdf(first, framed), source);
        var hash = RenameService.Hash(source);
        using var renamer = new RenameService(Path.Combine(folder, "history.json"));
        var model = new MainViewModel(Path.Combine(folder, "settings.json"))
        {
            Renamer = renamer, OcrEnabled = false, ScannerWatchEnabled = true,
            ScannerCreatedAfter = DateTimeOffset.MinValue, AutoPrepareScans = true, SplitScanBatches = split
        };
        model.SetScannerFolder(inbox);

        await model.CheckScannerFolderAsync(() => true);
        Assert.Empty(model.Rows);
        await model.CheckScannerFolderAsync(() => true);

        Assert.Equal(split ? 2 : 1, model.Rows.Count);
        Assert.Equal(tilted ? 1 : 0, model.Rows.Sum(row => row.PageAlignments.Count));
        Assert.Equal(2, model.Rows.Sum(row => row.PendingPageCrops.Count));
        Assert.Equal(tilted, model.Rows.SelectMany(row => row.PageAlignments.Values).Any(edit => Math.Abs(edit.Angle) > .3));
        Assert.All(model.Rows, row =>
        {
            Assert.Equal("Проверить", row.Status);
            Assert.False(row.Confirmed);
            Assert.All(row.PageAlignments.Values, edit => Assert.Null(edit.Crop));
            Assert.All(row.PendingPageCrops.Values, crop =>
            {
                Assert.False(crop.HasOutsideInk);
                Assert.Equal("А4", crop.Format);
            });
            Assert.All(row.Request.PageAlignments?.Values ?? [], edit => Assert.Null(edit.Crop));
        });
        var files = Directory.GetFiles(inbox, "*.pdf").ToDictionary(path => path, RenameService.Hash);
        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);
        Assert.Equal(split ? 2 : 1, model.Rows.Count);
        Assert.Equal(hash, RenameService.Hash(source));
        Assert.All(files, file => Assert.Equal(file.Value, RenameService.Hash(file.Key)));

        foreach (var row in model.Rows)
        {
            row.Designation = "ABCD.123456.001";
            row.DocumentName = "Рама";
        }
        if (split) await model.ConfirmIncludedAsync();
        else await model.ConfirmAsync(model.Rows[0]);
        Assert.All(model.Rows, row =>
        {
            Assert.True(row.Confirmed);
            Assert.Empty(row.PendingPageCrops);
            Assert.All(row.PageAlignments.Values, edit => Assert.NotNull(edit.Crop));
        });
        Assert.All(files, file => Assert.Equal(file.Value, RenameService.Hash(file.Key)));
    }

    [Fact]
    public async Task ScannerShowsOutsideMarksWarningWithoutApplyingCrop()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(folder, "scanner")).FullName;
        var source = Path.Combine(inbox, "scan.pdf");
        File.Copy(Pdf(new Page(650, 900, 0, """
            1.4 w 86.19 38.31 519.76 821.38 re S
            0 0 1 rg 13 459 7 7 re f
            """)), source);
        var model = new MainViewModel(Path.Combine(folder, "settings.json"))
        {
            OcrEnabled = false, ScannerWatchEnabled = true, AutoPrepareScans = true,
            ScannerCreatedAfter = DateTimeOffset.MinValue
        };
        var hash = RenameService.Hash(source);
        model.SetScannerFolder(inbox);
        await model.CheckScannerFolderAsync(() => true);
        await model.CheckScannerFolderAsync(() => true);

        var row = Assert.Single(model.Rows);
        Assert.DoesNotContain(row.PageAlignments.Values, alignment => alignment.Crop is not null);
        var crop = Assert.Single(row.PendingPageCrops).Value;
        Assert.True(crop.HasOutsideInk);
        Assert.True(crop.RequiresReview);
        Assert.Contains("За границей обрезки есть отметки на листах 1", row.Diagnostic);
        Assert.Equal(hash, RenameService.Hash(source));
        Assert.False(row.Confirmed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutomaticCropUsesPreviewGeometryWhenAngleOrOrientationIsUncertain(bool ambiguous)
    {
        var path = Pdf(new Page(650, 900, 0, "1.4 w 86.19 38.31 519.76 821.38 re S"));
        var model = new MainViewModel(Path.Combine(folder, "settings.json"));
        var candidate = new DrawingAnalyzer().Analyze(Pdf(Sheet(595, 842, 0)), new(false), default).Candidates.Single();
        var result = new RecognitionResult(RecognitionStatus.Review, 1,
            ambiguous ? [candidate with { Turn = 1 }, candidate with { Turn = 3 }] : [], "")
        {
            SourceHash = RenameService.Hash(path),
            PageAlignments = ambiguous ? new Dictionary<int, PageAlignment> { [1] = PageAlignment.Original } : null
        };
        var (edits, message) = model.PrepareScanPages(path, result, new HashSet<int>(), new Dictionary<int, int>(), default);
        var crop = Assert.IsType<PageCrop>(Assert.Single(edits).Value.Crop);
        Assert.True(crop.RequiresReview);
        Assert.Equal(0, crop.Turns);
        Assert.Contains(ambiguous ? "ориентацию листов 1" : "Наклон не определён на листах 1", message);
        using var input = File.OpenRead(path);
        var manual = new PdfRenderer().FindPageCrop(input, 1, 0, PageAlignment.Original, null, default);
        Assert.Equal(manual!.Bounds, crop.Bounds);
    }

    [Fact]
    public async Task CancellingAutomaticCropThenRenamingKeepsOriginalPdfBytes()
    {
        var source = Pdf(new Page(650, 900, 0, "1.4 w 86.19 38.31 519.76 821.38 re S"));
        var originalHash = RenameService.Hash(source);
        using var renamer = new RenameService(Path.Combine(folder, "history.json"));
        var model = new MainViewModel(Path.Combine(folder, "settings.json"))
            { Renamer = renamer, AutoPrepareScans = true, OcrEnabled = false };
        var row = new DocumentRow(source);
        model.Rows.Add(row);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Single(row.PendingPageCrops);
        row.PendingPageCrops.Remove(1);
        row.Designation = "ABCD.123456.001";
        row.DocumentName = "Рама";
        await model.ConfirmIncludedAsync();
        Assert.True(row.Confirmed);
        Assert.Null(row.Request.PageAlignments);
        Assert.Null(row.Request.PageRotations);
        await model.MoveAsync([row.Request]);
        Assert.Equal("Переименован", row.Status);
        Assert.Equal(originalHash, RenameService.Hash(row.Source));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ConfirmingContinuationInAGroupAppliesItsCropBeforeMerge(bool batch, bool requireName)
    {
        const string frame = "\n0.7 w 56 14 525 814 re S";
        var firstPage = NumberedSheet("ABCD.123456.001", 1);
        var nextPage = ContinuationSheet(595, 842, 0, left: false);
        var first = Pdf(firstPage with { Content = firstPage.Content + frame });
        var next = Pdf(nextPage with { Content = nextPage.Content.Replace("Group A", "ABCD.123456.001") + frame });
        var model = new MainViewModel(Path.Combine(folder, "settings.json"))
            { AutoPrepareScans = true, OcrEnabled = false, SplitScanBatches = true };
        model.Rows.Add(new(first) { RequireName = requireName });
        model.Rows.Add(new(next) { RequireName = requireName });
        await model.AnalyzeCommand.ExecuteAsync(null);
        var group = Assert.Single(model.MergeProposals);
        Assert.True(group.CanMerge);
        var continuation = group.Ordered[1];
        Assert.Empty(continuation.DocumentName);
        Assert.Single(continuation.PendingPageCrops);
        if (batch) await model.ConfirmIncludedAsync();
        else foreach (var row in group.Ordered) await model.ConfirmAsync(row);
        Assert.All(group.Pages, row => Assert.True(row.Confirmed));
        Assert.Empty(continuation.PendingPageCrops);
        Assert.NotNull(continuation.PageAlignments[1].Crop);
        Assert.Empty(continuation.DocumentName);
        var target = Path.Combine(folder, group.FileName!);
        await model.MergeAsync(group);
        using var output = File.OpenRead(target);
        var renderer = new PdfRenderer();
        Assert.Equal(2, renderer.CountPages(output, default));
        for (var page = 1; page <= 2; page++)
        {
            var size = renderer.PageSize(output, page, default);
            Assert.Equal(210 * 72d / 25.4, size.Width, 3);
            Assert.Equal(297 * 72d / 25.4, size.Height, 3);
        }
    }

    [Fact]
    public async Task AutomaticPreparationPreservesPasswordErrorInTheQueue()
    {
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { AutoPrepareScans = true };
        var row = new DocumentRow(Path.Combine(AppContext.BaseDirectory, "protected.pdf"));
        model.Rows.Add(row);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal("Ошибка", row.Status);
        Assert.Contains("паролем", row.Diagnostic);
        Assert.Empty(row.PendingPageCrops);
        Assert.Empty(row.PageAlignments);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CropRejectsAFormatOutlineWithoutAnInnerDrawingFrame(bool horizontal)
    {
        var path = Pdf(new Page(650, 900, 0, "1 w 29 28 595.28 841.89 re S"));
        using var input = File.OpenRead(path);
        Assert.Null(new PdfRenderer().FindPageCrop(input, 1, 0, PageAlignment.Original, null, default, horizontal));
    }

    [Fact]
    public void CropKeepsDrawingDetailsOutsideAnInternalTable()
    {
        var path = Pdf(new Page(1200, 850, 0, """
            .7 w 61 18 1120 813 re S
            2.5 w 188 41 770 567 re S
            0.1 0.1 0.1 rg
            72 400 48 215 re f 1030 130 85 65 re f
            """));
        using var input = File.OpenRead(path);
        var crop = Assert.IsType<PageCrop>(new PdfRenderer().FindPageCrop(input, 1, 0, PageAlignment.Original, null, default));
        Assert.Equal(("А3", 420, 297), (crop.Format, crop.WidthMm, crop.HeightMm));
        Assert.True(crop.Bounds.X < .03);
        Assert.True(crop.Bounds.Right > .97);
    }

    [Fact]
    public void AlignmentKeepsScaleUnlessInkWouldGoPastThePaperEdge()
    {
        var pixels = new byte[4 * 600 * 800];
        Array.Fill(pixels, byte.MaxValue);
        var scan = new Raster(600, 800, pixels);
        pixels.AsSpan(4 * (300 + 400 * 600), 3).Clear();
        Assert.Equal(1, PageAlignment.ForScan(scan, 2.5, default).Scale);

        pixels.AsSpan(0, 3).Clear();
        var scaled = PageAlignment.ForScan(scan, 2.5, default);
        Assert.InRange(scaled.Scale, .93, .99);
        Assert.True(scaled.Bounds(Area.Full, scan.Width, scan.Height).IsValid);
    }

    [Fact]
    public async Task RecognizeDetectsAlignmentForEachPageWithoutApplyingIt()
    {
        var source = Pdf(TiltedDrawingFrame(.22), TiltedDrawingFrame(0));
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { OcrEnabled = false };
        await model.AddDocumentsAsync([source]);
        var row = Assert.Single(model.Rows);
        Assert.Null(row.AvailableAlignments);
        await model.AnalyzeCommand.ExecuteAsync(null);

        Assert.NotNull(row.AvailableAlignments);
        Assert.InRange(row.AvailableAlignments[1].Angle, .10, .34);
        Assert.Equal(PageAlignment.Original, row.AvailableAlignments[2]);
        Assert.Empty(row.PageAlignments);
    }

    [Fact]
    public void MergeUsesThePageAlignmentInTheResultingPdf()
    {
        var renderer = new PdfRenderer();
        var first = Pdf(TiltedDrawingFrame(2.5));
        var second = Pdf(TiltedDrawingFrame(0));
        var destination = Path.Combine(folder, "merged.pdf");
        var hash = RenameService.Hash(first);
        using (var source = File.OpenRead(first))
        {
            var alignment = renderer.FindPageAlignment(source, 1, null, default);
            PdfRenderer.MergePages(destination, [(first, hash, 0, alignment), (second, RenameService.Hash(second), 0, null)]);
        }
        using var output = File.OpenRead(destination);
        Assert.Equal(2, renderer.CountPages(output, default));
        Assert.Equal(PageAlignment.Original, renderer.FindPageAlignment(output, 1, null, default));
        Assert.Equal(hash, RenameService.Hash(first));
    }

    [Fact]
    public void AlignmentExportProtectsTheSourceAndExistingDestinationOnFailure()
    {
        var source = Pdf(TiltedDrawingFrame(2.5));
        var destination = Path.Combine(folder, "ABCD.123456.001_Рама.pdf");
        File.WriteAllText(destination, "existing content");
        var original = RenameService.Hash(source);
        var request = new RenameRequest(source, "ABCD.123456.001", "Рама")
            { ExpectedHash = "changed", PageAlignments = new Dictionary<int, PageAlignment> { [1] = new(2.5, 1) } };
        var service = new RenameService(Path.Combine(folder, "history.json"));
        Assert.Equal(MoveStatus.Skipped, Assert.Single(service.Execute([request])).Status);
        Assert.Equal(original, RenameService.Hash(source));
        Assert.Equal("existing content", File.ReadAllText(destination));
        Assert.Empty(Directory.EnumerateFiles(folder, "*.tmp"));
    }

    [Fact]
    public void ReadsAnInclinedDrawingFontInSelectedScanRegions()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "scan-italic.pdf");
        var regions = new FieldRegions(new(.12, .08, .80, .25), new(.035, .345, .91, .625));
        var candidate = new DrawingAnalyzer().ReadRegions(path, 1, regions, 0, new(), default);

        Assert.Equal("АБВГ.123456.001", candidate.Designation);
        Assert.Equal("Монтаж оборудования системы отопления", candidate.Name);
        Assert.Equal("OCR", candidate.Method);
        Assert.False(candidate.Verified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectedDesignationDoesNotRequireANameRegion(bool useOcr)
    {
        var path = Pdf(ContinuationSheet(595, 842, 90, left: false));
        var analyzer = new DrawingAnalyzer();
        var located = Assert.Single(analyzer.Analyze(path, new(false), default).Candidates);
        var candidate = analyzer.ReadRegions(path, 1, located.Regions, located.Turn, new(useOcr), default);

        Assert.Equal("Group A", candidate.Designation);
        Assert.Empty(candidate.Name);
        Assert.False(candidate.Regions.Name.IsValid);
        Assert.Equal("PDF", candidate.Method);
        Assert.Throws<ArgumentException>(() => analyzer.ReadRegions(path, 1, new(default, default), 0, new(useOcr), default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualReadFillsSelectedFieldsAndLeavesConfirmationToOperator(bool includeName)
    {
        var path = Pdf(Sheet(595, 842, 90));
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { OcrEnabled = false };
        var row = new DocumentRow(path);
        model.Rows.Add(row);
        var result = new DrawingAnalyzer().Analyze(path, new(false), default);
        row.Apply(result);
        var candidate = Assert.Single(result.Candidates);
        var regions = candidate.Regions;
        await model.ReadAsync(row, 1, new(regions.Designation, includeName ? regions.Name : default), candidate.Turn);
        Assert.NotSame(candidate, row.SelectedCandidate);
        Assert.Equal("ABCD.123456.001", row.Designation);
        Assert.Equal(includeName ? "MAIN HOUSING" : "", row.DocumentName);
        Assert.False(row.Confirmed);
    }

    [Fact]
    public void SelectedDesignationCanBeReadFromAScanWithoutANameRegion()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "scan-italic.pdf");
        var candidate = new DrawingAnalyzer().ReadRegions(path, 1, new(new(.12, .08, .80, .25), default),
            0, new(), default);

        Assert.Equal("АБВГ.123456.001", candidate.Designation);
        Assert.Empty(candidate.Name);
        Assert.Equal("OCR", candidate.Method);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void SkewedSpecificationContinuationReadsItsStampInsteadOfTheTable(int turn)
    {
        var path = Path.Combine(folder, "continuation.pdf");
        using (var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "scan-continuation-skewed.pdf")))
        using (var output = File.Create(path))
            PdfRenderer.SavePageEdits(input, output, new Dictionary<int, int> { [1] = turn }, null);
        var result = new DrawingAnalyzer().Analyze(path, new(true, "rus") { ReadSheetNumber = true }, default);

        Assert.Equal(RecognitionStatus.Review, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("АБВГ.123456.001", candidate.Designation);
        Assert.Empty(candidate.Name);
        Assert.False(candidate.Regions.Name.IsValid);
        Assert.Equal(2, candidate.SheetNumber);
    }

    [Fact]
    public void ReadsDesignationInAFadedInclinedScan()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "scan-italic-faded.pdf");
        var regions = new FieldRegions(new(.12, .08, .80, .25), new(.035, .345, .91, .625));
        var candidate = new DrawingAnalyzer().ReadRegions(path, 1, regions, 0, new(), default);

        Assert.Equal("АБВГ.123456.001", candidate.Designation);
        Assert.False(candidate.Verified);
    }

    [Theory]
    [InlineData("rus+eng", "С1")]
    [InlineData("eng", "C1")]
    public void PrefersCyrillicForAmbiguousOcrGlyphsWhenRussianIsEnabled(string languages, string expected)
    {
        var path = Pdf(new Page(240, 122, 0, """
            3 w 1 J 1 j
            110 74 m 106 78 103 79 98 79 c 88 79 83 71 83 62 c
            83 53 88 45 98 45 c 103 45 106 46 110 50 c S
            122 71 m 131 79 l 131 45 l S
            """));
        var candidate = new DrawingAnalyzer().ReadRegions(path, 1, new(Area.Full, Area.Full), 0,
            new(Languages: languages), default);

        Assert.Equal(expected, candidate.Designation);
        Assert.Equal(expected, candidate.Name);
        Assert.Equal("OCR", candidate.Method);
    }

    [Theory]
    [InlineData("rus", "С1")]
    [InlineData("rus+eng", "С1")]
    [InlineData("eng", "C1")]
    public void CorrectsAnOcrOpeningParenthesisWhenRussianIsEnabled(string languages, string expected)
    {
        var path = Pdf(new Page(240, 122, 0, """
            3 w 1 J 1 j
            105 80 m 90 71 90 53 105 44 c S
            122 71 m 131 79 l 131 45 l S
            """));
        var candidate = new DrawingAnalyzer().ReadRegions(path, 1, new(Area.Full, Area.Full), 0,
            new(Languages: languages), default);

        Assert.Equal("OCR", candidate.Method);
        Assert.Equal(expected, candidate.Designation);
        Assert.Equal(expected, candidate.Name);
    }

    [Theory]
    [InlineData("eng")]
    [InlineData("rus+eng")]
    public void OutlineTextFallsBackToEnglishOcr(string languages)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "outline-form1.pdf");
        var analyzer = new DrawingAnalyzer();
        var disabled = analyzer.Analyze(path, new(false), default);
        Assert.True(disabled.Status == RecognitionStatus.Missing, disabled.Diagnostic);
        var result = analyzer.Analyze(path, new(Languages: languages), default);
        Assert.True(result.Status == RecognitionStatus.Review, result.Diagnostic);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("ABCD.123456.001", candidate.Designation);
        Assert.Equal("Main housing", candidate.Name, ignoreCase: true);
    }

    [Theory]
    [InlineData("AB.COVER", "HOUSING")]
    [InlineData("A", "A")]
    [InlineData("123", "7")]
    [InlineData("AB.001 SB", "MAIN HOUSING")]
    [InlineData("ABCD.123456.001", "Housing")]
    public void ValidDrawingFieldsAreReadyWhenTitleBlockIsLocated(string designation, string name)
    {
        var sheet = Sheet(595, 842, 0, designation);
        var path = Pdf(sheet with { Content = sheet.Content.Replace("(MAIN) Tj 0 -14 Td (HOUSING) Tj", $"({name}) Tj") });
        var analyzer = new DrawingAnalyzer();
        var result = analyzer.Analyze(path, new(), default);

        Assert.Equal(RecognitionStatus.Ready, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(designation, candidate.Designation);
        Assert.Equal(name, candidate.Name);
        Assert.True(candidate.Verified);
        var manual = analyzer.ReadRegions(path, 1, candidate.Regions, candidate.Turn, new(), default);
        Assert.Equal("PDF", manual.Method);
        Assert.Equal(designation, manual.Designation);
        Assert.Equal(name, manual.Name);
    }

    [Theory]
    [InlineData("TEST\"\"\"DESIGNATION", "HOUSING")]
    [InlineData("NUL.PARTS", "HOUSING")]
    [InlineData("ABCD.123456.001", "HOUS?ING")]
    [InlineData("#_+ [A]", "HOUSING")]
    [InlineData("AB(1)", "HOUSING")]
    [InlineData("AbCD.123456.001", "Housing")]
    public void InvalidDrawingFieldsStayVisibleForCorrection(string designation, string name)
    {
        var sheet = Sheet(595, 842, 0, designation);
        var path = Pdf(sheet with { Content = sheet.Content.Replace("(MAIN) Tj 0 -14 Td (HOUSING) Tj", $"({name}) Tj") });
        var result = new DrawingAnalyzer().Analyze(path, new(), default);

        Assert.Equal(RecognitionStatus.Review, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("PDF", candidate.Method);
        Assert.Equal(designation, candidate.Designation);
        Assert.Equal(name, candidate.Name);
        Assert.False(candidate.Verified);
    }

    [Fact]
    public void ProtectedPdfReportsPasswordError()
    {
        var result = new DrawingAnalyzer().Analyze(Path.Combine(AppContext.BaseDirectory, "protected.pdf"), new(), default);
        Assert.Equal(RecognitionStatus.Error, result.Status);
        Assert.Contains("паролем", result.Diagnostic);
    }

    [Fact]
    public void FormTwoUsesItsOwnFieldSizes()
    {
        var path = Pdf(new Page(595, 842, 0, """
            55 14 525 113 re S
            239 14 m 239 127 l S
            239 84 m 580 84 l S
            437 56 m 580 56 l S
            437 14 m 437 84 l S
            BT /F1 12 Tf 250 99 Td (ABCD.123456.001) Tj ET
            BT /F1 12 Tf 250 38 Td (PARTS LIST) Tj ET
            """));
        var result = new DrawingAnalyzer().Analyze(path, new(false, Templates: [TitleTemplate.Defaults[1]]), default);
        Assert.Equal(RecognitionStatus.Ready, result.Status);
        Assert.Equal("PARTS LIST", Assert.Single(result.Candidates).Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FormTwoRecognizesTitleBlockWithRuleSplitAtCellBorders(bool filled)
    {
        var path = Pdf(new Page(595, 842, 0, """
            55 14 m 580 14 l 580 827 l 55 827 l h S
            55 127 m 580 127 l S
            239 14 m 239 127 l S
            239 84 m 580 84 l S
            437 14 m 437 84 l S
            437 56 m 451 56 l S
            451 56 m 465 56 l S
            465 56 m 479 56 l S
            479 56 m 522 56 l S
            522 56 m 580 56 l S
            """ + "\n" + (filled ? """
            BT /F1 12 Tf 250 99 Td (ABCD.123456.001) Tj ET
            BT /F1 12 Tf 250 38 Td (PARTS LIST) Tj ET
            """ : "")));

        var result = new DrawingAnalyzer().Analyze(path, new(OcrEnabled: false), default);
        if (filled)
        {
            Assert.Equal(RecognitionStatus.Ready, result.Status);
            var candidate = Assert.Single(result.Candidates);
            Assert.Equal("ABCD.123456.001", candidate.Designation);
            Assert.Equal("PARTS LIST", candidate.Name);
        }
        else
        {
            Assert.Equal(RecognitionStatus.Missing, result.Status);
            Assert.Empty(result.Candidates);
            Assert.Contains("Штамп найден", result.Diagnostic);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(270)]
    public async Task GroupSpecificationUsesFirstSheetAndIgnoresPairsInContinuationTable(int rotation)
    {
        var first = Sheet(842, 595, 0);
        var continuation = ContinuationSheet(842, 595, rotation, left: false);
        var path = Pdf(first, continuation with { Content = continuation.Content + """

            62 66 525 113 re S
            246 136 m 587 136 l S
            444 108 m 587 108 l S
            BT /F1 12 Tf 260 152 Td (Another part) Tj ET
            BT /F1 12 Tf 260 90 Td (Table data) Tj ET
            """ });
        var result = new DrawingAnalyzer().Analyze(path, new(), default);

        Assert.Equal(RecognitionStatus.Ready, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(1, candidate.Page);
        Assert.Equal("ABCD.123456.001", candidate.Designation);
        Assert.Equal("MAIN HOUSING", candidate.Name);
        Assert.Equal(0, result.PageTurns![1]);
        Assert.Equal((4 - rotation / 90) & 3, result.PageTurns[2]);
        var model = new MainViewModel(Path.Combine(folder, "settings.json")) { AutoPrepareScans = true, OcrEnabled = false };
        var row = new DocumentRow(path);
        model.Rows.Add(row);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal((4 - rotation / 90) & 3, row.PageRotations.GetValueOrDefault(2));
        Assert.Equal("ABCD.123456.001", row.Designation);
        Assert.Equal("MAIN HOUSING", row.DocumentName);
    }

    [Theory]
    [InlineData(595, 842, 0, false)]
    [InlineData(842, 595, 90, false)]
    [InlineData(595, 842, 0, true)]
    [InlineData(595, 842, 270, true)]
    [InlineData(3370, 2384, 0, false)]
    public void ContinuationStampReadsDesignationAndLeavesNameForManualEntry(
        int width, int height, int rotation, bool left)
    {
        var path = Pdf(ContinuationSheet(width, height, rotation, left));
        var result = new DrawingAnalyzer().Analyze(path, new(false), default);

        Assert.Equal(RecognitionStatus.Review, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("Group A", candidate.Designation);
        Assert.Empty(candidate.Name);
        Assert.False(candidate.Verified);
        Assert.True(candidate.Regions.Designation.IsValid);
        Assert.False(candidate.Regions.Name.IsValid);
    }

    [Fact]
    public void IgnoresPageBorderAndCellsNestedInsideTheDrawingStamp()
    {
        var sheet = Sheet(2384, 1684, 0);
        var path = Pdf(sheet with { Content = sheet.Content + """

            2 2 2380 1680 re S
            1844 14 184 42.5 re S
            1844 42 m 2028 42 l S
            1844 30 m 2028 30 l S
            BT /F1 9 Tf 1920 46 Td (Signatures) Tj ET
            BT /F1 9 Tf 1920 21 Td (Dates) Tj ET
            """ });
        var result = new DrawingAnalyzer().Analyze(path, new(false), default);

        Assert.Equal(RecognitionStatus.Ready, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("MAIN HOUSING", candidate.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConstructionDrawingReadsTheNameFromTheBottomLeftStampField(bool filled)
    {
        var path = Pdf(new Page(2384, 1684, 0, """
            q 1 0 0 1 1844 14 cm
            0.7 w
            0 0 m 525 0 l 525 156 l 0 156 l S
            0 156 m 0 85 l S
            0 85 m 0 42 l S
            0 42 m 0 0 l S
            184 0 m 184 156 l S
            184 128 m 525 128 l S
            184 85 m 525 85 l S
            184 43 m 525 43 l S
            382 0 m 382 85 l S
            382 71 m 525 71 l S
            BT /F1 12 Tf 222 137 Td (ABCD.123456.001) Tj ET
            BT /F1 12 Tf 222 100 Td (Complex) Tj ET
            BT /F1 12 Tf 222 55 Td (Building) Tj ET
            BT /F1 12 Tf 400 18 Td (Design office) Tj ET
            """ + "\n" + (filled ? "BT /F1 12 Tf 222 18 Td (FLOOR PLAN) Tj ET\nQ" : "Q")));

        var result = new DrawingAnalyzer().Analyze(path, new(), default);

        Assert.Equal(filled ? RecognitionStatus.Ready : RecognitionStatus.Review, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("ABCD.123456.001", candidate.Designation);
        Assert.Equal(filled ? "FLOOR PLAN" : "", candidate.Name);
    }

    [Fact]
    public void CustomTemplateLoadsAndRecognizesAScaledTitleBlock()
    {
        var templatePath = Path.Combine(folder, "template.json");
        File.WriteAllText(templatePath, """
            [{"name":"Custom","widthMm":185,"heightMm":55,
              "designation":{"x":0.35,"y":0,"width":0.60,"height":0.27},
              "title":{"x":0.35,"y":0.27,"width":0.38,"height":0.45},
              "horizontalRules":[0.269,0.635]}]
            """);
        var template = Assert.Single(TitleTemplate.Load(templatePath));
        Assert.Equal("Custom", template.Name);
        var sheet = Sheet(842, 595, 0);
        var path = Pdf(sheet with { Content = "q .78 0 0 .78 180 0 cm\n" + sheet.Content + "\nQ" });
        var result = new DrawingAnalyzer().Analyze(path, new(false, Templates: [template]), default);
        Assert.Equal("MAIN HOUSING", Assert.Single(result.Candidates).Name);
    }

    [Fact]
    public void SavesManuallySelectedStampAndFindsItOnAnotherSheet()
    {
        var sheet = Sheet(842, 595, 0);
        var content = sheet.Content.Replace("382 57 m 525 57 l S", "382 67 m 525 67 l S");
        var sample = Pdf(sheet with { Content = content });
        var frame = new Area(302d / 842, 425d / 595, 525d / 842, 156d / 595);
        var regions = new FieldRegions(new Area(.36, .01, .57, .25).Inside(frame),
            new Area(.36, .28, .35, .43).Inside(frame), frame);
        var analyzer = new DrawingAnalyzer();
        var path = Path.Combine(folder, "saved.json");
        var created = analyzer.CreateTemplate(sample, 1, regions, 0, "Workshop", new(false), default);
        Assert.NotNull(created);
        created.Save(path);

        var template = Assert.Single(TitleTemplate.Load(path));
        Assert.Equal("Workshop", template.Name);
        var larger = Pdf(new Page(1191, 842, 90,
            "q 1 0 0 1 349 0 cm\n" + content.Replace("ABCD.123456.001", "ABCD.123456.002") + "\nQ"));
        var result = analyzer.Analyze(larger, new(false, Templates: [.. TitleTemplate.Defaults, template]), default);
        Assert.Equal(RecognitionStatus.Ready, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("ABCD.123456.002", candidate.Designation);
        Assert.Equal("MAIN HOUSING", candidate.Name);
    }

    [Fact]
    public void SavingIntoExistingJsonAddsTemplatesAndUpdatesOnlyTheMatchingName()
    {
        var path = Path.Combine(folder, "templates.json");
        var first = TitleTemplate.Defaults[0] with { Name = "Workshop" };
        var second = TitleTemplate.Defaults[1] with { Name = "Specification" };
        first.Save(path);
        second.Save(path);
        (first with { WidthMm = 190 }).Save(path);

        Assert.Collection(TitleTemplate.Load(path),
            template =>
            {
                Assert.Equal("Workshop", template.Name);
                Assert.Equal(190, template.WidthMm);
            },
            template => Assert.Equal("Specification", template.Name));
    }

    [Fact]
    public void SavingRejectsInvalidExistingJsonWithoutChangingIt()
    {
        var path = Path.Combine(folder, "invalid.json");
        const string original = "[{";
        File.WriteAllText(path, original);

        Assert.Throws<System.Text.Json.JsonException>(() => TitleTemplate.Defaults[0].Save(path));
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void SavesPageRegionsWithoutAStampOrTextInBothFields()
    {
        const string designation = "BT /F1 14 Tf 60 750 Td (Hello world page 1) Tj ET";
        const string title = "\nBT /F1 14 Tf 410 55 Td (Example title) Tj ET";
        var sheet = new Page(595, 842, 0, designation);
        var analyzer = new DrawingAnalyzer();
        var options = new RecognitionOptions(OcrEnabled: false);
        var regions = new FieldRegions(new(.08, .08, .24, .05), new(.67, .90, .26, .05));
        Assert.Empty(analyzer.ReadRegions(Pdf(sheet), 1, regions, 0, options, default).Name);

        var template = analyzer.CreateTemplate(Pdf(sheet), 1, regions, 0, "Sheet layout", options, default);
        Assert.NotNull(template);
        var json = Path.Combine(folder, "page-layout.json");
        template.Save(json);
        options = options with { Templates = [.. TitleTemplate.Defaults, .. TitleTemplate.Load(json)] };

        var result = analyzer.Analyze(Pdf(sheet with { Content = designation + title }), options, default);
        Assert.Equal(RecognitionStatus.Review, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("Hello world page 1", candidate.Designation);
        Assert.Equal("Example title", candidate.Name);
        Assert.Empty(analyzer.Analyze(Pdf(sheet with { Width = 650, Content = designation + title }),
            options, default).Candidates);
    }

    [Fact]
    public void FindsKnownStampForTemplateExportUsingOnlyTheTwoFields()
    {
        var path = Pdf(Sheet(595, 842, 0));
        var analyzer = new DrawingAnalyzer();
        var options = new RecognitionOptions(OcrEnabled: false);
        var candidate = Assert.Single(analyzer.Analyze(path, options, default).Candidates);
        var interior = new Area(.05, .05, .9, .9);
        var regions = new FieldRegions(interior.Inside(candidate.Regions.Designation),
            new Area(.05, .02, .9, .31).Inside(candidate.Regions.Name));
        var template = analyzer.CreateTemplate(path, 1, regions, 0, "Workshop", options, default);

        Assert.NotNull(template);
        Assert.InRange(template.WidthMm, 184, 186);
        Assert.InRange(template.HeightMm, 54, 56);
        var result = analyzer.Analyze(path, options with { Templates = [.. TitleTemplate.Defaults, template] }, default);
        Assert.Equal("MAIN", Assert.Single(result.Candidates).Name);
    }

    [Fact]
    public void CancellationStopsBeforeRecognition()
    {
        var path = Pdf(Sheet(595, 842, 0));
        Assert.Throws<OperationCanceledException>(() =>
            new DrawingAnalyzer().Analyze(path, new(), new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(" АБВГ . 123456 . 001   СБ ", false, "АБВГ.123456.001 СБ")]
    [InlineData("ABC.O0123.O01", true, "ABC.00123.001")]
    [InlineData("ABC.O0123.O01", false, "ABC.O0123.O01")]
    [InlineData("AB.O1‒02", true, "AB.01-02")]
    [InlineData("AB.O1‒02", false, "AB.O1-02")]
    [InlineData("ПЭ.ВР-О711.300.00.000", true, "ПЭ.ВР-0711.300.00.000")]
    [InlineData("ПЭ.ВР-О711.300.00.000", false, "ПЭ.ВР-О711.300.00.000")]
    [InlineData("АБ.ОП-O7O1.OO1-О2 СБ", true, "АБ.ОП-0701.001-02 СБ")]
    [InlineData("AB.OO-ОО", true, "AB.00-ОО")]
    [InlineData("AB-OP1.O1", true, "AB-OP1.01")]
    [InlineData("AB-ОП1.О1", true, "AB-ОП1.01")]
    [InlineData("AB-o71o.1o0.O01", true, "AB-0710.100.001")]
    [InlineData("АБ — 01", true, "АБ-01")]
    [InlineData("АБ—01", false, "АБ-01")]
    public void DesignationNormalizationKeepsSourceCharactersUnlessOcr(string source, bool ocr, string expected) =>
        Assert.Equal(expected, DrawingAnalyzer.NormalizeDesignation(source, ocr));

    [Theory]
    [InlineData("-")]
    [InlineData("\u00AD")]
    [InlineData("‐")]
    [InlineData("‑")]
    [InlineData("‒")]
    [InlineData("–")]
    [InlineData("—")]
    [InlineData("―")]
    [InlineData("⁃")]
    [InlineData("⁻")]
    [InlineData("₋")]
    [InlineData("−")]
    [InlineData("➖")]
    [InlineData("﹘")]
    [InlineData("﹣")]
    [InlineData("－")]
    public void RecognizedDashesBecomeKeyboardHyphensInBothFieldsAndFileNames(string dash)
    {
        var designation = DrawingAnalyzer.NormalizeDesignation($"ПЭ.ВП {dash} 0711.130.06.100", ocr: true);
        var name = DrawingAnalyzer.NormalizeOcrName($"Фланец{dash}переходник");
        Assert.Equal("ПЭ.ВП-0711.130.06.100", designation);
        Assert.Equal("Фланец-переходник", name);
        Assert.Equal(name, DrawingAnalyzer.NormalizeName($"Фланец{dash}переходник"));
        Assert.Equal("ПЭ.ВП-0711.130.06.100_Фланец-переходник.pdf", RenameService.FileName(designation, name));
    }

    [Theory]
    [InlineData("Соединитель Сдорочный чертеж", "Соединитель Сборочный чертеж")]
    [InlineData("сдорочная единица", "сборочная единица")]
    [InlineData("СДОРОЧНЫЙ ЧЕРТЁЖ", "СБОРОЧНЫЙ ЧЕРТЁЖ")]
    [InlineData("Сварочный узел", "Сварочный узел")]
    [InlineData("Установка Схема комбинировснная принципиальная", "Установка Схема комбинированная принципиальная")]
    [InlineData("СХЕМА КОМБИНИРОВСННАЯ ПРИНЦИПИАЛЬНАЯ", "СХЕМА КОМБИНИРОВАННАЯ ПРИНЦИПИАЛЬНАЯ")]
    [InlineData("Рама№1", "Рама № 1")]
    [InlineData("Рама № 2", "Рама № 2")]
    [InlineData("Рама №°3", "Рама № 3")]
    [InlineData("№1", "1")]
    [InlineData("...- Рама № 1 -.", "Рама № 1")]
    [InlineData("«Фланец-переходник 2.5»", "Фланец-переходник 2.5")]
    [InlineData("_/12 А-Б/В...", "12 А-Б/В")]
    [InlineData("...№ /", "")]
    public void OcrNameCorrectsRecognizedTextWithoutChangingPdfText(string source, string expected)
    {
        Assert.Equal(expected, DrawingAnalyzer.NormalizeOcrName(source));
        Assert.Equal(source, DrawingAnalyzer.NormalizeName(source));
    }

    [Theory]
    [InlineData("-MAIN HOUSING 2.", "MAIN HOUSING 2")]
    [InlineData("HOUSING?", "HOUSING")]
    public void PdfTitleEdgesAreCleanedForAutomaticAndManualReading(string text, string expected)
    {
        var sheet = Sheet(595, 842, 0);
        var path = Pdf(sheet with { Content = sheet.Content.Replace("(MAIN) Tj 0 -14 Td (HOUSING) Tj", $"({text}) Tj") });
        var analyzer = new DrawingAnalyzer();
        var result = analyzer.Analyze(path, new(false), default);
        Assert.Equal(RecognitionStatus.Ready, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(expected, candidate.Name);
        Assert.Equal(candidate.Name, analyzer.ReadRegions(path, 1, candidate.Regions, 0, new(false), default).Name);
    }

    [Theory]
    [InlineData("СВ", "Соединитель Сборочный чертеж", true, "СБ")]
    [InlineData("СЕ", "Установка компрессора Сборочный чертёж", true, "СБ")]
    [InlineData("CE", "СБОРОЧНЫЙ ЧЕРТЁЖ.", true, "СБ")]
    [InlineData("СВ", "Соединитель", true, "СВ")]
    [InlineData("СЕ", "Для сборочного чертежа", true, "СЕ")]
    [InlineData("СЕ", "Сборочный чертёж", false, "СЕ")]
    [InlineData("СБ", "Сборочный чертёж", true, "СБ")]
    public void AssemblySuffixCorrectionRequiresOcrDesignationAndAssemblyTitle(
        string suffix, string title, bool designationFromOcr, string expected)
    {
        var candidate = new Candidate($"АБВГ.123456.001 {suffix}", title, 1, 0, new(Area.Full, Area.Full), "OCR")
            { DesignationFromOcr = designationFromOcr };
        Assert.Equal($"АБВГ.123456.001 {expected}", DrawingAnalyzer.CorrectAssemblySuffix(candidate).Designation);
    }

    [Fact]
    public void BrokenPdfIsIsolated()
    {
        var path = Path.Combine(folder, "bad.pdf");
        File.WriteAllText(path, "%PDF-1.4\n");
        Assert.Equal(RecognitionStatus.Error, new DrawingAnalyzer().Analyze(path, new(), default).Status);
    }

    private record Page(int Width, int Height, int Rotation, string Content);

    private static Page ContinuationSheet(int width, int height, int rotation, bool left)
    {
        var x = left ? 14 : width - 539;
        var revision = left ? 341 : 0;
        var pageNumber = left ? 0 : 497;
        var text = left ? 45 : 250;
        return new(width, height, rotation, FormattableString.Invariant($"""
            q 1 0 0 1 {x} 14 cm
            0.7 w
            0 0 525 42.5 re S
            {revision} 0 184 42.5 re S
            {revision} 14 m {revision + 20} 14 l S
            {revision + 20} 14 m {revision + 48} 14 l S
            {revision + 48} 14 m {revision + 113} 14 l S
            {revision + 113} 14 m {revision + 156} 14 l S
            {revision + 156} 14 m {revision + 184} 14 l S
            {revision} 28 m {revision + 184} 28 l S
            {pageNumber} 0 28 42.5 re S
            {pageNumber} 23 m {pageNumber + 28} 23 l S
            BT /F1 12 Tf {text} 12 Td (Group A) Tj ET
            BT /F1 10 Tf {pageNumber + 5} 7 Td (2) Tj ET
            Q
            """));
    }

    private static Page Sheet(int width, int height, int rotation, string designation = "ABCD.123456.001")
    {
        var x = width - 540;
        return new(width, height, rotation, FormattableString.Invariant($"""
            q 1 0 0 1 {x} 14 cm
            0.7 w
            0 0 525 156 re S
            184 0 m 184 156 l S
            184 114 m 525 114 l S
            382 57 m 525 57 l S
            184 43 m 382 43 l S
            382 0 m 382 114 l S
            BT /F1 14 Tf 200 129 Td ({designation}) Tj ET
            BT /F1 13 Tf 200 96 Td (MAIN) Tj 0 -14 Td (HOUSING) Tj ET
            Q
            """));
    }

    private string Pdf(params Page[] pages) => WritePdf(false, pages);

    private string WritePdf(bool metadataAsStream, params Page[] pages)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(" ", pages.Select((_, i) => $"{4 + i * 2} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        };
        foreach (var page in pages)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {page.Width} {page.Height}] /Rotate {page.Rotation} /Resources << /Font << /F1 3 0 R >> >> /Contents {objects.Count + 2} 0 R >>");
            objects.Add($"<< /Length {page.Content.Length} >>\nstream\n{page.Content}\nendstream");
        }
        if (metadataAsStream) objects.Add("<< /Length 3 >>\nstream\nabc\nendstream");
        var info = metadataAsStream ? $" /Info {objects.Count} 0 R" : "";
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var obj in objects)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{obj}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R{info} >>\nstartxref\n{xref}\n%%EOF\n");
        var path = Path.Combine(folder, Guid.NewGuid() + ".pdf");
        File.WriteAllText(path, pdf.ToString(), Encoding.ASCII);
        return path;
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
