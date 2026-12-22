using KLab.Monocle.Core;
using SDL3;

namespace KLab.Monocle.App;

internal readonly record struct SdlInputBinding(bool IsValid, bool IsMouse, byte MouseButton, SDL.Scancode Scancode)
{
    public static SdlInputBinding None => default;

    public static SdlInputBinding FromMouse(byte button) => new(true, true, button, SDL.Scancode.Unknown);

    public static SdlInputBinding FromKey(SDL.Scancode scancode) =>
        scancode == SDL.Scancode.Unknown ? None : new(true, false, 0, scancode);

    public bool MatchesKey(SDL.Scancode scancode) => IsValid && !IsMouse && Scancode == scancode;

    public bool MatchesMouse(byte button) => IsValid && IsMouse && MouseButton == button;

    public bool IsHeld(ReadOnlySpan<bool> keyState, SDL.MouseButtonFlags mouseButtons)
    {
        if (!IsValid) return false;
        if (IsMouse)
        {
            return MouseButton switch
            {
                SDL.ButtonLeft => (mouseButtons & SDL.MouseButtonFlags.Left) != 0,
                SDL.ButtonRight => (mouseButtons & SDL.MouseButtonFlags.Right) != 0,
                SDL.ButtonMiddle => (mouseButtons & SDL.MouseButtonFlags.Middle) != 0,
                SDL.ButtonX1 => (mouseButtons & SDL.MouseButtonFlags.X1) != 0,
                SDL.ButtonX2 => (mouseButtons & SDL.MouseButtonFlags.X2) != 0,
                _ => false,
            };
        }

        int idx = (int)Scancode;
        return idx >= 0 && idx < keyState.Length && keyState[idx];
    }
}

internal static class SdlBindingMapper
{
    private static readonly Dictionary<string, SDL.Scancode> TokenToScancode = BuildTokenToScancode();
    private static readonly Dictionary<SDL.Scancode, string> ScancodeToToken = BuildScancodeToToken(TokenToScancode);

    public static bool TryParseToken(string? rawToken, out SdlInputBinding binding)
    {
        binding = SdlInputBinding.None;
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return false;
        }

        string token = MonocleBindingsConfig.NormalizeBindingToken(rawToken);
        switch (token)
        {
            case "MouseLeft":
                binding = SdlInputBinding.FromMouse(SDL.ButtonLeft);
                return true;
            case "MouseRight":
                binding = SdlInputBinding.FromMouse(SDL.ButtonRight);
                return true;
            case "MouseMiddle":
                binding = SdlInputBinding.FromMouse(SDL.ButtonMiddle);
                return true;
            case "Mouse4":
                binding = SdlInputBinding.FromMouse(SDL.ButtonX1);
                return true;
            case "Mouse5":
                binding = SdlInputBinding.FromMouse(SDL.ButtonX2);
                return true;
        }

        if (TokenToScancode.TryGetValue(token, out SDL.Scancode sc))
        {
            binding = SdlInputBinding.FromKey(sc);
            return true;
        }

        if (Enum.TryParse<SDL.Scancode>(token, ignoreCase: true, out SDL.Scancode parsed) &&
            parsed != SDL.Scancode.Unknown)
        {
            binding = SdlInputBinding.FromKey(parsed);
            return true;
        }

