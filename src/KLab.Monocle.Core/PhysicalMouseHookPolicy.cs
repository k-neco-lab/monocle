namespace KLab.Monocle.Core;

/// <summary>
/// Routing decision returned by <see cref="PhysicalMouseHookState.Evaluate"/> for a low-level
/// Win32 <c>WH_MOUSE_LL</c> event.
/// </summary>
public enum PhysicalMouseHookDecision
{
    PassThrough = 0,
    Swallow = 1,
}

/// <summary>
/// Physical mouse button bitmask used to balance <c>WM_*BUTTONDOWN</c> / <c>WM_*BUTTONUP</c>
/// transitions across capture boundaries so Windows/SDL never observe stuck buttons.
/// </summary>
[Flags]
public enum PhysicalMouseButtonMask : byte
{
    None = 0,
    Left = 1 << 0,
    Right = 1 << 1,
    Middle = 1 << 2,
    X1 = 1 << 3,
    X2 = 1 << 4,
}

/// <summary>
/// Pure, lock-free, allocation-free state machine backing <c>WH_MOUSE_LL</c> physical mouse isolation.
/// <list type="bullet">
///   <item>Software-injected mouse events (<c>LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED</c>) from any
///     VR desktop overlay (<c>SendInput</c>/<c>mouse_event</c>) are always passed through untouched,
///     and injected button timestamps are recorded for software-agnostic cross-focus capture latching.</item>
///   <item>Physical hardware mouse events are swallowed while VR capture is active so the OS cursor
///     never escapes or misclicks desktop windows without requiring <c>ClipCursor</c>, while <c>WM_INPUT</c>
///     (<c>RIDEV_INPUTSINK</c>) continues to receive full physical HID deltas from <c>mouhid.sys</c>.</item>
///   <item>Fail-open 500 ms heartbeat watchdog guarantees the user's physical mouse is never locked
///     if the host loop stalls.</item>
///   <item>Button-up balance ensures any physical button pressed prior to capture has its matching
///     release passed through to the OS cleanly.</item>
/// </list>
/// </summary>
public sealed class PhysicalMouseHookState
{
    public const uint LlmhfInjected = 0x00000001u;
    public const uint LlmhfLowerIlInjected = 0x00000002u;
    public const uint InjectedFlagsMask = LlmhfInjected | LlmhfLowerIlInjected;

    public const uint WmMouseMove = 0x0200u;
    public const uint WmLButtonDown = 0x0201u;
    public const uint WmLButtonUp = 0x0202u;
    public const uint WmRButtonDown = 0x0204u;
    public const uint WmRButtonUp = 0x0205u;
    public const uint WmMButtonDown = 0x0207u;
    public const uint WmMButtonUp = 0x0208u;
    public const uint WmMouseWheel = 0x020Au;
    public const uint WmXButtonDown = 0x020Bu;
    public const uint WmXButtonUp = 0x020Cu;
    public const uint WmMouseHWheel = 0x020Eu;

    public const uint XButton1 = 0x0001u;
    public const uint XButton2 = 0x0002u;

    public const long DefaultWatchdogTimeoutMs = 500L;
    public const long DefaultInjectedClickWindowMs = 500L;

    private readonly long _watchdogTimeoutMs;
    private int _captureActive;
    private long _captureHeartbeatTickMs = long.MinValue;
    private long _lastInjectedMouseButtonTickMs = long.MinValue;
    private byte _passedThroughDownMask;

    public PhysicalMouseHookState(long watchdogTimeoutMs = DefaultWatchdogTimeoutMs)
    {
        _watchdogTimeoutMs = Math.Max(50L, watchdogTimeoutMs);
    }

    public long WatchdogTimeoutMs => _watchdogTimeoutMs;
    public bool IsCaptureFlagActive => Volatile.Read(ref _captureActive) != 0;
    public long LastInjectedMouseButtonTickMs => Volatile.Read(ref _lastInjectedMouseButtonTickMs);
    public PhysicalMouseButtonMask PassedThroughDownMask => (PhysicalMouseButtonMask)_passedThroughDownMask;

    public static bool IsSoftwareInjected(uint llFlags) =>
        (llFlags & InjectedFlagsMask) != 0u;

    public static bool IsMouseButtonMessage(uint wmMessage) =>
        wmMessage is WmLButtonDown or WmLButtonUp
            or WmRButtonDown or WmRButtonUp
            or WmMButtonDown or WmMButtonUp
            or WmXButtonDown or WmXButtonUp;

