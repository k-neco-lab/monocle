using System.Numerics;
using System.Reflection;
using KLab.Monocle.Core;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.WIC;
using AlphaMode = Vortice.DCommon.AlphaMode;
using D2DInterpolationMode = Vortice.Direct2D1.InterpolationMode;
using PixelFormat = Vortice.DCommon.PixelFormat;
using WicPixelFormat = Vortice.WIC.PixelFormat;

namespace KLab.Monocle.App;

/// <summary>
/// Renders the K-Lab flat rectangular optical-glow Left & Right Oculus Touch dual-wield binding diagram
/// aligned with v14 symmetric controls, plus 3 structured lower category cards (View &amp; Aim, HMD Height,
/// System &amp; Overlay) with clickable 2px-radius keycaps for instant rebinding.
/// </summary>
internal sealed class TouchDiagramRenderer : IDisposable
{
    private const string LeftResourceName = "KLab.Monocle.App.Assets.oculus_touch_left.png";
    private const string RightResourceName = "KLab.Monocle.App.Assets.oculus_touch_right.png";

    private ID2D1DeviceContext? _boundCtx;
    private ID2D1Bitmap1? _leftTouchBitmap;
    private ID2D1Bitmap1? _rightTouchBitmap;

    internal readonly record struct CalloutSpec(
        string Id,
        string? ActionId,
        string Title,
        string? FixedKeyLabel,
        string? Subtitle,
        bool IsRightHand,
        float AnchorU,
        float AnchorV);

    internal readonly record struct CategoryItemSpec(
        string ActionId,
        string Label);

    internal readonly record struct CategoryCardSpec(
        string Id,
        string Title,
        int Columns,
        float Weight,
        CategoryItemSpec[] Items);

    private static readonly CalloutSpec[] LeftCallouts =
    [
        new("touch_l_stick", null, "左摇杆移动", "W/A/S/D", "水平 2D 摇杆输入", false, 0.665f, 0.205f),
        new("touch_l_sys", MonocleBindingsConfig.ActionLeftMenu, "左手系统/菜单", null, "SteamVR 面板", false, 0.495f, 0.260f),
        new("touch_l_stick_click", MonocleBindingsConfig.ActionLeftStickClick, "左摇杆按下", null, "冲刺 / 摇杆点击", false, 0.665f, 0.268f),
        new("touch_l_x", MonocleBindingsConfig.ActionLeftPrimaryX, "左手确认（X）", null, "固定左手 X", false, 0.530f, 0.335f),
        new("touch_l_y", MonocleBindingsConfig.ActionLeftSecondaryY, "左手取消（Y）", null, "固定左手 Y", false, 0.640f, 0.370f),
    ];

    private static readonly CalloutSpec[] RightCallouts =
    [
        new("touch_r_stick", MonocleBindingsConfig.ActionStickClick, "右摇杆 (↑↓←→)", null, "摇杆按下 · 点此改绑", true, 0.345f, 0.215f),
        new("touch_r_menu", MonocleBindingsConfig.ActionRightMenu, "右手菜单", null, "菜单键", true, 0.515f, 0.260f),
        new("touch_r_a", MonocleBindingsConfig.ActionRightPrimaryA, "右手确认（A）", null, "固定右手 A", true, 0.480f, 0.335f),
        new("touch_r_b", MonocleBindingsConfig.ActionRightSecondaryB, "右手取消（B）", null, "固定右手 B", true, 0.370f, 0.370f),
        new("touch_r_grip", MonocleBindingsConfig.ActionGripActive, "主手握持", null, "Grip 握持", true, 0.650f, 0.555f),
        new("touch_r_trigger", MonocleBindingsConfig.ActionTrigger, "主手主扳机", null, "Trigger 主扳机", true, 0.195f, 0.545f),
    ];

