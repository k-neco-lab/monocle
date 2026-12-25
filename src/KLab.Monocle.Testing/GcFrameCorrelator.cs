using System.Diagnostics;
using KLab.Monocle.Core;

namespace KLab.Monocle.Testing;

/// <summary>
/// Snapshot of .NET GC generation collection counts and precise managed allocation bytes.
/// </summary>
public readonly record struct GcCountersSnapshot(
    int Gen0,
    int Gen1,
    int Gen2,
    long AllocatedBytes);

/// <summary>
/// Abstraction for capturing GC counters so unit tests can inject deterministic counter sequences.
/// </summary>
public interface IGcCounterSource
{
    GcCountersSnapshot Capture();
}

/// <summary>
/// Production GC counter source backed by <see cref="GC.CollectionCount(int)"/> and
/// <see cref="GC.GetTotalAllocatedBytes(bool)"/> with precise accounting.
/// </summary>
public sealed class RuntimeGcCounterSource : IGcCounterSource
{
    public static RuntimeGcCounterSource Instance { get; } = new();

    public GcCountersSnapshot Capture() => new(
        Gen0: GC.CollectionCount(0),
        Gen1: GC.CollectionCount(1),
        Gen2: GC.CollectionCount(2),
        AllocatedBytes: GC.GetTotalAllocatedBytes(precise: true));
}

/// <summary>
/// Per-frame timing, GC generation trigger deltas, and managed heap allocation sample.
/// </summary>
public readonly record struct GcFrameSample(
    int FrameIndex,
    double DurationMs,
    int Gen0Delta,
    int Gen1Delta,
    int Gen2Delta,
    long AllocatedBytes)
{
    public bool HadGc => Gen0Delta > 0 || Gen1Delta > 0 || Gen2Delta > 0;
}

/// <summary>
/// Aggregated correlation report separating GC-hit frames from clean frames,
/// quantifying allocation rate (B/frame, MB/s) and GC pause amplification.
/// </summary>
public readonly record struct GcFrameCorrelationSummary(
    int TotalFrames,
    int GcHitFrameCount,
    int CleanFrameCount,
    int TotalGen0,
    int TotalGen1,
    int TotalGen2,
    long TotalAllocatedBytes,
    double BytesPerFrame,
    double AllocationRateMbPerSec,
    double GcPauseAmplification,
    int GcHitOverBudgetCount,
    FrameBudgetProfileSummary AllFrames,
    FrameBudgetProfileSummary GcHitFrames,
    FrameBudgetProfileSummary CleanFrames,
    IReadOnlyList<int> GcHitFrameIndices);

/// <summary>
/// Correlates per-frame GC generation triggers and managed allocations with frame-time tail latency
/// and VR refresh-rate budget violations.
/// </summary>
public sealed class GcFrameCorrelator
{
    private const double BytesPerMiB = 1024.0 * 1024.0;

    private readonly IGcCounterSource _counterSource;
    private readonly List<GcFrameSample> _samples = [];

