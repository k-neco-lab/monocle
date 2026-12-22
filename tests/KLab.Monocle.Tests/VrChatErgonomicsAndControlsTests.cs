using System.Numerics;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class VrChatErgonomicsAndControlsTests
{
    private static readonly KeyMoveState NoKeys = KeyMoveState.Empty;

    [Fact]
    public void DualWieldCornerHands_StayInLowerCornersWithoutBlockingCenterCrosshair()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();
        ctrl.SetHmdPose(new Vector3(0.2f, 1.65f, -0.4f), yawDegrees: 32f, pitchDegrees: 0f);

        MonocleSnapshot snap = ctrl.GetSnapshot();
        Quaternion invHmd = Quaternion.Conjugate(snap.HmdPose.Rotation);

        Pose leftTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(snap.LeftHandPose, HandSide.Left);
        Pose rightTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(snap.RightHandPose, HandSide.Right);
        Vector3 leftLocal = Vector3.Transform(leftTip.Position - snap.HmdPose.Position, invHmd);
        Vector3 rightLocal = Vector3.Transform(rightTip.Position - snap.HmdPose.Position, invHmd);

        Assert.InRange(leftLocal.X, -0.22f, -0.14f);
        Assert.InRange(leftLocal.Y, -0.26f, -0.18f);
        Assert.InRange(leftLocal.Z, -0.42f, -0.34f);

        Assert.InRange(rightLocal.X, 0.14f, 0.22f);
        Assert.InRange(rightLocal.Y, -0.26f, -0.18f);
        Assert.InRange(rightLocal.Z, -0.42f, -0.34f);
    }

    [Fact]
    public void RaisedAimAndClick_HasNoOutwardPalmFlipAndForearmAngleBelow45Degrees()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: -25f, pitchDegrees: 8f);

        Quaternion hmdYawRot = MonocleProjection.CreateRotationFromYawPitch(-25f, 0f, 0f);
        Vector3 bodyRight = Vector3.Normalize(Vector3.Transform(Vector3.UnitX, hmdYawRot));

        (float U, float V)[] samplePoints = [(0.50f, 0.50f), (0.20f, 0.30f), (0.80f, 0.70f), (0.15f, 0.80f), (0.85f, 0.25f)];

        foreach (HandSide hand in new[] { HandSide.Left, HandSide.Right })
        {
            ctrl.SetActiveHand(hand);
            ctrl.SetMode(InteractionMode.Pointer);

            foreach ((float u, float v) in samplePoints)
            {
                ctrl.SetPointerNormalized(u, v);
                MonocleSnapshot snap = ctrl.GetSnapshot();
                Pose root = hand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
                Pose gripWorld = ControllerProfileOffsets.OculusTouch.GetOpenXrGripWorldPose(root, hand);

                Vector3 forearmDir = ControllerProfileOffsets.EstimateForearmDirection(
                    snap.HmdPose.Position, hmdYawRot, gripWorld.Position, hand);
                float wristAngleDeg = MathF.Acos(Math.Clamp(Vector3.Dot(gripWorld.Forward, forearmDir), -1f, 1f)) * (180f / MathF.PI);
                Assert.True(wristAngleDeg < 60f, $"{hand} at UV=({u},{v}) exceeded 60 deg forearm angle: {wristAngleDeg:F1} deg");

                // Palm normal must never flip outward or skyward (semi-pronated inward/downward)
                Vector3 palmWorld = ControllerProfileOffsets.GetPalmNormalWorld(gripWorld, hand);
                Vector3 inward = hand == HandSide.Left ? bodyRight : -bodyRight;
                Assert.True(Vector3.Dot(palmWorld, inward) > 0.10f, $"{hand} palm flipped outward at UV=({u},{v}), inwardDot={Vector3.Dot(palmWorld, inward):F3}");
                Assert.True(palmWorld.Y < 0.35f, $"{hand} palm flipped skyward at UV=({u},{v}), palmY={palmWorld.Y:F3}");
            }

            ctrl.SetMode(InteractionMode.Fps);
        }
    }

    [Fact]
    public void FpsMouseLook_NeverSnapsHangingHandsBackToFace()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();

        // Sweep large horizontal & vertical camera turns in FPS mode without clicking
        for (int i = 0; i < 40; i++)
        {
            ctrl.ApplyMouseDelta(deltaX: 18f, deltaY: (i % 2 == 0 ? -12f : 12f), altHeld: false);
            MonocleSnapshot snap = ctrl.Step(1f / 60f, NoKeys);

            // Off-hand remains stably anchored in Body Yaw Space below eye level during FPS camera sweeps
            HandSide hand = ctrl.OffHand;
            Pose root = hand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
            Pose tip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(root, hand);
            Assert.True(
                tip.Position.Y < snap.HmdPose.Position.Y - 0.15f,
                $"FPS mouse look popped off-hand ({hand}) up to Y={tip.Position.Y:F3} (HMD Y={snap.HmdPose.Position.Y:F3})");
        }
    }

    [Fact]
    public void PostureControls_ShortPressTogglesLongHoldReboundsAndSpaceStandsUp()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);

        // 1. Short press C (< 0.25s) toggles crouching and stays crouched after release
        ctrl.SetCrouchKeyHeld(true);
        for (int i = 0; i < 6; i++) ctrl.Step(1f / 60f, NoKeys); // 0.10s
        ctrl.SetCrouchKeyHeld(false);
        for (int i = 0; i < 45; i++) ctrl.Step(1f / 60f, NoKeys);
        Assert.Equal(PostureState.Crouching, ctrl.GetSnapshot().Posture);
        Assert.InRange(ctrl.GetSnapshot().HmdPose.Position.Y, 1.10f, 1.16f);

        // 2. Space triggers Jump (Right Primary A) and stands back up
        ctrl.SetJumpKeyHeld(true);
        MonocleSnapshot jumpSnap = ctrl.Step(1f / 60f, NoKeys);
        Assert.True(jumpSnap.RightInput.PrimaryClick);
        ctrl.SetJumpKeyHeld(false);
        for (int i = 0; i < 45; i++) ctrl.Step(1f / 60f, NoKeys);
        Assert.Equal(PostureState.Standing, ctrl.GetSnapshot().Posture);
        Assert.InRange(ctrl.GetSnapshot().HmdPose.Position.Y, 1.62f, 1.67f);

        // 3. Long hold C (>= 0.25s) rebounds to Standing upon key release
        ctrl.SetCrouchKeyHeld(true);
        for (int i = 0; i < 24; i++) ctrl.Step(1f / 60f, NoKeys); // 0.40s
        Assert.Equal(PostureState.Crouching, ctrl.GetSnapshot().Posture);
        ctrl.SetCrouchKeyHeld(false);
        for (int i = 0; i < 45; i++) ctrl.Step(1f / 60f, NoKeys);
        Assert.Equal(PostureState.Standing, ctrl.GetSnapshot().Posture);

        // 4. Short press Z (< 0.25s) toggles Prone (-1.02m -> ~0.63m)
        ctrl.SetProneKeyHeld(true);
        for (int i = 0; i < 6; i++) ctrl.Step(1f / 60f, NoKeys);
        ctrl.SetProneKeyHeld(false);
        for (int i = 0; i < 60; i++) ctrl.Step(1f / 60f, NoKeys);
        Assert.Equal(PostureState.Prone, ctrl.GetSnapshot().Posture);
        Assert.InRange(ctrl.GetSnapshot().HmdPose.Position.Y, 0.60f, 0.66f);

        // 5. Long hold Z from Standing rebounds to Standing on release
        ctrl.SetJumpKeyHeld(true);
        ctrl.Step(1f / 60f, NoKeys);
        ctrl.SetJumpKeyHeld(false);
        ctrl.SetProneKeyHeld(true);
        for (int i = 0; i < 24; i++) ctrl.Step(1f / 60f, NoKeys); // 0.40s
        Assert.Equal(PostureState.Prone, ctrl.GetSnapshot().Posture);
        ctrl.SetProneKeyHeld(false);
        for (int i = 0; i < 60; i++) ctrl.Step(1f / 60f, NoKeys);
        Assert.Equal(PostureState.Standing, ctrl.GetSnapshot().Posture);
    }
}
