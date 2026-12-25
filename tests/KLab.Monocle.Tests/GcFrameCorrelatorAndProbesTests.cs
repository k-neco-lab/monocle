using KLab.Monocle.Testing;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class GcFrameCorrelatorAndProbesTests
{
    private sealed class SequenceGcSource : IGcCounterSource
    {
        private readonly Queue<GcCountersSnapshot> _snapshots;
        private GcCountersSnapshot _last;

        public SequenceGcSource(IEnumerable<GcCountersSnapshot> snapshots)
        {
            _snapshots = new Queue<GcCountersSnapshot>(snapshots);
        }

        public GcCountersSnapshot Capture()
        {
            if (_snapshots.Count > 0)
            {
                _last = _snapshots.Dequeue();
            }
            return _last;
        }
    }

    [Fact]
    public void GcFrameCorrelator_SplitsGcHitAndCleanFramesAndComputesAmplification()
    {
        var correlator = new GcFrameCorrelator(targetHz: 90.0);

        // 4 clean frames @ 0.5 ms allocating 4096 B each, plus 1 Gen0 GC-hit frame @ 12.5 ms (over 11.11ms budget)
        correlator.RecordFrame(0.5, new GcCountersSnapshot(0, 0, 0, 0), new GcCountersSnapshot(0, 0, 0, 4096));
        correlator.RecordFrame(0.5, new GcCountersSnapshot(0, 0, 0, 4096), new GcCountersSnapshot(0, 0, 0, 8192));
        correlator.RecordFrame(12.5, new GcCountersSnapshot(0, 0, 0, 8192), new GcCountersSnapshot(1, 0, 0, 16384));
        correlator.RecordFrame(0.5, new GcCountersSnapshot(1, 0, 0, 16384), new GcCountersSnapshot(1, 0, 0, 20480));
        correlator.RecordFrame(0.5, new GcCountersSnapshot(1, 0, 0, 20480), new GcCountersSnapshot(1, 0, 0, 24576));

        GcFrameCorrelationSummary summary = correlator.ComputeSummary(elapsedSecondsOverride: 1.0);

        Assert.Equal(5, summary.TotalFrames);
        Assert.Equal(1, summary.GcHitFrameCount);
        Assert.Equal(4, summary.CleanFrameCount);
        Assert.Equal(1, summary.TotalGen0);
        Assert.Equal(0, summary.TotalGen1);
        Assert.Equal(0, summary.TotalGen2);
        Assert.Equal(24576, summary.TotalAllocatedBytes);
        Assert.Equal(24576.0 / 5.0, summary.BytesPerFrame, 4);
        Assert.Equal(24576.0 / (1024.0 * 1024.0), summary.AllocationRateMbPerSec, 6);
        Assert.Equal(25.0, summary.GcPauseAmplification, 4); // 12.5 / 0.5
        Assert.Equal(1, summary.GcHitOverBudgetCount);
        Assert.Equal([2], summary.GcHitFrameIndices);
        Assert.Equal(0.5, summary.CleanFrames.P50Ms, 6);
        Assert.Equal(12.5, summary.GcHitFrames.P50Ms, 6);
    }

    [Fact]
    public void GcFrameCorrelator_EmptyAndMeasureFrameReturnValueWork()
    {
        var correlator = new GcFrameCorrelator(targetHz: 120.0);
        GcFrameCorrelationSummary empty = correlator.ComputeSummary();
        Assert.Equal(0, empty.TotalFrames);
        Assert.Equal(0.0, empty.GcPauseAmplification);

        int value = correlator.MeasureFrame(() => 42, out GcFrameSample sample);
        Assert.Equal(42, value);
        Assert.Equal(0, sample.FrameIndex);
        Assert.True(sample.DurationMs >= 0.0);
    }

    [Fact]
    public void SummonSpikeProbe_SeparatesFirstFrameSpikeFromSettlingWindowAndCountsSubmits()
    {
        // 3 rounds, 2 idle warmup frames, 5 window frames per round (15 total measured frames)
        var options = new SummonSpikeProbeOptions(Rounds: 3, IdleWarmupFrames: 2, WindowFramesPerRound: 5, TargetHz: 90.0);
        int idleCalls = 0;
        int summonCalls = 0;
        int submits = 0;
        int currentFrameIdx = 0;

        // Provide deterministic durations: frame 0 of each round = 4.0 ms, follow-up frames = 0.2 ms.
        var gcSnapshots = new List<GcCountersSnapshot>();
        long alloc = 0;
        for (int i = 0; i < 15; i++)
        {
            gcSnapshots.Add(new GcCountersSnapshot(0, 0, 0, alloc));
            alloc += (i % 5 == 0) ? 10_000 : 1_000;
            gcSnapshots.Add(new GcCountersSnapshot(0, 0, 0, alloc));
        }

        SummonSpikeProbeResult result = SummonSpikeProbe.Run(
            options,
            prepareIdle: _ => idleCalls++,
            triggerSummon: _ =>
            {
                summonCalls++;
                submits += 2;
            },
            stepFrame: (_, frame) =>
            {
                currentFrameIdx = frame;
                if (frame > 0) submits += 1;
            },
            readTextureSubmits: () => submits,
            gcSource: new SequenceGcSource(gcSnapshots),
            elapsedMsProvider: () => currentFrameIdx == 0 ? 4.0 : 0.2);

        Assert.Equal(3, idleCalls);
        Assert.Equal(3, summonCalls);
        Assert.Equal(3, result.FirstFrame.SampleCount);
        Assert.Equal(4.0, result.FirstFrame.P50Ms, 6);
        Assert.Equal(15, result.Window.SampleCount);
        Assert.Equal(0.2, result.Window.P50Ms, 6);
        Assert.Equal(4.0, result.Window.MaxMs, 6);
        Assert.Equal(3 * (2 + 4), result.TotalTextureSubmits);
        Assert.Equal(3 * (10_000 + 4 * 1_000), result.GcCorrelation.TotalAllocatedBytes);
    }

    [Fact]
    public void TransitionWindowProbe_TracksPerRoundAndPeakTextureSubmits()
    {
        var options = new TransitionWindowProbeOptions(Rounds: 2, WindowFramesPerRound: 4, TargetHz: 90.0);
        int submits = 0;
        int lastFrame = 0;

        TransitionWindowProbeResult result = TransitionWindowProbe.Run(
            options,
            triggerTransition: _ => { },
            stepFrame: (_, frame) =>
            {
                lastFrame = frame;
                submits += frame == 0 ? 3 : 1;
            },
            readTextureSubmits: () => submits,
            elapsedMsProvider: () => lastFrame == 0 ? 1.5 : 0.3);

        Assert.Equal(2, result.Rounds);
        Assert.Equal(8, result.Window.SampleCount);
        Assert.Equal(12, result.TotalTextureSubmits);
        Assert.Equal(6.0, result.TextureSubmitsPerRound, 6);
        Assert.Equal(3, result.MaxTextureSubmitsInSingleFrame);
        Assert.Equal([6, 6], result.RoundTextureSubmits);
    }
}
