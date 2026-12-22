using System.Numerics;
using System.Text.Json;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV6FpsAndStandbyTests
{
    [Fact]
    public void BindingsV5ToV7Migration_ResetsShowHudAndFixesLowSensitivityOnly()
    {
        const string lowSensV5Json = """
            {
              "configVersion": 5,
              "mouseSensitivityDegreesPerPixel": 0.03,
              "showHud": true
            }
            """;

        MonocleBindingsConfig migratedLow = MonocleBindingsConfig.FromJson(lowSensV5Json);
        Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, migratedLow.ConfigVersion);
        Assert.True(migratedLow.WasMigratedOnLoad);
        Assert.Equal(0.14f, migratedLow.MouseSensitivityDegreesPerPixel, precision: 3);

        const string normalSensV5Json = """
            {
              "configVersion": 5,
              "mouseSensitivityDegreesPerPixel": 0.22,
              "showHud": true
            }
            """;

        MonocleBindingsConfig migratedNormal = MonocleBindingsConfig.FromJson(normalSensV5Json);
        Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, migratedNormal.ConfigVersion);
        Assert.Equal(0.22f, migratedNormal.MouseSensitivityDegreesPerPixel, precision: 3);
    }

    [Fact]
    public void DashboardActiveInFpsMode_KeepsFpsMouseLookAndDoesNotForceFreePointer()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        ctrl.SetDashboardOrHomeActive(true);

        Assert.True(ctrl.IsDashboardOrHomeActive);
        Assert.False(ctrl.IsAimModeActive);

        float initialYaw = ctrl.YawDegrees;
        float initialPitch = ctrl.PitchDegrees;

        ctrl.ApplyMouseDelta(deltaX: 100f, deltaY: -50f, altHeld: false);
        Assert.NotEqual(initialYaw, ctrl.YawDegrees);
        Assert.NotEqual(initialPitch, ctrl.PitchDegrees);

        // Holding Aim Mode activates center reticle while continuing 1:1 HMD mouse-look
        ctrl.SetAimModeHeld(true);
        Assert.True(ctrl.IsAimModeActive);
        float yawBeforeAim = ctrl.YawDegrees;
        ctrl.ApplyMouseDelta(deltaX: 40f, deltaY: 0f, altHeld: false);
        Assert.NotEqual(yawBeforeAim, ctrl.YawDegrees);
        ctrl.SetAimModeHeld(false);
        Assert.False(ctrl.IsAimModeActive);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FpsMode_ActiveHandAimsFromBottomCornerParallelAtInfinity(bool dashboardOrHome)
    {
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen;
        var ctrl = new MonocleInputController(cfg);
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        ctrl.SetHmdPose(new Vector3(0.1f, 1.65f, -0.2f), yawDegrees: 24f, pitchDegrees: -8f);
        ctrl.SetDashboardOrHomeActive(dashboardOrHome);

        Assert.False(ctrl.IsAimModeActive);
        MonocleSnapshot snap = ctrl.Step(1f / 60f, KeyMoveState.Empty);

        HandSide active = ctrl.ActiveHand;
        Pose activeRoot = active == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
        Pose tipPose = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(activeRoot, active);

        // Tip ray is strictly parallel to HMD forward at +Infinity focus
        float dot = Vector3.Dot(tipPose.Forward, snap.HmdPose.Forward);
        Assert.True(dot > 0.99999f, $"Expected parallel ray at infinity, got dot={dot}");

        // Active hand stays in bottom-right corner in HMD local space
        Quaternion invHmd = Quaternion.Conjugate(snap.HmdPose.Rotation);
        Vector3 localTip = Vector3.Transform(tipPose.Position - snap.HmdPose.Position, invHmd);
        Assert.InRange(localTip.X, 0.14f, 0.22f);
        Assert.InRange(localTip.Y, -0.26f, -0.18f);
        Assert.InRange(localTip.Z, -0.42f, -0.34f);
    }
}
