using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class ViewportFramePacerTests
{
    [Theory]
    [InlineData(60f, 63.0)]
    [InlineData(120f, 126.0)]
    [InlineData(144f, 151.2)]
    [InlineData(165f, 173.25)]
    [InlineData(240f, 252.0)]
    public void Evaluate_VsyncEnabledVisible_UsesDisplayRefreshWithHeadroomFallback(float displayHz, double expectedCap)
    {
        var input = new FramePacingInput(
            VsyncEnabled: true,
            ExplicitMaxFps: 0,
            DisplayRefreshHz: displayHz,
            VirtualHmdRefreshHz: 144f,
            IsWindowMinimizedOrHidden: false,
            IsSwapChainOccluded: false,
            IsDriverActive: true,
            IsInputCaptureActive: true);

        FramePacingDecision decision = ViewportFramePacer.Evaluate(in input);

        Assert.True(decision.ShouldRenderViewport);
        Assert.False(decision.ShouldProbeOcclusion);
        Assert.Equal(expectedCap, decision.TargetFpsCap, precision: 3);
        Assert.Equal(1.0 / expectedCap, decision.TargetFrameSeconds, precision: 6);
        Assert.True(decision.AllowPrecisionSpinWait);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-60f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void Evaluate_InvalidDisplayRefresh_FallsBackToVirtualHmdRefresh(float badDisplayHz)
    {
        var input = new FramePacingInput(
            VsyncEnabled: true,
            ExplicitMaxFps: 0,
            DisplayRefreshHz: badDisplayHz,
            VirtualHmdRefreshHz: 120f,
            IsWindowMinimizedOrHidden: false,
            IsSwapChainOccluded: false,
            IsDriverActive: true,
            IsInputCaptureActive: true);

        FramePacingDecision decision = ViewportFramePacer.Evaluate(in input);

        Assert.True(decision.ShouldRenderViewport);
        Assert.Equal(120.0 * ViewportFramePacer.VsyncFallbackHeadroomMultiplier, decision.TargetFpsCap, precision: 3);
    }

    [Theory]
    [InlineData(60f, 144f, 120.0)]
    [InlineData(144f, 144f, 120.0)]
    [InlineData(165f, 144f, 120.0)]
    [InlineData(240f, 144f, 120.0)]
    [InlineData(360f, 144f, 120.0)]
    public void Evaluate_VsyncDisabledWaitingForFirstLiveEyeFrame_CapsAtStandbyCeiling(float displayHz, float hmdHz, double expectedCap)
    {
        var input = new FramePacingInput(
            VsyncEnabled: false,
            ExplicitMaxFps: 0,
            DisplayRefreshHz: displayHz,
            VirtualHmdRefreshHz: hmdHz,
            IsWindowMinimizedOrHidden: false,
            IsSwapChainOccluded: false,
            IsDriverActive: true,
            IsInputCaptureActive: true,
            HasLiveEyeFrame: false);

        FramePacingDecision decision = ViewportFramePacer.Evaluate(in input);

        Assert.True(decision.ShouldRenderViewport);
        Assert.Equal(expectedCap, decision.TargetFpsCap, precision: 3);
        Assert.True(decision.AllowPrecisionSpinWait);
    }

    [Theory]
    [InlineData(60f, 60.0)]
    [InlineData(144f, 120.0)]
    [InlineData(240f, 120.0)]
    public void Evaluate_VsyncDisabledStandby_CapsAtStandbyCeilingAndDisablesSpinWait(float displayHz, double expectedCap)
    {
        var input = new FramePacingInput(
            VsyncEnabled: false,
            ExplicitMaxFps: 0,
            DisplayRefreshHz: displayHz,
            VirtualHmdRefreshHz: 144f,
            IsWindowMinimizedOrHidden: false,
            IsSwapChainOccluded: false,
            IsDriverActive: false,
            IsInputCaptureActive: false);

        FramePacingDecision decision = ViewportFramePacer.Evaluate(in input);

        Assert.True(decision.ShouldRenderViewport);
        Assert.Equal(expectedCap, decision.TargetFpsCap, precision: 3);
        Assert.False(decision.AllowPrecisionSpinWait);
    }

    [Theory]
    [InlineData(90, 90.0)]
    [InlineData(120, 120.0)]
    [InlineData(5, 15.0)]
    [InlineData(9999, 2000.0)]
    public void Evaluate_ExplicitMaxFps_OverridesAutomaticCapAndClamps(int explicitCap, double expectedCap)
    {
        var input = new FramePacingInput(
            VsyncEnabled: true,
            ExplicitMaxFps: explicitCap,
            DisplayRefreshHz: 144f,
            VirtualHmdRefreshHz: 144f,
            IsWindowMinimizedOrHidden: false,
            IsSwapChainOccluded: false,
            IsDriverActive: true,
            IsInputCaptureActive: true);

        FramePacingDecision decision = ViewportFramePacer.Evaluate(in input);

        Assert.True(decision.ShouldRenderViewport);
        Assert.Equal(expectedCap, decision.TargetFpsCap, precision: 3);
    }

    [Fact]
    public void Evaluate_MinimizedWithActiveVrInputCapture_SkipsRenderButPreservesLowLatencyInputPump()
    {
        var input = new FramePacingInput(
            VsyncEnabled: true,
            ExplicitMaxFps: 0,
            DisplayRefreshHz: 60f,
            VirtualHmdRefreshHz: 144f,
            IsWindowMinimizedOrHidden: true,
            IsSwapChainOccluded: false,
            IsDriverActive: true,
            IsInputCaptureActive: true);

        FramePacingDecision decision = ViewportFramePacer.Evaluate(in input);

        Assert.False(decision.ShouldRenderViewport);
        Assert.False(decision.ShouldProbeOcclusion);
        Assert.Equal(144.0, decision.TargetFpsCap, precision: 3);
        Assert.True(decision.AllowPrecisionSpinWait);
    }

    [Fact]
    public void Evaluate_MinimizedWithoutActiveVrInputCapture_SkipsRenderAndDropsToIdleFps()
    {
        var input = new FramePacingInput(
            VsyncEnabled: true,
            ExplicitMaxFps: 0,
            DisplayRefreshHz: 144f,
            VirtualHmdRefreshHz: 144f,
            IsWindowMinimizedOrHidden: true,
            IsSwapChainOccluded: false,
            IsDriverActive: false,
            IsInputCaptureActive: false);

        FramePacingDecision decision = ViewportFramePacer.Evaluate(in input);

        Assert.False(decision.ShouldRenderViewport);
        Assert.False(decision.ShouldProbeOcclusion);
        Assert.Equal(ViewportFramePacer.IdleBackgroundFps, decision.TargetFpsCap, precision: 3);
        Assert.False(decision.AllowPrecisionSpinWait);
    }

    [Fact]
    public void Evaluate_SwapChainOccludedVisibleWindow_ProbesOcclusionAndPreservesActiveInput()
    {
        var input = new FramePacingInput(
            VsyncEnabled: true,
            ExplicitMaxFps: 0,
            DisplayRefreshHz: 144f,
            VirtualHmdRefreshHz: 144f,
            IsWindowMinimizedOrHidden: false,
            IsSwapChainOccluded: true,
            IsDriverActive: true,
            IsInputCaptureActive: true);

        FramePacingDecision decision = ViewportFramePacer.Evaluate(in input);

        Assert.False(decision.ShouldRenderViewport);
        Assert.True(decision.ShouldProbeOcclusion);
        Assert.Equal(144.0, decision.TargetFpsCap, precision: 3);
        Assert.True(decision.AllowPrecisionSpinWait);
    }

    [Fact]
    public void ComputeSleepMilliseconds_DistinguishesIdleVsPrecisionSpinWait()
    {
        Assert.Equal(0.0, ViewportFramePacer.ComputeSleepMilliseconds(0.0, allowPrecisionSpinWait: true));
        Assert.Equal(0.0, ViewportFramePacer.ComputeSleepMilliseconds(-0.005, allowPrecisionSpinWait: false));
        Assert.Equal(0.0, ViewportFramePacer.ComputeSleepMilliseconds(double.NaN, allowPrecisionSpinWait: false));

        // Idle mode sleeps the entire remaining duration (zero CPU spin).
        Assert.Equal(66.0, ViewportFramePacer.ComputeSleepMilliseconds(0.066, allowPrecisionSpinWait: false), precision: 3);

        // Precision mode leaves the final 1.5 ms for short spin-wait.
        Assert.Equal(5.5, ViewportFramePacer.ComputeSleepMilliseconds(0.007, allowPrecisionSpinWait: true), precision: 3);
        Assert.Equal(0.0, ViewportFramePacer.ComputeSleepMilliseconds(0.001, allowPrecisionSpinWait: true), precision: 3);
    }
}
