using System.Numerics;

namespace KLab.Monocle.Core;

public sealed record MonocleInputOptions
{
    public float MoveSpeedMetersPerSecond { get; init; } = 1.6f;
    public float SprintMultiplier { get; init; } = 2.2f;
    public float VerticalSpeedMetersPerSecond { get; init; } = 1.2f;
    public float MouseLookDegreesPerPixel { get; init; } = 0.14f;
    public float FineAimSensitivityMultiplier { get; init; } = 0.50f;
    public float HandFineTuneDegreesPerPixel { get; init; } = 0.12f;
    public float GamepadLookDegreesPerSecond { get; init; } = 160f;
    public float GamepadDeadzone { get; init; } = 0.12f;
    public bool InvertY { get; init; }
    public float MaxPitchDegrees { get; init; } = 85f;
    public float MaxWristYawDegrees { get; init; } = 135f;
    public float MaxWristPitchDegrees { get; init; } = 85f;
    public float MouseStickPixelsPerUnit { get; init; } = 110f;
    public float DefaultFocusDistanceMeters { get; init; } = float.PositiveInfinity;
    public float MinFocusDistanceMeters { get; init; } = 0.15f;
    public float MaxFocusDistanceMeters { get; init; } = 1000f;
    public float WheelRollStepDegrees { get; init; } = 10f;
    public float WheelJoystickImpulse { get; init; } = 0.55f;
    public float JoystickDecayPerSecond { get; init; } = 6.5f;
    public float SystemPulseDurationSeconds { get; init; } = 0.12f;
    public float PostureHoldThresholdSeconds { get; init; } = 0.25f;
    public float VelocitySmoothingHz { get; init; } = 25f;
    public float StandingHeightMeters { get; init; } = 1.65f;
    public float CrouchHeightMeters { get; init; } = 1.13f;
    public float ProneHeightMeters { get; init; } = 0.63f;
    public float CrouchBlendSpeed { get; init; } = 14f;
    public float AimBlendSpeed { get; init; } = 18f;
    public float WristReturnBlendSpeed { get; init; } = 14f;
    public bool DirectRoomLocomotion { get; init; }
    public bool NaturalHandSway { get; init; } = true;
    public bool ShowControllerOverlay { get; init; } = true;
    public float IdleSwayDelaySeconds { get; init; } = 1.5f;
    public float IdleSwayBlendInSeconds { get; init; } = 0.60f;
    public float IdleSwayBlendOutSeconds { get; init; } = 0.08f;
    public Vector3 DefaultHmdPosition { get; init; } = new(0f, 1.65f, 0f);
    public Vector3 LeftHandFpsOffset { get; init; } = new(-0.18f, -0.22f, -0.38f);
    public Vector3 RightHandFpsOffset { get; init; } = new(+0.18f, -0.22f, -0.38f);

    public static MonocleInputOptions FromBindings(MonocleBindingsConfig bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        return new MonocleInputOptions
        {
            MoveSpeedMetersPerSecond = bindings.MoveSpeedMetersPerSecond,
            SprintMultiplier = bindings.SprintMultiplier,
            VerticalSpeedMetersPerSecond = bindings.VerticalSpeedMetersPerSecond,
            MouseLookDegreesPerPixel = bindings.MouseSensitivityDegreesPerPixel,
            FineAimSensitivityMultiplier = bindings.FineAimSensitivityMultiplier,
            HandFineTuneDegreesPerPixel = bindings.HandFineTuneDegreesPerPixel,
            GamepadLookDegreesPerSecond = bindings.GamepadLookDegreesPerSecond,
            GamepadDeadzone = bindings.GamepadDeadzone,
            InvertY = bindings.InvertY,
            DirectRoomLocomotion = bindings.DirectRoomLocomotion,
            NaturalHandSway = bindings.NaturalHandSway,
            ShowControllerOverlay = bindings.ShowControllerOverlay,
        };
    }
}

public readonly record struct KeyMoveState(
    bool Forward,
    bool Backward,
    bool Left,
    bool Right,
    bool Up,
    bool Down,
    bool Sprint,
    bool AltHeld,
    bool CtrlHeld,
    bool CrouchHeld = false,
    bool ProneHeld = false,
    bool TurnLeft = false,
    bool TurnRight = false,
    float? FocusDistanceMeters = null,
    bool? FocusSmoothing = null,
    bool TurnUp = false,
    bool TurnDown = false)
{
    public static KeyMoveState Empty => default;
}

/// <summary>
/// Pure generic OpenVR dual-controller + HMD interaction state machine (v14):
/// - View Mode (default): 1:1 linear HMD mouse-look, symmetric in-frustum hands, zero-jump Tab hand switching, clean reticle-free viewport.
/// - Aim Mode (LeftAlt hold / G toggle): HMD continues 1:1 mouse-look (never locks view or twists wrist); active hand smoothly tucks
///   below the chin strictly outside the 16:9 / 100° HFOV left-eye camera frustum (-IPD/2, -0.14, -0.12) while firing its -37.4° /pose/tip
///   laser cleanly along center gaze with the center reticle visible.
/// - Mouse 360° Active Hand Thumbstick (R hold): pauses HMD look, maps physical mouse displacement onto the active hand's 2D unit-disk joystick.
/// - Wrist 3-Axis Rotate (LeftCtrl hold): pauses HMD look, mouse X/Y rotates active hand Yaw/Pitch, wheel rotates Roll, Ctrl+MMB resets;
///   retains angle on Ctrl release and smoothly returns to neutral on Grip release, Aim Mode entry, or End reset.
/// </summary>
public sealed class MonocleInputController
{
    public const long InjectedOverlayClickWindowMs = PhysicalMouseHookState.DefaultInjectedClickWindowMs;
    public const float AimHandLocalY = -0.14f;
    public const float AimHandLocalZ = -0.12f;
    public const float DefaultRpcPointerAimDistanceMeters = 1.50f;
    public static readonly Vector3 RpcRightHandPointerOffset = new(+0.20f, -0.20f, -0.26f);
    public static readonly Vector3 RpcLeftHandPointerOffset = new(-0.20f, -0.20f, -0.26f);

    private readonly DisplayConfig _displayConfig;
    private MonocleInputOptions _options;

    private MonocleRunMode _runMode;
    private InteractionMode _mode = InteractionMode.Fps;
    private HandSide _activeHand = HandSide.Right;
    private bool _isDriverConnected;
    private bool _cursorCaptured;
    private bool _launchCapturePending;
    private bool _pointerInsideViewport;

    private bool _windowFocused = true;
    private bool _windowMinimized;
    private bool _sceneCompanionFocused;
    private bool _userReleasedCapture;
    private bool _isDashboardOrHomeActive;
    private bool _injectedOverlayBackgroundCaptureLocked;

    private Vector3 _hmdPosition;
    private float _standBaseHeightMeters;
    private PostureState _posture = PostureState.Standing;
    private float _postureOffsetMeters;
    private bool _crouchApiHeld;
    private bool _crouchMoveHeld;
    private bool _crouchKeyDown;
    private float _crouchHoldSeconds;
    private bool _crouchAlreadyActiveOnPress;
    private bool _proneApiHeld;
    private bool _proneMoveHeld;
    private bool _proneKeyDown;
    private float _proneHoldSeconds;
    private bool _proneAlreadyActiveOnPress;

    private float _yawDegrees;
    private float _pitchDegrees;
    private float _rollDegrees;

    // Dual-state View Mode + Aim Mode (LeftAlt hold / G toggle)
    private bool _aimModeHeld;
    private bool _aimModeToggled;
    private float _leftAimModeBlend;
    private float _rightAimModeBlend;

    // Generic R-hold 360° mouse-driven active-hand thumbstick
    private bool _mouseStickHeld;
    private Vector2 _mouseStickVector;

    // Generic LeftCtrl-hold 3-axis wrist rotation with grip-release natural return
    private bool _wristRotateHeld;
    private HandAttitudeOffset _leftAttitude;
    private HandAttitudeOffset _rightAttitude;
    private bool _leftAttitudeReturning;
    private bool _rightAttitudeReturning;

    // RPC-only pointer state (used solely by MonocleAutomationServer aimUv / drag)
    private float _cursorU = 0.5f;
    private float _cursorV = 0.5f;
    private float _focusDistanceMeters;

    private float _idleTimeSeconds;
    private float _swayPhaseSeconds;
    private float _swayBlend;

    private float _keyboardMoveJoystickX;
    private float _keyboardMoveJoystickY;
    private float _keyboardTurnJoystickX;
    private float _keyboardTurnJoystickY;

    private HandSide? _lmbPressedHand;
    private HandSide? _rmbPressedHand;
    private HandSide? _triggerTouchHeldHand;
    private HandSide? _stickClickHeldHand;

    private MutableHandInput _leftManual;
    private MutableHandInput _rightManual;
    private float _leftWheelJoystickY;
    private float _rightWheelJoystickY;
    private float _systemPulseRemaining;
    private HandSide _systemPulseHand = HandSide.Right;

    private GamepadState _gamepadState = GamepadState.Disconnected;
    private bool _gamepadLeftStickAsVrJoystick;
    private bool _prevGamepadGuidePressed;

    private Pose? _leftPoseOverride;
    private Pose? _rightPoseOverride;
    private Quaternion? _hmdRotationOverride;

    private bool _hasPrevPoses;
    private Pose _prevHmdPose;
    private Pose _prevLeftPose;
    private Pose _prevRightPose;
    private Vector3 _hmdLinVel;
    private Vector3 _hmdAngVel;
    private Vector3 _leftLinVel;
    private Vector3 _leftAngVel;
    private Vector3 _rightLinVel;
    private Vector3 _rightAngVel;

    public MonocleInputController(
        DisplayConfig? displayConfig = null,
        MonocleInputOptions? options = null,
        MonocleBindingsConfig? bindings = null,
        MonocleRunMode runMode = MonocleRunMode.Experience)
    {
        _displayConfig = displayConfig ?? DisplayConfig.DefaultWidescreen;
        _options = options ?? (bindings is not null ? MonocleInputOptions.FromBindings(bindings) : new MonocleInputOptions());
        _runMode = runMode;
        _hmdPosition = _options.DefaultHmdPosition;
        _standBaseHeightMeters = Math.Clamp(_hmdPosition.Y, 0.2f, 4.5f);
        _focusDistanceMeters = _options.DefaultFocusDistanceMeters;
    }

