using System.Numerics;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace KLab.Monocle.App;

/// <summary>
/// K-Lab pure flat rectangular optical-glow palette, motion curves, flat optical controls,
/// and Direct2D vector icon library.
/// Zero skeuomorphism: 0-2px crisp corners, no linear-gradient convex buttons, no capsule switches,
/// no thick circular drop shadows.
/// </summary>
internal static class SteamVrTheme
{
    // K-Lab Deep-Sea Night Sky Pure Flat Palette
    public static readonly Color4 BackdropDim = Rgba(0x06, 0x0A, 0x12, 0.78f);
    public static readonly Color4 StandbySpaceBg = Rgb(0x0B, 0x11, 0x1E);
    public static readonly Color4 StandbyGridLine = Rgba(0x38, 0xBD, 0xF8, 0.08f);
    public static readonly Color4 MainPanelBg = Rgba(0x0B, 0x11, 0x1E, 0.97f);
    public static readonly Color4 RailBg = Rgb(0x0E, 0x16, 0x26);
    public static readonly Color4 SurfaceCardBg = Rgb(0x10, 0x19, 0x2B);
    public static readonly Color4 SurfaceCardHover = Rgb(0x16, 0x23, 0x3A);
    public static readonly Color4 NavSelectedBg = Rgb(0x13, 0x23, 0x3A);

    // Pure Flat Primary & Secondary Buttons
    public static readonly Color4 PrimaryButtonBg = Rgb(0x02, 0x84, 0xC7);
    public static readonly Color4 PrimaryButtonHover = Rgb(0x0E, 0xA5, 0xE9);
    public static readonly Color4 PrimaryButtonPressed = Rgb(0x03, 0x69, 0xA1);
    public static readonly Color4 SecondaryButtonBg = Rgb(0x13, 0x1F, 0x33);
    public static readonly Color4 SecondaryButtonHover = Rgb(0x1A, 0x2B, 0x45);
    public static readonly Color4 SecondaryButtonPressed = Rgb(0x0F, 0x19, 0x2A);

    // Tracks, Dividers, Borders
    public static readonly Color4 TrackBg = Rgb(0x09, 0x0F, 0x1A);
    public static readonly Color4 SwitchOffBg = Rgb(0x19, 0x25, 0x3A);
    public static readonly Color4 DividerColor = Rgb(0x1E, 0x2D, 0x44);
    public static readonly Color4 SubtleBorder = Rgb(0x23, 0x35, 0x50);
    public static readonly Color4 LeaderLineIdle = Rgb(0x4A, 0x60, 0x7A);

    // Ice-Blue Flat Optical Glow Accents
    public static readonly Color4 OpticalGlow = Rgb(0x38, 0xBD, 0xF8);
    public static readonly Color4 IceBlue = Rgb(0x7D, 0xD3, 0xFC);
    public static readonly Color4 AccentBlue = Rgb(0x0E, 0xA5, 0xE9);

    // Text Hierarchy (WCAG AA >= 4.5:1 on #0B111E / #10192B)
    public static readonly Color4 TextWhite = Rgb(0xF1, 0xF5, 0xF9);
    public static readonly Color4 TextSecondary = Rgb(0xCB, 0xD5, 0xE1);
    public static readonly Color4 TextMuted = Rgb(0x94, 0xA3, 0xB8);
    public static readonly Color4 TextDim = Rgb(0x64, 0x74, 0x8B);

    // Status Indicators
    public static readonly Color4 StatusOnline = Rgb(0x38, 0xBD, 0xF8);
    public static readonly Color4 StatusOffline = Rgb(0x64, 0x74, 0x8B);
    public static readonly Color4 StatusWarning = Rgb(0xF5, 0x9E, 0x0B);

    // Strict 0-2px K-Lab Rectangular Geometry
    public const float PanelRadius = 2f;
    public const float CardRadius = 2f;
    public const float ControlRadius = 2f;

    public static Color4 Rgb(byte r, byte g, byte b) => new(r / 255f, g / 255f, b / 255f, 1.0f);
    public static Color4 Rgba(byte r, byte g, byte b, float a) => new(r / 255f, g / 255f, b / 255f, Math.Clamp(a, 0f, 1f));
    public static Color4 WithAlpha(Color4 c, float a) => new(c.R, c.G, c.B, Math.Clamp(a, 0f, 1f));

