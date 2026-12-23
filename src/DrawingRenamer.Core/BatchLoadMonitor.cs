using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace DrawingRenamer;

/// <summary>One local summary per OCR batch; never samples document contents or names.</summary>
internal sealed class BatchLoadMonitor : IDisposable
{
    internal const int PeriodMs = 1000;
    private readonly object gate = new();
    private readonly int? capacity = SystemCapacity();
    private readonly BatchLoadStats stats = new();
    private readonly Timer timer;
    private string? result;

    private BatchLoadMonitor()
    {
        Sample();
        timer = new Timer(_ => { lock (gate) { if (result is null) Sample(); } }, null, PeriodMs, PeriodMs);
    }

    public static BatchLoadMonitor Start() => new();

    public string StopAndFormat()
    {
        lock (gate)
        {
            if (result is not null) return result;
            timer.Dispose();
            Sample();
            return result = stats.Format(capacity);
        }
    }

    public void Dispose() => StopAndFormat();

    private void Sample()
    {
        long? processTicks = null, workSet = null;
        ulong? idle = null, total = null, available = null;
        if (OperatingSystem.IsWindows())
        {
            // GetSystemTimes includes idle in kernel time; on >64 LPs it covers only the calling group.
            if (capacity is > 0 and <= 64 && Native.GetSystemTimes(out ulong i, out ulong k, out ulong u))
            {
                idle = i;
                total = k + u;
            }
            var mem = new Native.MemoryStatus { Length = (uint)Marshal.SizeOf<Native.MemoryStatus>() };
            if (Native.GlobalMemoryStatusEx(ref mem)) available = mem.AvailablePhysical;
        }
        try
        {
            using var self = Process.GetCurrentProcess();
            processTicks = self.TotalProcessorTime.Ticks;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { }
        try { workSet = Environment.WorkingSet; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { }
        stats.Add(new(Stopwatch.GetTimestamp(), processTicks, idle, total, workSet, available), capacity);
    }

    internal static long? AvailableHeadroomMiB()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var mem = new Native.MemoryStatus { Length = (uint)Marshal.SizeOf<Native.MemoryStatus>() };
        if (!Native.GlobalMemoryStatusEx(ref mem)) return null;
        // AvailablePageFile is the remaining commit limit visible to this process.
        return (long)(Math.Min(mem.AvailablePhysical, mem.AvailablePageFile) / (1024UL * 1024));
    }

    // .NET's ProcessorCount includes a launch-time affinity/quota snapshot. Re-read the current
    // process mask and the immediate Windows job hard cap when available; never widen the runtime ceiling.
    internal static int EffectiveProcessors()
    {
        int n = Math.Max(1, Environment.ProcessorCount);
        if (!OperatingSystem.IsWindows()) return n;
        if (Native.GetProcessAffinityMask(new IntPtr(-1), out var mask, out _) && mask != 0)
            n = Math.Min(n, System.Numerics.BitOperations.PopCount((ulong)mask));
        if (Native.QueryInformationJobObject(IntPtr.Zero, 15, out var job, 8, IntPtr.Zero) &&
            (job.Flags & 1u) != 0 && ((job.Flags & 4u) != 0 || (job.Flags & 16u) != 0) && SystemCapacity() is { } host)
        {
            uint rate = (job.Flags & 16u) != 0 ? job.Rate >> 16 : job.Rate;
            if (rate is > 0 and <= 10000) n = Math.Min(n, Math.Max(1, (int)((long)host * rate / 10000)));
        }
        return Math.Max(1, n);
    }

    private static int? SystemCapacity()
    {
        // Windows host capacity, not the current process's affinity / job quota. No administrator rights needed.
        if (!OperatingSystem.IsWindows()) return null;
        uint n = Native.GetActiveProcessorCount(0xffff);
        return n is > 0 and <= int.MaxValue ? (int)n : null;
    }

    private static class Native
    {
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetProcessAffinityMask(IntPtr process, out nuint processMask, out nuint systemMask);
        [StructLayout(LayoutKind.Sequential)]
        internal struct CpuRate { internal uint Flags, Rate; }
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryInformationJobObject(IntPtr job, int infoClass, out CpuRate rate, uint size, IntPtr returned);
        [DllImport("kernel32.dll")]
        internal static extern uint GetActiveProcessorCount(ushort group);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
        [StructLayout(LayoutKind.Sequential)]
        internal struct MemoryStatus
        {
            internal uint Length, Load;
            internal ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
                TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
        }
    }
}

internal readonly record struct BatchLoadSample(long Timestamp, long? ProcessTicks, ulong? Idle, ulong? Total,
    long? WorkingSetBytes, ulong? AvailableBytes);

/// <summary>Time-weighted CPU averages, interval CPU peaks, sampled RAM extrema (not lifetime high-water marks).</summary>
internal sealed class BatchLoadStats
{
    private int count;
    private long firstTime, lastTime;
    private (long t, long cpu)? firstProcess, lastProcess;
    private (long t, ulong idle, ulong total)? lastSystem;
    private ulong sumBusy, sumTotal;
    private long? maxWs;
    private ulong? minAvailable;
    private double? processPeak, systemPeak;