        return false;
    }

    public static bool TryFromScancode(SDL.Scancode scancode, out string token)
    {
        token = string.Empty;
        if (scancode == SDL.Scancode.Unknown)
        {
            return false;
        }

        if (ScancodeToToken.TryGetValue(scancode, out string? mapped))
        {
            token = mapped;
            return true;
        }

        string name = scancode.ToString();
        if (!string.IsNullOrWhiteSpace(name))
        {
            token = MonocleBindingsConfig.NormalizeBindingToken(name);
            return true;
        }

        return false;
    }

    public static bool TryFromMouseButton(byte button, out string token)
    {
        token = button switch
        {
            SDL.ButtonLeft => "MouseLeft",
            SDL.ButtonRight => "MouseRight",
            SDL.ButtonMiddle => "MouseMiddle",
            SDL.ButtonX1 => "Mouse4",
            SDL.ButtonX2 => "Mouse5",
            _ => string.Empty,
        };
        return !string.IsNullOrEmpty(token);
    }

    private static Dictionary<string, SDL.Scancode> BuildTokenToScancode()
    {
        var map = new Dictionary<string, SDL.Scancode>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = SDL.Scancode.A,
            ["B"] = SDL.Scancode.B,
            ["C"] = SDL.Scancode.C,
            ["D"] = SDL.Scancode.D,
            ["E"] = SDL.Scancode.E,
            ["F"] = SDL.Scancode.F,
            ["G"] = SDL.Scancode.G,
            ["H"] = SDL.Scancode.H,
            ["I"] = SDL.Scancode.I,
            ["J"] = SDL.Scancode.J,
            ["K"] = SDL.Scancode.K,
            ["L"] = SDL.Scancode.L,
            ["M"] = SDL.Scancode.M,
            ["N"] = SDL.Scancode.N,
            ["O"] = SDL.Scancode.O,
            ["P"] = SDL.Scancode.P,
            ["Q"] = SDL.Scancode.Q,
            ["R"] = SDL.Scancode.R,
            ["S"] = SDL.Scancode.S,
            ["T"] = SDL.Scancode.T,
            ["U"] = SDL.Scancode.U,
            ["V"] = SDL.Scancode.V,
            ["W"] = SDL.Scancode.W,
            ["X"] = SDL.Scancode.X,
            ["Y"] = SDL.Scancode.Y,
            ["Z"] = SDL.Scancode.Z,
            ["D0"] = SDL.Scancode.Alpha0,
            ["D1"] = SDL.Scancode.Alpha1,
            ["D2"] = SDL.Scancode.Alpha2,
            ["D3"] = SDL.Scancode.Alpha3,
            ["D4"] = SDL.Scancode.Alpha4,
            ["D5"] = SDL.Scancode.Alpha5,
            ["D6"] = SDL.Scancode.Alpha6,
            ["D7"] = SDL.Scancode.Alpha7,
            ["D8"] = SDL.Scancode.Alpha8,
            ["D9"] = SDL.Scancode.Alpha9,
            ["F1"] = SDL.Scancode.F1,
            ["F2"] = SDL.Scancode.F2,
            ["F3"] = SDL.Scancode.F3,
            ["F4"] = SDL.Scancode.F4,
            ["F5"] = SDL.Scancode.F5,
            ["F6"] = SDL.Scancode.F6,
            ["F7"] = SDL.Scancode.F7,
            ["F8"] = SDL.Scancode.F8,
            ["F9"] = SDL.Scancode.F9,
            ["F10"] = SDL.Scancode.F10,
            ["F11"] = SDL.Scancode.F11,
            ["F12"] = SDL.Scancode.F12,
            ["Escape"] = SDL.Scancode.Escape,
            ["Space"] = SDL.Scancode.Space,
            ["Tab"] = SDL.Scancode.Tab,
            ["Home"] = SDL.Scancode.Home,
            ["End"] = SDL.Scancode.End,
            ["Insert"] = SDL.Scancode.Insert,
            ["Delete"] = SDL.Scancode.Delete,
            ["PageUp"] = SDL.Scancode.Pageup,
            ["PageDown"] = SDL.Scancode.Pagedown,
            ["CapsLock"] = SDL.Scancode.Capslock,
            ["Backspace"] = SDL.Scancode.Backspace,
            ["Return"] = SDL.Scancode.Return,
            ["LeftShift"] = SDL.Scancode.LShift,
            ["RightShift"] = SDL.Scancode.RShift,
            ["LeftAlt"] = SDL.Scancode.LAlt,
            ["RightAlt"] = SDL.Scancode.RAlt,
            ["LeftCtrl"] = SDL.Scancode.LCtrl,
            ["RightCtrl"] = SDL.Scancode.RCtrl,
            ["Up"] = SDL.Scancode.Up,
            ["Down"] = SDL.Scancode.Down,
            ["Left"] = SDL.Scancode.Left,
            ["Right"] = SDL.Scancode.Right,
            ["Grave"] = SDL.Scancode.Grave,
            ["Minus"] = SDL.Scancode.Minus,
            ["Equals"] = SDL.Scancode.Equals,
            ["LeftBracket"] = SDL.Scancode.Leftbracket,
            ["RightBracket"] = SDL.Scancode.Rightbracket,
            ["Backslash"] = SDL.Scancode.Backslash,
            ["Semicolon"] = SDL.Scancode.Semicolon,
            ["Apostrophe"] = SDL.Scancode.Apostrophe,
            ["Comma"] = SDL.Scancode.Comma,
            ["Period"] = SDL.Scancode.Period,
            ["Slash"] = SDL.Scancode.Slash,
        };
        return map;
    }

    private static Dictionary<SDL.Scancode, string> BuildScancodeToToken(Dictionary<string, SDL.Scancode> forward)
    {
        var rev = new Dictionary<SDL.Scancode, string>();
        foreach (KeyValuePair<string, SDL.Scancode> kv in forward)
        {
            rev.TryAdd(kv.Value, kv.Key);
        }
        return rev;
    }
}

internal sealed class CompiledSdlBindings
{
    // 移动与双摇杆
    public SdlInputBinding MoveForward { get; }
    public SdlInputBinding MoveBack { get; }
    public SdlInputBinding MoveLeft { get; }
    public SdlInputBinding MoveRight { get; }
    public SdlInputBinding LeftStickClick { get; }
    public SdlInputBinding TurnUp { get; }
    public SdlInputBinding TurnDown { get; }
    public SdlInputBinding TurnLeft { get; }
    public SdlInputBinding TurnRight { get; }
    public SdlInputBinding MouseStick { get; }

