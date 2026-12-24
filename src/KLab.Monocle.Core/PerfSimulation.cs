using System.Diagnostics;

namespace KLab.Monocle.Core;

/// <summary>
/// Generic, application-agnostic VR performance stress simulation profile.
/// All knobs default to zero / inactive for zero overhead when unused.
/// </summary>
public readonly record struct PerfSimulationProfile(
    double SceneGpuLoadMs = 0.0,
    int VramReservationMb = 0,
    int CpuContentionThreads = 0,
    double CpuContentionDuty = 0.5,
    int FrameDropEveryN = 0,
    double ExtraFrameDelayMs = 0.0)
{
    public const double MaxSceneGpuLoadMs = 25.0;
    public const int MaxVramReservationMb = 8192;
    public const int MaxCpuContentionThreads = 32;
    public const double MaxExtraFrameDelayMs = 50.0;

    public static PerfSimulationProfile Inactive => new(0.0, 0, 0, 0.5, 0, 0.0);

    public bool IsActive =>
        SceneGpuLoadMs > 0.0 ||
        VramReservationMb > 0 ||
        (CpuContentionThreads > 0 && CpuContentionDuty > 0.0) ||
        FrameDropEveryN >= 2 ||
        ExtraFrameDelayMs > 0.0;

    public PerfSimulationProfile Normalize() => Normalize(this);

    public static PerfSimulationProfile Normalize(PerfSimulationProfile profile)
    {
        double gpuMs = double.IsFinite(profile.SceneGpuLoadMs)
            ? Math.Clamp(profile.SceneGpuLoadMs, 0.0, MaxSceneGpuLoadMs)
            : 0.0;
        int vramMb = Math.Clamp(profile.VramReservationMb, 0, MaxVramReservationMb);
        int cpuThreads = Math.Clamp(profile.CpuContentionThreads, 0, MaxCpuContentionThreads);
        double cpuDuty = double.IsFinite(profile.CpuContentionDuty)
            ? Math.Clamp(profile.CpuContentionDuty, 0.0, 1.0)
            : 0.5;
        int dropEveryN = profile.FrameDropEveryN < 2 ? 0 : Math.Min(profile.FrameDropEveryN, 10_000);
        double extraDelayMs = double.IsFinite(profile.ExtraFrameDelayMs)
            ? Math.Clamp(profile.ExtraFrameDelayMs, 0.0, MaxExtraFrameDelayMs)
            : 0.0;

        return new PerfSimulationProfile(
            SceneGpuLoadMs: gpuMs,
            VramReservationMb: vramMb,
            CpuContentionThreads: cpuThreads,
            CpuContentionDuty: cpuDuty,
            FrameDropEveryN: dropEveryN,
            ExtraFrameDelayMs: extraDelayMs);
    }
}

/// <summary>
/// Generic frame timing, GPU load, drop/reprojection, and host process resource telemetry snapshot.
/// </summary>
public readonly record struct PerfTelemetrySnapshot(
    int SampleCount,
    double WindowSeconds,
    double TargetHz,
    double EffectiveFps,
    double FrameIntervalAvgMs,
    double FrameIntervalP50Ms,
    double FrameIntervalP95Ms,
    double FrameIntervalP99Ms,
    double FrameIntervalMaxMs,
    int OverBudgetFrameCount,
    int Over2xBudgetFrameCount,
    double SceneGpuAvgMs,
    double SceneGpuP95Ms,
    double SceneGpuMaxMs,
    int DroppedFrameCount,
    double ReprojectionRatio,
    PerfSimulationProfile ActiveProfile,
    int DisplayWidth,
    int DisplayHeight,
    long HostPrivateBytes,
    long HostWorkingSetBytes,
    int HostHandleCount);

/// <summary>
/// Thread-safe ring-buffer accumulator computing frame-interval percentiles, GPU timing statistics,
/// over-budget frame counts, reprojection ratio, and host process resource telemetry.
/// </summary>
public sealed class PerfTelemetryAccumulator
{
    public const int DefaultCapacity = 600;

    private readonly record struct FrameSample(
        double FrameIntervalMs,
        double SceneGpuTimeMs,
        bool WasDropped,
        double TargetHz);

    private readonly object _lock = new();
    private readonly FrameSample[] _ring;
    private int _writeIndex;
    private int _count;

    public PerfTelemetryAccumulator(int capacity = DefaultCapacity)
    {
        int cap = Math.Clamp(capacity, 16, 60_000);
        _ring = new FrameSample[cap];
    }

    public int Capacity => _ring.Length;

