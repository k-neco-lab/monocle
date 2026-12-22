using System.Text.Json;
using System.Text.Json.Serialization;

namespace KLab.Monocle.Core;

public readonly record struct MonocleBindingActionDescriptor(
    string Id,
    string CategoryZh,
    string DisplayNameZh,
    string DefaultToken);

/// <summary>
/// Serializable sensitivity, deadzone, axis-inversion, display preference, and standardized v14 symmetric key-binding configuration for Monocle.
/// </summary>
public sealed class MonocleBindingsConfig
{
    public const int CurrentConfigVersion = 14;

    // 移动与双摇杆
    public const string ActionMoveForward = "MoveForward";
    public const string ActionMoveBack = "MoveBack";
    public const string ActionMoveLeft = "MoveLeft";
    public const string ActionMoveRight = "MoveRight";
    public const string ActionLeftStickClick = "LeftStickClick";
    public const string ActionTurnUp = "TurnUp";
    public const string ActionTurnDown = "TurnDown";
    public const string ActionTurnLeft = "TurnLeft";
    public const string ActionTurnRight = "TurnRight";
    public const string ActionMouseStick = "MouseStick";

    // 视角与瞄准
    public const string ActionAimHold = "AimHold";
    public const string ActionAimToggle = "AimToggle";
    public const string ActionWristRotate = "WristRotate";
    public const string ActionToggleActiveHand = "ToggleActiveHand";
    public const string ActionResetPose = "ResetPose";

    // 双持手柄交互与对称面板键
    public const string ActionTrigger = "Trigger";
    public const string ActionGripActive = "GripActive";
    public const string ActionStickClick = "StickClick";
    public const string ActionTriggerTouch = "TriggerTouch";
    public const string ActionRightPrimaryA = "RightPrimaryA";
    public const string ActionRightSecondaryB = "RightSecondaryB";
    public const string ActionLeftPrimaryX = "LeftPrimaryX";
    public const string ActionLeftSecondaryY = "LeftSecondaryY";
    public const string ActionLeftMenu = "LeftMenu";
    public const string ActionRightMenu = "RightMenu";

    // 头显物理高度
    public const string ActionToggleCrouch = "ToggleCrouch";
    public const string ActionToggleProne = "ToggleProne";
    public const string ActionMoveUp = "MoveUp";
    public const string ActionMoveDown = "MoveDown";

    // 系统与浮层
    public const string ActionTogglePauseMenu = "TogglePauseMenu";
    public const string ActionReleaseMouseCapture = "ReleaseMouseCapture";
    public const string ActionToggleControllerOverlay = "ToggleControllerOverlay";
    public const string ActionCycleGamepadStickMode = "CycleGamepadStickMode";
    public const string ActionToggleHandSway = "ToggleHandSway";