    private static readonly CategoryCardSpec[] LowerCategories =
    [
        new(
            "cat_aim",
            "视角与瞄准",
            Columns: 2,
            Weight: 0.405f,
            [
                new(MonocleBindingsConfig.ActionAimHold, "按住瞄准"),
                new(MonocleBindingsConfig.ActionAimToggle, "切换瞄准"),
                new(MonocleBindingsConfig.ActionMouseStick, "360° 推摇杆"),
                new(MonocleBindingsConfig.ActionWristRotate, "手腕三轴旋转"),
                new(MonocleBindingsConfig.ActionTriggerTouch, "扳机轻触"),
                new(MonocleBindingsConfig.ActionResetPose, "重置姿态"),
            ]),
        new(
            "cat_height",
            "头显身高",
            Columns: 1,
            Weight: 0.225f,
            [
                new(MonocleBindingsConfig.ActionToggleCrouch, "蹲下高度"),
                new(MonocleBindingsConfig.ActionToggleProne, "低姿高度"),
                new(MonocleBindingsConfig.ActionMoveUp, "升高身高"),
                new(MonocleBindingsConfig.ActionMoveDown, "降低身高"),
            ]),
        new(
            "cat_system",
            "系统与浮层",
            Columns: 2,
            Weight: 0.370f,
            [
                new(MonocleBindingsConfig.ActionTogglePauseMenu, "设置面板"),
                new(MonocleBindingsConfig.ActionReleaseMouseCapture, "释放鼠标"),
                new(MonocleBindingsConfig.ActionToggleControllerOverlay, "实时手柄浮层"),
                new(MonocleBindingsConfig.ActionToggleHandSway, "自然摆动"),
                new(MonocleBindingsConfig.ActionCycleGamepadStickMode, "物理手柄"),
                new(MonocleBindingsConfig.ActionToggleActiveHand, "切换主手"),
            ]),
    ];

    public const float LowerSectionHeight = 148f;
    public const float LowerSectionTopGap = 12f;