    public void RecordFrame(double frameIntervalMs, double sceneGpuTimeMs, bool wasDropped, double targetHz)
    {
        double cleanInterval = double.IsFinite(frameIntervalMs) && frameIntervalMs > 0.0 ? frameIntervalMs : 0.0;
        double cleanGpu = double.IsFinite(sceneGpuTimeMs) && sceneGpuTimeMs > 0.0 ? sceneGpuTimeMs : 0.0;
        double cleanHz = double.IsFinite(targetHz) && targetHz > 1.0 ? targetHz : 144.0;

        lock (_lock)
        {
            _ring[_writeIndex] = new FrameSample(cleanInterval, cleanGpu, wasDropped, cleanHz);
            _writeIndex = (_writeIndex + 1) % _ring.Length;
            if (_count < _ring.Length)
            {
                _count++;
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _writeIndex = 0;
            _count = 0;
        }
    }

    public PerfTelemetrySnapshot GetSnapshot(
        PerfSimulationProfile activeProfile,
        int displayWidth,
        int displayHeight,
        double defaultTargetHz = 144.0,
        bool reset = false)
    {
        FrameSample[] samples;
        lock (_lock)
        {
            samples = new FrameSample[_count];
            if (_count > 0)
            {
                int start = (_writeIndex - _count + _ring.Length) % _ring.Length;
                for (int i = 0; i < _count; i++)
                {
                    samples[i] = _ring[(start + i) % _ring.Length];
                }
            }

            if (reset)
            {
                _writeIndex = 0;
                _count = 0;
            }
        }

        QueryHostProcessCounters(out long privateBytes, out long workingSetBytes, out int handleCount);

        double cleanDefaultHz = double.IsFinite(defaultTargetHz) && defaultTargetHz > 1.0 ? defaultTargetHz : 144.0;
        if (samples.Length == 0)
        {
            return new PerfTelemetrySnapshot(
                SampleCount: 0,
                WindowSeconds: 0.0,
                TargetHz: cleanDefaultHz,
                EffectiveFps: 0.0,
                FrameIntervalAvgMs: 0.0,
                FrameIntervalP50Ms: 0.0,
                FrameIntervalP95Ms: 0.0,
                FrameIntervalP99Ms: 0.0,
                FrameIntervalMaxMs: 0.0,
                OverBudgetFrameCount: 0,
                Over2xBudgetFrameCount: 0,
                SceneGpuAvgMs: 0.0,
                SceneGpuP95Ms: 0.0,
                SceneGpuMaxMs: 0.0,
                DroppedFrameCount: 0,
                ReprojectionRatio: 0.0,
                ActiveProfile: activeProfile.Normalize(),
                DisplayWidth: displayWidth,
                DisplayHeight: displayHeight,
                HostPrivateBytes: privateBytes,
                HostWorkingSetBytes: workingSetBytes,
                HostHandleCount: handleCount);
        }

        int n = samples.Length;
        var intervals = new double[n];
        var gpuTimes = new double[n];
        double totalIntervalMs = 0.0;
        double totalGpuMs = 0.0;
        int dropped = 0;
        int overBudget = 0;
        int over2xBudget = 0;
        int reprojCount = 0;

        double latestTargetHz = samples[^1].TargetHz;
        for (int i = 0; i < n; i++)
        {
            FrameSample s = samples[i];
            intervals[i] = s.FrameIntervalMs;
            gpuTimes[i] = s.SceneGpuTimeMs;
            totalIntervalMs += s.FrameIntervalMs;
            totalGpuMs += s.SceneGpuTimeMs;

            double budgetMs = 1000.0 / Math.Max(1.0, s.TargetHz);
            bool isOver = s.FrameIntervalMs > budgetMs;
            if (isOver) overBudget++;
            if (s.FrameIntervalMs > budgetMs * 2.0) over2xBudget++;
            if (s.WasDropped) dropped++;
            if (s.WasDropped || isOver) reprojCount++;
        }

        Array.Sort(intervals);
        Array.Sort(gpuTimes);

        double windowSeconds = totalIntervalMs / 1000.0;
        int deliveredFrames = Math.Max(0, n - dropped);
        double effectiveFps = windowSeconds > 1e-6 ? deliveredFrames / windowSeconds : 0.0;

        return new PerfTelemetrySnapshot(
            SampleCount: n,
            WindowSeconds: windowSeconds,
            TargetHz: latestTargetHz,
            EffectiveFps: effectiveFps,
            FrameIntervalAvgMs: totalIntervalMs / n,
            FrameIntervalP50Ms: ComputePercentileSorted(intervals, 0.50),
            FrameIntervalP95Ms: ComputePercentileSorted(intervals, 0.95),
            FrameIntervalP99Ms: ComputePercentileSorted(intervals, 0.99),
            FrameIntervalMaxMs: intervals[^1],
            OverBudgetFrameCount: overBudget,
            Over2xBudgetFrameCount: over2xBudget,
            SceneGpuAvgMs: totalGpuMs / n,
            SceneGpuP95Ms: ComputePercentileSorted(gpuTimes, 0.95),
            SceneGpuMaxMs: gpuTimes[^1],
            DroppedFrameCount: dropped,
            ReprojectionRatio: Math.Clamp((double)reprojCount / n, 0.0, 1.0),
            ActiveProfile: activeProfile.Normalize(),
            DisplayWidth: displayWidth,
            DisplayHeight: displayHeight,
            HostPrivateBytes: privateBytes,
            HostWorkingSetBytes: workingSetBytes,
            HostHandleCount: handleCount);
    }

    internal static double ComputePercentileSorted(double[] sortedValues, double percentile)
    {
        if (sortedValues.Length == 0) return 0.0;
        if (sortedValues.Length == 1) return sortedValues[0];
        double p = Math.Clamp(percentile, 0.0, 1.0);
        double index = p * (sortedValues.Length - 1);
        int lower = (int)Math.Floor(index);
        int upper = (int)Math.Ceiling(index);
        if (lower == upper) return sortedValues[lower];
        double frac = index - lower;
        return sortedValues[lower] + (sortedValues[upper] - sortedValues[lower]) * frac;
    }

    private static void QueryHostProcessCounters(out long privateBytes, out long workingSetBytes, out int handleCount)
    {
        privateBytes = 0;
        workingSetBytes = 0;
        handleCount = 0;
        try
        {
            using Process proc = Process.GetCurrentProcess();
            privateBytes = proc.PrivateMemorySize64;
            workingSetBytes = proc.WorkingSet64;
            handleCount = proc.HandleCount;
        }
        catch
        {
            // Platform may restrict certain process counters; keep zero rather than throwing.
        }
    }
}

/// <summary>
/// Deterministic frame-drop cadence scheduler for synthetic reprojection / cadence stress testing.
/// </summary>
public static class FrameDropScheduler
{
    public static bool ShouldDropFrame(long frameOrdinal, int frameDropEveryN) =>
        frameDropEveryN >= 2 && frameOrdinal > 0 && (frameOrdinal % frameDropEveryN) == 0;
}

/// <summary>
/// Real CPU contention worker spawning controllable busy/sleep background threads with a 10ms period.
/// Always reserves at least 1 logical core to prevent host deadlock, and guarantees clean thread teardown on reset/dispose.
/// </summary>
public sealed class CpuContentionWorker : IDisposable
{
    private const double PeriodMs = 10.0;