    // 视角与瞄准
    public SdlInputBinding AimHold { get; }
    public SdlInputBinding AimToggle { get; }
    public SdlInputBinding WristRotate { get; }
    public SdlInputBinding ToggleActiveHand { get; }
    public SdlInputBinding ResetPose { get; }

    // 双持手柄交互与对称面板键
    public SdlInputBinding Trigger { get; }
    public SdlInputBinding GripActive { get; }
    public SdlInputBinding StickClick { get; }
    public SdlInputBinding TriggerTouch { get; }
    public SdlInputBinding RightPrimaryA { get; }
    public SdlInputBinding RightSecondaryB { get; }
    public SdlInputBinding LeftPrimaryX { get; }
    public SdlInputBinding LeftSecondaryY { get; }
    public SdlInputBinding LeftMenu { get; }
    public SdlInputBinding RightMenu { get; }

    // 头显物理高度
    public SdlInputBinding ToggleCrouch { get; }
    public SdlInputBinding ToggleProne { get; }
    public SdlInputBinding MoveUp { get; }
    public SdlInputBinding MoveDown { get; }

    // 系统与浮层
    public SdlInputBinding TogglePauseMenu { get; }
    public SdlInputBinding ReleaseMouseCapture { get; }
    public SdlInputBinding ToggleControllerOverlay { get; }
    public SdlInputBinding CycleGamepadStickMode { get; }
    public SdlInputBinding ToggleHandSway { get; }

    public CompiledSdlBindings(MonocleBindingsConfig config)
    {
        MoveForward = Resolve(config, MonocleBindingsConfig.ActionMoveForward);
        MoveBack = Resolve(config, MonocleBindingsConfig.ActionMoveBack);
        MoveLeft = Resolve(config, MonocleBindingsConfig.ActionMoveLeft);
        MoveRight = Resolve(config, MonocleBindingsConfig.ActionMoveRight);
        LeftStickClick = Resolve(config, MonocleBindingsConfig.ActionLeftStickClick);
        TurnUp = Resolve(config, MonocleBindingsConfig.ActionTurnUp);
        TurnDown = Resolve(config, MonocleBindingsConfig.ActionTurnDown);
        TurnLeft = Resolve(config, MonocleBindingsConfig.ActionTurnLeft);
        TurnRight = Resolve(config, MonocleBindingsConfig.ActionTurnRight);
        MouseStick = Resolve(config, MonocleBindingsConfig.ActionMouseStick);

        AimHold = Resolve(config, MonocleBindingsConfig.ActionAimHold);
        AimToggle = Resolve(config, MonocleBindingsConfig.ActionAimToggle);
        WristRotate = Resolve(config, MonocleBindingsConfig.ActionWristRotate);
        ToggleActiveHand = Resolve(config, MonocleBindingsConfig.ActionToggleActiveHand);
        ResetPose = Resolve(config, MonocleBindingsConfig.ActionResetPose);

        Trigger = Resolve(config, MonocleBindingsConfig.ActionTrigger);
        GripActive = Resolve(config, MonocleBindingsConfig.ActionGripActive);
        StickClick = Resolve(config, MonocleBindingsConfig.ActionStickClick);
        TriggerTouch = Resolve(config, MonocleBindingsConfig.ActionTriggerTouch);
        RightPrimaryA = Resolve(config, MonocleBindingsConfig.ActionRightPrimaryA);
        RightSecondaryB = Resolve(config, MonocleBindingsConfig.ActionRightSecondaryB);
        LeftPrimaryX = Resolve(config, MonocleBindingsConfig.ActionLeftPrimaryX);
        LeftSecondaryY = Resolve(config, MonocleBindingsConfig.ActionLeftSecondaryY);
        LeftMenu = Resolve(config, MonocleBindingsConfig.ActionLeftMenu);
        RightMenu = Resolve(config, MonocleBindingsConfig.ActionRightMenu);

        ToggleCrouch = Resolve(config, MonocleBindingsConfig.ActionToggleCrouch);
        ToggleProne = Resolve(config, MonocleBindingsConfig.ActionToggleProne);
        MoveUp = Resolve(config, MonocleBindingsConfig.ActionMoveUp);
        MoveDown = Resolve(config, MonocleBindingsConfig.ActionMoveDown);

        TogglePauseMenu = Resolve(config, MonocleBindingsConfig.ActionTogglePauseMenu);
        ReleaseMouseCapture = Resolve(config, MonocleBindingsConfig.ActionReleaseMouseCapture);
        ToggleControllerOverlay = Resolve(config, MonocleBindingsConfig.ActionToggleControllerOverlay);
        CycleGamepadStickMode = Resolve(config, MonocleBindingsConfig.ActionCycleGamepadStickMode);
        ToggleHandSway = Resolve(config, MonocleBindingsConfig.ActionToggleHandSway);
    }

    private static SdlInputBinding Resolve(MonocleBindingsConfig config, string actionId) =>
        SdlBindingMapper.TryParseToken(config.GetBinding(actionId), out SdlInputBinding binding)
            ? binding
            : SdlInputBinding.None;
}
