using System.Text.Json;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class BindingsLivenessAndRegistrationTests
{
    [Fact]
    public void Bindings_SetKeyBinding_AutomaticallySwapsConflictingActionAndSupportsMouseTokens()
    {
        MonocleBindingsConfig config = MonocleBindingsConfig.CreateDefault();
        Assert.Equal("W", config.GetBinding(MonocleBindingsConfig.ActionMoveForward));
        Assert.Equal("S", config.GetBinding(MonocleBindingsConfig.ActionMoveBack));
        Assert.Equal("MouseLeft", config.GetBinding(MonocleBindingsConfig.ActionTrigger));
        Assert.Equal("MouseRight", config.GetBinding(MonocleBindingsConfig.ActionGripActive));

        // Conflict swap between keyboard keys (MoveForward: W -> S swaps MoveBack to W)
        string? swapped = config.SetKeyBinding(MonocleBindingsConfig.ActionMoveForward, "s");
        Assert.Equal(MonocleBindingsConfig.ActionMoveBack, swapped);
        Assert.Equal("S", config.GetBinding(MonocleBindingsConfig.ActionMoveForward));
        Assert.Equal("W", config.GetBinding(MonocleBindingsConfig.ActionMoveBack));

        // Conflict swap between mouse buttons (Trigger: MouseLeft -> MouseRight swaps GripActive to MouseLeft)
        string? swappedMouse = config.SetKeyBinding(MonocleBindingsConfig.ActionTrigger, "rmb");
        Assert.Equal(MonocleBindingsConfig.ActionGripActive, swappedMouse);
        Assert.Equal("MouseRight", config.GetBinding(MonocleBindingsConfig.ActionTrigger));
        Assert.Equal("MouseLeft", config.GetBinding(MonocleBindingsConfig.ActionGripActive));

        // Non-conflicting rebind returns null
        string? noConflict = config.SetKeyBinding(MonocleBindingsConfig.ActionResetPose, "F11");
        Assert.Null(noConflict);
        Assert.Equal("F11", config.GetBinding(MonocleBindingsConfig.ActionResetPose));

        // Reset restores all v14 catalog defaults cleanly (34 standardized bindings)
        config.ResetKeyBindingsToDefaults();
        Assert.Equal(14, MonocleBindingsConfig.CurrentConfigVersion);
        Assert.Equal(34, MonocleBindingsConfig.ActionCatalog.Count);
        Assert.Equal("W", config.GetBinding(MonocleBindingsConfig.ActionMoveForward));
        Assert.Equal("S", config.GetBinding(MonocleBindingsConfig.ActionMoveBack));
        Assert.Equal("A", config.GetBinding(MonocleBindingsConfig.ActionMoveLeft));
        Assert.Equal("D", config.GetBinding(MonocleBindingsConfig.ActionMoveRight));
        Assert.Equal("LeftShift", config.GetBinding(MonocleBindingsConfig.ActionLeftStickClick));
        Assert.Equal("Up", config.GetBinding(MonocleBindingsConfig.ActionTurnUp));
        Assert.Equal("Down", config.GetBinding(MonocleBindingsConfig.ActionTurnDown));
        Assert.Equal("Left", config.GetBinding(MonocleBindingsConfig.ActionTurnLeft));
        Assert.Equal("Right", config.GetBinding(MonocleBindingsConfig.ActionTurnRight));
        Assert.Equal("R", config.GetBinding(MonocleBindingsConfig.ActionMouseStick));
        Assert.Equal("LeftAlt", config.GetBinding(MonocleBindingsConfig.ActionAimHold));
        Assert.Equal("G", config.GetBinding(MonocleBindingsConfig.ActionAimToggle));
        Assert.Equal("LeftCtrl", config.GetBinding(MonocleBindingsConfig.ActionWristRotate));
        Assert.Equal("Tab", config.GetBinding(MonocleBindingsConfig.ActionToggleActiveHand));
        Assert.Equal("End", config.GetBinding(MonocleBindingsConfig.ActionResetPose));
        Assert.Equal("MouseLeft", config.GetBinding(MonocleBindingsConfig.ActionTrigger));
        Assert.Equal("MouseRight", config.GetBinding(MonocleBindingsConfig.ActionGripActive));
        Assert.Equal("MouseMiddle", config.GetBinding(MonocleBindingsConfig.ActionStickClick));
        Assert.Equal("F", config.GetBinding(MonocleBindingsConfig.ActionTriggerTouch));
        Assert.Equal("Space", config.GetBinding(MonocleBindingsConfig.ActionRightPrimaryA));
        Assert.Equal("E", config.GetBinding(MonocleBindingsConfig.ActionRightSecondaryB));
        Assert.Equal("V", config.GetBinding(MonocleBindingsConfig.ActionLeftPrimaryX));
        Assert.Equal("Q", config.GetBinding(MonocleBindingsConfig.ActionLeftSecondaryY));
        Assert.Equal("F1", config.GetBinding(MonocleBindingsConfig.ActionLeftMenu));
        Assert.Equal("F2", config.GetBinding(MonocleBindingsConfig.ActionRightMenu));
        Assert.Equal("C", config.GetBinding(MonocleBindingsConfig.ActionToggleCrouch));
        Assert.Equal("Z", config.GetBinding(MonocleBindingsConfig.ActionToggleProne));
        Assert.Equal("PageUp", config.GetBinding(MonocleBindingsConfig.ActionMoveUp));
        Assert.Equal("PageDown", config.GetBinding(MonocleBindingsConfig.ActionMoveDown));
        Assert.Equal("Escape", config.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
        Assert.Equal("F9", config.GetBinding(MonocleBindingsConfig.ActionReleaseMouseCapture));
        Assert.Equal("F5", config.GetBinding(MonocleBindingsConfig.ActionToggleControllerOverlay));
        Assert.Equal("F3", config.GetBinding(MonocleBindingsConfig.ActionCycleGamepadStickMode));
        Assert.Equal("F4", config.GetBinding(MonocleBindingsConfig.ActionToggleHandSway));
    }

    [Fact]
    public void Bindings_PersistenceRoundTrip_PreservesRebindsSensitivitiesAndDisplayToggles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"monocle-bind-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string bindingsPath = Path.Combine(tempDir, "nested", "bindings.json");

        try
        {
            // Sandbox mode with no explicit path must never return a host persist path
            MonocleBindingsConfig sandboxCfg = MonocleBindingsConfig.LoadOrCreateDefault(
                explicitPath: null,
                isSandbox: true,
                out string? sandboxPersist);
            Assert.Null(sandboxPersist);
            Assert.False(sandboxCfg.Vsync);
            Assert.True(sandboxCfg.ShowControllerOverlay);

            // Explicit path creates default when missing, then persists & reloads faithfully
            MonocleBindingsConfig cfg = MonocleBindingsConfig.LoadOrCreateDefault(
                explicitPath: bindingsPath,
                isSandbox: false,
                out string? persistPath);
            Assert.Equal(Path.GetFullPath(bindingsPath), persistPath);

            cfg.MouseSensitivityDegreesPerPixel = 0.27f;
            cfg.FineAimSensitivityMultiplier = 0.35f;
            cfg.MoveSpeedMetersPerSecond = 2.8f;
            cfg.InvertY = true;
            cfg.Vsync = true;
            cfg.SetKeyBinding(MonocleBindingsConfig.ActionMoveForward, "Up");
            cfg.SetKeyBinding(MonocleBindingsConfig.ActionGripActive, "Mouse4");
            cfg.SaveToFile(persistPath!);

            Assert.True(File.Exists(bindingsPath));

            MonocleBindingsConfig reloaded = MonocleBindingsConfig.LoadOrCreateDefault(
                explicitPath: bindingsPath,
                isSandbox: false,
                out string? reloadedPersist);
            Assert.Equal(Path.GetFullPath(bindingsPath), reloadedPersist);
            Assert.Equal(0.27f, reloaded.MouseSensitivityDegreesPerPixel, precision: 3);
            Assert.Equal(0.35f, reloaded.FineAimSensitivityMultiplier, precision: 3);
            Assert.Equal(2.8f, reloaded.MoveSpeedMetersPerSecond, precision: 3);
            Assert.True(reloaded.InvertY);
            Assert.True(reloaded.Vsync);
            Assert.Equal("Up", reloaded.GetBinding(MonocleBindingsConfig.ActionMoveForward));
            Assert.Equal("Mouse4", reloaded.GetBinding(MonocleBindingsConfig.ActionGripActive));

            // Legacy v1 config migrates cleanly to v12 standardized defaults
            MonocleBindingsConfig legacy = MonocleBindingsConfig.FromJson("""
                {
                  "keyBindings": {
                    "SystemMenu": "F1",
                    "MoveBackward": "K"
                  }
                }
                """);
            Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, legacy.ConfigVersion);
            Assert.True(legacy.WasMigratedOnLoad);
            Assert.Equal("F1", legacy.GetBinding(MonocleBindingsConfig.ActionLeftMenu));
            Assert.Equal("F2", legacy.GetBinding(MonocleBindingsConfig.ActionRightMenu));
            Assert.Equal("S", legacy.GetBinding(MonocleBindingsConfig.ActionMoveBack));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void InputController_FreePointerHoldAndClearTransientInputs_WorkDynamically()
    {
        MonocleBindingsConfig cfg = MonocleBindingsConfig.CreateDefault();
        cfg.MouseSensitivityDegreesPerPixel = 0.20f;

        var ctrl = new MonocleInputController(bindings: cfg);
        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();

        // Pure FPS look: 100 * 0.20 = 20.0 degrees strictly linear
        float yawBefore = ctrl.YawDegrees;
        ctrl.ApplyMouseDelta(deltaX: 100f, deltaY: 0f, altHeld: false);
        Assert.InRange(MathF.Abs(ctrl.YawDegrees - yawBefore), 19.9f, 20.1f);

        // Hold R (MouseStick) pauses HMD and routes mouse delta to active hand joystick
        ctrl.SetMouseStickHeld(true);
        Assert.True(ctrl.IsMouseStickHeld);
        float yawLocked = ctrl.YawDegrees;
        ctrl.ApplyMouseDelta(deltaX: 90f, deltaY: 0f, altHeld: false);
        Assert.Equal(yawLocked, ctrl.YawDegrees, precision: 5);
        Assert.True(ctrl.GetSnapshot().ActiveStickOutput.X > 0.5f);

        // Press AimMode hold, WristRotate hold, trigger, grip, buttons, wheel, then ClearTransientInputs must zero all transient state
        ctrl.SetAimModeHeld(true);
        ctrl.SetWristRotateHeld(true);
        ctrl.SetHandTrigger(HandSide.Right, 1f);
        ctrl.SetHandGrip(HandSide.Left, 0.8f);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.Primary, true);
        ctrl.ApplyMouseWheel(1f, ctrlHeld: false);
        ctrl.TriggerSystemMenuPulse();

        ctrl.ClearTransientInputs();
        MonocleSnapshot snap = ctrl.GetSnapshot();
        Assert.False(snap.IsMouseStickHeld);
        Assert.False(snap.IsAimModeHeld);
        Assert.False(snap.IsWristRotateHeld);
        Assert.Equal(0f, snap.RightInput.Trigger);
        Assert.Equal(0f, snap.LeftInput.Grip);
        Assert.False(snap.RightInput.PrimaryClick);
        Assert.Equal(0f, snap.RightInput.JoystickX);
        Assert.Equal(0f, snap.RightInput.JoystickY);
        Assert.Equal(0f, snap.SystemPulseRemainingSeconds);
    }

    [Fact]
    public void DriverLivenessTracker_DropsOfflineWithin200msTimeoutAndOnProcessExit()
    {
        bool pidAlive = true;
        var tracker = new DriverLivenessTracker(
            heartbeatTimeoutSeconds: 0.20,
            isProcessAlive: _ => pidAlive,
            pidCheckIntervalSeconds: 0.05);

        var activeSample = new MonocleTelemetrySnapshot(
            PresentFrameCount: 10,
            VsyncFrameCount: 10,
            SharedTextureHandle: 0x12345678UL,
            TextureWidth: 3840,
            TextureHeight: 1080,
            EyeWidth: 1920,
            EyeHeight: 1080,
            RefreshRateMilliHz: 144_000,
            HmdObjectId: 1,
            LeftObjectId: 2,
            RightObjectId: 3,
            HorizontalFovDegrees: 100f,
            DriverFlags: ShmConstants.DriverFlagActive | ShmConstants.DriverFlagHmdConnected,
            HapticWriteIndex: 0,
            DriverPid: 4242,
            DriverHeartbeatTick: 1,
            DriverHeartbeatUs: 1_000_000);

        // Initial active heartbeat -> online and preserves shared texture handle
        MonocleTelemetrySnapshot t0 = tracker.Evaluate(in activeSample, nowSeconds: 1.00);
        Assert.True(tracker.IsOnline);
        Assert.True(t0.IsDriverActive);
        Assert.Equal(0x12345678UL, t0.SharedTextureHandle);

        // Still within 0.20s window without new tick -> remains online
        MonocleTelemetrySnapshot t1 = tracker.Evaluate(in activeSample, nowSeconds: 1.15);
        Assert.True(tracker.IsOnline);
        Assert.True(t1.IsDriverActive);
        Assert.Equal(0x12345678UL, t1.SharedTextureHandle);

        // Exceeds 0.20s heartbeat timeout -> immediately offline with flags & handle zeroed
        MonocleTelemetrySnapshot tTimeout = tracker.Evaluate(in activeSample, nowSeconds: 1.21);
        Assert.False(tracker.IsOnline);
        Assert.False(tTimeout.IsDriverActive);
        Assert.Equal(0u, tTimeout.DriverFlags);
        Assert.Equal(0UL, tTimeout.SharedTextureHandle);

        // Driver restarts with new heartbeat -> recovers online immediately
        var recoveredSample = activeSample with { DriverHeartbeatTick = 2, DriverHeartbeatUs = 2_000_000 };
        MonocleTelemetrySnapshot tRecovered = tracker.Evaluate(in recoveredSample, nowSeconds: 2.00);
        Assert.True(tracker.IsOnline);
        Assert.True(tRecovered.IsDriverActive);
        Assert.Equal(0x12345678UL, tRecovered.SharedTextureHandle);

        // Driver PID exits -> immediately offline even before 0.20s timeout
        pidAlive = false;
        MonocleTelemetrySnapshot tDeadPid = tracker.Evaluate(in recoveredSample, nowSeconds: 2.06);
        Assert.False(tracker.IsOnline);
        Assert.False(tDeadPid.IsDriverActive);
        Assert.Equal(0u, tDeadPid.DriverFlags);
        Assert.Equal(0UL, tDeadPid.SharedTextureHandle);
    }

    [Fact]
    public void DriverInstaller_EnsureDriverRegistered_HandlesTempVrPathRegistrationAndStaleCleanup()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"monocle-reg-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string currentDriverDir = Path.Combine(tempRoot, "current", "monocle");
        string staleDriverDir = Path.Combine(tempRoot, "deleted_old_build", "monocle");
        string unrelatedDriverDir = Path.Combine(tempRoot, "other_vendor", "alvr");
        Directory.CreateDirectory(currentDriverDir);
        Directory.CreateDirectory(unrelatedDriverDir);
        File.WriteAllText(Path.Combine(currentDriverDir, "driver.vrdrivermanifest"), """{"name":"monocle"}""");

        string tempVrPath = Path.Combine(tempRoot, "openvrpaths.vrpath");

        try
        {
            // 1. Missing manifest -> DriverDirMissing
            DriverRegistrationCheckResult missingRes = DriverInstaller.EnsureDriverRegistered(
                driverDirectory: Path.Combine(tempRoot, "nonexistent", "monocle"),
                hostOpenVrPathsFile: tempVrPath,
                addDriverRunner: _ => new DriverInstallResult(true, 0, "ok", string.Empty));
            Assert.Equal(DriverRegistrationStatus.DriverDirMissing, missingRes.Status);
            Assert.False(missingRes.IsRegistered);

            // 2. Empty vrpath -> registers automatically via addDriverRunner
            File.WriteAllText(tempVrPath, JsonSerializer.Serialize(new
            {
                external_drivers = new[] { unrelatedDriverDir },
                version = 1,
            }));

            var addedPaths = new List<string>();
            var removedPaths = new List<string>();
            DriverRegistrationCheckResult regNow = DriverInstaller.EnsureDriverRegistered(
                driverDirectory: currentDriverDir,
                hostOpenVrPathsFile: tempVrPath,
                addDriverRunner: path =>
                {
                    addedPaths.Add(path);
                    return new DriverInstallResult(true, 0, "added", string.Empty);
                },
                removeDriverRunner: path =>
                {
                    removedPaths.Add(path);
                    return new DriverInstallResult(true, 0, "removed", string.Empty);
                });

            Assert.Equal(DriverRegistrationStatus.RegisteredNow, regNow.Status);
            Assert.True(regNow.IsRegistered);
            Assert.Single(addedPaths, Path.GetFullPath(currentDriverDir));
            Assert.Empty(removedPaths);

            // 3. Already registered -> no runner invoked
            File.WriteAllText(tempVrPath, JsonSerializer.Serialize(new
            {
                external_drivers = new[] { unrelatedDriverDir, Path.GetFullPath(currentDriverDir) },
                version = 1,
            }));
            Assert.True(DriverInstaller.IsDriverRegisteredInHost(currentDriverDir, tempVrPath));

            addedPaths.Clear();
            removedPaths.Clear();
            DriverRegistrationCheckResult alreadyRes = DriverInstaller.EnsureDriverRegistered(
                driverDirectory: currentDriverDir,
                hostOpenVrPathsFile: tempVrPath,
                addDriverRunner: path =>
                {
                    addedPaths.Add(path);
                    return new DriverInstallResult(true, 0, "added", string.Empty);
                },
                removeDriverRunner: path =>
                {
                    removedPaths.Add(path);
                    return new DriverInstallResult(true, 0, "removed", string.Empty);
                });

            Assert.Equal(DriverRegistrationStatus.AlreadyRegistered, alreadyRes.Status);
            Assert.True(alreadyRes.IsRegistered);
            Assert.Empty(addedPaths);
            Assert.Empty(removedPaths);

            // 4. Stale non-existent monocle path present -> removes stale and registers current without touching unrelated driver
            File.WriteAllText(tempVrPath, JsonSerializer.Serialize(new
            {
                external_drivers = new[] { unrelatedDriverDir, staleDriverDir },
                version = 1,
            }));

            addedPaths.Clear();
            removedPaths.Clear();
            DriverRegistrationCheckResult staleRes = DriverInstaller.EnsureDriverRegistered(
                driverDirectory: currentDriverDir,
                hostOpenVrPathsFile: tempVrPath,
                addDriverRunner: path =>
                {
                    addedPaths.Add(path);
                    return new DriverInstallResult(true, 0, "added", string.Empty);
                },
                removeDriverRunner: path =>
                {
                    removedPaths.Add(path);
                    return new DriverInstallResult(true, 0, "removed", string.Empty);
                });

            Assert.Equal(DriverRegistrationStatus.StalePathUpdated, staleRes.Status);
            Assert.True(staleRes.IsRegistered);
            Assert.Single(removedPaths, staleDriverDir);
            Assert.Single(addedPaths, Path.GetFullPath(currentDriverDir));

            // 5. Runner failure propagates cleanly as Failed
            DriverRegistrationCheckResult failRes = DriverInstaller.EnsureDriverRegistered(
                driverDirectory: currentDriverDir,
                hostOpenVrPathsFile: tempVrPath,
                addDriverRunner: _ => new DriverInstallResult(false, 2, string.Empty, "access denied"),
                removeDriverRunner: _ => new DriverInstallResult(true, 0, "removed", string.Empty));
            Assert.Equal(DriverRegistrationStatus.Failed, failRes.Status);
            Assert.False(failRes.IsRegistered);
            Assert.Contains("access denied", failRes.Message);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