    public static Vector3 GetAimHandLocalOffset(float ipdMeters) =>
        new(-0.5f * ipdMeters, AimHandLocalY, AimHandLocalZ);

    public DisplayConfig DisplayConfig => _displayConfig;
    public MonocleInputOptions Options => _options;
    public MonocleRunMode RunMode => _runMode;
    public bool ShouldEnablePhysicalMouseHook => _runMode == MonocleRunMode.Experience;
    public bool AllowsUnrestrictedTestControl => _runMode == MonocleRunMode.Test;
    public InteractionMode Mode => _mode;
    public HandSide ActiveHand => _activeHand;
    public HandSide OffHand => _activeHand == HandSide.Right ? HandSide.Left : HandSide.Right;
    public bool IsDriverConnected => _isDriverConnected;
    public bool IsCursorCaptured => _cursorCaptured;
    public bool IsLaunchCapturePending => _launchCapturePending;
    public bool IsWindowFocused => _windowFocused;
    public bool IsWindowMinimized => _windowMinimized;
    public bool IsSceneCompanionCaptured =>
        _sceneCompanionFocused &&
        _isDriverConnected &&
        !_windowMinimized &&
        !_userReleasedCapture &&
        _mode != InteractionMode.Menu;
    public bool IsInjectedOverlayBackgroundCaptured =>
        _injectedOverlayBackgroundCaptureLocked &&
        _isDriverConnected &&
        !_windowMinimized &&
        !_userReleasedCapture &&
        _mode != InteractionMode.Menu &&
        _cursorCaptured;
    public bool IsInputCaptureActive => _windowFocused || IsSceneCompanionCaptured || IsInjectedOverlayBackgroundCaptured;
    public bool ShouldUsePhysicalRawMouse =>
        _runMode == MonocleRunMode.Experience &&
        _isDriverConnected &&
        IsInputCaptureActive &&
        _cursorCaptured &&
        _mode != InteractionMode.Menu;
    public bool ShouldConfineSystemCursor => ShouldUsePhysicalRawMouse;
    public bool IsDashboardOrHomeActive => _isDashboardOrHomeActive;

    public bool IsAimModeHeld => _aimModeHeld;
    public bool IsAimModeToggled => _aimModeToggled;
    public bool IsAimModeActive => _mode != InteractionMode.Menu && (_aimModeHeld || _aimModeToggled);
    public float AimModeBlend => _activeHand == HandSide.Left ? _leftAimModeBlend : _rightAimModeBlend;
    public float LeftAimModeBlend => _leftAimModeBlend;
    public float RightAimModeBlend => _rightAimModeBlend;

    public bool IsMouseStickHeld => _mouseStickHeld;
    public Vector2 MouseStickVector => _mouseStickVector;

    public bool IsWristRotateHeld => _wristRotateHeld;
    public HandAttitudeOffset LeftHandAttitude => _leftAttitude;
    public HandAttitudeOffset RightHandAttitude => _rightAttitude;
    public HandAttitudeOffset GetHandAttitude(HandSide hand) =>
        hand == HandSide.Left ? _leftAttitude : _rightAttitude;

    public bool ShowControllerOverlay => _options.ShowControllerOverlay;
    public bool GamepadLeftStickAsVrJoystick => _gamepadLeftStickAsVrJoystick;
    public bool DirectRoomLocomotion => _options.DirectRoomLocomotion;
    public bool NaturalHandSwayEnabled => _options.NaturalHandSway;
    public float IdleSwayBlend => _swayBlend;
    public PostureState Posture => _posture;
    public bool IsCrouching => _posture == PostureState.Crouching;
    public bool IsProne => _posture == PostureState.Prone;
    public float StandBaseHeightMeters => _standBaseHeightMeters;
    public float YawDegrees => _yawDegrees;
    public float PitchDegrees => _pitchDegrees;
    public float RollDegrees => _rollDegrees;
    public float CursorU => _cursorU;
    public float CursorV => _cursorV;
    public float FocusDistanceMeters => _focusDistanceMeters;
    public bool IsSystemClickActive => _systemPulseRemaining > 0f;

    public bool ShouldHideSystemCursor =>
        _runMode == MonocleRunMode.Experience &&
        IsInputCaptureActive &&
        _mode != InteractionMode.Menu &&
        ((_isDriverConnected && _cursorCaptured) || _launchCapturePending);

    public void SetRunMode(MonocleRunMode mode)
    {
        if (_runMode == mode)
        {
            return;
        }

        _runMode = mode;
        if (mode == MonocleRunMode.Test)
        {
            _cursorCaptured = false;
            _injectedOverlayBackgroundCaptureLocked = false;
            _launchCapturePending = false;
        }
    }

    public void SetDriverConnected(bool connected)
    {
        if (_isDriverConnected == connected)
        {
            return;
        }

        _isDriverConnected = connected;
        _launchCapturePending = false;
        if (connected)
        {
            if (IsInputCaptureActive && !_userReleasedCapture && _mode != InteractionMode.Menu)
            {
                _cursorCaptured = true;
            }
        }
        else
        {
            _cursorCaptured = false;
            _sceneCompanionFocused = false;
            _userReleasedCapture = false;
            _isDashboardOrHomeActive = false;
            _injectedOverlayBackgroundCaptureLocked = false;
            ClearTransientInputs();
        }
    }

    public void SetDashboardOrHomeActive(bool active)
    {
        if (_isDashboardOrHomeActive == active)
        {
            return;
        }

        _isDashboardOrHomeActive = active;
        if (active)
        {
            ClearPoseOverride(_activeHand);
            NotifyHandActivity();
        }
        else if (_mode != InteractionMode.Pointer)
        {
            _cursorU = 0.5f;
            _cursorV = 0.5f;
            ClearPoseOverride(_activeHand);
        }
    }

    public void ApplyBindingsConfig(MonocleBindingsConfig bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        _options = MonocleInputOptions.FromBindings(bindings);
        if (!_options.NaturalHandSway)
        {
            _idleTimeSeconds = 0f;
        }
    }

    public void SetDirectRoomLocomotion(bool enabled)
    {
        _options = _options with { DirectRoomLocomotion = enabled };
        if (enabled)
        {
            _keyboardMoveJoystickX = 0f;
            _keyboardMoveJoystickY = 0f;
        }
    }

    public void SetNaturalHandSway(bool enabled)
    {
        _options = _options with { NaturalHandSway = enabled };
        if (!enabled)
        {
            _idleTimeSeconds = 0f;
        }
    }

    public bool ToggleNaturalHandSway()
    {
        SetNaturalHandSway(!_options.NaturalHandSway);
        return _options.NaturalHandSway;
    }

    public void SetShowControllerOverlay(bool enabled)
    {
        _options = _options with { ShowControllerOverlay = enabled };
    }

    public bool ToggleControllerOverlay()
    {
        SetShowControllerOverlay(!_options.ShowControllerOverlay);
        return _options.ShowControllerOverlay;
    }

    /// <summary>
    /// LeftAlt momentary Aim Mode: HMD continues 1:1 mouse-look, active hand smoothly tucks below chin
    /// strictly outside the left-eye 16:9 / 100° HFOV frustum, and center reticle becomes visible.
    /// </summary>
    public void SetAimModeHeld(bool held)
    {
        bool next = held && _mode != InteractionMode.Menu;
        if (_aimModeHeld == next)
        {
            return;
        }

        bool wasActive = IsAimModeActive;
        _aimModeHeld = next;
        if (!wasActive && IsAimModeActive)
        {
            OnEnterAimMode();
        }
    }

    /// <summary>
    /// G persistent Aim Mode toggle.
    /// </summary>
    public bool ToggleAimMode()
    {
        SetAimModeToggled(!_aimModeToggled);
        return _aimModeToggled;
    }

    public void SetAimModeToggled(bool toggled)
    {
        bool next = toggled && _mode != InteractionMode.Menu;
        if (_aimModeToggled == next)
        {
            return;
        }

        bool wasActive = IsAimModeActive;
        _aimModeToggled = next;
        if (!wasActive && IsAimModeActive)
        {
            OnEnterAimMode();
        }
    }

    private void OnEnterAimMode()
    {
        // In Aim Mode the laser must always align accurately with the center reticle.
        ResetHandAttitude(_activeHand);
        ClearPoseOverride(_activeHand);
        NotifyHandActivity();
    }

    /// <summary>
    /// R hold: pauses HMD look and routes 2D physical mouse motion to the active hand's 360° thumbstick.
    /// Releasing R immediately zeroes the stick and restores normal mouse-look.
    /// </summary>
    public void SetMouseStickHeld(bool held)
    {
        bool next = held && _mode != InteractionMode.Menu;
        if (_mouseStickHeld == next)
        {
            return;
        }

        _mouseStickHeld = next;
        _mouseStickVector = Vector2.Zero;
        if (next)
        {
            NotifyHandActivity();
        }
    }

    /// <summary>
    /// LeftCtrl hold: pauses HMD look and routes physical mouse X/Y to active hand Yaw/Pitch and wheel to Roll.
    /// Releasing LeftCtrl intentionally retains the current wrist attitude so grabbed objects stay rotated.
    /// </summary>
    public void SetWristRotateHeld(bool held)
    {
        bool next = held && _mode != InteractionMode.Menu;
        if (_wristRotateHeld == next)
        {
            return;
        }

        _wristRotateHeld = next;
        if (next)
        {
            SetAttitudeReturning(_activeHand, false);
            NotifyHandActivity();
        }
    }

    public void SetPosture(PostureState posture)
    {
        _posture = posture;
    }

    public bool ToggleCrouch()
    {
        _posture = _posture == PostureState.Crouching ? PostureState.Standing : PostureState.Crouching;
        return _posture == PostureState.Crouching;
    }

    public void SetCrouchToggled(bool crouched)
    {
        _posture = crouched ? PostureState.Crouching : PostureState.Standing;
    }

    public bool ToggleProne()
    {
        _posture = _posture == PostureState.Prone ? PostureState.Standing : PostureState.Prone;
        return _posture == PostureState.Prone;
    }

