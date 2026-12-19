using System.Diagnostics;
using System.Globalization;

namespace DrawingRenamer.Tests;

public sealed class BatchLoadMonitorTests
{
    private static long S(int seconds) => (long)seconds * Stopwatch.Frequency;
    private const long Sec = TimeSpan.TicksPerSecond;
    private const long MiB = 1024 * 1024;

    [Fact]
    public void SummaryWeightsIntervalsAndUsesWholePcForProcessPercent()
    {
        var stats = new BatchLoadStats();
        // 4 cores, one second at 75% system/50% process, then three at 25%/25%.
        stats.Add(new(S(0), 12 * Sec, 100, 200, 200 * MiB, 1000UL * MiB), 4);
        stats.Add(new(S(1), 14 * Sec, 200, 600, 300 * MiB, 800UL * MiB), 4);
        stats.Add(new(S(4), 17 * Sec, 1100, 1800, 250 * MiB, 900UL * MiB), 4);
        var text = stats.Format(4);
        Assert.Contains("Samples=3;", text);
        Assert.Contains("SystemCpuAvgPct=37.5;", text);
        Assert.Contains("SystemCpuPeakPct=75;", text);
        Assert.Contains("ProcessCpuAvgPct=31.25;", text);
        Assert.Contains("ProcessCpuPeakPct=50;", text);
        Assert.Contains("ProcessCpuSeconds=5;", text);
        Assert.Contains("PeakWorkingSetMiB=300;", text);
        Assert.EndsWith("MinAvailableRamMiB=800", text);
    }

    [Fact]
    public void UnavailableCountersStayMissingButOtherValuesSurvive()
    {
        var stats = new BatchLoadStats();
        stats.Add(new(S(0), 0, null, null, 30 * MiB, null), null);
        stats.Add(new(S(2), Sec, null, null, null, null), null);
        var text = stats.Format(null);
        Assert.Contains("LogicalProcessors=NA;", text);
        Assert.Contains("ProcessCpuAvgPct=NA;", text);
        Assert.Contains("ProcessCpuSeconds=1;", text);
        Assert.Contains("SystemCpuAvgPct=NA;", text);
        Assert.Contains("PeakWorkingSetMiB=30;", text);
        Assert.EndsWith("MinAvailableRamMiB=NA", text);
    }

    [Fact]
    public void NoSpuriousPeakFromVeryShortFinalInterval()
    {
        var stats = new BatchLoadStats();
        stats.Add(new(0, 0, 0, 10, null, null), 1);
        stats.Add(new(S(1), 0, 1000, 1010, null, null), 1);
        stats.Add(new(S(1) + Stopwatch.Frequency / 20, Sec / 20, 1000, 1060, null, null), 1);
        var text = stats.Format(1);
        Assert.Contains("ProcessCpuPeakPct=0;", text);
        Assert.Contains("SystemCpuPeakPct=0;", text);
        Assert.Contains("ProcessCpuSeconds=0.05;", text);
    }

    [Fact]
    public void StopWhileRunningIsIdempotentAndLocaleNeutral()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            using var monitor = BatchLoadMonitor.Start();
            string log = monitor.StopAndFormat();
            Assert.Equal(log, monitor.StopAndFormat());
            Assert.DoesNotContain(',', log);
            Assert.Contains("Samples=", log);
            if (OperatingSystem.IsWindows())
            {
                Assert.DoesNotContain("MinAvailableRamMiB=NA", log);
                Assert.DoesNotContain("LogicalProcessors=NA", log);
                Assert.DoesNotContain("PeakWorkingSetMiB=NA", log);
            }
        }
        finally { CultureInfo.CurrentCulture = original; }
    }
}
