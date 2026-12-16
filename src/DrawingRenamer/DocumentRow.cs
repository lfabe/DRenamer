using CommunityToolkit.Mvvm.ComponentModel;

namespace DrawingRenamer;

public sealed partial class DocumentRow : ObservableObject
{
    public DocumentRow(string path) => Source = path;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OriginalName))]
    public partial string Source { get; set; }

    [ObservableProperty] public partial bool Included { get; set; } = true;
    public string Designation
    {
        get;
        set
        {
            if (!SetProperty(ref field, DrawingAnalyzer.NormalizeDashes(value))) return;
            OnPropertyChanged(nameof(HasDesignation));
            CheckDesignation();
            Edited();
        }
    } = "";
    private IReadOnlyList<DesignationMask> masks = [];
    public bool HasDesignation => !string.IsNullOrWhiteSpace(Designation);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDesignationWarning))]
    public partial string? DesignationWarning { get; private set; }
    public bool HasDesignationWarning => DesignationWarning is not null;

    internal void SetMasks(IReadOnlyList<DesignationMask> value)
    {
        masks = value;
        CheckDesignation();
    }
    private void CheckDesignation() => DesignationWarning = DesignationMask.Warning(Designation, masks);
    public string DocumentName
    {
        get;
        set { if (SetProperty(ref field, DrawingAnalyzer.NormalizeDashes(value))) Edited(); }
    } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueStatus))]
    public partial string Status { get; set; } = "В очереди";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueNewName))]
    public partial string NewName { get; set; } = "";
    [ObservableProperty] public partial string Diagnostic { get; set; } = "";
    [ObservableProperty] public partial bool Confirmed { get; set; }
    [ObservableProperty] public partial string Separator { get; set; } = "_";
    [ObservableProperty] public partial bool RequireName { get; set; }
    [ObservableProperty] public partial string SheetNumberText { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueNewName), nameof(QueueStatus), nameof(ShowBranchContinuation))]
    public partial bool InMergeProposal { get; set; }
    [ObservableProperty] public partial bool ManuallyAssigned { get; set; }
    [ObservableProperty] public partial bool IsQueueDropTarget { get; set; }
    [ObservableProperty] public partial bool MergeEnabled { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBranchContinuation))]
    public partial bool IsGroupTail { get; set; }

    public bool IsMergeHeader => MergeProposal is not null;
    public bool IsFile => !IsMergeHeader;
    public string QueueStatus => IsFile && !InMergeProposal ? Status : "";
    public string QueueNewName => InMergeProposal ? "" : NewName;
    public bool ShowBranchContinuation => InMergeProposal && !IsGroupTail;
    public string RemoveQueueLabel => IsMergeHeader ? "Удалить группу из списка" : "Удалить из списка";
    public string GroupLabel => $"{(MergeExpanded || SearchExpanded ? "▾" : "▸")}  {MergeProposal?.Label}";
    public bool CanToggleMerge => !SearchExpanded;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GroupLabel), nameof(CanToggleMerge))]
    public partial bool SearchExpanded { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GroupLabel))]
    internal partial bool MergeExpanded { get; set; }
    internal MergeProposal? MergeProposal { get; set; }
    internal void UpdateMergeHeader(MergeProposal proposal)
    {
        MergeProposal = proposal;
        Source = proposal.Label;
        Diagnostic = proposal.CanMerge ? "Сохранить листы этой группы в один PDF"
            : $"Проверьте имя и номера листов группы. {proposal.OrderDiagnostic}".TrimEnd();
        OnPropertyChanged(nameof(GroupLabel));
    }
    internal bool MergeEligible { get; set; }
    internal int AnalyzedPageCount { get; set; }
    internal int? SheetNumber => int.TryParse(SheetNumberText.Trim(), out var number) && number > 0 ? number : null;

    public string OriginalName => Path.GetFileName(Source);
    public RecognitionResult? Result { get; private set; }
    public string? SourceHash { get; private set; }
    public Candidate? SelectedCandidate { get; private set; }
    public IReadOnlyList<Candidate> Candidates => Result?.Candidates ?? [];
    public Dictionary<int, int> PageRotations { get; } = [];
    internal Dictionary<int, PageAlignment> PageAlignments { get; } = [];
    internal Dictionary<int, PageCrop> PendingPageCrops { get; } = [];
    internal HashSet<int> HorizontalCropPages { get; } = [];

    internal bool SetCropOrientation(int page, bool horizontal)
    {
        var changed = horizontal ? HorizontalCropPages.Add(page) : HorizontalCropPages.Remove(page);
        if (!changed) return false;
        var hadCrop = PendingPageCrops.Remove(page);
        if (PageAlignments.TryGetValue(page, out var alignment) && alignment.Crop is not null)
        {
            var leveling = alignment with { Crop = null };
            if (leveling == PageAlignment.Original) PageAlignments.Remove(page);
            else PageAlignments[page] = leveling;
            hadCrop = true;
        }
        if (hadCrop)
        {
            Confirmed = false;
            Status = "Проверить";
            Diagnostic = "Ориентация обрезки изменена. Найдите границу заново и проверьте контур.";
        }
        return hadCrop;
    }
    internal IReadOnlyDictionary<int, PageAlignment>? AvailableAlignments { get; private set; }
    internal void SetAvailableAlignments(IReadOnlyDictionary<int, PageAlignment>? alignments)
    {
        AvailableAlignments = alignments;
        OnPropertyChanged(nameof(AvailableAlignments));
    }
    internal bool HasDocumentName => !string.IsNullOrWhiteSpace(NameForRename);
    public RenameRequest Request => new(Source, Designation, NameForRename)
    {
        Separator = Separator,
        RequireName = RequireName,
        ExpectedHash = SourceHash ?? throw new InvalidOperationException("Сначала подтвердите версию PDF."),
        PageRotations = PageRotations.Any(edit => edit.Value != 0)
            ? PageRotations.Where(edit => edit.Value != 0).ToDictionary() : null,
        PageAlignments = PageAlignments.Any(edit => edit.Value != PageAlignment.Original)
            ? PageAlignments.Where(edit => edit.Value != PageAlignment.Original).ToDictionary() : null
    };
    public string? NameError
    {
        get
        {
            RenameService.FileName(Designation, NameForRename, Separator, out var error, RequireName);
            return error;
        }
    }

    // Rename validation uses the original title to recognize a document whose title contains only its type.
    private string NameForRename => SelectedCandidate is { } candidate &&
        DocumentName == (candidate.NameWithoutDocumentType ?? "") ? candidate.Name : DocumentName;

    public void Apply(RecognitionResult result)
    {
        if (SourceHash != result.SourceHash)
        {
            if (SourceHash is not null) HorizontalCropPages.Clear();
            PageRotations.Clear();
            PageAlignments.Clear();
            PendingPageCrops.Clear();
        }
        MergeEligible = false;
        SheetNumberText = "";
        SourceHash = result.SourceHash;
        Result = result;
        AnalyzedPageCount = result.PageCount;
        SetAvailableAlignments(result.PageAlignments);
        SelectedCandidate = null;
        Designation = "";
        DocumentName = "";
        if (result.Candidates.Count == 1) Use(result.Candidates[0]);
        var error = result.Candidates.Count == 1 ? NameError : null;
        Confirmed = SourceHash is not null && result.Status == RecognitionStatus.Ready && result.Candidates.Count == 1 && error is null;
        if (result.Candidates is [{ Regions.Name.IsValid: false }])
            Diagnostic = result.Diagnostic;
        else if (error is not null)
            Diagnostic = error;
        else if (result.Candidates.Count != 1 || result.Candidates[0].OcrConfidence is null)
            Diagnostic = result.Diagnostic;
        Status = result.Status switch
        {
            RecognitionStatus.Ready when Confirmed => "Готово",
            RecognitionStatus.Error => "Ошибка",
            RecognitionStatus.Missing => "Не распознано",
            _ => "Проверить"
        };
        OnPropertyChanged(nameof(Candidates));
    }

    public void Use(Candidate candidate)
    {
        if (candidate.Turn != PageRotations.GetValueOrDefault(candidate.Page))
            PendingPageCrops.Remove(candidate.Page);
        if (candidate.SheetNumber is { } number) SheetNumberText = number.ToString();
        SelectedCandidate = candidate;
        if (candidate.Turn == 0) PageRotations.Remove(candidate.Page);
        else PageRotations[candidate.Page] = candidate.Turn;
        Designation = candidate.Designation;
        DocumentName = candidate.NameWithoutDocumentType ?? "";
        Edited();
        var source = candidate.OcrConfidence is { } confidence ? $"Лист {candidate.Page} · OCR {confidence:P0}." : $"Лист {candidate.Page} ·";
        var guidance = string.IsNullOrWhiteSpace(DocumentName)
            ? "Для имени файла используется обозначение."
            : "Проверьте обе графы.";
        Diagnostic = NameError ?? $"{source} {guidance}";
        OnPropertyChanged(nameof(HasDocumentName));
    }

    internal static string CandidateLabel(Candidate candidate)
    {
        var label = $"Лист {candidate.Page} · {candidate.Designation}";
        return candidate.NameWithoutDocumentType is { Length: > 0 } name ? $"{label} - {name}" : label;
    }

    internal void ApplySavedPageEdits(IReadOnlyDictionary<int, int>? rotations,
        IReadOnlyDictionary<int, PageAlignment>? alignments, string hash)
    {
        SourceHash = hash;
        if (rotations is not null) PageRotations.Clear();
        if (alignments is not null) PageAlignments.Clear();
        PendingPageCrops.Clear();
        SetAvailableAlignments(null);
        if (Result is { } result) Result = result with { SourceHash = hash, PageAlignments = null,
            Candidates = result.Candidates.Where(candidate => alignments?.ContainsKey(candidate.Page) != true).Select(Rotate).ToArray() };
        if (SelectedCandidate is { } selected)
            SelectedCandidate = alignments?.ContainsKey(selected.Page) == true ? null : Rotate(selected);

        Candidate Rotate(Candidate candidate)
        {
            if (rotations?.TryGetValue(candidate.Page, out var turns) != true) return candidate;
            var regions = candidate.Regions;
            return candidate with
            {
                Turn = (candidate.Turn + 4 - turns) % 4,
                Regions = new(regions.Designation.Rotate(turns), regions.Name.Rotate(turns), regions.TitleBlock?.Rotate(turns))
            };
        }
    }

    internal void RefreshSavedPreview() => OnPropertyChanged(nameof(Source));

    public bool ObserveVersion(string? hash)
    {
        if (hash is null)
        {
            Confirmed = false;
            Status = "Проверить";
            Diagnostic = "Не удалось проверить версию исходного PDF.";
            return false;
        }
        if (SourceHash is null || SourceHash == hash)
        {
            SourceHash = hash;
            return true;
        }
        InvalidateVersion(hash);
        return false;
    }

    public void InvalidateVersion(string? hash = null) =>
        Apply(new(RecognitionStatus.Review, 0, [], "PDF изменился. Проверьте графы заново.") { SourceHash = hash });

    public bool Confirm(string hash, DocumentRow? namedSheet = null)
    {
        if (!ObserveVersion(hash)) return false;
        var name = InMergeProposal && !HasDocumentName && SelectedCandidate?.Regions.Name.IsValid == false
            ? namedSheet?.NameForRename ?? NameForRename : NameForRename;
        RenameService.FileName(Designation, name, Separator, out var error, RequireName);
        Confirmed = error is null;
        Status = Confirmed ? "Подтверждено" : "Проверить";
        Diagnostic = error ?? "Значения проверены.";
        if (Confirmed && PendingPageCrops.Count > 0)
        {
            foreach (var (page, crop) in PendingPageCrops)
                PageAlignments[page] = PageAlignments.GetValueOrDefault(page, PageAlignment.Original) with { Crop = crop };
            PendingPageCrops.Clear();
            RefreshSavedPreview();
        }
        return Confirmed;
    }

    partial void OnRequireNameChanged(bool value)
    {
        if (!HasDocumentName && (Status == "Проверить" || Confirmed || !string.IsNullOrWhiteSpace(Designation)))
            RefreshName();
    }

    partial void OnInMergeProposalChanged(bool value)
    {
        if (!value && Confirmed && NameError is not null) Edited();
    }

    partial void OnSeparatorChanged(string value) => RefreshName();

    private void RefreshName()
    {
        NewName = RenameService.FileName(Designation, NameForRename, Separator, out var error, RequireName) ?? "";
        if (Confirmed && error is not null)
        {
            Confirmed = false;
            Status = "Проверить";
        }
        Diagnostic = error ?? (Confirmed ? "Значения проверены." : "Подтвердите введённые значения.");
    }

    private void Edited()
    {
        Confirmed = false;
        var name = RenameService.FileName(Designation, NameForRename, Separator, out var error, RequireName);
        NewName = name ?? "";
        Status = "Проверить";
        Diagnostic = error ?? "Подтвердите введённые значения.";
    }
}