    public void SetCrouchKeyHeld(bool held)
    {
        _crouchApiHeld = held;
        UpdateCrouchKeyEdge(_crouchApiHeld || _crouchMoveHeld);
    }

    public void SetProneKeyHeld(bool held)
    {
        _proneApiHeld = held;
        UpdateProneKeyEdge(_proneApiHeld || _proneMoveHeld);
    }

    /// <summary>
    /// Space (Right Primary A): presses Right Primary A and stands up if currently crouching or prone.
    /// </summary>
    public void SetJumpKeyHeld(bool held)
    {
        if (held && _posture != PostureState.Standing)
        {
            _posture = PostureState.Standing;
        }
        SetHandButton(HandSide.Right, ControllerButton.Primary, held);
    }

    public void ResetHeight()
    {
        _standBaseHeightMeters = Math.Clamp(_options.StandingHeightMeters, 0.2f, 4.5f);
        _posture = PostureState.Standing;
        _postureOffsetMeters = 0f;
        _crouchApiHeld = false;
        _crouchMoveHeld = false;
        _crouchKeyDown = false;
        _crouchHoldSeconds = 0f;
        _proneApiHeld = false;
        _proneMoveHeld = false;
        _proneKeyDown = false;
        _proneHoldSeconds = 0f;
        _hmdPosition.Y = _standBaseHeightMeters;
    }

    public void SetPointerInsideViewport(bool inside)
    {
        _pointerInsideViewport = inside;
    }

    public void SetWindowFocused(bool focused, bool recentInjectedOverlayClick = false)
    {
        _windowFocused = focused;
        if (focused)
        {
            _sceneCompanionFocused = false;
            _injectedOverlayBackgroundCaptureLocked = false;
        }
        else
        {
            if (recentInjectedOverlayClick)
            {
                TryLatchInjectedOverlayBackgroundCapture();
            }

            if (!IsSceneCompanionCaptured && !IsInjectedOverlayBackgroundCaptured)
            {
                _cursorCaptured = false;
                ClearTransientInputs();
            }
        }
    }

    public void SetWindowMinimized(bool minimized)
    {
        if (_windowMinimized == minimized)
        {
            return;
        }

        _windowMinimized = minimized;
        if (minimized)
        {
            _injectedOverlayBackgroundCaptureLocked = false;
            _cursorCaptured = false;
            ClearTransientInputs();
        }
    }

    public void SetSceneCompanionFocused(bool focused, bool recentInjectedOverlayClick = false)
    {
        if (_sceneCompanionFocused == focused)
        {
            return;
        }

        _sceneCompanionFocused = focused;
        if (focused)
        {
            if (_isDriverConnected && !_windowMinimized && !_userReleasedCapture && _mode != InteractionMode.Menu)
            {
                _cursorCaptured = true;
            }
        }
        else if (!_windowFocused)
        {
            if (recentInjectedOverlayClick)
            {
                TryLatchInjectedOverlayBackgroundCapture();
            }

            if (!IsInjectedOverlayBackgroundCaptured)
            {
                _cursorCaptured = false;
                ClearTransientInputs();
            }
        }
    }

    private void TryLatchInjectedOverlayBackgroundCapture()
    {
        if (_isDriverConnected &&
            !_windowMinimized &&
            !_userReleasedCapture &&
            _mode != InteractionMode.Menu &&
            _cursorCaptured)
        {
            _injectedOverlayBackgroundCaptureLocked = true;
        }
    }

    /// <summary>
    /// Clears all momentary controller inputs, triggers, grips, mouse-stick, momentary aim/wrist holds,
    /// and wheel joystick impulses without altering HMD or persistent posture.
    /// </summary>
    public void ClearTransientInputs()
    {
        _aimModeHeld = false;
        _mouseStickHeld = false;
        _mouseStickVector = Vector2.Zero;
        _wristRotateHeld = false;
        _crouchApiHeld = false;
        _crouchMoveHeld = false;
        _crouchKeyDown = false;
        _proneApiHeld = false;
        _proneMoveHeld = false;
        _proneKeyDown = false;
        _keyboardMoveJoystickX = 0f;
        _keyboardMoveJoystickY = 0f;
        _keyboardTurnJoystickX = 0f;
        _keyboardTurnJoystickY = 0f;
        _lmbPressedHand = null;
        _rmbPressedHand = null;
        _triggerTouchHeldHand = null;
        _stickClickHeldHand = null;
        _leftManual = default;
        _rightManual = default;
        _leftWheelJoystickY = 0f;
        _rightWheelJoystickY = 0f;
        _systemPulseRemaining = 0f;
        _gamepadState = GamepadState.Disconnected;
        _prevGamepadGuidePressed = false;
    }

    public void SetMode(InteractionMode mode)
    {
        if (_mode == mode)
        {
            return;
        }

        _mode = mode;
        _leftPoseOverride = null;
        _rightPoseOverride = null;

        if (mode == InteractionMode.Menu)
        {
            _cursorCaptured = false;
            _injectedOverlayBackgroundCaptureLocked = false;
            ClearTransientInputs();
        }
        else if (mode == InteractionMode.Fps)
        {
            _cursorCaptured = _isDriverConnected && IsInputCaptureActive && !_userReleasedCapture;
            _cursorU = 0.5f;
            _cursorV = 0.5f;
        }
        else
        {
            _cursorCaptured = _isDriverConnected && IsInputCaptureActive && !_userReleasedCapture;
        }
    }

    public InteractionMode ToggleMode()
    {
        SetMode(_mode == InteractionMode.Fps ? InteractionMode.Pointer : InteractionMode.Fps);
        return _mode;
    }

    public HandSide ToggleActiveHand()
    {
        HandSide next = _activeHand == HandSide.Right ? HandSide.Left : HandSide.Right;
        SetActiveHand(next);
        return _activeHand;
    }

    public void SetActiveHand(HandSide side)
    {
        if (_activeHand != side)
        {
            _activeHand = side;
            if (_mouseStickHeld)
            {
                _mouseStickVector = Vector2.Zero;
            }
            if (IsAimModeActive)
            {
                ResetHandAttitude(side);
            }
            ClearPoseOverride(_activeHand);
            NotifyHandActivity();
        }
    }

    public void SetGamepadLeftStickAsVrJoystick(bool enabled)
    {
        _gamepadLeftStickAsVrJoystick = enabled;
    }

    public void SetGamepadState(GamepadState state)
    {
        if (!IsInputCaptureActive)
        {
            _gamepadState = GamepadState.Disconnected;
            _prevGamepadGuidePressed = false;
            return;
        }

        _gamepadState = state;
        bool guideDown = state.Connected && (state.Buttons & GamepadButtons.Guide) != 0;
        if (guideDown && !_prevGamepadGuidePressed)
        {
            TriggerSystemMenuPulse();
        }
        _prevGamepadGuidePressed = guideDown;
    }

    public void BeginLaunchCapture()
    {
        if (!_isDriverConnected && _mode != InteractionMode.Menu)
        {
            _userReleasedCapture = false;
            _launchCapturePending = true;
        }
    }

    public void CancelLaunchCapture()
    {
        _launchCapturePending = false;
    }

    public void ReleaseCapture()
    {
        _userReleasedCapture = true;
        _cursorCaptured = false;
        _injectedOverlayBackgroundCaptureLocked = false;
        _launchCapturePending = false;
        ClearTransientInputs();
    }

    public void CaptureCursor()
    {
        _userReleasedCapture = false;
        if (_isDriverConnected && IsInputCaptureActive && _mode != InteractionMode.Menu)
        {
            _cursorCaptured = true;
        }
    }

    public void TriggerSystemMenuPulse(float? durationSeconds = null, HandSide? hand = null)
    {
        float duration = durationSeconds ?? _options.SystemPulseDurationSeconds;
        _systemPulseHand = hand ?? HandSide.Left;
        _systemPulseRemaining = Math.Max(_systemPulseRemaining, Math.Max(0.01f, duration));
        NotifyHandActivity();
    }

    public void SetHmdPose(Vector3 position, float yawDegrees, float pitchDegrees, float rollDegrees = 0f)
    {
        _hmdPosition = position;
        _standBaseHeightMeters = Math.Clamp(position.Y - _postureOffsetMeters, 0.2f, 4.5f);
        _yawDegrees = NormalizeYaw(yawDegrees);
        _pitchDegrees = Math.Clamp(pitchDegrees, -_options.MaxPitchDegrees, _options.MaxPitchDegrees);
        _rollDegrees = Math.Clamp(rollDegrees, -180f, 180f);
        _hmdRotationOverride = null;
    }

    public void SetHmdPose(Vector3 position, Quaternion rotation)
    {
        _hmdPosition = position;
        _standBaseHeightMeters = Math.Clamp(position.Y - _postureOffsetMeters, 0.2f, 4.5f);
        _hmdRotationOverride = Quaternion.Normalize(rotation);
    }

    public void SetHandAttitude(HandSide hand, HandAttitudeOffset attitude)
    {
        var clamped = new HandAttitudeOffset(
            RollDegrees: Math.Clamp(attitude.RollDegrees, -180f, 180f),
            PitchDegrees: Math.Clamp(attitude.PitchDegrees, -_options.MaxWristPitchDegrees, _options.MaxWristPitchDegrees),
            YawDegrees: Math.Clamp(attitude.YawDegrees, -_options.MaxWristYawDegrees, _options.MaxWristYawDegrees));
        if (hand == HandSide.Left)
        {
            _leftAttitude = clamped;
            _leftAttitudeReturning = false;
        }
        else
        {
            _rightAttitude = clamped;
            _rightAttitudeReturning = false;
        }
        ClearPoseOverride(hand);
        NotifyHandActivity();
    }

    public void ApplyTestBenchPreset(HandSide hand, string presetName)
    {
        switch (presetName.Trim().ToLowerInvariant())
        {
            case "watch_check":
            case "watch":
                float yawSign = hand == HandSide.Left ? 1f : -1f;
                SetHandAttitude(hand, new HandAttitudeOffset(RollDegrees: -72f * yawSign, PitchDegrees: 28f, YawDegrees: 35f * yawSign));
                break;
            case "neutral":
            case "reset":
            default:
                ResetHandAttitude(hand);
                break;
        }
    }