    public static readonly IReadOnlyList<MonocleBindingActionDescriptor> ActionCatalog =
    [
        // 移动与双摇杆
        new(ActionMoveForward, "移动与双摇杆", "前进（左摇杆 / 平移）", "W"),
        new(ActionMoveBack, "移动与双摇杆", "后退（左摇杆 / 平移）", "S"),
        new(ActionMoveLeft, "移动与双摇杆", "左移（左摇杆 / 平移）", "A"),
        new(ActionMoveRight, "移动与双摇杆", "右移（左摇杆 / 平移）", "D"),
        new(ActionLeftStickClick, "移动与双摇杆", "左摇杆按下（冲刺等）", "LeftShift"),
        new(ActionTurnUp, "移动与双摇杆", "右摇杆向上", "Up"),
        new(ActionTurnDown, "移动与双摇杆", "右摇杆向下", "Down"),
        new(ActionTurnLeft, "移动与双摇杆", "右摇杆向左", "Left"),
        new(ActionTurnRight, "移动与双摇杆", "右摇杆向右", "Right"),
        new(ActionMouseStick, "移动与双摇杆", "按住鼠标 360° 推主手摇杆", "R"),

        // 视角与瞄准
        new(ActionAimHold, "视角与瞄准", "按住瞄准模式（中心准星）", "LeftAlt"),
        new(ActionAimToggle, "视角与瞄准", "切换常驻瞄准模式", "G"),
        new(ActionWristRotate, "视角与瞄准", "按住手腕 3 轴旋转（+中键回正）", "LeftCtrl"),
        new(ActionToggleActiveHand, "视角与瞄准", "切换当前主手（零跳位）", "Tab"),
        new(ActionResetPose, "视角与瞄准", "重置高度与全部姿态", "End"),

        // 双持手柄交互与对称面板键
        new(ActionTrigger, "双持手柄交互", "当前主手主扳机（Trigger）", "MouseLeft"),
        new(ActionGripActive, "双持手柄交互", "当前主手中指握持（Grip）", "MouseRight"),
        new(ActionStickClick, "双持手柄交互", "当前主手摇杆按下（Stick Click）", "MouseMiddle"),
        new(ActionTriggerTouch, "双持手柄交互", "当前主手扳机轻触（Trigger Touch）", "F"),
        new(ActionRightPrimaryA, "双持手柄交互", "右手确认键（A / 起立）", "Space"),
        new(ActionRightSecondaryB, "双持手柄交互", "右手取消/次键（B）", "E"),
        new(ActionLeftPrimaryX, "双持手柄交互", "左手确认键（X）", "V"),
        new(ActionLeftSecondaryY, "双持手柄交互", "左手取消/次键（Y）", "Q"),
        new(ActionLeftMenu, "双持手柄交互", "左手系统 / 菜单键", "F1"),
        new(ActionRightMenu, "双持手柄交互", "右手菜单键", "F2"),

        // 头显物理高度
        new(ActionToggleCrouch, "头显物理高度", "切换蹲下高度", "C"),
        new(ActionToggleProne, "头显物理高度", "切换低姿高度", "Z"),
        new(ActionMoveUp, "头显物理高度", "连续升高身高", "PageUp"),
        new(ActionMoveDown, "头显物理高度", "连续降低身高", "PageDown"),

        // 系统与浮层
        new(ActionTogglePauseMenu, "系统与浮层", "打开 / 关闭 Monocle 设置面板", "Escape"),
        new(ActionReleaseMouseCapture, "系统与浮层", "释放 / 恢复鼠标捕获", "F9"),
        new(ActionToggleControllerOverlay, "系统与浮层", "开关实时迷你手柄浮层", "F5"),
        new(ActionCycleGamepadStickMode, "系统与浮层", "切换物理手柄左摇杆用途", "F3"),
        new(ActionToggleHandSway, "系统与浮层", "开关手柄自然摆动", "F4"),
    ];

    private static readonly HashSet<string> ValidActionIds = new(
        ActionCatalog.Select(static a => a.Id),
        StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> LegacyActionAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MoveBackward"] = ActionMoveBack,
        ["ToggleHand"] = ActionToggleActiveHand,
        ["RightPrimary"] = ActionRightPrimaryA,
        ["RightSecondary"] = ActionRightSecondaryB,
        ["LeftPrimary"] = ActionLeftPrimaryX,
        ["LeftSecondary"] = ActionLeftSecondaryY,
        ["GamepadStickMode"] = ActionCycleGamepadStickMode,
        ["Reset"] = ActionResetPose,
    };

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public int ConfigVersion { get; set; } = CurrentConfigVersion;

    [JsonIgnore]
    public bool WasMigratedOnLoad { get; private set; }
    public float MouseSensitivityDegreesPerPixel { get; set; } = 0.14f;
    public float FineAimSensitivityMultiplier { get; set; } = 0.50f;
    public float HandFineTuneDegreesPerPixel { get; set; } = 0.12f;
    public float GamepadLookDegreesPerSecond { get; set; } = 160f;
    public float GamepadDeadzone { get; set; } = 0.12f;
    public bool InvertY { get; set; }
    public float MoveSpeedMetersPerSecond { get; set; } = 1.6f;
    public float SprintMultiplier { get; set; } = 2.2f;
    public float VerticalSpeedMetersPerSecond { get; set; } = 1.2f;
    public float FineAimBlendSpeed { get; set; } = 14f;
    public bool DirectRoomLocomotion { get; set; }
    public bool NaturalHandSway { get; set; } = true;
    public bool FocusSmoothing { get; set; } = true;
    public bool ShowControllerOverlay { get; set; } = true;
    public bool Vsync { get; set; } = false;
    public bool AutoCheckUpdates { get; set; } = true;
    public float QuickMenuHandPitchDegrees { get; set; }
    public float QuickMenuHandYawDegrees { get; set; }
    public float QuickMenuHandRollDegrees { get; set; }
    public float QuickMenuHandDistanceMeters { get; set; } = 0.44f;

