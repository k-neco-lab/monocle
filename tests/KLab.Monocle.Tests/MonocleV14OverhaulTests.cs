using System.Numerics;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV14OverhaulTests
{
    private const float IpdMeters = 0.064f;

    private static MonocleInputController CreateActiveController(DisplayConfig? config = null)
    {
        var ctrl = new MonocleInputController(config ?? (DisplayConfig.DefaultWidescreen with { IpdMeters = IpdMeters }));
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        return ctrl;
    }

    private static float AngleDiffDegrees(Quaternion a, Quaternion b)
    {
        float d = Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), -1f, 1f);
        return 2f * MathF.Acos(d) * (180f / MathF.PI);
    }

    [Fact]
    public void BindingsV14_DefaultsAreConflictFree_AndMatchSpecification()
    {
        MonocleBindingsConfig cfg = MonocleBindingsConfig.CreateDefault();

        Assert.Equal(14, MonocleBindingsConfig.CurrentConfigVersion);
        Assert.Equal(14, cfg.ConfigVersion);
        Assert.Equal(34, MonocleBindingsConfig.ActionCatalog.Count);
        Assert.Equal(34, cfg.KeyBindings.Count);
        Assert.True(cfg.ShowControllerOverlay);
        Assert.False(cfg.Vsync);

        // Verify zero duplicate default binding tokens across all 34 actions
        var seenTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (MonocleBindingActionDescriptor action in MonocleBindingsConfig.ActionCatalog)
        {
            string token = cfg.GetBinding(action.Id);
            Assert.False(string.IsNullOrWhiteSpace(token), $"Action '{action.Id}' has empty default token.");
            Assert.True(seenTokens.Add(token), $"Duplicate default token '{token}' detected for action '{action.Id}'.");
        }

        // Verify key v14 bindings
        Assert.Equal("Escape", cfg.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
        Assert.Equal("Q", cfg.GetBinding(MonocleBindingsConfig.ActionLeftSecondaryY));
        Assert.Equal("E", cfg.GetBinding(MonocleBindingsConfig.ActionRightSecondaryB));
        Assert.Equal("V", cfg.GetBinding(MonocleBindingsConfig.ActionLeftPrimaryX));
        Assert.Equal("Space", cfg.GetBinding(MonocleBindingsConfig.ActionRightPrimaryA));
        Assert.Equal("LeftShift", cfg.GetBinding(MonocleBindingsConfig.ActionLeftStickClick));
        Assert.Equal("LeftAlt", cfg.GetBinding(MonocleBindingsConfig.ActionAimHold));
        Assert.Equal("G", cfg.GetBinding(MonocleBindingsConfig.ActionAimToggle));
        Assert.Equal("R", cfg.GetBinding(MonocleBindingsConfig.ActionMouseStick));
        Assert.Equal("LeftCtrl", cfg.GetBinding(MonocleBindingsConfig.ActionWristRotate));
        Assert.Equal("F", cfg.GetBinding(MonocleBindingsConfig.ActionTriggerTouch));
        Assert.Equal("C", cfg.GetBinding(MonocleBindingsConfig.ActionToggleCrouch));
        Assert.Equal("Z", cfg.GetBinding(MonocleBindingsConfig.ActionToggleProne));
        Assert.Equal("PageUp", cfg.GetBinding(MonocleBindingsConfig.ActionMoveUp));
        Assert.Equal("PageDown", cfg.GetBinding(MonocleBindingsConfig.ActionMoveDown));
        Assert.Equal("F5", cfg.GetBinding(MonocleBindingsConfig.ActionToggleControllerOverlay));
    }

    [Theory]
    [InlineData(13)]
    [InlineData(12)]
    [InlineData(7)]
    [InlineData(1)]
    public void BindingsV14_LosslessMigrationFromOlderVersions_PreservesPreferencesAndAppliesV14Bindings(int legacyVersion)
    {
        string legacyJson = $$"""
            {
              "configVersion": {{legacyVersion}},
              "mouseSensitivityDegreesPerPixel": 0.24,
              "handFineTuneDegreesPerPixel": 0.16,
              "moveSpeedMetersPerSecond": 2.3,
              "invertY": true,
              "naturalHandSway": false,
              "vsync": true,
              "showControllerOverlay": false,
              "keyBindings": {
                "EyeAim": "R",
                "TogglePauseMenu": "Grave",
                "ToggleHandMode": "LeftShift",
                "MoveUp": "X",
                "MoveDown": "Z"
              }
            }
            """;

        MonocleBindingsConfig migrated = MonocleBindingsConfig.FromJson(legacyJson);

        Assert.Equal(14, migrated.ConfigVersion);
        Assert.True(migrated.WasMigratedOnLoad);
        Assert.Equal(0.24f, migrated.MouseSensitivityDegreesPerPixel, precision: 4);
        Assert.Equal(0.16f, migrated.HandFineTuneDegreesPerPixel, precision: 4);
        Assert.Equal(2.3f, migrated.MoveSpeedMetersPerSecond, precision: 4);
        Assert.True(migrated.InvertY);
        Assert.False(migrated.NaturalHandSway);
        Assert.True(migrated.Vsync);
        Assert.False(migrated.ShowControllerOverlay);

        // Retired keys are dropped cleanly and v14 defaults are applied
        Assert.False(migrated.KeyBindings.ContainsKey("EyeAim"));
        Assert.False(migrated.KeyBindings.ContainsKey("ToggleHandMode"));
        Assert.Equal("Escape", migrated.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
        Assert.Equal("LeftAlt", migrated.GetBinding(MonocleBindingsConfig.ActionAimHold));
        Assert.Equal("G", migrated.GetBinding(MonocleBindingsConfig.ActionAimToggle));
        Assert.Equal("R", migrated.GetBinding(MonocleBindingsConfig.ActionMouseStick));
        Assert.Equal("LeftCtrl", migrated.GetBinding(MonocleBindingsConfig.ActionWristRotate));
        Assert.Equal("PageUp", migrated.GetBinding(MonocleBindingsConfig.ActionMoveUp));
        Assert.Equal("PageDown", migrated.GetBinding(MonocleBindingsConfig.ActionMoveDown));

        // Re-saving and loading v14 preserves custom rebinds with WasMigratedOnLoad == false
        migrated.SetKeyBinding(MonocleBindingsConfig.ActionAimToggle, "H");
        MonocleBindingsConfig roundTripped = MonocleBindingsConfig.FromJson(migrated.ToJson());
        Assert.False(roundTripped.WasMigratedOnLoad);
        Assert.Equal("H", roundTripped.GetBinding(MonocleBindingsConfig.ActionAimToggle));
    }

    [Fact]
    public void ViewMode_LinearMouseLook_ReticleHidden_SymmetricAnchors_ZeroJumpTabSwitch()
    {
        const float dt = 1f / 90f;
        MonocleInputController ctrl = CreateActiveController();
        ctrl.SetHmdPose(new Vector3(0.3f, 1.65f, -0.5f), yawDegrees: 18f, pitchDegrees: -12f);

        MonocleSnapshot initial = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.False(initial.IsAimModeActive);
        Assert.False(initial.ShouldShowReticle);

        // Mouse turns HMD 1:1 linearly
        ctrl.ApplyMouseDelta(deltaX: 50f, deltaY: -30f, altHeld: false);
        MonocleSnapshot turned = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.Equal(18f - 50f * ctrl.Options.MouseLookDegreesPerPixel, turned.YawDegrees, precision: 3);
        Assert.Equal(-12f + 30f * ctrl.Options.MouseLookDegreesPerPixel, turned.PitchDegrees, precision: 3);
        Assert.False(turned.ShouldShowReticle);

        // Both hands sit at symmetric natural anchors
        Quaternion invHmd = Quaternion.Conjugate(Quaternion.Normalize(turned.HmdPose.Rotation));
        Pose leftTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(turned.LeftHandPose, HandSide.Left);
        Pose rightTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(turned.RightHandPose, HandSide.Right);
        Vector3 leftLocal = Vector3.Transform(leftTip.Position - turned.HmdPose.Position, invHmd);
        Vector3 rightLocal = Vector3.Transform(rightTip.Position - turned.HmdPose.Position, invHmd);

        Assert.Equal(-rightLocal.X, leftLocal.X, precision: 4);
        Assert.Equal(rightLocal.Y, leftLocal.Y, precision: 4);
        Assert.Equal(rightLocal.Z, leftLocal.Z, precision: 4);

        // Tab switches active hand with strictly zero jump (< 1e-5 m / < 1e-4 deg)
        Assert.Equal(HandSide.Left, ctrl.ToggleActiveHand());
        MonocleSnapshot afterTab = ctrl.Step(dt, KeyMoveState.Empty);

        Assert.True(Vector3.Distance(turned.LeftHandPose.Position, afterTab.LeftHandPose.Position) < 1e-5f);
        Assert.True(Vector3.Distance(turned.RightHandPose.Position, afterTab.RightHandPose.Position) < 1e-5f);
        Assert.True(AngleDiffDegrees(turned.LeftHandPose.Rotation, afterTab.LeftHandPose.Rotation) < 1e-4f);
        Assert.True(AngleDiffDegrees(turned.RightHandPose.Rotation, afterTab.RightHandPose.Rotation) < 1e-4f);
    }

    [Theory]
    [InlineData(HandSide.Right, false)]
    [InlineData(HandSide.Left, false)]
    [InlineData(HandSide.Right, true)]
    [InlineData(HandSide.Left, true)]
    public void AimMode_HoldAndToggle_NeverLocksHmd_TucksBelowChinOutsideLeftEyeFrustum_AndFiresTipAlongCenterGaze(
        HandSide activeHand,
        bool useToggle)
    {
        const float dt = 1f / 90f;
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen with { IpdMeters = IpdMeters };
        FrustumBounds frustum = MonocleProjection.ComputeFrustum(cfg);
        float tanHalfVfov = frustum.Bottom; // tan(HFOV/2) / (16/9) ≈ 0.67036

        MonocleInputController ctrl = CreateActiveController(cfg);
        ctrl.SetActiveHand(activeHand);
        ctrl.SetHmdPose(new Vector3(-0.2f, 1.65f, 0.4f), yawDegrees: 35f, pitchDegrees: -15f);

        if (useToggle)
        {
            Assert.True(ctrl.ToggleAimMode());
        }
        else
        {
            ctrl.SetAimModeHeld(true);
        }

        // HMD MUST NOT lock in Aim Mode: mouse delta continues 1:1 linear HMD rotation
        float yawBefore = ctrl.YawDegrees;
        float pitchBefore = ctrl.PitchDegrees;
        ctrl.ApplyMouseDelta(deltaX: 80f, deltaY: -40f, altHeld: false);
        Assert.Equal(yawBefore - 80f * ctrl.Options.MouseLookDegreesPerPixel, ctrl.YawDegrees, precision: 3);
        Assert.Equal(pitchBefore + 40f * ctrl.Options.MouseLookDegreesPerPixel, ctrl.PitchDegrees, precision: 3);

        // Settle aim blend to 1.0
        MonocleSnapshot aimed = default;
        for (int i = 0; i < 60; i++)
        {
            aimed = ctrl.Step(dt, KeyMoveState.Empty);
        }

        Assert.True(aimed.IsAimModeActive);
        Assert.True(aimed.ShouldShowReticle);
        Assert.True(aimed.AimModeBlend > 0.999f);

        // Verify active hand tip pose in left-eye camera coordinates
        Pose rootPose = activeHand == HandSide.Left ? aimed.LeftHandPose : aimed.RightHandPose;
        Pose tipPose = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(rootPose, activeHand);
        Pose leftEye = MonocleProjection.GetEyePose(aimed.HmdPose, EyeSide.Left, cfg.IpdMeters);
        Quaternion invLeftEye = Quaternion.Conjugate(Quaternion.Normalize(leftEye.Rotation));
        Vector3 leftEyeLocalTip = Vector3.Transform(tipPose.Position - leftEye.Position, invLeftEye);

        // 1. Horizontal zero-parallax alignment with left eye (X == 0 in left-eye frame)
        Assert.InRange(MathF.Abs(leftEyeLocalTip.X), 0f, 1e-4f);

        // 2. Strictly below bottom edge of 16:9 100° HFOV left-eye frustum: -y / -z > tan(VFOV / 2)
        Assert.True(leftEyeLocalTip.Z < 0f, "Chin aim hand must be in front of eye plane (Z < 0).");
        Assert.True(leftEyeLocalTip.Y < 0f, "Chin aim hand must be below eye plane (Y < 0).");
        float belowSlope = (-leftEyeLocalTip.Y) / (-leftEyeLocalTip.Z);
        Assert.True(
            belowSlope > tanHalfVfov,
            $"Expected chin aim hand strictly below 16:9 100° HFOV bottom edge: -y/-z={belowSlope:F4} <= tan(VFOV/2)={tanHalfVfov:F4}");

        // 3. Forward-solved -37.4° /pose/tip laser fires accurately along center screen gaze (leftEye.Forward)
        float dot = Vector3.Dot(Vector3.Normalize(tipPose.Forward), Vector3.Normalize(leftEye.Forward));
        Assert.True(dot > 0.999999f, $"Expected -37.4° /pose/tip ray strictly along center gaze, got dot={dot:F8}");

        // Disengage Aim Mode
        if (useToggle)
        {
            Assert.False(ctrl.ToggleAimMode());
        }
        else
        {
            ctrl.SetAimModeHeld(false);
        }
        Assert.False(ctrl.Step(dt, KeyMoveState.Empty).ShouldShowReticle);
    }

    [Theory]
    [InlineData(HandSide.Right)]
    [InlineData(HandSide.Left)]
    public void MouseStickR_360UnitDisk_PausesLook_KeepsLmbRmbIndependent_ZeroesOnRelease_AndQENeverHijackStick(HandSide activeHand)
    {
        const float dt = 1f / 60f;
        MonocleInputController ctrl = CreateActiveController();
        ctrl.SetActiveHand(activeHand);
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: 20f, pitchDegrees: -5f);

        // Hold R: pauses HMD look
        ctrl.SetMouseStickHeld(true);
        Assert.True(ctrl.IsMouseStickHeld);

        // 1. Multi-direction smooth mapping in [-1, 1] unit disk
        ctrl.ApplyMouseDelta(deltaX: 55f, deltaY: -55f, altHeld: false); // +X, +Y
        Assert.Equal(20f, ctrl.YawDegrees, precision: 4);
        Assert.Equal(-5f, ctrl.PitchDegrees, precision: 4);

        MonocleSnapshot diagSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Vector2 activeStick = diagSnap.ActiveStickOutput;
        Vector2 expectedHandStick = activeHand == HandSide.Left ? diagSnap.LeftStickOutput : diagSnap.RightStickOutput;
        Vector2 offHandStick = activeHand == HandSide.Left ? diagSnap.RightStickOutput : diagSnap.LeftStickOutput;

        Assert.Equal(expectedHandStick, activeStick);
        Assert.Equal(Vector2.Zero, offHandStick);
        Assert.InRange(activeStick.X, 0.45f, 0.55f);
        Assert.InRange(activeStick.Y, 0.45f, 0.55f);
        Assert.True(activeStick.Length() <= 1.0001f);

        // 2. Extreme diagonal push clamps cleanly to unit circle (length == 1.0)
        ctrl.ApplyMouseDelta(deltaX: -600f, deltaY: 400f, altHeld: false); // -X, -Y
        MonocleSnapshot clampedSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.InRange(clampedSnap.ActiveStickOutput.Length(), 0.999f, 1.001f);
        Assert.True(clampedSnap.ActiveStickOutput.X < 0f);
        Assert.True(clampedSnap.ActiveStickOutput.Y < 0f);

        // 3. LMB (Trigger) and RMB (Grip) remain independently functional while R is held
        ctrl.SetLeftMouseButton(true);
        ctrl.SetRightMouseButton(true);
        MonocleSnapshot btnSnap = ctrl.Step(dt, KeyMoveState.Empty);
        ControllerInputState activeInput = activeHand == HandSide.Left ? btnSnap.LeftInput : btnSnap.RightInput;
        Assert.Equal(1f, activeInput.Trigger, precision: 3);
        Assert.Equal(1f, activeInput.Grip, precision: 3);
        Assert.True(activeInput.JoystickTouch);
        ctrl.SetLeftMouseButton(false);
        ctrl.SetRightMouseButton(false);

        // 4. Release R: immediately zeroes stick and restores HMD mouse-look
        ctrl.SetMouseStickHeld(false);
        MonocleSnapshot releasedSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.False(releasedSnap.IsMouseStickHeld);
        Assert.Equal(Vector2.Zero, releasedSnap.ActiveStickOutput);

        ctrl.ApplyMouseDelta(deltaX: 40f, deltaY: 0f, altHeld: false);
        Assert.NotEqual(20f, ctrl.YawDegrees);

        // 5. Long-holding Q (LeftSecondaryY) or E (RightSecondaryB) NEVER hijacks thumbstick or pauses HMD look
        float yawBeforeQE = ctrl.YawDegrees;
        ctrl.SetHandButton(HandSide.Left, ControllerButton.Secondary, true);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.Secondary, true);
        for (int i = 0; i < 30; i++)
        {
            ctrl.Step(dt, KeyMoveState.Empty);
        }
        ctrl.ApplyMouseDelta(deltaX: 50f, deltaY: -30f, altHeld: false);
        MonocleSnapshot qeSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.NotEqual(yawBeforeQE, qeSnap.YawDegrees);
        Assert.Equal(Vector2.Zero, qeSnap.LeftStickOutput);
        Assert.Equal(Vector2.Zero, qeSnap.RightStickOutput);
        Assert.True(qeSnap.LeftInput.SecondaryClick);
        Assert.True(qeSnap.RightInput.SecondaryClick);
        ctrl.SetHandButton(HandSide.Left, ControllerButton.Secondary, false);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.Secondary, false);
    }

    [Fact]
    public void WristRotateLeftCtrl_3AxisRetainsOnCtrlRelease_ResetsOnCtrlMmb_AutoReturnsOnGripRelease_AndZerosInAimMode()
    {
        const float dt = 1f / 60f;
        MonocleInputController ctrl = CreateActiveController();
        ctrl.SetActiveHand(HandSide.Right);
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: 10f, pitchDegrees: -3f);

        // 1. Hold LeftCtrl: pauses HMD look, mouse X/Y -> Yaw/Pitch, wheel -> Roll
        ctrl.SetWristRotateHeld(true);
        ctrl.ApplyMouseDelta(deltaX: 100f, deltaY: -50f, altHeld: false);
        ctrl.ApplyMouseWheel(wheelNotches: 3f, ctrlHeld: true);

        Assert.Equal(10f, ctrl.YawDegrees, precision: 4);
        Assert.Equal(-3f, ctrl.PitchDegrees, precision: 4);
        float expectedYaw = -100f * ctrl.Options.HandFineTuneDegreesPerPixel;
        float expectedPitch = +50f * ctrl.Options.HandFineTuneDegreesPerPixel;
        float expectedRoll = 3f * ctrl.Options.WheelRollStepDegrees;
        Assert.Equal(expectedYaw, ctrl.RightHandAttitude.YawDegrees, precision: 3);
        Assert.Equal(expectedPitch, ctrl.RightHandAttitude.PitchDegrees, precision: 3);
        Assert.Equal(expectedRoll, ctrl.RightHandAttitude.RollDegrees, precision: 3);
        Assert.True(ctrl.GetSnapshot().HasNonZeroWristAttitude);

        // 2. Release LeftCtrl: angle MUST be retained (never snaps back) and HMD look resumes
        ctrl.SetWristRotateHeld(false);
        for (int i = 0; i < 30; i++)
        {
            ctrl.Step(dt, KeyMoveState.Empty);
        }
        Assert.Equal(expectedYaw, ctrl.RightHandAttitude.YawDegrees, precision: 3);
        Assert.Equal(expectedPitch, ctrl.RightHandAttitude.PitchDegrees, precision: 3);
        Assert.Equal(expectedRoll, ctrl.RightHandAttitude.RollDegrees, precision: 3);

        ctrl.ApplyMouseDelta(deltaX: 25f, deltaY: 0f, altHeld: false);
        Assert.NotEqual(10f, ctrl.YawDegrees);

        // 3. Ctrl + MMB: immediately zeroes wrist attitude without firing JoystickClick
        ctrl.SetWristRotateHeld(true);
        ctrl.SetStickClickHeld(true);
        MonocleSnapshot mmbReset = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.False(mmbReset.RightInput.JoystickClick);
        Assert.Equal(0f, ctrl.RightHandAttitude.YawDegrees, precision: 4);
        Assert.Equal(0f, ctrl.RightHandAttitude.PitchDegrees, precision: 4);
        Assert.Equal(0f, ctrl.RightHandAttitude.RollDegrees, precision: 4);
        ctrl.SetStickClickHeld(false);

        // 4. Hold Grip + rotate wrist -> release Ctrl (retained) -> release Grip -> smooth auto-return to (0,0,0)
        ctrl.SetRightMouseButton(true);
        ctrl.ApplyMouseDelta(deltaX: -80f, deltaY: 60f, altHeld: false);
        ctrl.ApplyMouseWheel(wheelNotches: -2f, ctrlHeld: true);
        ctrl.SetWristRotateHeld(false);
        Assert.True(ctrl.GetSnapshot().HasNonZeroWristAttitude);

        // Release Grip triggers smooth return
        ctrl.SetRightMouseButton(false);
        MonocleSnapshot midReturn = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.True(MathF.Abs(midReturn.RightHandAttitude.YawDegrees) > 0.1f, "Auto-return should be smooth, not instant teleport.");

        for (int i = 0; i < 90; i++)
        {
            ctrl.Step(dt, KeyMoveState.Empty);
        }
        Assert.Equal(0f, ctrl.RightHandAttitude.YawDegrees, precision: 3);
        Assert.Equal(0f, ctrl.RightHandAttitude.PitchDegrees, precision: 3);
        Assert.Equal(0f, ctrl.RightHandAttitude.RollDegrees, precision: 3);

        // 5. Rotate wrist again, then enter Aim Mode -> wrist offset zeroes so center laser is strictly straight
        ctrl.SetWristRotateHeld(true);
        ctrl.ApplyMouseDelta(deltaX: 120f, deltaY: -80f, altHeld: false);
        ctrl.ApplyMouseWheel(wheelNotches: 4f, ctrlHeld: true);
        ctrl.SetWristRotateHeld(false);
        Assert.True(ctrl.GetSnapshot().HasNonZeroWristAttitude);

        ctrl.SetAimModeHeld(true);
        MonocleSnapshot aimSnap = default;
        for (int i = 0; i < 45; i++)
        {
            aimSnap = ctrl.Step(dt, KeyMoveState.Empty);
        }
        Assert.Equal(0f, aimSnap.RightHandAttitude.YawDegrees, precision: 3);
        Assert.Equal(0f, aimSnap.RightHandAttitude.PitchDegrees, precision: 3);
        Assert.Equal(0f, aimSnap.RightHandAttitude.RollDegrees, precision: 3);
        Pose aimTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(aimSnap.RightHandPose, HandSide.Right);
        Assert.True(Vector3.Dot(aimTip.Forward, aimSnap.HmdPose.Forward) > 0.999999f);
    }

    [Fact]
    public void ViewportFramePacer_NewEyeFrameDrivenLowLatency_CoversImmediateBurstIdleUiStandbyOccludedAndVsyncFallback()
    {
        // 1. Vsync=false + live eye frame + new eye frame arrived (elapsed >= 1/360s) -> zero-wait immediate present
        var newFrameInput = new FramePacingInput(
            VsyncEnabled: false,
            ExplicitMaxFps: 0,
            DisplayRefreshHz: 144f,
            VirtualHmdRefreshHz: 144f,
            IsWindowMinimizedOrHidden: false,
            IsSwapChainOccluded: false,
            IsDriverActive: true,
            IsInputCaptureActive: true,
            HasLiveEyeFrame: true,
            HasNewEyeFrame: true,
            HasUiStateChanged: false,
            SecondsSinceLastPresent: 1.0 / 144.0);

        FramePacingDecision immediate = ViewportFramePacer.Evaluate(in newFrameInput);
        Assert.True(immediate.ShouldRenderViewport);
        Assert.True(immediate.ImmediatePresent);
        Assert.Equal(0.0, immediate.TargetFrameSeconds, precision: 6);
        Assert.Equal(ViewportFramePacer.SafetyHardCapHz, immediate.TargetFpsCap, precision: 3);

        // 2. Burst frame faster than 360 Hz hard cap -> waits remainder without tearing above 360 Hz
        var burstInput = newFrameInput with { SecondsSinceLastPresent = 0.001 };
        FramePacingDecision burst = ViewportFramePacer.Evaluate(in burstInput);
        Assert.False(burst.ShouldRenderViewport);
        Assert.False(burst.ImmediatePresent);
        Assert.Equal(ViewportFramePacer.SafetyHardCapHz, burst.TargetFpsCap, precision: 3);
        Assert.InRange(burst.TargetFrameSeconds, (1.0 / 360.0) - 0.001 - 1e-5, (1.0 / 360.0) - 0.001 + 1e-5);

        // 3. No new eye frame + no UI change (within keepalive window) -> skips GPU render (no idle burn)
        var noNewFrameIdle = newFrameInput with
        {
            HasNewEyeFrame = false,
            HasUiStateChanged = false,
            SecondsSinceLastPresent = 0.005,
        };
        FramePacingDecision skipIdle = ViewportFramePacer.Evaluate(in noNewFrameIdle);
        Assert.False(skipIdle.ShouldRenderViewport);
        Assert.False(skipIdle.ImmediatePresent);
        Assert.InRange(skipIdle.TargetFpsCap, ViewportFramePacer.LivePollMinHz, ViewportFramePacer.SafetyHardCapHz);

        // 4. No new eye frame + UI state changed (elapsed >= 1/60s) -> gentle 60 Hz interactive refresh
        var uiChanged = newFrameInput with
        {
            HasNewEyeFrame = false,
            HasUiStateChanged = true,
            SecondsSinceLastPresent = 0.020,
        };
        FramePacingDecision uiRedraw = ViewportFramePacer.Evaluate(in uiChanged);
        Assert.True(uiRedraw.ShouldRenderViewport);
        Assert.False(uiRedraw.ImmediatePresent);
        Assert.Equal(ViewportFramePacer.InteractiveUiRefreshHz, uiRedraw.TargetFpsCap, precision: 3);

        // 5. Standby (driver offline, Vsync=false) -> capped <= 120 Hz
        var standby = newFrameInput with
        {
            IsDriverActive = false,
            IsInputCaptureActive = false,
            DisplayRefreshHz = 240f,
            HasLiveEyeFrame = false,
            HasNewEyeFrame = false,
        };
        FramePacingDecision standbyDecision = ViewportFramePacer.Evaluate(in standby);
        Assert.True(standbyDecision.ShouldRenderViewport);
        Assert.True(standbyDecision.TargetFpsCap <= 120.0);

        // 6. Minimized / occluded skips GPU render while preserving active VR input pump
        var occluded = newFrameInput with { IsSwapChainOccluded = true };
        FramePacingDecision occludedDecision = ViewportFramePacer.Evaluate(in occluded);
        Assert.False(occludedDecision.ShouldRenderViewport);
        Assert.True(occludedDecision.ShouldProbeOcclusion);
        Assert.InRange(occludedDecision.TargetFpsCap, 60.0, 144.0);

        // 7. Explicit Vsync=true fallback uses display refresh + 5% headroom
        var vsyncOn = newFrameInput with { VsyncEnabled = true, DisplayRefreshHz = 144f };
        FramePacingDecision vsyncDecision = ViewportFramePacer.Evaluate(in vsyncOn);
        Assert.True(vsyncDecision.ShouldRenderViewport);
        Assert.False(vsyncDecision.ImmediatePresent);
        Assert.Equal(144.0 * ViewportFramePacer.VsyncFallbackHeadroomMultiplier, vsyncDecision.TargetFpsCap, precision: 3);
    }

    [Fact]
    public void HeightControlsAndLeftStickClick_CrouchProneStandPageUpDownEndAndLeftShiftWorkCleanly()
    {
        const float dt = 1f / 60f;
        MonocleInputController ctrl = CreateActiveController();
        Assert.Equal(1.65f, ctrl.GetSnapshot().HmdPose.Position.Y, precision: 2);

        // 1. C toggles crouch
        ctrl.ToggleCrouch();
        for (int i = 0; i < 45; i++) ctrl.Step(dt, KeyMoveState.Empty);
        Assert.Equal(PostureState.Crouching, ctrl.Posture);
        Assert.InRange(ctrl.GetSnapshot().HmdPose.Position.Y, 1.10f, 1.16f);

        // 2. Z toggles prone
        ctrl.ToggleProne();
        for (int i = 0; i < 60; i++) ctrl.Step(dt, KeyMoveState.Empty);
        Assert.Equal(PostureState.Prone, ctrl.Posture);
        Assert.InRange(ctrl.GetSnapshot().HmdPose.Position.Y, 0.60f, 0.66f);

        // 3. Space (SetJumpKeyHeld) stands up + presses Right Primary A
        ctrl.SetJumpKeyHeld(true);
        MonocleSnapshot jumpSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.True(jumpSnap.RightInput.PrimaryClick);
        Assert.Equal(PostureState.Standing, jumpSnap.Posture);
        ctrl.SetJumpKeyHeld(false);
        for (int i = 0; i < 60; i++) ctrl.Step(dt, KeyMoveState.Empty);
        Assert.InRange(ctrl.GetSnapshot().HmdPose.Position.Y, 1.62f, 1.67f);

        // 4. PageUp / PageDown fine-adjust standing height
        for (int i = 0; i < 30; i++) ctrl.Step(dt, KeyMoveState.Empty with { Up = true });
        Assert.True(ctrl.StandBaseHeightMeters > 2.0f);
        for (int i = 0; i < 60; i++) ctrl.Step(dt, KeyMoveState.Empty with { Down = true });
        Assert.True(ctrl.StandBaseHeightMeters < 1.5f);

        // 5. End (ResetHeight) restores default 1.65m height
        ctrl.ResetHeight();
        Assert.Equal(1.65f, ctrl.StandBaseHeightMeters, precision: 3);
        Assert.Equal(1.65f, ctrl.GetSnapshot().HmdPose.Position.Y, precision: 3);

        // 6. LeftShift -> LeftStickClick drives Left JoystickClick independently of Right hand
        ctrl.SetActiveHand(HandSide.Right);
        ctrl.SetHandButton(HandSide.Left, ControllerButton.Joystick, true);
        MonocleSnapshot shiftSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.True(shiftSnap.LeftInput.JoystickClick);
        Assert.True(shiftSnap.LeftInput.JoystickTouch);
        Assert.False(shiftSnap.RightInput.JoystickClick);
        ctrl.SetHandButton(HandSide.Left, ControllerButton.Joystick, false);
        Assert.False(ctrl.Step(dt, KeyMoveState.Empty).LeftInput.JoystickClick);
    }
}