    public static Color4 Lerp(Color4 a, Color4 b, float t)
    {
        float k = Math.Clamp(t, 0f, 1f);
        return new Color4(
            a.R + (b.R - a.R) * k,
            a.G + (b.G - a.G) * k,
            a.B + (b.B - a.B) * k,
            a.A + (b.A - a.A) * k);
    }

    public static float EaseOutCubic(float t)
    {
        float x = Math.Clamp(t, 0f, 1f);
        float inv = 1f - x;
        return 1f - inv * inv * inv;
    }

    /// <summary>
    /// Draws a restrained K-Lab flat optical outer glow (2px) and crisp 1px inner ice-blue border
    /// around a 0-2px rectangular frame.
    /// </summary>
    public static void DrawOpticalGlowFrame(
        ID2D1DeviceContext ctx,
        RawRectF rect,
        float radius,
        float hoverT,
        bool isActive,
        bool drawInnerTint = true)
    {
        float h = EaseOutCubic(hoverT);
        float glow = isActive ? MathF.Max(0.85f, h) : h;
        if (glow <= 0.01f)
        {
            return;
        }

        float r = Math.Clamp(radius, 0f, 2f);
        if (drawInnerTint && h > 0.01f)
        {
            using ID2D1SolidColorBrush tintBrush = ctx.CreateSolidColorBrush(WithAlpha(OpticalGlow, 0.08f * h));
            ctx.FillRoundedRectangle(new RoundedRectangle(rect, r, r), tintBrush);
        }

        // Restrained 2px flat outer optical glow
        var outerRect = new RawRectF(rect.Left - 1.5f, rect.Top - 1.5f, rect.Right + 1.5f, rect.Bottom + 1.5f);
        using ID2D1SolidColorBrush outerGlow = ctx.CreateSolidColorBrush(WithAlpha(OpticalGlow, 0.24f * glow));
        ctx.DrawRoundedRectangle(new RoundedRectangle(outerRect, r + 1f, r + 1f), outerGlow, 2.0f);

        // Crisp 1px inner optical border
        Color4 edgeColor = isActive ? OpticalGlow : Lerp(OpticalGlow, IceBlue, 0.45f);
        using ID2D1SolidColorBrush innerStroke = ctx.CreateSolidColorBrush(WithAlpha(edgeColor, 0.92f * glow));
        ctx.DrawRoundedRectangle(new RoundedRectangle(rect, r, r), innerStroke, 1.0f);
    }

    /// <summary>
    /// Draws a 36x18px 2px-radius K-Lab flat rectangular optical toggle switch (zero capsule, zero shadow).
    /// </summary>
    public static void DrawFlatOpticalSwitch(
        ID2D1DeviceContext ctx,
        RawRectF rect,
        float animT,
        float hoverT,
        bool pressed)
    {
        float clampedT = Math.Clamp(animT, 0f, 1f);
        var frame = new RoundedRectangle(rect, ControlRadius, ControlRadius);

        Color4 trackFill = pressed
            ? Lerp(SecondaryButtonPressed, PrimaryButtonPressed, clampedT)
            : Lerp(SwitchOffBg, PrimaryButtonBg, clampedT);
        using (ID2D1SolidColorBrush bgBrush = ctx.CreateSolidColorBrush(trackFill))
        {
            ctx.FillRoundedRectangle(frame, bgBrush);
        }

        float glowStrength = MathF.Max(clampedT * 0.7f, EaseOutCubic(hoverT));
        if (glowStrength > 0.02f)
        {
            var glowRect = new RawRectF(rect.Left - 1.5f, rect.Top - 1.5f, rect.Right + 1.5f, rect.Bottom + 1.5f);
            using ID2D1SolidColorBrush outerGlow = ctx.CreateSolidColorBrush(WithAlpha(OpticalGlow, 0.22f * glowStrength));
            ctx.DrawRoundedRectangle(new RoundedRectangle(glowRect, ControlRadius + 1f, ControlRadius + 1f), outerGlow, 2.0f);
        }

        Color4 borderColor = Lerp(SubtleBorder, clampedT > 0.5f ? IceBlue : OpticalGlow, glowStrength);
        using (ID2D1SolidColorBrush borderBrush = ctx.CreateSolidColorBrush(borderColor))
        {
            ctx.DrawRoundedRectangle(frame, borderBrush, 1.0f);
        }

        // Crisp 12x12px 1px-radius flat square thumb
        float pad = 3.0f;
        float thumbSize = MathF.Max(8f, (rect.Bottom - rect.Top) - pad * 2f);
        float minX = rect.Left + pad;
        float maxX = rect.Right - pad - thumbSize;
        float easedPos = EaseOutCubic(clampedT);
        float thumbX = minX + (maxX - minX) * easedPos;
        var thumbRect = new RawRectF(thumbX, rect.Top + pad, thumbX + thumbSize, rect.Top + pad + thumbSize);

        using ID2D1SolidColorBrush thumbBrush = ctx.CreateSolidColorBrush(
            clampedT > 0.5f ? TextWhite : TextSecondary);
        ctx.FillRoundedRectangle(new RoundedRectangle(thumbRect, 1f, 1f), thumbBrush);
    }

