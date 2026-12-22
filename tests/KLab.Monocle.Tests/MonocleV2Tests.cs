using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV2Tests
{
    [Fact]
    public void V3FpsAndFreePointer_StrictlyLinearFpsAndNoAutoRecenterOrEllipseClamp()
    {
        var ctrl = new MonocleInputController();

        // 1. Disconnected: never captures cursor or hides system cursor even if pointer is inside viewport
        ctrl.SetPointerInsideViewport(true);
        ctrl.CaptureCursor();
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.ShouldHideSystemCursor);

        // 2. Connected FPS mode: 100% strictly linear yaw/pitch with center reticle (0.5, 0.5)
        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();
        Assert.True(ctrl.IsCursorCaptured);
        Assert.True(ctrl.ShouldHideSystemCursor);

        MonocleSnapshot start = ctrl.GetSnapshot();
        ctrl.ApplyMouseDelta(deltaX: 10f, deltaY: -5f, altHeld: false);
        MonocleSnapshot afterSmall = ctrl.GetSnapshot();
        Assert.Equal(-10f * ctrl.Options.MouseLookDegreesPerPixel, afterSmall.YawDegrees - start.YawDegrees, precision: 4);
        Assert.Equal(5f * ctrl.Options.MouseLookDegreesPerPixel, afterSmall.PitchDegrees - start.PitchDegrees, precision: 4);
        Assert.Equal(0.5f, afterSmall.CursorU, precision: 5);
        Assert.Equal(0.5f, afterSmall.CursorV, precision: 5);

        // 3. Aim Mode (LeftAlt hold): HMD continues 1:1 linear look (never locks HMD), reticle becomes visible
        ctrl.SetAimModeHeld(true);
        Assert.True(ctrl.IsAimModeActive);
        float yawBeforeAim = ctrl.YawDegrees;
        float pitchBeforeAim = ctrl.PitchDegrees;
        ctrl.ApplyMouseDelta(deltaX: 20f, deltaY: -10f, altHeld: false);
        MonocleSnapshot aimed = ctrl.GetSnapshot();
        Assert.Equal(-20f * ctrl.Options.MouseLookDegreesPerPixel, aimed.YawDegrees - yawBeforeAim, precision: 4);
        Assert.Equal(10f * ctrl.Options.MouseLookDegreesPerPixel, aimed.PitchDegrees - pitchBeforeAim, precision: 4);
        Assert.True(aimed.ShouldShowReticle);
        ctrl.SetAimModeHeld(false);

        // 4. RPC Pointer Mode reaches full [0, 1]^2 corners and NEVER auto-recenters after idle
        ctrl.SetMode(InteractionMode.Pointer);
        ctrl.SetPointerNormalized(1.0f, 0.0f);
        for (int i = 0; i < 300; i++)
        {
            ctrl.Step(1f / 60f, KeyMoveState.Empty);
        }
        MonocleSnapshot afterIdle = ctrl.GetSnapshot();
        Assert.Equal(1.0f, afterIdle.CursorU, precision: 5);
        Assert.Equal(0.0f, afterIdle.CursorV, precision: 5);

        // 5. Disconnecting driver immediately releases cursor and shows system cursor
        ctrl.SetDriverConnected(false);
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.ShouldHideSystemCursor);
    }

    [Fact]
    public void CrouchToggle_SmoothlyDampsHeightBetweenStandingAndCrouchingAndResetsCleanly()
    {
        var ctrl = new MonocleInputController();
        Assert.False(ctrl.IsCrouching);
        Assert.Equal(1.65f, ctrl.GetSnapshot().HmdPose.Position.Y, precision: 2);

        ctrl.ToggleCrouch();
        for (int i = 0; i < 60; i++)
        {
            ctrl.Step(1f / 60f, KeyMoveState.Empty);
        }
        MonocleSnapshot crouched = ctrl.GetSnapshot();
        Assert.True(crouched.IsCrouching);
        Assert.Equal(PostureState.Crouching, crouched.Posture);
        Assert.InRange(crouched.HmdPose.Position.Y, 1.10f, 1.16f);

        // Toggle back to standing
        ctrl.ToggleCrouch();
        for (int i = 0; i < 60; i++)
        {
            ctrl.Step(1f / 60f, KeyMoveState.Empty);
        }
        MonocleSnapshot stood = ctrl.GetSnapshot();
        Assert.False(stood.IsCrouching);
        Assert.InRange(stood.HmdPose.Position.Y, 1.60f, 1.67f);
    }

    [Fact]
    public void NaturalHandSway_BlendsInAfterIdleDelayAndSnapsBackFastOnInput()
    {
        var ctrl = new MonocleInputController();
        Assert.True(ctrl.NaturalHandSwayEnabled);

        // Idle for 2.5 seconds (> 1.5s delay + 0.6s blend-in)
        for (int i = 0; i < 150; i++)
        {
            ctrl.Step(1f / 60f, KeyMoveState.Empty);
        }
        MonocleSnapshot swaying = ctrl.GetSnapshot();
        Assert.True(swaying.IdleSwayBlend > 0.85f);

        // Active hand input snaps sway back down in < 0.1s
        ctrl.SetHandTrigger(HandSide.Right, 1f);
        for (int i = 0; i < 6; i++)
        {
            ctrl.Step(1f / 60f, KeyMoveState.Empty);
        }
        MonocleSnapshot snapped = ctrl.GetSnapshot();
        Assert.True(snapped.IdleSwayBlend < 0.2f);

        // Toggling NaturalHandSway off disables sway
        Assert.False(ctrl.ToggleNaturalHandSway());
        for (int i = 0; i < 150; i++)
        {
            ctrl.Step(1f / 60f, KeyMoveState.Empty);
        }
        Assert.Equal(0f, ctrl.GetSnapshot().IdleSwayBlend, precision: 3);
    }

    [Fact]
    public void BindingsV3Migration_MigratesMissingVersionAndV2SpaceCConflictsAndPersists()
    {
        const string legacyNoVersionJson = """
            {
              "keyBindings": {
                "MoveUp": "Space",
                "MoveDown": "C",
                "RightPrimaryA": "Z"
              }
            }
            """;

        MonocleBindingsConfig migratedNoVer = MonocleBindingsConfig.FromJson(legacyNoVersionJson);
        Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, migratedNoVer.ConfigVersion);
        Assert.True(migratedNoVer.WasMigratedOnLoad);
        Assert.Equal("Space", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionRightPrimaryA));
        Assert.Equal("E", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionRightSecondaryB));
        Assert.Equal("V", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionLeftPrimaryX));
        Assert.Equal("Q", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionLeftSecondaryY));
        Assert.Equal("R", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionMouseStick));
        Assert.Equal("LeftAlt", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionAimHold));
        Assert.Equal("G", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionAimToggle));
        Assert.Equal("LeftCtrl", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionWristRotate));
        Assert.Equal("F", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionTriggerTouch));
        Assert.Equal("MouseMiddle", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionStickClick));
        Assert.Equal("F9", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionReleaseMouseCapture));
        Assert.Equal("Escape", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
        Assert.Equal("PageUp", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionMoveUp));
        Assert.Equal("PageDown", migratedNoVer.GetBinding(MonocleBindingsConfig.ActionMoveDown));

        const string legacyV2ResidualJson = """
            {
              "configVersion": 2,
              "keyBindings": {
                "MoveUp": "Space",
                "MoveDown": "C",
                "RightPrimaryA": "Z"
              }
            }
            """;

        string tempPath = Path.Combine(Path.GetTempPath(), $"monocle-v3-mig-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempPath, legacyV2ResidualJson);
            MonocleBindingsConfig loaded = MonocleBindingsConfig.LoadOrCreateDefault(tempPath, isSandbox: false, out _);
            Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, loaded.ConfigVersion);
            Assert.True(loaded.WasMigratedOnLoad);
            Assert.Equal("PageUp", loaded.GetBinding(MonocleBindingsConfig.ActionMoveUp));
            Assert.Equal("PageDown", loaded.GetBinding(MonocleBindingsConfig.ActionMoveDown));
            Assert.Equal("Space", loaded.GetBinding(MonocleBindingsConfig.ActionRightPrimaryA));
            Assert.Equal("Escape", loaded.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
            Assert.Equal("Q", loaded.GetBinding(MonocleBindingsConfig.ActionLeftSecondaryY));

            // Verify LoadOrCreateDefault persisted migrated configVersion back to disk
            string savedText = File.ReadAllText(tempPath);
            Assert.Contains($"\"configVersion\": {MonocleBindingsConfig.CurrentConfigVersion}", savedText);
            Assert.Contains("\"MoveUp\": \"PageUp\"", savedText);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void JoystickTouchThreshold_ActivatesAtLowDeflectionAndSteamVrLauncherCooldownWorks()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetHandJoystick(HandSide.Left, 0.02f, 0f);
        Assert.True(ctrl.GetSnapshot().LeftInput.JoystickTouch);

        int launchCalls = 0;
        var launcher = new SteamVrLauncher(cooldownSeconds: 12.0, starter: _ => { launchCalls++; return true; });
        Assert.False(launcher.IsLaunching(10.0));
        Assert.True(launcher.TryLaunch(10.0, out _));
        Assert.Equal(1, launchCalls);
        Assert.True(launcher.IsLaunching(15.0));
        Assert.False(launcher.TryLaunch(15.0, out _));
        Assert.Equal(1, launchCalls);

        launcher.ResetCooldown();
        Assert.False(launcher.IsLaunching(15.0));
    }
}
