using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;

namespace DrawingRenamer;

public enum RecognitionStatus { Ready, Review, Missing, Error }

public sealed record RecognitionOptions(bool OcrEnabled = true, string Languages = "rus+eng",
    IReadOnlyList<TitleTemplate>? Templates = null)
{
    public bool ReadSheetNumber { get; init; }
    public bool DetectPageAlignment { get; init; }
    public IReadOnlyDictionary<string, IReadOnlySet<int>>? SavedPageAlignments { get; init; }
}
public sealed record Candidate(string Designation, string Name, int Page, int Turn, FieldRegions Regions,
    string Method, double? OcrConfidence = null, bool Verified = false)
{
    public string? NameWithoutDocumentType => DocumentTypeName.ForFileName(Name) is { } title
        ? DrawingAnalyzer.TrimTitleEdges(title) : null;
    public int? SheetNumber { get; init; }
    internal double? OcrScore { get; init; }
    internal double NameOcrScore { get; init; }
    internal TitleTemplate? Template { get; init; }
    internal bool DesignationFromOcr { get; init; }
    internal DesignationReading? OcrDesignationReading { get; init; }
}
internal readonly record struct DesignationReading(double Confidence, double Score, bool PreferEnglish)
{
    internal static DesignationReading FromOcr(string designation, double confidence, double score) =>
        new(confidence, score, designation.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z') &&
            !designation.Any(c => c is >= '\u0400' and <= '\u052f'));
}
public sealed record RecognitionResult(RecognitionStatus Status, int PageCount, IReadOnlyList<Candidate> Candidates,
    string Diagnostic)
{
    internal int FailedPageCount { get; init; } // Timing eligibility only, never changes recognition status.
    internal bool HadTimingFallback { get; init; }
    public string? SourceHash { get; init; }
    public IReadOnlyDictionary<int, PageAlignment>? PageAlignments { get; init; }
    public IReadOnlyDictionary<int, int>? PageTurns { get; init; }
}

public sealed class DrawingAnalyzer(DiagnosticLog? log = null)
{
    private readonly PdfRenderer renderer = new();

