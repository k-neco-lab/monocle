namespace KLab.Monocle.Core;

/// <summary>
/// Physical screen-space integer rectangle matching Win32 <c>RECT</c> semantics
/// (left/top inclusive, right/bottom exclusive).
/// </summary>
public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsValid => Right > Left && Bottom > Top;
}

/// <summary>
/// Target window whose client area should confine the OS system cursor while Monocle holds VR capture.
/// </summary>
public enum CursorConfinementTarget
{
    None = 0,
    MonocleWindow = 1,
    ForegroundWindow = 2,
}

/// <summary>
/// Pure, deterministic cursor-confinement geometry and target resolution policy.
/// Keeps the OS pointer pinned to a 1x1 physical pixel at the center of the target window's
/// client area (never touching title bars, borders, close buttons, or taskbars) and detects
/// when Windows or SDL3 silently clears or shifts <c>ClipCursor</c>.
/// </summary>
public static class CursorConfinementPolicy
{
    /// <summary>
    /// Maximum tolerated clip extent (in physical pixels) to accommodate 1-2 px HiDPI rounding
    /// between SDL3 <c>SDL_SetWindowMouseRect</c> and Win32 <c>GetClientRect</c>+<c>ClientToScreen</c>.
    /// </summary>
    public const int MaxPinExtentPixels = 4;

    /// <summary>
    /// Maximum tolerated center drift (in physical pixels) before re-asserting <c>ClipCursor</c>
    /// (e.g. after window move, resize, or DPI scale change).
    /// </summary>
    public const int MaxCenterDriftPixels = 4;

    public static bool TryComputeCenterPinRect(in ScreenRect clientScreenRect, out ScreenRect pinRect)
    {
        if (!clientScreenRect.IsValid)
        {
            pinRect = default;
            return false;
        }

        int cx = clientScreenRect.Left + clientScreenRect.Width / 2;
        int cy = clientScreenRect.Top + clientScreenRect.Height / 2;
        pinRect = new ScreenRect(cx, cy, cx + 1, cy + 1);
        return true;
    }

    public static bool IsClipRectValidForClient(in ScreenRect currentClip, in ScreenRect clientScreenRect)
    {
        if (!currentClip.IsValid || !clientScreenRect.IsValid)
        {
            return false;
        }

        if (currentClip.Width > MaxPinExtentPixels || currentClip.Height > MaxPinExtentPixels)
        {
            return false;
        }

        if (currentClip.Left < clientScreenRect.Left ||
            currentClip.Right > clientScreenRect.Right ||
            currentClip.Top < clientScreenRect.Top ||
            currentClip.Bottom > clientScreenRect.Bottom)
        {
            return false;
        }

        int expectedCx = clientScreenRect.Left + clientScreenRect.Width / 2;
        int expectedCy = clientScreenRect.Top + clientScreenRect.Height / 2;
        int actualCx = currentClip.Left + currentClip.Width / 2;
        int actualCy = currentClip.Top + currentClip.Height / 2;

        return Math.Abs(actualCx - expectedCx) <= MaxCenterDriftPixels &&
               Math.Abs(actualCy - expectedCy) <= MaxCenterDriftPixels;
    }

    public static bool TryComputeSdlCenterRect(
        int windowWidth,
        int windowHeight,
        out int x,
        out int y,
        out int width,
        out int height)
    {
        if (windowWidth <= 0 || windowHeight <= 0)
        {
            x = 0;
            y = 0;
            width = 0;
            height = 0;
            return false;
        }

        x = windowWidth / 2;
        y = windowHeight / 2;
        width = 1;
        height = 1;
        return true;
    }

    public static CursorConfinementTarget ResolveTarget(
        bool shouldConfine,
        bool isWindowFocused,
        bool isSceneCompanionCaptured,
        bool isInjectedOverlayBackgroundCaptured,
        bool isPhysicalMouseHookActive = false)
    {
        // When WH_MOUSE_LL physical mouse isolation is active, physical mouse events are swallowed
        // directly in the hook without ClipCursor so software-injected VR overlays can move freely
        // across the entire multi-monitor desktop.
        if (!shouldConfine || isPhysicalMouseHookActive)
        {
            return CursorConfinementTarget.None;
        }

        if (isWindowFocused)
        {
            return CursorConfinementTarget.MonocleWindow;
        }

        if (isSceneCompanionCaptured)
        {
            return CursorConfinementTarget.ForegroundWindow;
        }

        if (isInjectedOverlayBackgroundCaptured)
        {
            return CursorConfinementTarget.MonocleWindow;
        }

        return CursorConfinementTarget.None;
    }
}
