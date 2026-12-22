using System.Numerics;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleInputControllerTests
{
    private static readonly KeyMoveState NoKeys = KeyMoveState.Empty;

    [Fact]
    public void ToggleMode_FpsAliasRoamAndPointer_PreservesHmdPoseContinuity()
    {
        var ctrl = new MonocleInputController();
        // Disconnected by default: never captures cursor or hides system cursor.
        Assert.False(ctrl.IsDriverConnected);
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.ShouldHideSystemCursor);

        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();
        ctrl.SetHmdPose(new Vector3(1.25f, 1.72f, -0.65f), yawDegrees: 41.5f, pitchDegrees: -12.25f);

        MonocleSnapshot before = ctrl.GetSnapshot();
        Assert.Equal(InteractionMode.Fps, before.Mode);
        Assert.Equal(InteractionMode.Roam, before.Mode);
        Assert.True(before.IsCursorCaptured);

        ctrl.ToggleMode();
        MonocleSnapshot pointerSnap = ctrl.GetSnapshot();
        Assert.Equal(InteractionMode.Pointer, pointerSnap.Mode);
        Assert.True(pointerSnap.IsCursorCaptured);
        Assert.Equal(before.HmdPose.Position, pointerSnap.HmdPose.Position);
        Assert.Equal(before.HmdPose.Rotation, pointerSnap.HmdPose.Rotation);
        Assert.Equal(0.5f, pointerSnap.CursorU, precision: 5);
        Assert.Equal(0.5f, pointerSnap.CursorV, precision: 5);

        // RPC SetPointerNormalized moves cursor while keeping HMD stationary.
        ctrl.SetPointerNormalized(0.75f, 0.30f);
        MonocleSnapshot afterAim = ctrl.GetSnapshot();
        Assert.Equal(before.HmdPose.Rotation, afterAim.HmdPose.Rotation);

        // Toggling back to Fps preserves HMD pose cleanly and recenters reticle.
        ctrl.ToggleMode();
        MonocleSnapshot fpsAgain = ctrl.GetSnapshot();
        Assert.Equal(InteractionMode.Fps, fpsAgain.Mode);
        Assert.True(fpsAgain.IsCursorCaptured);
        Assert.Equal(0.5f, fpsAgain.CursorU, precision: 5);
        Assert.Equal(0.5f, fpsAgain.CursorV, precision: 5);
        Assert.Equal(before.HmdPose.Position, fpsAgain.HmdPose.Position);
        Assert.Equal(before.HmdPose.Rotation, fpsAgain.HmdPose.Rotation);
    }

    [Fact]
    public void FpsMode_LocomotionAndAltHandFineTuneWorkIndependently()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();
        MonocleSnapshot initial = ctrl.GetSnapshot();

        // By default WASD drives Left Controller Joystick (standard VR locomotion) while Up raises playspace height.
        var moveForwardUp = new KeyMoveState(true, false, false, false, true, false, false, false, false);
        MonocleSnapshot moved = ctrl.Step(0.25f, moveForwardUp);
        Assert.True(moved.LeftInput.JoystickY > 0.9f);
        Assert.True(moved.HmdPose.Position.Y > initial.HmdPose.Position.Y + 0.2f);

        // Enabling DirectRoomLocomotion switches WASD to direct room-space translation.
        ctrl.SetDirectRoomLocomotion(true);
        MonocleSnapshot roomMoved = ctrl.Step(0.25f, moveForwardUp);
        Assert.True(roomMoved.HmdPose.Position.Z < initial.HmdPose.Position.Z - 0.3f);

        // v0.9.0: Alt is decoupled as pure Trigger Touch and no longer hijacks mouse look into wrist fine-tune.
        Quaternion hmdBeforeAlt = roomMoved.HmdPose.Rotation;
        Quaternion handBeforeAlt = roomMoved.RightHandPose.Rotation;
        ctrl.ApplyMouseDelta(50f, -30f, altHeld: true);
        MonocleSnapshot afterAlt = ctrl.GetSnapshot();

        Assert.NotEqual(hmdBeforeAlt, afterAlt.HmdPose.Rotation);
        Assert.NotEqual(handBeforeAlt, afterAlt.RightHandPose.Rotation);
    }

    [Fact]
    public void DualHands_SimultaneousIndependentInputsNeverZeroOffHand()
    {
        var ctrl = new MonocleInputController();

        ctrl.SetHandTrigger(HandSide.Left, 0.8f);
        ctrl.SetHandGrip(HandSide.Left, 0.6f);
        ctrl.SetHandJoystick(HandSide.Left, -0.4f, 0.7f);
        ctrl.SetHandButton(HandSide.Left, ControllerButton.Primary, true);
        ctrl.SetHandButton(HandSide.Left, ControllerButton.Menu, true);

        ctrl.SetHandTrigger(HandSide.Right, 0.95f);
        ctrl.SetHandGrip(HandSide.Right, 0.35f);
        ctrl.SetHandJoystick(HandSide.Right, 0.5f, -0.25f);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.Secondary, true);
        ctrl.SetHandFingerCurls(HandSide.Right, new FingerCurls(0.2f, 0.4f, 0.6f, 0.8f, 1.0f, Explicit: true));

        // Switching active hand must NOT clear either hand's state
        ctrl.ToggleActiveHand();
        MonocleSnapshot snap = ctrl.GetSnapshot();

        Assert.Equal(0.8f, snap.LeftInput.Trigger, precision: 4);
        Assert.Equal(0.6f, snap.LeftInput.Grip, precision: 4);
        Assert.Equal(-0.4f, snap.LeftInput.JoystickX, precision: 4);
        Assert.Equal(0.7f, snap.LeftInput.JoystickY, precision: 4);
        Assert.True(snap.LeftInput.PrimaryClick);
        Assert.True(snap.LeftInput.MenuClick);

        Assert.Equal(0.95f, snap.RightInput.Trigger, precision: 4);
        Assert.Equal(0.35f, snap.RightInput.Grip, precision: 4);
        Assert.Equal(0.5f, snap.RightInput.JoystickX, precision: 4);
        Assert.Equal(-0.25f, snap.RightInput.JoystickY, precision: 4);
        Assert.True(snap.RightInput.SecondaryClick);
        Assert.True(snap.RightInput.FingerCurls.Explicit);
        Assert.Equal(0.8f, snap.RightInput.FingerCurls.Ring, precision: 4);
    }

    [Fact]
    public void GamepadState_RadialDeadzoneStickModesLookAndDualHandMappingWork()
    {
        // Radial deadzone suppresses sub-threshold noise and smoothly remaps outer range
        Assert.Equal(Vector2.Zero, MonocleInputController.ApplyRadialDeadzone(0.08f, 0.08f, 0.12f));
        Vector2 remapped = MonocleInputController.ApplyRadialDeadzone(0.56f, 0f, 0.12f);
        Assert.Equal(0.5f, remapped.X, precision: 4);
        Assert.Equal(0f, remapped.Y, precision: 4);

        var bindings = new MonocleBindingsConfig { GamepadDeadzone = 0.12f, InvertY = true };
        var ctrl = new MonocleInputController(bindings: bindings);
        MonocleSnapshot start = ctrl.GetSnapshot();

        // Left stick locomotion + right stick look + dual triggers/shoulders/ABXY/Guide
        var pad = new GamepadState(
            Connected: true,
            LeftStickX: 0f,
            LeftStickY: 1.0f,
            RightStickX: 0.5f,
            RightStickY: 0.5f,
            LeftTrigger: 0.7f,
            RightTrigger: 0.95f,
            Buttons: GamepadButtons.West | GamepadButtons.South | GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder | GamepadButtons.Guide);

        MonocleSnapshot stepped = ctrl.Step(0.2f, NoKeys, pad);
        Assert.True(stepped.HmdPose.Position.Z < start.HmdPose.Position.Z - 0.25f);
        Assert.True(stepped.YawDegrees < -5f);
        Assert.True(stepped.PitchDegrees < -5f); // InvertY = true flips positive stick Y to look down
        Assert.Equal(0.7f, stepped.LeftInput.Trigger, precision: 4);
        Assert.Equal(1.0f, stepped.LeftInput.Grip, precision: 4);
        Assert.True(stepped.LeftInput.PrimaryClick); // West -> Left Primary (X)
        Assert.Equal(0.95f, stepped.RightInput.Trigger, precision: 4);
        Assert.Equal(1.0f, stepped.RightInput.Grip, precision: 4);
        Assert.True(stepped.RightInput.PrimaryClick); // South -> Right Primary (A)
        Assert.True(stepped.LeftInput.SystemClick); // Guide rising edge triggers left-hand system pulse (Oculus Touch standard)

        // Switch left stick to VR joystick mode: locomotion stops, Left VR joystick receives input
        ctrl.SetGamepadLeftStickAsVrJoystick(true);
        Vector3 posBeforeStick = ctrl.GetSnapshot().HmdPose.Position;
        MonocleSnapshot vrStickSnap = ctrl.Step(0.1f, NoKeys, pad with { RightStickX = 0f, RightStickY = 0f, LeftStickX = -0.6f, LeftStickY = 0.8f });
        Assert.Equal(posBeforeStick, vrStickSnap.HmdPose.Position);
        Assert.True(vrStickSnap.LeftInput.JoystickX < -0.4f);
        Assert.True(vrStickSnap.LeftInput.JoystickY > 0.6f);
    }

    [Fact]
    public void TargetFirstInverseSolver_ZeroParallaxAcrossAllDepthsAndCorners()
    {
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen;
        var ctrl = new MonocleInputController(cfg);
        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();
        ctrl.SetHmdPose(new Vector3(0.4f, 1.65f, -0.3f), yawDegrees: 28f, pitchDegrees: -11f);

        float[] focusDepths = [0.6f, 1.5f, 2.5f, 5.5f];
        (float U, float V)[] points =
        [
            (0.50f, 0.50f),
            (0.05f, 0.08f),
            (0.95f, 0.92f),
            (0.18f, 0.82f),
        ];

        foreach (HandSide hand in new[] { HandSide.Right, HandSide.Left })
        {
            ctrl.SetActiveHand(hand);
            ctrl.SetMode(InteractionMode.Pointer);
            foreach (float depth in focusDepths)
            {
                ctrl.SetFocusDistance(depth);
                foreach ((float u, float v) in points)
                {
                    ctrl.SetPointerNormalized(u, v);

                    MonocleSnapshot snap = ctrl.GetSnapshot();
                    Pose handRoot = hand == HandSide.Right ? snap.RightHandPose : snap.LeftHandPose;

                    // Free Pointer / RPC aim: -37.4° /pose/tip laser intersects unprojected targetPoint within < 1e-4m and < 0.01px
                    Pose aim = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(handRoot, hand);
                    Ray3D eyeRay = MonocleProjection.UnprojectNormalizedToWorldRay(u, v, snap.HmdPose, cfg, EyeSide.Left);
                    Vector3 targetPoint = eyeRay.PointAt(depth);
                    float rayLen = Vector3.Distance(aim.Position, targetPoint);
                    Vector3 laserPoint = aim.Position + aim.Forward * rayLen;
                    Assert.True(Vector3.Distance(laserPoint, targetPoint) < 1e-4f, $"Hand={hand} UV=({u},{v}) Depth={depth}m target miss");

                    ProjectedPoint proj = MonocleProjection.ProjectWorldToNormalized(laserPoint, snap.HmdPose, cfg, EyeSide.Left);
                    Assert.True(proj.IsInFront);
                    float errPxX = MathF.Abs(proj.U - u) * cfg.RenderWidth;
                    float errPxY = MathF.Abs(proj.V - v) * cfg.RenderHeight;
                    Assert.True(errPxX < 0.01f, $"Hand={hand} UV=({u},{v}) Depth={depth}m errPxX={errPxX}");
                    Assert.True(errPxY < 0.01f, $"Hand={hand} UV=({u},{v}) Depth={depth}m errPxY={errPxY}");
                }
            }
            ctrl.SetMode(InteractionMode.Fps);
        }
    }

    [Fact]
    public void Step_ComputesSmoothedLinearAndAngularVelocitiesAutomatically()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();
        ctrl.SetDirectRoomLocomotion(true);
        // Prime velocity history
        _ = ctrl.Step(0.016f, NoKeys);

        var moveForward = new KeyMoveState(true, false, false, false, false, false, false, false, false);
        MonocleSnapshot moving = default;
        for (int i = 0; i < 15; i++)
        {
            ctrl.ApplyMouseDelta(-10f, 0f, altHeld: false);
            moving = ctrl.Step(0.016f, moveForward);
        }

        Assert.True(moving.HmdPose.LinearVelocity.Length() > 1.0f);
        Assert.True(MathF.Abs(moving.HmdPose.AngularVelocity.Y) > 0.5f);
        Assert.True(moving.RightHandPose.LinearVelocity.Length() > 0.5f);

        // Stationary steps smoothly decay velocity toward zero
        MonocleSnapshot stopped = moving;
        for (int i = 0; i < 40; i++)
        {
            stopped = ctrl.Step(0.016f, NoKeys);
        }
        Assert.True(stopped.HmdPose.LinearVelocity.Length() < 0.05f);
        Assert.True(stopped.HmdPose.AngularVelocity.Length() < 0.05f);
    }

    [Fact]
    public void SetWindowFocusedFalse_ClearsMovementCaptureAndHeldButtonsImmediately()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetHandTrigger(HandSide.Left, 1f);
        ctrl.SetHandGrip(HandSide.Right, 1f);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.Primary, true);
        ctrl.SetAimModeHeld(true);
        ctrl.SetGamepadState(new GamepadState(Connected: true, LeftTrigger: 0.9f, RightTrigger: 0.8f));

        ctrl.SetWindowFocused(false);
        MonocleSnapshot lost = ctrl.GetSnapshot();

        Assert.False(lost.WindowFocused);
        Assert.False(lost.IsCursorCaptured);
        Assert.False(lost.IsAimModeHeld);
        Assert.Equal(0f, lost.LeftInput.Trigger);
        Assert.Equal(0f, lost.RightInput.Grip);
        Assert.False(lost.RightInput.PrimaryClick);

        // Locomotion keys ignored while unfocused
        Vector3 posBefore = lost.HmdPose.Position;
        MonocleSnapshot afterStep = ctrl.Step(0.1f, new KeyMoveState(true, false, false, false, false, false, true, false, false));
        Assert.Equal(posBefore, afterStep.HmdPose.Position);
    }

    [Fact]
    public void MouseWheel_DrivesJoystickScrollImpulseWithoutMovingHandDepth()
    {
        var ctrl = new MonocleInputController();
        MonocleSnapshot before = ctrl.Step(1f / 90f, NoKeys);
        Pose beforeTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(before.RightHandPose, HandSide.Right);

        ctrl.ApplyMouseWheel(2f, ctrlHeld: false);
        MonocleSnapshot afterUp = ctrl.GetSnapshot();
        Pose afterUpTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(afterUp.RightHandPose, HandSide.Right);

        Assert.True(afterUp.RightInput.JoystickY > 0.5f, $"Expected positive wheel joystick scroll, got {afterUp.RightInput.JoystickY:F3}");
        Assert.True(Vector3.Distance(beforeTip.Position, afterUpTip.Position) < 1e-5f, "Wheel must never shift hand position or depth");

        ctrl.ApplyMouseWheel(-100f, ctrlHeld: false);
        MonocleSnapshot afterDown = ctrl.GetSnapshot();
        Pose afterDownTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(afterDown.RightHandPose, HandSide.Right);
        Assert.Equal(-1f, afterDown.RightInput.JoystickY, precision: 3);
        Assert.True(Vector3.Distance(beforeTip.Position, afterDownTip.Position) < 1e-5f, "Extreme wheel scroll must never push hand out of frustum");

        // Spring-back decay returns wheel joystick to 0
        MonocleSnapshot decayed = afterDown;
        for (int i = 0; i < 90; i++)
        {
            decayed = ctrl.Step(1f / 60f, NoKeys);
        }
        Assert.Equal(0f, decayed.RightInput.JoystickY, precision: 3);
    }

    [Fact]
    public void CtrlWheel_AdjustsActiveHandRollWithinBounds()
    {
        var ctrl = new MonocleInputController();
        Assert.Equal(0f, ctrl.RightHandAttitude.RollDegrees, precision: 3);

        ctrl.ApplyMouseWheel(2f, ctrlHeld: true);
        Assert.True(ctrl.RightHandAttitude.RollDegrees > 0f);

        ctrl.ApplyMouseWheel(-100f, ctrlHeld: true);
        Assert.Equal(-180f, ctrl.RightHandAttitude.RollDegrees, precision: 3);

        ctrl.ApplyMouseWheel(100f, ctrlHeld: true);
        Assert.Equal(180f, ctrl.RightHandAttitude.RollDegrees, precision: 3);
    }

    [Fact]
    public void SystemMenuPulse_ActivatesAndAutoReleasesAfterDuration()
    {
        var ctrl = new MonocleInputController();
        Assert.False(ctrl.GetSnapshot().LeftInput.SystemClick);

        ctrl.TriggerSystemMenuPulse(0.12f);
        Assert.True(ctrl.GetSnapshot().LeftInput.SystemClick);

        MonocleSnapshot mid = ctrl.Step(0.05f, NoKeys);
        Assert.True(mid.LeftInput.SystemClick);
        Assert.True(mid.SystemPulseRemainingSeconds > 0f);

        MonocleSnapshot done = ctrl.Step(0.10f, NoKeys);
        Assert.False(done.LeftInput.SystemClick);
        Assert.Equal(0f, done.SystemPulseRemainingSeconds);
    }

    [Fact]
    public void MonocleBindingsConfig_JsonFileRoundTripsCleanly()
    {
        string path = Path.Combine(Path.GetTempPath(), $"monocle-bindings-{Guid.NewGuid():N}.json");
        try
        {
            var cfg = MonocleBindingsConfig.CreateDefault();
            cfg.MouseSensitivityDegreesPerPixel = 0.22f;
            cfg.GamepadDeadzone = 0.15f;
            cfg.InvertY = true;
            cfg.KeyBindings[MonocleBindingsConfig.ActionToggleHandSway] = "F6";
            cfg.SaveToFile(path);

            MonocleBindingsConfig loaded = MonocleBindingsConfig.LoadFromFile(path);
            Assert.Equal(0.22f, loaded.MouseSensitivityDegreesPerPixel, precision: 4);
            Assert.Equal(0.15f, loaded.GamepadDeadzone, precision: 4);
            Assert.True(loaded.InvertY);
            Assert.Equal("F6", loaded.KeyBindings[MonocleBindingsConfig.ActionToggleHandSway]);
            Assert.Equal("W", loaded.KeyBindings["MoveForward"]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