    public float Render(
        ID2D1DeviceContext ctx,
        RawRectF area,
        double nowSeconds,
        MonocleBindingsConfig bindings,
        HandSide activeHand,
        string? rebindingActionId,
        float mouseX,
        float mouseY,
        bool mouseDown,
        UiAnimationState anim,
        bool snapAnim,
        IDWriteTextFormat titleFont,
        IDWriteTextFormat keyFont,
        IDWriteTextFormat subFont,
        IDWriteTextFormat captionFont,
        Action<string, RawRectF> registerHit)
    {
        EnsureBitmaps(ctx);

        float totalW = area.Right - area.Left;
        float availableH = area.Bottom - area.Top;

        const float minDiagramH = 266f;
        float diagramH = MathF.Max(minDiagramH, availableH - LowerSectionHeight - LowerSectionTopGap);
        float diagramBottom = area.Top + diagramH;

        float cardW = Math.Clamp(totalW * 0.265f, 184f, 224f);
        float leftCardRight = area.Left + cardW;
        float rightCardLeft = area.Right - cardW;

        // Center stage for Left & Right Oculus Touch controllers
        float stageLeft = leftCardRight + 14f;
        float stageRight = rightCardLeft - 14f;
        float stageW = MathF.Max(180f, stageRight - stageLeft);

        const float controllerGap = 12f;
        float maxCtrlW = (stageW - controllerGap) * 0.5f;
        float maxCtrlH = diagramH - 36f;
        const float aspect = 571f / 581f;
        float ctrlW = MathF.Min(maxCtrlW, maxCtrlH * aspect);
        float ctrlH = ctrlW / aspect;

        float pairW = ctrlW * 2f + controllerGap;
        float pairStartX = stageLeft + (stageW - pairW) * 0.5f;
        float ctrlTop = area.Top + (diagramH - 22f - ctrlH) * 0.5f;

        var leftCtrlRect = new RawRectF(pairStartX, ctrlTop, pairStartX + ctrlW, ctrlTop + ctrlH);
        var rightCtrlRect = new RawRectF(leftCtrlRect.Right + controllerGap, ctrlTop, leftCtrlRect.Right + controllerGap + ctrlW, ctrlTop + ctrlH);

        // K-Lab 2px rectangular stage frames behind each controller
        DrawControllerStageCard(ctx, leftCtrlRect, "左手 Touch", activeHand == HandSide.Left, captionFont);
        DrawControllerStageCard(ctx, rightCtrlRect, "右手 Touch", activeHand == HandSide.Right, captionFont);

        if (_leftTouchBitmap is not null)
        {
            ctx.DrawBitmap(_leftTouchBitmap, leftCtrlRect, 0.94f, D2DInterpolationMode.HighQualityCubic, null, null);
        }
        if (_rightTouchBitmap is not null)
        {
            ctx.DrawBitmap(_rightTouchBitmap, rightCtrlRect, 0.94f, D2DInterpolationMode.HighQualityCubic, null, null);
        }

        // Compute stacked callout cards independently for Left (5) & Right (6)
        const float cardGap = 5f;
        int maxCount = Math.Max(LeftCallouts.Length, RightCallouts.Length);
        float cardH = Math.Clamp((diagramH - cardGap * (maxCount - 1) - 4f) / maxCount, 38f, 48f);

        float leftStackH = cardH * LeftCallouts.Length + cardGap * (LeftCallouts.Length - 1);
        float leftStackTop = area.Top + (diagramH - leftStackH) * 0.5f;
        float rightStackH = cardH * RightCallouts.Length + cardGap * (RightCallouts.Length - 1);
        float rightStackTop = area.Top + (diagramH - rightStackH) * 0.5f;

        var drawCalls = new List<(CalloutSpec Spec, RawRectF CardRect, Vector2 Anchor, bool Hovered, bool Rebinding, float HoverT)>(LeftCallouts.Length + RightCallouts.Length);

        for (int i = 0; i < LeftCallouts.Length; i++)
        {
            float y = leftStackTop + i * (cardH + cardGap);
            var lRect = new RawRectF(area.Left, y, leftCardRight, y + cardH);
            CalloutSpec ls = LeftCallouts[i];
            bool lHover = Contains(lRect, mouseX, mouseY);
            bool lRebind = ls.ActionId is not null && string.Equals(rebindingActionId, ls.ActionId, StringComparison.OrdinalIgnoreCase);
            float lHoverT = anim.StepHover(ls.Id, lHover || lRebind, snapAnim);
            Vector2 lAnchor = new(
                leftCtrlRect.Left + ctrlW * ls.AnchorU,
                leftCtrlRect.Top + ctrlH * ls.AnchorV);
            drawCalls.Add((ls, lRect, lAnchor, lHover, lRebind, lHoverT));
        }

        for (int i = 0; i < RightCallouts.Length; i++)
        {
            float y = rightStackTop + i * (cardH + cardGap);
            var rRect = new RawRectF(rightCardLeft, y, area.Right, y + cardH);
            CalloutSpec rs = RightCallouts[i];
            bool rHover = Contains(rRect, mouseX, mouseY);
            bool rRebind = rs.ActionId is not null && string.Equals(rebindingActionId, rs.ActionId, StringComparison.OrdinalIgnoreCase);
            float rHoverT = anim.StepHover(rs.Id, rHover || rRebind, snapAnim);
            Vector2 rAnchor = new(
                rightCtrlRect.Left + ctrlW * rs.AnchorU,
                rightCtrlRect.Top + ctrlH * rs.AnchorV);
            drawCalls.Add((rs, rRect, rAnchor, rHover, rRebind, rHoverT));
        }

        // Pass 1: Idle leader lines & square anchors
        foreach (var item in drawCalls)
        {
            if (item.HoverT <= 0.05f && !item.Rebinding)
            {
                DrawLeaderLineAndAnchor(ctx, item.CardRect, item.Anchor, item.Spec.IsRightHand, 0f, false, nowSeconds);
            }
        }

        // Pass 2: Highlighted leader lines & glowing anchors on top
        foreach (var item in drawCalls)
        {
            if (item.HoverT > 0.05f || item.Rebinding)
            {
                DrawLeaderLineAndAnchor(ctx, item.CardRect, item.Anchor, item.Spec.IsRightHand, item.HoverT, item.Rebinding, nowSeconds);
            }
        }

        // Pass 3: Rectangular keycap callout cards
        foreach (var item in drawCalls)
        {
            bool pressed = item.Hovered && mouseDown && item.Spec.ActionId is not null;
            DrawCalloutCard(
                ctx,
                item.CardRect,
                item.Spec,
                bindings,
                item.HoverT,
                item.Rebinding,
                pressed,
                titleFont,
                keyFont,
                subFont);

            if (item.Spec.ActionId is not null)
            {
                registerHit($"bind:{item.Spec.ActionId}", item.CardRect);
            }
        }

        // Lower section: subtle divider + 3 structured category cards
        float divY = diagramBottom + 4f;
        using (ID2D1SolidColorBrush divBrush = ctx.CreateSolidColorBrush(SteamVrTheme.DividerColor))
        {
            ctx.DrawLine(new Vector2(area.Left, divY), new Vector2(area.Right, divY), divBrush, 1.0f);
        }

        float cardsTop = diagramBottom + LowerSectionTopGap;
        float cardsBottom = cardsTop + LowerSectionHeight;
        const float catGap = 8f;
        float usableW = totalW - catGap * (LowerCategories.Length - 1);
        float curX = area.Left;

        for (int c = 0; c < LowerCategories.Length; c++)
        {
            CategoryCardSpec cat = LowerCategories[c];
            float cw = c == LowerCategories.Length - 1
                ? MathF.Max(140f, area.Right - curX)
                : MathF.Round(usableW * cat.Weight);
            var catRect = new RawRectF(curX, cardsTop, curX + cw, cardsBottom);

            DrawCategoryCard(
                ctx,
                catRect,
                cat,
                bindings,
                rebindingActionId,
                mouseX,
                mouseY,
                mouseDown,
                anim,
                snapAnim,
                titleFont,
                keyFont,
                subFont,
                registerHit);

            curX = catRect.Right + catGap;
        }

        return cardsBottom - area.Top;
    }

