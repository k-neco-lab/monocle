using System.Numerics;
using System.Text.Json;
using KLab.Monocle.Core;
using KLab.Monocle.Testing;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class SandboxAndAutomationTests
{
    // Minimal valid 1x1 RGBA PNG for verifying IMonocleFrameCapture plumbing without re-implementing an encoder.
    private static readonly byte[] MinimalValidPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public void SteamVrSandbox_DisablesSupersamplingAndMotionSmoothingAndIsolatesShm()
    {
        string tempParent = Path.Combine(Path.GetTempPath(), $"monocle-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempParent);
        string fakeDriver = Path.Combine(tempParent, "driver");
        Directory.CreateDirectory(fakeDriver);

        string sandboxRoot;
        try
        {
            using (var sandbox = SteamVrSandbox.Create(fakeDriver, baseTempDirectory: tempParent))
            {
                sandboxRoot = sandbox.RootDirectory;
                Assert.True(File.Exists(sandbox.OpenVrPathsFile));
                Assert.True(File.Exists(sandbox.SteamVrSettingsFile));

                using JsonDocument vrpathDoc = JsonDocument.Parse(File.ReadAllText(sandbox.OpenVrPathsFile));
                Assert.Equal(Path.GetFullPath(fakeDriver), vrpathDoc.RootElement.GetProperty("external_drivers")[0].GetString());
                Assert.Equal(sandbox.ConfigDirectory, vrpathDoc.RootElement.GetProperty("config")[0].GetString());

                using JsonDocument settingsDoc = JsonDocument.Parse(File.ReadAllText(sandbox.SteamVrSettingsFile));
                JsonElement steamvr = settingsDoc.RootElement.GetProperty("steamvr");
                Assert.Equal("monocle", steamvr.GetProperty("forcedDriver").GetString());
                Assert.True(steamvr.GetProperty("activateMultipleDrivers").GetBoolean());
                Assert.True(steamvr.GetProperty("globalActionSetPriority").GetBoolean());
                Assert.False(steamvr.GetProperty("pauseCompositorOnStandby").GetBoolean());
                Assert.True(steamvr.GetProperty("allowDisplayLockedMode").GetBoolean());
                Assert.False(steamvr.GetProperty("motionSmoothing").GetBoolean());
                Assert.True(steamvr.GetProperty("supersampleManualOverride").GetBoolean());
                Assert.Equal(1.0, steamvr.GetProperty("supersampleScale").GetDouble(), precision: 4);
                Assert.Equal(4096, steamvr.GetProperty("maxRecommendedResolution").GetInt32());

                string chaperoneFile = Path.Combine(sandbox.ConfigDirectory, "chaperone_info.vrchap");
                Assert.True(File.Exists(chaperoneFile));
                using JsonDocument chapDoc = JsonDocument.Parse(File.ReadAllText(chaperoneFile));
                Assert.Equal("2", chapDoc.RootElement.GetProperty("universes")[0].GetProperty("universeID").GetString());

                JsonElement dashboard = settingsDoc.RootElement.GetProperty("dashboard");
                Assert.True(dashboard.GetProperty("enableDashboard").GetBoolean());

                JsonElement driverCfg = settingsDoc.RootElement.GetProperty("driver_monocle");
                Assert.Equal(1920, driverCfg.GetProperty("renderWidth").GetInt32());
                Assert.Equal(1080, driverCfg.GetProperty("renderHeight").GetInt32());
                Assert.Equal(144.0, driverCfg.GetProperty("refreshRate").GetDouble(), precision: 2);

                IReadOnlyDictionary<string, string> env = sandbox.BuildEnvironmentVariables();
                Assert.Equal(sandbox.OpenVrPathsFile, env["VR_PATHREG_OVERRIDE"]);
                Assert.StartsWith(@"\\.\pipe\monocle-driver-", env[DriverPipeProtocol.PipeEnvVar]);
                Assert.StartsWith(@"Local\MonocleDriverState-", env[ShmConstants.ShmEnvVar]);
                Assert.Equal(sandbox.DriverShmName, env[ShmConstants.ShmEnvVar]);
            }

            Assert.False(Directory.Exists(sandboxRoot));
        }
        finally
        {
            if (Directory.Exists(tempParent))
            {
                Directory.Delete(tempParent, recursive: true);
            }
        }
    }

    [Fact]
    public void SteamVrSandbox_ResolvesHostRuntimePathAndEnablesDashboard()
    {
        string tempParent = Path.Combine(Path.GetTempPath(), $"monocle-test-rt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempParent);
        string fakeDriver = Path.Combine(tempParent, "driver");
        string fakeRuntime = Path.Combine(tempParent, "SteamVR");
        string missingRuntime = Path.Combine(tempParent, "MissingSteamVR");
        Directory.CreateDirectory(fakeDriver);
        Directory.CreateDirectory(fakeRuntime);

        string hostVrPaths = Path.Combine(tempParent, "host-openvrpaths.vrpath");
        string hostJson = JsonSerializer.Serialize(new
        {
            runtime = new[] { missingRuntime, fakeRuntime },
            version = 1,
        });
        File.WriteAllText(hostVrPaths, hostJson);

        try
        {
            Assert.Equal(Path.GetFullPath(fakeRuntime), DriverInstaller.FindSteamVrRuntimePath(hostOpenVrPathsFile: hostVrPaths));

            using var sandbox = SteamVrSandbox.Create(
                fakeDriver,
                baseTempDirectory: tempParent,
                hostOpenVrPathsFile: hostVrPaths);

            using JsonDocument vrpathDoc = JsonDocument.Parse(File.ReadAllText(sandbox.OpenVrPathsFile));
            JsonElement runtimeArray = vrpathDoc.RootElement.GetProperty("runtime");
            Assert.Equal(1, runtimeArray.GetArrayLength());
            Assert.Equal(Path.GetFullPath(fakeRuntime), runtimeArray[0].GetString());

            using JsonDocument settingsDoc = JsonDocument.Parse(File.ReadAllText(sandbox.SteamVrSettingsFile));
            Assert.True(settingsDoc.RootElement.GetProperty("dashboard").GetProperty("enableDashboard").GetBoolean());
        }
        finally
        {
            if (Directory.Exists(tempParent))
            {
                Directory.Delete(tempParent, recursive: true);
            }
        }
    }

    [Fact]
    public void SteamVrSandbox_ExplicitSandboxRootDirectory_PreservesCallerOwnedDirectory()
    {
        string tempParent = Path.Combine(Path.GetTempPath(), $"monocle-test-dir-{Guid.NewGuid():N}");
        string explicitDir = Path.Combine(tempParent, "shared-sandbox");
        string fakeDriver = Path.Combine(tempParent, "driver");
        Directory.CreateDirectory(explicitDir);
        Directory.CreateDirectory(fakeDriver);

        try
        {
            using (var sandbox = SteamVrSandbox.Create(fakeDriver, sandboxRootDirectory: explicitDir))
            {
                Assert.Equal(Path.GetFullPath(explicitDir), sandbox.RootDirectory);
                Assert.Equal(Path.Combine(Path.GetFullPath(explicitDir), "openvrpaths.vrpath"), sandbox.OpenVrPathsFile);
                Assert.True(File.Exists(sandbox.OpenVrPathsFile));
            }

            // Caller created explicitDir beforehand, so Dispose preserves it.
            Assert.True(Directory.Exists(explicitDir));
        }
        finally
        {
            if (Directory.Exists(tempParent))
            {
                Directory.Delete(tempParent, recursive: true);
            }
        }
    }

    [Fact]
    public void DriverInstaller_DetectsDriverPathInVrPathRegOutput()
    {
        const string sampleOutput = """
            Runtime path: C:\Program Files (x86)\Steam\steamapps\common\SteamVR
            External Drivers:
              C:\Tools\monocle\driver\monocle
            """;

        Assert.True(DriverInstaller.IsDriverListedInOutput(sampleOutput, @"C:\Tools\monocle\driver\monocle"));
        Assert.False(DriverInstaller.IsDriverListedInOutput(sampleOutput, @"C:\Other\driver"));
    }

    [Fact]
    public async Task JsonRpc2_EndToEnd_AimWorldStepHapticsCaptureAndDeterministicMtraceReplay()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"monocle-rpc-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string fakeDriver = Path.Combine(tempDir, "driver");
        Directory.CreateDirectory(fakeDriver);
        string pngPath = Path.Combine(tempDir, "capture.png");
        string tracePath = Path.Combine(tempDir, "session.mtrace.jsonl");

        try
        {
            await using var fixture = MonocleSandboxFixture.CreateInProcess(
                fakeDriver,
                frameCapture: new StaticPngFrameCapture(MinimalValidPng),
                baseTempDirectory: tempDir);

            MonocleTestClient client = fixture.Client;

            // 1. Ping & sandbox vrPathregOverride visibility
            RpcPingResult ping = await client.PingAsync();
            Assert.True(ping.Ok);
            Assert.Equal("monocle-rpc/0.1", ping.Protocol);

            RpcStateSnapshot initialState = await client.GetStateAsync();
            Assert.Equal(fixture.Sandbox.OpenVrPathsFile, initialState.VrPathregOverride);

            // 2. Start deterministic .mtrace.jsonl recording
            RpcRecordStartResult recStart = await client.RecordStartAsync(tracePath);
            Assert.True(recStart.Recording);

            // 3. HMD pose + mode + aimWorld exact T_tip_local^-1 verification
            await client.SetModeAsync(InteractionMode.Pointer, HandSide.Right);
            await client.SetHmdPoseAsync(new Vector3(0.3f, 1.65f, -0.4f), yawDegrees: 18f, pitchDegrees: -7f);

            var worldTarget = new Vector3(-0.35f, 1.48f, -2.65f);
            RpcAimWorldResult aimWorld = await client.AimWorldAsync(worldTarget, HandSide.Right);
            Assert.Equal(HandSide.Right, aimWorld.Hand);
            Assert.True(aimWorld.RayErrorMeters < 1e-5f, $"aimWorld ray error {aimWorld.RayErrorMeters} >= 1e-5.");

            // Independently verify tip forward transform from returned rootPose hits worldTarget
            Pose verifiedTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(aimWorld.RootPose.ToPose(), HandSide.Right);
            float tProj = Vector3.Dot(worldTarget - verifiedTip.Position, verifiedTip.Forward);
            Assert.True(tProj > 0f);
            float independentError = Vector3.Distance(verifiedTip.Position + verifiedTip.Forward * tProj, worldTarget);
            Assert.True(independentError < 1e-5f, $"Independent tip ray hit error {independentError} >= 1e-5.");

            // 4. Dual-hand input + explicit 5-finger curls + scroll + drag + deterministic step
            var leftWanted = new ControllerInputState(
                Trigger: 0.65f,
                Grip: 0.45f,
                JoystickX: -0.25f,
                JoystickY: 0.55f,
                SystemClick: false,
                MenuClick: true,
                PrimaryClick: true,
                SecondaryClick: false,
                JoystickClick: false,
                FingerCurls: new FingerCurls(0.15f, 0.30f, 0.45f, 0.60f, 0.75f, Explicit: true));
            ControllerInputState leftActual = await client.SetInputAsync(HandSide.Left, leftWanted);
            Assert.Equal(0.65f, leftActual.Trigger, precision: 4);
            Assert.True(leftActual.FingerCurls.Explicit);
            Assert.Equal(0.75f, leftActual.FingerCurls.Pinky, precision: 4);

            RpcDragResult drag = await client.DragAsync(0.25f, 0.40f, 0.72f, 0.34f, steps: 6, dt: 1f / 90f, hand: HandSide.Right);
            Assert.Equal(7, drag.Steps);
            Assert.Equal(0.72f, drag.EndU, precision: 4);
            Assert.Equal(0.34f, drag.EndV, precision: 4);

            RpcScrollResult scrolled = await client.ScrollAsync(1.5f, ctrlHeld: true, hand: HandSide.Right);
            Assert.True(scrolled.FocusDistanceMeters > 1.5f);

            await client.ClickAsync("primary", HandSide.Right, pressed: true);
            RpcStepResult stepResult = await client.StepAsync(dt: 1f / 90f, frames: 5, move: new KeyMoveState(true, false, false, false, false, false, false, false, false));
            Assert.Equal(5, stepResult.Steps);

            RpcStateSnapshot recordedFinal = await client.GetStateAsync();

            // 5. Stop recording and verify .mtrace.jsonl written to disk
            RpcRecordStopResult recStop = await client.RecordStopAsync();
            Assert.False(recStop.Recording);
            Assert.True(recStop.EventCount >= 7);
            Assert.True(File.Exists(tracePath));

            // 6. Reset state, then replay .mtrace.jsonl and assert deterministic identity
            RpcStateSnapshot afterReset = await client.ResetAsync();
            Assert.Equal(0f, afterReset.YawDegrees, precision: 4);
            Assert.Equal(0f, afterReset.LeftInput.Trigger, precision: 4);

            RpcReplayResult replayed = await client.ReplayAsync(path: tracePath, resetFirst: true);
            Assert.Equal(recStop.EventCount, replayed.ReplayedCount);
            Assert.Equal(recordedFinal.Mode, replayed.State.Mode);
            Assert.Equal(recordedFinal.YawDegrees, replayed.State.YawDegrees, precision: 4);
            Assert.Equal(recordedFinal.PitchDegrees, replayed.State.PitchDegrees, precision: 4);
            Assert.Equal(recordedFinal.CursorU, replayed.State.CursorU, precision: 4);
            Assert.Equal(recordedFinal.CursorV, replayed.State.CursorV, precision: 4);
            Assert.Equal(recordedFinal.FocusDistanceMeters, replayed.State.FocusDistanceMeters, precision: 4);
            Assert.True(Vector3.Distance(recordedFinal.HmdPose.Position, replayed.State.HmdPose.Position) < 1e-5f);
            Assert.True(Vector3.Distance(recordedFinal.RightHandPose.Position, replayed.State.RightHandPose.Position) < 1e-5f);
            Assert.Equal(recordedFinal.LeftInput.Trigger, replayed.State.LeftInput.Trigger, precision: 4);
            Assert.Equal(recordedFinal.LeftInput.FingerCurls, replayed.State.LeftInput.FingerCurls);
            Assert.Equal(recordedFinal.RightInput.PrimaryClick, replayed.State.RightInput.PrimaryClick);

            // 7. Haptics getHaptics + async waitHaptic through shared memory
            MonocleSharedMemory shm = fixture.SharedMemory!;
            shm.PushHapticEvent(HandSide.Left, 0.04f, 180f, 0.65f);
            RpcHapticsResult haptics = await client.GetHapticsAsync(0UL);
            Assert.Single(haptics.Events);
            Assert.Equal(1UL, haptics.LatestSequence);
            Assert.Equal(HandSide.Left, haptics.Events[0].Hand);

            Task<RpcWaitHapticResult> waitHapticTask = client.WaitHapticAsync(afterSequence: 1UL, hand: HandSide.Right, minAmplitude: 0.7f, timeoutMs: 2000);
            await Task.Delay(30);
            shm.PushHapticEvent(HandSide.Right, 0.08f, 240f, 0.9f);
            RpcWaitHapticResult waitedHaptic = await waitHapticTask;
            Assert.Equal(2UL, waitedHaptic.Event.Sequence);
            Assert.Equal(HandSide.Right, waitedHaptic.Event.Hand);
            Assert.Equal(0.9f, waitedHaptic.Event.Amplitude, precision: 3);

            // 8. waitFrames against telemetry advancement
            Task<RpcWaitFramesResult> waitFramesTask = client.WaitFramesAsync(count: 2, timeoutMs: 2000);
            await Task.Delay(30);
            var tel = new ShmTelemetryBlock { PresentFrameCount = 5, EyeWidth = 1920, EyeHeight = 1080, RefreshRateMilliHz = 144_000, DriverFlags = ShmConstants.DriverFlagActive };
            shm.WriteTelemetry(in tel);
            RpcWaitFramesResult waitedFrames = await waitFramesTask;
            Assert.True(waitedFrames.WaitedFrames >= 2);

            // 9. capturePng (base64 + file write)
            RpcCapturePngResult captured = await client.CapturePngAsync(outputPath: pngPath, includeBase64: true);
            Assert.Equal(MinimalValidPng.Length, captured.ByteLength);
            Assert.NotNull(captured.PngBytes);
            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, captured.PngBytes![..8]);
            Assert.True(File.Exists(pngPath));

            // 10. setHandPose override & clear + unknown method error + shutdown
            var explicitPose = new Pose(new Vector3(0.1f, 1.2f, -0.5f), Quaternion.Identity, true);
            RpcPose setHand = await client.SetHandPoseAsync(HandSide.Left, explicitPose);
            Assert.Equal(explicitPose.Position, setHand.Position);
            await client.SetHandPoseAsync(HandSide.Left, null);

            MonocleRpcException rpcErr = await Assert.ThrowsAsync<MonocleRpcException>(
                () => client.CallRawAsync("monocle.nonExistentMethod", null));
            Assert.Equal(-32601, rpcErr.Code);

            await client.ShutdownAsync();
            Assert.True(fixture.InProcessHost!.ShutdownRequested);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class StaticPngFrameCapture(byte[] pngBytes) : IMonocleFrameCapture
    {
        public Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(pngBytes);
    }
}