    [JsonIgnore]
    public QuickMenuHandOffset QuickMenuOffset
    {
        get => new(
            Math.Clamp(QuickMenuHandPitchDegrees, -45f, 45f),
            Math.Clamp(QuickMenuHandYawDegrees, -60f, 60f),
            Math.Clamp(QuickMenuHandRollDegrees, -65f, 65f),
            Math.Clamp(QuickMenuHandDistanceMeters, 0.28f, 0.68f));
        set
        {
            QuickMenuHandPitchDegrees = Math.Clamp(value.PitchDegrees, -45f, 45f);
            QuickMenuHandYawDegrees = Math.Clamp(value.YawDegrees, -60f, 60f);
            QuickMenuHandRollDegrees = Math.Clamp(value.RollDegrees, -65f, 65f);
            QuickMenuHandDistanceMeters = Math.Clamp(value.DistanceMeters, 0.28f, 0.68f);
        }
    }

    public Dictionary<string, string> KeyBindings { get; set; } = CreateDefaultKeyBindings();

    public static MonocleBindingsConfig CreateDefault() => new();

    public static Dictionary<string, string> CreateDefaultKeyBindings()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (MonocleBindingActionDescriptor action in ActionCatalog)
        {
            dict[action.Id] = action.DefaultToken;
        }
        return dict;
    }

    public static string GetDefaultUserConfigPath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        return Path.Combine(appData, "Monocle", "bindings.json");
    }

    public static MonocleBindingsConfig LoadOrCreateDefault(
        string? explicitPath,
        bool isSandbox,
        out string? persistPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            persistPath = Path.GetFullPath(explicitPath);
            if (File.Exists(persistPath))
            {
                MonocleBindingsConfig loaded = LoadFromFile(persistPath);
                if (loaded.WasMigratedOnLoad)
                {
                    TrySaveQuietly(loaded, persistPath);
                }
                return loaded;
            }
            return CreateDefault();
        }

        if (isSandbox)
        {
            persistPath = null;
            return CreateDefault();
        }

        persistPath = GetDefaultUserConfigPath();
        if (File.Exists(persistPath))
        {
            try
            {
                MonocleBindingsConfig loaded = LoadFromFile(persistPath);
                if (loaded.WasMigratedOnLoad)
                {
                    TrySaveQuietly(loaded, persistPath);
                }
                return loaded;
            }
            catch
            {
                return CreateDefault();
            }
        }

        return CreateDefault();
    }

    private static void TrySaveQuietly(MonocleBindingsConfig config, string path)
    {
        try
        {
            config.SaveToFile(path);
        }
        catch
        {
            // Ignore write errors on read-only paths.
        }
    }

    public string GetBinding(string actionId)
    {
        if (KeyBindings.TryGetValue(actionId, out string? token) && !string.IsNullOrWhiteSpace(token))
        {
            return NormalizeBindingToken(token);
        }

        foreach (MonocleBindingActionDescriptor desc in ActionCatalog)
        {
            if (string.Equals(desc.Id, actionId, StringComparison.OrdinalIgnoreCase))
            {
                return desc.DefaultToken;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Updates the binding for <paramref name="actionId"/> and resolves conflicts automatically by swapping
    /// with any other action that previously owned <paramref name="newToken"/>.
    /// Returns the conflicting action ID if a swap occurred, or null otherwise.
    /// </summary>
    public string? SetKeyBinding(string actionId, string newToken)
    {
        if (string.IsNullOrWhiteSpace(actionId))
        {
            throw new ArgumentException("Action ID is required.", nameof(actionId));
        }
        if (string.IsNullOrWhiteSpace(newToken))
        {
            throw new ArgumentException("Binding token is required.", nameof(newToken));
        }

        string canonicalAction = NormalizeActionId(actionId);
        string normalizedToken = NormalizeBindingToken(newToken);
        string previousToken = GetBinding(canonicalAction);

        if (string.Equals(previousToken, normalizedToken, StringComparison.OrdinalIgnoreCase))
        {
            KeyBindings[canonicalAction] = normalizedToken;
            return null;
        }

        string? swappedWith = null;
        foreach (string existingAction in KeyBindings.Keys.ToList())
        {
            if (string.Equals(existingAction, canonicalAction, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(NormalizeBindingToken(KeyBindings[existingAction]), normalizedToken, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(previousToken))
                {
                    KeyBindings[existingAction] = previousToken;
                }
                else
                {
                    KeyBindings[existingAction] = "Unbound";
                }
                swappedWith = existingAction;
                break;
            }
        }

        KeyBindings[canonicalAction] = normalizedToken;
        return swappedWith;
    }

    public void ResetKeyBindingsToDefaults()
    {
        KeyBindings = CreateDefaultKeyBindings();
    }

    public static string NormalizeActionId(string actionId)
    {
        string trimmed = actionId.Trim();
        return LegacyActionAliases.TryGetValue(trimmed, out string? canonical) ? canonical : trimmed;
    }

    public static string NormalizeBindingToken(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string token = raw.Trim();
        if (token.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase) && token.Length > 5)
        {
            token = token[5..].Trim();
        }

        return token.ToLowerInvariant() switch
        {
            "mouse1" or "lmb" or "mouseleft" => "MouseLeft",
            "mouse2" or "rmb" or "mouseright" => "MouseRight",
            "mouse3" or "mmb" or "mousemiddle" => "MouseMiddle",
            "mouse4" or "mousex1" => "Mouse4",
            "mouse5" or "mousex2" => "Mouse5",
            "shift" or "lshift" or "leftshift" => "LeftShift",
            "rshift" or "rightshift" => "RightShift",
            "alt" or "lalt" or "leftalt" => "LeftAlt",
            "ralt" or "rightalt" => "RightAlt",
            "ctrl" or "control" or "lctrl" or "leftctrl" or "leftcontrol" => "LeftCtrl",
            "rctrl" or "rightctrl" or "rightcontrol" => "RightCtrl",
            "0" or "alpha0" or "d0" => "D0",
            "1" or "alpha1" or "d1" => "D1",
            "2" or "alpha2" or "d2" => "D2",
            "3" or "alpha3" or "d3" => "D3",
            "4" or "alpha4" or "d4" => "D4",
            "5" or "alpha5" or "d5" => "D5",
            "6" or "alpha6" or "d6" => "D6",
            "7" or "alpha7" or "d7" => "D7",
            "8" or "alpha8" or "d8" => "D8",
            "9" or "alpha9" or "d9" => "D9",
            "space" or "spacebar" => "Space",
            "tab" => "Tab",
            "esc" or "escape" => "Escape",
            "home" => "Home",
            "end" => "End",
            "capslock" => "CapsLock",
            "backspace" => "Backspace",
            "return" or "enter" => "Return",
            "insert" => "Insert",
            "delete" => "Delete",
            "pageup" => "PageUp",
            "pagedown" => "PageDown",
            "up" => "Up",
            "down" => "Down",
            "left" => "Left",
            "right" => "Right",
            "grave" or "`" or "~" or "tilde" or "backquote" or "oem3" or "vk_oem_3" => "Grave",
            _ when token.Length == 1 && char.IsLetter(token[0]) => char.ToUpperInvariant(token[0]).ToString(),
            _ when token.Length >= 2 && (token[0] is 'f' or 'F') && int.TryParse(token[1..], out int fn) && fn is >= 1 and <= 12 => $"F{fn}",
            _ => token,
        };
    }

    public static string FormatTokenDisplayLabel(string token) =>
        NormalizeBindingToken(token) switch
        {
            "MouseLeft" => "鼠标左键",
            "MouseRight" => "鼠标右键",
            "MouseMiddle" => "鼠标中键",
            "Mouse4" => "鼠标侧键 4",
            "Mouse5" => "鼠标侧键 5",
            "LeftShift" => "Left Shift",
            "RightShift" => "Right Shift",
            "LeftAlt" => "Alt",
            "RightAlt" => "Right Alt",
            "LeftCtrl" => "Left Ctrl",
            "RightCtrl" => "Right Ctrl",
            "Space" => "Space",
            "Escape" => "Esc",
            "Grave" => "`",
            "Unbound" => "未绑定",
            "D0" => "0",
            "D1" => "1",
            "D2" => "2",
            "D3" => "3",
            "D4" => "4",
            "D5" => "5",
            "D6" => "6",
            "D7" => "7",
            "D8" => "8",
            "D9" => "9",
            string other => other,
        };

    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    public static MonocleBindingsConfig FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("JSON content cannot be empty.", nameof(json));
        }

        int rawConfigVersion = DetectRawConfigVersion(json);

        MonocleBindingsConfig config = JsonSerializer.Deserialize<MonocleBindingsConfig>(json, SerializerOptions)
            ?? throw new JsonException("Failed to deserialize MonocleBindingsConfig.");

        config.GamepadDeadzone = Math.Clamp(config.GamepadDeadzone, 0f, 0.95f);
        config.MouseSensitivityDegreesPerPixel = Math.Clamp(config.MouseSensitivityDegreesPerPixel, 0.01f, 1.5f);
        config.FineAimSensitivityMultiplier = Math.Clamp(config.FineAimSensitivityMultiplier, 0.1f, 1.0f);
        config.HandFineTuneDegreesPerPixel = Math.Clamp(config.HandFineTuneDegreesPerPixel, 0.01f, 1.5f);
        config.GamepadLookDegreesPerSecond = Math.Clamp(config.GamepadLookDegreesPerSecond, 10f, 540f);
        config.MoveSpeedMetersPerSecond = Math.Clamp(config.MoveSpeedMetersPerSecond, 0.2f, 10f);
        config.SprintMultiplier = Math.Clamp(config.SprintMultiplier, 1.0f, 5.0f);
        config.VerticalSpeedMetersPerSecond = Math.Clamp(config.VerticalSpeedMetersPerSecond, 0.2f, 10f);
        config.FineAimBlendSpeed = Math.Clamp(config.FineAimBlendSpeed, 0.5f, 40f);
        config.QuickMenuHandPitchDegrees = Math.Clamp(config.QuickMenuHandPitchDegrees, -45f, 45f);
        config.QuickMenuHandYawDegrees = Math.Clamp(config.QuickMenuHandYawDegrees, -60f, 60f);
        config.QuickMenuHandRollDegrees = Math.Clamp(config.QuickMenuHandRollDegrees, -65f, 65f);
        config.QuickMenuHandDistanceMeters = Math.Clamp(config.QuickMenuHandDistanceMeters, 0.28f, 0.68f);

        bool isLegacyPreV6Config = rawConfigVersion < 6;
        config.WasMigratedOnLoad = rawConfigVersion < CurrentConfigVersion;
        config.ConfigVersion = CurrentConfigVersion;

        if (isLegacyPreV6Config && config.MouseSensitivityDegreesPerPixel < 0.06f)
        {
            config.MouseSensitivityDegreesPerPixel = 0.14f;
        }

        if (rawConfigVersion < CurrentConfigVersion || config.KeyBindings is null || config.KeyBindings.Count == 0)
        {
            // v14 introduces symmetric conflict-free OpenVR bindings (34 actions):
            // W/A/S/D left stick, LeftShift left stick click, Up/Down/Left/Right right stick,
            // R 360° mouse thumbstick, LeftAlt hold aim / G toggle aim, LeftCtrl 3-axis wrist rotate,
            // Tab active hand, End reset pose, LMB trigger, RMB grip, MMB stick click, F trigger touch,
            // Space/E Right A/B, V/Q Left X/Y, F1/F2 menus, C/Z crouch/prone, PageUp/PageDown height,
            // Escape pause menu, F9 release mouse, F5 controller overlay, F3 gamepad stick, F4 hand sway.
            // Cleanly migrate v1..v13 configs to v14 defaults while preserving sensitivity & display preferences.
            config.KeyBindings = CreateDefaultKeyBindings();
        }
        else
        {
            var normalized = new Dictionary<string, string>(CreateDefaultKeyBindings(), StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> kv in config.KeyBindings)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
                {
                    continue;
                }

                string canonicalKey = NormalizeActionId(kv.Key);
                if (!ValidActionIds.Contains(canonicalKey))
                {
                    // Drop retired legacy action IDs cleanly without error.
                    continue;
                }

                normalized[canonicalKey] = NormalizeBindingToken(kv.Value);
            }

            config.KeyBindings = normalized;
        }

        return config;
    }

    private static int DetectRawConfigVersion(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return 1;
        }

        foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(prop.Name, "configVersion", StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.Number &&
                prop.Value.TryGetInt32(out int version))
            {
                return version;
            }
        }

        return 1;
    }

    public void SaveToFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Output path is required.", nameof(path));
        }

        string fullPath = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(fullPath, ToJson());
    }

    public static MonocleBindingsConfig LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Config file path is required.", nameof(path));
        }

        return FromJson(File.ReadAllText(path));
    }
}