    public void SetHandPoseOverride(HandSide hand, Pose? worldPose)
    {
        if (hand == HandSide.Left)
        {
            _leftPoseOverride = worldPose;
        }
        else
        {
            _rightPoseOverride = worldPose;
        }

        if (worldPose.HasValue)
        {
            NotifyHandActivity();
        }
    }

    /// <summary>
    /// RPC automation helper (`monocle.aimWorld`): aims the specified hand's /pose/tip ray
    /// directly through <paramref name="worldPoint"/> via exact Oculus Touch T_tip_local^-1 math.
    /// </summary>
    public Pose AimWorldPoint(Vector3 worldPoint, HandSide? hand = null)
    {
        NotifyHandActivity();
        HandSide targetHand = hand ?? _activeHand;
        Pose hmdPose = BuildHmdPose(includeVelocity: false);
        ProjectedPoint projected = MonocleProjection.ProjectWorldToNormalized(worldPoint, hmdPose, _displayConfig, EyeSide.Left);

        if (projected.IsInFront && targetHand == _activeHand)
        {
            if (projected.U is >= 0f and <= 1f && projected.V is >= 0f and <= 1f)
            {
                _cursorU = projected.U;
                _cursorV = projected.V;
            }
            SetFocusDistance(projected.DepthMeters);
        }

        Vector3 localAnchor = targetHand == HandSide.Left ? _options.LeftHandFpsOffset : _options.RightHandFpsOffset;
        Vector3 tipPos = hmdPose.Position + Vector3.Transform(localAnchor, hmdPose.Rotation);
        if (Vector3.DistanceSquared(worldPoint, tipPos) < 1e-4f)
        {
            worldPoint = tipPos + hmdPose.Forward * 0.5f;
        }

        Quaternion tipRot = MonocleProjection.ComputeHandAimRotation(tipPos, worldPoint, hmdPose.Up);
        Pose solvedRoot = ControllerProfileOffsets.OculusTouch.SolveRootPoseFromTipPose(new Pose(tipPos, tipRot, true), targetHand);
        SetHandPoseOverride(targetHand, solvedRoot);
        return solvedRoot;
    }

    /// <summary>
    /// RPC automation helper (`monocle.aimUv` / `monocle.drag`).
    /// </summary>
    public void SetPointerNormalized(float u, float v)
    {
        _cursorU = Math.Clamp(u, 0f, 1f);
        _cursorV = Math.Clamp(v, 0f, 1f);
        ClearPoseOverride(_activeHand);
        if (_mode == InteractionMode.Pointer)
        {
            NotifyHandActivity();
        }
    }

    public void SetTriggerTouchHeld(bool held)
    {
        if (held)
        {
            _triggerTouchHeldHand = _activeHand;
            SetHandButton(_activeHand, ControllerButton.TriggerTouch, true);
        }
        else
        {
            HandSide target = _triggerTouchHeldHand ?? _activeHand;
            _triggerTouchHeldHand = null;
            SetHandButton(target, ControllerButton.TriggerTouch, false);
        }
    }

    /// <summary>
    /// MMB Stick Click on the active hand; when LeftCtrl (WristRotate) is held,
    /// pressing MMB immediately resets the active hand's 3-axis wrist rotation to neutral.
    /// </summary>
    public void SetStickClickHeld(bool held)
    {
        if (held)
        {
            if (_wristRotateHeld)
            {
                ResetActiveHandAttitude();
                return;
            }

            _stickClickHeldHand = _activeHand;
            SetHandButton(_activeHand, ControllerButton.Joystick, true);
        }
        else if (_stickClickHeldHand.HasValue)
        {
            HandSide target = _stickClickHeldHand.Value;
            _stickClickHeldHand = null;
            SetHandButton(target, ControllerButton.Joystick, false);
        }
    }

    public void SetFocusDistance(float meters)
    {
        if (float.IsFinite(meters) && meters > _options.MinFocusDistanceMeters)
        {
            _focusDistanceMeters = Math.Clamp(meters, _options.MinFocusDistanceMeters, _options.MaxFocusDistanceMeters);
        }
        else
        {
            _focusDistanceMeters = float.PositiveInfinity;
        }
    }

    public void ApplyMouseDelta(float deltaX, float deltaY, bool altHeld = false)
    {
        _ = altHeld;
        if (!IsInputCaptureActive || _mode == InteractionMode.Menu || !_cursorCaptured)
        {
            return;
        }

        if (MathF.Abs(deltaX) < 1e-6f && MathF.Abs(deltaY) < 1e-6f)
        {
            return;
        }

        float ySign = _options.InvertY ? -1f : 1f;

        // 1. Generic R-hold 360° mouse-driven active-hand thumbstick (pauses HMD look)
        if (_mouseStickHeld)
        {
            float scale = 1f / MathF.Max(20f, _options.MouseStickPixelsPerUnit);
            Vector2 nextStick = new(
                _mouseStickVector.X + deltaX * scale,
                _mouseStickVector.Y - deltaY * scale);
            float len = nextStick.Length();
            if (len > 1f)
            {
                nextStick /= len;
            }
            _mouseStickVector = nextStick;
            NotifyHandActivity();
            return;
        }

        // 2. Generic LeftCtrl-hold 3-axis wrist rotation (pauses HMD look; retains angle on release)
        if (_wristRotateHeld)
        {
            float wristSens = _options.HandFineTuneDegreesPerPixel;
            ref HandAttitudeOffset att = ref GetAttitudeRef(_activeHand);
            att = att with
            {
                YawDegrees = Math.Clamp(att.YawDegrees - deltaX * wristSens, -_options.MaxWristYawDegrees, _options.MaxWristYawDegrees),
                PitchDegrees = Math.Clamp(att.PitchDegrees - deltaY * ySign * wristSens, -_options.MaxWristPitchDegrees, _options.MaxWristPitchDegrees),
            };
            SetAttitudeReturning(_activeHand, false);
            ClearPoseOverride(_activeHand);
            NotifyHandActivity();
            return;
        }

        // 3. View Mode & Aim Mode both use 1:1 linear HMD Yaw/Pitch mouse-look (never lock HMD in Aim Mode!)
        float sens = _options.MouseLookDegreesPerPixel;
        _yawDegrees = NormalizeYaw(_yawDegrees - deltaX * sens);
        _pitchDegrees = Math.Clamp(
            _pitchDegrees - deltaY * ySign * sens,
            -_options.MaxPitchDegrees,
            _options.MaxPitchDegrees);
        if (_mode != InteractionMode.Pointer)
        {
            _cursorU = 0.5f;
            _cursorV = 0.5f;
        }
        ClearPoseOverride(_activeHand);
    }

    public void SetLeftMouseButton(bool pressed)
    {
        if (pressed)
        {
            _lmbPressedHand = _activeHand;
            SetHandTrigger(_activeHand, 1f);
        }
        else
        {
            HandSide targetHand = _lmbPressedHand ?? _activeHand;
            _lmbPressedHand = null;
            SetHandTrigger(targetHand, 0f);
        }
    }

    public void SetRightMouseButton(bool pressed)
    {
        if (pressed)
        {
            _rmbPressedHand = _activeHand;
            SetHandGrip(_activeHand, 1f);
        }
        else
        {
            HandSide targetHand = _rmbPressedHand ?? _activeHand;
            _rmbPressedHand = null;
            SetHandGrip(targetHand, 0f);
        }
    }

    public void ResetActiveHandAttitude() => ResetHandAttitude(_activeHand);

    public void ResetHandAttitude(HandSide? hand = null)
    {
        HandSide target = hand ?? _activeHand;
        if (target == HandSide.Left)
        {
            _leftAttitude = default;
            _leftAttitudeReturning = false;
        }
        else
        {
            _rightAttitude = default;
            _rightAttitudeReturning = false;
        }

        ClearPoseOverride(target);
        NotifyHandActivity();
    }

    public void SetGripButton(bool pressed) => SetHandGrip(_activeHand, pressed ? 1f : 0f);
    public void SetMenuButton(bool pressed) => SetHandButton(_activeHand, ControllerButton.Menu, pressed);
    public void SetPrimaryButton(bool pressed) => SetHandButton(_activeHand, ControllerButton.Primary, pressed);
    public void SetSecondaryButton(bool pressed) => SetHandButton(_activeHand, ControllerButton.Secondary, pressed);
    public void SetJoystickClick(bool pressed) => SetHandButton(_activeHand, ControllerButton.Joystick, pressed);

    public void SetHandTrigger(HandSide hand, float value)
    {
        ref MutableHandInput target = ref GetManualInputRef(hand);
        float clamped = Math.Clamp(value, 0f, 1f);
        target.Trigger = clamped;
        target.TriggerClick = clamped >= 0.9f;
        target.TriggerTouch = clamped > 0.05f;
        if (clamped > 0.05f) NotifyHandActivity();
    }

    public void SetHandGrip(HandSide hand, float value)
    {
        ref MutableHandInput target = ref GetManualInputRef(hand);
        bool wasHeld = target.Grip > 0.05f;
        float clamped = Math.Clamp(value, 0f, 1f);
        target.Grip = clamped;
        target.GripClick = clamped >= 0.9f;
        target.GripTouch = clamped > 0.05f;

        if (clamped > 0.05f)
        {
            SetAttitudeReturning(hand, false);
            NotifyHandActivity();
        }
        else if (wasHeld && HasNonZeroAttitude(GetHandAttitude(hand)))
        {
            // Natural empty-hand auto-return after releasing a grabbed object.
            SetAttitudeReturning(hand, true);
        }
    }

    public void SetHandJoystick(HandSide hand, float x, float y)
    {
        ref MutableHandInput target = ref GetManualInputRef(hand);
        target.JoystickX = Math.Clamp(x, -1f, 1f);
        target.JoystickY = Math.Clamp(y, -1f, 1f);
        target.JoystickTouch = MathF.Abs(target.JoystickX) > 0.01f || MathF.Abs(target.JoystickY) > 0.01f;
        if (target.JoystickTouch) NotifyHandActivity();
    }

