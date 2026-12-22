namespace KLab.Monocle.Core;

/// <summary>
/// Inputs describing the current desktop viewport, display refresh, window visibility, VR eye-frame arrival, and input capture state.
/// </summary>
public readonly record struct FramePacingInput(
    bool VsyncEnabled,
    int ExplicitMaxFps,
    float DisplayRefreshHz,
    float VirtualHmdRefreshHz,
    bool IsWindowMinimizedOrHidden,
    bool IsSwapChainOccluded,
    bool IsDriverActive,
    bool IsInputCaptureActive,
    bool HasLiveEyeFrame = false,
    bool HasNewEyeFrame = false,
    bool HasUiStateChanged = false,
    double SecondsSinceLastPresent = double.PositiveInfinity);

/// <summary>
/// Deterministic frame-pacing and viewport-rendering decision for one desktop host loop iteration.
/// </summary>
public readonly record struct FramePacingDecision(
    bool ShouldRenderViewport,
    bool ShouldProbeOcclusion,
    double TargetFpsCap,
    double TargetFrameSeconds,
    bool AllowPrecisionSpinWait,
    bool ImmediatePresent = false);

/// <summary>
/// Pure, deterministic frame-pacing policy for Monocle's desktop viewport host.
/// In low-latency VSync-off mode with live VR eye frames, drives Present(0, AllowTearing) directly from
/// SteamVR eye-frame arrival (zero VSync queue latency up to 360 Hz) while skipping redundant GPU presents
/// between frames to eliminate 5000 FPS idle burn.
/// </summary>
public static class ViewportFramePacer
{
    public const double DefaultFallbackDisplayHz = 144.0;
    public const double MinDisplayHz = 24.0;
    public const double MaxDisplayHz = 360.0;
    public const double VsyncFallbackHeadroomMultiplier = 1.05;
    public const int MinExplicitMaxFps = 15;
    public const int MaxExplicitMaxFps = 2000;
    public const double SafetyHardCapHz = 360.0;
    public const double InteractiveUiRefreshHz = 60.0;
    public const double StaticKeepaliveSeconds = 0.25;
    public const double LivePollMinHz = 120.0;
    public const double VsyncOffCapMinHz = 60.0;
    public const double VsyncOffCapMaxHz = 360.0;
    public const double StandbyVsyncOffCapMinHz = 30.0;
    public const double StandbyVsyncOffCapMaxHz = 120.0;
    public const double BackgroundActiveInputMinHz = 60.0;
    public const double BackgroundActiveInputMaxHz = 144.0;
    public const double IdleBackgroundFps = 15.0;
    public const double DefaultPrecisionSpinThresholdMs = 1.5;