    /// <summary>
    /// Draws a K-Lab flat rectangular optical slider track and crisp rectangular handle (zero pill, zero shadow).
    /// </summary>
    public static void DrawFlatOpticalSlider(
        ID2D1DeviceContext ctx,
        float trackLeft,
        float trackRight,
        float centerY,
        float normalizedValue,
        float hoverT,
        bool dragging)
    {
        float t = Math.Clamp(normalizedValue, 0f, 1f);
        float handleX = trackLeft + t * (trackRight - trackLeft);
        const float halfH = 2.0f;

        var trackRect = new RawRectF(trackLeft, centerY - halfH, trackRight, centerY + halfH);
        using (ID2D1SolidColorBrush trackBrush = ctx.CreateSolidColorBrush(TrackBg))
        using (ID2D1SolidColorBrush trackBorder = ctx.CreateSolidColorBrush(SubtleBorder))
        {
            ctx.FillRoundedRectangle(new RoundedRectangle(trackRect, 1f, 1f), trackBrush);
            ctx.DrawRoundedRectangle(new RoundedRectangle(trackRect, 1f, 1f), trackBorder, 1.0f);
        }

        float fillRight = MathF.Max(trackLeft, handleX);
        if (fillRight > trackLeft + 0.5f)
        {
            var fillRect = new RawRectF(trackLeft, centerY - halfH, fillRight, centerY + halfH);
            Color4 fillCol = dragging || hoverT > 0.2f ? OpticalGlow : PrimaryButtonBg;
            using ID2D1SolidColorBrush fillBrush = ctx.CreateSolidColorBrush(fillCol);
            ctx.FillRoundedRectangle(new RoundedRectangle(fillRect, 1f, 1f), fillBrush);
        }

        float activeH = dragging ? 1f : EaseOutCubic(hoverT);
        const float handleHalfW = 5.0f;
        const float handleHalfH = 8.0f;
        var handleRect = new RawRectF(handleX - handleHalfW, centerY - handleHalfH, handleX + handleHalfW, centerY + handleHalfH);

        if (activeH > 0.01f)
        {
            var glowRect = new RawRectF(handleRect.Left - 1.5f, handleRect.Top - 1.5f, handleRect.Right + 1.5f, handleRect.Bottom + 1.5f);
            using ID2D1SolidColorBrush glowBrush = ctx.CreateSolidColorBrush(WithAlpha(OpticalGlow, 0.28f * activeH));
            ctx.DrawRoundedRectangle(new RoundedRectangle(glowRect, 2f, 2f), glowBrush, 2.0f);
        }

        using ID2D1SolidColorBrush handleFill = ctx.CreateSolidColorBrush(TextWhite);
        using ID2D1SolidColorBrush handleBorder = ctx.CreateSolidColorBrush(
            activeH > 0.05f ? OpticalGlow : SubtleBorder);
        ctx.FillRoundedRectangle(new RoundedRectangle(handleRect, 1.5f, 1.5f), handleFill);
        ctx.DrawRoundedRectangle(new RoundedRectangle(handleRect, 1.5f, 1.5f), handleBorder, 1.0f);
    }
}

/// <summary>
/// Frame-interpolated hover and switch transition tracker.
/// </summary>
internal sealed class UiAnimationState
{
    private readonly Dictionary<string, float> _hover = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float> _switch = new(StringComparer.Ordinal);
    private double _lastTime = -1.0;

    public float LastDeltaSeconds { get; private set; } = 0.016f;

    public void BeginFrame(double nowSeconds)
    {
        if (_lastTime < 0.0)
        {
            LastDeltaSeconds = 0.016f;
        }
        else
        {
            LastDeltaSeconds = (float)Math.Clamp(nowSeconds - _lastTime, 0.001, 0.05);
        }
        _lastTime = nowSeconds;
    }

