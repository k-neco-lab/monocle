using System.Numerics;

namespace KLab.Monocle.Core;

public enum InteractionMode
{
    Fps = 0,
    Roam = Fps,
    Pointer = 1,
    Menu = 2,
}

public enum MonocleRunMode
{
    Experience = 0,
    Test = 1,
}

public enum HandSide
{
    Left = 0,
    Right = 1,
}

public enum EyeSide
{
    Left = 0,
    Right = 1,
    Center = 2,
}

public enum PostureState
{
    Standing = 0,
    Crouching = 1,
    Prone = 2,
}

/// <summary>
/// VRChat Desktop 8-slot hand gesture set aligned with Shift+F1..F8.
/// </summary>
public enum VrChatGesture
{
    Neutral = 0,
    Fist = 1,
    HandOpen = 2,
    FingerPoint = 3,
    Victory = 4,
    RockNRoll = 5,
    HandGun = 6,
    ThumbsUp = 7,
}

public readonly record struct QuickMenuHandOffset(
    float PitchDegrees = 0f,
    float YawDegrees = 0f,
    float RollDegrees = 0f,
    float DistanceMeters = 0.44f);

/// <summary>
/// Per-hand 3D wrist attitude offset (Roll/Pitch/Yaw around the tip pose).
/// </summary>
public readonly record struct HandAttitudeOffset(
    float RollDegrees = 0f,
    float PitchDegrees = 0f,
    float YawDegrees = 0f);

public enum ControllerButton
{
    System = 0,
    Menu = 1,
    Primary = 2,
    Secondary = 3,
    Joystick = 4,
    Trigger = 5,
    Grip = 6,
    ThumbRestTouch = 7,
    TriggerTouch = 8,
    GripTouch = 9,
    PrimaryTouch = 10,
    SecondaryTouch = 11,
    JoystickTouch = 12,
}

[Flags]
public enum GamepadButtons : uint
{
    None = 0,
    South = 1u << 0,
    East = 1u << 1,
    West = 1u << 2,
    North = 1u << 3,
    LeftShoulder = 1u << 4,
    RightShoulder = 1u << 5,
    View = 1u << 6,
    Menu = 1u << 7,
    Guide = 1u << 8,
    LeftStick = 1u << 9,
    RightStick = 1u << 10,
    DPadUp = 1u << 11,
    DPadDown = 1u << 12,
    DPadLeft = 1u << 13,
    DPadRight = 1u << 14,
}

public readonly record struct GamepadState(
    bool Connected = false,
    float LeftStickX = 0f,
    float LeftStickY = 0f,
    float RightStickX = 0f,
    float RightStickY = 0f,
    float LeftTrigger = 0f,
    float RightTrigger = 0f,
    GamepadButtons Buttons = GamepadButtons.None,
    float GyroPitch = 0f,
    float GyroYaw = 0f,
    float GyroRoll = 0f)
{
    public static GamepadState Disconnected => default;
}

public readonly record struct Pose(
    Vector3 Position,
    Quaternion Rotation,
    bool Connected = true,
    Vector3 LinearVelocity = default,
    Vector3 AngularVelocity = default,
    bool Proximity = true)
{
    public static Pose Identity => new(Vector3.Zero, Quaternion.Identity, true);

    public Vector3 Forward => Vector3.Normalize(Vector3.Transform(-Vector3.UnitZ, Rotation));
    public Vector3 Up => Vector3.Normalize(Vector3.Transform(Vector3.UnitY, Rotation));
    public Vector3 Right => Vector3.Normalize(Vector3.Transform(Vector3.UnitX, Rotation));
}

public readonly record struct Ray3D(Vector3 Origin, Vector3 Direction)
{
    public Vector3 PointAt(float distance) => Origin + Direction * distance;
}

