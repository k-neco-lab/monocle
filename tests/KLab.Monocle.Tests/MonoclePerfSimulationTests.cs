using System.Text.Json;
using KLab.Monocle.App;
using KLab.Monocle.Core;
using KLab.Monocle.Testing;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonoclePerfSimulationTests
{
    [Fact]
    public void PerfSimulationProfile_Normalize_ClampsBoundsAndDetectsActivity()
    {
        Assert.False(PerfSimulationProfile.Inactive.IsActive);

        var extremeHigh = new PerfSimulationProfile(
            SceneGpuLoadMs: 999.0,
            VramReservationMb: 99_999,
            CpuContentionThreads: 128,
            CpuContentionDuty: 4.5,
            FrameDropEveryN: 50_000,
            ExtraFrameDelayMs: 999.0).Normalize();

        Assert.Equal(25.0, extremeHigh.SceneGpuLoadMs);
        Assert.Equal(8192, extremeHigh.VramReservationMb);
        Assert.Equal(32, extremeHigh.CpuContentionThreads);
        Assert.Equal(1.0, extremeHigh.CpuContentionDuty);
        Assert.Equal(10_000, extremeHigh.FrameDropEveryN);
        Assert.Equal(50.0, extremeHigh.ExtraFrameDelayMs);
        Assert.True(extremeHigh.IsActive);

        var extremeLow = new PerfSimulationProfile(
            SceneGpuLoadMs: -5.0,
            VramReservationMb: -100,
            CpuContentionThreads: -4,
            CpuContentionDuty: -0.5,
            FrameDropEveryN: 1, // < 2 resets to 0
            ExtraFrameDelayMs: double.NaN).Normalize();

        Assert.Equal(0.0, extremeLow.SceneGpuLoadMs);
        Assert.Equal(0, extremeLow.VramReservationMb);
        Assert.Equal(0, extremeLow.CpuContentionThreads);
        Assert.Equal(0.0, extremeLow.CpuContentionDuty);
        Assert.Equal(0, extremeLow.FrameDropEveryN);
        Assert.Equal(0.0, extremeLow.ExtraFrameDelayMs);
        Assert.False(extremeLow.IsActive);

        // NaN duty falls back to 0.5 default
        var nanDuty = new PerfSimulationProfile(CpuContentionDuty: double.NaN).Normalize();
        Assert.Equal(0.5, nanDuty.CpuContentionDuty);
    }

    [Fact]
    public void PerfTelemetryAccumulator_ComputesExactPercentilesOverBudgetAndReset()
    {
        var acc = new PerfTelemetryAccumulator(capacity: 100);
        const double targetHz = 100.0; // 10.0 ms budget

        // 100 frames: 1..100 ms intervals, GPU 0.5..50.0 ms, every 10th frame dropped
        for (int i = 1; i <= 100; i++)
        {
            acc.RecordFrame(
                frameIntervalMs: i,
                sceneGpuTimeMs: i * 0.5,
                wasDropped: i % 10 == 0,
                targetHz: targetHz);
        }

        PerfTelemetrySnapshot snap = acc.GetSnapshot(
            PerfSimulationProfile.Inactive,
            displayWidth: 2560,
            displayHeight: 1440,
            defaultTargetHz: targetHz,
            reset: false);

        Assert.Equal(100, snap.SampleCount);
        Assert.Equal(2560, snap.DisplayWidth);
        Assert.Equal(1440, snap.DisplayHeight);
        Assert.Equal(targetHz, snap.TargetHz);
        Assert.Equal(50.5, snap.FrameIntervalAvgMs, precision: 3);
        Assert.Equal(50.5, snap.FrameIntervalP50Ms, precision: 3);
        Assert.Equal(95.05, snap.FrameIntervalP95Ms, precision: 2);
        Assert.Equal(99.01, snap.FrameIntervalP99Ms, precision: 2);
        Assert.Equal(100.0, snap.FrameIntervalMaxMs, precision: 3);
        // > 10.0 ms => 11..100 = 90 frames
        Assert.Equal(90, snap.OverBudgetFrameCount);
        // > 20.0 ms => 21..100 = 80 frames
        Assert.Equal(80, snap.Over2xBudgetFrameCount);
        Assert.Equal(10, snap.DroppedFrameCount);
        // Frame 10 is dropped (<= 10ms), frames 11..100 are over budget => 91/100 = 0.91
        Assert.Equal(0.91, snap.ReprojectionRatio, precision: 3);
        Assert.Equal(25.25, snap.SceneGpuAvgMs, precision: 3);
        Assert.Equal(50.0, snap.SceneGpuMaxMs, precision: 3);
        Assert.True(snap.WindowSeconds > 5.0);
        Assert.True(snap.EffectiveFps > 0.0);

        // Reset clears all samples
        PerfTelemetrySnapshot afterReset = acc.GetSnapshot(PerfSimulationProfile.Inactive, 1920, 1080, targetHz, reset: true);
        Assert.Equal(100, afterReset.SampleCount);

        PerfTelemetrySnapshot empty = acc.GetSnapshot(PerfSimulationProfile.Inactive, 1920, 1080, targetHz, reset: false);
        Assert.Equal(0, empty.SampleCount);
        Assert.Equal(0.0, empty.EffectiveFps);
        Assert.Equal(0.0, empty.ReprojectionRatio);
    }

    [Fact]
    public async Task PerfTelemetryAccumulator_IsThreadSafeUnderConcurrentReadsAndWrites()
    {
        var acc = new PerfTelemetryAccumulator(capacity: 256);
        using var cts = new CancellationTokenSource();

        Task writer = Task.Run(() =>
        {
            for (int i = 0; i < 4000; i++)
            {
                acc.RecordFrame(6.9 + (i % 5), 2.1, wasDropped: i % 25 == 0, targetHz: 144.0);
            }
            cts.Cancel();
        });

        int snapshotReads = 0;
        while (!cts.IsCancellationRequested)
        {
            PerfTelemetrySnapshot s = acc.GetSnapshot(PerfSimulationProfile.Inactive, 1920, 1080, 144.0);
            Assert.InRange(s.SampleCount, 0, 256);
            Assert.InRange(s.ReprojectionRatio, 0.0, 1.0);
            snapshotReads++;
        }

        await writer;
        PerfTelemetrySnapshot finalSnap = acc.GetSnapshot(PerfSimulationProfile.Inactive, 1920, 1080, 144.0);
        Assert.Equal(256, finalSnap.SampleCount);
        Assert.True(snapshotReads > 0);
    }

    [Fact]
    public void FrameDropScheduler_DropsDeterministicallyEveryNFrames()
    {
        for (int f = 1; f <= 20; f++)
        {
            Assert.False(FrameDropScheduler.ShouldDropFrame(f, 0));
            Assert.False(FrameDropScheduler.ShouldDropFrame(f, 1));
            Assert.Equal(f % 4 == 0, FrameDropScheduler.ShouldDropFrame(f, 4));
        }
    }

    [Fact]
    public void CpuContentionWorker_StartsStopsAndLeavesZeroThreads()
    {
        using var worker = new CpuContentionWorker();
        Assert.Equal(0, worker.ActiveThreadCount);

        int requested = Math.Min(2, CpuContentionWorker.MaxSafeThreads);
        worker.Apply(requested, 0.25);
        Assert.Equal(requested, worker.ActiveThreadCount);

        // Requesting more than ProcessorCount - 1 is safely capped
        worker.Apply(32, 0.25);
        Assert.True(worker.ActiveThreadCount <= CpuContentionWorker.MaxSafeThreads);

        // Setting 0 stops and joins all threads cleanly
        worker.Apply(0, 0.5);
        Assert.Equal(0, worker.ActiveThreadCount);
    }

    [Fact]
    public async Task JsonRpc_PerfProfileTelemetryAndReset_EndToEndRoundTrip()
    {
        string driverDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "driver", "Monocle.Driver", "dist", "monocle"));
        var customDisplay = new DisplayConfig(RenderWidth: 2560, RenderHeight: 1440, HorizontalFovDegrees: 105f, RefreshRateHz: 120f);
        await using MonocleSandboxFixture fixture = MonocleSandboxFixture.CreateInProcess(driverDir, customDisplay);

        // Initial state exposes displayWidth/displayHeight/displayHz/perfProfileActive
        RpcStateSnapshot initialState = await fixture.Client.GetStateAsync();
        Assert.Equal(2560, initialState.DisplayWidth);
        Assert.Equal(1440, initialState.DisplayHeight);
        Assert.Equal(120f, initialState.DisplayHz);
        Assert.False(initialState.PerfProfileActive);

        // Partial update via monocle.setPerfProfile
        PerfSimulationProfile applied1 = await fixture.Client.SetPerfProfileAsync(
            sceneGpuLoadMs: 8.5,
            vramReservationMb: 1024,
            frameDropEveryN: 5,
            extraFrameDelayMs: 3.0);

        Assert.Equal(8.5, applied1.SceneGpuLoadMs);
        Assert.Equal(1024, applied1.VramReservationMb);
        Assert.Equal(5, applied1.FrameDropEveryN);
        Assert.Equal(3.0, applied1.ExtraFrameDelayMs);
        Assert.True(applied1.IsActive);

        // Partial update preserves previously set fields
        PerfSimulationProfile applied2 = await fixture.Client.SetPerfProfileAsync(cpuContentionThreads: 1, cpuContentionDuty: 0.2);
        Assert.Equal(8.5, applied2.SceneGpuLoadMs);
        Assert.Equal(1024, applied2.VramReservationMb);
        Assert.Equal(1, applied2.CpuContentionThreads);
        Assert.Equal(0.2, applied2.CpuContentionDuty);

        RpcStateSnapshot activeState = await fixture.Client.GetStateAsync();
        Assert.True(activeState.PerfProfileActive);

        // Step 20 frames so telemetry records real samples with deterministic drops every 5 frames
        await fixture.Client.StepAsync(dt: 1f / 120f, frames: 20);
        PerfTelemetrySnapshot telemetry = await fixture.Client.GetPerfTelemetryAsync(reset: false);
        Assert.Equal(20, telemetry.SampleCount);
        Assert.Equal(4, telemetry.DroppedFrameCount);
        Assert.Equal(2560, telemetry.DisplayWidth);
        Assert.Equal(1440, telemetry.DisplayHeight);
        Assert.Equal(120.0, telemetry.TargetHz);
        Assert.Equal(8.5, telemetry.SceneGpuAvgMs, precision: 2);
        Assert.True(telemetry.FrameIntervalAvgMs >= 11.0); // ~8.33ms + 3.0ms extra delay
        Assert.True(telemetry.ActiveProfile.IsActive);

        // Reset via monocle.reset clears active perf profile & stops CPU threads
        RpcStateSnapshot resetState = await fixture.Client.ResetAsync();
        Assert.False(resetState.PerfProfileActive);

        // getPerfTelemetry with reset=true returns accumulated samples and clears buffer
        PerfTelemetrySnapshot flushed = await fixture.Client.GetPerfTelemetryAsync(reset: true);
        Assert.Equal(20, flushed.SampleCount);
        Assert.False(flushed.ActiveProfile.IsActive);

        PerfTelemetrySnapshot empty = await fixture.Client.GetPerfTelemetryAsync(reset: false);
        Assert.Equal(0, empty.SampleCount);
    }

    [Fact]
    public void CliDisplayOptions_SandboxEnvAndShmHeader_PropagateDisplayDimensionsAndHz()
    {
        var opts = MonocleCliOptions.Parse([
            "--display-width", "3840",
            "--display-height", "2160",
            "--hz", "90",
        ]);
        Assert.Equal(3840, opts.RenderWidth);
        Assert.Equal(2160, opts.RenderHeight);
        Assert.Equal(90f, opts.RefreshRateHz);

        var clampedHigh = MonocleCliOptions.Parse([
            "--display-width", "99999",
            "--display-height", "99999",
            "--hz", "500",
        ]);
        Assert.Equal(7680, clampedHigh.RenderWidth);
        Assert.Equal(4320, clampedHigh.RenderHeight);
        Assert.Equal(240f, clampedHigh.RefreshRateHz);

        var clampedLow = MonocleCliOptions.Parse([
            "--display-width", "100",
            "--display-height", "100",
            "--hz", "10",
        ]);
        Assert.Equal(640, clampedLow.RenderWidth);
        Assert.Equal(480, clampedLow.RenderHeight);
        Assert.Equal(45f, clampedLow.RefreshRateHz);

        // SHM Header desired display config round-trip
        var displayCfg = new DisplayConfig(RenderWidth: 3840, RenderHeight: 2160, HorizontalFovDegrees: 100f, RefreshRateHz: 90f);
        using var shm = MonocleSharedMemory.CreateInMemory();
        shm.WriteDesiredDisplayConfig(displayCfg);
        ShmHeader header = shm.ReadHeader();
        Assert.Equal(3840u, header.DesiredDisplayWidth);
        Assert.Equal(2160u, header.DesiredDisplayHeight);
        Assert.Equal(90_000u, header.DesiredRefreshRateMilliHz);

        // SteamVrSandbox writes display config into steamvr.vrsettings and env vars
        string driverDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "driver", "Monocle.Driver", "dist", "monocle"));
        using var sandbox = SteamVrSandbox.Create(driverDir, displayConfig: displayCfg);
        IReadOnlyDictionary<string, string> env = sandbox.BuildEnvironmentVariables();
        Assert.Equal("3840", env["MONOCLE_DISPLAY_WIDTH"]);
        Assert.Equal("2160", env["MONOCLE_DISPLAY_HEIGHT"]);
        Assert.Equal("90", env["MONOCLE_REFRESH_RATE"]);

        using JsonDocument settingsDoc = JsonDocument.Parse(File.ReadAllText(sandbox.SteamVrSettingsFile));
        JsonElement driverSec = settingsDoc.RootElement.GetProperty("driver_monocle");
        Assert.Equal(3840, driverSec.GetProperty("renderWidth").GetInt32());
        Assert.Equal(2160, driverSec.GetProperty("renderHeight").GetInt32());
        Assert.Equal(90.0, driverSec.GetProperty("refreshRate").GetDouble());
    }

    [Fact]
    public void RpcCli_SetPerfAndPerfTelemetry_BuildExpectedJsonRpcPayloads()
    {
        (string m1, var p1) = MonocleRpcCli.BuildRpcCall("set-perf", [
            "--gpu-ms", "6.5",
            "--vram-mb", "1024",
            "--cpu-threads", "2",
            "--cpu-duty", "0.6",
            "--drop-every", "8",
            "--delay-ms", "1.5",
        ]);
        Assert.Equal("monocle.setPerfProfile", m1);
        Assert.NotNull(p1);
        Assert.Equal(6.5, p1!["sceneGpuLoadMs"]!.GetValue<double>(), precision: 3);
        Assert.Equal(1024, p1["vramReservationMb"]!.GetValue<int>());
        Assert.Equal(2, p1["cpuContentionThreads"]!.GetValue<int>());
        Assert.Equal(0.6, p1["cpuContentionDuty"]!.GetValue<double>(), precision: 3);
        Assert.Equal(8, p1["frameDropEveryN"]!.GetValue<int>());
        Assert.Equal(1.5, p1["extraFrameDelayMs"]!.GetValue<double>(), precision: 3);

        (string m2, var p2) = MonocleRpcCli.BuildRpcCall("perf-telemetry", ["--reset"]);
        Assert.Equal("monocle.getPerfTelemetry", m2);
        Assert.NotNull(p2);
        Assert.True(p2!["reset"]!.GetValue<bool>());
    }
}