    public void SetHandButton(HandSide hand, ControllerButton button, bool pressed)
    {
        ref MutableHandInput target = ref GetManualInputRef(hand);
        switch (button)
        {
            case ControllerButton.System: target.SystemClick = pressed; break;
            case ControllerButton.Menu: target.MenuClick = pressed; break;
            case ControllerButton.Primary: target.PrimaryClick = pressed; if (pressed) target.PrimaryTouch = true; break;
            case ControllerButton.Secondary: target.SecondaryClick = pressed; if (pressed) target.SecondaryTouch = true; break;
            case ControllerButton.Joystick: target.JoystickClick = pressed; if (pressed) target.JoystickTouch = true; break;
            case ControllerButton.Trigger:
                target.TriggerClick = pressed;
                target.Trigger = pressed ? 1f : 0f;
                target.TriggerTouch = pressed;
                break;
            case ControllerButton.Grip:
            {
                bool wasHeld = target.Grip > 0.05f || target.GripClick;
                target.GripClick = pressed;
                target.Grip = pressed ? 1f : 0f;
                target.GripTouch = pressed;
                if (pressed)
                {
                    SetAttitudeReturning(hand, false);
                }
                else if (wasHeld && HasNonZeroAttitude(GetHandAttitude(hand)))
                {
                    SetAttitudeReturning(hand, true);
                }
                break;
            }
            case ControllerButton.ThumbRestTouch: target.ThumbRestTouch = pressed; break;
            case ControllerButton.TriggerTouch: target.TriggerTouch = pressed; break;
            case ControllerButton.GripTouch: target.GripTouch = pressed; break;
            case ControllerButton.PrimaryTouch: target.PrimaryTouch = pressed; break;
            case ControllerButton.SecondaryTouch: target.SecondaryTouch = pressed; break;
            case ControllerButton.JoystickTouch: target.JoystickTouch = pressed; break;
        }

        if (pressed) NotifyHandActivity();
    }

    public void SetHandFingerCurls(HandSide hand, FingerCurls curls)
    {
        ref MutableHandInput target = ref GetManualInputRef(hand);
        target.FingerCurls = new FingerCurls(
            Thumb: Math.Clamp(curls.Thumb, 0f, 1f),
            Index: Math.Clamp(curls.Index, 0f, 1f),
            Middle: Math.Clamp(curls.Middle, 0f, 1f),
            Ring: Math.Clamp(curls.Ring, 0f, 1f),
            Pinky: Math.Clamp(curls.Pinky, 0f, 1f),
            Explicit: curls.Explicit);
        if (curls.Explicit) NotifyHandActivity();
    }

    public void SetHandInput(HandSide hand, ControllerInputState input)
    {
        ref MutableHandInput target = ref GetManualInputRef(hand);
        target = MutableHandInput.FromState(input);
        if (HasActiveManualInput(in target)) NotifyHandActivity();
    }

    public void ApplyMouseWheel(float wheelNotches, bool ctrlHeld, HandSide? hand = null) =>
        ApplyMouseWheel(wheelNotches, ctrlHeld, altHeld: false, hand: hand);

    public void ApplyMouseWheel(float wheelNotches, bool ctrlHeld, bool altHeld, HandSide? hand = null)
    {
        _ = altHeld;
        if (MathF.Abs(wheelNotches) < 1e-6f)
        {
            return;
        }

        NotifyHandActivity();
        HandSide targetHand = hand ?? _activeHand;

        if (_wristRotateHeld || ctrlHeld)
        {
            ref HandAttitudeOffset att = ref GetAttitudeRef(targetHand);
            att = att with
            {
                RollDegrees = Math.Clamp(att.RollDegrees + wheelNotches * _options.WheelRollStepDegrees, -180f, 180f),
            };
            SetAttitudeReturning(targetHand, false);
            ClearPoseOverride(targetHand);
        }
        else
        {
            if (targetHand == HandSide.Left)
            {
                _leftWheelJoystickY = Math.Clamp(_leftWheelJoystickY + wheelNotches * _options.WheelJoystickImpulse, -1f, 1f);
            }
            else
            {
                _rightWheelJoystickY = Math.Clamp(_rightWheelJoystickY + wheelNotches * _options.WheelJoystickImpulse, -1f, 1f);
            }
        }
    }

    public void Reset()
    {
        _hmdPosition = _options.DefaultHmdPosition;
        _standBaseHeightMeters = Math.Clamp(_options.StandingHeightMeters, 0.2f, 4.5f);
        _posture = PostureState.Standing;
        _postureOffsetMeters = 0f;
        _crouchApiHeld = false;
        _crouchMoveHeld = false;
        _crouchKeyDown = false;
        _crouchHoldSeconds = 0f;
        _proneApiHeld = false;
        _proneMoveHeld = false;
        _proneKeyDown = false;
        _proneHoldSeconds = 0f;
        _yawDegrees = 0f;
        _pitchDegrees = 0f;
        _rollDegrees = 0f;
        _aimModeHeld = false;
        _aimModeToggled = false;
        _leftAimModeBlend = 0f;
        _rightAimModeBlend = 0f;
        _mouseStickHeld = false;
        _mouseStickVector = Vector2.Zero;
        _wristRotateHeld = false;
        _leftAttitude = default;
        _rightAttitude = default;
        _leftAttitudeReturning = false;
        _rightAttitudeReturning = false;
        _cursorU = 0.5f;
        _cursorV = 0.5f;
        _focusDistanceMeters = _options.DefaultFocusDistanceMeters;
        _isDashboardOrHomeActive = false;
        _idleTimeSeconds = 0f;
        _swayBlend = 0f;
        _keyboardMoveJoystickX = 0f;
        _keyboardMoveJoystickY = 0f;
        _keyboardTurnJoystickX = 0f;
        _keyboardTurnJoystickY = 0f;
        _lmbPressedHand = null;
        _rmbPressedHand = null;
        _triggerTouchHeldHand = null;
        _stickClickHeldHand = null;
        _leftManual = default;
        _rightManual = default;
        _leftWheelJoystickY = 0f;
        _rightWheelJoystickY = 0f;
        _systemPulseRemaining = 0f;
        _gamepadState = GamepadState.Disconnected;
        _prevGamepadGuidePressed = false;
        _leftPoseOverride = null;
        _rightPoseOverride = null;
        _hmdRotationOverride = null;
        _hasPrevPoses = false;
        _hmdLinVel = Vector3.Zero;
        _hmdAngVel = Vector3.Zero;
        _leftLinVel = Vector3.Zero;
        _leftAngVel = Vector3.Zero;
        _rightLinVel = Vector3.Zero;
        _rightAngVel = Vector3.Zero;
    }

    public static Vector2 ApplyRadialDeadzone(float x, float y, float deadzone)
    {
        float d = Math.Clamp(deadzone, 0f, 0.99f);
        float lenSq = x * x + y * y;
        if (lenSq <= d * d || lenSq < 1e-12f)
        {
            return Vector2.Zero;
        }

        float len = MathF.Sqrt(lenSq);
        float scaled = Math.Clamp((len - d) / (1f - d), 0f, 1f);
        return new Vector2(x / len * scaled, y / len * scaled);
    }