    public RecognitionResult Analyze(string path, RecognitionOptions options, CancellationToken token)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        log?.Info("Recognition", $"Started. Source={path}; OCR={options.OcrEnabled}; Languages={options.Languages}");
        var matches = new List<Candidate>();
        var continuations = new List<Candidate>();
        var incomplete = new List<Candidate>();
        var sheetLayouts = new List<LocatedTitle>();
        var layoutTurns = new List<(int Page, int Turn)>();
        var pageAlignments = options.DetectPageAlignment ? new Dictionary<int, PageAlignment>() : null;
        var recognitionViews = new Dictionary<int, (PageAlignment Alignment, double Width, double Height)>();
        var pages = 0;
        var failed = 0;
        bool hadTimingFallback = false;
        var locatedTitle = false;
        string? failure = null;
        var ocr = new PpOcrReader(options.Languages);
        var templates = options.Templates ?? TitleTemplate.Defaults;
        string? sourceHash;
        try
        {
            token.ThrowIfCancellationRequested();
            using var input = File.OpenRead(path);
            sourceHash = RenameService.Hash(input);
            var alreadyAligned = options.SavedPageAlignments?.GetValueOrDefault(sourceHash);
            input.Position = 0;
            using var document = OpenTextDocument(input, options.OcrEnabled);
            pages = document?.NumberOfPages ?? renderer.CountPages(input, token);
            for (var number = 1; number <= pages; number++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var page = document?.GetPage(number);
                    var sheet = page is null ? null : new PdfSheet(page);
                    var (width, height) = page is null ? renderer.PageSize(input, number, token) : (page.Width, page.Height);
                    Raster? scan = null;
                    Raster? raster = null;
                    var recognitionAlignment = PageAlignment.Original;
                    var isScan = page is null || page.NumberOfImages > 0;
                    if (pageAlignments is not null || options.OcrEnabled && isScan)
                    {
                        try
                        {
                            raster = renderer.Render(path, number, Area.Full, 2300, token);
                            if (PdfRenderer.FindPageAlignment(raster, width, height, templates, token) is { } alignment)
                            {
                                if (alreadyAligned?.Contains(number) == true) alignment = PageAlignment.Original;
                                pageAlignments?.Add(number, alignment);
                                // Estimated geometry is for operator review; keep the proven OCR view unchanged.
                                if (options.OcrEnabled && isScan && !alignment.IsEstimated && alignment != PageAlignment.Original)
                                {
                                    recognitionAlignment = alignment;
                                    recognitionViews[number] = (alignment, width, height);
                                    raster = renderer.Render(path, number, Area.Full, 2300, token, 0, alignment);
                                    sheet = null;
                                }
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
                        {
                            hadTimingFallback = true;
                            log?.Warning("Recognition", $"Alignment detection failed. Source={path}; Page={number}", ex);
                        }
                    }
                    var found = Find(sheet?.Lines(token) ?? [], width, height, templates, token).ToList();
                    ScanTitle[]? fittedScans = null;
                    if (found.Count == 0 && options.OcrEnabled)
                    {
                        raster ??= renderer.Render(path, number, Area.Full, 2300, token);
                        var rasterLines = raster.FindLines(Area.Full, token).ToArray();
                        found.AddRange(Find(rasterLines, width, height, templates, token));
                        if (page is null || page.NumberOfImages > 0) scan = raster;
                    }
                    layoutTurns.AddRange(found.Where(title => title.Verified).Select(title => (number, title.Turn)));
                    if (options.ReadSheetNumber && pages == 1) sheetLayouts.AddRange(found);
                    if (found.FirstOrDefault(title => title.IsContinuation) is { } continuation)
                    {
                        locatedTitle = true;
                        var candidate = ReadText(sheet, number, continuation.Regions, continuation.Turn, false)
                            with { Template = continuation.Template };
                        if (candidate.Designation.Length == 0 && options.OcrEnabled)
                            candidate = ReadOcr(path, candidate, ocr, token, alignment: recognitionAlignment);
                        if (candidate.Designation.Length > 0 && (candidate.OcrConfidence is null or >= .35))
                            continuations.Add(candidate);
                        continue;
                    }
                    var verified = found.Count != 0;
                    locatedTitle |= verified;
                    if (!verified)
                    {
                        for (var turn = 0; turn < 4; turn++)
                        foreach (var template in templates)
                        {
                            var (w, h) = (turn & 1) == 0 ? (width, height) : (height, width);
                            if (TitleLocator.Guess(template, w, h, turn) is { } guess) found.Add(guess);
                        }
                    }
                    // A cell or group of cells inside a larger stamp cannot identify the document.
                    foreach (var location in found)
                    {
                        token.ThrowIfCancellationRequested();
                        var frame = location.PageFrame;
                        if (location.Verified && found.Any(other => ContainsSmallerStamp(other.PageFrame, frame)))
                            continue;
                        if (location.Verified && TitleTemplate.Defaults.Contains(location.Template) &&
                            found.Any(other => !TitleTemplate.Defaults.Contains(other.Template) &&
                                other.Turn == location.Turn && TitleLocator.SameFrame(other.Frame, location.Frame)))
                            continue;
                        var regions = location.Regions;
                        var candidate = ReadText(sheet, number, regions, location.Turn, location.Verified)
                            with { Template = location.Template };
                        if (!location.Verified && location.Template.PageTurn is null)
                        {
                            if (LooksLikeGuessedPair(candidate)) matches.Add(candidate);
                            continue;
                        }

                        if (!HasBothFields(candidate) && options.OcrEnabled)
                        {
                            var recognized = ReadOcr(path, candidate, ocr, token, alignment: recognitionAlignment);
                            if (scan is not null && candidate.Name.Length == 0 && recognized.OcrConfidence < .92)
                            {
                                fittedScans ??= ScanTitleLocator.Find(scan, width, height, templates,
                                    turn => renderer.Render(path, number, Area.Full, 2300, token, turn, recognitionAlignment), token).ToArray();
                                var fitted = fittedScans.FirstOrDefault(s => s.Turn == location.Turn && s.Template == location.Template &&
                                    s.Regions.TitleBlock is { } block && TitleLocator.SameFrame(block, location.PageFrame));
                                if (fitted is not null)
                                {
                                    var retry = ReadOcr(path, recognized with { Name = "",
                                        Regions = fitted.Regions with { Designation = recognized.Regions.Designation } }, ocr, token, fitted, recognitionAlignment);
                                    if (retry.NameOcrScore > recognized.NameOcrScore && ValidRecognizedPair("А", retry.Name))
                                        recognized = retry;
                                }
                            }
                            if (recognized.OcrConfidence >= .35)
                                candidate = recognized;
                        }
                        if (HasBothFields(candidate))
                            matches.Add(!ValidRecognizedPair(candidate.Designation, candidate.Name)
                                ? candidate with { Verified = false } : candidate);
                        else if (candidate.Designation.Length > 0 || candidate.Name.Length > 0)
                            incomplete.Add(candidate with { Verified = false });
                    }
                    if (scan is not null)
                    {
                        var fittedMatches = new List<Candidate>();
                        foreach (var stamp in (fittedScans ?? ScanTitleLocator.Find(scan, width, height, templates,
                            turn => renderer.Render(path, number, Area.Full, 2300, token, turn, recognitionAlignment), token))
                            .DistinctBy(s => (s.Regions, s.Turn, s.Slope)))
                        {
                            layoutTurns.Add((number, stamp.Turn));
                            if (options.ReadSheetNumber && pages == 1 && stamp.Regions.TitleBlock is { } bounds)
                                sheetLayouts.Add(new(stamp.Template, bounds.Rotate(stamp.Turn), stamp.Turn, true));
                            var candidate = ReadText(sheet, number, stamp.Regions, stamp.Turn, false)
                                with { Template = stamp.Template };
                            locatedTitle = true;
                            if (!HasBothFields(candidate)) candidate = ReadOcr(path, candidate, ocr, token, stamp, recognitionAlignment);
                            if (!stamp.Template.Title.IsValid)
                            {
                                if (candidate.Designation.Length > 0 && candidate.OcrConfidence is not < .35)
                                    continuations.Add(candidate);
                                continue;
                            }
                            // Preserve separators already read from this same stamp; never invent missing digits or dots.
                            var sameStamp = matches.Where(c => c.Page == number && c.Turn == candidate.Turn &&
                                c.Regions.TitleBlock is { } previous && stamp.Regions.TitleBlock is { } fitted &&
                                TitleLocator.SameFrame(previous, fitted) &&
                                c.Designation.Replace(".", "") == candidate.Designation.Replace(".", "")).ToArray();
                            var punctuated = sameStamp.Where(c => ValidRecognizedPair(c.Designation, candidate.Name))
                                .MaxBy(c => c.Designation.Count(ch => ch == '.'));
                            if (punctuated is not null && punctuated.Designation.Count(ch => ch == '.') >
                                candidate.Designation.Count(ch => ch == '.'))
                                candidate = candidate with { Designation = punctuated.Designation,
                                    DesignationFromOcr = punctuated.DesignationFromOcr,
                                    Regions = candidate.Regions with { Designation = punctuated.Regions.Designation } };
                            var clearerName = sameStamp.Where(c => c.Template?.Title == stamp.Template.Title &&
                                ValidRecognizedPair(candidate.Designation, c.Name))
                                .MaxBy(c => c.NameOcrScore);
                            if (clearerName is not null && clearerName.NameOcrScore > candidate.NameOcrScore + .02)
                                candidate = candidate with { Name = clearerName.Name,
                                    Regions = candidate.Regions with { Name = clearerName.Regions.Name },
                                    OcrConfidence = Math.Min(candidate.OcrConfidence ?? 1, clearerName.OcrConfidence ?? 1),
                                    OcrScore = candidate.OcrScore - candidate.NameOcrScore + clearerName.NameOcrScore,
                                    NameOcrScore = clearerName.NameOcrScore };
                            if (candidate.OcrConfidence is not < .35 &&
                                ValidRecognizedPair(candidate.Designation, candidate.Name))
                                fittedMatches.Add(candidate);
                        }
                        if (fittedMatches.Count > 0)
                        {
                            matches.RemoveAll(c => c.Page == number && c.OcrConfidence is not null);
                            matches.AddRange(fittedMatches);
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    log?.Warning("Recognition", $"Page failed. Source={path}; Page={number}", ex);
                    failed++;
                    failure = Diagnostic(ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
            log?.Info("Recognition", $"Cancelled. Source={path}; ElapsedMs={clock.ElapsedMilliseconds}");
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log?.Error("Recognition", $"Failed. Source={path}; Pages={pages}; ElapsedMs={clock.ElapsedMilliseconds}", ex);
            return new(RecognitionStatus.Error, pages, [], Diagnostic(ex));
        }
        // A readable scan stamp takes precedence over OCR noise from other tables on that page.
        var readableScanPages = matches.Where(c => c.OcrConfidence is not null &&
            ValidRecognizedPair(c.Designation, c.Name)).Select(c => c.Page).ToHashSet();
        matches.RemoveAll(c => c.OcrConfidence is not null && readableScanPages.Contains(c.Page) &&
            !ValidRecognizedPair(c.Designation, c.Name));
        var scanReadings = matches.Where(c => c.OcrConfidence is not null && c.Regions.TitleBlock is not null)
            .GroupBy(c => (c.Page, c.Turn, c.Regions.TitleBlock))
            .Select(g => g.MaxBy(c => (c.OcrScore ?? c.OcrConfidence ?? 0,
                c.Designation.Count(ch => ch == '.')))!).ToHashSet();
        matches.RemoveAll(c => c.OcrConfidence is not null && c.Regions.TitleBlock is not null && !scanReadings.Contains(c));
        var continuationOnly = matches.Count == 0 && incomplete.Count == 0 && continuations.Count != 0;
        var candidates = matches.Count != 0 ? matches : incomplete.Count != 0 ? incomplete : continuations;
        var pairs = candidates.Select(CorrectAssemblySuffix).GroupBy(c => (c.Designation, c.Name)).Select(g =>
            g.OrderByDescending(c => c.Verified).ThenByDescending(c => c.OcrConfidence).First()).ToArray();
        if (options.ReadSheetNumber && pages == 1 && pairs.Length > 0)
        {
            try
            {
                using var input = File.OpenRead(path);
                if (sourceHash == RenameService.Hash(input))
                {
                    input.Position = 0;
                    using var document = OpenTextDocument(input, options.OcrEnabled);
                    var alignment = recognitionViews.TryGetValue(1, out var view) ? view.Alignment : PageAlignment.Original;
                    var sheet = document is null || alignment != PageAlignment.Original ? null : new PdfSheet(document.GetPage(1));
                    for (var i = 0; i < pairs.Length; i++)
                        pairs[i] = pairs[i] with { SheetNumber = ReadSheetNumber(path, pairs[i], sheetLayouts, sheet, options.OcrEnabled, ocr, token, alignment) };
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or PdfDocumentFormatException)
            {
                hadTimingFallback = true;
                log?.Warning("Recognition", $"Sheet number unavailable. Source={path}", ex);
            }
        }
        var status = pairs.Length switch
        {
            0 when failed == pages && failed > 0 => RecognitionStatus.Error,
            0 => RecognitionStatus.Missing,
            1 when pairs[0].Verified && failed == 0 => RecognitionStatus.Ready,
            _ => RecognitionStatus.Review
        };
        var diagnostic = status switch
        {
            RecognitionStatus.Ready => "Графы подтверждены геометрией штампа.",
            _ when failed > 0 => $"Страниц с ошибкой: {failed} из {pages}. {failure}",
            _ when pairs.Length > 1 => "Найдено несколько пар. Выберите правильный вариант.",
            _ when continuationOnly => "Найден штамп последующего листа. На этом листе есть только обозначение.",
            RecognitionStatus.Review => "Проверьте предложенные значения перед переименованием.",
            _ when locatedTitle => "Штамп найден, но графы не прочитаны. Заполните пустые графы вручную или выделите текст на листе.",
            _ => "Графы не распознаны. Выделите их на листе или введите данные."
        };
        if (pageAlignments is not null && pageAlignments.Count < pages)
            diagnostic += " Основная рамка найдена не на всех листах при оценке наклона. Проверьте обрезку на исходном изображении.";
        if (pageAlignments?.Values.Any(alignment => alignment.IsEstimated) == true)
            diagnostic += " Наклон определён по сохранившимся сторонам основной рамки. Проверьте выравнивание и обрезку; текст прочитан с исходного изображения.";
        pairs = pairs.Select(candidate =>
        {
            if (!recognitionViews.TryGetValue(candidate.Page, out var view)) return candidate;
            var inverse = new PageAlignment(-view.Alignment.Angle, 1 / view.Alignment.Scale);
            Area Map(Area area) => area.IsValid ? inverse.Bounds(area, view.Width, view.Height) : default;
            var regions = candidate.Regions;
            return candidate with { Regions = new(Map(regions.Designation), Map(regions.Name),
                regions.TitleBlock is { } block ? Map(block) : null) };
        }).ToArray();
        log?.Info("Recognition", $"Completed. Source={path}; Status={status}; Pages={pages}; FailedPages={failed}; Candidates={pairs.Length}; ElapsedMs={clock.ElapsedMilliseconds}; {diagnostic}");
        var pageTurns = matches.Concat(continuations).Concat(incomplete).GroupBy(candidate => candidate.Page)
            .Where(group => group.Select(candidate => candidate.Turn).Distinct().Count() == 1)
            .ToDictionary(group => group.Key, group => group.First().Turn);
        foreach (var group in layoutTurns.GroupBy(layout => layout.Page).Where(group => group.Select(layout => layout.Turn).Distinct().Count() == 1))
            pageTurns.TryAdd(group.Key, group.First().Turn);
        return new(status, pages, pairs, diagnostic) { FailedPageCount = failed, HadTimingFallback = hadTimingFallback, SourceHash = sourceHash, PageAlignments = pageAlignments, PageTurns = pageTurns };
    }

    private int? ReadSheetNumber(string path, Candidate candidate, IReadOnlyList<LocatedTitle> layouts,
        PdfSheet? sheet, bool useOcr, PpOcrReader ocr, CancellationToken token, PageAlignment alignment)
    {
        if (candidate.Regions.TitleBlock is not { } frame) return null;
        var template = candidate.Template;
        if (template?.Name.StartsWith("ЕСКД,", StringComparison.Ordinal) != true)
        {
            // A fitted scan can match both ESKD and SPDS outlines for the same stamp.
            var alternative = layouts.FirstOrDefault(item => item.Verified && item.Turn == candidate.Turn &&
                item.Template.Name.StartsWith("ЕСКД,", StringComparison.Ordinal) && TitleLocator.SameFrame(item.PageFrame, frame));
            if (alternative is null) return null;
            template = alternative.Template;
            frame = alternative.PageFrame;
        }
        // Graph 7 (sheet number) within the ESKD title block, in millimetres.
        var area = template.Name switch
        {
            "ЕСКД, форма 1" => Cell(135, 35, 20, 5),
            "ЕСКД, форма 2" => Cell(150, 20, 15, 5),
            "ЕСКД, форма 2а/2б" => Cell(template.Designation.X < .1 ? 0 : 175, 5, 10, 10),
            _ => default
        };
        if (!area.IsValid) return null;
        var number = sheet is null ? null : Parse(sheet.Read(area, candidate.Turn));
        if (number is not null || !useOcr) return number;
        var uprightFrame = frame.Rotate(candidate.Turn);
        var stamp = renderer.Render(path, candidate.Page, uprightFrame, 2200, token, candidate.Turn, alignment);
        var raster = stamp.ReadScanField(area.Rotate(candidate.Turn).Inset(.08), uprightFrame, 0, filterAnnotations: false);
        var reading = ocr.Read(raster, 0, token, preferEnglish: true, singleLine: true);
        return reading.Confidence >= .65 ? Parse(reading.Text) : null;

        Area Cell(double x, double y, double width, double height) =>
            new Area(x / template.WidthMm, y / template.HeightMm, width / template.WidthMm, height / template.HeightMm)
                .Inside(frame.Rotate(candidate.Turn)).Rotate(-candidate.Turn);
        static int? Parse(string value)
        {
            var digits = Regex.Match(value.Trim(), @"\A(?:(?:лист|стр\.?)\s*)?([0-9]{1,5})\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return digits.Success && int.TryParse(digits.Groups[1].Value, out var result) && result > 0 ? result : null;
        }
    }

    public Candidate ReadRegions(string path, int page, FieldRegions regions, int turn,
        RecognitionOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!regions.Designation.IsValid || regions.Name != default && !regions.Name.IsValid)
            throw new ArgumentException("Укажите графу «Обозначение». Наименование можно не выделять.", nameof(regions));
        using var input = File.OpenRead(path);
        using var document = OpenTextDocument(input, options.OcrEnabled);
        var ocr = new PpOcrReader(options.Languages);
        var sheet = document is null ? null : new PdfSheet(document.GetPage(page));
        var candidate = ReadText(sheet, page, regions, turn, false);
        return candidate.Designation.Length > 0 && (!regions.Name.IsValid || candidate.Name.Length > 0) || !options.OcrEnabled ? candidate :
            CorrectAssemblySuffix(ReadOcr(path, candidate, ocr, token));
    }

    public TitleTemplate? CreateTemplate(string path, int number, FieldRegions regions, int turn,
        string name, RecognitionOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!regions.Designation.IsValid || !regions.Name.IsValid)
            throw new ArgumentException("Укажите обе графы.", nameof(regions));
        using var input = File.OpenRead(path);
        using var document = OpenTextDocument(input, options.OcrEnabled);
        var page = document?.GetPage(number);
        var (pageWidth, pageHeight) = page is null ? renderer.PageSize(input, number, token) : (page.Width, page.Height);
        var (width, height) = (turn & 1) == 0 ? (pageWidth, pageHeight) : (pageHeight, pageWidth);
        var lines = page is null ? [] : new PdfSheet(page).Lines(token);
        var template = Create(lines);
        if (template is null && options.OcrEnabled)
        {
            var raster = renderer.Render(path, number, Area.Full, 2300, token);
            template = Create(raster.FindLines(Area.Full, token).ToArray());
        }
        if (template is not null || regions.TitleBlock is { IsValid: true }) return template;

        const double mmPerPoint = 25.4 / 72;
        return new TitleTemplate(name, width * mmPerPoint, height * mmPerPoint,
            regions.Designation.Rotate(turn), regions.Name.Rotate(turn), []) { PageTurn = turn };

        TitleTemplate? Create(IReadOnlyList<Segment> segments)
        {
            if (regions.TitleBlock is { IsValid: true } frame)
                return TitleLocator.CreateTemplate(segments, width, height, turn, regions, frame, name, token);

            var templates = options.Templates ?? TitleTemplate.Defaults;
            foreach (var location in TitleLocator.Find(segments, width, height, turn, templates, token))
            {
                if (location.IsContinuation) continue;
                var result = TitleLocator.CreateTemplate(segments, width, height, turn, regions, location.PageFrame, name, token);
                if (result is not null) return result;
            }
            return null;
        }
    }

    private static IEnumerable<LocatedTitle> Find(IEnumerable<Segment> lines, double width, double height,
        IReadOnlyList<TitleTemplate> templates, CancellationToken token)
    {
        for (var turn = 0; turn < 4; turn++)
        {
            var (w, h) = (turn & 1) == 0 ? (width, height) : (height, width);
            foreach (var item in TitleLocator.Find(lines, w, h, turn, templates, token))
                yield return item;
        }
    }

    private static PdfDocument? OpenTextDocument(Stream input, bool ocrEnabled)
    {
        try { return PdfDocument.Open(input); }
        catch (PdfDocumentFormatException) when (ocrEnabled) { return null; }
    }

    private static Candidate ReadText(PdfSheet? sheet, int page, FieldRegions regions, int turn, bool verified)
    {
        var designation = sheet is null ? "" : NormalizeDesignation(sheet.Read(regions.Designation, turn));
        var name = sheet is not null && regions.Name.IsValid
            ? TrimTitleEdges(NormalizeName(sheet.Read(regions.Name, turn))) : "";
        return new(designation, name, page, turn, regions, "PDF", Verified: verified);
    }

    private Candidate ReadOcr(string path, Candidate candidate, PpOcrReader ocr, CancellationToken token, ScanTitle? scan = null,
        PageAlignment? alignment = null)
    {
        var designation = candidate.Designation;
        var name = candidate.Name;
        var nameScore = 0d;
        // Rendering just a narrow cell can make PDFium decode a large JPEG at thumbnail resolution.
        var frame = candidate.Regions.TitleBlock.GetValueOrDefault().Rotate(candidate.Turn);
        var stamp = scan is not null ? renderer.Render(path, candidate.Page, frame, 2200, token, scan.Turn, alignment) : null;
        var designationReading = candidate.OcrDesignationReading;
        if (designation.Length == 0)
        {
            var result = Read(candidate.Regions.Designation, isDesignation: true);
            designation = NormalizeDesignation(result.Text, ocr: true);
            designationReading = DesignationReading.FromOcr(designation, result.Confidence, result.Score);
        }
        var confidence = designationReading?.Confidence ?? 1d;
        var designationScore = designationReading?.Score ?? 0d;
        var englishFirst = designationReading?.PreferEnglish ?? false;
        if (name.Length == 0 && candidate.Regions.Name.IsValid)
        {
            var result = Read(candidate.Regions.Name, preferEnglish: englishFirst);
            if (scan is not null && NeedsNameRetry(result))
            {
                var direct = ocr.Read(renderer.Render(path, candidate.Page, candidate.Regions.Name.Rotate(scan.Turn).Inset(.017),
                    1450, token, scan.Turn, alignment), 0, token, preferEnglish: englishFirst);
                if (direct.Score > result.Score) result = direct;
            }
            if (scan?.NameLines.Count is >= 1 and <= 8 && NeedsNameRetry(result))
            {
                var lines = scan.NameLines.Select(line => Read(line, preferEnglish: englishFirst, singleLine: true)).ToArray();
                var joined = string.Join(" ", lines.Select(l => l.Text.Trim()));
                var mean = lines.Average(l => l.Confidence);
                var joinedReading = (Text: joined, Confidence: mean, Score: lines.Average(l => l.Score));
                if (lines.All(l => !string.IsNullOrWhiteSpace(l.Text)) && joinedReading.Score > result.Score)
                    result = joinedReading;
            }
            if (scan?.NameWithDescenders is { } extended && extended != candidate.Regions.Name)
            {
                var original = NormalizeName(result.Text);
                // The expanded crop can only replace a recognized lowercase в or о with р.
                if (MayRestoreCyrillicR(original))
                {
                    var restored = Read(extended, preferEnglish: englishFirst);
                    if (restored.Confidence >= .75 && RestoresCyrillicR(original, NormalizeName(restored.Text)))
                    {
                        result = restored;
                        candidate = candidate with { Regions = candidate.Regions with { Name = extended } };
                    }
                }
            }
            name = NormalizeOcrName(result.Text);
            nameScore = result.Score;
            confidence = Math.Min(confidence, result.Confidence);
        }
        return candidate with { Designation = designation, Name = name, Method = "OCR",
            DesignationFromOcr = candidate.DesignationFromOcr || candidate.Designation.Length == 0,
            OcrDesignationReading = designationReading,
            OcrConfidence = confidence, OcrScore = designationScore + nameScore, NameOcrScore = nameScore, Verified = false };

        bool NeedsNameRetry((string Text, double Confidence, double Score) value) =>
            value.Confidence < .92 || !ValidRecognizedPair(designation, NormalizeName(value.Text));

        (string Text, double Confidence, double Score) Read(Area region, bool preferEnglish = false, bool isDesignation = false,
            bool singleLine = false)
        {
            if (stamp is not null && scan is not null)
            {
                var upright = region.Rotate(scan.Turn);
                var result = ReadStamp(.015);
                if (singleLine && !ValidRecognizedPair(designation, NormalizeName(result.Text)))
                {
                    var inset = ReadStamp(.022);
                    if (inset.Score > result.Score) result = inset;
                }
                return result;

                (string Text, double Confidence, double Score) ReadStamp(double inset)
                {
                    var raster = stamp.ReadScanField(upright.Inset(inset), frame, scan.Slope, !isDesignation);
                    return ocr.Read(raster, 0, token, preferEnglish, isDesignation, singleLine);
                }
            }
            var direct = ocr.Read(renderer.Render(path, candidate.Page, region.Inset(.017), 1450, token, 0, alignment),
                candidate.Turn, token, preferEnglish, isDesignation, singleLine);
            if (!isDesignation && direct.Text.Count(char.IsLetter) >= 3 && NeedsNameRetry(direct))
            {
                var inset = ocr.Read(renderer.Render(path, candidate.Page, region.Inset(.06), 900, token, 0, alignment),
                    candidate.Turn, token, preferEnglish);
                if (inset.Score > direct.Score) direct = inset;
            }
            return direct;
        }
    }

    internal static bool MayRestoreCyrillicR(string original)
    {
        foreach (var character in original)
            if (CanReplaceWithCyrillicR(character)) return true;
        return false;
    }

    private static bool CanReplaceWithCyrillicR(char character) => character is 'в' or 'о';

    internal static bool RestoresCyrillicR(string original, string restored)
    {
        if (original.Length != restored.Length || original == restored) return false;
        for (var i = 0; i < original.Length; i++)
            if (original[i] != restored[i] && !(restored[i] == 'р' && CanReplaceWithCyrillicR(original[i]))) return false;
        return true;
    }

    public static string NormalizeDashes(string value) => value.Replace('—', '-');

    public static string NormalizeName(string value) => Regex.Replace(NormalizeWhitespace(value),
        @"[\p{Pd}\u00AD\u2043\u207B\u208B\u2212\u2796]", "-");

    private static string NormalizeWhitespace(string value) => Regex.Replace(value.Normalize(NormalizationForm.FormC),
        @"(?<besideDash> +(?=[—-])|(?<=[—-]) +)|\s+", match =>
            match.Groups["besideDash"].Success ? match.Value : " ").Trim();

    // NormalizeName is also used for designations and manual edits. Only trim recognized titles.
    internal static string TrimTitleEdges(string value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && !char.IsLetterOrDigit(value[start])) start++;
        while (end > start && !char.IsLetterOrDigit(value[end - 1])) end--;
        return value[start..end];
    }

    internal static string NormalizeOcrName(string value)
    {
        var corrected = Regex.Replace(NormalizeName(value), @"\bсдорочн(?:ый|ая|ое|ые)\b",
            match => match.Value[..1] + (char.IsUpper(match.Value[1]) ? "Б" : "б") + match.Value[2..],
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        corrected = Regex.Replace(corrected, @"(?<=\bсхема комбиниров)с(?=нная принципиальная\b)",
            match => char.IsUpper(match.Value[0]) ? "А" : "а", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return TrimTitleEdges(Regex.Replace(corrected, @"\s*№(?:\s*[°º])?\s*(?=[0-9])", " № "));
    }

    internal static Candidate CorrectAssemblySuffix(Candidate candidate)
    {
        if (!candidate.DesignationFromOcr || !Regex.IsMatch(candidate.Name, @"\bсборочный черт[её]ж\.?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return candidate;

        var designation = Regex.Replace(candidate.Designation, @"(?<=\d )[СC][ВBЕE]\z", "СБ");
        return designation == candidate.Designation ? candidate : candidate with { Designation = designation };
    }

    public static string NormalizeDesignation(string value, bool ocr = false)
    {
        var normalized = NormalizeName(value);
        normalized = Regex.Replace(normalized, @"\s*([.\-])\s*", "$1");
        // After a hyphen an all-letter suffix may be intentional; require a digit before replacing O with zero.
        return ocr ? Regex.Replace(normalized, @"(?<=[.\-])([OОoо0-9]+)(?=\.|-|\s|$)",
            m => normalized[m.Index - 1] == '.' || m.Value.Any(char.IsDigit)
                ? m.Value.Replace('O', '0').Replace('О', '0').Replace('o', '0').Replace('о', '0') : m.Value) : normalized;
    }

    private static bool HasBothFields(Candidate candidate) => candidate.Designation.Length > 0 && candidate.Name.Length > 0;

    private static bool ValidRecognizedPair(string designation, string name) =>
        RenameService.FileName(designation, name, "_", out _, requireName: true) is not null;

    private static bool ContainsSmallerStamp(Area outer, Area inner)
    {
        var margin = outer.Inset(-.025);
        return outer.Width * outer.Height > inner.Width * inner.Height * 1.12 &&
            margin.Contains(new(inner.X, inner.Y)) && margin.Contains(new(inner.Right, inner.Bottom));
    }

    private static bool LooksLikeGuessedPair(Candidate candidate) =>
        Regex.IsMatch(candidate.Designation,
            @"^(?=.{3,80}$)(?=.*\d)[\p{L}\d]+(?:[.\u2012\-][\p{L}\d]+)+(?:\s[\p{L}\d]{1,6})?$") &&
        candidate.Name.Length is >= 2 and <= 160 && candidate.Name.Any(char.IsLetter) &&
        !candidate.Name.Contains('\uFFFD') && !candidate.Name.Any(char.IsControl) &&
        !Regex.IsMatch(candidate.Name, @"^(см\.?\s*лист|лист|наименование)\b", RegexOptions.IgnoreCase) &&
        !string.Equals(candidate.Designation, candidate.Name, StringComparison.OrdinalIgnoreCase);

    private static string Diagnostic(Exception ex) => ex.GetType().Name.Contains("Encrypted", StringComparison.Ordinal)
        ? "PDF защищён паролем." : ex switch
        {
            UnauthorizedAccessException => "Нет доступа к файлу.",
            DllNotFoundException or BadImageFormatException => "Нативная библиотека PDFium или OCR недоступна.",
            IOException => "Ошибка чтения файла.",
            _ => $"Ошибка обработки PDF или OCR ({ex.GetType().Name})."
        };
}