    public float StepHover(string id, bool hovered, bool snapInstant = false)
    {
        float target = hovered ? 1f : 0f;
        if (snapInstant)
        {
            _hover[id] = target;
            return target;
        }

        float current = _hover.GetValueOrDefault(id, target);
        float rate = LastDeltaSeconds / 0.14f;
        float next = MoveToward(current, target, rate);
        _hover[id] = next;
        return next;
    }

    public float StepSwitch(string id, bool isOn, bool snapInstant = false)
    {
        float target = isOn ? 1f : 0f;
        if (snapInstant || !_switch.TryGetValue(id, out float current))
        {
            _switch[id] = target;
            return target;
        }

        float rate = LastDeltaSeconds / 0.16f;
        float next = MoveToward(current, target, rate);
        _switch[id] = next;
        return next;
    }

    public void Reset()
    {
        _hover.Clear();
        _switch.Clear();
        _lastTime = -1.0;
    }

    private static float MoveToward(float current, float target, float maxDelta)
    {
        if (MathF.Abs(target - current) <= maxDelta) return target;
        return current + MathF.Sign(target - current) * maxDelta;
    }
}

/// <summary>
/// Crisp procedural Direct2D vector icons for K-Lab flat navigation and status indicators.
/// </summary>
internal static class SteamVrIcons
{
    public static void DrawHeadset(ID2D1DeviceContext ctx, Vector2 c, float size, ID2D1Brush brush, float stroke = 1.6f)
    {
        float w = size * 0.50f;
        float h = size * 0.28f;
        var visor = new RoundedRectangle(new RawRectF(c.X - w, c.Y - h, c.X + w, c.Y + h), 2f, 2f);
        ctx.DrawRoundedRectangle(visor, brush, stroke);

        // Nose bridge notch
        ctx.DrawLine(new Vector2(c.X - size * 0.10f, c.Y + h), new Vector2(c.X, c.Y + h * 0.35f), brush, stroke);
        ctx.DrawLine(new Vector2(c.X + size * 0.10f, c.Y + h), new Vector2(c.X, c.Y + h * 0.35f), brush, stroke);

        // Side strap lugs
        ctx.DrawLine(new Vector2(c.X - w - size * 0.08f, c.Y - h * 0.35f), new Vector2(c.X - w - size * 0.08f, c.Y + h * 0.35f), brush, stroke);
        ctx.DrawLine(new Vector2(c.X + w + size * 0.08f, c.Y - h * 0.35f), new Vector2(c.X + w + size * 0.08f, c.Y + h * 0.35f), brush, stroke);

        // Twin lens highlights
        float lensR = size * 0.07f;
        ctx.DrawEllipse(new Ellipse(new Vector2(c.X - w * 0.42f, c.Y - h * 0.05f), lensR, lensR), brush, stroke * 0.85f);
        ctx.DrawEllipse(new Ellipse(new Vector2(c.X + w * 0.42f, c.Y - h * 0.05f), lensR, lensR), brush, stroke * 0.85f);
    }

    public static void DrawAimCrosshair(ID2D1DeviceContext ctx, Vector2 c, float size, ID2D1Brush brush, float stroke = 1.5f)
    {
        float r = size * 0.32f;
        float outer = size * 0.46f;
        float inner = size * 0.18f;
        var box = new RoundedRectangle(new RawRectF(c.X - r, c.Y - r, c.X + r, c.Y + r), 1.5f, 1.5f);
        ctx.DrawRoundedRectangle(box, brush, stroke);
        ctx.DrawLine(new Vector2(c.X - outer, c.Y), new Vector2(c.X - inner, c.Y), brush, stroke);
        ctx.DrawLine(new Vector2(c.X + inner, c.Y), new Vector2(c.X + outer, c.Y), brush, stroke);
        ctx.DrawLine(new Vector2(c.X, c.Y - outer), new Vector2(c.X, c.Y - inner), brush, stroke);
        ctx.DrawLine(new Vector2(c.X, c.Y + inner), new Vector2(c.X, c.Y + outer), brush, stroke);
        ctx.FillRectangle(new RawRectF(c.X - 1.2f, c.Y - 1.2f, c.X + 1.2f, c.Y + 1.2f), brush);
    }

