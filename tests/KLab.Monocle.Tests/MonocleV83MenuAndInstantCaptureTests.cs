using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV83MenuAndInstantCaptureTests
{
    [Fact]
    public void BindingsV9ToV10Migration_DropsToggleHudAndMigratesLeftRightMenuToF1F2()
    {
        const string v9Json = """
            {
              "configVersion": 9,
              "showHud": false,
              "keyBindings": {
                "ToggleHud": "F1",
                "LeftMenu": "N",
                "RightMenu": "M",
                "MoveForward": "W"
              }
            }
            """;

        MonocleBindingsConfig migrated = MonocleBindingsConfig.FromJson(v9Json);
        Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, migrated.ConfigVersion);
        Assert.True(migrated.WasMigratedOnLoad);
        Assert.False(migrated.KeyBindings.ContainsKey("ToggleHud"));
        Assert.Equal("F1", migrated.GetBinding(MonocleBindingsConfig.ActionLeftMenu));
        Assert.Equal("F2", migrated.GetBinding(MonocleBindingsConfig.ActionRightMenu));
        Assert.Equal("W", migrated.GetBinding(MonocleBindingsConfig.ActionMoveForward));

        // Legacy v12 config migrates cleanly to v14 defaults and drops retired ToggleHandMode
        const string v12LegacyJson = """
            {
              "configVersion": 12,
              "keyBindings": {
                "LeftMenu": "F5",
                "RightMenu": "F6",
                "ToggleHandMode": "LeftShift"
              }
            }
            """;

        MonocleBindingsConfig migratedV12 = MonocleBindingsConfig.FromJson(v12LegacyJson);
        Assert.True(migratedV12.WasMigratedOnLoad);
        Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, migratedV12.ConfigVersion);
        Assert.False(migratedV12.KeyBindings.ContainsKey("ToggleHandMode"));
        Assert.Equal("F1", migratedV12.GetBinding(MonocleBindingsConfig.ActionLeftMenu));
        Assert.Equal("F2", migratedV12.GetBinding(MonocleBindingsConfig.ActionRightMenu));

        // Custom v14 bindings are preserved on round-trip without re-triggering migration
        migratedV12.SetKeyBinding(MonocleBindingsConfig.ActionLeftMenu, "F7");
        migratedV12.SetKeyBinding(MonocleBindingsConfig.ActionRightMenu, "F8");
        MonocleBindingsConfig roundTrippedV14 = MonocleBindingsConfig.FromJson(migratedV12.ToJson());
        Assert.False(roundTrippedV14.WasMigratedOnLoad);
        Assert.Equal("F7", roundTrippedV14.GetBinding(MonocleBindingsConfig.ActionLeftMenu));
        Assert.Equal("F8", roundTrippedV14.GetBinding(MonocleBindingsConfig.ActionRightMenu));
    }

    [Fact]
    public void SetDriverConnected_ImmediatelyCapturesCursorWithoutUncapturedMouseFlash()
    {
        var ctrl = new MonocleInputController();
        Assert.False(ctrl.IsDriverConnected);
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.ShouldHideSystemCursor);

        ctrl.SetDriverConnected(true);

        Assert.True(ctrl.IsDriverConnected);
        Assert.True(ctrl.IsCursorCaptured);
        Assert.True(ctrl.ShouldHideSystemCursor);

        MonocleSnapshot snap = ctrl.Step(1f / 90f, KeyMoveState.Empty);
        Assert.True(snap.IsCursorCaptured);
        Assert.True(snap.ShouldHideSystemCursor);

        // Reset keeps cursor captured and driver connected
        ctrl.Reset();
        Assert.True(ctrl.IsCursorCaptured);
        Assert.True(ctrl.ShouldHideSystemCursor);
    }

    [Fact]
    public void BeginLaunchCapture_ImmediatelyHidesCursorBeforeDriverConnectsAndAllowsF9Release()
    {
        var ctrl = new MonocleInputController();
        Assert.False(ctrl.IsDriverConnected);
        Assert.False(ctrl.ShouldHideSystemCursor);

        // Clicking "Launch SteamVR" enters captured/hidden state on the exact click frame.
        ctrl.BeginLaunchCapture();
        Assert.True(ctrl.IsLaunchCapturePending);
        Assert.True(ctrl.ShouldHideSystemCursor);

        // Losing window focus temporarily restores desktop cursor while keeping pending launch flag.
        ctrl.SetWindowFocused(false);
        Assert.False(ctrl.ShouldHideSystemCursor);
        Assert.True(ctrl.IsLaunchCapturePending);

        // Regaining focus resumes hidden capture while SteamVR is still starting.
        ctrl.SetWindowFocused(true);
        Assert.True(ctrl.ShouldHideSystemCursor);

        // Pressing F9 (ReleaseCapture) immediately releases launch capture.
        ctrl.ReleaseCapture();
        Assert.False(ctrl.IsLaunchCapturePending);
        Assert.False(ctrl.ShouldHideSystemCursor);

        // Re-arming launch capture transitions cleanly into driver-connected capture.
        ctrl.BeginLaunchCapture();
        Assert.True(ctrl.ShouldHideSystemCursor);
        ctrl.SetDriverConnected(true);
        Assert.False(ctrl.IsLaunchCapturePending);
        Assert.True(ctrl.IsCursorCaptured);
        Assert.True(ctrl.ShouldHideSystemCursor);
    }

    [Fact]
    public void LeftAndRightMenuButtons_DriveIndependentControllerMasks()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);

        ctrl.SetHandButton(HandSide.Left, ControllerButton.System, true);
        ctrl.SetHandButton(HandSide.Left, ControllerButton.Menu, true);
        MonocleSnapshot leftSnap = ctrl.Step(1f / 90f, KeyMoveState.Empty);
        Assert.True(leftSnap.LeftInput.SystemClick);
        Assert.True(leftSnap.LeftInput.MenuClick);
        Assert.False(leftSnap.RightInput.SystemClick);
        Assert.False(leftSnap.RightInput.MenuClick);

        ctrl.SetHandButton(HandSide.Left, ControllerButton.System, false);
        ctrl.SetHandButton(HandSide.Left, ControllerButton.Menu, false);
        ctrl.SetHandButton(HandSide.Right, ControllerButton.Menu, true);
        MonocleSnapshot rightSnap = ctrl.Step(1f / 90f, KeyMoveState.Empty);
        Assert.False(rightSnap.LeftInput.SystemClick);
        Assert.False(rightSnap.LeftInput.MenuClick);
        Assert.True(rightSnap.RightInput.MenuClick);
    }
}
