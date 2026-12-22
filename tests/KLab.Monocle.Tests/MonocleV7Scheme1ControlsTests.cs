using System.Numerics;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV7Scheme1ControlsTests
{
    private static MonocleInputController CreateActiveFpsController(DisplayConfig? config = null)
    {
        var ctrl = new MonocleInputController(config ?? DisplayConfig.DefaultWidescreen);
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
    [InlineData(HandSide.Right)]
    [InlineData(HandSide.Left)]
    public void InfinityFocus_ActiveHandStaysInCornerAndTipRayIsStrictlyParallel(HandSide activeHand)
    {
        MonocleInputController ctrl = CreateActiveFpsController();
        ctrl.SetActiveHand(activeHand);
        ctrl.SetHmdPose(new Vector3(0.25f, 1.65f, -0.40f), yawDegrees: 32f, pitchDegrees: -14f, rollDegrees: 4f);
        ctrl.SetFocusDistance(float.PositiveInfinity);

        MonocleSnapshot snap = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        Pose activeRoot = activeHand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
        Pose tipPose = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(activeRoot, activeHand);
        Pose leftEyePose = MonocleProjection.GetEyePose(snap.HmdPose, EyeSide.Left, ctrl.DisplayConfig.IpdMeters);

        float dot = Vector3.Dot(Vector3.Normalize(tipPose.Forward), Vector3.Normalize(leftEyePose.Forward));
        Assert.True(dot > 0.999999f, $"Expected strict parallel tip ray at +Infinity, got dot={dot:F8}");

        Quaternion invHmd = Quaternion.Conjugate(Quaternion.Normalize(snap.HmdPose.Rotation));
        Vector3 localTip = Vector3.Transform(tipPose.Position - snap.HmdPose.Position, invHmd);
        Vector3 expectedAnchor = activeHand == HandSide.Left
            ? ctrl.Options.LeftHandFpsOffset
            : ctrl.Options.RightHandFpsOffset;

        Assert.Equal(expectedAnchor.X, localTip.X, precision: 4);
        Assert.Equal(expectedAnchor.Y, localTip.Y, precision: 4);
        Assert.Equal(expectedAnchor.Z, localTip.Z, precision: 4);
    }

    [Theory]
    [InlineData(0f, 0f, HandSide.Right)]
    [InlineData(25f, -12f, HandSide.Right)]
    [InlineData(-40f, 18f, HandSide.Right)]
    [InlineData(-15f, 10f, HandSide.Left)]
    [InlineData(45f, -20f, HandSide.Left)]
    [InlineData(110f, 5f, HandSide.Left)]
    public void SingleModeDefault_BothHandsStaySymmetricInsideFrustumAndParallelToHmd(
        float yawDegrees,
        float pitchDegrees,
        HandSide activeHand)
    {
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen with { IpdMeters = 0.064f };
        MonocleInputController ctrl = CreateActiveFpsController(cfg);
        ctrl.SetActiveHand(activeHand);
        ctrl.SetHmdPose(new Vector3(-0.3f, 1.55f, 0.7f), yawDegrees: yawDegrees, pitchDegrees: pitchDegrees);

        MonocleSnapshot snap = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        Quaternion invHmd = Quaternion.Conjugate(Quaternion.Normalize(snap.HmdPose.Rotation));
        FrustumBounds frustum = MonocleProjection.ComputeFrustum(cfg);

        foreach (HandSide side in new[] { HandSide.Left, HandSide.Right })
        {
            Pose root = side == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
            Pose tip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(root, side);
            Vector3 localTip = Vector3.Transform(tip.Position - snap.HmdPose.Position, invHmd);
            Vector3 expected = side == HandSide.Left ? ctrl.Options.LeftHandFpsOffset : ctrl.Options.RightHandFpsOffset;

            Assert.Equal(expected.X, localTip.X, precision: 4);
            Assert.Equal(expected.Y, localTip.Y, precision: 4);
            Assert.Equal(expected.Z, localTip.Z, precision: 4);

            // Strictly inside 100 deg HFOV 16:9 frustum bottom & side edges
            float depth = -localTip.Z;
            float halfHeight = depth * frustum.Bottom;
            float halfWidth = depth * frustum.Right;
            Assert.True(MathF.Abs(localTip.Y) < halfHeight, $"Hand {side} localY={localTip.Y:F3} sank outside frustum halfHeight={halfHeight:F3}");
            Assert.True(MathF.Abs(localTip.X) < halfWidth, $"Hand {side} localX={localTip.X:F3} outside frustum halfWidth={halfWidth:F3}");

            float dot = Vector3.Dot(Vector3.Normalize(tip.Forward), Vector3.Normalize(snap.HmdPose.Forward));
            Assert.True(dot > 0.999999f, $"Expected hand {side} tip parallel to HMD forward, got dot={dot:F8}");
        }
    }

    [Theory]
    [InlineData(HandSide.Right)]
    [InlineData(HandSide.Left)]
    public void MouseLeftAndRight_DriveActiveHandTriggerAndGripWithoutFreePointer(HandSide activeHand)
    {
        MonocleInputController ctrl = CreateActiveFpsController();
        ctrl.SetActiveHand(activeHand);

        ctrl.SetLeftMouseButton(true);
        MonocleSnapshot lmbDown = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        ControllerInputState activeInput = activeHand == HandSide.Left ? lmbDown.LeftInput : lmbDown.RightInput;
        ControllerInputState offInput = activeHand == HandSide.Left ? lmbDown.RightInput : lmbDown.LeftInput;

        Assert.Equal(InteractionMode.Fps, ctrl.Mode);
        Assert.Equal(1f, activeInput.Trigger, precision: 3);
        Assert.True(activeInput.TriggerClick);
        Assert.Equal(0f, offInput.Trigger, precision: 3);

        ctrl.SetLeftMouseButton(false);
        ctrl.SetRightMouseButton(true);
        MonocleSnapshot rmbDown = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        activeInput = activeHand == HandSide.Left ? rmbDown.LeftInput : rmbDown.RightInput;
        offInput = activeHand == HandSide.Left ? rmbDown.RightInput : rmbDown.LeftInput;

        Assert.Equal(InteractionMode.Fps, ctrl.Mode);
        Assert.Equal(0f, activeInput.Trigger, precision: 3);
        Assert.Equal(1f, activeInput.Grip, precision: 3);
        Assert.True(activeInput.GripClick);
        Assert.Equal(0f, offInput.Grip, precision: 3);

        ctrl.SetRightMouseButton(false);
        MonocleSnapshot released = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        activeInput = activeHand == HandSide.Left ? released.LeftInput : released.RightInput;
        Assert.Equal(0f, activeInput.Grip, precision: 3);
    }

    [Fact]
    public void ToggleActiveHand_IsStrictlyZeroJumpForBothHandsAcrossPitchAndYaw()
    {
        MonocleInputController ctrl = CreateActiveFpsController();
        ctrl.SetActiveHand(HandSide.Right);
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: 10f, pitchDegrees: 28f);

        MonocleSnapshot beforeSwitch = ctrl.Step(1f / 60f, KeyMoveState.Empty);

        // Tab -> switch active hand to Left: both hands must be strictly continuous (< 1e-5 m, < 1e-4 deg)
        HandSide newActive = ctrl.ToggleActiveHand();
        Assert.Equal(HandSide.Left, newActive);

        MonocleSnapshot afterSwitch = ctrl.Step(1f / 60f, KeyMoveState.Empty);

        static float AngleDiffDeg(Quaternion a, Quaternion b)
        {
            float d = Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), -1f, 1f);
            return 2f * MathF.Acos(d) * (180f / MathF.PI);
        }

        Assert.True(Vector3.Distance(beforeSwitch.LeftHandPose.Position, afterSwitch.LeftHandPose.Position) < 1e-5f);
        Assert.True(Vector3.Distance(beforeSwitch.RightHandPose.Position, afterSwitch.RightHandPose.Position) < 1e-5f);
        Assert.True(AngleDiffDeg(beforeSwitch.LeftHandPose.Rotation, afterSwitch.LeftHandPose.Rotation) < 1e-4f);
        Assert.True(AngleDiffDeg(beforeSwitch.RightHandPose.Rotation, afterSwitch.RightHandPose.Rotation) < 1e-4f);

        // Pitch HMD down sharply and toggle Tab again: both hands follow full HMD pose and stay zero-jump on Tab
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: 100f, pitchDegrees: -42f);
        MonocleSnapshot beforeSecondSwitch = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        Assert.Equal(HandSide.Right, ctrl.ToggleActiveHand());
        MonocleSnapshot afterSecondSwitch = ctrl.Step(1f / 60f, KeyMoveState.Empty);

        Assert.True(Vector3.Distance(beforeSecondSwitch.LeftHandPose.Position, afterSecondSwitch.LeftHandPose.Position) < 1e-5f);
        Assert.True(Vector3.Distance(beforeSecondSwitch.RightHandPose.Position, afterSecondSwitch.RightHandPose.Position) < 1e-5f);
        Assert.True(AngleDiffDeg(beforeSecondSwitch.LeftHandPose.Rotation, afterSecondSwitch.LeftHandPose.Rotation) < 1e-4f);
        Assert.True(AngleDiffDeg(beforeSecondSwitch.RightHandPose.Rotation, afterSecondSwitch.RightHandPose.Rotation) < 1e-4f);
    }

    [Fact]
    public void WheelScrollAndCtrlRoll_NeverShiftHandDepthAndResetRestoresRoll()
    {
        MonocleInputController ctrl = CreateActiveFpsController();
        MonocleSnapshot baseline = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        Pose baselineTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(baseline.RightHandPose, HandSide.Right);

        // Wheel -> vertical joystick scroll impulse (never changes hand position/depth)
        ctrl.ApplyMouseWheel(wheelNotches: 2f, ctrlHeld: false, altHeld: false);
        MonocleSnapshot scrolled = ctrl.GetSnapshot();
        Pose scrolledTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(scrolled.RightHandPose, HandSide.Right);
        Assert.True(scrolled.RightInput.JoystickY > 0.5f);
        Assert.True(Vector3.Distance(baselineTip.Position, scrolledTip.Position) < 1e-5f);

        // Ctrl + Wheel -> Roll
        ctrl.ApplyMouseWheel(wheelNotches: 3f, ctrlHeld: true, altHeld: false);
        Assert.Equal(3f * ctrl.Options.WheelRollStepDegrees, ctrl.RightHandAttitude.RollDegrees, precision: 4);

        // Alt + Wheel -> Alt is decoupled (Trigger Touch only), behaves like plain Wheel (scroll, Pitch=0)
        ctrl.ApplyMouseWheel(wheelNotches: -2f, ctrlHeld: false, altHeld: true);
        Assert.Equal(0f, ctrl.RightHandAttitude.PitchDegrees, precision: 4);

        // Ctrl + Alt + Wheel -> behaves like Ctrl + Wheel (Roll), Yaw remains 0
        ctrl.ApplyMouseWheel(wheelNotches: 1f, ctrlHeld: true, altHeld: true);
        Assert.Equal(4f * ctrl.Options.WheelRollStepDegrees, ctrl.RightHandAttitude.RollDegrees, precision: 4);
        Assert.Equal(0f, ctrl.RightHandAttitude.YawDegrees, precision: 4);

        // Reset active hand attitude
        ctrl.ResetActiveHandAttitude();
        Assert.Equal(0f, ctrl.RightHandAttitude.RollDegrees, precision: 4);
        Assert.Equal(0f, ctrl.RightHandAttitude.PitchDegrees, precision: 4);
        Assert.Equal(0f, ctrl.RightHandAttitude.YawDegrees, precision: 4);
    }

    [Fact]
    public void HoldWristRotateAndMiddleMouseReset_Rotates3AxesAndResetsCleanly()
    {
        MonocleInputController ctrl = CreateActiveFpsController();
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: 15f, pitchDegrees: -5f);

        ctrl.SetWristRotateHeld(true);
        ctrl.ApplyMouseDelta(deltaX: 80f, deltaY: -60f, altHeld: false);
        ctrl.ApplyMouseWheel(wheelNotches: 2f, ctrlHeld: true);

        // View yaw & pitch remain locked while LeftCtrl is held
        Assert.Equal(15f, ctrl.YawDegrees, precision: 4);
        Assert.Equal(-5f, ctrl.PitchDegrees, precision: 4);
        Assert.NotEqual(0f, ctrl.RightHandAttitude.YawDegrees);
        Assert.NotEqual(0f, ctrl.RightHandAttitude.PitchDegrees);
        Assert.NotEqual(0f, ctrl.RightHandAttitude.RollDegrees);

        // Ctrl + MMB immediately resets wrist attitude without firing JoystickClick
        ctrl.SetStickClickHeld(true);
        MonocleSnapshot resetSnap = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        Assert.False(resetSnap.RightInput.JoystickClick);
        Assert.Equal(0f, ctrl.RightHandAttitude.YawDegrees, precision: 4);
        Assert.Equal(0f, ctrl.RightHandAttitude.PitchDegrees, precision: 4);
        Assert.Equal(0f, ctrl.RightHandAttitude.RollDegrees, precision: 4);
        ctrl.SetStickClickHeld(false);
        ctrl.SetWristRotateHeld(false);
    }

    [Fact]
    public void SymmetricABXYButtons_RemainFixedToHandAcrossTabSwitches()
    {
        MonocleInputController ctrl = CreateActiveFpsController();

        foreach (HandSide activeHand in new[] { HandSide.Right, HandSide.Left })
        {
            ctrl.SetActiveHand(activeHand);

            ctrl.SetHandButton(HandSide.Right, ControllerButton.Primary, true);
            MonocleSnapshot s1 = ctrl.Step(1f / 60f, KeyMoveState.Empty);
            Assert.True(s1.RightInput.PrimaryClick);
            Assert.False(s1.LeftInput.PrimaryClick);
            ctrl.SetHandButton(HandSide.Right, ControllerButton.Primary, false);

            ctrl.SetHandButton(HandSide.Right, ControllerButton.Secondary, true);
            MonocleSnapshot s2 = ctrl.Step(1f / 60f, KeyMoveState.Empty);
            Assert.True(s2.RightInput.SecondaryClick);
            Assert.False(s2.LeftInput.SecondaryClick);
            ctrl.SetHandButton(HandSide.Right, ControllerButton.Secondary, false);

            ctrl.SetHandButton(HandSide.Left, ControllerButton.Primary, true);
            MonocleSnapshot s3 = ctrl.Step(1f / 60f, KeyMoveState.Empty);
            Assert.True(s3.LeftInput.PrimaryClick);
            Assert.False(s3.RightInput.PrimaryClick);
            ctrl.SetHandButton(HandSide.Left, ControllerButton.Primary, false);

            ctrl.SetHandButton(HandSide.Left, ControllerButton.Secondary, true);
            MonocleSnapshot s4 = ctrl.Step(1f / 60f, KeyMoveState.Empty);
            Assert.True(s4.LeftInput.SecondaryClick);
            Assert.False(s4.RightInput.SecondaryClick);
            ctrl.SetHandButton(HandSide.Left, ControllerButton.Secondary, false);
        }
    }
}