    private static void DrawCategoryCard(
        ID2D1DeviceContext ctx,
        RawRectF rect,
        CategoryCardSpec cat,
        MonocleBindingsConfig bindings,
        string? rebindingActionId,
        float mouseX,
        float mouseY,
        bool mouseDown,
        UiAnimationState anim,
        bool snapAnim,
        IDWriteTextFormat titleFont,
        IDWriteTextFormat keyFont,
        IDWriteTextFormat subFont,
        Action<string, RawRectF> registerHit)
    {
        var frame = new RoundedRectangle(rect, SteamVrTheme.CardRadius, SteamVrTheme.CardRadius);
        using (ID2D1SolidColorBrush bg = ctx.CreateSolidColorBrush(SteamVrTheme.SurfaceCardBg))
        using (ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(SteamVrTheme.SubtleBorder))
        using (ID2D1SolidColorBrush headerAccent = ctx.CreateSolidColorBrush(SteamVrTheme.OpticalGlow))
        using (ID2D1SolidColorBrush headerText = ctx.CreateSolidColorBrush(SteamVrTheme.IceBlue))
        using (ID2D1SolidColorBrush div = ctx.CreateSolidColorBrush(SteamVrTheme.DividerColor))
        {
            ctx.FillRoundedRectangle(frame, bg);
            ctx.DrawRoundedRectangle(frame, border, 1.0f);

            // Crisp 2px top accent bar + title
            ctx.FillRectangle(new RawRectF(rect.Left + 8f, rect.Top + 9f, rect.Left + 10.5f, rect.Top + 21f), headerAccent);
            ctx.DrawText(cat.Title, titleFont, new RawRectF(rect.Left + 16f, rect.Top + 5f, rect.Right - 8f, rect.Top + 24f), headerText);
            ctx.DrawLine(new Vector2(rect.Left + 8f, rect.Top + 27f), new Vector2(rect.Right - 8f, rect.Top + 27f), div, 1.0f);
        }

        const float padX = 7f;
        const float padBottom = 7f;
        float gridTop = rect.Top + 32f;
        float gridH = MathF.Max(60f, rect.Bottom - padBottom - gridTop);
        float gridW = rect.Right - rect.Left - padX * 2f;

        int cols = Math.Max(1, cat.Columns);
        int rows = (cat.Items.Length + cols - 1) / cols;
        const float colGap = 6f;
        const float rowGap = 4f;
        float cellW = (gridW - colGap * (cols - 1)) / cols;
        float cellH = (gridH - rowGap * (rows - 1)) / rows;

        for (int i = 0; i < cat.Items.Length; i++)
        {
            CategoryItemSpec item = cat.Items[i];
            int col = i % cols;
            int row = i / cols;
            float cx = rect.Left + padX + col * (cellW + colGap);
            float cy = gridTop + row * (cellH + rowGap);
            var cellRect = new RawRectF(cx, cy, cx + cellW, cy + cellH);

            bool hovered = Contains(cellRect, mouseX, mouseY);
            bool rebinding = string.Equals(rebindingActionId, item.ActionId, StringComparison.OrdinalIgnoreCase);
            float hoverT = anim.StepHover($"cat:{item.ActionId}", hovered || rebinding, snapAnim);
            bool pressed = hovered && mouseDown;

            DrawCategoryItemCell(
                ctx,
                cellRect,
                item.Label,
                item.ActionId,
                bindings,
                hoverT,
                rebinding,
                pressed,
                subFont,
                keyFont);

            registerHit($"bind:{item.ActionId}", cellRect);
        }
    }