    public MonocleSnapshot Step(float deltaSeconds, KeyMoveState moveState, GamepadState? gamepadOverride = null)
    {
        float dt = Math.Clamp(deltaSeconds, 0f, 0.25f);

        if (moveState.FocusDistanceMeters.HasValue)
        {
            SetFocusDistance(moveState.FocusDistanceMeters.Value);
        }

        if (_systemPulseRemaining > 0f)
        {
            _systemPulseRemaining = MathF.Max(0f, _systemPulseRemaining - dt);
        }

        if (gamepadOverride.HasValue)
        {
            SetGamepadState(gamepadOverride.Value);
        }

        KeyMoveState effectiveMove = IsInputCaptureActive ? moveState : KeyMoveState.Empty;
        GamepadState pad = IsInputCaptureActive && _gamepadState.Connected ? _gamepadState : GamepadState.Disconnected;

        // 1. Gamepad right-stick and optional gyro look rotation
        if (pad.Connected && dt > 0f && !_mouseStickHeld && !_wristRotateHeld)
        {
            Vector2 rightStick = ApplyRadialDeadzone(pad.RightStickX, pad.RightStickY, _options.GamepadDeadzone);
            float ySign = _options.InvertY ? -1f : 1f;
            if (rightStick.LengthSquared() > 0f)
            {
                _yawDegrees = NormalizeYaw(_yawDegrees - rightStick.X * _options.GamepadLookDegreesPerSecond * dt);
                _pitchDegrees = Math.Clamp(
                    _pitchDegrees + rightStick.Y * ySign * _options.GamepadLookDegreesPerSecond * dt,
                    -_options.MaxPitchDegrees,
                    _options.MaxPitchDegrees);
            }

            if (MathF.Abs(pad.GyroYaw) > 1e-5f || MathF.Abs(pad.GyroPitch) > 1e-5f)
            {
                _yawDegrees = NormalizeYaw(_yawDegrees + pad.GyroYaw * dt);
                _pitchDegrees = Math.Clamp(
                    _pitchDegrees + pad.GyroPitch * ySign * dt,
                    -_options.MaxPitchDegrees,
                    _options.MaxPitchDegrees);
            }
        }

        // 2. WASD locomotion (Left Stick by default, or Direct Room Translation) + Arrow keys (Right Stick)
        float keyForward = (effectiveMove.Forward ? 1f : 0f) - (effectiveMove.Backward ? 1f : 0f);
        float keyRight = (effectiveMove.Right ? 1f : 0f) - (effectiveMove.Left ? 1f : 0f);
        float moveUp = (effectiveMove.Up ? 1f : 0f) - (effectiveMove.Down ? 1f : 0f);
        Vector2 turnJoy = new(
            (effectiveMove.TurnRight ? 1f : 0f) - (effectiveMove.TurnLeft ? 1f : 0f),
            (effectiveMove.TurnUp ? 1f : 0f) - (effectiveMove.TurnDown ? 1f : 0f));
        float turnJoyLen = turnJoy.Length();
        if (turnJoyLen > 1f)
        {
            turnJoy /= turnJoyLen;
        }
        _keyboardTurnJoystickX = turnJoy.X;
        _keyboardTurnJoystickY = turnJoy.Y;

        float roomForward = 0f;
        float roomRight = 0f;

        if (_options.DirectRoomLocomotion)
        {
            _keyboardMoveJoystickX = 0f;
            _keyboardMoveJoystickY = 0f;
            roomForward += keyForward;
            roomRight += keyRight;
        }
        else
        {
            Vector2 joy = new(keyRight, keyForward);
            float joyLen = joy.Length();
            if (joyLen > 1f)
            {
                joy /= joyLen;
            }
            _keyboardMoveJoystickX = joy.X;
            _keyboardMoveJoystickY = joy.Y;
        }

        if (pad.Connected && !_gamepadLeftStickAsVrJoystick)
        {
            Vector2 leftStick = ApplyRadialDeadzone(pad.LeftStickX, pad.LeftStickY, _options.GamepadDeadzone);
            roomRight += leftStick.X;
            roomForward += leftStick.Y;
        }

        float speed = _options.MoveSpeedMetersPerSecond * (effectiveMove.Sprint ? _options.SprintMultiplier : 1f);
        if (MathF.Abs(roomForward) > 1e-5f || MathF.Abs(roomRight) > 1e-5f)
        {
            Quaternion yawOnly = MonocleProjection.CreateRotationFromYawPitch(_yawDegrees, 0f);
            Vector3 flatForward = Vector3.Transform(-Vector3.UnitZ, yawOnly);
            Vector3 flatRight = Vector3.Transform(Vector3.UnitX, yawOnly);
            Vector3 horizontal = flatForward * roomForward + flatRight * roomRight;
            float mag = horizontal.Length();
            if (mag > 1f)
            {
                horizontal /= mag;
            }
            _hmdPosition += horizontal * (speed * dt);
        }

        // 3. Playspace vertical height (PageUp/PageDown) + Crouch (C) / Prone (Z) posture damping
        if (MathF.Abs(moveUp) > 1e-5f)
        {
            float vSpeed = _options.VerticalSpeedMetersPerSecond * (effectiveMove.Sprint ? _options.SprintMultiplier : 1f);
            _standBaseHeightMeters = Math.Clamp(_standBaseHeightMeters + moveUp * vSpeed * dt, 0.2f, 4.5f);
        }

        _crouchMoveHeld = effectiveMove.CrouchHeld;
        _proneMoveHeld = effectiveMove.ProneHeld;
        UpdateCrouchKeyEdge(_crouchApiHeld || _crouchMoveHeld);
        UpdateProneKeyEdge(_proneApiHeld || _proneMoveHeld);
        if (_crouchKeyDown) _crouchHoldSeconds += dt;
        if (_proneKeyDown) _proneHoldSeconds += dt;

        float targetPostureOffset = _posture switch
        {
            PostureState.Crouching => _options.CrouchHeightMeters - _options.StandingHeightMeters,
            PostureState.Prone => _options.ProneHeightMeters - _options.StandingHeightMeters,
            _ => 0f,
        };

        if (dt > 0f && MathF.Abs(_postureOffsetMeters - targetPostureOffset) > 1e-5f)
        {
            float postureAlpha = 1f - MathF.Exp(-MathF.Max(1f, _options.CrouchBlendSpeed) * dt);
            _postureOffsetMeters += (targetPostureOffset - _postureOffsetMeters) * postureAlpha;
            if (MathF.Abs(_postureOffsetMeters - targetPostureOffset) < 1e-4f)
            {
                _postureOffsetMeters = targetPostureOffset;
            }
        }

        _hmdPosition.Y = Math.Clamp(_standBaseHeightMeters + _postureOffsetMeters, 0.2f, 4.5f);

        // 4. Spring-back decay for wheel-driven joystick axes
        DecayWheelAxis(ref _leftWheelJoystickY, dt);
        DecayWheelAxis(ref _rightWheelJoystickY, dt);

        // 5. Smooth Aim Mode blend, wrist auto-return after Grip release, and natural idle sway
        UpdateHandPoseBlends(dt);
        UpdateIdleSway(dt, pad);

        // 6. Compute poses and differentiate smoothed linear/angular velocities
        ComputeRawPoses(out Pose rawHmd, out Pose rawLeft, out Pose rawRight);
        UpdateVelocities(dt, rawHmd, rawLeft, rawRight);

        return BuildSnapshotFromPoses(rawHmd, rawLeft, rawRight);
    }

    public MonocleSnapshot GetSnapshot()
    {
        ComputeRawPoses(out Pose rawHmd, out Pose rawLeft, out Pose rawRight);
        return BuildSnapshotFromPoses(rawHmd, rawLeft, rawRight);
    }

    private void UpdateCrouchKeyEdge(bool isDown)
    {
        if (isDown && !_crouchKeyDown)
        {
            _crouchKeyDown = true;
            _crouchHoldSeconds = 0f;
            _crouchAlreadyActiveOnPress = _posture == PostureState.Crouching;
            _posture = _crouchAlreadyActiveOnPress ? PostureState.Standing : PostureState.Crouching;
        }
        else if (!isDown && _crouchKeyDown)
        {
            _crouchKeyDown = false;
            if (!_crouchAlreadyActiveOnPress &&
                _crouchHoldSeconds >= _options.PostureHoldThresholdSeconds &&
                _posture == PostureState.Crouching)
            {
                _posture = PostureState.Standing;
            }
            _crouchAlreadyActiveOnPress = false;
            _crouchHoldSeconds = 0f;
        }
    }

    private void UpdateProneKeyEdge(bool isDown)
    {
        if (isDown && !_proneKeyDown)
        {
            _proneKeyDown = true;
            _proneHoldSeconds = 0f;
            _proneAlreadyActiveOnPress = _posture == PostureState.Prone;
            _posture = _proneAlreadyActiveOnPress ? PostureState.Standing : PostureState.Prone;
        }
        else if (!isDown && _proneKeyDown)
        {
            _proneKeyDown = false;
            if (!_proneAlreadyActiveOnPress &&
                _proneHoldSeconds >= _options.PostureHoldThresholdSeconds &&
                _posture == PostureState.Prone)
            {
                _posture = PostureState.Standing;
            }
            _proneAlreadyActiveOnPress = false;
            _proneHoldSeconds = 0f;
        }
    }

    private void UpdateHandPoseBlends(float dt)
    {
        if (dt <= 0f)
        {
            return;
        }

        float aimAlpha = 1f - MathF.Exp(-MathF.Max(1f, _options.AimBlendSpeed) * dt);
        bool leftAiming = IsAimModeActive && _activeHand == HandSide.Left;
        bool rightAiming = IsAimModeActive && _activeHand == HandSide.Right;
        _leftAimModeBlend = MoveBlend(_leftAimModeBlend, leftAiming ? 1f : 0f, aimAlpha);
        _rightAimModeBlend = MoveBlend(_rightAimModeBlend, rightAiming ? 1f : 0f, aimAlpha);

        float wristReturnAlpha = 1f - MathF.Exp(-MathF.Max(1f, _options.WristReturnBlendSpeed) * dt);
        if (_leftAttitudeReturning && !(_wristRotateHeld && _activeHand == HandSide.Left))
        {
            _leftAttitude = DampAttitudeToZero(_leftAttitude, wristReturnAlpha);
            if (!HasNonZeroAttitude(_leftAttitude))
            {
                _leftAttitude = default;
                _leftAttitudeReturning = false;
            }
        }
        if (_rightAttitudeReturning && !(_wristRotateHeld && _activeHand == HandSide.Right))
        {
            _rightAttitude = DampAttitudeToZero(_rightAttitude, wristReturnAlpha);
            if (!HasNonZeroAttitude(_rightAttitude))
            {
                _rightAttitude = default;
                _rightAttitudeReturning = false;
            }
        }
    }

    private static HandAttitudeOffset DampAttitudeToZero(HandAttitudeOffset att, float alpha) =>
        new(
            RollDegrees: MoveAngleToZero(att.RollDegrees, alpha),
            PitchDegrees: MoveAngleToZero(att.PitchDegrees, alpha),
            YawDegrees: MoveAngleToZero(att.YawDegrees, alpha));

    private static float MoveAngleToZero(float current, float alpha)
    {
        float next = current * (1f - alpha);
        return MathF.Abs(next) < 1e-2f ? 0f : next;
    }

    private static float MoveBlend(float current, float target, float alpha)
    {
        float next = current + (target - current) * alpha;
        return MathF.Abs(next - target) < 1e-4f ? target : next;
    }

    private static bool HasNonZeroAttitude(HandAttitudeOffset att) =>
        MathF.Abs(att.YawDegrees) > 1e-3f ||
        MathF.Abs(att.PitchDegrees) > 1e-3f ||
        MathF.Abs(att.RollDegrees) > 1e-3f;

    private void NotifyHandActivity()
    {
        _idleTimeSeconds = 0f;
    }

    private void UpdateIdleSway(float dt, GamepadState pad)
    {
        _swayPhaseSeconds += dt;

        bool hasActiveHandInput =
            _mode == InteractionMode.Pointer ||
            IsAimModeActive ||
            _mouseStickHeld ||
            _wristRotateHeld ||
            _systemPulseRemaining > 0f ||
            MathF.Abs(_leftWheelJoystickY) > 0.02f ||
            MathF.Abs(_rightWheelJoystickY) > 0.02f ||
            HasActiveManualInput(in _leftManual) ||
            HasActiveManualInput(in _rightManual) ||
            (pad.Connected && (pad.LeftTrigger > 0.05f || pad.RightTrigger > 0.05f || pad.Buttons != GamepadButtons.None));

        if (hasActiveHandInput)
        {
            _idleTimeSeconds = 0f;
        }
        else
        {
            _idleTimeSeconds += dt;
        }

        bool wantSway = _options.NaturalHandSway &&
                        !hasActiveHandInput &&
                        _idleTimeSeconds >= _options.IdleSwayDelaySeconds &&
                        _leftPoseOverride is null &&
                        _rightPoseOverride is null;

        if (dt > 0f)
        {
            if (wantSway)
            {
                float blendInRate = 1f / MathF.Max(0.05f, _options.IdleSwayBlendInSeconds);
                _swayBlend = MathF.Min(1f, _swayBlend + dt * blendInRate);
            }
            else
            {
                float blendOutRate = 1f / MathF.Max(0.02f, _options.IdleSwayBlendOutSeconds);
                _swayBlend = MathF.Max(0f, _swayBlend - dt * blendOutRate);
            }
        }
    }

