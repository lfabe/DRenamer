namespace DrawingRenamer.Tests;

public sealed class DocumentWorkflowTests : IDisposable
{
    [Fact]
    public void MergeOrderReportsMissingDuplicateAndOutOfRangeNumbersByFile()
    {
        var first = new DocumentRow("first.pdf") { Designation = "A", DocumentName = "Корпус", SheetNumberText = "1" };
        var next = new DocumentRow("next.pdf") { Designation = "A", DocumentName = "2", SheetNumberText = "1" };
        var last = new DocumentRow("last.pdf") { Designation = "A", DocumentName = "3" };
        var group = new MergeProposal("C:\\test", "A", [first, next, last]);
        Assert.False(group.CanMerge);
        foreach (var row in group.Pages) Assert.Contains(row.OriginalName, group.OrderDiagnostic);
        Assert.Contains("повторяется", group.OrderDiagnostic);
        next.SheetNumberText = "4";
        Assert.Contains("1…3", group.OrderDiagnostic);
        next.SheetNumberText = "2";
        last.SheetNumberText = "3";
        Assert.True(group.CanMerge);
        Assert.Empty(group.OrderDiagnostic);
        Assert.Equal(new[] { "Корпус", "2", "3" }, group.Pages.Select(row => row.DocumentName));
    }

    private readonly string folder = Directory.CreateTempSubdirectory("drawing-workflow-").FullName;

    private DocumentRow ConfirmedRow(string file)
    {
        var path = Path.Combine(folder, file);
        File.WriteAllText(path, "%PDF-invalid");
        var row = new DocumentRow(path) { Designation = "A", DocumentName = "PART" };
        Assert.True(row.Confirm(RenameService.Hash(path)));
        return row;
    }

    [Fact]
    public void CropProposalRequiresValidConfirmationAndIsDiscardedWhenPdfChanges()
    {
        var row = ConfirmedRow("crop.pdf");
        var crop = new PageCrop("А4", 210, 297, new(.05, .05, .9, .9), 0, false);
        row.PendingPageCrops[1] = crop;
        row.Designation = "";
        Assert.False(row.Confirm(row.SourceHash!));
        Assert.Empty(row.PageAlignments);
        Assert.Same(crop, row.PendingPageCrops[1]);

        row.Designation = "A";
        Assert.False(row.Confirm("changed-pdf"));
        Assert.Empty(row.PendingPageCrops);
        Assert.Empty(row.PageAlignments);
        Assert.False(row.Confirmed);
    }

    [Fact]
    public async Task NameSettingRevalidatesQueuedRowsAndAllowsRenamingByDesignation()
    {
        var settings = Path.Combine(folder, "settings.json");
        var source = Path.Combine(folder, "scan.pdf");
        File.WriteAllText(source, "original");
        using var renamer = new RenameService(Path.Combine(folder, "history.json"));
        var model = new MainViewModel(settings) { Renamer = renamer };
        await model.AddDocumentsAsync([source]);
        var row = Assert.Single(model.Rows);
        row.Designation = "ПЭ.ВР—0711.200.00.000 СБ";
        row.DocumentName = "Корпус — сборка";
        Assert.Equal("ПЭ.ВР-0711.200.00.000 СБ", row.Designation);
        Assert.Equal("Корпус - сборка", row.DocumentName);
        Assert.Equal(row.Designation + "_Корпус - сборка.pdf", row.NewName);
        row.DocumentName = "  ";
        await model.ConfirmIncludedAsync();
        Assert.True(row.Confirmed);
        model.RequireName = true;
        Assert.False(row.Confirmed);
        await model.ConfirmAsync(row);
        Assert.Contains("снимите флажок «Требовать наименование»", row.Diagnostic);
        Assert.Equal(MoveStatus.Skipped, Assert.Single(renamer.Execute([row.Request])).Status);
        model.RequireName = false;
        await model.ConfirmAsync(row);
        Assert.True(row.Confirmed);
        await model.MoveAsync([row.Request]);
        Assert.Equal("ПЭ.ВР-0711.200.00.000 СБ.pdf", row.OriginalName);
        Assert.Equal("original", File.ReadAllText(row.Source));
    }

