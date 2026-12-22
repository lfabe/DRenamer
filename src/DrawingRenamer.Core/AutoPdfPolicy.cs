namespace DrawingRenamer;

internal readonly record struct AutoPdfResources(int Processors, int Cap);
internal readonly record struct AutoPdfWork(int Pages, long Bytes);
internal readonly record struct AutoPdfWindow(int Documents, int Pages, double LogSizeSum)
{
    internal AutoPdfWindow Add(AutoPdfWork work) =>
        new(Documents + 1, Pages + work.Pages, LogSizeSum + Math.Log2(Math.Max(1024L, work.Bytes)));
}

// Windows are consecutive, disjoint WORK, not a second OCR pass. Two opposite-order estimates
// defend against cold startup and order bias. Evidence is advisory: never change OCR or row order.
internal sealed class AutoPdfPolicy
{
    internal const int Auto = 0, ReserveMiB = 1024, WorkerBudgetMiB = 384;
    private readonly Func<AutoPdfResources> resources;
    private readonly AutoPdfResources initial;
    private readonly (double Rate, AutoPdfWindow Work)[] trials = new (double, AutoPdfWindow)[4];
    private int target, accepted, phase = -1;
    private bool stopped, invalidated, compared, prepared;

    internal AutoPdfPolicy(Func<AutoPdfResources> resources, AutoPdfResources initial, int? saved = null)
    {
        this.resources = resources;
        this.initial = initial;
        var now = resources();
        var validSaved = saved is int k && OrderedDocumentAnalysis.WorkerLimits.Contains(k) && k <= initial.Cap && now == initial;
        IsCached = validSaved;
        target = accepted = validSaved ? saved!.Value : StartLimit(now);
        stopped = validSaved || now.Cap == 1;
        if (stopped) Reason = validSaved ? "saved profile" : "resource ceiling at 1";
        if (now != initial) Invalidate("resource profile changed before admission");
    }

    // Deterministic policy entry point for tests of admission and ordering.
    internal AutoPdfPolicy(Func<int> resourceCap, int? saved = null) : this(
        () => new AutoPdfResources(16, resourceCap()), new AutoPdfResources(16, resourceCap()), saved) { }

    internal static AutoPdfResources CurrentResources()
    {
        int n = BatchLoadMonitor.EffectiveProcessors();
        return new(n, ResourceCap(n, BatchLoadMonitor.AvailableHeadroomMiB()));
    }

    internal static int CurrentResourceCap() => CurrentResources().Cap;
    internal static AutoPdfPolicy ForCurrentProcess()
    {
        var initial = CurrentResources();
        return new(CurrentResources, initial);
    }
    private static int StartLimit(AutoPdfResources r) => r.Processors <= 4 || r.Cap <= 2 ? 1 : 2;
    internal bool IsCached { get; }
    internal bool IsExploring => !stopped;
    internal string Reason { get; private set; } = "not calibrated";
    internal int? LearnedLimit
    {
        get { _ = LimitNow(); return stopped && compared && !invalidated && !IsCached ? accepted : null; }
    }

    internal static int ResourceCap(int processorCount, long? headroomMiB)
    {
        if (processorCount <= 2 || headroomMiB is null or <= ReserveMiB) return 1;
        var budget = (int)Math.Clamp((headroomMiB.Value - ReserveMiB) / WorkerBudgetMiB, 1, 16);
        int result = 1;
        foreach (var n in OrderedDocumentAnalysis.WorkerLimits)
            if (n <= Math.Min(processorCount, budget)) result = n;
        return result;
    }

    internal void Invalidate(string reason)
    {
        if (!invalidated) Reason = reason;
        invalidated = stopped = true;
        target = Math.Min(target, accepted);
    }

    internal int LimitNow()
    {
        var now = resources();
        if (now != initial)
        {
            Invalidate("resource profile changed");
            target = Math.Min(target, now.Cap);
        }
        // Never re-expand after a pressure drop, even if a later resource sample recovers.
        return target;
    }

    internal void Prepare(int documents, bool allowProbe)
    {
        if (prepared) throw new InvalidOperationException("One policy per batch.");
        prepared = true;
        _ = LimitNow();
        if (stopped) return;
        if (!allowProbe || documents < target + 4 * WindowSize(target * 2))
        { stopped = true; Reason = !allowProbe ? "no fresh workload" : "short queue"; }
    }

    internal static int WindowSize(int upperWorkers) => Math.Max(4, upperWorkers);
    internal int NextWindow(int remaining) => stopped ? remaining :
        Math.Min(remaining, phase == -1 ? target : WindowSize(accepted * 2));

    internal void Observe(AutoPdfWindow work, TimeSpan elapsed, int remaining)
    {
        _ = LimitNow();
        if (stopped) return;
        if (phase == -1) // Discard the first wave: cold native initialization and filesystem caches.
        {
            if (work.Documents != target) { Invalidate("incomplete warm-up"); return; }
            phase = 0; Reason = "ABBA probe"; return;
        }
        int upper = 2 * accepted;
        if (work.Documents != WindowSize(upper) || work.Pages < work.Documents ||
            !double.IsFinite(work.LogSizeSum) || elapsed < TimeSpan.FromMilliseconds(500))
        { Invalidate("incomplete or too short a measurement"); return; }
        trials[phase] = (work.Documents / elapsed.TotalSeconds, work);
        if (++phase < 4)
        {
            target = phase is 1 or 2 ? upper : accepted;
            return;
        }
        var a = trials[0]; var b = trials[1]; var b2 = trials[2]; var a2 = trials[3];
        // Cheap observed workload checks. These are proxies, not a claim that arbitrary PDFs are equally hard.
        double minPages = trials.Min(w => w.Work.Pages), maxPages = trials.Max(w => w.Work.Pages);
        double sizeSpread = (trials.Max(w => w.Work.LogSizeSum) - trials.Min(w => w.Work.LogSizeSum)) / work.Documents;
        static bool Similar(double x, double y) => Math.Max(x, y) <= 1.65 * Math.Min(x, y);
        if (maxPages > minPages * 1.5 || sizeSpread > 1.5 || !Similar(a.Rate, a2.Rate) || !Similar(b.Rate, b2.Rate))
        { Invalidate("noncomparable windows"); return; }
        bool upForward = b.Rate >= 1.10 * a.Rate;
        bool upReverse = b2.Rate >= 1.10 * a2.Rate;
        if (upForward != upReverse) { Invalidate("opposite-order trials disagree"); return; }
        compared = true;
        if (!upForward)
        { stopped = true; target = accepted; Reason = "confirmed plateau"; return; }
        accepted = target = upper;
        int next = upper * 2;
        if (next > initial.Cap || remaining < 4 * WindowSize(next))
        { stopped = true; Reason = next > initial.Cap ? "confirmed resource ceiling" : "confirmed tier for this queue size"; return; }
        phase = 0; Reason = "ABBA probe";
    }
}