    public GcFrameCorrelator(double targetHz = 90.0, IGcCounterSource? counterSource = null)
    {
        if (!double.IsFinite(targetHz) || targetHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetHz), targetHz, "Target refresh rate must be finite and positive.");
        }

        TargetHz = targetHz;
        BudgetMs = 1000.0 / targetHz;
        _counterSource = counterSource ?? RuntimeGcCounterSource.Instance;
    }

    public double TargetHz { get; }

    public double BudgetMs { get; }

    public IReadOnlyList<GcFrameSample> Samples => _samples;

    public GcFrameSample MeasureFrame(Action frameWork)
    {
        ArgumentNullException.ThrowIfNull(frameWork);

        GcCountersSnapshot before = _counterSource.Capture();
        long start = Stopwatch.GetTimestamp();
        frameWork();
        long elapsedTicks = Math.Max(0L, Stopwatch.GetTimestamp() - start);
        GcCountersSnapshot after = _counterSource.Capture();

        double durationMs = elapsedTicks * 1000.0 / Stopwatch.Frequency;
        return RecordFrame(durationMs, before, after);
    }

    public T MeasureFrame<T>(Func<T> frameWork, out GcFrameSample sample)
    {
        ArgumentNullException.ThrowIfNull(frameWork);

        GcCountersSnapshot before = _counterSource.Capture();
        long start = Stopwatch.GetTimestamp();
        T result = frameWork();
        long elapsedTicks = Math.Max(0L, Stopwatch.GetTimestamp() - start);
        GcCountersSnapshot after = _counterSource.Capture();

        double durationMs = elapsedTicks * 1000.0 / Stopwatch.Frequency;
        sample = RecordFrame(durationMs, before, after);
        return result;
    }

    public GcFrameSample RecordFrame(double durationMs, GcCountersSnapshot before, GcCountersSnapshot after)
    {
        if (!double.IsFinite(durationMs) || durationMs < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(durationMs), durationMs, "Frame duration must be finite and non-negative.");
        }

        var sample = new GcFrameSample(
            FrameIndex: _samples.Count,
            DurationMs: durationMs,
            Gen0Delta: Math.Max(0, after.Gen0 - before.Gen0),
            Gen1Delta: Math.Max(0, after.Gen1 - before.Gen1),
            Gen2Delta: Math.Max(0, after.Gen2 - before.Gen2),
            AllocatedBytes: Math.Max(0L, after.AllocatedBytes - before.AllocatedBytes));

        _samples.Add(sample);
        return sample;
    }

    public void Reset() => _samples.Clear();

    public GcFrameCorrelationSummary ComputeSummary(double? elapsedSecondsOverride = null)
    {
        if (elapsedSecondsOverride.HasValue && (!double.IsFinite(elapsedSecondsOverride.Value) || elapsedSecondsOverride.Value <= 0.0))
        {
            throw new ArgumentOutOfRangeException(nameof(elapsedSecondsOverride), elapsedSecondsOverride.Value, "Elapsed seconds override must be finite and positive.");
        }

        int n = _samples.Count;
        if (n == 0)
        {
            FrameBudgetProfileSummary empty = FrameBudgetProfiler.Analyze(ReadOnlySpan<double>.Empty, TargetHz);
            return new GcFrameCorrelationSummary(
                TotalFrames: 0,
                GcHitFrameCount: 0,
                CleanFrameCount: 0,
                TotalGen0: 0,
                TotalGen1: 0,
                TotalGen2: 0,
                TotalAllocatedBytes: 0,
                BytesPerFrame: 0.0,
                AllocationRateMbPerSec: 0.0,
                GcPauseAmplification: 0.0,
                GcHitOverBudgetCount: 0,
                AllFrames: empty,
                GcHitFrames: empty,
                CleanFrames: empty,
                GcHitFrameIndices: Array.Empty<int>());
        }

        var allDurations = new double[n];
        var gcHitDurations = new List<double>();
        var cleanDurations = new List<double>(n);
        var gcHitIndices = new List<int>();

        int totalGen0 = 0;
        int totalGen1 = 0;
        int totalGen2 = 0;
        long totalAlloc = 0;
        double totalDurationMs = 0.0;

        for (int i = 0; i < n; i++)
        {
            GcFrameSample s = _samples[i];
            allDurations[i] = s.DurationMs;
            totalDurationMs += s.DurationMs;
            totalGen0 += s.Gen0Delta;
            totalGen1 += s.Gen1Delta;
            totalGen2 += s.Gen2Delta;
            totalAlloc += s.AllocatedBytes;

            if (s.HadGc)
            {
                gcHitDurations.Add(s.DurationMs);
                gcHitIndices.Add(s.FrameIndex);
            }
            else
            {
                cleanDurations.Add(s.DurationMs);
            }
        }

        FrameBudgetProfileSummary allSummary = FrameBudgetProfiler.Analyze(allDurations, TargetHz);
        FrameBudgetProfileSummary gcSummary = FrameBudgetProfiler.Analyze(gcHitDurations.ToArray(), TargetHz);
        FrameBudgetProfileSummary cleanSummary = FrameBudgetProfiler.Analyze(cleanDurations.ToArray(), TargetHz);

        double nominalWindowSeconds = n / TargetHz;
        double elapsedSeconds = elapsedSecondsOverride ?? Math.Max(nominalWindowSeconds, totalDurationMs / 1000.0);
        double allocRateMbPerSec = elapsedSeconds > 0.0 ? (totalAlloc / BytesPerMiB) / elapsedSeconds : 0.0;
        double amplification = (gcSummary.SampleCount > 0 && cleanSummary.SampleCount > 0 && cleanSummary.P50Ms > 0.0)
            ? gcSummary.P50Ms / cleanSummary.P50Ms
            : 0.0;

        return new GcFrameCorrelationSummary(
            TotalFrames: n,
            GcHitFrameCount: gcHitDurations.Count,
            CleanFrameCount: cleanDurations.Count,
            TotalGen0: totalGen0,
            TotalGen1: totalGen1,
            TotalGen2: totalGen2,
            TotalAllocatedBytes: totalAlloc,
            BytesPerFrame: (double)totalAlloc / n,
            AllocationRateMbPerSec: allocRateMbPerSec,
            GcPauseAmplification: amplification,
            GcHitOverBudgetCount: gcSummary.OverBudgetCount,
            AllFrames: allSummary,
            GcHitFrames: gcSummary,
            CleanFrames: cleanSummary,
            GcHitFrameIndices: gcHitIndices);
    }
}