    public void Add(BatchLoadSample s, int? capacity)
    {
        if (count++ == 0) firstTime = s.Timestamp;
        lastTime = s.Timestamp;
        if (s.WorkingSetBytes is >= 0 && (maxWs is null || s.WorkingSetBytes.Value > maxWs)) maxWs = s.WorkingSetBytes;
        if (s.AvailableBytes is { } ram && (minAvailable is null || ram < minAvailable)) minAvailable = ram;

        if (s.ProcessTicks is >= 0 && (lastProcess is not { } prev || s.ProcessTicks >= prev.cpu && s.Timestamp >= prev.t))
        {
            if (lastProcess is { } p && capacity is > 0)
            {
                var elapsed = Stopwatch.GetElapsedTime(p.t, s.Timestamp);
                // Disregard a tiny final sampling interval for peaks: Windows CPU accounting is quantized.
                if (elapsed.TotalMilliseconds >= 250)
                    processPeak = Math.Max(processPeak ?? 0, CpuPercent(s.ProcessTicks.Value - p.cpu, elapsed, capacity.Value));
            }
            firstProcess ??= (s.Timestamp, s.ProcessTicks.Value);
            lastProcess = (s.Timestamp, s.ProcessTicks.Value);
        }
        if (s.Total is { } total && s.Idle is { } idle)
        {
            if (lastSystem is { } p && total > p.total && idle >= p.idle && idle - p.idle <= total - p.total)
            {
                ulong dt = total - p.total, busy = dt - (idle - p.idle);
                sumBusy += busy;
                sumTotal += dt;
                if (Stopwatch.GetElapsedTime(p.t, s.Timestamp).TotalMilliseconds >= 250)
                    systemPeak = Math.Max(systemPeak ?? 0, 100d * busy / dt);
            }
            lastSystem = (s.Timestamp, idle, total);
        }
    }

    public string Format(int? capacity)
    {
        double? processAvg = null, processSeconds = null;
        if (firstProcess is { } a && lastProcess is { } b && b.t > a.t)
        {
            long ticks = b.cpu - a.cpu;
            processSeconds = ticks / (double)TimeSpan.TicksPerSecond;
            if (capacity is > 0) processAvg = CpuPercent(ticks, Stopwatch.GetElapsedTime(a.t, b.t), capacity.Value);
        }
        const double MiB = 1024d * 1024;
        static string F(double? n) => n?.ToString("0.###", CultureInfo.InvariantCulture) ?? "NA";
        return FormattableString.Invariant($"SamplePeriodMs={BatchLoadMonitor.PeriodMs}; Samples={count}; ElapsedMs={F(Stopwatch.GetElapsedTime(firstTime, lastTime).TotalMilliseconds)}; LogicalProcessors={F(capacity)}; SystemCpuAvgPct={F(sumTotal == 0 ? null : 100d * sumBusy / sumTotal)}; SystemCpuPeakPct={F(systemPeak)}; ProcessCpuAvgPct={F(processAvg)}; ProcessCpuPeakPct={F(processPeak)}; ProcessCpuSeconds={F(processSeconds)}; PeakWorkingSetMiB={F(maxWs / MiB)}; MinAvailableRamMiB={F(minAvailable / MiB)}");
    }

    private static double CpuPercent(long ticks, TimeSpan elapsed, int capacity) =>
        Math.Clamp(100d * ticks / elapsed.Ticks / capacity, 0, 100);
}
