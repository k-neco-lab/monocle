using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class FrameBudgetProfilerTests
{
    [Fact]
    public void Analyze_EmptyInput_ReturnsZeroedSummaryWithBudget()
    {
        FrameBudgetProfileSummary summary = FrameBudgetProfiler.Analyze(ReadOnlySpan<double>.Empty, targetHz: 90.0);

        Assert.Equal(0, summary.SampleCount);
        Assert.Equal(90.0, summary.TargetHz);
        Assert.InRange(summary.BudgetMs, 11.111, 11.112);
        Assert.Equal(0.0, summary.MeanMs);
        Assert.Equal(0.0, summary.P50Ms);
        Assert.Equal(0.0, summary.P999Ms);
        Assert.Equal(0.0, summary.EffectiveMeanFps);
        Assert.Equal(0.0, summary.OnePercentLowFps);
        Assert.Equal(0.0, summary.PointOnePercentLowFps);
        Assert.Equal(0, summary.OverBudgetCount);
        Assert.Equal(0, summary.Over2xBudgetCount);
    }

    [Fact]
    public void Analyze_AllUnderBudget_CapsEffectiveFpsAtTargetHzWhilePreservingPureTailMs()
    {
        // 1000 frames: 990 frames at 1.0 ms, 9 frames at 4.0 ms, 1 frame at 8.0 ms (all < 11.111ms @ 90Hz).
        var samples = new double[1000];
        Array.Fill(samples, 1.0);
        for (int i = 990; i < 999; i++) samples[i] = 4.0;
        samples[999] = 8.0;

        FrameBudgetProfileSummary summary = FrameBudgetProfiler.Analyze(samples, targetHz: 90.0);

        Assert.Equal(1000, summary.SampleCount);
        Assert.Equal(1.0, summary.MinMs, 6);
        Assert.Equal(1.0, summary.P50Ms, 6);
        Assert.Equal(8.0, summary.MaxMs, 6);
        Assert.Equal(0, summary.OverBudgetCount);
        Assert.Equal(0, summary.Over2xBudgetCount);
        Assert.Equal(0.0, summary.OverBudgetRatio, 6);

        // Slowest 1% = 10 frames (9*4.0 + 1*8.0) / 10 = 4.4 ms
        Assert.Equal(4.4, summary.Slowest1PercentMeanMs, 6);
        // Slowest 0.1% = 1 frame = 8.0 ms
        Assert.Equal(8.0, summary.Slowest01PercentMeanMs, 6);

        // Budget-capped VR effective FPS should all be exactly 90.0 FPS.
        Assert.Equal(90.0, summary.EffectiveMeanFps, 4);
        Assert.Equal(90.0, summary.OnePercentLowFps, 4);
        Assert.Equal(90.0, summary.PointOnePercentLowFps, 4);
    }

    [Fact]
    public void Analyze_OverBudgetSpikes_AccuratelyComputesLowFpsAndViolationCounts()
    {
        // 1000 frames @ 120Hz (budget = 8.3333 ms, 2x = 16.6667 ms)
        // 990 frames at 5.0 ms (under budget)
        // 9 frames at 12.0 ms (over 1x budget)
        // 1 frame at 25.0 ms (over 2x budget)
        var samples = new double[1000];
        Array.Fill(samples, 5.0);
        for (int i = 990; i < 999; i++) samples[i] = 12.0;
        samples[999] = 25.0;

        FrameBudgetProfileSummary summary = FrameBudgetProfiler.Analyze(samples, targetHz: 120.0);

        Assert.Equal(10, summary.OverBudgetCount);
        Assert.Equal(1, summary.Over2xBudgetCount);
        Assert.Equal(0.01, summary.OverBudgetRatio, 6);

        // Slowest 1% = (9*12 + 25)/10 = 13.3 ms -> 1% Low FPS = 1000 / 13.3
        Assert.Equal(13.3, summary.Slowest1PercentMeanMs, 6);
        Assert.Equal(1000.0 / 13.3, summary.OnePercentLowFps, 4);

        // Slowest 0.1% = 25.0 ms -> 0.1% Low FPS = 40.0 FPS
        Assert.Equal(25.0, summary.Slowest01PercentMeanMs, 6);
        Assert.Equal(40.0, summary.PointOnePercentLowFps, 4);
        Assert.True(summary.EffectiveMeanFps < 120.0);
        Assert.True(summary.P999Ms > summary.P99Ms);
    }

    [Fact]
    public void Profiler_RejectsInvalidArgumentsAndSupportsResetAndScopes()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameBudgetProfiler(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameBudgetProfiler(double.NaN));

        var profiler = new FrameBudgetProfiler(targetHz: 144.0);
        Assert.Throws<ArgumentOutOfRangeException>(() => profiler.RecordFrameMs(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => profiler.RecordFrameMs(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => profiler.RecordFrameTicks(-1));

        using (profiler.BeginFrame())
        {
            Thread.SpinWait(64);
        }
        profiler.RecordRange([2.0, 4.0, 6.0]);
        Assert.Equal(4, profiler.Count);

        FrameBudgetProfileSummary s = profiler.ComputeSummary();
        Assert.Equal(4, s.SampleCount);
        Assert.Equal(144.0, s.TargetHz);

        profiler.Reset();
        Assert.Equal(0, profiler.Count);
        Assert.Equal(0, profiler.ComputeSummary().SampleCount);
    }
}