public readonly record struct DisplayConfig(
    int RenderWidth = 1920,
    int RenderHeight = 1080,
    float HorizontalFovDegrees = 100f,
    float RefreshRateHz = 144f,
    float IpdMeters = 0.064f)
{
    public static DisplayConfig DefaultWidescreen => new(1920, 1080, 100f, 144f, 0.064f);

    public float AspectRatio => (float)RenderWidth / Math.Max(1, RenderHeight);
}

public readonly record struct FrustumBounds(
    float Left,
    float Right,
    float Top,
    float Bottom,
    float AspectRatio,
    float HorizontalFovDegrees,
    float VerticalFovDegrees);

public readonly record struct ProjectedPoint(float U, float V, float DepthMeters, bool IsInFront);

public readonly record struct ViewportRect(float X, float Y, float Width, float Height)
{
    public bool Contains(float px, float py) =>
        px >= X && px <= X + Width && py >= Y && py <= Y + Height;
}

public readonly record struct FingerCurls(
    float Thumb = 0f,
    float Index = 0f,
    float Middle = 0f,
    float Ring = 0f,
    float Pinky = 0f,
    bool Explicit = false)
{
    public static FingerCurls Automatic => default;
}

public readonly record struct ControllerInputState(
    float Trigger,
    float Grip,
    float JoystickX,
    float JoystickY,
    bool SystemClick,
    bool MenuClick,
    bool PrimaryClick,
    bool SecondaryClick,
    bool JoystickClick,
    bool TriggerClick = false,
    bool GripClick = false,
    bool ThumbRestTouch = false,
    bool TriggerTouch = false,
    bool GripTouch = false,
    bool PrimaryTouch = false,
    bool SecondaryTouch = false,
    bool JoystickTouch = false,
    FingerCurls FingerCurls = default)
{
    public static ControllerInputState Empty => new(0f, 0f, 0f, 0f, false, false, false, false, false);

    public uint ToButtonsMask()
    {
        uint mask = 0;
        if (SystemClick) mask |= ShmConstants.BtnSystemClick;
        if (MenuClick) mask |= ShmConstants.BtnMenuClick;
        if (PrimaryClick) mask |= ShmConstants.BtnPrimaryClick;
        if (SecondaryClick) mask |= ShmConstants.BtnSecondaryClick;
        if (JoystickClick) mask |= ShmConstants.BtnJoystickClick;
        if (ThumbRestTouch) mask |= ShmConstants.BtnThumbRestTouch;
        if (TriggerClick) mask |= ShmConstants.BtnTriggerClick;
        if (TriggerTouch) mask |= ShmConstants.BtnTriggerTouch;
        if (GripClick) mask |= ShmConstants.BtnGripClick;
        if (GripTouch) mask |= ShmConstants.BtnGripTouch;
        if (PrimaryTouch) mask |= ShmConstants.BtnPrimaryTouch;
        if (SecondaryTouch) mask |= ShmConstants.BtnSecondaryTouch;
        if (JoystickTouch) mask |= ShmConstants.BtnJoystickTouch;
        if (FingerCurls.Explicit) mask |= ShmConstants.BtnExplicitFingerCurls;
        return mask;
    }
}

public readonly record struct HapticVibrationEvent(
    ulong Sequence,
    ulong TimestampUs,
    HandSide Hand,
    float DurationSeconds,
    float FrequencyHz,
    float Amplitude);

