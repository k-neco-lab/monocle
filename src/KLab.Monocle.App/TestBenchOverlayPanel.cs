using System.Numerics;
using KLab.Monocle.Core;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DirectWrite;

namespace KLab.Monocle.App;

/// <summary>
/// First-class graphical VR Test Bench panel docked inside Monocle's windowed Test Mode (`--mode test`).
/// Provides non-occluding interactive control over dual-hand 6DoF position offsets, 3-axis wrist attitude
/// (Yaw/Pitch/Roll + Watch-Check / Neutral presets), analog Trigger/Grip sliders, and all 6 capacitive touches
/// (including ThumbRest) without stealing OS mouse focus or installing WH_MOUSE_LL hooks.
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
    }

    private readonly record struct ButtonHit(string Id, RawRectF Rect);
    private readonly record struct SliderHit(DragSliderKind Kind, RawRectF TrackRect, float Min, float Max);

    private readonly List<ButtonHit> _buttons = [];
    private readonly List<SliderHit> _sliders = [];
    private RawRectF _panelRect;
    private DragSliderKind _dragging = DragSliderKind.None;
    private HandSide _selectedHand = HandSide.Right;
    private Vector3 _leftPosOffset = new(-0.18f, -0.22f, -0.38f);
    private Vector3 _rightPosOffset = new(+0.18f, -0.22f, -0.38f);
    private bool _leftPosOverrideActive;
    private bool _rightPosOverrideActive;

    public HandSide SelectedHand => _selectedHand;

    public bool ContainsPoint(float x, float y) =>
        x >= _panelRect.Left && x <= _panelRect.Right && y >= _panelRect.Top && y <= _panelRect.Bottom;

    public void Render(
        ID2D1DeviceContext ctx,
        IDWriteFactory dwrite,
        float logicalWidth,
        float logicalHeight,
        in MonocleSnapshot snapshot)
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
        using ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.60f));
        using ID2D1SolidColorBrush textPrimary = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite);
        using ID2D1SolidColorBrush textMuted = ctx.CreateSolidColorBrush(SteamVrTheme.TextSecondary);
        using ID2D1SolidColorBrush accentFill = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.24f));
        using ID2D1SolidColorBrush chipIdle = ctx.CreateSolidColorBrush(SteamVrTheme.Rgba(0x14, 0x20, 0x36, 0.90f));
        using ID2D1SolidColorBrush trackBg = ctx.CreateSolidColorBrush(SteamVrTheme.Rgba(0x1E, 0x2D, 0x48, 0.95f));
        using ID2D1SolidColorBrush trackFill = ctx.CreateSolidColorBrush(SteamVrTheme.OpticalGlow);

        using IDWriteTextFormat headerFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.SemiBold, 12f);
        using IDWriteTextFormat labelFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Normal, 10.5f);
        using IDWriteTextFormat chipFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.SemiBold, 10f);
        chipFont.TextAlignment = TextAlignment.Center;
        chipFont.ParagraphAlignment = ParagraphAlignment.Center;

        ctx.FillRectangle(_panelRect, bg);
        ctx.DrawRectangle(_panelRect, border, 1f);

        float pad = 9f;
        float x = left + pad;
        float innerW = w - pad * 2f;
        float y = top + pad;

        ctx.DrawText("MONOCLE TEST BENCH · 无抢焦测试台", headerFont, new RawRectF(x, y, x + innerW, y + 16f), textPrimary);
        y += 20f;

        // Hand selector + quick presets row
        float btnGap = 4f;
        float handBtnW = (innerW - btnGap * 3f) / 4f;
        DrawChip(ctx, chipFont, new RawRectF(x, y, x + handBtnW, y + 20f), "左手 L", _selectedHand == HandSide.Left, "hand_left", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + (handBtnW + btnGap), y, x + handBtnW * 2f + btnGap, y + 20f), "右手 R", _selectedHand == HandSide.Right, "hand_right", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + (handBtnW + btnGap) * 2f, y, x + handBtnW * 3f + btnGap * 2f, y + 20f), "看表", false, "preset_watch", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + (handBtnW + btnGap) * 3f, y, x + innerW, y + 20f), "归零", false, "preset_reset", accentFill, chipIdle, border, textPrimary);
        y += 26f;

        Vector3 posOff = _selectedHand == HandSide.Left ? _leftPosOffset : _rightPosOffset;
        HandAttitudeOffset att = _selectedHand == HandSide.Left ? snapshot.LeftHandAttitude : snapshot.RightHandAttitude;
        ControllerInputState input = _selectedHand == HandSide.Left ? snapshot.LeftInput : snapshot.RightInput;

        // 6DoF Hand Position Offsets (relative to HMD)
        y = DrawSlider(ctx, labelFont, x, y, innerW, "6DoF X (左右)", $"{posOff.X:+0.00;-0.00;0.00}m", posOff.X, -0.60f, 0.60f, DragSliderKind.HandPosX, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "6DoF Y (上下)", $"{posOff.Y:+0.00;-0.00;0.00}m", posOff.Y, -0.60f, 0.40f, DragSliderKind.HandPosY, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "6DoF Z (前后)", $"{posOff.Z:+0.00;-0.00;0.00}m", posOff.Z, -0.80f, -0.05f, DragSliderKind.HandPosZ, textMuted, textPrimary, trackBg, trackFill);
        y += 3f;

        // 3-Axis Wrist Attitude
        y = DrawSlider(ctx, labelFont, x, y, innerW, "手腕 Yaw", $"{att.YawDegrees:F0}°", att.YawDegrees, -135f, 135f, DragSliderKind.WristYaw, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "手腕 Pitch", $"{att.PitchDegrees:F0}°", att.PitchDegrees, -85f, 85f, DragSliderKind.WristPitch, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "手腕 Roll", $"{att.RollDegrees:F0}°", att.RollDegrees, -180f, 180f, DragSliderKind.WristRoll, textMuted, textPrimary, trackBg, trackFill);
        y += 3f;

        // Analog Trigger & Grip
        y = DrawSlider(ctx, labelFont, x, y, innerW, "扳机 Trigger", $"{input.Trigger:F2}", input.Trigger, 0f, 1f, DragSliderKind.Trigger, textMuted, textPrimary, trackBg, trackFill);
        y = DrawSlider(ctx, labelFont, x, y, innerW, "握把 Grip", $"{input.Grip:F2}", input.Grip, 0f, 1f, DragSliderKind.Grip, textMuted, textPrimary, trackBg, trackFill);
        y += 5f;

        ctx.DrawText("电容触摸 / ThumbRest", labelFont, new RawRectF(x, y, x + innerW, y + 14f), textMuted);
        y += 16f;

        float colW = (innerW - btnGap) / 2f;
        float rowH = 20f;
        DrawChip(ctx, chipFont, new RawRectF(x, y, x + colW, y + rowH), "ThumbRest", input.ThumbRestTouch, "touch_thumbrest", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + colW + btnGap, y, x + innerW, y + rowH), "TrigTouch", input.TriggerTouch, "touch_trigger", accentFill, chipIdle, border, textPrimary);
        y += rowH + btnGap;
        DrawChip(ctx, chipFont, new RawRectF(x, y, x + colW, y + rowH), "GripTouch", input.GripTouch, "touch_grip", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + colW + btnGap, y, x + innerW, y + rowH), "PrimTouch", input.PrimaryTouch, "touch_primary", accentFill, chipIdle, border, textPrimary);
        y += rowH + btnGap;
        DrawChip(ctx, chipFont, new RawRectF(x, y, x + colW, y + rowH), "SecTouch", input.SecondaryTouch, "touch_secondary", accentFill, chipIdle, border, textPrimary);
        DrawChip(ctx, chipFont, new RawRectF(x + colW + btnGap, y, x + innerW, y + rowH), "JoyTouch", input.JoystickTouch, "touch_joystick", accentFill, chipIdle, border, textPrimary);
        y += rowH + 8f;

        DrawChip(ctx, chipFont, new RawRectF(x, y, x + innerW, y + 22f), "切换至体验模式 (Experience)", false, "mode_experience", accentFill, chipIdle, border, textPrimary);
    }

    public bool OnMouseButtonDown(float x, float y, MonocleInputController controller)
    {
        if (!ContainsPoint(x, y)) return false;

        foreach (SliderHit s in _sliders)
        {
            if (x >= s.TrackRect.Left - 4f && x <= s.TrackRect.Right + 4f &&
                y >= s.TrackRect.Top - 7f && y <= s.TrackRect.Bottom + 7f)
            {
                _dragging = s.Kind;
                ApplySliderValue(s, x, controller);
                return true;
            }
        }

        foreach (ButtonHit b in _buttons)
        {
            if (x >= b.Rect.Left && x <= b.Rect.Right && y >= b.Rect.Top && y <= b.Rect.Bottom)
            {
                HandleButton(b.Id, controller);
                return true;
            }
        }

        return true;
    }

    public bool OnMouseMove(float x, float y, MonocleInputController controller)
    {
        if (_dragging == DragSliderKind.None) return false;

        foreach (SliderHit s in _sliders)
        {
            if (s.Kind == _dragging)
            {
                ApplySliderValue(s, x, controller);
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

        float trackTop = y + 16f;
        var track = new RawRectF(x, trackTop, x + width, trackTop + 5f);
        ctx.FillRectangle(track, trackBg);

        float norm = Math.Clamp((value - min) / MathF.Max(1e-5f, max - min), 0f, 1f);
        float fillRight = x + width * norm;
        ctx.FillRectangle(new RawRectF(x, trackTop, fillRight, trackTop + 5f), trackFill);
        _sliders.Add(new SliderHit(kind, track, min, max));
        return trackTop + 12f;
    }

    private void ApplySliderValue(SliderHit slider, float x, MonocleInputController controller)
    {
        float norm = Math.Clamp((x - slider.TrackRect.Left) / MathF.Max(1f, slider.TrackRect.Right - slider.TrackRect.Left), 0f, 1f);
        float val = slider.Min + (slider.Max - slider.Min) * norm;

        HandAttitudeOffset curAtt = controller.GetHandAttitude(_selectedHand);
        switch (slider.Kind)
        {
            case DragSliderKind.HandPosX:
            case DragSliderKind.HandPosY:
            case DragSliderKind.HandPosZ:
                UpdateHand6DofPosition(slider.Kind, val, controller);
                break;
            case DragSliderKind.WristYaw:
                controller.SetHandAttitude(_selectedHand, curAtt with { YawDegrees = val });
                ReapplyPositionOverrideIfActive(controller);
                break;
            case DragSliderKind.WristPitch:
                controller.SetHandAttitude(_selectedHand, curAtt with { PitchDegrees = val });
                ReapplyPositionOverrideIfActive(controller);
                break;
            case DragSliderKind.WristRoll:
                controller.SetHandAttitude(_selectedHand, curAtt with { RollDegrees = val });
                ReapplyPositionOverrideIfActive(controller);
                break;
            case DragSliderKind.Trigger:
                controller.SetHandTrigger(_selectedHand, val);
                break;
            case DragSliderKind.Grip:
                controller.SetHandGrip(_selectedHand, val);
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

    private void HandleButton(string id, MonocleInputController controller)
    {
        MonocleSnapshot snap = controller.GetSnapshot();
        ControllerInputState cur = _selectedHand == HandSide.Left ? snap.LeftInput : snap.RightInput;

        switch (id)
        {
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