    [Fact]
    public async Task SavedNameRequirementAppliesToNewDocuments()
    {
        var settings = Path.Combine(folder, "settings.json");
        await new MainViewModel(settings) { RequireName = true }.SaveSettingsAsync();
        var model = new MainViewModel(settings);
        await model.LoadSettingsAsync();
        var source = Path.Combine(folder, "incoming.pdf");
        File.WriteAllText(source, "original");
        await model.AddDocumentsAsync([source]);
        var row = Assert.Single(model.Rows);
        row.Designation = "A-01";
        await model.ConfirmAsync(row);
        Assert.False(row.Confirmed);
        Assert.Contains("снимите флажок", row.Diagnostic);
        row.DocumentName = "Деталь";
        await model.ConfirmAsync(row);
        Assert.True(row.Confirmed);
        Assert.Equal("A-01_Деталь.pdf", row.NewName);
    }

    [Fact]
    public void MergeUsesAnAvailableTitleEvenWhenTheFirstPageHasNone()
    {
        var first = new DocumentRow("first.pdf") { Designation = "A", SheetNumberText = "1" };
        var next = new DocumentRow("next.pdf") { Designation = "A", SheetNumberText = "2", DocumentName = "Корпус" };
        var group = new MergeProposal(folder, "A", [first, next]);
        Assert.Equal("A_Корпус.pdf", group.FileName);
        next.DocumentName = "";
        Assert.Equal("A.pdf", group.FileName);
    }