    private static void DrawCategoryItemCell(
        ID2D1DeviceContext ctx,
        RawRectF rect,
        string label,
        string actionId,
        MonocleBindingsConfig bindings,
        float hoverT,
        bool isRebinding,
        bool pressed,
        IDWriteTextFormat subFont,
        IDWriteTextFormat keyFont)
    {
        var frame = new RoundedRectangle(rect, SteamVrTheme.ControlRadius, SteamVrTheme.ControlRadius);

        Color4 bgCol = isRebinding
            ? SteamVrTheme.PrimaryButtonBg
            : pressed
                ? SteamVrTheme.SecondaryButtonPressed
                : SteamVrTheme.Lerp(SteamVrTheme.RailBg, SteamVrTheme.SurfaceCardHover, hoverT);

        using (ID2D1SolidColorBrush bg = ctx.CreateSolidColorBrush(bgCol))
        using (ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(
            isRebinding || hoverT > 0.1f ? SteamVrTheme.OpticalGlow : SteamVrTheme.DividerColor))
        {
            ctx.FillRoundedRectangle(frame, bg);
            ctx.DrawRoundedRectangle(frame, border, 1.0f);
        }

        if (isRebinding || hoverT > 0.05f)
        {
            SteamVrTheme.DrawOpticalGlowFrame(ctx, rect, SteamVrTheme.ControlRadius, hoverT, isActive: isRebinding, drawInnerTint: false);
        }

        string keyText = isRebinding
            ? "请按新键"
            : HudOverlayState.FormatCompactKeycap(bindings.GetBinding(actionId));

        float keyVisualW = 0f;
        foreach (char ch in keyText)
        {
            keyVisualW += ch > 0x7F ? 11.5f : 6.6f;
        }
        float badgeW = Math.Clamp(keyVisualW + 10f, 30f, MathF.Min(68f, (rect.Right - rect.Left) * 0.44f));
        var badgeRect = new RawRectF(rect.Right - badgeW - 4f, rect.Top + 3f, rect.Right - 4f, rect.Bottom - 3f);
        var badgeFrame = new RoundedRectangle(badgeRect, 1.5f, 1.5f);

        using ID2D1SolidColorBrush badgeBg = ctx.CreateSolidColorBrush(
            isRebinding ? SteamVrTheme.Rgba(0x0B, 0x11, 0x1E, 0.45f) : SteamVrTheme.TrackBg);
        using ID2D1SolidColorBrush badgeBorder = ctx.CreateSolidColorBrush(
            isRebinding || hoverT > 0.1f ? SteamVrTheme.OpticalGlow : SteamVrTheme.SubtleBorder);
        using ID2D1SolidColorBrush labelBrush = ctx.CreateSolidColorBrush(
            isRebinding || hoverT > 0.1f ? SteamVrTheme.TextWhite : SteamVrTheme.TextSecondary);
        using ID2D1SolidColorBrush keyBrush = ctx.CreateSolidColorBrush(
            isRebinding ? SteamVrTheme.TextWhite : (hoverT > 0.1f ? SteamVrTheme.IceBlue : SteamVrTheme.TextWhite));

        ctx.FillRoundedRectangle(badgeFrame, badgeBg);
        ctx.DrawRoundedRectangle(badgeFrame, badgeBorder, 0.9f);
        ctx.DrawText(keyText, keyFont, badgeRect, keyBrush);

        float textTop = rect.Top + MathF.Max(2f, (rect.Bottom - rect.Top - 16f) * 0.5f);
        ctx.DrawText(label, subFont, new RawRectF(rect.Left + 6f, textTop, badgeRect.Left - 3f, rect.Bottom - 2f), labelBrush);
    }