internal sealed class MergeProposal(string folder, string designation, DocumentRow[] pages)
{
    public string Folder { get; } = folder;
    public string Designation { get; } = designation;
    public string Key => MakeKey(Folder, Designation);
    public DocumentRow[] Pages { get; } = pages;
    public DocumentRow[] Ordered => Pages.OrderBy(page => page.SheetNumber ?? int.MaxValue).ToArray();
    public DocumentRow? NamedSheet => Ordered.Where(page => page.NewName.Length > 0 &&
        string.Equals(MakeKey(Folder, page.Designation), Key, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(page => !string.IsNullOrWhiteSpace(page.DocumentName)).FirstOrDefault();
    public string? FileName
    {
        get
        {
            if (NamedSheet?.NewName is not { } name) return null;
            var target = Path.Combine(Folder, name);
            if (!Pages.Any(page => string.Equals(page.Source, target, StringComparison.OrdinalIgnoreCase))) return name;
            var merged = Path.GetFileNameWithoutExtension(name) + "_объединено.pdf";
            return merged.Length <= 255 ? merged : null;
        }
    }
    public string Label => FileName ?? $"{Designation}.pdf";
    public bool CanMerge => FileName is not null && Ordered.Select(page => page.SheetNumber)
        .SequenceEqual(Enumerable.Range(1, Pages.Length).Select(number => (int?)number));

    public string OrderDiagnostic
    {
        get
        {
            var duplicates = Pages.Where(row => row.SheetNumber.HasValue).GroupBy(row => row.SheetNumber)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            return string.Join("; ", Pages.Select(row =>
            {
                var problem = row.SheetNumber switch
                {
                    null => "номер листа не указан или некорректен",
                    var number when number > Pages.Length => $"укажите номер в диапазоне 1…{Pages.Length}",
                    var number when duplicates.Contains(number) => $"номер листа {number} повторяется",
                    _ => null
                };
                return problem is null ? null : $"{row.OriginalName}: {problem}";
            }).Where(problem => problem is not null));
        }
    }

    internal static string MakeKey(string folder, string designation) =>
        $"{folder}\0{DrawingAnalyzer.NormalizeDesignation(designation)}";
}