    public static FramePacingDecision Evaluate(in FramePacingInput input)
    {
        double hmdHz = SanitizeHmdRefreshHz(input.VirtualHmdRefreshHz);
        double displayHz = SanitizeDisplayRefreshHz(input.DisplayRefreshHz, hmdHz);

        if (input.IsWindowMinimizedOrHidden || input.IsSwapChainOccluded)
        {
            bool shouldProbeOcclusion = !input.IsWindowMinimizedOrHidden && input.IsSwapChainOccluded;
            if (input.IsDriverActive && input.IsInputCaptureActive)
            {
                // Window is not visible, so skip GPU rendering entirely, but keep the input/SHM pump
                // responsive at the virtual HMD cadence so VR mouse/gamepad controls never lag.
                double cap = Math.Clamp(hmdHz, BackgroundActiveInputMinHz, BackgroundActiveInputMaxHz);
                if (input.ExplicitMaxFps > 0)
                {
                    cap = Math.Min(cap, Math.Clamp(input.ExplicitMaxFps, MinExplicitMaxFps, MaxExplicitMaxFps));
                }

                return new FramePacingDecision(
                    ShouldRenderViewport: false,
                    ShouldProbeOcclusion: shouldProbeOcclusion,
                    TargetFpsCap: cap,
                    TargetFrameSeconds: 1.0 / cap,
                    AllowPrecisionSpinWait: true,
                    ImmediatePresent: false);
            }

            return new FramePacingDecision(
                ShouldRenderViewport: false,
                ShouldProbeOcclusion: shouldProbeOcclusion,
                TargetFpsCap: IdleBackgroundFps,
                TargetFrameSeconds: 1.0 / IdleBackgroundFps,
                AllowPrecisionSpinWait: false,
                ImmediatePresent: false);
        }

        if (input.ExplicitMaxFps > 0)
        {
            double visibleCap = Math.Clamp(input.ExplicitMaxFps, MinExplicitMaxFps, MaxExplicitMaxFps);
            return new FramePacingDecision(
                ShouldRenderViewport: true,
                ShouldProbeOcclusion: false,
                TargetFpsCap: visibleCap,
                TargetFrameSeconds: 1.0 / visibleCap,
                AllowPrecisionSpinWait: input.IsDriverActive || input.IsInputCaptureActive,
                ImmediatePresent: false);
        }

        if (input.VsyncEnabled)
        {
            // Hardware DXGI Present(1, 0) paces normally to displayHz.
            // A slight 5% software headroom ensures normal VBlank timing is never disturbed by clock drift,
            // while immediately capping the loop if GPU drivers force VSync off or Present returns early.
            double visibleCap = Math.Clamp(displayHz * VsyncFallbackHeadroomMultiplier, 30.0, MaxDisplayHz);
            return new FramePacingDecision(
                ShouldRenderViewport: true,
                ShouldProbeOcclusion: false,
                TargetFpsCap: visibleCap,
                TargetFrameSeconds: 1.0 / visibleCap,
                AllowPrecisionSpinWait: input.IsDriverActive || input.IsInputCaptureActive,
                ImmediatePresent: false);
        }

        if (!input.IsDriverActive)
        {
            // Standby screen without VSync still never needs to spin above monitor refresh / 120 Hz.
            double standbyCap = Math.Clamp(displayHz, StandbyVsyncOffCapMinHz, StandbyVsyncOffCapMaxHz);
            return new FramePacingDecision(
                ShouldRenderViewport: true,
                ShouldProbeOcclusion: false,
                TargetFpsCap: standbyCap,
                TargetFrameSeconds: 1.0 / standbyCap,
                AllowPrecisionSpinWait: input.IsInputCaptureActive,
                ImmediatePresent: false);
        }

        // VSync OFF + Driver Active + Live Eye Frame: New-Eye-Frame Driven Low-Latency Pacing
        if (input.HasLiveEyeFrame)
        {
            double minHardInterval = 1.0 / SafetyHardCapHz;
            double elapsedSincePresent = double.IsFinite(input.SecondsSinceLastPresent)
                ? Math.Max(0.0, input.SecondsSinceLastPresent)
                : double.PositiveInfinity;
            double pollHz = Math.Clamp(Math.Max(hmdHz, LivePollMinHz), LivePollMinHz, SafetyHardCapHz);

            if (input.HasNewEyeFrame)
            {
                if (elapsedSincePresent >= minHardInterval)
                {
                    // New eye frame arrived from SteamVR: render and Present(0, AllowTearing) immediately with zero wait.
                    return new FramePacingDecision(
                        ShouldRenderViewport: true,
                        ShouldProbeOcclusion: false,
                        TargetFpsCap: SafetyHardCapHz,
                        TargetFrameSeconds: 0.0,
                        AllowPrecisionSpinWait: false,
                        ImmediatePresent: true);
                }

                // Respect hard 360 Hz safety cap even if frames burst faster than 2.78 ms.
                double waitSec = Math.Max(0.0, minHardInterval - elapsedSincePresent);
                return new FramePacingDecision(
                    ShouldRenderViewport: false,
                    ShouldProbeOcclusion: false,
                    TargetFpsCap: SafetyHardCapHz,
                    TargetFrameSeconds: waitSec,
                    AllowPrecisionSpinWait: true,
                    ImmediatePresent: false);
            }

            // No new eye frame yet: redraw at gentle interactive cadence if UI/HUD/overlay state changed,
            // or periodic keepalive, otherwise skip GPU present and short-sleep waiting for next eye frame.
            double uiInterval = 1.0 / InteractiveUiRefreshHz;
            if ((input.HasUiStateChanged && elapsedSincePresent >= uiInterval) ||
                elapsedSincePresent >= StaticKeepaliveSeconds)
            {
                return new FramePacingDecision(
                    ShouldRenderViewport: true,
                    ShouldProbeOcclusion: false,
                    TargetFpsCap: InteractiveUiRefreshHz,
                    TargetFrameSeconds: 1.0 / pollHz,
                    AllowPrecisionSpinWait: input.IsInputCaptureActive,
                    ImmediatePresent: false);
            }

            return new FramePacingDecision(
                ShouldRenderViewport: false,
                ShouldProbeOcclusion: false,
                TargetFpsCap: pollHz,
                TargetFrameSeconds: 1.0 / pollHz,
                AllowPrecisionSpinWait: input.IsInputCaptureActive,
                ImmediatePresent: false);
        }

        // Driver connected but waiting for first live eye texture (displaying standby card):
        double waitingCap = Math.Clamp(Math.Max(displayHz, hmdHz), VsyncOffCapMinHz, StandbyVsyncOffCapMaxHz);
        return new FramePacingDecision(
            ShouldRenderViewport: true,
            ShouldProbeOcclusion: false,
            TargetFpsCap: waitingCap,
            TargetFrameSeconds: 1.0 / waitingCap,
            AllowPrecisionSpinWait: input.IsInputCaptureActive,
            ImmediatePresent: false);
    }

    /// <summary>
    /// Computes how many milliseconds to yield via OS sleep/waitable-timer before optional precision spin-wait.
    /// </summary>
    public static double ComputeSleepMilliseconds(
        double remainingSeconds,
        bool allowPrecisionSpinWait,
        double spinThresholdMs = DefaultPrecisionSpinThresholdMs)
    {
        if (!double.IsFinite(remainingSeconds) || remainingSeconds <= 0.0)
        {
            return 0.0;
        }

        double remainMs = remainingSeconds * 1000.0;
        if (!allowPrecisionSpinWait)
        {
            return remainMs;
        }

        double threshold = Math.Max(0.0, spinThresholdMs);
        return remainMs > threshold ? remainMs - threshold : 0.0;
    }

    private static double SanitizeHmdRefreshHz(float virtualHmdRefreshHz)
    {
        if (!float.IsFinite(virtualHmdRefreshHz) || virtualHmdRefreshHz < 30f || virtualHmdRefreshHz > 360f)
        {
            return DefaultFallbackDisplayHz;
        }

        return virtualHmdRefreshHz;
    }

    private static double SanitizeDisplayRefreshHz(float displayRefreshHz, double fallbackHmdHz)
    {
        if (float.IsFinite(displayRefreshHz) &&
            displayRefreshHz >= MinDisplayHz &&
            displayRefreshHz <= MaxDisplayHz)
        {
            return displayRefreshHz;
        }

        return Math.Clamp(fallbackHmdHz, BackgroundActiveInputMinHz, DefaultFallbackDisplayHz);
    }
}