    private static void DrawControllerStageCard(
        ID2D1DeviceContext ctx,
        RawRectF ctrlRect,
        string caption,
        bool isActiveHand,
        IDWriteTextFormat captionFont)
    {
        var padRect = new RawRectF(ctrlRect.Left - 6f, ctrlRect.Top - 8f, ctrlRect.Right + 6f, ctrlRect.Bottom + 22f);
        var frame = new RoundedRectangle(padRect, SteamVrTheme.CardRadius, SteamVrTheme.CardRadius);

        using ID2D1SolidColorBrush bg = ctx.CreateSolidColorBrush(SteamVrTheme.SurfaceCardBg);
        using ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(
            isActiveHand ? SteamVrTheme.OpticalGlow : SteamVrTheme.SubtleBorder);
        using ID2D1SolidColorBrush text = ctx.CreateSolidColorBrush(
            isActiveHand ? SteamVrTheme.IceBlue : SteamVrTheme.TextMuted);

        ctx.FillRoundedRectangle(frame, bg);
        if (isActiveHand)
        {
            SteamVrTheme.DrawOpticalGlowFrame(ctx, padRect, SteamVrTheme.CardRadius, hoverT: 0f, isActive: true, drawInnerTint: false);
        }
        else
        {
            ctx.DrawRoundedRectangle(frame, border, 1.0f);
        }

        string label = isActiveHand ? $"{caption} · 当前主手" : $"{caption} · 副手";
        ctx.DrawText(label, captionFont, new RawRectF(padRect.Left, ctrlRect.Bottom + 2f, padRect.Right, padRect.Bottom - 2f), text);
    }