    private void ComputeRawPoses(out Pose hmdPose, out Pose leftPose, out Pose rightPose)
    {
        hmdPose = BuildHmdPose(includeVelocity: false);
        float swayAmp = _options.NaturalHandSway ? SmoothStep(0f, 1f, _swayBlend) : 0f;

        Pose computedLeft = ComputeSingleHandPose(hmdPose, HandSide.Left, swayAmp);
        Pose computedRight = ComputeSingleHandPose(hmdPose, HandSide.Right, swayAmp);

        leftPose = _leftPoseOverride ?? computedLeft;
        rightPose = _rightPoseOverride ?? computedRight;
    }

    private Pose ComputeSingleHandPose(Pose hmdPose, HandSide hand, float swayAmp)
    {
        if (hand == _activeHand && _mode == InteractionMode.Pointer)
        {
            return SolveRpcPointerHandPose(hmdPose, hand);
        }

        return BuildDualStateHandPose(hmdPose, hand, swayAmp);
    }

    /// <summary>
    /// Dual-state View Mode + Aim Mode hand pose:
    /// - View Mode: both hands rest symmetrically at (±0.18, -0.22, -0.38) in HMD space (zero jump on Tab),
    ///   plus optional F4 gentle idle sway and LeftCtrl 3-axis wrist attitude offset.
    /// - Aim Mode: active hand smoothly tucks below the chin at (-IPD/2, -0.14, -0.12) — strictly outside the
    ///   left-eye 16:9 / 100° HFOV frustum (-y / -z = 1.17 >> tan(VFOV/2) = 0.67) — while aiming its
    ///   -37.4° /pose/tip laser directly along center gaze with zero wrist-attitude residual.
    /// </summary>
    private Pose BuildDualStateHandPose(Pose hmdPose, HandSide hand, float swayAmp)
    {
        Vector3 normalAnchor = hand == HandSide.Left ? _options.LeftHandFpsOffset : _options.RightHandFpsOffset;
        float aimBlend = hand == HandSide.Left ? _leftAimModeBlend : _rightAimModeBlend;
        float aimT = SmoothStep(0f, 1f, aimBlend);

        if (swayAmp > 1e-4f && aimT < 1e-4f)
        {
            float phase = hand == HandSide.Left ? 0f : 1.73f;
            float t = _swayPhaseSeconds;
            normalAnchor += new Vector3(
                swayAmp * 0.002f * MathF.Sin(2f * MathF.PI * 0.37f * t + phase),
                swayAmp * 0.004f * MathF.Sin(2f * MathF.PI * 0.23f * t + phase),
                0f);
        }

        Vector3 aimAnchor = GetAimHandLocalOffset(_displayConfig.IpdMeters);
        Vector3 localAnchor = aimT > 1e-4f
            ? Vector3.Lerp(normalAnchor, aimAnchor, aimT)
            : normalAnchor;

        HandAttitudeOffset att = hand == HandSide.Left ? _leftAttitude : _rightAttitude;
        // Fade out wrist attitude completely as Aim Mode engages so center laser is always exact.
        float attScale = 1f - aimT;
        float totalYaw = att.YawDegrees * attScale;
        float totalPitch = att.PitchDegrees * attScale;
        float totalRoll = att.RollDegrees * attScale;

        Quaternion localTipRot = (MathF.Abs(totalYaw) > 1e-4f || MathF.Abs(totalPitch) > 1e-4f || MathF.Abs(totalRoll) > 1e-4f)
            ? MonocleProjection.CreateRotationFromYawPitch(totalYaw, totalPitch, totalRoll)
            : Quaternion.Identity;

        Vector3 desiredTipPos = hmdPose.Position + Vector3.Transform(localAnchor, hmdPose.Rotation);
        Quaternion desiredTipRot = Quaternion.Normalize(hmdPose.Rotation * localTipRot);
        return ControllerProfileOffsets.OculusTouch.SolveRootPoseFromTipPose(new Pose(desiredTipPos, desiredTipRot, true), hand);
    }

    /// <summary>
    /// Isolated RPC-only pointer pose solver for `monocle.aimUv` and `monocle.drag`.
    /// Never used by interactive View/Aim mode bindings.
    /// </summary>
    private Pose SolveRpcPointerHandPose(Pose hmdPose, HandSide hand)
    {
        Ray3D aimRay = MonocleProjection.UnprojectNormalizedToWorldRay(_cursorU, _cursorV, hmdPose, _displayConfig, EyeSide.Left);
        Vector3 localAnchor = hand == HandSide.Left ? RpcLeftHandPointerOffset : RpcRightHandPointerOffset;
        Vector3 handOrigin = hmdPose.Position + Vector3.Transform(localAnchor, hmdPose.Rotation);

        float minSafeDist = MathF.Max(0.45f, -localAnchor.Z + 0.20f);
        float aimDistance = float.IsFinite(_focusDistanceMeters) && _focusDistanceMeters > _options.MinFocusDistanceMeters
            ? Math.Clamp(_focusDistanceMeters, minSafeDist, _options.MaxFocusDistanceMeters)
            : MathF.Max(minSafeDist, DefaultRpcPointerAimDistanceMeters);

        Vector3 targetPoint = aimRay.Origin + aimRay.Direction * aimDistance;
        Quaternion aimRot = MonocleProjection.ComputeHandAimRotation(handOrigin, targetPoint, hmdPose.Up);
        return ControllerProfileOffsets.OculusTouch.SolveRootPoseFromTipPose(new Pose(handOrigin, aimRot, true), hand);
    }

    private MonocleSnapshot BuildSnapshotFromPoses(Pose rawHmd, Pose rawLeft, Pose rawRight)
    {
        Pose hmd = rawHmd with { LinearVelocity = _hmdLinVel, AngularVelocity = _hmdAngVel };
        Pose left = rawLeft with { LinearVelocity = _leftLinVel, AngularVelocity = _leftAngVel };
        Pose right = rawRight with { LinearVelocity = _rightLinVel, AngularVelocity = _rightAngVel };

        ControllerInputState leftInput = BuildEffectiveHandInput(HandSide.Left);
        ControllerInputState rightInput = BuildEffectiveHandInput(HandSide.Right);

        return new MonocleSnapshot(
            Mode: _mode,
            ActiveHand: _activeHand,
            IsCursorCaptured: _cursorCaptured,
            ShouldHideSystemCursor: ShouldHideSystemCursor,
            HmdPose: hmd,
            LeftHandPose: left,
            RightHandPose: right,
            LeftInput: leftInput,
            RightInput: rightInput,
            YawDegrees: _yawDegrees,
            PitchDegrees: _pitchDegrees,
            CursorU: _cursorU,
            CursorV: _cursorV,
            FocusDistanceMeters: _focusDistanceMeters,
            SystemPulseRemainingSeconds: _systemPulseRemaining,
            WindowFocused: _windowFocused,
            NaturalHandSwayEnabled: _options.NaturalHandSway,
            IdleSwayBlend: _swayBlend,
            IsCrouching: IsCrouching,
            DirectRoomLocomotion: _options.DirectRoomLocomotion,
            Posture: _posture,
            LeftHandAttitude: _leftAttitude,
            RightHandAttitude: _rightAttitude,
            IsAimModeHeld: _aimModeHeld,
            IsAimModeToggled: _aimModeToggled,
            IsAimModeActive: IsAimModeActive,
            AimModeBlend: AimModeBlend,
            IsMouseStickHeld: _mouseStickHeld,
            IsWristRotateHeld: _wristRotateHeld,
            ShowControllerOverlay: _options.ShowControllerOverlay,
            RunMode: _runMode);
    }

