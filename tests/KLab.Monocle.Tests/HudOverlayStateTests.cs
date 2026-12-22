using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class HudOverlayStateTests
{
    private static MonocleSnapshot CreateBaseSnapshot() => new(
        Mode: InteractionMode.Fps,
        ActiveHand: HandSide.Right,
        IsCursorCaptured: true,
        ShouldHideSystemCursor: true,
        HmdPose: Pose.Identity,
        LeftHandPose: Pose.Identity,
        RightHandPose: Pose.Identity,
        LeftInput: ControllerInputState.Empty,
        RightInput: ControllerInputState.Empty,
        YawDegrees: 0f,
        PitchDegrees: 0f,
        CursorU: 0.5f,
        CursorV: 0.5f,
        FocusDistanceMeters: 2.0f,
        SystemPulseRemainingSeconds: 0f,
        ShowControllerOverlay: true);

    [Fact]
    public void BuildHudSegments_UsesFixedV14Order_AndRemovesActiveHandText()
    {
        MonocleBindingsConfig bindings = MonocleBindingsConfig.CreateDefault();
        MonocleSnapshot snap = CreateBaseSnapshot();

        IReadOnlyList<HudBarSegment> segments = HudOverlayState.BuildHudSegments(in snap, bindings, 144f, gamepadConnected: false);

        Assert.Equal(6, segments.Count);
        Assert.Equal(("Esc", "设置", false), (segments[0].KeyText, segments[0].LabelText, segments[0].IsActive));
        Assert.Equal(("F9", "释放", false), (segments[1].KeyText, segments[1].LabelText, segments[1].IsActive));
        Assert.Equal(("Alt/G", "瞄准", false), (segments[2].KeyText, segments[2].LabelText, segments[2].IsActive));
        Assert.Equal(("R", "推摇杆", false), (segments[3].KeyText, segments[3].LabelText, segments[3].IsActive));
        Assert.Equal(("Ctrl", "转手腕", false), (segments[4].KeyText, segments[4].LabelText, segments[4].IsActive));
        Assert.Equal((string.Empty, "144 FPS", false), (segments[5].KeyText, segments[5].LabelText, segments[5].IsActive));
        Assert.DoesNotContain(segments, s => s.LabelText.Contains("主手", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildHudSegments_AppendsGamepadBadge_AndHighlightsActiveModes()
    {
        MonocleBindingsConfig bindings = MonocleBindingsConfig.CreateDefault();
        MonocleSnapshot snap = CreateBaseSnapshot() with
        {
            IsAimModeActive = true,
            IsMouseStickHeld = true,
            IsWristRotateHeld = false,
            LeftHandAttitude = new HandAttitudeOffset(YawDegrees: 15f),
        };

        IReadOnlyList<HudBarSegment> segments = HudOverlayState.BuildHudSegments(in snap, bindings, 120f, gamepadConnected: true);

        Assert.Equal(7, segments.Count);
        Assert.True(segments[2].IsActive); // 瞄准
        Assert.True(segments[3].IsActive); // 推摇杆
        Assert.True(segments[4].IsActive); // 转手腕 (non-zero attitude)
        Assert.Equal(("手柄", true), (segments[6].LabelText, segments[6].IsActive));
    }

    [Fact]
    public void BuildHudSegments_AndStandbyHints_ReflectCustomRebindings()
    {
        MonocleBindingsConfig bindings = MonocleBindingsConfig.CreateDefault();
        bindings.SetKeyBinding(MonocleBindingsConfig.ActionTogglePauseMenu, "F10");
        bindings.SetKeyBinding(MonocleBindingsConfig.ActionReleaseMouseCapture, "F8");
        bindings.SetKeyBinding(MonocleBindingsConfig.ActionAimHold, "RightAlt");
        bindings.SetKeyBinding(MonocleBindingsConfig.ActionAimToggle, "H");
        bindings.SetKeyBinding(MonocleBindingsConfig.ActionMouseStick, "T");
        bindings.SetKeyBinding(MonocleBindingsConfig.ActionWristRotate, "RightCtrl");

        MonocleSnapshot snap = CreateBaseSnapshot();
        IReadOnlyList<HudBarSegment> segments = HudOverlayState.BuildHudSegments(in snap, bindings, 90f, gamepadConnected: false);

        Assert.Equal("F10", segments[0].KeyText);
        Assert.Equal("F8", segments[1].KeyText);
        Assert.Equal("RAlt/H", segments[2].KeyText);
        Assert.Equal("T", segments[3].KeyText);
        Assert.Equal("RCtrl", segments[4].KeyText);

        Assert.Equal("按 F10 打开设置 · F1 左手系统/菜单 · F2 右手菜单 · F8 释放鼠标", HudOverlayState.FormatStandbyHint(bindings));
        Assert.Equal("按 F10 关闭设置", HudOverlayState.FormatSettingsCloseHint(bindings));
        Assert.Contains("按 F10 打开设置", HudOverlayState.FormatStandbyUnregisteredHint(bindings), StringComparison.Ordinal);
    }

    [Fact]
    public void FormatStandbyHint_DefaultMatchesV14Spec()
    {
        MonocleBindingsConfig bindings = MonocleBindingsConfig.CreateDefault();
        Assert.Equal("按 Esc 打开设置 · F1 左手系统/菜单 · F2 右手菜单 · F9 释放鼠标", HudOverlayState.FormatStandbyHint(bindings));
        Assert.Equal("按 Esc 关闭设置", HudOverlayState.FormatSettingsCloseHint(bindings));
    }

    [Fact]
    public void Fingerprint_DetectsEveryLiveOverlayAndHudTransition()
    {
        MonocleSnapshot baseSnap = CreateBaseSnapshot();
        HudOverlayStateFingerprint baseline = HudOverlayStateFingerprint.FromSnapshot(in baseSnap, gamepadConnected: false);

        MonocleSnapshot[] variants =
        [
            baseSnap with { ActiveHand = HandSide.Left },
            baseSnap with { ShowControllerOverlay = false },
            baseSnap with { IsAimModeActive = true },
            baseSnap with { IsMouseStickHeld = true },
            baseSnap with { IsWristRotateHeld = true },
            baseSnap with { LeftHandAttitude = new HandAttitudeOffset(YawDegrees: 5f) },
            baseSnap with { RightHandAttitude = new HandAttitudeOffset(RollDegrees: -8f) },
            baseSnap with { LeftInput = baseSnap.LeftInput with { JoystickX = 0.5f } },
            baseSnap with { RightInput = baseSnap.RightInput with { JoystickY = -0.5f } },
            baseSnap with { LeftInput = baseSnap.LeftInput with { Trigger = 0.6f } },
            baseSnap with { RightInput = baseSnap.RightInput with { Grip = 0.4f } },
            baseSnap with { LeftInput = baseSnap.LeftInput with { PrimaryClick = true } },
            baseSnap with { RightInput = baseSnap.RightInput with { SecondaryClick = true } },
            baseSnap with { RightInput = baseSnap.RightInput with { TriggerTouch = true } },
        ];

        foreach (MonocleSnapshot variant in variants)
        {
            HudOverlayStateFingerprint fp = HudOverlayStateFingerprint.FromSnapshot(in variant, gamepadConnected: false);
            Assert.NotEqual(baseline, fp);
        }

        Assert.NotEqual(baseline, HudOverlayStateFingerprint.FromSnapshot(in baseSnap, gamepadConnected: true));
    }
}
