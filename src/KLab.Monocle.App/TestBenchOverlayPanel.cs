using System.Numerics;
using KLab.Monocle.Core;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DirectWrite;

namespace KLab.Monocle.App;

internal enum TestBenchTab
{
    Controls = 0,
    Perf = 1,
}

/// <summary>
/// First-class graphical VR Test Bench panel docked inside Monocle's windowed Test Mode (`--mode test`).
/// Provides non-occluding interactive control over dual-hand 6DoF poses/inputs (`操控`)
/// and generic real-time performance stress simulation + frame telemetry (`负载`)
/// without stealing OS mouse focus or installing WH_MOUSE_LL hooks.
/// </summary>
internal sealed class TestBenchOverlayPanel
{
    public const float PanelWidth = 280f;

    private enum DragSliderKind
    {
        None,
        HandPosX,
        HandPosY,
        HandPosZ,
        WristYaw,
        WristPitch,
        WristRoll,
        Trigger,
        Grip,
        PerfGpuMs,
        PerfVramMb,
        PerfCpuThreads,
        PerfCpuDuty,
        PerfDropEveryN,
        PerfExtraDelayMs,
    }

    private readonly record struct ButtonHit(string Id, RawRectF Rect);
    private readonly record struct SliderHit(DragSliderKind Kind, RawRectF TrackRect, float Min, float Max);

    private readonly List<ButtonHit> _buttons = [];
    private readonly List<SliderHit> _sliders = [];
    private RawRectF _panelRect;
    private DragSliderKind _dragging = DragSliderKind.None;
    private TestBenchTab _activeTab = TestBenchTab.Controls;
    private HandSide _selectedHand = HandSide.Right;
    private Vector3 _leftPosOffset = new(-0.18f, -0.22f, -0.38f);
    private Vector3 _rightPosOffset = new(+0.18f, -0.22f, -0.38f);
    private bool _leftPosOverrideActive;
    private bool _rightPosOverrideActive;

    public HandSide SelectedHand => _selectedHand;
    public TestBenchTab ActiveTab => _activeTab;

    public void SetActiveTabForVerification(TestBenchTab tab)
    {
        _activeTab = tab;
    }

    public bool ContainsPoint(float x, float y) =>
        x >= _panelRect.Left && x <= _panelRect.Right && y >= _panelRect.Top && y <= _panelRect.Bottom;