    public static bool TryDecodeButtonEvent(
        uint wmMessage,
        uint mouseData,
        out PhysicalMouseButtonMask button,
        out bool isDown)
    {
        switch (wmMessage)
        {
            case WmLButtonDown:
                button = PhysicalMouseButtonMask.Left;
                isDown = true;
                return true;
            case WmLButtonUp:
                button = PhysicalMouseButtonMask.Left;
                isDown = false;
                return true;
            case WmRButtonDown:
                button = PhysicalMouseButtonMask.Right;
                isDown = true;
                return true;
            case WmRButtonUp:
                button = PhysicalMouseButtonMask.Right;
                isDown = false;
                return true;
            case WmMButtonDown:
                button = PhysicalMouseButtonMask.Middle;
                isDown = true;
                return true;
            case WmMButtonUp:
                button = PhysicalMouseButtonMask.Middle;
                isDown = false;
                return true;
            case WmXButtonDown:
            case WmXButtonUp:
            {
                uint xButton = (mouseData >> 16) & 0xFFFFu;
                if (xButton == XButton1)
                {
                    button = PhysicalMouseButtonMask.X1;
                    isDown = wmMessage == WmXButtonDown;
                    return true;
                }

                if (xButton == XButton2)
                {
                    button = PhysicalMouseButtonMask.X2;
                    isDown = wmMessage == WmXButtonDown;
                    return true;
                }

                button = PhysicalMouseButtonMask.None;
                isDown = false;
                return false;
            }
            default:
                button = PhysicalMouseButtonMask.None;
                isDown = false;
                return false;
        }
    }

    /// <summary>
    /// Called by the host loop each frame (and immediately on capture state changes) to feed the
    /// fail-open watchdog.
    /// </summary>
    public void UpdateCaptureHeartbeat(bool shouldSwallowPhysicalMouse, long nowTickMs)
    {
        if (shouldSwallowPhysicalMouse)
        {
            Volatile.Write(ref _captureHeartbeatTickMs, nowTickMs);
            Volatile.Write(ref _captureActive, 1);
        }
        else
        {
            Volatile.Write(ref _captureActive, 0);
        }
    }

    public bool IsWatchdogFresh(long nowTickMs)
    {
        long heartbeat = Volatile.Read(ref _captureHeartbeatTickMs);
        if (heartbeat == long.MinValue)
        {
            return false;
        }

        long age = nowTickMs - heartbeat;
        return age >= 0 && age <= _watchdogTimeoutMs;
    }

    public bool HasRecentInjectedMouseButton(
        long nowTickMs,
        long windowMs = DefaultInjectedClickWindowMs)
    {
        long last = Volatile.Read(ref _lastInjectedMouseButtonTickMs);
        if (last == long.MinValue)
        {
            return false;
        }

        long age = nowTickMs - last;
        return age >= 0 && age <= Math.Max(0L, windowMs);
    }

    /// <summary>
    /// Evaluates a single <c>WH_MOUSE_LL</c> callback on the dedicated hook thread.
    /// Strictly lock-free and allocation-free.
    /// </summary>
    public PhysicalMouseHookDecision Evaluate(
        uint wmMessage,
        uint mouseData,
        uint llFlags,
        long nowTickMs)
    {
        // Software-injected mouse events (SendInput / mouse_event from any VR overlay or automation tool)
        // always pass through untouched.
        if (IsSoftwareInjected(llFlags))
        {
            if (IsMouseButtonMessage(wmMessage))
            {
                Volatile.Write(ref _lastInjectedMouseButtonTickMs, nowTickMs);
            }

            return PhysicalMouseHookDecision.PassThrough;
        }

        bool swallowActive = Volatile.Read(ref _captureActive) != 0 && IsWatchdogFresh(nowTickMs);

        if (TryDecodeButtonEvent(wmMessage, mouseData, out PhysicalMouseButtonMask button, out bool isDown))
        {
            byte bit = (byte)button;
            if (swallowActive)
            {
                if (isDown)
                {
                    _passedThroughDownMask &= (byte)~bit;
                    return PhysicalMouseHookDecision.Swallow;
                }

                // Button-up balance: if the matching physical DOWN was passed through before capture
                // started (e.g. clicking the Monocle window to enter capture), pass this UP through once.
                if ((_passedThroughDownMask & bit) != 0)
                {
                    _passedThroughDownMask &= (byte)~bit;
                    return PhysicalMouseHookDecision.PassThrough;
                }

                return PhysicalMouseHookDecision.Swallow;
            }

            if (isDown)
            {
                _passedThroughDownMask |= bit;
            }
            else
            {
                _passedThroughDownMask &= (byte)~bit;
            }

            return PhysicalMouseHookDecision.PassThrough;
        }

        return swallowActive
            ? PhysicalMouseHookDecision.Swallow
            : PhysicalMouseHookDecision.PassThrough;
    }
}