    private static void DrawLeaderLineAndAnchor(
        ID2D1DeviceContext ctx,
        RawRectF cardRect,
        Vector2 anchor,
        bool isRightSide,
        float hoverT,
        bool isRebinding,
        double nowSeconds)
    {
        float startX = isRightSide ? cardRect.Left : cardRect.Right;
        float midY = (cardRect.Top + cardRect.Bottom) * 0.5f;
        float elbowX = isRightSide ? startX - 12f : startX + 12f;

        Vector2 p0 = new(startX, midY);
        Vector2 p1 = new(elbowX, midY);
        Vector2 p2 = anchor;

        float active = isRebinding ? 1f : SteamVrTheme.EaseOutCubic(hoverT);
        Color4 lineColor = active > 0.01f
            ? SteamVrTheme.Lerp(SteamVrTheme.LeaderLineIdle, SteamVrTheme.OpticalGlow, active)
            : SteamVrTheme.LeaderLineIdle;

        if (active > 0.05f)
        {
            using ID2D1SolidColorBrush glow = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.24f * active));
            ctx.DrawLine(p0, p1, glow, 3.5f);
            ctx.DrawLine(p1, p2, glow, 3.5f);
        }

        using (ID2D1SolidColorBrush lineBrush = ctx.CreateSolidColorBrush(lineColor))
        {
            float width = active > 0.05f ? 1.5f : 1.0f;
            ctx.DrawLine(p0, p1, lineBrush, width);
            ctx.DrawLine(p1, p2, lineBrush, width);
        }

        // Crisp square optical anchor marker
        using ID2D1SolidColorBrush darkHalo = ctx.CreateSolidColorBrush(SteamVrTheme.MainPanelBg);
        if (active > 0.05f)
        {
            float pulse = 0.5f + 0.5f * MathF.Sin((float)(nowSeconds * 4.8));
            float outerHalf = 5.5f + 1.8f * pulse;
            var outerBox = new RawRectF(p2.X - outerHalf, p2.Y - outerHalf, p2.X + outerHalf, p2.Y + outerHalf);
            var coreBox = new RawRectF(p2.X - 3.0f, p2.Y - 3.0f, p2.X + 3.0f, p2.Y + 3.0f);

            using ID2D1SolidColorBrush pulseRing = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, (0.55f + 0.35f * pulse) * active));
            using ID2D1SolidColorBrush coreBrush = ctx.CreateSolidColorBrush(SteamVrTheme.IceBlue);
            ctx.DrawRectangle(outerBox, pulseRing, 1.4f);
            ctx.FillRectangle(coreBox, coreBrush);
        }
        else
        {
            using ID2D1SolidColorBrush dotBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted);
            ctx.FillRectangle(new RawRectF(p2.X - 3.5f, p2.Y - 3.5f, p2.X + 3.5f, p2.Y + 3.5f), darkHalo);
            ctx.FillRectangle(new RawRectF(p2.X - 2.0f, p2.Y - 2.0f, p2.X + 2.0f, p2.Y + 2.0f), dotBrush);
        }
    }

    private static void DrawCalloutCard(
        ID2D1DeviceContext ctx,
        RawRectF rect,
        CalloutSpec spec,
        MonocleBindingsConfig bindings,
        float hoverT,
        bool isRebinding,
        bool pressed,
        IDWriteTextFormat titleFont,
        IDWriteTextFormat keyFont,
        IDWriteTextFormat subFont)
    {
        var frame = new RoundedRectangle(rect, SteamVrTheme.CardRadius, SteamVrTheme.CardRadius);

        Color4 bgCol = isRebinding
            ? SteamVrTheme.PrimaryButtonBg
            : pressed
                ? SteamVrTheme.SecondaryButtonPressed
                : SteamVrTheme.Lerp(SteamVrTheme.SurfaceCardBg, SteamVrTheme.SurfaceCardHover, hoverT);
        using (ID2D1SolidColorBrush bg = ctx.CreateSolidColorBrush(bgCol))
        {
            ctx.FillRoundedRectangle(frame, bg);
        }

        using (ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(SteamVrTheme.SubtleBorder))
        {
            ctx.DrawRoundedRectangle(frame, border, 1.0f);
        }

        SteamVrTheme.DrawOpticalGlowFrame(ctx, rect, SteamVrTheme.CardRadius, hoverT, isActive: isRebinding, drawInnerTint: !isRebinding);

        string keyText = ResolveCalloutKeyLabel(spec, bindings, isRebinding);

        // Rectangular 2px keycap badge on the right side (CJK-aware width)
        float keyVisualW = 0f;
        foreach (char ch in keyText)
        {
            keyVisualW += ch > 0x7F ? 12.2f : 7.0f;
        }
        float badgeW = Math.Clamp(keyVisualW + 14f, 40f, 84f);
        var badgeRect = new RawRectF(rect.Right - badgeW - 6f, rect.Top + 6f, rect.Right - 6f, rect.Bottom - 6f);
        var badgeFrame = new RoundedRectangle(badgeRect, SteamVrTheme.ControlRadius, SteamVrTheme.ControlRadius);

        using ID2D1SolidColorBrush badgeBg = ctx.CreateSolidColorBrush(
            isRebinding
                ? SteamVrTheme.Rgba(0x0B, 0x11, 0x1E, 0.45f)
                : hoverT > 0.1f
                    ? SteamVrTheme.SecondaryButtonHover
                    : SteamVrTheme.TrackBg);
        using ID2D1SolidColorBrush badgeBorder = ctx.CreateSolidColorBrush(
            isRebinding || hoverT > 0.1f ? SteamVrTheme.OpticalGlow : SteamVrTheme.SubtleBorder);
        using ID2D1SolidColorBrush titleBrush = ctx.CreateSolidColorBrush(
            isRebinding || hoverT > 0.1f ? SteamVrTheme.TextWhite : SteamVrTheme.TextSecondary);
        using ID2D1SolidColorBrush keyBrush = ctx.CreateSolidColorBrush(
            isRebinding ? SteamVrTheme.TextWhite : (hoverT > 0.1f ? SteamVrTheme.IceBlue : SteamVrTheme.TextWhite));
        using ID2D1SolidColorBrush subBrush = ctx.CreateSolidColorBrush(
            isRebinding ? SteamVrTheme.TextSecondary : SteamVrTheme.TextMuted);

        ctx.FillRoundedRectangle(badgeFrame, badgeBg);
        ctx.DrawRoundedRectangle(badgeFrame, badgeBorder, 1.0f);
        ctx.DrawText(keyText, keyFont, badgeRect, keyBrush);

        float textRight = badgeRect.Left - 5f;
        if (!string.IsNullOrEmpty(spec.Subtitle))
        {
            ctx.DrawText(spec.Title, titleFont, new RawRectF(rect.Left + 8f, rect.Top + 3f, textRight, rect.Top + 21f), titleBrush);
            ctx.DrawText(spec.Subtitle, subFont, new RawRectF(rect.Left + 8f, rect.Top + 21f, textRight, rect.Bottom - 2f), subBrush);
        }
        else
        {
            ctx.DrawText(spec.Title, titleFont, new RawRectF(rect.Left + 8f, rect.Top + (rect.Bottom - rect.Top - 18f) * 0.5f, textRight, rect.Bottom - 4f), titleBrush);
        }
    }

    private static string ResolveCalloutKeyLabel(CalloutSpec spec, MonocleBindingsConfig bindings, bool isRebinding)
    {
        if (isRebinding)
        {
            return "请按新键...";
        }
        if (!string.IsNullOrEmpty(spec.FixedKeyLabel))
        {
            return spec.FixedKeyLabel;
        }
        if (spec.ActionId is not null)
        {
            return FormatKeycapLabel(bindings.GetBinding(spec.ActionId));
        }
        return string.Empty;
    }

    private static string FormatKeycapLabel(string token) =>
        MonocleBindingsConfig.NormalizeBindingToken(token) switch
        {
            "Left" => "←",
            "Right" => "→",
            "Up" => "↑",
            "Down" => "↓",
            "LeftShift" => "Shift",
            "RightShift" => "RShift",
            string other => MonocleBindingsConfig.FormatTokenDisplayLabel(other),
        };

    private void EnsureBitmaps(ID2D1DeviceContext ctx)
    {
        if (ReferenceEquals(_boundCtx, ctx) && _leftTouchBitmap is not null && _rightTouchBitmap is not null)
        {
            return;
        }

        ReleaseBitmaps();
        _boundCtx = ctx;
        _leftTouchBitmap = LoadEmbeddedBitmap(ctx, LeftResourceName);
        _rightTouchBitmap = LoadEmbeddedBitmap(ctx, RightResourceName);
    }

    private static ID2D1Bitmap1? LoadEmbeddedBitmap(ID2D1DeviceContext ctx, string resourceName)
    {
        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            if (stream is null) return null;

            using var wic = new IWICImagingFactory();
            using IWICBitmapDecoder decoder = wic.CreateDecoderFromStream(stream, DecodeOptions.CacheOnDemand);
            using IWICBitmapFrameDecode frame = decoder.GetFrame(0);
            using IWICFormatConverter converter = wic.CreateFormatConverter();
            converter.Initialize(
                frame,
                WicPixelFormat.Format32bppPBGRA,
                BitmapDitherType.None,
                null,
                0.0,
                BitmapPaletteType.Custom);

            int width = converter.Size.Width;
            int height = converter.Size.Height;
            uint stride = (uint)(width * 4);
            byte[] pixels = new byte[stride * height];
            converter.CopyPixels(stride, pixels);

            var props = new BitmapProperties1(
                new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied),
                96f, 96f,
                BitmapOptions.None);

            unsafe
            {
                fixed (byte* ptr = pixels)
                {
                    return ctx.CreateBitmap(new SizeI(width, height), (nint)ptr, stride, props);
                }
            }
        }
        catch
        {
            return null;
        }
    }

    private void ReleaseBitmaps()
    {
        _leftTouchBitmap?.Dispose();
        _rightTouchBitmap?.Dispose();
        _leftTouchBitmap = null;
        _rightTouchBitmap = null;
        _boundCtx = null;
    }

    private static bool Contains(RawRectF rect, float x, float y) =>
        x >= rect.Left && x <= rect.Right && y >= rect.Top && y <= rect.Bottom;

    public void Dispose()
    {
        ReleaseBitmaps();
    }
}