    private ControllerInputState BuildEffectiveHandInput(HandSide hand)
    {
        MutableHandInput manual = hand == HandSide.Left ? _leftManual : _rightManual;
        float wheelY = hand == HandSide.Left ? _leftWheelJoystickY : _rightWheelJoystickY;

        float trigger = manual.Trigger;
        float grip = manual.Grip;
        float joyX = manual.JoystickX;
        float joyY = Math.Clamp(manual.JoystickY + wheelY, -1f, 1f);
        bool systemClick = manual.SystemClick || (_systemPulseRemaining > 0f && _systemPulseHand == hand);
        bool menuClick = manual.MenuClick;
        bool primaryClick = manual.PrimaryClick;
        bool secondaryClick = manual.SecondaryClick;
        bool joystickClick = manual.JoystickClick;
        bool triggerClick = manual.TriggerClick;
        bool gripClick = manual.GripClick;
        bool thumbRestTouch = manual.ThumbRestTouch;
        bool triggerTouch = manual.TriggerTouch || _triggerTouchHeldHand == hand;
        bool gripTouch = manual.GripTouch;
        bool primaryTouch = manual.PrimaryTouch;
        bool secondaryTouch = manual.SecondaryTouch;
        bool joystickTouch = manual.JoystickTouch;

        bool mouseStickOwnsHand = _mouseStickHeld && hand == _activeHand;
        if (mouseStickOwnsHand)
        {
            joyX = _mouseStickVector.X;
            joyY = _mouseStickVector.Y;
            joystickTouch = true;
        }
        else
        {
            // WASD -> Left Controller Joystick when DirectRoomLocomotion is off
            if (hand == HandSide.Left && !_options.DirectRoomLocomotion)
            {
                if (MathF.Abs(_keyboardMoveJoystickX) > MathF.Abs(joyX)) joyX = _keyboardMoveJoystickX;
                if (MathF.Abs(_keyboardMoveJoystickY) > MathF.Abs(joyY)) joyY = _keyboardMoveJoystickY;
            }

            // Arrow keys -> Right Controller Joystick X/Y
            if (hand == HandSide.Right)
            {
                if (MathF.Abs(_keyboardTurnJoystickX) > MathF.Abs(joyX)) joyX = _keyboardTurnJoystickX;
                if (MathF.Abs(_keyboardTurnJoystickY) > MathF.Abs(joyY)) joyY = _keyboardTurnJoystickY;
            }
        }

        if (IsInputCaptureActive && _gamepadState.Connected)
        {
            GamepadState pad = _gamepadState;
            if (hand == HandSide.Left)
            {
                float padTrig = Math.Clamp(pad.LeftTrigger, 0f, 1f);
                if (padTrig > trigger) trigger = padTrig;
                if ((pad.Buttons & GamepadButtons.LeftShoulder) != 0) grip = 1f;
                if ((pad.Buttons & GamepadButtons.West) != 0) primaryClick = true;
                if ((pad.Buttons & GamepadButtons.North) != 0) secondaryClick = true;
                if ((pad.Buttons & GamepadButtons.View) != 0) menuClick = true;
                if ((pad.Buttons & GamepadButtons.LeftStick) != 0) joystickClick = true;

                if (_gamepadLeftStickAsVrJoystick && !mouseStickOwnsHand)
                {
                    Vector2 stick = ApplyRadialDeadzone(pad.LeftStickX, pad.LeftStickY, _options.GamepadDeadzone);
                    if (MathF.Abs(stick.X) > MathF.Abs(joyX)) joyX = stick.X;
                    if (MathF.Abs(stick.Y) > MathF.Abs(joyY)) joyY = stick.Y;
                }
            }
            else
            {
                float padTrig = Math.Clamp(pad.RightTrigger, 0f, 1f);
                if (padTrig > trigger) trigger = padTrig;
                if ((pad.Buttons & GamepadButtons.RightShoulder) != 0) grip = 1f;
                if ((pad.Buttons & GamepadButtons.South) != 0) primaryClick = true;
                if ((pad.Buttons & GamepadButtons.East) != 0) secondaryClick = true;
                if ((pad.Buttons & GamepadButtons.Menu) != 0) menuClick = true;
                if ((pad.Buttons & GamepadButtons.RightStick) != 0) joystickClick = true;
            }
        }

        if (_runMode == MonocleRunMode.Experience)
        {
            triggerClick = triggerClick || trigger >= 0.9f;
            triggerTouch = triggerTouch || trigger > 0.05f;
            gripClick = gripClick || grip >= 0.9f;
            gripTouch = gripTouch || grip > 0.05f;
            primaryTouch = primaryTouch || primaryClick;
            secondaryTouch = secondaryTouch || secondaryClick;
            joystickTouch = joystickTouch || joystickClick || MathF.Abs(joyX) > 0.01f || MathF.Abs(joyY) > 0.01f;
        }

        FingerCurls curls = manual.FingerCurls;
        if (_runMode == MonocleRunMode.Experience && !curls.Explicit && _swayBlend > 0.01f && trigger < 0.05f && grip < 0.05f)
        {
            float s = SmoothStep(0f, 1f, _swayBlend);
            float phase = hand == HandSide.Left ? 0f : 1.45f;
            float t = _swayPhaseSeconds;
            curls = new FingerCurls(
                Thumb: s * (0.18f + 0.04f * MathF.Sin(2f * MathF.PI * 0.23f * t + phase)),
                Index: s * (0.24f + 0.05f * MathF.Sin(2f * MathF.PI * 0.27f * t + phase + 0.4f)),
                Middle: s * (0.30f + 0.05f * MathF.Sin(2f * MathF.PI * 0.25f * t + phase + 0.8f)),
                Ring: s * (0.34f + 0.05f * MathF.Sin(2f * MathF.PI * 0.29f * t + phase + 1.2f)),
                Pinky: s * (0.38f + 0.05f * MathF.Sin(2f * MathF.PI * 0.31f * t + phase + 1.6f)),
                Explicit: true);
        }

        return new ControllerInputState(
            Trigger: Math.Clamp(trigger, 0f, 1f),
            Grip: Math.Clamp(grip, 0f, 1f),
            JoystickX: Math.Clamp(joyX, -1f, 1f),
            JoystickY: Math.Clamp(joyY, -1f, 1f),
            SystemClick: systemClick,
            MenuClick: menuClick,
            PrimaryClick: primaryClick,
            SecondaryClick: secondaryClick,
            JoystickClick: joystickClick,
            TriggerClick: triggerClick,
            GripClick: gripClick,
            ThumbRestTouch: thumbRestTouch,
            TriggerTouch: triggerTouch,
            GripTouch: gripTouch,
            PrimaryTouch: primaryTouch,
            SecondaryTouch: secondaryTouch,
            JoystickTouch: joystickTouch,
            FingerCurls: curls);
    }

    private static bool HasActiveManualInput(in MutableHandInput input) =>
        input.Trigger > 0.05f ||
        input.Grip > 0.05f ||
        MathF.Abs(input.JoystickX) > 0.05f ||
        MathF.Abs(input.JoystickY) > 0.05f ||
        input.SystemClick ||
        input.MenuClick ||
        input.PrimaryClick ||
        input.SecondaryClick ||
        input.JoystickClick ||
        input.TriggerClick ||
        input.GripClick ||
        input.FingerCurls.Explicit;

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(1e-5f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private void UpdateVelocities(float dt, Pose currHmd, Pose currLeft, Pose currRight)
    {
        if (!_hasPrevPoses || dt <= 1e-5f)
        {
            _prevHmdPose = currHmd;
            _prevLeftPose = currLeft;
            _prevRightPose = currRight;
            _hasPrevPoses = true;
            return;
        }

        float alpha = 1f - MathF.Exp(-MathF.Max(1f, _options.VelocitySmoothingHz) * dt);
        UpdateSingleVelocity(_prevHmdPose, currHmd, dt, alpha, ref _hmdLinVel, ref _hmdAngVel);
        UpdateSingleVelocity(_prevLeftPose, currLeft, dt, alpha, ref _leftLinVel, ref _leftAngVel);
        UpdateSingleVelocity(_prevRightPose, currRight, dt, alpha, ref _rightLinVel, ref _rightAngVel);

        _prevHmdPose = currHmd;
        _prevLeftPose = currLeft;
        _prevRightPose = currRight;
    }

    private static void UpdateSingleVelocity(
        Pose prev,
        Pose curr,
        float dt,
        float alpha,
        ref Vector3 linVel,
        ref Vector3 angVel)
    {
        Vector3 rawLin = (curr.Position - prev.Position) / dt;
        Vector3 rawAng = ComputeAngularVelocity(prev.Rotation, curr.Rotation, dt);

        linVel = Vector3.Lerp(linVel, rawLin, alpha);
        angVel = Vector3.Lerp(angVel, rawAng, alpha);
    }

    private static Vector3 ComputeAngularVelocity(Quaternion prev, Quaternion curr, float dt)
    {
        Quaternion qPrev = Quaternion.Normalize(prev);
        Quaternion qCurr = Quaternion.Normalize(curr);
        Quaternion dq = qCurr * Quaternion.Conjugate(qPrev);
        if (dq.W < 0f)
        {
            dq = new Quaternion(-dq.X, -dq.Y, -dq.Z, -dq.W);
        }

        Vector3 imag = new(dq.X, dq.Y, dq.Z);
        float sinHalf = imag.Length();
        if (sinHalf < 1e-6f)
        {
            return Vector3.Zero;
        }

        float angle = 2f * MathF.Atan2(sinHalf, Math.Clamp(dq.W, -1f, 1f));
        return (imag / sinHalf) * (angle / dt);
    }

    private Pose BuildHmdPose(bool includeVelocity)
    {
        Quaternion hmdRot = _hmdRotationOverride ?? MonocleProjection.CreateRotationFromYawPitch(_yawDegrees, _pitchDegrees, _rollDegrees);
        return includeVelocity
            ? new Pose(_hmdPosition, hmdRot, true, _hmdLinVel, _hmdAngVel, true)
            : new Pose(_hmdPosition, hmdRot, true);
    }

    private void DecayWheelAxis(ref float axis, float dt)
    {
        if (MathF.Abs(axis) > 1e-4f)
        {
            axis *= MathF.Exp(-_options.JoystickDecayPerSecond * dt);
            if (MathF.Abs(axis) < 0.005f)
            {
                axis = 0f;
            }
        }
    }

    private void ClearPoseOverride(HandSide hand)
    {
        if (hand == HandSide.Left)
        {
            _leftPoseOverride = null;
        }
        else
        {
            _rightPoseOverride = null;
        }
    }

    private ref MutableHandInput GetManualInputRef(HandSide hand) =>
        ref (hand == HandSide.Left ? ref _leftManual : ref _rightManual);

    private ref HandAttitudeOffset GetAttitudeRef(HandSide hand) =>
        ref (hand == HandSide.Left ? ref _leftAttitude : ref _rightAttitude);

    private void SetAttitudeReturning(HandSide hand, bool returning)
    {
        if (hand == HandSide.Left)
        {
            _leftAttitudeReturning = returning;
        }
        else
        {
            _rightAttitudeReturning = returning;
        }
    }

    private static float NormalizeYaw(float yaw)
    {
        float y = yaw % 360f;
        if (y > 180f) y -= 360f;
        if (y < -180f) y += 360f;
        return y;
    }

    private struct MutableHandInput
    {
        public float Trigger;
        public float Grip;
        public float JoystickX;
        public float JoystickY;
        public bool SystemClick;
        public bool MenuClick;
        public bool PrimaryClick;
        public bool SecondaryClick;
        public bool JoystickClick;
        public bool TriggerClick;
        public bool GripClick;
        public bool ThumbRestTouch;
        public bool TriggerTouch;
        public bool GripTouch;
        public bool PrimaryTouch;
        public bool SecondaryTouch;
        public bool JoystickTouch;
        public FingerCurls FingerCurls;

        public static MutableHandInput FromState(ControllerInputState s) => new()
        {
            Trigger = Math.Clamp(s.Trigger, 0f, 1f),
            Grip = Math.Clamp(s.Grip, 0f, 1f),
            JoystickX = Math.Clamp(s.JoystickX, -1f, 1f),
            JoystickY = Math.Clamp(s.JoystickY, -1f, 1f),
            SystemClick = s.SystemClick,
            MenuClick = s.MenuClick,
            PrimaryClick = s.PrimaryClick,
            SecondaryClick = s.SecondaryClick,
            JoystickClick = s.JoystickClick,
            TriggerClick = s.TriggerClick,
            GripClick = s.GripClick,
            ThumbRestTouch = s.ThumbRestTouch,
            TriggerTouch = s.TriggerTouch,
            GripTouch = s.GripTouch,
            PrimaryTouch = s.PrimaryTouch,
            SecondaryTouch = s.SecondaryTouch,
            JoystickTouch = s.JoystickTouch,
            FingerCurls = s.FingerCurls,
        };
    }
}
