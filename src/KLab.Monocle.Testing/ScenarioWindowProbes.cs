using System.Diagnostics;
using KLab.Monocle.Core;

namespace KLab.Monocle.Testing;

/// <summary>
/// Configuration for <see cref="SummonSpikeProbe"/> measuring cold/warm state-transition first-frame spikes
/// and follow-up N-frame settling windows.
/// </summary>
public readonly record struct SummonSpikeProbeOptions(
    int Rounds = 10,
    int IdleWarmupFrames = 5,
    int WindowFramesPerRound = 45,
    double TargetHz = 90.0)
{
    public void Validate()
    {
        if (Rounds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Rounds), Rounds, "Rounds must be positive.");
        }
        if (IdleWarmupFrames < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(IdleWarmupFrames), IdleWarmupFrames, "Idle warmup frames cannot be negative.");
        }
        if (WindowFramesPerRound <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(WindowFramesPerRound), WindowFramesPerRound, "Window frames per round must be positive.");
        }
        if (!double.IsFinite(TargetHz) || TargetHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(TargetHz), TargetHz, "Target refresh rate must be finite and positive.");
        }
    }
}

/// <summary>
/// Aggregated result of a <see cref="SummonSpikeProbe"/> run.
/// </summary>
public readonly record struct SummonSpikeProbeResult(
    int Rounds,
    int WindowFramesPerRound,
    FrameBudgetProfileSummary FirstFrame,
    FrameBudgetProfileSummary Window,
    GcFrameCorrelationSummary GcCorrelation,
    long TotalTextureSubmits);