    public void Render(
        ID2D1DeviceContext ctx,
        IDWriteFactory dwrite,
        float logicalWidth,
        float logicalHeight,
        in MonocleSnapshot snapshot,
        in PerfSimulationProfile perfProfile = default,
        in PerfTelemetrySnapshot perfTelemetry = default)
    {
        _buttons.Clear();
        _sliders.Clear();

        float margin = 8f;
        float w = MathF.Min(PanelWidth, MathF.Max(236f, logicalWidth * 0.34f));
        float h = MathF.Min(524f, MathF.Max(320f, logicalHeight - margin * 2f));
        float left = MathF.Max(margin, logicalWidth - w - margin);
        float top = margin;
        _panelRect = new RawRectF(left, top, left + w, top + h);

        using ID2D1SolidColorBrush bg = ctx.CreateSolidColorBrush(SteamVrTheme.Rgba(0x0B, 0x11, 0x1E, 0.94f));
        using ID2D1SolidColorBrush cardBg = ctx.CreateSolidColorBrush(SteamVrTheme.Rgba(0x10, 0x19, 0x2B, 0.94f));
        using ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.60f));
        using ID2D1SolidColorBrush subtleBorder = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.28f));
        using ID2D1SolidColorBrush textPrimary = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite);
        using ID2D1SolidColorBrush textMuted = ctx.CreateSolidColorBrush(SteamVrTheme.TextSecondary);
        using ID2D1SolidColorBrush accentText = ctx.CreateSolidColorBrush(SteamVrTheme.OpticalGlow);
        using ID2D1SolidColorBrush accentFill = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.24f));
        using ID2D1SolidColorBrush chipIdle = ctx.CreateSolidColorBrush(SteamVrTheme.Rgba(0x14, 0x20, 0x36, 0.90f));
        using ID2D1SolidColorBrush trackBg = ctx.CreateSolidColorBrush(SteamVrTheme.Rgba(0x1E, 0x2D, 0x48, 0.95f));
        using ID2D1SolidColorBrush trackFill = ctx.CreateSolidColorBrush(SteamVrTheme.OpticalGlow);

        using IDWriteTextFormat headerFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.SemiBold, 12f);
        using IDWriteTextFormat labelFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Normal, 10.5f);
        using IDWriteTextFormat valueFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.SemiBold, 10.5f);
        using IDWriteTextFormat chipFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.SemiBold, 10f);
        chipFont.TextAlignment = TextAlignment.Center;
        chipFont.ParagraphAlignment = ParagraphAlignment.Center;

        ctx.FillRectangle(_panelRect, bg);
        ctx.DrawRectangle(_panelRect, border, 1f);

        float pad = 9f;
        float x = left + pad;
        float innerW = w - pad * 2f;
        float y = top + pad;

        ctx.DrawText("MONOCLE 测试台", headerFont, new RawRectF(x, y, x + innerW, y + 16f), textPrimary);
        y += 19f;

        // 2-tab switcher: 操控 / 负载
        float btnGap = 4f;
        float tabW = (innerW - btnGap) / 2f;
        DrawChip(ctx, chipFont, new RawRectF(x, y, x + tabW, y + 20f), "操控", _activeTab == TestBenchTab.Controls, "tab_controls", accentFill, chipIdle, border, textPrimary);
        string perfTabLabel = perfProfile.IsActive ? "负载 · 运行中" : "负载";
        DrawChip(ctx, chipFont, new RawRectF(x + tabW + btnGap, y, x + innerW, y + 20f), perfTabLabel, _activeTab == TestBenchTab.Perf, "tab_perf", accentFill, chipIdle, border, textPrimary);
        y += 25f;

        if (_activeTab == TestBenchTab.Controls)
        {
            RenderControlsTab(ctx, labelFont, chipFont, x, y, innerW, btnGap, in snapshot, textPrimary, textMuted, accentFill, chipIdle, border, trackBg, trackFill);
        }
        else
        {
            RenderPerfTab(ctx, labelFont, valueFont, chipFont, x, y, innerW, btnGap, in perfProfile, in perfTelemetry, cardBg, subtleBorder, textPrimary, textMuted, accentText, accentFill, chipIdle, border, trackBg, trackFill);
        }
    }

    private void RenderControlsTab(
        ID2D1DeviceContext ctx,
        IDWriteTextFormat labelFont,
        IDWriteTextFormat chipFont,
        float x,
        float y,
        float innerW,
        float btnGap,
        in MonocleSnapshot snapshot,
        ID2D1SolidColorBrush textPrimary,
        ID2D1SolidColorBrush textMuted,
        ID2D1SolidColorBrush accentFill,
        ID2D1SolidColorBrush chipIdle,
        ID2D1SolidColorBrush border,
        ID2D1SolidColorBrush trackBg,
        ID2D1SolidColorBrush trackFill)
    {
        float handBtnW = (innerW - btnGap * 3f) / 4f;
        DrawChip(ctx, chipFont, new RawRectF(x, y, x + handBtnW, y + 20f), "左手 L", _selectedHand == HandSide.Left, "hand_left", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + (handBtnW + btnGap), y, x + handBtnW * 2f + btnGap, y + 20f), "右手 R", _selectedHand == HandSide.Right, "hand_right", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + (handBtnW + btnGap) * 2f, y, x + handBtnW * 3f + btnGap * 2f, y + 20f), "看表", false, "preset_watch", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + (handBtnW + btnGap) * 3f, y, x + innerW, y + 20f), "归零", false, "preset_reset", accentFill, chipIdle, border, textPrimary);
        y += 24f;

        Vector3 posOff = _selectedHand == HandSide.Left ? _leftPosOffset : _rightPosOffset;
        HandAttitudeOffset att = _selectedHand == HandSide.Left ? snapshot.LeftHandAttitude : snapshot.RightHandAttitude;
        ControllerInputState input = _selectedHand == HandSide.Left ? snapshot.LeftInput : snapshot.RightInput;

        y = DrawSlider(ctx, labelFont, x, y, innerW, "6DoF X 左右", $"{posOff.X:+0.00;-0.00;0.00}m", posOff.X, -0.60f, 0.60f, DragSliderKind.HandPosX, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "6DoF Y 上下", $"{posOff.Y:+0.00;-0.00;0.00}m", posOff.Y, -0.60f, 0.40f, DragSliderKind.HandPosY, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "6DoF Z 前后", $"{posOff.Z:+0.00;-0.00;0.00}m", posOff.Z, -0.80f, -0.05f, DragSliderKind.HandPosZ, textMuted, textPrimary, trackBg, trackFill);
        y += 2f;

        y = DrawSlider(ctx, labelFont, x, y, innerW, "手腕偏航 Yaw", $"{att.YawDegrees:F0}°", att.YawDegrees, -135f, 135f, DragSliderKind.WristYaw, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "手腕俯仰 Pitch", $"{att.PitchDegrees:F0}°", att.PitchDegrees, -85f, 85f, DragSliderKind.WristPitch, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "手腕滚转 Roll", $"{att.RollDegrees:F0}°", att.RollDegrees, -180f, 180f, DragSliderKind.WristRoll, textMuted, textPrimary, trackBg, trackFill);
        y += 2f;

        y = DrawSlider(ctx, labelFont, x, y, innerW, "扳机 Trigger", $"{input.Trigger:F2}", input.Trigger, 0f, 1f, DragSliderKind.Trigger, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "握把 Grip", $"{input.Grip:F2}", input.Grip, 0f, 1f, DragSliderKind.Grip, textMuted, textPrimary, trackBg, trackFill);
        y += 4f;

        ctx.DrawText("电容触摸", labelFont, new RawRectF(x, y, x + innerW, y + 14f), textMuted);
        y += 15f;

        float colW = (innerW - btnGap) / 2f;
        float rowH = 19f;
        DrawChip(ctx, chipFont, new RawRectF(x, y, x + colW, y + rowH), "ThumbRest", input.ThumbRestTouch, "touch_thumbrest", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + colW + btnGap, y, x + innerW, y + rowH), "TrigTouch", input.TriggerTouch, "touch_trigger", accentFill, chipIdle, border, textPrimary);
        y += rowH + btnGap;
        DrawChip(ctx, chipFont, new RawRectF(x, y, x + colW, y + rowH), "GripTouch", input.GripTouch, "touch_grip", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + colW + btnGap, y, x + innerW, y + rowH), "PrimTouch", input.PrimaryTouch, "touch_primary", accentFill, chipIdle, border, textPrimary);
        y += rowH + btnGap;
        DrawChip(ctx, chipFont, new RawRectF(x, y, x + colW, y + rowH), "SecTouch", input.SecondaryTouch, "touch_secondary", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + colW + btnGap, y, x + innerW, y + rowH), "JoyTouch", input.JoystickTouch, "touch_joystick", accentFill, chipIdle, border, textPrimary);
        y += rowH + 6f;

        DrawChip(ctx, chipFont, new RawRectF(x, y, x + innerW, y + 21f), "切换至体验模式", false, "mode_experience", accentFill, chipIdle, border, textPrimary);
    }

    private void RenderPerfTab(
        ID2D1DeviceContext ctx,
        IDWriteTextFormat labelFont,
        IDWriteTextFormat valueFont,
        IDWriteTextFormat chipFont,
        float x,
        float y,
        float innerW,
        float btnGap,
        in PerfSimulationProfile profile,
        in PerfTelemetrySnapshot telemetry,
        ID2D1SolidColorBrush cardBg,
        ID2D1SolidColorBrush subtleBorder,
        ID2D1SolidColorBrush textPrimary,
        ID2D1SolidColorBrush textMuted,
        ID2D1SolidColorBrush accentText,
        ID2D1SolidColorBrush accentFill,
        ID2D1SolidColorBrush chipIdle,
        ID2D1SolidColorBrush border,
        ID2D1SolidColorBrush trackBg,
        ID2D1SolidColorBrush trackFill)
    {
        y = DrawSlider(ctx, labelFont, x, y, innerW, "GPU 负载", $"{profile.SceneGpuLoadMs:F1} ms", (float)profile.SceneGpuLoadMs, 0f, 20f, DragSliderKind.PerfGpuMs, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "显存占用", $"{profile.VramReservationMb} MB", profile.VramReservationMb, 0f, 4096f, DragSliderKind.PerfVramMb, textMuted, textPrimary, trackBg, trackFill);
        y += 3f;

        int maxUiThreads = Math.Clamp(Math.Max(1, CpuContentionWorker.MaxSafeThreads), 1, 16);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "CPU 线程", $"{profile.CpuContentionThreads} 核", profile.CpuContentionThreads, 0f, maxUiThreads, DragSliderKind.PerfCpuThreads, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "CPU 占空比", $"{profile.CpuContentionDuty * 100.0:F0}%", (float)profile.CpuContentionDuty, 0f, 1f, DragSliderKind.PerfCpuDuty, textMuted, textPrimary, trackBg, trackFill);
        y += 3f;

        string dropLabel = profile.FrameDropEveryN >= 2 ? $"每 {profile.FrameDropEveryN} 帧" : "关闭";
        float dropSliderVal = profile.FrameDropEveryN >= 2 ? Math.Clamp(profile.FrameDropEveryN, 2, 30) : 0f;
        y = DrawSlider(ctx, labelFont, x, y, innerW, "掉帧间隔", dropLabel, dropSliderVal, 0f, 30f, DragSliderKind.PerfDropEveryN, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "附加延迟", $"{profile.ExtraFrameDelayMs:F1} ms", (float)profile.ExtraFrameDelayMs, 0f, 50f, DragSliderKind.PerfExtraDelayMs, textMuted, textPrimary, trackBg, trackFill);
        y += 6f;

        DrawChip(ctx, chipFont, new RawRectF(x, y, x + innerW, y + 22f), "一键归零", false, "perf_reset", accentFill, chipIdle, border, textPrimary);
        y += 28f;

        // Compact live frame telemetry readout card
        float cardH = 112f;
        var cardRect = new RawRectF(x, y, x + innerW, y + cardH);
        ctx.FillRectangle(cardRect, cardBg);
        ctx.DrawRectangle(cardRect, subtleBorder, 1f);

        float cx = x + 8f;
        float cy = y + 6f;
        float cw = innerW - 16f;
        ctx.DrawText("实时帧时序读数", labelFont, new RawRectF(cx, cy, cx + cw, cy + 14f), accentText);
        cy += 18f;

        float halfW = (cw - btnGap) / 2f;
        DrawMetricPair(ctx, labelFont, valueFont, cx, cy, halfW, "实时帧率", $"{telemetry.EffectiveFps:F1} FPS", textMuted, textPrimary);
        DrawMetricPair(ctx, labelFont, valueFont, cx + halfW + btnGap, cy, halfW, "P95 帧时", $"{telemetry.FrameIntervalP95Ms:F1} ms", textMuted, textPrimary);
        cy += 30f;

        DrawMetricPair(ctx, labelFont, valueFont, cx, cy, halfW, "掉帧率", $"{telemetry.ReprojectionRatio * 100.0:F1}%", textMuted, textPrimary);
        DrawMetricPair(ctx, labelFont, valueFont, cx + halfW + btnGap, cy, halfW, "GPU 耗时", $"{telemetry.SceneGpuAvgMs:F1} ms", textMuted, textPrimary);
        cy += 30f;

        string resSummary = $"{telemetry.DisplayWidth}x{telemetry.DisplayHeight} @ {telemetry.TargetHz:F0} Hz · 样本 {telemetry.SampleCount}";
        ctx.DrawText(resSummary, labelFont, new RawRectF(cx, cy, cx + cw, cy + 14f), textMuted);

        y = cardRect.Bottom + 8f;
        DrawChip(ctx, chipFont, new RawRectF(x, y, x + innerW, y + 21f), "切换至体验模式", false, "mode_experience", accentFill, chipIdle, border, textPrimary);
    }

    private static void DrawMetricPair(
        ID2D1DeviceContext ctx,
        IDWriteTextFormat labelFont,
        IDWriteTextFormat valueFont,
        float x,
        float y,
        float width,
        string label,
        string value,
        ID2D1SolidColorBrush labelBrush,
        ID2D1SolidColorBrush valueBrush)
    {
        ctx.DrawText(label, labelFont, new RawRectF(x, y, x + width, y + 13f), labelBrush);
        ctx.DrawText(value, valueFont, new RawRectF(x, y + 13f, x + width, y + 28f), valueBrush);
    }

    public bool OnMouseButtonDown(
        float x,
        float y,
        MonocleInputController controller,
        PerfSimulationProfile currentPerf = default,
        Action<PerfSimulationProfile>? onPerfChanged = null)
    {
        if (!ContainsPoint(x, y)) return false;

        foreach (SliderHit s in _sliders)
        {
            if (x >= s.TrackRect.Left - 4f && x <= s.TrackRect.Right + 4f &&
                y >= s.TrackRect.Top - 7f && y <= s.TrackRect.Bottom + 7f)
            {
                _dragging = s.Kind;
                ApplySliderValue(s, x, controller, currentPerf, onPerfChanged);
                return true;
            }
        }

        foreach (ButtonHit b in _buttons)
        {
            if (x >= b.Rect.Left && x <= b.Rect.Right && y >= b.Rect.Top && y <= b.Rect.Bottom)
            {
                HandleButton(b.Id, controller, onPerfChanged);
                return true;
            }
        }

        return true;
    }

    public bool OnMouseMove(
        float x,
        float y,
        MonocleInputController controller,
        PerfSimulationProfile currentPerf = default,
        Action<PerfSimulationProfile>? onPerfChanged = null)
    {
        if (_dragging == DragSliderKind.None) return false;

        foreach (SliderHit s in _sliders)
        {
            if (s.Kind == _dragging)
            {
                ApplySliderValue(s, x, controller, currentPerf, onPerfChanged);
                return true;
            }
        }

        return false;
    }

    public void OnMouseButtonUp()
    {
        _dragging = DragSliderKind.None;
    }

    private void DrawChip(
        ID2D1DeviceContext ctx,
        IDWriteTextFormat font,
        RawRectF rect,
        string label,
        bool active,
        string id,
        ID2D1SolidColorBrush activeFill,
        ID2D1SolidColorBrush idleFill,
        ID2D1SolidColorBrush border,
        ID2D1SolidColorBrush textBrush)
    {
        ctx.FillRectangle(rect, active ? activeFill : idleFill);
        ctx.DrawRectangle(rect, border, active ? 1.25f : 0.75f);
        ctx.DrawText(label, font, rect, textBrush);
        _buttons.Add(new ButtonHit(id, rect));
    }

    private float DrawSlider(
        ID2D1DeviceContext ctx,
        IDWriteTextFormat font,
        float x,
        float y,
        float width,
        string label,
        string valueText,
        float value,
        float min,
        float max,
        DragSliderKind kind,
        ID2D1SolidColorBrush labelBrush,
        ID2D1SolidColorBrush valBrush,
        ID2D1SolidColorBrush trackBg,
        ID2D1SolidColorBrush trackFill)
    {
        ctx.DrawText(label, font, new RawRectF(x, y, x + width * 0.65f, y + 14f), labelBrush);
        ctx.DrawText(valueText, font, new RawRectF(x + width * 0.65f, y, x + width, y + 14f), valBrush);

        float trackTop = y + 15f;
        var track = new RawRectF(x, trackTop, x + width, trackTop + 5f);
        ctx.FillRectangle(track, trackBg);

        float norm = Math.Clamp((value - min) / MathF.Max(1e-5f, max - min), 0f, 1f);
        float fillRight = x + width * norm;
        ctx.FillRectangle(new RawRectF(x, trackTop, fillRight, trackTop + 5f), trackFill);
        _sliders.Add(new SliderHit(kind, track, min, max));
        return trackTop + 11f;
    }

    private void ApplySliderValue(
        SliderHit slider,
        float x,
        MonocleInputController controller,
        PerfSimulationProfile currentPerf,
        Action<PerfSimulationProfile>? onPerfChanged)
    {
        float norm = Math.Clamp((x - slider.TrackRect.Left) / MathF.Max(1f, slider.TrackRect.Right - slider.TrackRect.Left), 0f, 1f);
        float val = slider.Min + (slider.Max - slider.Min) * norm;

        switch (slider.Kind)
        {
            case DragSliderKind.HandPosX:
            case DragSliderKind.HandPosY:
            case DragSliderKind.HandPosZ:
                UpdateHand6DofPosition(slider.Kind, val, controller);
                break;
            case DragSliderKind.WristYaw:
            {
                HandAttitudeOffset curAtt = controller.GetHandAttitude(_selectedHand);
                controller.SetHandAttitude(_selectedHand, curAtt with { YawDegrees = val });
                ReapplyPositionOverrideIfActive(controller);
                break;
            }
            case DragSliderKind.WristPitch:
            {
                HandAttitudeOffset curAtt = controller.GetHandAttitude(_selectedHand);
                controller.SetHandAttitude(_selectedHand, curAtt with { PitchDegrees = val });
                ReapplyPositionOverrideIfActive(controller);
                break;
            }
            case DragSliderKind.WristRoll:
            {
                HandAttitudeOffset curAtt = controller.GetHandAttitude(_selectedHand);
                controller.SetHandAttitude(_selectedHand, curAtt with { RollDegrees = val });
                ReapplyPositionOverrideIfActive(controller);
                break;
            }
            case DragSliderKind.Trigger:
                controller.SetHandTrigger(_selectedHand, val);
                break;
            case DragSliderKind.Grip:
                controller.SetHandGrip(_selectedHand, val);
                break;
            case DragSliderKind.PerfGpuMs:
                onPerfChanged?.Invoke((currentPerf with { SceneGpuLoadMs = Math.Round(val * 2.0) / 2.0 }).Normalize());
                break;
            case DragSliderKind.PerfVramMb:
                onPerfChanged?.Invoke((currentPerf with { VramReservationMb = ((int)Math.Round(val / 64.0)) * 64 }).Normalize());
                break;
            case DragSliderKind.PerfCpuThreads:
                onPerfChanged?.Invoke((currentPerf with { CpuContentionThreads = (int)Math.Round(val) }).Normalize());
                break;
            case DragSliderKind.PerfCpuDuty:
                onPerfChanged?.Invoke((currentPerf with { CpuContentionDuty = Math.Round(val * 20.0) / 20.0 }).Normalize());
                break;
            case DragSliderKind.PerfDropEveryN:
            {
                int rounded = (int)Math.Round(val);
                int effective = rounded < 2 ? 0 : rounded;
                onPerfChanged?.Invoke((currentPerf with { FrameDropEveryN = effective }).Normalize());
                break;
            }
            case DragSliderKind.PerfExtraDelayMs:
                onPerfChanged?.Invoke((currentPerf with { ExtraFrameDelayMs = Math.Round(val * 2.0) / 2.0 }).Normalize());
                break;
        }
    }

    private void UpdateHand6DofPosition(DragSliderKind kind, float val, MonocleInputController controller)
    {
        ref Vector3 off = ref (_selectedHand == HandSide.Left ? ref _leftPosOffset : ref _rightPosOffset);
        off = kind switch
        {
            DragSliderKind.HandPosX => off with { X = val },
            DragSliderKind.HandPosY => off with { Y = val },
            DragSliderKind.HandPosZ => off with { Z = val },
            _ => off,
        };
        if (_selectedHand == HandSide.Left) _leftPosOverrideActive = true;
        else _rightPosOverrideActive = true;
        ReapplyPositionOverrideIfActive(controller);
    }

    private void ReapplyPositionOverrideIfActive(MonocleInputController controller)
    {
        bool active = _selectedHand == HandSide.Left ? _leftPosOverrideActive : _rightPosOverrideActive;
        if (!active) return;

        Vector3 localOff = _selectedHand == HandSide.Left ? _leftPosOffset : _rightPosOffset;
        MonocleSnapshot snap = controller.GetSnapshot();
        HandAttitudeOffset att = controller.GetHandAttitude(_selectedHand);
        Quaternion localRot = MonocleProjection.CreateRotationFromYawPitch(att.YawDegrees, att.PitchDegrees, att.RollDegrees);
        Vector3 worldTipPos = snap.HmdPose.Position + Vector3.Transform(localOff, snap.HmdPose.Rotation);
        Quaternion worldTipRot = Quaternion.Normalize(snap.HmdPose.Rotation * localRot);
        Pose root = ControllerProfileOffsets.OculusTouch.SolveRootPoseFromTipPose(new Pose(worldTipPos, worldTipRot, true), _selectedHand);
        controller.SetHandPoseOverride(_selectedHand, root);
    }

    private void HandleButton(string id, MonocleInputController controller, Action<PerfSimulationProfile>? onPerfChanged)
    {
        MonocleSnapshot snap = controller.GetSnapshot();
        ControllerInputState cur = _selectedHand == HandSide.Left ? snap.LeftInput : snap.RightInput;

        switch (id)
        {
            case "tab_controls":
                _activeTab = TestBenchTab.Controls;
                _dragging = DragSliderKind.None;
                break;
            case "tab_perf":
                _activeTab = TestBenchTab.Perf;
                _dragging = DragSliderKind.None;
                break;
            case "hand_left":
                _selectedHand = HandSide.Left;
                controller.SetActiveHand(HandSide.Left);
                break;
            case "hand_right":
                _selectedHand = HandSide.Right;
                controller.SetActiveHand(HandSide.Right);
                break;
            case "preset_watch":
                controller.ApplyTestBenchPreset(_selectedHand, "watch_check");
                ReapplyPositionOverrideIfActive(controller);
                break;
            case "preset_reset":
                if (_selectedHand == HandSide.Left)
                {
                    _leftPosOffset = new(-0.18f, -0.22f, -0.38f);
                    _leftPosOverrideActive = false;
                }
                else
                {
                    _rightPosOffset = new(+0.18f, -0.22f, -0.38f);
                    _rightPosOverrideActive = false;
                }
                controller.SetHandPoseOverride(_selectedHand, null);
                controller.ApplyTestBenchPreset(_selectedHand, "neutral");
                controller.SetHandInput(_selectedHand, ControllerInputState.Empty);
                break;
            case "perf_reset":
                onPerfChanged?.Invoke(PerfSimulationProfile.Inactive);
                break;
            case "touch_thumbrest":
                controller.SetHandButton(_selectedHand, ControllerButton.ThumbRestTouch, !cur.ThumbRestTouch);
                break;
            case "touch_trigger":
                controller.SetHandButton(_selectedHand, ControllerButton.TriggerTouch, !cur.TriggerTouch);
                break;
            case "touch_grip":
                controller.SetHandButton(_selectedHand, ControllerButton.GripTouch, !cur.GripTouch);
                break;
            case "touch_primary":
                controller.SetHandButton(_selectedHand, ControllerButton.PrimaryTouch, !cur.PrimaryTouch);
                break;
            case "touch_secondary":
                controller.SetHandButton(_selectedHand, ControllerButton.SecondaryTouch, !cur.SecondaryTouch);
                break;
            case "touch_joystick":
                controller.SetHandButton(_selectedHand, ControllerButton.JoystickTouch, !cur.JoystickTouch);
                break;
            case "mode_experience":
                controller.SetRunMode(MonocleRunMode.Experience);
                break;
        }
    }
}