    [Fact]
    public void RenameRequestsExcludeNoOpEditsAndKeepActualPageChanges()
    {
        var row = ConfirmedRow("unchanged.pdf");
        row.PageRotations[1] = 0;
        row.PageAlignments[1] = PageAlignment.Original;
        Assert.Null(row.Request.PageRotations);
        Assert.Null(row.Request.PageAlignments);
        row.PageRotations[2] = 1;
        row.PageAlignments[2] = new(.5, 1);
        Assert.Equal(2, Assert.Single(row.Request.PageRotations!).Key);
        Assert.Equal(2, Assert.Single(row.Request.PageAlignments!).Key);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangingCropOrientationDiscardsTheOldCropAndKeepsTextAndOtherPages(bool confirmed)
    {
        var row = ConfirmedRow("orientation.pdf");
        var crop = new PageCrop("А4", 210, 297, new(.05, .05, .9, .9), 0, false);
        row.PendingPageCrops[2] = crop;
        row.PageAlignments[1] = new(1.2, 1);
        if (confirmed) row.PageAlignments[1] = row.PageAlignments[1] with { Crop = crop };
        else row.PendingPageCrops[1] = crop;
        Assert.True(row.SetCropOrientation(1, horizontal: true));
        Assert.Contains(1, row.HorizontalCropPages);
        Assert.DoesNotContain(2, row.HorizontalCropPages);
        Assert.False(row.Confirmed);
        Assert.Equal("Проверить", row.Status);
        Assert.False(row.PendingPageCrops.ContainsKey(1));
        Assert.Same(crop, row.PendingPageCrops[2]);
        Assert.Null(row.PageAlignments[1].Crop);
        Assert.Equal(1.2, row.PageAlignments[1].Angle);
        Assert.Equal("A", row.Designation);
        Assert.Equal("PART", row.DocumentName);
        row.SetCropOrientation(1, horizontal: false);
        Assert.Empty(row.HorizontalCropPages);
    }

    [Fact]
    public void CropOrientationSurvivesFirstAnalysisAndIsClearedWhenPdfChanges()
    {
        var row = new DocumentRow(Path.Combine(folder, "orientation.pdf"));
        row.SetCropOrientation(1, horizontal: true);
        row.Apply(new(RecognitionStatus.Review, 1, [], "") { SourceHash = "first-version" });
        Assert.Contains(1, row.HorizontalCropPages);
        row.Apply(new(RecognitionStatus.Review, 1, [], "") { SourceHash = "first-version" });
        Assert.Contains(1, row.HorizontalCropPages);
        row.Apply(new(RecognitionStatus.Review, 1, [], "") { SourceHash = "changed-version" });
        Assert.Empty(row.HorizontalCropPages);
    }

    [Fact]
    public void ContinuationConfirmationAllowsNoNameAndStillValidatesEnteredFields()
    {
        var next = ConfirmedRow("next.pdf");
        next.Use(new("A", "", 1, 0, new(Area.Full, default), "PDF"));
        next.InMergeProposal = true;
        next.PendingPageCrops[1] = new("А4", 210, 297, new(.05, .05, .9, .9), 0, false);
        next.Designation = "A/";
        Assert.False(next.Confirm(next.SourceHash!));
        next.Designation = "A";
        next.DocumentName = "PART/";
        Assert.False(next.Confirm(next.SourceHash!));
        Assert.Single(next.PendingPageCrops);
        next.DocumentName = "";
        Assert.True(next.Confirm(next.SourceHash!));
        Assert.Empty(next.DocumentName);
        Assert.Empty(next.PendingPageCrops);
        Assert.NotNull(next.PageAlignments[1].Crop);
        next.InMergeProposal = false;
        Assert.True(next.Confirmed);
        Assert.Null(next.NameError);
        Assert.Equal("A.pdf", next.NewName);
    }

    [Fact]
    public void MergeNamePrefersAPageWithATitleAndAcceptsACompletelyUntitledGroup()
    {
        var first = ConfirmedRow("first.pdf");
        first.Designation = "AB-01";
        first.DocumentName = "";
        first.SheetNumberText = "1";
        var second = ConfirmedRow("second.pdf");
        second.Designation = "AB‒01";
        second.SheetNumberText = "2";
        var group = new MergeProposal(folder, first.Designation, [first, second]);
        Assert.Same(second, group.NamedSheet);
        Assert.Equal("AB-01_PART.pdf", group.FileName);
        Assert.True(group.CanMerge);
        second.DocumentName = "";
        Assert.Same(first, group.NamedSheet);
        Assert.Equal("AB-01.pdf", group.FileName);
        Assert.True(group.CanMerge);
    }

    [Fact]
    public void ChangingSeparatorUpdatesNamesAndRequestsWithoutLosingValidConfirmation()
    {
        var model = new MainViewModel();
        var row = ConfirmedRow("separator.pdf");
        model.Rows.Add(row);
        var originalRequest = row.Request;
        model.SeparatorInput = " - ";
        Assert.Null(model.SeparatorError);
        Assert.Equal("A - PART.pdf", row.NewName);
        Assert.True(row.Confirmed);
        Assert.Equal(" - ", row.Request.Separator);
        Assert.Equal("_", originalRequest.Separator);
        Assert.Equal("A - PART.pdf", Path.GetFileName(Assert.Single(RenameService.Preview([row.Request])).Target));
    }

    [Fact]
    public async Task NewDocumentsUseTheCurrentSeparatorIncludingSpaceOnlyValues()
    {
        var model = new MainViewModel { SeparatorInput = "   " };
        var file = Path.Combine(folder, "later.pdf");
        File.WriteAllText(file, "%PDF-original");
        await model.AddDocumentsAsync([file]);
        var row = Assert.Single(model.Rows);
        row.Designation = "A";
        row.DocumentName = "PART";
        Assert.Equal("A   PART.pdf", row.NewName);
        Assert.True(row.Confirm(RenameService.Hash(file)));
        Assert.Equal("   ", row.Request.Separator);
    }

    [Fact]
    public async Task InvalidSeparatorDraftKeepsTheLastValidNamesAndBlocksSaving()
    {
        var model = new MainViewModel();
        var row = ConfirmedRow("invalid-separator.pdf");
        model.Rows.Add(row);
        model.SeparatorInput = " - ";
        model.SeparatorInput = "A";
        Assert.NotNull(model.SeparatorError);
        Assert.Equal("A - PART.pdf", row.NewName);
        Assert.True(row.Confirmed);
        await model.MoveAsync([row.Request]);
        Assert.True(File.Exists(row.Source));
        Assert.Equal(model.SeparatorError, model.Message);
        model.SeparatorInput = "#";
        Assert.Null(model.SeparatorError);
        Assert.Equal("A#PART.pdf", row.NewName);
    }

    [Fact]
    public void SeparatorThatProducesAReservedWindowsNameRequiresCorrection()
    {
        var row = ConfirmedRow("reserved-separator.pdf");
        row.Designation = "CON";
        Assert.True(row.Confirm(row.SourceHash!));
        row.Separator = ".";
        Assert.False(row.Confirmed);
        Assert.Empty(row.NewName);
        Assert.Contains("зарезервированного", row.Diagnostic);
        row.Separator = "_";
        Assert.Equal("CON_PART.pdf", row.NewName);
        Assert.True(row.Confirm(row.SourceHash!));
    }

    [Fact]
    public async Task BatchAnalysisPreservesConfirmedValuesForUnchangedFiles()
    {
        var model = new MainViewModel { OcrEnabled = false };
        var row = ConfirmedRow("confirmed.pdf");
        model.Rows.Add(row);
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.True(row.Confirmed);
        Assert.Equal("PART", row.DocumentName);
        Assert.Null(row.Result);
    }

    [Fact]
    public async Task BatchAnalysisInvalidatesConfirmationWhenPdfChanged()
    {
        var model = new MainViewModel { OcrEnabled = false };
        var row = ConfirmedRow("changed.pdf");
        model.Rows.Add(row);
        File.AppendAllText(row.Source, "changed");
        await model.AnalyzeCommand.ExecuteAsync(null);
        Assert.False(row.Confirmed);
        Assert.Equal(RecognitionStatus.Error, row.Result?.Status);
    }

    [Fact]
    public async Task ExplicitAnalysisReprocessesOnlyTheRequestedDocumentEvenIfConfirmedAndExcluded()
    {
        var model = new MainViewModel { OcrEnabled = false };
        var target = ConfirmedRow("target.pdf");
        var other = ConfirmedRow("other.pdf");
        target.Included = false;
        model.Rows.Add(target);
        model.Rows.Add(other);
        await model.AnalyzeDocumentAsync(target);
        Assert.Equal(RecognitionStatus.Error, target.Result?.Status);
        Assert.False(target.Confirmed);
        Assert.True(other.Confirmed);
        Assert.Null(other.Result);
        Assert.Equal("PART", other.DocumentName);
    }

    [Fact]
    public async Task BatchConfirmationUsesSelectedRowsAndReportsFilesThatNeedReview()
    {
        var model = new MainViewModel();
        var missing = ConfirmedRow("missing.pdf");
        var changed = ConfirmedRow("changed.pdf");
        var invalid = ConfirmedRow("invalid.pdf");
        var valid = ConfirmedRow("valid.pdf");
        var unselected = ConfirmedRow("unselected.pdf");
        foreach (var row in new[] { missing, changed, invalid, valid, unselected }) model.Rows.Add(row);
        File.Delete(missing.Source);
        File.AppendAllText(changed.Source, "changed");
        invalid.DocumentName = "PART/01";
        valid.DocumentName = "PART 02";
        valid.Included = false;
        unselected.DocumentName = "PART 03";

        await model.ConfirmSelectedAsync([missing, changed, invalid, valid, valid]);

        Assert.True(valid.Confirmed);
        Assert.False(unselected.Confirmed);
        Assert.False(missing.Confirmed);
        Assert.Contains("версию исходного PDF", missing.Diagnostic);
        Assert.False(changed.Confirmed);
        Assert.Contains("PDF изменился", changed.Diagnostic);
        Assert.False(invalid.Confirmed);
        Assert.Contains("U+002F", invalid.Diagnostic);
        Assert.Equal("Подтверждено: 1 из 4. Требуют проверки: 3.", model.Message);
        Assert.Equal(100, model.Progress);
        Assert.False(model.Busy);
    }

    [Fact]
    public async Task RemovesAllSelectedRowsAndKeepsTheirPdfFiles()
    {
        var model = new MainViewModel();
        var paths = Enumerable.Range(1, 5).Select(i => Path.Combine(folder, $"leaf-{i}.pdf")).ToArray();
        foreach (var path in paths) File.WriteAllText(path, "%PDF-original");
        await model.AddDocumentsAsync(paths);
        var rows = model.Rows.ToArray();
        rows[0].Included = false;
        model.Selected = rows[2];

        model.RemoveDocuments(model.Rows.Where(row => row == rows[0] || row == rows[2]).Append(rows[0]));

        Assert.Equal(new[] { rows[1], rows[3], rows[4] }, model.Rows);
        Assert.Same(rows[3], model.Selected);
        Assert.Equal("Удалено из списка: 2.", model.Message);
        model.RemoveDocuments(model.Rows);
        Assert.Empty(model.Rows);
        Assert.Null(model.Selected);
        Assert.False(model.HasDocumentSources);
        Assert.All(paths, path => Assert.True(File.Exists(path)));
    }

    [Fact]
    public void SelectingRecognitionOrientsThePreviewAndRenameRequest()
    {
        var row = ConfirmedRow("rotated.pdf");
        row.Apply(new(RecognitionStatus.Review, 1,
            [new("A", "PART", 1, 3, new(new(.1, .2, .3, .1), new(.1, .4, .3, .1)), "OCR", .8)], "Review")
            { SourceHash = row.SourceHash });
        Assert.Equal(3, row.PageRotations[1]);
        Assert.Equal(3, row.Request.PageRotations![1]);
        Assert.False(row.Confirmed);
    }

    [Fact]
    public void RemovingDocumentTypeDoesNotExposeStrayPunctuationInRecognizedNames()
    {
        var row = ConfirmedRow("assembly.pdf");
        var candidate = new Candidate("A СБ", "Рама № 1! Сборочный чертёж", 1, 0, new(Area.Full, Area.Full), "OCR");
        row.Use(candidate);
        Assert.Equal("Рама № 1", row.DocumentName);
        Assert.Equal("Лист 1 · A СБ - Рама № 1", DocumentRow.CandidateLabel(candidate));
        Assert.Equal("A СБ_Рама № 1.pdf", row.NewName);
        Assert.Equal(row.NewName, Path.GetFileName(Assert.Single(RenameService.Preview([row.Request])).Target));
        row.DocumentName = "Рама (левая)";
        Assert.Equal("Рама (левая)", row.DocumentName);
    }

    [Fact]
    public void ShowsProductNameInTheRowAndRecognitionChoices()
    {
        var row = ConfirmedRow("assembly.pdf");
        var candidate = new Candidate("A СБ", "Корпус Сборочный чертёж", 1, 0, new(Area.Full, Area.Full), "OCR");
        row.Apply(new(RecognitionStatus.Review, 1, [candidate], "Review") { SourceHash = row.SourceHash });

        Assert.Equal("Корпус", row.DocumentName);
        Assert.Equal("Лист 1 · A СБ - Корпус", DocumentRow.CandidateLabel(Assert.Single(row.Candidates)));
        Assert.Equal("A СБ_Корпус.pdf", row.NewName);
        Assert.True(row.Confirm(row.SourceHash!));
        Assert.Equal(row.NewName, Path.GetFileName(Assert.Single(RenameService.Preview([row.Request])).Target));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeOnlyRecognitionCanBeConfirmedWithAnEmptyVisibleName(bool requireName)
    {
        var row = ConfirmedRow("specification.pdf");
        var typeOnly = new Candidate("A", "Спецификация", 1, 0, new(Area.Full, Area.Full), "OCR");
        row.RequireName = requireName;
        var missing = typeOnly with { Name = "", Page = 2 };
        row.Apply(new(RecognitionStatus.Review, 2, [typeOnly, missing], "Review") { SourceHash = row.SourceHash });

        row.Use(typeOnly);
        Assert.Empty(row.DocumentName);
        Assert.Equal("Лист 1 · A", DocumentRow.CandidateLabel(typeOnly));
        Assert.True(row.HasDocumentName);
        Assert.Contains("используется обозначение", row.Diagnostic);
        Assert.True(row.Confirm(row.SourceHash!));
        Assert.Equal("A.pdf", row.NewName);
        Assert.Equal(row.NewName, Path.GetFileName(Assert.Single(RenameService.Preview([row.Request])).Target));

        row.Use(missing);
        Assert.Empty(row.DocumentName);
        Assert.False(row.HasDocumentName);
        Assert.Equal(requireName ? "" : "A.pdf", row.NewName);
        Assert.Equal(!requireName, row.Confirm(row.SourceHash!));
    }

    [Fact]
    public void ConfirmationExplainsForbiddenCharactersAndAllowsCorrection()
    {
        var row = ConfirmedRow("invalid-name.pdf");
        row.DocumentName = "PART/01";
        Assert.False(row.Confirm(row.SourceHash!));
        Assert.Contains("U+002F", row.Diagnostic);
        Assert.Contains("Наименование", row.Diagnostic);
        row.DocumentName = "PART_01";
        Assert.True(row.Confirm(row.SourceHash!));
        Assert.Equal("A_PART_01.pdf", row.NewName);
    }

    public void Dispose() => Directory.Delete(folder, true);
}
