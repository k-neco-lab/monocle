using System.Diagnostics;

namespace KLab.Monocle.Core;

/// <summary>
/// VR refresh-rate-budget-aware frame-time distribution and effective low-FPS summary.
/// Reports both pure frame-work latency percentiles (P50/P95/P99/P99.9/Max, slowest 1% / 0.1% means)
/// and budget-capped VR effective FPS (Mean / 1% Low / 0.1% Low FPS) alongside over-budget frame counts.
/// </summary>
public readonly record struct FrameBudgetProfileSummary(
    int SampleCount,
    double TargetHz,
    double BudgetMs,
    double MeanMs,
    double MinMs,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double P999Ms,
    double MaxMs,
    double Slowest1PercentMeanMs,
    double Slowest01PercentMeanMs,
    double EffectiveMeanFps,
    double OnePercentLowFps,
    double PointOnePercentLowFps,
    int OverBudgetCount,
    int Over2xBudgetCount,
    double OverBudgetRatio);

/// <summary>
/// Generic VR refresh-rate-budget-aware frame-time profiler for microbenchmarks, sustained capture/UI loops,
/// and automated performance regression gates.
/// </summary>
public sealed class FrameBudgetProfiler
{
    private readonly List<double> _durationsMs;

    public FrameBudgetProfiler(double targetHz = 90.0, int initialCapacity = 1024)
    {
        if (!double.IsFinite(targetHz) || targetHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetHz), targetHz, "Target refresh rate must be finite and positive.");
        }

        if (initialCapacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initialCapacity), initialCapacity, "Initial capacity cannot be negative.");
        }

        TargetHz = targetHz;
        BudgetMs = 1000.0 / targetHz;
        _durationsMs = new List<double>(initialCapacity);
    }

    public double TargetHz { get; }

    public double BudgetMs { get; }

    public int Count => _durationsMs.Count;

    public IReadOnlyList<double> SamplesMs => _durationsMs;

    public void RecordFrameMs(double frameDurationMs)
    {
        if (!double.IsFinite(frameDurationMs) || frameDurationMs < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameDurationMs), frameDurationMs, "Frame duration must be finite and non-negative.");
        }

        _durationsMs.Add(frameDurationMs);
    }

    public void RecordFrameTicks(long stopwatchTicks)
    {
        if (stopwatchTicks < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stopwatchTicks), stopwatchTicks, "Stopwatch ticks cannot be negative.");
        }

        double ms = stopwatchTicks * 1000.0 / Stopwatch.Frequency;
        _durationsMs.Add(ms);
    }

    public void RecordRange(ReadOnlySpan<double> frameDurationsMs)
    {
        for (int i = 0; i < frameDurationsMs.Length; i++)
        {
            RecordFrameMs(frameDurationsMs[i]);
        }
    }

    public FrameScope BeginFrame() => new(this, Stopwatch.GetTimestamp());

    public void Reset() => _durationsMs.Clear();

    public FrameBudgetProfileSummary ComputeSummary()
    {
        if (_durationsMs.Count == 0)
        {
            return CreateEmptySummary(TargetHz);
        }

        double[] copy = _durationsMs.ToArray();
        return AnalyzeCore(copy, TargetHz);
    }

    public static FrameBudgetProfileSummary Analyze(ReadOnlySpan<double> frameDurationsMs, double targetHz = 90.0)
    {
        if (!double.IsFinite(targetHz) || targetHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetHz), targetHz, "Target refresh rate must be finite and positive.");
        }

        if (frameDurationsMs.IsEmpty)
        {
            return CreateEmptySummary(targetHz);
        }

        double[] copy = new double[frameDurationsMs.Length];
        for (int i = 0; i < frameDurationsMs.Length; i++)
        {
            double v = frameDurationsMs[i];
            if (!double.IsFinite(v) || v < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(frameDurationsMs), v, $"Frame duration at index {i} must be finite and non-negative.");
            }
            copy[i] = v;
        }

        return AnalyzeCore(copy, targetHz);
    }

    private static FrameBudgetProfileSummary CreateEmptySummary(double targetHz) => new(
        SampleCount: 0,
        TargetHz: targetHz,
        BudgetMs: 1000.0 / targetHz,
        MeanMs: 0.0,
        MinMs: 0.0,
        P50Ms: 0.0,
        P95Ms: 0.0,
        P99Ms: 0.0,
        P999Ms: 0.0,
        MaxMs: 0.0,
        Slowest1PercentMeanMs: 0.0,
        Slowest01PercentMeanMs: 0.0,
        EffectiveMeanFps: 0.0,
        OnePercentLowFps: 0.0,
        PointOnePercentLowFps: 0.0,
        OverBudgetCount: 0,
        Over2xBudgetCount: 0,
        OverBudgetRatio: 0.0);

    private static FrameBudgetProfileSummary AnalyzeCore(double[] values, double targetHz)
    {
        int n = values.Length;
        double budgetMs = 1000.0 / targetHz;
        double doubleBudgetMs = budgetMs * 2.0;

        Array.Sort(values);

        double sumMs = 0.0;
        double sumEffectiveMs = 0.0;
        int overBudget = 0;
        int over2xBudget = 0;

        for (int i = 0; i < n; i++)
        {
            double v = values[i];
            sumMs += v;
            sumEffectiveMs += Math.Max(budgetMs, v);
            if (v > budgetMs) overBudget++;
            if (v > doubleBudgetMs) over2xBudget++;
        }

        double meanMs = sumMs / n;
        double slowest1MeanMs = ComputeTailMeanSorted(values, 0.01, floorMs: 0.0);
        double slowest01MeanMs = ComputeTailMeanSorted(values, 0.001, floorMs: 0.0);

        double effectiveMeanMs = sumEffectiveMs / n;
        double effective1PctMs = ComputeTailMeanSorted(values, 0.01, floorMs: budgetMs);
        double effective01PctMs = ComputeTailMeanSorted(values, 0.001, floorMs: budgetMs);

        return new FrameBudgetProfileSummary(
            SampleCount: n,
            TargetHz: targetHz,
            BudgetMs: budgetMs,
            MeanMs: meanMs,
            MinMs: values[0],
            P50Ms: PerfTelemetryAccumulator.ComputePercentileSorted(values, 0.50),
            P95Ms: PerfTelemetryAccumulator.ComputePercentileSorted(values, 0.95),
            P99Ms: PerfTelemetryAccumulator.ComputePercentileSorted(values, 0.99),
            P999Ms: PerfTelemetryAccumulator.ComputePercentileSorted(values, 0.999),
            MaxMs: values[^1],
            Slowest1PercentMeanMs: slowest1MeanMs,
            Slowest01PercentMeanMs: slowest01MeanMs,
            EffectiveMeanFps: effectiveMeanMs > 0.0 ? 1000.0 / effectiveMeanMs : 0.0,
            OnePercentLowFps: effective1PctMs > 0.0 ? 1000.0 / effective1PctMs : 0.0,
            PointOnePercentLowFps: effective01PctMs > 0.0 ? 1000.0 / effective01PctMs : 0.0,
            OverBudgetCount: overBudget,
            Over2xBudgetCount: over2xBudget,
            OverBudgetRatio: (double)overBudget / n);
    }

    private static double ComputeTailMeanSorted(double[] sortedValues, double tailFraction, double floorMs)
    {
        int n = sortedValues.Length;
        int tailCount = Math.Clamp((int)Math.Ceiling(n * tailFraction), 1, n);
        int start = n - tailCount;
        double sum = 0.0;
        for (int i = start; i < n; i++)
        {
            double v = sortedValues[i];
            sum += floorMs > 0.0 ? Math.Max(floorMs, v) : v;
        }
        return sum / tailCount;
    }

    public readonly struct FrameScope : IDisposable
    {
        private readonly FrameBudgetProfiler _profiler;
        private readonly long _startTimestamp;

        internal FrameScope(FrameBudgetProfiler profiler, long startTimestamp)
        {
            _profiler = profiler;
            _startTimestamp = startTimestamp;
        }

        public void Dispose()
        {
            long elapsed = Math.Max(0L, Stopwatch.GetTimestamp() - _startTimestamp);
            _profiler.RecordFrameTicks(elapsed);
        }
    }
}