/// <summary>
/// Generic scenario probe for measuring cold/warm summon first-frame latency spikes,
/// subsequent N-frame settling windows, texture resubmits, and GC allocations.
/// </summary>
public static class SummonSpikeProbe
{
    public static SummonSpikeProbeResult Run(
        SummonSpikeProbeOptions options,
        Action<int>? prepareIdle,
        Action<int> triggerSummon,
        Action<int, int> stepFrame,
        Func<int>? readTextureSubmits = null,
        IGcCounterSource? gcSource = null,
        Func<double>? elapsedMsProvider = null)
    {
        options.Validate();
        ArgumentNullException.ThrowIfNull(triggerSummon);
        ArgumentNullException.ThrowIfNull(stepFrame);

        IGcCounterSource gc = gcSource ?? RuntimeGcCounterSource.Instance;
        var firstFrameProfiler = new FrameBudgetProfiler(options.TargetHz, options.Rounds);
        var windowProfiler = new FrameBudgetProfiler(options.TargetHz, options.Rounds * options.WindowFramesPerRound);
        var gcCorrelator = new GcFrameCorrelator(options.TargetHz, gc);
        long totalSubmits = 0;

        for (int round = 0; round < options.Rounds; round++)
        {
            prepareIdle?.Invoke(round);
            for (int idle = 0; idle < options.IdleWarmupFrames; idle++)
            {
                stepFrame(round, -(options.IdleWarmupFrames - idle));
            }

            int submitsBefore = readTextureSubmits?.Invoke() ?? 0;

            for (int frame = 0; frame < options.WindowFramesPerRound; frame++)
            {
                GcCountersSnapshot gcBefore = gc.Capture();
                double durationMs;

                if (elapsedMsProvider is not null)
                {
                    if (frame == 0) triggerSummon(round);
                    stepFrame(round, frame);
                    durationMs = elapsedMsProvider();
                }
                else
                {
                    long t0 = Stopwatch.GetTimestamp();
                    if (frame == 0) triggerSummon(round);
                    stepFrame(round, frame);
                    durationMs = Math.Max(0L, Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                }

                GcCountersSnapshot gcAfter = gc.Capture();
                if (frame == 0)
                {
                    firstFrameProfiler.RecordFrameMs(durationMs);
                }
                windowProfiler.RecordFrameMs(durationMs);
                gcCorrelator.RecordFrame(durationMs, gcBefore, gcAfter);
            }

            if (readTextureSubmits is not null)
            {
                int submitsAfter = readTextureSubmits();
                totalSubmits += Math.Max(0, submitsAfter - submitsBefore);
            }
        }

        return new SummonSpikeProbeResult(
            Rounds: options.Rounds,
            WindowFramesPerRound: options.WindowFramesPerRound,
            FirstFrame: firstFrameProfiler.ComputeSummary(),
            Window: windowProfiler.ComputeSummary(),
            GcCorrelation: gcCorrelator.ComputeSummary(),
            TotalTextureSubmits: totalSubmits);
    }

    public static async Task<SummonSpikeProbeResult> RunAsync(
        SummonSpikeProbeOptions options,
        Func<int, CancellationToken, Task>? prepareIdleAsync,
        Func<int, CancellationToken, Task> triggerSummonAsync,
        Func<int, int, CancellationToken, Task> stepFrameAsync,
        Func<int>? readTextureSubmits = null,
        IGcCounterSource? gcSource = null,
        CancellationToken cancellationToken = default)
    {
        options.Validate();
        ArgumentNullException.ThrowIfNull(triggerSummonAsync);
        ArgumentNullException.ThrowIfNull(stepFrameAsync);

        IGcCounterSource gc = gcSource ?? RuntimeGcCounterSource.Instance;
        var firstFrameProfiler = new FrameBudgetProfiler(options.TargetHz, options.Rounds);
        var windowProfiler = new FrameBudgetProfiler(options.TargetHz, options.Rounds * options.WindowFramesPerRound);
        var gcCorrelator = new GcFrameCorrelator(options.TargetHz, gc);
        long totalSubmits = 0;

        for (int round = 0; round < options.Rounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (prepareIdleAsync is not null)
            {
                await prepareIdleAsync(round, cancellationToken).ConfigureAwait(false);
            }
            for (int idle = 0; idle < options.IdleWarmupFrames; idle++)
            {
                await stepFrameAsync(round, -(options.IdleWarmupFrames - idle), cancellationToken).ConfigureAwait(false);
            }

            int submitsBefore = readTextureSubmits?.Invoke() ?? 0;

            for (int frame = 0; frame < options.WindowFramesPerRound; frame++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                GcCountersSnapshot gcBefore = gc.Capture();
                long t0 = Stopwatch.GetTimestamp();
                if (frame == 0)
                {
                    await triggerSummonAsync(round, cancellationToken).ConfigureAwait(false);
                }
                await stepFrameAsync(round, frame, cancellationToken).ConfigureAwait(false);
                double durationMs = Math.Max(0L, Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                GcCountersSnapshot gcAfter = gc.Capture();

                if (frame == 0)
                {
                    firstFrameProfiler.RecordFrameMs(durationMs);
                }
                windowProfiler.RecordFrameMs(durationMs);
                gcCorrelator.RecordFrame(durationMs, gcBefore, gcAfter);
            }

            if (readTextureSubmits is not null)
            {
                int submitsAfter = readTextureSubmits();
                totalSubmits += Math.Max(0, submitsAfter - submitsBefore);
            }
        }

        return new SummonSpikeProbeResult(
            Rounds: options.Rounds,
            WindowFramesPerRound: options.WindowFramesPerRound,
            FirstFrame: firstFrameProfiler.ComputeSummary(),
            Window: windowProfiler.ComputeSummary(),
            GcCorrelation: gcCorrelator.ComputeSummary(),
            TotalTextureSubmits: totalSubmits);
    }
}

/// <summary>
/// Configuration for <see cref="TransitionWindowProbe"/> measuring animation/transition windows
/// (frame timing, GC allocations, and surface/texture resubmission counts).
/// </summary>
public readonly record struct TransitionWindowProbeOptions(
    int Rounds = 10,
    int WindowFramesPerRound = 45,
    double TargetHz = 90.0)
{
    public void Validate()
    {
        if (Rounds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Rounds), Rounds, "Rounds must be positive.");
        }
        if (WindowFramesPerRound <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(WindowFramesPerRound), WindowFramesPerRound, "Window frames per round must be positive.");
        }
        if (!double.IsFinite(TargetHz) || TargetHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(TargetHz), TargetHz, "Target refresh rate must be finite and positive.");
        }
    }
}

/// <summary>
/// Aggregated result of a <see cref="TransitionWindowProbe"/> run.
/// </summary>
public readonly record struct TransitionWindowProbeResult(
    int Rounds,
    int WindowFramesPerRound,
    FrameBudgetProfileSummary Window,
    GcFrameCorrelationSummary GcCorrelation,
    long TotalTextureSubmits,
    double TextureSubmitsPerRound,
    int MaxTextureSubmitsInSingleFrame,
    IReadOnlyList<int> RoundTextureSubmits);

