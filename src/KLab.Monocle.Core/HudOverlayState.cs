using System.Globalization;

namespace KLab.Monocle.Core;

public readonly record struct HudBarSegment(
    string KeyText,
    string LabelText,
    bool IsActive);

/// <summary>
/// Pure, platform-independent HUD bar formatting, Standby hint formatting, and UI-dirty
/// state fingerprinting shared between the desktop viewport renderer, mini controller overlay,
/// and unit tests.
/// </summary>
public static class HudOverlayState
{
    public static string FormatCompactKeycap(string token) =>
        MonocleBindingsConfig.NormalizeBindingToken(token) switch
        {
            "MouseLeft" => "左键",
            "MouseRight" => "右键",
            "MouseMiddle" => "中键",
            "Mouse4" => "侧键4",
            "Mouse5" => "侧键5",
            "LeftShift" => "Shift",
            "RightShift" => "RShift",
            "LeftAlt" => "Alt",
            "RightAlt" => "RAlt",
            "LeftCtrl" => "Ctrl",
            "RightCtrl" => "RCtrl",
            "Space" => "Space",
            "Escape" => "Esc",
            "PageUp" => "PgUp",
            "PageDown" => "PgDn",
            "Up" => "↑",
            "Down" => "↓",
            "Left" => "←",
            "Right" => "→",
            "Grave" => "`",
            "Unbound" => "-",
            string other => MonocleBindingsConfig.FormatTokenDisplayLabel(other),
        };

    public static IReadOnlyList<HudBarSegment> BuildHudSegments(
        in MonocleSnapshot snapshot,
        MonocleBindingsConfig bindings,
        float fps,
        bool gamepadConnected)
    {
        string settingsKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
        string releaseKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionReleaseMouseCapture));
        string aimHoldKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionAimHold));
        string aimToggleKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionAimToggle));
        string mouseStickKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionMouseStick));
        string wristKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionWristRotate));
        string fpsText = string.Format(CultureInfo.InvariantCulture, "{0:F0} FPS", MathF.Max(0f, fps));

        var list = new List<HudBarSegment>(7)
        {
            new(settingsKey, "设置", false),
            new(releaseKey, "释放", false),
            new($"{aimHoldKey}/{aimToggleKey}", "瞄准", snapshot.IsAimModeActive),
            new(mouseStickKey, "推摇杆", snapshot.IsMouseStickHeld),
            new(wristKey, "转手腕", snapshot.IsWristRotateHeld || snapshot.HasNonZeroWristAttitude),
            new(string.Empty, fpsText, false),
        };

        if (gamepadConnected)
        {
            list.Add(new(string.Empty, "手柄", true));
        }

        return list;
    }

    public static string FormatStandbyHint(MonocleBindingsConfig bindings)
    {
        string settingsKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
        string leftMenuKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionLeftMenu));
        string rightMenuKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionRightMenu));
        string releaseKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionReleaseMouseCapture));
        return $"按 {settingsKey} 打开设置 · {leftMenuKey} 左手系统/菜单 · {rightMenuKey} 右手菜单 · {releaseKey} 释放鼠标";
    }

    public static string FormatStandbyUnregisteredHint(MonocleBindingsConfig bindings)
    {
        string settingsKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
        return $"虚拟头显驱动尚未注册，按 {settingsKey} 打开设置即可注册";
    }

    public static string FormatSettingsCloseHint(MonocleBindingsConfig bindings)
    {
        string settingsKey = FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
        return $"按 {settingsKey} 关闭设置";
    }

    public static bool HasNonZeroAttitude(in HandAttitudeOffset attitude) =>
        MathF.Abs(attitude.YawDegrees) > 0.05f ||
        MathF.Abs(attitude.PitchDegrees) > 0.05f ||
        MathF.Abs(attitude.RollDegrees) > 0.05f;
}

/// <summary>
/// Quantized visual state fingerprint for the top HUD bar and bottom-right live mini controller overlay.
/// Any change in stick deflection, trigger/grip analog value, button mask, active hand, mode flags,
/// wrist attitude, or overlay visibility produces a distinct fingerprint so the eye-frame-driven
/// render loop immediately triggers a smooth interactive UI refresh.
/// </summary>
public readonly record struct HudOverlayStateFingerprint(
    HandSide ActiveHand,
    bool ShowControllerOverlay,
    bool IsAimModeActive,
    bool IsMouseStickHeld,
    bool IsWristRotateHeld,
    bool HasNonZeroWristAttitude,
    bool GamepadConnected,
    short LeftStickX,
    short LeftStickY,
    short RightStickX,
    short RightStickY,
    byte LeftTrigger,
    byte LeftGrip,
    byte RightTrigger,
    byte RightGrip,
    uint LeftButtonsMask,
    uint RightButtonsMask,
    short LeftWristYaw,
    short LeftWristPitch,
    short LeftWristRoll,
    short RightWristYaw,
    short RightWristPitch,
    short RightWristRoll)
{
    public static HudOverlayStateFingerprint FromSnapshot(in MonocleSnapshot snapshot, bool gamepadConnected) => new(
        ActiveHand: snapshot.ActiveHand,
        ShowControllerOverlay: snapshot.ShowControllerOverlay,
        IsAimModeActive: snapshot.IsAimModeActive,
        IsMouseStickHeld: snapshot.IsMouseStickHeld,
        IsWristRotateHeld: snapshot.IsWristRotateHeld,
        HasNonZeroWristAttitude: snapshot.HasNonZeroWristAttitude,
        GamepadConnected: gamepadConnected,
        LeftStickX: QuantizeStick(snapshot.LeftStickOutput.X),
        LeftStickY: QuantizeStick(snapshot.LeftStickOutput.Y),
        RightStickX: QuantizeStick(snapshot.RightStickOutput.X),
        RightStickY: QuantizeStick(snapshot.RightStickOutput.Y),
        LeftTrigger: QuantizeAnalog(snapshot.LeftInput.Trigger),
        LeftGrip: QuantizeAnalog(snapshot.LeftInput.Grip),
        RightTrigger: QuantizeAnalog(snapshot.RightInput.Trigger),
        RightGrip: QuantizeAnalog(snapshot.RightInput.Grip),
        LeftButtonsMask: snapshot.LeftButtonsMask,
        RightButtonsMask: snapshot.RightButtonsMask,
        LeftWristYaw: QuantizeDegrees(snapshot.LeftHandAttitude.YawDegrees),
        LeftWristPitch: QuantizeDegrees(snapshot.LeftHandAttitude.PitchDegrees),
        LeftWristRoll: QuantizeDegrees(snapshot.LeftHandAttitude.RollDegrees),
        RightWristYaw: QuantizeDegrees(snapshot.RightHandAttitude.YawDegrees),
        RightWristPitch: QuantizeDegrees(snapshot.RightHandAttitude.PitchDegrees),
        RightWristRoll: QuantizeDegrees(snapshot.RightHandAttitude.RollDegrees));

    private static short QuantizeStick(float v) =>
        (short)Math.Clamp((int)MathF.Round(v * 200f), -200, 200);

    private static byte QuantizeAnalog(float v) =>
        (byte)Math.Clamp((int)MathF.Round(v * 200f), 0, 200);

    private static short QuantizeDegrees(float deg) =>
        (short)Math.Clamp((int)MathF.Round(deg * 2f), -720, 720);
}
