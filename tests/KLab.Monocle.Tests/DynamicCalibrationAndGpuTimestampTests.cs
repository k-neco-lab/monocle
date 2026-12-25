using KLab.Monocle.Core;
using KLab.Monocle.Testing;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class DynamicCalibrationAndGpuTimestampTests
{
    [Fact]
    public void DynamicCalibrationPattern_CleanSequenceAndDynamicResize_ZeroDefects()
    {
        var auditor = new FullFrameAuditor(expectedScreenId: 1);

        // Phase 1: 640x360 LocalDirtyRect incremental frames
        int w1 = 640, h1 = 360;
        byte[] buf1 = new byte[w1 * h1 * 4];
        DynamicCalibrationPattern.RenderFullFrame(buf1, w1, h1, screenId: 1, CalibrationSceneMode.LocalDirtyRect, frameSeq: 0);
        auditor.AuditBgra(buf1, w1, h1);

        for (int seq = 1; seq <= 15; seq++)
        {
            PixelRect dirty = DynamicCalibrationPattern.UpdateDynamic(buf1, w1, h1, CalibrationSceneMode.LocalDirtyRect, seq - 1, seq);
            Assert.False(dirty.IsEmpty);
            auditor.AuditBgra(buf1, w1, h1);
        }

        // Phase 2: Resize to 800x450 FullScreenSweep in RGBA8 format
        int w2 = 800, h2 = 450;
        byte[] buf2 = new byte[w2 * h2 * 4];
        for (int seq = 16; seq <= 25; seq++)
        {
            DynamicCalibrationPattern.RenderFullFrame(buf2, w2, h2, screenId: 1, CalibrationSceneMode.FullScreenSweep, frameSeq: seq, CalibrationPixelFormat.Rgba8);
            auditor.AuditRgba(buf2, w2, h2);
        }

        Assert.Equal(26, auditor.Stats.FramesAudited);
        Assert.Equal(26, auditor.Stats.FramesValid);
        Assert.Equal(16, auditor.Stats.LocalModeFrames);
        Assert.Equal(10, auditor.Stats.FullModeFrames);
        Assert.Equal(1, auditor.Stats.ResizesObserved);
        Assert.Equal(25, auditor.Stats.MaxFrameSeqSeen);
        Assert.Equal(0, auditor.Stats.TotalDefects);
        Assert.Equal(string.Empty, auditor.Stats.FirstFailure);
    }

    [Fact]
    public void DynamicCalibrationPattern_DetectsEveryDefectClassDeterministically()
    {
        const int w = 640, h = 360;

        // 1. Cross-bleed (render Screen 2, audit expecting Screen 0)
        {
            byte[] buf = new byte[w * h * 4];
            DynamicCalibrationPattern.RenderFullFrame(buf, w, h, screenId: 2, CalibrationSceneMode.FullScreenSweep, frameSeq: 1);
            var auditor = new FullFrameAuditor(expectedScreenId: 0);
            auditor.AuditBgra(buf, w, h);
            Assert.Equal(1, auditor.Stats.CrossBleed);
            Assert.Equal(0, auditor.Stats.FramesValid);
        }

        // 2. Tearing (top barcode seq=5, mid/bot barcode seq=6)
        {
            byte[] buf = new byte[w * h * 4];
            DynamicCalibrationPattern.RenderFullFrame(buf, w, h, screenId: 0, CalibrationSceneMode.FullScreenSweep, frameSeq: 6);
            DynamicCalibrationPattern.RenderBarcode(buf, w, h, DynamicCalibrationPattern.TopBarcodeRect(w, h), frameSeq: 5);
            var auditor = new FullFrameAuditor(expectedScreenId: 0);
            auditor.AuditBgra(buf, w, h);
            Assert.Equal(1, auditor.Stats.Tearing);
        }

        // 3. Ghosting (leave previous sweep slot lit)
        {
            byte[] buf = new byte[w * h * 4];
            DynamicCalibrationPattern.RenderFullFrame(buf, w, h, screenId: 0, CalibrationSceneMode.LocalDirtyRect, frameSeq: 3);
            PixelRect staleSlot = DynamicCalibrationPattern.CellRect(DynamicCalibrationPattern.LocalSweepRect(w, h), 2, DynamicCalibrationPattern.LocalSweepSlots);
            DynamicCalibrationPattern.FillRect(buf, w, h, staleSlot, DynamicCalibrationPattern.SweepActive);
            var auditor = new FullFrameAuditor(expectedScreenId: 0);
            auditor.AuditBgra(buf, w, h);
            Assert.Equal(1, auditor.Stats.Ghosting);
        }

        // 4. Flicker-back (seq 10 followed by seq 8)
        {
            byte[] buf = new byte[w * h * 4];
            var auditor = new FullFrameAuditor(expectedScreenId: 0);
            DynamicCalibrationPattern.RenderFullFrame(buf, w, h, screenId: 0, CalibrationSceneMode.FullScreenSweep, frameSeq: 10);
            auditor.AuditBgra(buf, w, h);
            DynamicCalibrationPattern.RenderFullFrame(buf, w, h, screenId: 0, CalibrationSceneMode.FullScreenSweep, frameSeq: 8);
            auditor.AuditBgra(buf, w, h);
            Assert.Equal(1, auditor.Stats.FramesValid);
            Assert.Equal(1, auditor.Stats.FlickerBack);
        }

        // 5. Black-frame flicker
        {
            byte[] black = new byte[w * h * 4];
            var auditor = new FullFrameAuditor(expectedScreenId: 0);
            auditor.AuditBgra(black, w, h);
            Assert.Equal(1, auditor.Stats.BlackWhiteFlicker);
        }

        // 6. Horizontal flip detection
        {
            byte[] buf = new byte[w * h * 4];
            DynamicCalibrationPattern.RenderFullFrame(buf, w, h, screenId: 0, CalibrationSceneMode.FullScreenSweep, frameSeq: 1);
            byte[] flipped = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int src = (y * w + (w - 1 - x)) * 4;
                    int dst = (y * w + x) * 4;
                    flipped[dst] = buf[src];
                    flipped[dst + 1] = buf[src + 1];
                    flipped[dst + 2] = buf[src + 2];
                    flipped[dst + 3] = buf[src + 3];
                }
            }
            var auditor = new FullFrameAuditor(expectedScreenId: 0);
            auditor.AuditBgra(flipped, w, h);
            Assert.Equal(1, auditor.Stats.FlipOrRotation);
        }
    }

    private sealed class DeterministicGpuTimestampBackend : IGpuTimestampBackend
    {
        private readonly Queue<GpuTimestampQueryResult> _results;
        private int _nextSlot;

        public int BeginCount { get; private set; }
        public int EndCount { get; private set; }
        public bool Disposed { get; private set; }

        public DeterministicGpuTimestampBackend(IEnumerable<GpuTimestampQueryResult> results)
        {
            _results = new Queue<GpuTimestampQueryResult>(results);
        }

        public int CreateQuerySlot() => _nextSlot++;
        public void BeginPass(int slot) => BeginCount++;
        public void EndPass(int slot) => EndCount++;

        public GpuTimestampQueryResult TryResolve(int slot, bool waitForCompletion)
        {
            if (_results.Count == 0)
            {
                return new GpuTimestampQueryResult(false, false, 0, 0, 0);
            }
            return _results.Dequeue();
        }

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void D3D11GpuTimestampProfiler_RetriesDisjointAndAggregatesPerPassSummaries()
    {
        // Frequency = 1_000_000 Hz -> 1000 ticks = 1.0 ms.
        var backend = new DeterministicGpuTimestampBackend([
            // Attempt 1 of sync MeasurePass: disjoint -> triggers retry
            new GpuTimestampQueryResult(Ready: true, Disjoint: true, Frequency: 1_000_000, StartTicks: 0, EndTicks: 0),
            // Attempt 2 of sync MeasurePass: valid 2.5 ms
            new GpuTimestampQueryResult(Ready: true, Disjoint: false, Frequency: 1_000_000, StartTicks: 1000, EndTicks: 3500),
            // Async scope 1: not ready on first poll, ready on flush (1.5 ms)
            new GpuTimestampQueryResult(Ready: false, Disjoint: false, Frequency: 0, StartTicks: 0, EndTicks: 0),
            new GpuTimestampQueryResult(Ready: true, Disjoint: false, Frequency: 1_000_000, StartTicks: 5000, EndTicks: 6500),
            // Async scope 2: valid 4.0 ms on flush
            new GpuTimestampQueryResult(Ready: true, Disjoint: false, Frequency: 1_000_000, StartTicks: 7000, EndTicks: 11000),
        ]);

        using (var profiler = new D3D11GpuTimestampProfiler(backend, bufferedSlots: 3, maxDisjointRetries: 2))
        {
            int workRuns = 0;
            double? measured = profiler.MeasurePass("ColorConvert", () => workRuns++, waitForResult: true);

            Assert.Equal(2, workRuns);
            Assert.NotNull(measured);
            Assert.Equal(2.5, measured!.Value, 6);

            using (profiler.BeginScope("ColorConvert")) { }
            Assert.Equal(0, profiler.PollCompleted());
            Assert.Equal(1, profiler.InFlightCount);

            // BeginScope automatically polls completed slots, resolving ColorConvert (1.5 ms) before enqueuing Composite.
            using (profiler.BeginScope("Composite")) { }
            Assert.Equal(1, profiler.InFlightCount);
            int flushed = profiler.FlushAndResolveAll();
            Assert.Equal(1, flushed);
            Assert.Equal(0, profiler.InFlightCount);

            GpuPassSummary conv = profiler.GetPassSummary("ColorConvert");
            Assert.Equal(2, conv.ValidSamples);
            Assert.Equal(1, conv.DisjointSkippedCount);
            Assert.Equal(1.5, conv.MinMs, 6);
            Assert.Equal(2.5, conv.MaxMs, 6);
            Assert.Equal(2.0, conv.MeanMs, 6);

            GpuPassSummary comp = profiler.GetPassSummary("Composite");
            Assert.Equal(1, comp.ValidSamples);
            Assert.Equal(4.0, comp.P50Ms, 6);
            Assert.Equal(2, profiler.GetAllSummaries().Count);
        }

        Assert.True(backend.Disposed);
    }

    [Fact]
    public void D3D11GpuTimestampProfiler_NonWindowsFactoryThrowsPlatformNotSupported()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<PlatformNotSupportedException>(() =>
                D3D11GpuTimestampProfiler.CreateForNativeD3D11((nint)1, (nint)1));
        }
    }
}
