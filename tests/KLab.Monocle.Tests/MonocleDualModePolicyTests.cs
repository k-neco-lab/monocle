using System.Numerics;
using KLab.Monocle.App;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleDualModePolicyTests
{
    [Fact]
    public void ExperienceMode_PreservesV14HookAndCapturePolicies()
    {
        var ctrl = new MonocleInputController(runMode: MonocleRunMode.Experience);
        Assert.Equal(MonocleRunMode.Experience, ctrl.RunMode);
        Assert.True(ctrl.ShouldEnablePhysicalMouseHook);
        Assert.False(ctrl.AllowsUnrestrictedTestControl);

        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();

        Assert.True(ctrl.ShouldUsePhysicalRawMouse);
        Assert.True(ctrl.ShouldConfineSystemCursor);
        Assert.True(ctrl.ShouldHideSystemCursor);

        MonocleSnapshot snap = ctrl.Step(1f / 90f, KeyMoveState.Empty);
        Assert.Equal(MonocleRunMode.Experience, snap.RunMode);
        Assert.True(snap.IsCursorCaptured);
        Assert.True(snap.ShouldHideSystemCursor);
    }

    [Fact]
    public void TestMode_DisablesPhysicalMouseHookAndCursorCapture_WhileAllowingFullControl()
    {
        var ctrl = new MonocleInputController(runMode: MonocleRunMode.Test);
        Assert.Equal(MonocleRunMode.Test, ctrl.RunMode);
        Assert.False(ctrl.ShouldEnablePhysicalMouseHook);
        Assert.True(ctrl.AllowsUnrestrictedTestControl);

        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();

        Assert.False(ctrl.ShouldUsePhysicalRawMouse);
        Assert.False(ctrl.ShouldConfineSystemCursor);
        Assert.False(ctrl.ShouldHideSystemCursor);

        // Full 6DoF HMD pose with quaternion
        Quaternion targetRot = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.4f, -0.2f, 0.1f));
        ctrl.SetHmdPose(new Vector3(1.25f, 1.72f, -0.85f), targetRot);

        // Full 6DoF hand pose override + wrist preset
        ctrl.ApplyTestBenchPreset(HandSide.Left, "watch_check");
        HandAttitudeOffset watchAtt = ctrl.GetHandAttitude(HandSide.Left);
        Assert.NotEqual(0f, watchAtt.RollDegrees);
        Assert.NotEqual(0f, watchAtt.PitchDegrees);

        // All 6 capacitive touches including ThumbRestTouch
        ctrl.SetHandButton(HandSide.Right, ControllerButton.TriggerTouch, true);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.GripTouch, true);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.PrimaryTouch, true);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.SecondaryTouch, true);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.JoystickTouch, true);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.ThumbRestTouch, true);

        MonocleSnapshot snap = ctrl.Step(1f / 90f, KeyMoveState.Empty);
        Assert.Equal(MonocleRunMode.Test, snap.RunMode);
        Assert.False(snap.ShouldHideSystemCursor);
        Assert.True(Vector3.Distance(snap.HmdPose.Position, new Vector3(1.25f, 1.72f, -0.85f)) < 1e-4f);
        Assert.True(MathF.Abs(Quaternion.Dot(snap.HmdPose.Rotation, targetRot)) > 0.9999f);

        Assert.True(snap.RightInput.TriggerTouch);
        Assert.True(snap.RightInput.GripTouch);
        Assert.True(snap.RightInput.PrimaryTouch);
        Assert.True(snap.RightInput.SecondaryTouch);
        Assert.True(snap.RightInput.JoystickTouch);
        Assert.True(snap.RightInput.ThumbRestTouch);

        // Neutral preset cleanly zeroes wrist attitude
        ctrl.ApplyTestBenchPreset(HandSide.Left, "neutral");
        HandAttitudeOffset neutralAtt = ctrl.GetHandAttitude(HandSide.Left);
        Assert.Equal(0f, neutralAtt.YawDegrees);
        Assert.Equal(0f, neutralAtt.PitchDegrees);
        Assert.Equal(0f, neutralAtt.RollDegrees);
    }

    [Fact]
    public void SetRunMode_SwitchesCleanlyBetweenExperienceAndTest()
    {
        var ctrl = new MonocleInputController(runMode: MonocleRunMode.Experience);
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        Assert.True(ctrl.ShouldUsePhysicalRawMouse);

        ctrl.SetRunMode(MonocleRunMode.Test);
        Assert.Equal(MonocleRunMode.Test, ctrl.RunMode);
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.ShouldUsePhysicalRawMouse);
        Assert.False(ctrl.ShouldHideSystemCursor);

        ctrl.SetRunMode(MonocleRunMode.Experience);
        ctrl.CaptureCursor();
        Assert.Equal(MonocleRunMode.Experience, ctrl.RunMode);
        Assert.True(ctrl.ShouldUsePhysicalRawMouse);
        Assert.True(ctrl.ShouldHideSystemCursor);
    }

    [Fact]
    public void CliOptions_DualModeDefaultsAndWindowSizesAreConsistent()
    {
        MonocleCliOptions defaultWindowed = MonocleCliOptions.Parse([]);
        Assert.Equal(MonocleRunMode.Experience, defaultWindowed.Mode);
        Assert.Equal(MonocleCliOptions.DefaultExperienceWindowWidth, defaultWindowed.WindowWidth);
        Assert.Equal(MonocleCliOptions.DefaultExperienceWindowHeight, defaultWindowed.WindowHeight);

        MonocleCliOptions windowedTest = MonocleCliOptions.Parse(["--mode", "test"]);
        Assert.Equal(MonocleRunMode.Test, windowedTest.Mode);
        Assert.False(windowedTest.Headless);
        Assert.Equal(MonocleCliOptions.DefaultTestWindowWidth, windowedTest.WindowWidth);
        Assert.Equal(MonocleCliOptions.DefaultTestWindowHeight, windowedTest.WindowHeight);

        MonocleCliOptions headlessDefault = MonocleCliOptions.Parse(["--headless"]);
        Assert.True(headlessDefault.Headless);
        Assert.Equal(MonocleRunMode.Test, headlessDefault.Mode);

        MonocleCliOptions testCustomSize = MonocleCliOptions.Parse(["--mode", "test", "--width", "1280", "--height", "720"]);
        Assert.Equal(MonocleRunMode.Test, testCustomSize.Mode);
        Assert.Equal(1280, testCustomSize.WindowWidth);
        Assert.Equal(720, testCustomSize.WindowHeight);
    }
}