public readonly record struct MonocleTelemetrySnapshot(
    ulong PresentFrameCount,
    ulong VsyncFrameCount,
    ulong SharedTextureHandle,
    int TextureWidth,
    int TextureHeight,
    int EyeWidth,
    int EyeHeight,
    uint RefreshRateMilliHz,
    uint HmdObjectId,
    uint LeftObjectId,
    uint RightObjectId,
    float HorizontalFovDegrees,
    uint DriverFlags,
    ulong HapticWriteIndex,
    ulong DriverPid = 0,
    ulong DriverHeartbeatTick = 0,
    ulong DriverHeartbeatUs = 0)
{
    public bool IsDriverActive => (DriverFlags & ShmConstants.DriverFlagActive) != 0;
    public bool IsHmdConnected => (DriverFlags & ShmConstants.DriverFlagHmdConnected) != 0;
    public bool IsLeftConnected => (DriverFlags & ShmConstants.DriverFlagLeftConnected) != 0;
    public bool IsRightConnected => (DriverFlags & ShmConstants.DriverFlagRightConnected) != 0;
    public bool IsDashboardActive => (DriverFlags & ShmConstants.DriverFlagDashboardActive) != 0;
    public bool IsSceneAppActive => (DriverFlags & ShmConstants.DriverFlagSceneAppActive) != 0;
    public bool IsDashboardOrHomeActive => (DriverFlags & ShmConstants.DriverFlagDashboardOrHomeActive) != 0;
    public float RefreshRateHz => RefreshRateMilliHz / 1000f;

    public DriverPresentInfo ToPresentInfo() => new(
        SharedTextureHandle: SharedTextureHandle,
        FrameCount: PresentFrameCount,
        BackbufferWidth: TextureWidth,
        BackbufferHeight: TextureHeight,
        EyeWidth: EyeWidth,
        EyeHeight: EyeHeight,
        HorizontalFovDegrees: HorizontalFovDegrees);
}

public readonly record struct MonocleSnapshot(
    InteractionMode Mode,
    HandSide ActiveHand,
    bool IsCursorCaptured,
    bool ShouldHideSystemCursor,
    Pose HmdPose,
    Pose LeftHandPose,
    Pose RightHandPose,
    ControllerInputState LeftInput,
    ControllerInputState RightInput,
    float YawDegrees,
    float PitchDegrees,
    float CursorU,
    float CursorV,
    float FocusDistanceMeters,
    float SystemPulseRemainingSeconds,
    bool WindowFocused = true,
    bool NaturalHandSwayEnabled = true,
    float IdleSwayBlend = 0f,
    bool IsCrouching = false,
    bool DirectRoomLocomotion = false,
    PostureState Posture = PostureState.Standing,
    HandAttitudeOffset LeftHandAttitude = default,
    HandAttitudeOffset RightHandAttitude = default,
    bool IsAimModeHeld = false,
    bool IsAimModeToggled = false,
    bool IsAimModeActive = false,
    float AimModeBlend = 0f,
    bool IsMouseStickHeld = false,
    bool IsWristRotateHeld = false,
    bool ShowControllerOverlay = true,
    MonocleRunMode RunMode = MonocleRunMode.Experience)
{
    /// <summary>
    /// Unified visibility gate for Monocle's center reticle:
    /// visible only when Aim Mode is active and the system cursor is hidden (driver online, not Standby, not Pause Menu).
    /// </summary>
    public bool ShouldShowReticle => ShouldHideSystemCursor && IsAimModeActive;

    public Vector2 LeftStickOutput => new(LeftInput.JoystickX, LeftInput.JoystickY);
    public Vector2 RightStickOutput => new(RightInput.JoystickX, RightInput.JoystickY);
    public Vector2 ActiveStickOutput => ActiveHand == HandSide.Left ? LeftStickOutput : RightStickOutput;
    public uint LeftButtonsMask => LeftInput.ToButtonsMask();
    public uint RightButtonsMask => RightInput.ToButtonsMask();

    public bool HasNonZeroWristAttitude =>
        MathF.Abs(LeftHandAttitude.YawDegrees) > 0.05f ||
        MathF.Abs(LeftHandAttitude.PitchDegrees) > 0.05f ||
        MathF.Abs(LeftHandAttitude.RollDegrees) > 0.05f ||
        MathF.Abs(RightHandAttitude.YawDegrees) > 0.05f ||
        MathF.Abs(RightHandAttitude.PitchDegrees) > 0.05f ||
        MathF.Abs(RightHandAttitude.RollDegrees) > 0.05f;
}
