using System.Numerics;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV90SpecTests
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

    private static float PointToRayDistance(Vector3 point, Vector3 rayOrigin, Vector3 rayDir)
    {
        Vector3 dir = Vector3.Normalize(rayDir);
        Vector3 v = point - rayOrigin;
        float t = MathF.Max(0f, Vector3.Dot(v, dir));
        Vector3 closest = rayOrigin + dir * t;
        return Vector3.Distance(point, closest);
    }

    [Theory]
    [InlineData(false, false, HandSide.Right)]
    [InlineData(false, true, HandSide.Right)]
    [InlineData(true, false, HandSide.Right)]
    [InlineData(true, true, HandSide.Right)]
    [InlineData(false, false, HandSide.Left)]
    [InlineData(true, false, HandSide.Left)]
    public void UnifiedTipPitch374_AppliesIdenticallyAcrossAllGamesAndDashboardStates(
        bool isVrChatScene,
        bool isDashboardOpen,
        HandSide activeHand)
    {
        Assert.Equal(-37.4f, ControllerProfileOffsets.OculusTouchTipPitchDegrees, precision: 4);

        MonocleInputController ctrl = CreateActiveController();
        ctrl.SetActiveHand(activeHand);
        _ = isVrChatScene;
        ctrl.SetDashboardOrHomeActive(isDashboardOpen);
        ctrl.SetHmdPose(new Vector3(0.2f, 1.65f, -0.35f), yawDegrees: 24f, pitchDegrees: -9f);
        ctrl.SetFocusDistance(float.PositiveInfinity);

        MonocleSnapshot snap = ctrl.Step(1f / 90f, KeyMoveState.Empty);
        Pose activeRoot = activeHand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
        Pose tip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(activeRoot, activeHand);
        Pose leftEye = MonocleProjection.GetEyePose(snap.HmdPose, EyeSide.Left, IpdMeters);

        float dot = Vector3.Dot(Vector3.Normalize(tip.Forward), Vector3.Normalize(leftEye.Forward));
        Assert.True(dot > 0.999999f, $"Expected unified -37.4 deg /pose/tip alignment, got dot={dot:F8}");
    }

    [Theory]
    [InlineData(HandSide.Right)]
    [InlineData(HandSide.Left)]
    public void AimModeV14_HoldAlt_TucksBelowChinOutsideFrustum_ShowsReticle_AndNeverLocksHmd(HandSide activeHand)
    {
        const float dt = 1f / 90f;
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen with { IpdMeters = IpdMeters };
        MonocleInputController ctrl = CreateActiveController(cfg);
        ctrl.SetActiveHand(activeHand);
        ctrl.SetHmdPose(new Vector3(-0.15f, 1.65f, 0.25f), yawDegrees: -18f, pitchDegrees: 6f);

        // Default View Mode: reticle hidden, hand at symmetric FPS corner
        MonocleSnapshot defaultSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.False(defaultSnap.IsAimModeHeld);
        Assert.Equal(0f, defaultSnap.AimModeBlend, precision: 4);
        Assert.False(defaultSnap.ShouldShowReticle);

        // Hold LeftAlt: immediately shows reticle and smoothly transitions AimModeBlend 0 -> 1
        ctrl.SetAimModeHeld(true);
        MonocleSnapshot earlySnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.True(earlySnap.IsAimModeHeld);
        Assert.True(earlySnap.ShouldShowReticle);
        Assert.InRange(earlySnap.AimModeBlend, 0.05f, 0.95f);

        MonocleSnapshot settledSnap = earlySnap;
        for (int i = 0; i < 45; i++)
        {
            settledSnap = ctrl.Step(dt, KeyMoveState.Empty);
        }

        Assert.True(settledSnap.IsAimModeHeld);
        Assert.True(settledSnap.ShouldShowReticle);
        Assert.True(settledSnap.AimModeBlend > 0.99f, $"Expected AimModeBlend ~1.0, got {settledSnap.AimModeBlend:F4}");

        Pose activeRoot = activeHand == HandSide.Left ? settledSnap.LeftHandPose : settledSnap.RightHandPose;
        Pose tipPose = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(activeRoot, activeHand);
        Quaternion invHmd = Quaternion.Conjugate(Quaternion.Normalize(settledSnap.HmdPose.Rotation));
        Vector3 localTip = Vector3.Transform(tipPose.Position - settledSnap.HmdPose.Position, invHmd);

        Vector3 expectedAimAnchor = MonocleInputController.GetAimHandLocalOffset(IpdMeters);
        Assert.InRange(localTip.X, expectedAimAnchor.X - 0.005f, expectedAimAnchor.X + 0.005f);
        Assert.InRange(localTip.Y, expectedAimAnchor.Y - 0.005f, expectedAimAnchor.Y + 0.005f);
        Assert.InRange(localTip.Z, expectedAimAnchor.Z - 0.005f, expectedAimAnchor.Z + 0.005f);

        // Tip ray fires directly along center gaze (HMD forward) via -37.4 deg /pose/tip
        float initialDot = Vector3.Dot(Vector3.Normalize(tipPose.Forward), Vector3.Normalize(settledSnap.HmdPose.Forward));
        Assert.True(initialDot > 0.99999f, $"Expected center-gaze tip alignment, got dot={initialDot:F6}");

        // Mouse movement while aiming continues 1:1 HMD look (never locks HMD)
        ctrl.ApplyMouseDelta(deltaX: 100f, deltaY: -80f, altHeld: false);
        Assert.Equal(-18f - 100f * ctrl.Options.MouseLookDegreesPerPixel, ctrl.YawDegrees, precision: 3);
        Assert.Equal(6f + 80f * ctrl.Options.MouseLookDegreesPerPixel, ctrl.PitchDegrees, precision: 3);

        // Release LeftAlt: hides reticle immediately and smoothly returns hand to default FPS corner
        ctrl.SetAimModeHeld(false);
        MonocleSnapshot releaseEarly = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.False(releaseEarly.IsAimModeHeld);
        Assert.False(releaseEarly.ShouldShowReticle);
        Assert.InRange(releaseEarly.AimModeBlend, 0.05f, 0.95f);

        MonocleSnapshot restoredSnap = releaseEarly;
        for (int i = 0; i < 45; i++)
        {
            restoredSnap = ctrl.Step(dt, KeyMoveState.Empty);
        }

        Assert.True(restoredSnap.AimModeBlend < 0.01f, $"Expected AimModeBlend ~0.0 after release, got {restoredSnap.AimModeBlend:F4}");
        Pose restoredRoot = activeHand == HandSide.Left ? restoredSnap.LeftHandPose : restoredSnap.RightHandPose;
        Pose restoredTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(restoredRoot, activeHand);
        Quaternion invRestoredHmd = Quaternion.Conjugate(Quaternion.Normalize(restoredSnap.HmdPose.Rotation));
        Vector3 restoredLocal = Vector3.Transform(restoredTip.Position - restoredSnap.HmdPose.Position, invRestoredHmd);
        Vector3 expectedDefaultAnchor = activeHand == HandSide.Left
            ? ctrl.Options.LeftHandFpsOffset
            : ctrl.Options.RightHandFpsOffset;
        Assert.InRange(restoredLocal.X, expectedDefaultAnchor.X - 0.005f, expectedDefaultAnchor.X + 0.005f);
        Assert.InRange(restoredLocal.Y, expectedDefaultAnchor.Y - 0.005f, expectedDefaultAnchor.Y + 0.005f);
        Assert.InRange(restoredLocal.Z, expectedDefaultAnchor.Z - 0.005f, expectedDefaultAnchor.Z + 0.005f);
        Assert.True(Vector3.Dot(Vector3.Normalize(restoredTip.Forward), Vector3.Normalize(restoredSnap.HmdPose.Forward)) > 0.99999f);
    }

    [Fact]
    public void BindingsConfigV14_Has34ConflictFreeDefaultsAndMigratesLegacyConfigsCleanly()
    {
        MonocleBindingsConfig defaults = MonocleBindingsConfig.CreateDefault();
        Assert.Equal(14, MonocleBindingsConfig.CurrentConfigVersion);
        Assert.Equal(14, defaults.ConfigVersion);
        Assert.Equal(34, MonocleBindingsConfig.ActionCatalog.Count);
        Assert.Equal(34, defaults.KeyBindings.Count);
        Assert.False(defaults.Vsync);
        Assert.True(defaults.ShowControllerOverlay);

        var seenTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (MonocleBindingActionDescriptor action in MonocleBindingsConfig.ActionCatalog)
        {
            string actual = defaults.GetBinding(action.Id);
            Assert.Equal(action.DefaultToken, actual);
            Assert.True(seenTokens.Add(actual), $"Duplicate default binding token '{actual}' detected for '{action.Id}'");
        }

        // Legacy v11/v13 config migrates cleanly to v14 defaults while preserving user preferences
        const string legacyV11Json = """
            {
              "configVersion": 11,
              "mouseSensitivityDegreesPerPixel": 0.23,
              "invertY": true,
              "vsync": true,
              "autoStereoFocus": true,
              "keyBindings": {
                "Crouch": "C",
                "Prone": "Z",
                "ActionMenu": "R",
                "Mic": "V",
                "HandPlaneMove": "MouseMiddle",
                "ActiveConfirm": "Space",
                "ActiveCancel": "LeftShift",
                "OffHandConfirm": "Unbound",
                "OffHandCancel": "Escape",
                "SystemMenu": "H"
              }
            }
            """;

        MonocleBindingsConfig migrated = MonocleBindingsConfig.FromJson(legacyV11Json);
        Assert.Equal(14, migrated.ConfigVersion);
        Assert.True(migrated.WasMigratedOnLoad);
        Assert.Equal(0.23f, migrated.MouseSensitivityDegreesPerPixel, precision: 4);
        Assert.True(migrated.InvertY);
        Assert.True(migrated.Vsync);
        Assert.Equal(34, migrated.KeyBindings.Count);
        Assert.False(migrated.KeyBindings.ContainsKey("ToggleHandMode"));
        Assert.False(migrated.KeyBindings.ContainsKey("ActionMenu"));
        Assert.False(migrated.KeyBindings.ContainsKey("Mic"));
        Assert.False(migrated.KeyBindings.ContainsKey("HandPlaneMove"));
        Assert.Equal("R", migrated.GetBinding(MonocleBindingsConfig.ActionMouseStick));
        Assert.Equal("LeftAlt", migrated.GetBinding(MonocleBindingsConfig.ActionAimHold));
        Assert.Equal("G", migrated.GetBinding(MonocleBindingsConfig.ActionAimToggle));
        Assert.Equal("LeftCtrl", migrated.GetBinding(MonocleBindingsConfig.ActionWristRotate));
        Assert.Equal("PageUp", migrated.GetBinding(MonocleBindingsConfig.ActionMoveUp));
        Assert.Equal("PageDown", migrated.GetBinding(MonocleBindingsConfig.ActionMoveDown));
        Assert.Equal("E", migrated.GetBinding(MonocleBindingsConfig.ActionRightSecondaryB));
        Assert.Equal("V", migrated.GetBinding(MonocleBindingsConfig.ActionLeftPrimaryX));
        Assert.Equal("Q", migrated.GetBinding(MonocleBindingsConfig.ActionLeftSecondaryY));
        Assert.Equal("Escape", migrated.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));

        // v14 round-trip does not re-trigger migration and preserves custom bindings
        migrated.SetKeyBinding(MonocleBindingsConfig.ActionAimToggle, "H");
        MonocleBindingsConfig loadedV14 = MonocleBindingsConfig.FromJson(migrated.ToJson());
        Assert.False(loadedV14.WasMigratedOnLoad);
        Assert.Equal("H", loadedV14.GetBinding(MonocleBindingsConfig.ActionAimToggle));
    }

    [Fact]
    public void VerticalHeightZX_RightStickUpDown_FixedHandButtons_AndStickClickWorkCleanly()
    {
        const float dt = 1f / 60f;
        MonocleInputController ctrl = CreateActiveController();
        float initialY = ctrl.GetSnapshot().HmdPose.Position.Y;

        // Z (Down) lowers HMD height continuously
        for (int i = 0; i < 30; i++)
        {
            ctrl.Step(dt, KeyMoveState.Empty with { Down = true });
        }
        float loweredY = ctrl.GetSnapshot().HmdPose.Position.Y;
        Assert.True(loweredY < initialY - 0.4f, $"Expected Z/Down to lower height from {initialY:F2}m, got {loweredY:F2}m");

        // X (Up) raises HMD height continuously
        for (int i = 0; i < 60; i++)
        {
            ctrl.Step(dt, KeyMoveState.Empty with { Up = true });
        }
        float raisedY = ctrl.GetSnapshot().HmdPose.Position.Y;
        Assert.True(raisedY > initialY + 0.4f, $"Expected X/Up to raise height above {initialY:F2}m, got {raisedY:F2}m");

        // Up/Down arrow keys drive Right Joystick Y axis
        MonocleSnapshot upStick = ctrl.Step(dt, KeyMoveState.Empty with { TurnUp = true });
        Assert.True(upStick.RightInput.JoystickY > 0.9f, $"Expected TurnUp to drive Right JoystickY=+1, got {upStick.RightInput.JoystickY:F3}");
        Assert.True(upStick.RightInput.JoystickTouch);

        MonocleSnapshot downStick = ctrl.Step(dt, KeyMoveState.Empty with { TurnDown = true });
        Assert.True(downStick.RightInput.JoystickY < -0.9f, $"Expected TurnDown to drive Right JoystickY=-1, got {downStick.RightInput.JoystickY:F3}");
        Assert.True(downStick.RightInput.JoystickTouch);

        // Fixed Space/Q (Right A/B) & E/Esc (Left X/Y) never swap when Tab switches ActiveHand
        foreach (HandSide activeHand in new[] { HandSide.Right, HandSide.Left })
        {
            ctrl.SetActiveHand(activeHand);

            ctrl.SetHandButton(HandSide.Right, ControllerButton.Primary, true);
            ctrl.SetHandButton(HandSide.Right, ControllerButton.Secondary, true);
            MonocleSnapshot rightBtns = ctrl.Step(dt, KeyMoveState.Empty);
            Assert.True(rightBtns.RightInput.PrimaryClick);
            Assert.True(rightBtns.RightInput.SecondaryClick);
            Assert.False(rightBtns.LeftInput.PrimaryClick);
            Assert.False(rightBtns.LeftInput.SecondaryClick);
            ctrl.SetHandButton(HandSide.Right, ControllerButton.Primary, false);
            ctrl.SetHandButton(HandSide.Right, ControllerButton.Secondary, false);

            ctrl.SetHandButton(HandSide.Left, ControllerButton.Primary, true);
            ctrl.SetHandButton(HandSide.Left, ControllerButton.Secondary, true);
            MonocleSnapshot leftBtns = ctrl.Step(dt, KeyMoveState.Empty);
            Assert.True(leftBtns.LeftInput.PrimaryClick);
            Assert.True(leftBtns.LeftInput.SecondaryClick);
            Assert.False(leftBtns.RightInput.PrimaryClick);
            Assert.False(leftBtns.RightInput.SecondaryClick);
            ctrl.SetHandButton(HandSide.Left, ControllerButton.Primary, false);
            ctrl.SetHandButton(HandSide.Left, ControllerButton.Secondary, false);
        }

        // MMB Stick Click tracks active hand and releases the originally pressed hand across Tab switch
        ctrl.SetActiveHand(HandSide.Right);
        ctrl.SetStickClickHeld(true);
        MonocleSnapshot clickRight = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.True(clickRight.RightInput.JoystickClick);
        Assert.False(clickRight.LeftInput.JoystickClick);

        ctrl.ToggleActiveHand(); // Switch to Left while MMB is still held
        ctrl.SetStickClickHeld(false);
        MonocleSnapshot clickReleased = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.False(clickReleased.RightInput.JoystickClick);
        Assert.False(clickReleased.LeftInput.JoystickClick);
    }

    [Fact]
    public void AltKey_IsPureTriggerTouchAndNeverHijacksMouseLookOrScrollWheel()
    {
        const float dt = 1f / 60f;
        MonocleInputController ctrl = CreateActiveController();
        ctrl.SetActiveHand(HandSide.Right);
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: 0f, pitchDegrees: 0f);

        // 1. Alt drives capacitive TriggerTouch on active hand without pressing TriggerClick
        ctrl.SetTriggerTouchHeld(true);
        MonocleSnapshot touchSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.True(touchSnap.RightInput.TriggerTouch);
        Assert.False(touchSnap.RightInput.TriggerClick);
        Assert.Equal(0f, touchSnap.RightInput.Trigger, precision: 4);
        Assert.False(touchSnap.LeftInput.TriggerTouch);

        // 2. Mouse delta while Alt is held still drives normal FPS HMD look identically (no wrist hijack)
        ctrl.ApplyMouseDelta(deltaX: 50f, deltaY: -25f, altHeld: true);
        Assert.Equal(-50f * ctrl.Options.MouseLookDegreesPerPixel, ctrl.YawDegrees, precision: 4);
        Assert.Equal(25f * ctrl.Options.MouseLookDegreesPerPixel, ctrl.PitchDegrees, precision: 4);

        // 3. Mouse wheel while Alt is held drives joystick scroll only (Pitch and Yaw stay strictly 0)
        ctrl.ApplyMouseWheel(wheelNotches: 2f, ctrlHeld: false, altHeld: true);
        Assert.True(ctrl.GetSnapshot().RightInput.JoystickY > 0.5f);
        Assert.Equal(0f, ctrl.RightHandAttitude.PitchDegrees, precision: 4);
        Assert.Equal(0f, ctrl.RightHandAttitude.YawDegrees, precision: 4);

        // 4. Ctrl + Alt + Wheel adjusts Roll only (Yaw stays strictly 0)
        ctrl.ApplyMouseWheel(wheelNotches: 3f, ctrlHeld: true, altHeld: true);
        Assert.Equal(3f * ctrl.Options.WheelRollStepDegrees, ctrl.RightHandAttitude.RollDegrees, precision: 4);
        Assert.Equal(0f, ctrl.RightHandAttitude.YawDegrees, precision: 4);

        // 5. Releasing Alt after Tab switch cleanly releases the original hand's TriggerTouch
        ctrl.ToggleActiveHand();
        ctrl.SetTriggerTouchHeld(false);
        MonocleSnapshot releasedSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.False(releasedSnap.RightInput.TriggerTouch);
        Assert.False(releasedSnap.LeftInput.TriggerTouch);
    }

    [Fact]
    public void NativeDashboardState_AndGenericReticleVisibility_WorkWithoutThirdPartyIpc()
    {
        const float dt = 1f / 90f;
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen with { IpdMeters = IpdMeters };
        MonocleInputController ctrl = CreateActiveController(cfg);
        ctrl.SetActiveHand(HandSide.Right);
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: 0f, pitchDegrees: 0f);
        ctrl.SetFocusDistance(float.PositiveInfinity);

        // 1. Active VR capture in View Mode: clean reticle-free viewport, parallel ray
        MonocleSnapshot activeSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.False(activeSnap.ShouldShowReticle);
        Assert.False(ctrl.IsDashboardOrHomeActive);

        // 2. Native OpenVR / SHM Dashboard active: parallel ray, reticle still gated by Aim Mode
        ctrl.SetDashboardOrHomeActive(true);
        MonocleSnapshot dashSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.True(ctrl.IsDashboardOrHomeActive);
        Assert.False(dashSnap.ShouldShowReticle);
        Pose tipPose = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(dashSnap.RightHandPose, HandSide.Right);
        Pose leftEye = MonocleProjection.GetEyePose(dashSnap.HmdPose, EyeSide.Left, cfg.IpdMeters);
        float parallelDot = Vector3.Dot(Vector3.Normalize(tipPose.Forward), Vector3.Normalize(leftEye.Forward));
        Assert.True(parallelDot > 0.999999f, $"Expected strict parallel Look Mode ray in Dashboard, got dot={parallelDot:F8}");

        // 3. Aim Mode shows reticle; releasing Aim Mode hides it
        ctrl.SetAimModeHeld(true);
        Assert.True(ctrl.Step(dt, KeyMoveState.Empty).ShouldShowReticle);
        ctrl.SetAimModeHeld(false);
        Assert.False(ctrl.Step(dt, KeyMoveState.Empty).ShouldShowReticle);

        // 4. Pause menu (Esc) hides reticle even if Aim Mode was toggled
        ctrl.SetAimModeToggled(true);
        Assert.True(ctrl.Step(dt, KeyMoveState.Empty).ShouldShowReticle);
        ctrl.SetMode(InteractionMode.Menu);
        Assert.False(ctrl.Step(dt, KeyMoveState.Empty).ShouldShowReticle);

        // 5. Standby (driver disconnected) hides reticle
        ctrl.SetMode(InteractionMode.Fps);
        ctrl.SetDriverConnected(false);
        Assert.False(ctrl.Step(dt, KeyMoveState.Empty).ShouldShowReticle);
    }

    [Fact]
    public void DualState_AimMode_AllButtonsAndScrollWorkAcrossNativeDashboardTransitions()
    {
        const float dt = 1f / 90f;
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen with { IpdMeters = IpdMeters };
        MonocleInputController ctrl = CreateActiveController(cfg);
        ctrl.SetActiveHand(HandSide.Right);
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: 12f, pitchDegrees: -4f);
        ctrl.SetDashboardOrHomeActive(true);

        // Hold LeftAlt in Dashboard: HMD continues 1:1 mouse-look, reticle visible,
        // and LMB Trigger / RMB Grip / F TriggerTouch / MMB StickClick / WASD / Wheel all work normally
        ctrl.SetAimModeHeld(true);
        ctrl.ApplyMouseDelta(deltaX: 140f, deltaY: -80f, altHeld: false);
        ctrl.SetLeftMouseButton(true);
        ctrl.SetRightMouseButton(true);
        ctrl.SetTriggerTouchHeld(true);
        ctrl.SetStickClickHeld(true);
        ctrl.ApplyMouseWheel(wheelNotches: 2f, ctrlHeld: false);

        MonocleSnapshot aimSnap = default;
        for (int i = 0; i < 45; i++)
        {
            aimSnap = ctrl.Step(dt, KeyMoveState.Empty with { Forward = true });
        }

        Assert.True(aimSnap.IsAimModeHeld);
        Assert.True(aimSnap.ShouldShowReticle);
        Assert.True(aimSnap.AimModeBlend > 0.99f);
        Assert.Equal(12f - 140f * ctrl.Options.MouseLookDegreesPerPixel, aimSnap.YawDegrees, precision: 3);
        Assert.Equal(-4f + 80f * ctrl.Options.MouseLookDegreesPerPixel, aimSnap.PitchDegrees, precision: 3);
        Assert.Equal(1f, aimSnap.RightInput.Trigger, precision: 3);
        Assert.Equal(1f, aimSnap.RightInput.Grip, precision: 3);
        Assert.True(aimSnap.RightInput.TriggerTouch);
        Assert.True(aimSnap.RightInput.JoystickClick);
        Assert.True(aimSnap.LeftInput.JoystickY > 0.9f);

        // Wheel scroll while aiming works without moving hand off chin anchor
        ctrl.ApplyMouseWheel(wheelNotches: 1f, ctrlHeld: false);
        MonocleSnapshot wheelSnap = ctrl.GetSnapshot();
        Assert.True(wheelSnap.RightInput.JoystickY > 0.4f);

        // Exit Dashboard while still aiming: center-gaze alignment remains continuous
        ctrl.SetDashboardOrHomeActive(false);
        MonocleSnapshot afterDash = ctrl.Step(dt, KeyMoveState.Empty);
        Pose aimTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(afterDash.RightHandPose, HandSide.Right);
        Assert.True(Vector3.Dot(aimTip.Forward, afterDash.HmdPose.Forward) > 0.99999f);
    }
}