    private readonly object _lock = new();
    private readonly List<Thread> _threads = [];
    private CancellationTokenSource? _cts;
    private int _requestedThreads;
    private double _dutyCycle;
    private volatile bool _disposed;

    public int ActiveThreadCount
    {
        get
        {
            lock (_lock)
            {
                return _threads.Count;
            }
        }
    }

    public static int MaxSafeThreads => Math.Max(0, Environment.ProcessorCount - 1);

    public void Apply(int requestedThreads, double dutyCycle)
    {
        double cleanDuty = double.IsFinite(dutyCycle) ? Math.Clamp(dutyCycle, 0.0, 1.0) : 0.5;
        int effectiveThreads = cleanDuty <= 0.0
            ? 0
            : Math.Min(Math.Clamp(requestedThreads, 0, PerfSimulationProfile.MaxCpuContentionThreads), MaxSafeThreads);

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            if (effectiveThreads == _requestedThreads &&
                Math.Abs(cleanDuty - _dutyCycle) < 1e-4 &&
                _threads.Count == effectiveThreads)
            {
                return;
            }

            StopLocked();

            _requestedThreads = effectiveThreads;
            _dutyCycle = cleanDuty;
            if (effectiveThreads <= 0)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            for (int i = 0; i < effectiveThreads; i++)
            {
                var thread = new Thread(() => ContentionLoop(cleanDuty, token))
                {
                    Name = $"MonocleCpuContention-{i}",
                    IsBackground = true,
                    Priority = ThreadPriority.Normal,
                };
                _threads.Add(thread);
                thread.Start();
            }
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            StopLocked();
        }
    }

    private void StopLocked()
    {
        _requestedThreads = 0;
        if (_cts is not null)
        {
            try { _cts.Cancel(); } catch { }
        }

        foreach (Thread t in _threads)
        {
            try
            {
                t.Join(500);
            }
            catch
            {
                // Best-effort join during teardown.
            }
        }
        _threads.Clear();

        if (_cts is not null)
        {
            _cts.Dispose();
            _cts = null;
        }
    }

    private static void ContentionLoop(double dutyCycle, CancellationToken ct)
    {
        double busyMs = PeriodMs * dutyCycle;
        double sleepMs = PeriodMs - busyMs;
        double ticksPerMs = Stopwatch.Frequency / 1000.0;
        long busyTicks = (long)(busyMs * ticksPerMs);
        double sink = 1.0001;

        while (!ct.IsCancellationRequested)
        {
            if (busyTicks > 0)
            {
                long start = Stopwatch.GetTimestamp();
                while (!ct.IsCancellationRequested && (Stopwatch.GetTimestamp() - start) < busyTicks)
                {
                    // Light ALU work that cannot be optimized away.
                    sink = Math.FusedMultiplyAdd(sink, 1.0000001, 0.0000003);
                    if (sink > 1e6) sink = 1.0001;
                }
            }

            if (ct.IsCancellationRequested) break;

            if (sleepMs >= 1.0)
            {
                ct.WaitHandle.WaitOne((int)Math.Floor(sleepMs));
            }
            else if (sleepMs > 0.05)
            {
                Thread.Yield();
            }
        }

        GC.KeepAlive(sink);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            StopLocked();
        }
    }
}