    public static void DrawController(ID2D1DeviceContext ctx, Vector2 c, float size, ID2D1Brush brush, float stroke = 1.5f)
    {
        float ringR = size * 0.27f;
        var ringCenter = new Vector2(c.X, c.Y - size * 0.12f);
        ctx.DrawEllipse(new Ellipse(ringCenter, ringR * 1.15f, ringR * 0.84f), brush, stroke);

        float stemW = size * 0.13f;
        var stem = new RoundedRectangle(
            new RawRectF(c.X - stemW, c.Y + size * 0.08f, c.X + stemW, c.Y + size * 0.44f),
            1.5f, 1.5f);
        ctx.DrawRoundedRectangle(stem, brush, stroke);

        ctx.FillRectangle(new RawRectF(c.X - size * 0.13f, c.Y - size * 0.17f, c.X - size * 0.05f, c.Y - size * 0.09f), brush);
        ctx.FillRectangle(new RawRectF(c.X + size * 0.07f, c.Y - size * 0.19f, c.X + size * 0.13f, c.Y - size * 0.13f), brush);
        ctx.FillRectangle(new RawRectF(c.X + size * 0.11f, c.Y - size * 0.10f, c.X + size * 0.17f, c.Y - size * 0.04f), brush);
    }

    public static void DrawConnectionPulse(ID2D1DeviceContext ctx, Vector2 c, float size, ID2D1Brush brush, float stroke = 1.5f)
    {
        float s = size * 0.44f;
        Vector2 p0 = new(c.X - s, c.Y + s * 0.08f);
        Vector2 p1 = new(c.X - s * 0.48f, c.Y + s * 0.08f);
        Vector2 p2 = new(c.X - s * 0.22f, c.Y - s * 0.62f);
        Vector2 p3 = new(c.X + s * 0.12f, c.Y + s * 0.62f);
        Vector2 p4 = new(c.X + s * 0.38f, c.Y - s * 0.18f);
        Vector2 p5 = new(c.X + s * 0.56f, c.Y + s * 0.08f);
        Vector2 p6 = new(c.X + s, c.Y + s * 0.08f);

        ctx.DrawLine(p0, p1, brush, stroke);
        ctx.DrawLine(p1, p2, brush, stroke);
        ctx.DrawLine(p2, p3, brush, stroke);
        ctx.DrawLine(p3, p4, brush, stroke);
        ctx.DrawLine(p4, p5, brush, stroke);
        ctx.DrawLine(p5, p6, brush, stroke);
        ctx.FillRectangle(new RawRectF(p6.X - 1.5f, p6.Y - 1.5f, p6.X + 1.5f, p6.Y + 1.5f), brush);
    }

    public static void DrawUpdateArrow(ID2D1DeviceContext ctx, Vector2 c, float size, ID2D1Brush brush, float stroke = 1.5f)
    {
        float half = size * 0.38f;
        float topY = c.Y - half;
        float arrowTipY = c.Y + size * 0.14f;
        float trayY = c.Y + half;
        // Downward arrow stem & chevron
        ctx.DrawLine(new Vector2(c.X, topY), new Vector2(c.X, arrowTipY), brush, stroke);
        ctx.DrawLine(new Vector2(c.X - half * 0.62f, arrowTipY - half * 0.55f), new Vector2(c.X, arrowTipY), brush, stroke);
        ctx.DrawLine(new Vector2(c.X + half * 0.62f, arrowTipY - half * 0.55f), new Vector2(c.X, arrowTipY), brush, stroke);
        // Bottom tray bracket
        ctx.DrawLine(new Vector2(c.X - half, trayY - size * 0.16f), new Vector2(c.X - half, trayY), brush, stroke);
        ctx.DrawLine(new Vector2(c.X - half, trayY), new Vector2(c.X + half, trayY), brush, stroke);
        ctx.DrawLine(new Vector2(c.X + half, trayY), new Vector2(c.X + half, trayY - size * 0.16f), brush, stroke);
    }

    public static void DrawPlayLaunch(ID2D1DeviceContext ctx, Vector2 c, float size, ID2D1Brush brush)
    {
        using ID2D1Factory factory = ctx.Factory;
        using ID2D1PathGeometry path = factory.CreatePathGeometry();
        using (ID2D1GeometrySink sink = path.Open())
        {
            float r = size * 0.40f;
            sink.BeginFigure(new Vector2(c.X - r * 0.65f, c.Y - r * 0.90f), FigureBegin.Filled);
            sink.AddLine(new Vector2(c.X + r * 0.95f, c.Y));
            sink.AddLine(new Vector2(c.X - r * 0.65f, c.Y + r * 0.90f));
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
        ctx.FillGeometry(path, brush);
    }
}