/// <summary>
/// Generic scenario probe for measuring transition/animation windows across N rounds,
/// tracking frame latency, 1%/0.1% Low FPS, GC allocations, and per-frame texture resubmits.
/// </summary>
public static class TransitionWindowProbe
{
    public static TransitionWindowProbeResult Run(
        TransitionWindowProbeOptions options,
        Action<int> triggerTransition,
        Action<int, int> stepFrame,
        Func<int>? readTextureSubmits = null,
        IGcCounterSource? gcSource = null,
        Func<double>? elapsedMsProvider = null)
    {
        options.Validate();
        ArgumentNullException.ThrowIfNull(triggerTransition);
        ArgumentNullException.ThrowIfNull(stepFrame);

        IGcCounterSource gc = gcSource ?? RuntimeGcCounterSource.Instance;
        var windowProfiler = new FrameBudgetProfiler(options.TargetHz, options.Rounds * options.WindowFramesPerRound);
        var gcCorrelator = new GcFrameCorrelator(options.TargetHz, gc);
        var roundSubmits = new int[options.Rounds];
        long totalSubmits = 0;
        int maxFrameSubmits = 0;

        for (int round = 0; round < options.Rounds; round++)
        {
            triggerTransition(round);
            int roundSubmitTotal = 0;

            for (int frame = 0; frame < options.WindowFramesPerRound; frame++)
            {
                int frameSubmitsBefore = readTextureSubmits?.Invoke() ?? 0;
                GcCountersSnapshot gcBefore = gc.Capture();
                double durationMs;

                if (elapsedMsProvider is not null)
                {
                    stepFrame(round, frame);
                    durationMs = elapsedMsProvider();
                }
                else
                {
                    long t0 = Stopwatch.GetTimestamp();
                    stepFrame(round, frame);
                    durationMs = Math.Max(0L, Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                }

                GcCountersSnapshot gcAfter = gc.Capture();
                if (readTextureSubmits is not null)
                {
                    int delta = Math.Max(0, readTextureSubmits() - frameSubmitsBefore);
                    roundSubmitTotal += delta;
                    if (delta > maxFrameSubmits) maxFrameSubmits = delta;
                }

                windowProfiler.RecordFrameMs(durationMs);
                gcCorrelator.RecordFrame(durationMs, gcBefore, gcAfter);
            }

            roundSubmits[round] = roundSubmitTotal;
            totalSubmits += roundSubmitTotal;
        }

        return new TransitionWindowProbeResult(
            Rounds: options.Rounds,
            WindowFramesPerRound: options.WindowFramesPerRound,
            Window: windowProfiler.ComputeSummary(),
            GcCorrelation: gcCorrelator.ComputeSummary(),
            TotalTextureSubmits: totalSubmits,
            TextureSubmitsPerRound: (double)totalSubmits / options.Rounds,
            MaxTextureSubmitsInSingleFrame: maxFrameSubmits,
            RoundTextureSubmits: roundSubmits);
    }

    public static async Task<TransitionWindowProbeResult> RunAsync(
        TransitionWindowProbeOptions options,
        Func<int, CancellationToken, Task> triggerTransitionAsync,
        Func<int, int, CancellationToken, Task> stepFrameAsync,
        Func<int>? readTextureSubmits = null,
        IGcCounterSource? gcSource = null,
        CancellationToken cancellationToken = default)
    {
        options.Validate();
        ArgumentNullException.ThrowIfNull(triggerTransitionAsync);
        ArgumentNullException.ThrowIfNull(stepFrameAsync);

        IGcCounterSource gc = gcSource ?? RuntimeGcCounterSource.Instance;
        var windowProfiler = new FrameBudgetProfiler(options.TargetHz, options.Rounds * options.WindowFramesPerRound);
        var gcCorrelator = new GcFrameCorrelator(options.TargetHz, gc);
        var roundSubmits = new int[options.Rounds];
        long totalSubmits = 0;
        int maxFrameSubmits = 0;

        for (int round = 0; round < options.Rounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await triggerTransitionAsync(round, cancellationToken).ConfigureAwait(false);
            int roundSubmitTotal = 0;

            for (int frame = 0; frame < options.WindowFramesPerRound; frame++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int frameSubmitsBefore = readTextureSubmits?.Invoke() ?? 0;
                GcCountersSnapshot gcBefore = gc.Capture();
                long t0 = Stopwatch.GetTimestamp();
                await stepFrameAsync(round, frame, cancellationToken).ConfigureAwait(false);
                double durationMs = Math.Max(0L, Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                GcCountersSnapshot gcAfter = gc.Capture();

                if (readTextureSubmits is not null)
                {
                    int delta = Math.Max(0, readTextureSubmits() - frameSubmitsBefore);
                    roundSubmitTotal += delta;
                    if (delta > maxFrameSubmits) maxFrameSubmits = delta;
                }

                windowProfiler.RecordFrameMs(durationMs);
                gcCorrelator.RecordFrame(durationMs, gcBefore, gcAfter);
            }

            roundSubmits[round] = roundSubmitTotal;
            totalSubmits += roundSubmitTotal;
        }

        return new TransitionWindowProbeResult(
            Rounds: options.Rounds,
            WindowFramesPerRound: options.WindowFramesPerRound,
            Window: windowProfiler.ComputeSummary(),
            GcCorrelation: gcCorrelator.ComputeSummary(),
            TotalTextureSubmits: totalSubmits,
            TextureSubmitsPerRound: (double)totalSubmits / options.Rounds,
            MaxTextureSubmitsInSingleFrame: maxFrameSubmits,
            RoundTextureSubmits: roundSubmits);
    }
}
