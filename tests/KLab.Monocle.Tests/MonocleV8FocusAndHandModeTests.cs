using System.Numerics;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV8FocusAndHandModeTests
{
    private const float IpdMeters = 0.064f;

    private static MonocleInputController CreateActiveController(DisplayConfig? config = null)
    {
        var ctrl = new MonocleInputController(config ?? DisplayConfig.DefaultWidescreen);
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        return ctrl;
    }

    [Fact]
    public void AimModeBlend_SmoothlyConvergesToChinAnchorAndReturnsCleanly()
    {
        const float dt = 1f / 90f;
        MonocleInputController ctrl = CreateActiveController();

        ctrl.SetAimModeHeld(true);
        MonocleSnapshot early = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.InRange(early.AimModeBlend, 0.05f, 0.95f);

        MonocleSnapshot settled = early;
        for (int i = 0; i < 45; i++)
        {
            settled = ctrl.Step(dt, KeyMoveState.Empty);
        }
        Assert.True(settled.AimModeBlend > 0.99f);

        ctrl.SetAimModeHeld(false);
        MonocleSnapshot returned = ctrl.Step(dt, KeyMoveState.Empty);
        for (int i = 0; i < 45; i++)
        {
            returned = ctrl.Step(dt, KeyMoveState.Empty);
        }
        Assert.True(returned.AimModeBlend < 0.01f);
    }

    [Fact]
    public void LookMode_MouseHeadTurnHasZeroLagInHmdLocalSpace()
    {
        const float dt = 1f / 90f;
        MonocleInputController ctrl = CreateActiveController();
        MonocleSnapshot before = ctrl.Step(dt, KeyMoveState.Empty);

        Pose tipBefore = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(before.RightHandPose, HandSide.Right);
        Quaternion localTipBefore = Quaternion.Normalize(Quaternion.Conjugate(before.HmdPose.Rotation) * tipBefore.Rotation);

        // Instantaneous large head turn via mouse delta
        ctrl.ApplyMouseDelta(deltaX: 150f, deltaY: -60f, altHeld: false);
        MonocleSnapshot after = ctrl.Step(dt, KeyMoveState.Empty);

        Assert.True(MathF.Abs(after.YawDegrees - before.YawDegrees) > 15f);
        Pose tipAfter = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(after.RightHandPose, HandSide.Right);
        Quaternion localTipAfter = Quaternion.Normalize(Quaternion.Conjugate(after.HmdPose.Rotation) * tipAfter.Rotation);

        // HMD-local tip rotation must be unchanged => world tip rotation tracked head turn with 0.0ms lag
        float dot = MathF.Abs(Quaternion.Dot(localTipBefore, localTipAfter));
        Assert.True(dot > 0.99999f, $"Expected 0.0ms head-turn lag in HMD-local space, got quat dot={dot:F6}");
    }

    [Fact]
    public void DualState_AimMode_NeverLocksHmd_ShowsReticle_AndTransitionsSmoothlyOnTab()
    {
        const float dt = 1f / 90f;
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen with { IpdMeters = IpdMeters };
        MonocleInputController ctrl = CreateActiveController(cfg);
        ctrl.SetHmdPose(new Vector3(0.1f, 1.65f, -0.2f), yawDegrees: 22f, pitchDegrees: -8f);

        MonocleSnapshot defaultSnap = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.False(defaultSnap.IsAimModeActive);
        Assert.False(defaultSnap.ShouldShowReticle);

        // Hold LeftAlt (Aim Mode): reticle shows, HMD continues 1:1 mouse-look
        ctrl.SetAimModeHeld(true);
        ctrl.ApplyMouseDelta(deltaX: 100f, deltaY: -50f, altHeld: false);
        Assert.Equal(22f - 100f * ctrl.Options.MouseLookDegreesPerPixel, ctrl.YawDegrees, precision: 3);
        Assert.Equal(-8f + 50f * ctrl.Options.MouseLookDegreesPerPixel, ctrl.PitchDegrees, precision: 3);

        // Settle blend and verify exact -37.4 deg /pose/tip world direction matches HMD forward
        MonocleSnapshot aimedSnap = default;
        for (int i = 0; i < 45; i++)
        {
            aimedSnap = ctrl.Step(dt, KeyMoveState.Empty with { Forward = true, TurnRight = true });
        }

        Assert.True(aimedSnap.ShouldShowReticle);
        Assert.True(aimedSnap.LeftInput.JoystickY > 0.9f);
        Assert.True(aimedSnap.RightInput.JoystickX > 0.9f);

        Pose aimedTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(aimedSnap.RightHandPose, HandSide.Right);
        Assert.True(Vector3.Dot(aimedTip.Forward, aimedSnap.HmdPose.Forward) > 0.99999f);

        // Tab while aiming: old active hand (Right) smoothly returns to default anchor,
        // new active hand (Left) smoothly rises to chin anchor
        Assert.Equal(HandSide.Left, ctrl.ToggleActiveHand());
        MonocleSnapshot midTab = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.InRange(ctrl.LeftAimModeBlend, 0.05f, 0.95f);
        Assert.InRange(ctrl.RightAimModeBlend, 0.05f, 0.95f);

        MonocleSnapshot settledTab = midTab;
        for (int i = 0; i < 45; i++)
        {
            settledTab = ctrl.Step(dt, KeyMoveState.Empty);
        }
        Assert.True(ctrl.LeftAimModeBlend > 0.99f);
        Assert.True(ctrl.RightAimModeBlend < 0.01f);

        // Release Aim Mode: reticle hides and both hands return to default frustum anchors
        ctrl.SetAimModeHeld(false);
        MonocleSnapshot settledRelease = default;
        for (int i = 0; i < 45; i++)
        {
            settledRelease = ctrl.Step(dt, KeyMoveState.Empty);
        }
        Assert.False(settledRelease.ShouldShowReticle);
        Assert.Equal(0f, ctrl.LeftAimModeBlend, precision: 3);
        Assert.Equal(0f, ctrl.RightAimModeBlend, precision: 3);
    }

    [Fact]
    public void BindingsV7ToV14Migration_MigratesToStandardizedV14AndPersistsFocusSmoothing()
    {
        const string v7Json = """
            {
              "configVersion": 7,
              "mouseSensitivityDegreesPerPixel": 0.18,
              "keyBindings": {
                "MoveForward": "W",
                "MoveBack": "S",
                "TurnLeft": "Q",
                "TurnRight": "E",
                "ToggleActiveHand": "Tab"
              }
            }
            """;

        MonocleBindingsConfig migrated = MonocleBindingsConfig.FromJson(v7Json);
        Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, migrated.ConfigVersion);
        Assert.True(migrated.WasMigratedOnLoad);
        Assert.False(migrated.KeyBindings.ContainsKey("ToggleHandMode"));
        Assert.Equal("Up", migrated.GetBinding(MonocleBindingsConfig.ActionTurnUp));
        Assert.Equal("Down", migrated.GetBinding(MonocleBindingsConfig.ActionTurnDown));
        Assert.Equal("Left", migrated.GetBinding(MonocleBindingsConfig.ActionTurnLeft));
        Assert.Equal("Right", migrated.GetBinding(MonocleBindingsConfig.ActionTurnRight));
        Assert.Equal("R", migrated.GetBinding(MonocleBindingsConfig.ActionMouseStick));
        Assert.Equal("LeftAlt", migrated.GetBinding(MonocleBindingsConfig.ActionAimHold));
        Assert.Equal("G", migrated.GetBinding(MonocleBindingsConfig.ActionAimToggle));
        Assert.Equal(0.18f, migrated.MouseSensitivityDegreesPerPixel, 4);
        Assert.True(migrated.FocusSmoothing);

        // FocusSmoothing & custom v14 bindings persist across JSON round-trip
        migrated.FocusSmoothing = false;
        migrated.SetKeyBinding(MonocleBindingsConfig.ActionTurnLeft, "J");
        migrated.SetKeyBinding(MonocleBindingsConfig.ActionTurnRight, "K");
        MonocleBindingsConfig roundTripped = MonocleBindingsConfig.FromJson(migrated.ToJson());
        Assert.False(roundTripped.FocusSmoothing);
        Assert.False(roundTripped.WasMigratedOnLoad);
        Assert.Equal("J", roundTripped.GetBinding(MonocleBindingsConfig.ActionTurnLeft));
        Assert.Equal("K", roundTripped.GetBinding(MonocleBindingsConfig.ActionTurnRight));
    }
}
