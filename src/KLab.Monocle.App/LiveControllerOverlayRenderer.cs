using System.Globalization;
using System.Numerics;
using KLab.Monocle.Core;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace KLab.Monocle.App;

/// <summary>
/// Bottom-right real-time dual Oculus Touch mini controller overlay.
/// Renders in pure K-Lab flat rectangular optical-glow style (#0B111E ~82% glass, 2px crisp corners,
/// #38BDF8 / #7DD3FC ice-blue active optical glow) with live 360° 2D thumbstick vectors,
/// real-time button highlights, analog Trigger/Grip bars, TriggerTouch accent, active-hand frame glow,
/// and wrist-rotation attitude badge.
/// </summary>
internal sealed class LiveControllerOverlayRenderer : IDisposable
{
    public const float OverlayWidth = 304f;
    public const float OverlayHeight = 148f;
    public const float ViewportMargin = 16f;

    private IDWriteTextFormat? _headerFont;
    private IDWriteTextFormat? _tagFont;
    private IDWriteTextFormat? _microFont;
    private IDWriteTextFormat? _microRightFont;
    private IDWriteTextFormat? _microCenterFont;

    public void Render(
        ID2D1DeviceContext ctx,
        IDWriteFactory dwrite,
        ViewportRect vp,
        in MonocleSnapshot snapshot,
        MonocleBindingsConfig bindings)
    {
        if (!snapshot.ShowControllerOverlay)
        {
            return;
        }

        if (vp.Width < OverlayWidth + ViewportMargin * 2f || vp.Height < OverlayHeight + ViewportMargin * 2f)
        {
            return;
        }

        EnsureFonts(dwrite);

        float left = MathF.Round(vp.X + vp.Width - ViewportMargin - OverlayWidth);
        float top = MathF.Round(vp.Y + vp.Height - ViewportMargin - OverlayHeight);
        var panelRect = new RawRectF(left, top, left + OverlayWidth, top + OverlayHeight);
        var panelFrame = new RoundedRectangle(panelRect, SteamVrTheme.PanelRadius, SteamVrTheme.PanelRadius);

        using (ID2D1SolidColorBrush bg = ctx.CreateSolidColorBrush(SteamVrTheme.Rgba(0x0B, 0x11, 0x1E, 0.84f)))
        using (ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.SubtleBorder, 0.85f)))
        {
            ctx.FillRoundedRectangle(panelFrame, bg);
            ctx.DrawRoundedRectangle(panelFrame, border, 1.0f);
        }

        const float pad = 8f;
        const float gap = 8f;
        float cardW = (OverlayWidth - pad * 2f - gap) * 0.5f;
        float cardH = OverlayHeight - pad * 2f;

        var leftCard = new RawRectF(left + pad, top + pad, left + pad + cardW, top + pad + cardH);
        var rightCard = new RawRectF(leftCard.Right + gap, top + pad, leftCard.Right + gap + cardW, top + pad + cardH);

        DrawHandCard(
            ctx,
            leftCard,
            HandSide.Left,
            isActiveHand: snapshot.ActiveHand == HandSide.Left,
            input: snapshot.LeftInput,
            stick: snapshot.LeftStickOutput,
            attitude: snapshot.LeftHandAttitude,
            snapshot: in snapshot,
            bindings: bindings);

        DrawHandCard(
            ctx,
            rightCard,
            HandSide.Right,
            isActiveHand: snapshot.ActiveHand == HandSide.Right,
            input: snapshot.RightInput,
            stick: snapshot.RightStickOutput,
            attitude: snapshot.RightHandAttitude,
            snapshot: in snapshot,
            bindings: bindings);
    }

    private void DrawHandCard(
        ID2D1DeviceContext ctx,
        RawRectF rect,
        HandSide side,
        bool isActiveHand,
        in ControllerInputState input,
        Vector2 stick,
        in HandAttitudeOffset attitude,
        in MonocleSnapshot snapshot,
        MonocleBindingsConfig bindings)
    {
        bool isLeft = side == HandSide.Left;
        var frame = new RoundedRectangle(rect, SteamVrTheme.CardRadius, SteamVrTheme.CardRadius);

        Color4 cardBgColor = isActiveHand
            ? SteamVrTheme.Rgba(0x10, 0x1B, 0x2E, 0.90f)
            : SteamVrTheme.Rgba(0x0E, 0x16, 0x26, 0.72f);

        using (ID2D1SolidColorBrush bg = ctx.CreateSolidColorBrush(cardBgColor))
        {
            ctx.FillRoundedRectangle(frame, bg);
        }

        if (isActiveHand)
        {
            var outerGlow = new RawRectF(rect.Left - 1.5f, rect.Top - 1.5f, rect.Right + 1.5f, rect.Bottom + 1.5f);
            using ID2D1SolidColorBrush glowBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.24f));
            using ID2D1SolidColorBrush activeBorder = ctx.CreateSolidColorBrush(SteamVrTheme.OpticalGlow);
            ctx.DrawRoundedRectangle(new RoundedRectangle(outerGlow, SteamVrTheme.CardRadius + 1f, SteamVrTheme.CardRadius + 1f), glowBrush, 2.0f);
            ctx.DrawRoundedRectangle(frame, activeBorder, 1.5f);
        }
        else
        {
            using ID2D1SolidColorBrush idleBorder = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.SubtleBorder, 0.80f));
            ctx.DrawRoundedRectangle(frame, idleBorder, 1.0f);
        }

        // 1. Header row: L/R + optional "主手" badge + optional wrist rotation attitude badge
        float hdrTop = rect.Top + 4f;
        float hdrBottom = rect.Top + 20f;
        using (ID2D1SolidColorBrush sideBrush = ctx.CreateSolidColorBrush(isActiveHand ? SteamVrTheme.TextWhite : SteamVrTheme.TextMuted))
        {
            ctx.DrawText(isLeft ? "L" : "R", _headerFont!, new RawRectF(rect.Left + 7f, hdrTop, rect.Left + 22f, hdrBottom), sideBrush);
        }

        if (isActiveHand)
        {
            var primaryRect = new RawRectF(rect.Left + 21f, hdrTop + 1f, rect.Left + 51f, hdrBottom - 1f);
            var primaryFrame = new RoundedRectangle(primaryRect, 1.5f, 1.5f);
            using ID2D1SolidColorBrush pillBg = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.22f));
            using ID2D1SolidColorBrush pillBorder = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.85f));
            using ID2D1SolidColorBrush pillText = ctx.CreateSolidColorBrush(SteamVrTheme.IceBlue);
            ctx.FillRoundedRectangle(primaryFrame, pillBg);
            ctx.DrawRoundedRectangle(primaryFrame, pillBorder, 0.9f);
            ctx.DrawText("主手", _tagFont!, primaryRect, pillText);
        }

        bool hasAttitude = HudOverlayState.HasNonZeroAttitude(in attitude);
        bool showWrist = hasAttitude || (isActiveHand && snapshot.IsWristRotateHeld);
        if (showWrist)
        {
            float dominantDeg = MathF.Abs(attitude.YawDegrees) >= MathF.Abs(attitude.PitchDegrees)
                ? (MathF.Abs(attitude.YawDegrees) >= MathF.Abs(attitude.RollDegrees) ? attitude.YawDegrees : attitude.RollDegrees)
                : (MathF.Abs(attitude.PitchDegrees) >= MathF.Abs(attitude.RollDegrees) ? attitude.PitchDegrees : attitude.RollDegrees);
            string wristText = hasAttitude
                ? string.Format(CultureInfo.InvariantCulture, "↻{0:+0;-0;0}°", MathF.Round(dominantDeg))
                : "↻";

            var wristRect = new RawRectF(rect.Right - 46f, hdrTop + 1f, rect.Right - 5f, hdrBottom - 1f);
            var wristFrame = new RoundedRectangle(wristRect, 1.5f, 1.5f);
            using ID2D1SolidColorBrush wBg = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, snapshot.IsWristRotateHeld && isActiveHand ? 0.34f : 0.18f));
            using ID2D1SolidColorBrush wBorder = ctx.CreateSolidColorBrush(SteamVrTheme.OpticalGlow);
            using ID2D1SolidColorBrush wText = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite);
            ctx.FillRoundedRectangle(wristFrame, wBg);
            ctx.DrawRoundedRectangle(wristFrame, wBorder, 0.9f);
            ctx.DrawText(wristText, _tagFont!, wristRect, wText);
        }

        // 2. Middle left: 2D Joystick circular well + real-time 360° vector
        Vector2 stickCenter = new(rect.Left + 34f, rect.Top + 46f);
        const float stickRadius = 18.5f;
        bool mouseStickHighlighted = isActiveHand && snapshot.IsMouseStickHeld;
        DrawJoystickWell(ctx, stickCenter, stickRadius, stick, mouseStickHighlighted, input.JoystickClick);

        // Stick keycap caption below well
        float stickHintTop = rect.Top + 69f;
        float stickHintBottom = rect.Top + 85f;
        string leftClickKey = HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionLeftStickClick));
        string activeClickKey = HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionStickClick));
        string mouseStickKey = HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionMouseStick));

        if (isLeft)
        {
            DrawStickHintRow(
                ctx,
                new RawRectF(rect.Left + 5f, stickHintTop, rect.Left + 64f, stickHintBottom),
                axesText: "WASD",
                clickText: leftClickKey,
                axesLit: stick.LengthSquared() > 0.01f,
                clickLit: input.JoystickClick);
        }
        else
        {
            DrawStickHintRow(
                ctx,
                new RawRectF(rect.Left + 5f, stickHintTop, rect.Left + 64f, stickHintBottom),
                axesText: $"{mouseStickKey}/方向",
                clickText: activeClickKey,
                axesLit: stick.LengthSquared() > 0.01f || mouseStickHighlighted,
                clickLit: input.JoystickClick);
        }

        // 3. Middle right: 3 real-time face / menu button chips
        float btnLeft = rect.Left + 68f;
        float btnRight = rect.Right - 6f;
        const float btnH = 18f;
        const float btnGap = 4f;
        float btnY = rect.Top + 24f;

        if (isLeft)
        {
            string xKey = HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionLeftPrimaryX));
            string yKey = HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionLeftSecondaryY));
            string sysKey = HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionLeftMenu));

            DrawMiniButtonChip(ctx, new RawRectF(btnLeft, btnY, btnRight, btnY + btnH), "X", xKey, input.PrimaryClick);
            btnY += btnH + btnGap;
            DrawMiniButtonChip(ctx, new RawRectF(btnLeft, btnY, btnRight, btnY + btnH), "Y", yKey, input.SecondaryClick);
            btnY += btnH + btnGap;
            DrawMiniButtonChip(ctx, new RawRectF(btnLeft, btnY, btnRight, btnY + btnH), "Sys", sysKey, input.SystemClick || input.MenuClick);
        }
        else
        {
            string aKey = ShortenButtonKeycap(HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionRightPrimaryA)));
            string bKey = ShortenButtonKeycap(HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionRightSecondaryB)));
            string menuKey = ShortenButtonKeycap(HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionRightMenu)));

            DrawMiniButtonChip(ctx, new RawRectF(btnLeft, btnY, btnRight, btnY + btnH), "A", aKey, input.PrimaryClick);
            btnY += btnH + btnGap;
            DrawMiniButtonChip(ctx, new RawRectF(btnLeft, btnY, btnRight, btnY + btnH), "B", bKey, input.SecondaryClick);
            btnY += btnH + btnGap;
            DrawMiniButtonChip(ctx, new RawRectF(btnLeft, btnY, btnRight, btnY + btnH), "Menu", menuKey, input.MenuClick || input.SystemClick);
        }

        // 4. Subtle divider + bottom analog Trigger & Grip bars
        float divY = rect.Top + 90f;
        using (ID2D1SolidColorBrush div = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.DividerColor, 0.85f)))
        {
            ctx.DrawLine(new Vector2(rect.Left + 6f, divY), new Vector2(rect.Right - 6f, divY), div, 1.0f);
        }

        string trigKey = isActiveHand
            ? HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionTrigger))
            : string.Empty;
        string gripKey = isActiveHand
            ? HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionGripActive))
            : string.Empty;
        string touchKey = HudOverlayState.FormatCompactKeycap(bindings.GetBinding(MonocleBindingsConfig.ActionTriggerTouch));

        DrawAnalogBarRow(
            ctx,
            new RawRectF(rect.Left + 6f, rect.Top + 94f, rect.Right - 6f, rect.Top + 108f),
            label: "Trig",
            value: input.Trigger,
            keyHint: trigKey,
            touchActive: input.TriggerTouch,
            touchKeyHint: touchKey);

        DrawAnalogBarRow(
            ctx,
            new RawRectF(rect.Left + 6f, rect.Top + 112f, rect.Right - 6f, rect.Top + 126f),
            label: "Grip",
            value: input.Grip,
            keyHint: gripKey,
            touchActive: false,
            touchKeyHint: string.Empty);
    }

    private static void DrawJoystickWell(
        ID2D1DeviceContext ctx,
        Vector2 center,
        float radius,
        Vector2 stick,
        bool mouseStickHighlighted,
        bool stickClicked)
    {
        float len = stick.Length();
        Vector2 clamped = len > 1f ? stick / len : stick;

        if (mouseStickHighlighted)
        {
            using ID2D1SolidColorBrush outerGlow = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.28f));
            ctx.DrawEllipse(new Ellipse(center, radius + 2.5f, radius + 2.5f), outerGlow, 2.2f);
        }

        using ID2D1SolidColorBrush trackFill = ctx.CreateSolidColorBrush(
            stickClicked ? SteamVrTheme.Rgba(0x0E, 0x2B, 0x45, 0.95f) : SteamVrTheme.TrackBg);
        using ID2D1SolidColorBrush ringBorder = ctx.CreateSolidColorBrush(
            mouseStickHighlighted || stickClicked ? SteamVrTheme.OpticalGlow : SteamVrTheme.SubtleBorder);
        using ID2D1SolidColorBrush axisBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.DividerColor, 0.90f));

        ctx.FillEllipse(new Ellipse(center, radius, radius), trackFill);
        ctx.DrawLine(new Vector2(center.X - radius + 2.5f, center.Y), new Vector2(center.X + radius - 2.5f, center.Y), axisBrush, 0.9f);
        ctx.DrawLine(new Vector2(center.X, center.Y - radius + 2.5f), new Vector2(center.X, center.Y + radius - 2.5f), axisBrush, 0.9f);
        ctx.DrawEllipse(new Ellipse(center, radius, radius), ringBorder, mouseStickHighlighted ? 1.5f : 1.0f);

        float travel = radius - 3.5f;
        Vector2 dot = new(center.X + clamped.X * travel, center.Y - clamped.Y * travel);

        if (len > 0.04f)
        {
            using ID2D1SolidColorBrush vecBrush = ctx.CreateSolidColorBrush(SteamVrTheme.OpticalGlow);
            using ID2D1SolidColorBrush dotFill = ctx.CreateSolidColorBrush(SteamVrTheme.IceBlue);
            using ID2D1SolidColorBrush dotRim = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite);

            ctx.DrawLine(center, dot, vecBrush, 1.6f);
            ctx.FillEllipse(new Ellipse(dot, 3.6f, 3.6f), dotFill);
            ctx.DrawEllipse(new Ellipse(dot, 3.6f, 3.6f), dotRim, 0.8f);
        }
        else
        {
            Color4 idleDotCol = mouseStickHighlighted || stickClicked ? SteamVrTheme.OpticalGlow : SteamVrTheme.LeaderLineIdle;
            using ID2D1SolidColorBrush idleDot = ctx.CreateSolidColorBrush(idleDotCol);
            ctx.FillEllipse(new Ellipse(center, 2.5f, 2.5f), idleDot);
        }
    }

    private void DrawStickHintRow(
        ID2D1DeviceContext ctx,
        RawRectF rect,
        string axesText,
        string clickText,
        bool axesLit,
        bool clickLit)
    {
        float midX = rect.Left + (rect.Right - rect.Left) * 0.54f;
        var axesRect = new RawRectF(rect.Left, rect.Top, midX - 2f, rect.Bottom);
        var clickRect = new RawRectF(midX, rect.Top, rect.Right, rect.Bottom);

        using (ID2D1SolidColorBrush axesBrush = ctx.CreateSolidColorBrush(axesLit ? SteamVrTheme.IceBlue : SteamVrTheme.TextMuted))
        {
            ctx.DrawText(axesText, _microFont!, axesRect, axesBrush);
        }

        var clickFrame = new RoundedRectangle(clickRect, 1.5f, 1.5f);
        using ID2D1SolidColorBrush clickBg = ctx.CreateSolidColorBrush(
            clickLit ? SteamVrTheme.PrimaryButtonBg : SteamVrTheme.Rgba(0x09, 0x0F, 0x1A, 0.85f));
        using ID2D1SolidColorBrush clickBorder = ctx.CreateSolidColorBrush(
            clickLit ? SteamVrTheme.IceBlue : SteamVrTheme.WithAlpha(SteamVrTheme.SubtleBorder, 0.8f));
        using ID2D1SolidColorBrush clickFg = ctx.CreateSolidColorBrush(
            clickLit ? SteamVrTheme.TextWhite : SteamVrTheme.TextDim);

        ctx.FillRoundedRectangle(clickFrame, clickBg);
        ctx.DrawRoundedRectangle(clickFrame, clickBorder, 0.8f);
        ctx.DrawText(clickText, _microCenterFont!, clickRect, clickFg);
    }

    private void DrawMiniButtonChip(
        ID2D1DeviceContext ctx,
        RawRectF rect,
        string vrLabel,
        string keyLabel,
        bool pressed)
    {
        var frame = new RoundedRectangle(rect, 1.5f, 1.5f);
        using ID2D1SolidColorBrush bg = ctx.CreateSolidColorBrush(
            pressed ? SteamVrTheme.PrimaryButtonHover : SteamVrTheme.Rgba(0x09, 0x0F, 0x1A, 0.85f));
        using ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(
            pressed ? SteamVrTheme.IceBlue : SteamVrTheme.WithAlpha(SteamVrTheme.SubtleBorder, 0.85f));
        using ID2D1SolidColorBrush labelBrush = ctx.CreateSolidColorBrush(
            pressed ? SteamVrTheme.TextWhite : SteamVrTheme.TextSecondary);
        using ID2D1SolidColorBrush keyBrush = ctx.CreateSolidColorBrush(
            pressed ? SteamVrTheme.TextWhite : SteamVrTheme.TextMuted);

        ctx.FillRoundedRectangle(frame, bg);
        ctx.DrawRoundedRectangle(frame, border, 0.9f);

        ctx.DrawText(vrLabel, _microFont!, new RawRectF(rect.Left + 5f, rect.Top, rect.Left + 34f, rect.Bottom), labelBrush);
        ctx.DrawText(keyLabel, _microRightFont!, new RawRectF(rect.Left + 26f, rect.Top, rect.Right - 4f, rect.Bottom), keyBrush);
    }

    private void DrawAnalogBarRow(
        ID2D1DeviceContext ctx,
        RawRectF rect,
        string label,
        float value,
        string keyHint,
        bool touchActive,
        string touchKeyHint)
    {
        float clamped = Math.Clamp(value, 0f, 1f);
        bool hasRightHint = !string.IsNullOrEmpty(keyHint) || touchActive;
        bool hasCompoundTouchHint = touchActive && !string.IsNullOrEmpty(touchKeyHint) && !string.IsNullOrEmpty(keyHint);
        float labelW = 24f;
        float rightW = hasCompoundTouchHint ? 36f : (hasRightHint ? 24f : 0f);

        float barLeft = rect.Left + labelW + 4f;
        float barRight = rect.Right - rightW - (hasRightHint ? 4f : 0f);
        float barTop = rect.Top + 3f;
        float barBottom = rect.Bottom - 3f;
        var barRect = new RawRectF(barLeft, barTop, barRight, barBottom);
        var barFrame = new RoundedRectangle(barRect, 1f, 1f);

        using (ID2D1SolidColorBrush labelBrush = ctx.CreateSolidColorBrush(
            clamped > 0.05f || touchActive ? SteamVrTheme.IceBlue : SteamVrTheme.TextMuted))
        {
            ctx.DrawText(label, _microFont!, new RawRectF(rect.Left, rect.Top, rect.Left + labelW + 2f, rect.Bottom), labelBrush);
        }

        using (ID2D1SolidColorBrush trackBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TrackBg))
        using (ID2D1SolidColorBrush borderBrush = ctx.CreateSolidColorBrush(
            touchActive ? SteamVrTheme.IceBlue : (clamped > 0.05f ? SteamVrTheme.OpticalGlow : SteamVrTheme.SubtleBorder)))
        {
            ctx.FillRoundedRectangle(barFrame, trackBrush);
            if (clamped > 0.01f)
            {
                float fillRight = barLeft + (barRight - barLeft) * clamped;
                var fillRect = new RawRectF(barLeft, barTop, fillRight, barBottom);
                using ID2D1SolidColorBrush fillBrush = ctx.CreateSolidColorBrush(
                    clamped > 0.85f ? SteamVrTheme.IceBlue : SteamVrTheme.OpticalGlow);
                ctx.FillRoundedRectangle(new RoundedRectangle(fillRect, 1f, 1f), fillBrush);
            }
            ctx.DrawRoundedRectangle(barFrame, borderBrush, touchActive ? 1.1f : 0.85f);
        }

        if (hasRightHint)
        {
            string rightText = touchActive && !string.IsNullOrEmpty(touchKeyHint)
                ? (string.IsNullOrEmpty(keyHint) ? touchKeyHint : $"{touchKeyHint}·{keyHint}")
                : keyHint;
            using ID2D1SolidColorBrush hintBrush = ctx.CreateSolidColorBrush(
                touchActive || clamped > 0.5f ? SteamVrTheme.IceBlue : SteamVrTheme.TextDim);
            ctx.DrawText(rightText, _microRightFont!, new RawRectF(barRight + 2f, rect.Top, rect.Right, rect.Bottom), hintBrush);
        }
    }

    private static string ShortenButtonKeycap(string key) =>
        key switch
        {
            "Space" => "Spc",
            _ => key,
        };

    private void EnsureFonts(IDWriteFactory dwrite)
    {
        if (_headerFont is not null)
        {
            return;
        }

        _headerFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.SemiBold, 11.5f);
        _headerFont.ParagraphAlignment = ParagraphAlignment.Center;

        _tagFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Medium, 9.5f);
        _tagFont.TextAlignment = TextAlignment.Center;
        _tagFont.ParagraphAlignment = ParagraphAlignment.Center;

        _microFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Normal, 9.5f);
        _microFont.ParagraphAlignment = ParagraphAlignment.Center;

        _microRightFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Medium, 9.5f);
        _microRightFont.TextAlignment = TextAlignment.Trailing;
        _microRightFont.ParagraphAlignment = ParagraphAlignment.Center;

        _microCenterFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Medium, 9.0f);
        _microCenterFont.TextAlignment = TextAlignment.Center;
        _microCenterFont.ParagraphAlignment = ParagraphAlignment.Center;
    }

    public void Dispose()
    {
        _headerFont?.Dispose();
        _tagFont?.Dispose();
        _microFont?.Dispose();
        _microRightFont?.Dispose();
        _microCenterFont?.Dispose();
        _headerFont = null;
        _tagFont = null;
        _microFont = null;
        _microRightFont = null;
        _microCenterFont = null;
    }
}
