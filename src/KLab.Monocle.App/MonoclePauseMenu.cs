using System.Globalization;
using System.Numerics;
using KLab.Monocle.Core;
using SDL3;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace KLab.Monocle.App;

internal enum PauseMenuTab
{
    ControlsAndMovement = 0,
    KeyBindings = 1,
    DisplayAndStatus = 2,
    Updates = 3,
}

internal readonly record struct PauseMenuContext(
    MonocleSnapshot Snapshot,
    DisplayConfig DisplayConfig,
    MonocleTelemetrySnapshot Telemetry,
    bool IsDriverOnline,
    bool SteamVrPreRunning,
    bool IsDriverRegistered,
    bool IsSandbox,
    string DriverStatusText,
    MonocleBindingsConfig Bindings,
    bool Vsync,
    MonocleUpdateStatusSnapshot? UpdateStatus = null,
    bool IsSteamVrLaunching = false,
    bool IsLaunchButtonHovered = false,
    float CurrentFps = 0f);

internal interface IPauseMenuCallbacks
{
    void OnResumeRequested();
    void OnOpenMenuRequested(PauseMenuTab tab);
    void OnResetPoseRequested();
    void OnResetHandAttitudeRequested();
    void OnToggleHandRequested();
    void OnLaunchSteamVrRequested();
    void OnRegisterDriverRequested();
    void OnUninstallDriverRequested();
    void OnQuitRequested();
    void OnBindingsChanged(bool persist);
    void OnVsyncChanged(bool vsync);
    void OnCheckUpdatesRequested();
    void OnDownloadAndInstallUpdateRequested();
    void OnOpenReleasePageRequested();
}

/// <summary>
/// K-Lab pure flat rectangular optical-glow Esc Settings Overlay (Direct2D1 + DirectWrite).
/// Strict 0-2px geometry, deep-sea night sky palette (#0B111E / #10192B), ice-blue optical glow borders,
/// 36x18px flat rectangular switches, 3-tier typography (18 / 13.5 / 12px), and v14 symmetric dual-wield controls.
/// </summary>
internal sealed class MonoclePauseMenu : IDisposable
{
    private const float PanelMaxWidth = 1080f;
    private const float PanelMaxHeight = 648f;
    private const float LeftRailWidth = 204f;
    private const float ContentHeaderHeight = 52f;

    private const float ControlsRowHeight = 52f;
    private const float ControlsRowGap = 6f;
    private const int ControlsRowCount = 8;

    private const float SystemHeroHeight = 76f;
    private const float SystemRowHeight = 52f;
    private const float SystemDriverRegHeight = 64f;
    private const float SystemCardGap = 6f;
    private const int SystemStandardRowCount = 3;

    private const float UpdateHeroHeight = 96f;
    private const float UpdateRowHeight = 52f;
    private const float UpdateNotesHeight = 148f;
    private const float UpdateCardGap = 8f;

    private readonly List<HitItem> _hitItems = new(64);
    private readonly List<SliderHit> _sliderHits = new(4);
    private readonly UiAnimationState _anim = new();
    private readonly TouchDiagramRenderer _touchDiagram = new();

    // Strict 3-tier typography: Heading (18px), Body (13.5px), Small (12.0px)
    private IDWriteTextFormat? _brandFont;
    private IDWriteTextFormat? _headerFont;
    private IDWriteTextFormat? _navFont;
    private IDWriteTextFormat? _rowTitleFont;
    private IDWriteTextFormat? _rowDescFont;
    private IDWriteTextFormat? _smallFont;
    private IDWriteTextFormat? _centerBtnFont;
    private IDWriteTextFormat? _centerSmallFont;
    private IDWriteTextFormat? _rightValueFont;
    private IDWriteTextFormat? _captionCenterFont;

    private PauseMenuTab _activeTab = PauseMenuTab.ControlsAndMovement;

    private float _mouseX = -1000f;
    private float _mouseY = -1000f;
    private bool _mouseDown;
    private bool _snapAnimNextFrame;
    private float _scrollY;
    private float _targetScrollY;
    private float _maxScrollY;
    private RawRectF _activeBodyRect;
    private bool _isRenderingBodyClipped;
    private string? _rebindingActionId;
    private string? _draggingSliderId;
    private string? _toastMessage;
    private double _toastExpireSeconds;
    private double _lastRenderTimeSeconds;

    public bool IsOpen { get; private set; }
    public bool IsRebinding => _rebindingActionId is not null;
    public PauseMenuTab ActiveTab => _activeTab;

    public void Open(PauseMenuTab? tab = null)
    {
        IsOpen = true;
        if (tab.HasValue)
        {
            SwitchActiveTab(tab.Value);
        }
        else
        {
            ResetScroll();
        }
        _rebindingActionId = null;
        _draggingSliderId = null;
    }

    public void SetScrollForVerification(float scrollY)
    {
        _scrollY = MathF.Max(0f, scrollY);
        _targetScrollY = _scrollY;
    }

    private void SwitchActiveTab(PauseMenuTab tab)
    {
        if (_activeTab != tab)
        {
            _activeTab = tab;
        }
        ResetScroll();
    }

    private void ResetScroll()
    {
        _scrollY = 0f;
        _targetScrollY = 0f;
        _maxScrollY = 0f;
    }

    public void Close()
    {
        IsOpen = false;
        _rebindingActionId = null;
        _draggingSliderId = null;
    }

    public void SetSimulatedPointerForVerification(float logicalX, float logicalY, bool snapAnim = true)
    {
        _mouseX = logicalX;
        _mouseY = logicalY;
        _mouseDown = false;
        _snapAnimNextFrame = snapAnim;
    }

    public void ShowToast(string message, double durationSeconds = 3.0)
    {
        _toastMessage = message;
        _toastExpireSeconds = _lastRenderTimeSeconds + durationSeconds;
    }

    public void OnMouseMove(float logicalX, float logicalY, MonocleBindingsConfig bindings, IPauseMenuCallbacks callbacks)
    {
        _mouseX = logicalX;
        _mouseY = logicalY;

        if (_draggingSliderId is not null)
        {
            ApplySliderDrag(_draggingSliderId, logicalX, bindings, callbacks, persist: false);
        }
    }

    public void OnMouseButtonDown(byte button, float logicalX, float logicalY, MonocleBindingsConfig bindings, IPauseMenuCallbacks callbacks)
    {
        _mouseX = logicalX;
        _mouseY = logicalY;

        if (_rebindingActionId is not null)
        {
            if (button == SDL.ButtonLeft)
            {
                // Left-clicking the active rebinding keycap binds MouseLeft; clicking blank area cancels rebinding.
                bool clickedActiveCard = false;
                string activeHitId = $"bind:{_rebindingActionId}";
                for (int i = _hitItems.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(_hitItems[i].Id, activeHitId, StringComparison.OrdinalIgnoreCase) &&
                        Contains(_hitItems[i].Rect, logicalX, logicalY))
                    {
                        clickedActiveCard = true;
                        break;
                    }
                }

                if (!clickedActiveCard)
                {
                    _rebindingActionId = null;
                    ShowToast("已取消改绑");
                    return;
                }
            }

            if (SdlBindingMapper.TryFromMouseButton(button, out string token))
            {
                CompleteRebind(token, bindings, callbacks);
            }
            return;
        }

        if (button != SDL.ButtonLeft) return;
        _mouseDown = true;

        foreach (SliderHit slider in _sliderHits)
        {
            if (Contains(slider.TrackRect, logicalX, logicalY))
            {
                _draggingSliderId = slider.Id;
                ApplySliderDrag(slider.Id, logicalX, bindings, callbacks, persist: false);
                return;
            }
        }

        for (int i = _hitItems.Count - 1; i >= 0; i--)
        {
            HitItem item = _hitItems[i];
            if (!Contains(item.Rect, logicalX, logicalY)) continue;

            HandleHitClick(item, bindings, callbacks);
            return;
        }
    }

    public void OnMouseButtonUp(byte button, MonocleBindingsConfig bindings, IPauseMenuCallbacks callbacks)
    {
        if (button == SDL.ButtonLeft)
        {
            _mouseDown = false;
            if (_draggingSliderId is not null)
            {
                string finished = _draggingSliderId;
                _draggingSliderId = null;
                ApplySliderDrag(finished, _mouseX, bindings, callbacks, persist: true);
            }
        }
    }

    public void OnMouseWheel(float wheelY)
    {
        if (_maxScrollY > 0.5f && MathF.Abs(wheelY) > 1e-4f)
        {
            _targetScrollY = Math.Clamp(_targetScrollY - wheelY * 44f, 0f, _maxScrollY);
        }
    }

    public void OnKeyDown(SDL.Scancode scancode, MonocleBindingsConfig bindings, IPauseMenuCallbacks callbacks)
    {
        if (_rebindingActionId is not null)
        {
            // Backspace cancels rebinding so Esc can be freely bound as Escape.
            if (scancode == SDL.Scancode.Backspace)
            {
                _rebindingActionId = null;
                ShowToast("已取消改绑");
                return;
            }

            if (SdlBindingMapper.TryFromScancode(scancode, out string token))
            {
                CompleteRebind(token, bindings, callbacks);
            }
            return;
        }
    }

    public void Render(
        ID2D1DeviceContext ctx,
        IDWriteFactory dwrite,
        float logicalW,
        float logicalH,
        double nowSeconds,
        in PauseMenuContext state)
    {
        _lastRenderTimeSeconds = nowSeconds;
        _anim.BeginFrame(nowSeconds);
        bool snap = _snapAnimNextFrame;
        _snapAnimNextFrame = false;

        EnsureFonts(dwrite);
        _hitItems.Clear();
        _sliderHits.Clear();

        // 1. Clean flat backdrop dim
        using (ID2D1SolidColorBrush backdrop = ctx.CreateSolidColorBrush(SteamVrTheme.BackdropDim))
        {
            ctx.FillRectangle(new RawRectF(0, 0, logicalW, logicalH), backdrop);
        }

        // 2. Centered K-Lab 2px-radius flat panel with subtle optical outer border
        float panelW = Math.Clamp(logicalW - 64f, 760f, PanelMaxWidth);
        float panelH = Math.Clamp(logicalH - 44f, 470f, PanelMaxHeight);
        float panelX = MathF.Round((logicalW - panelW) * 0.5f);
        float panelY = MathF.Round(MathF.Max(18f, (logicalH - panelH) * 0.5f));
        var panelRect = new RawRectF(panelX, panelY, panelX + panelW, panelY + panelH);
        var panelFrame = new RoundedRectangle(panelRect, SteamVrTheme.PanelRadius, SteamVrTheme.PanelRadius);

        // Restrained 2px flat optical perimeter glow (no thick drop shadow)
        var outerGlowRect = new RawRectF(panelX - 1.5f, panelY - 1.5f, panelX + panelW + 1.5f, panelY + panelH + 1.5f);
        using (ID2D1SolidColorBrush outerGlow = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.14f)))
        using (ID2D1SolidColorBrush mainBg = ctx.CreateSolidColorBrush(SteamVrTheme.MainPanelBg))
        {
            ctx.DrawRoundedRectangle(new RoundedRectangle(outerGlowRect, SteamVrTheme.PanelRadius + 1f, SteamVrTheme.PanelRadius + 1f), outerGlow, 2.0f);
            ctx.FillRoundedRectangle(panelFrame, mainBg);
        }

        // Left navigation rail (#0E1626) clipped inside panel
        float railRight = panelX + LeftRailWidth;
        using (ID2D1SolidColorBrush railBg = ctx.CreateSolidColorBrush(SteamVrTheme.RailBg))
        using (ID2D1SolidColorBrush divBrush = ctx.CreateSolidColorBrush(SteamVrTheme.DividerColor))
        {
            ctx.FillRectangle(new RawRectF(panelX + 1f, panelY + 1f, railRight, panelY + panelH - 1f), railBg);
            ctx.DrawLine(new Vector2(railRight, panelY + 1f), new Vector2(railRight, panelY + panelH - 1f), divBrush, 1.0f);
        }

        // 3. Render Left Navigation Rail
        RenderLeftRail(ctx, new RawRectF(panelX, panelY, railRight, panelY + panelH), in state, snap);

        // 4. Render Right Content Area
        RenderRightContent(ctx, new RawRectF(railRight, panelY, panelX + panelW, panelY + panelH), nowSeconds, in state, snap);

        // 5. Crisp 1px optical panel border
        using (ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.38f)))
        {
            ctx.DrawRoundedRectangle(panelFrame, border, 1.0f);
        }
    }

    private void RenderLeftRail(ID2D1DeviceContext ctx, RawRectF rail, in PauseMenuContext state, bool snap)
    {
        float x = rail.Left + 16f;
        float right = rail.Right - 16f;

        // Brand header with VR headset icon & square status indicator
        using (ID2D1SolidColorBrush iceBrush = ctx.CreateSolidColorBrush(SteamVrTheme.OpticalGlow))
        using (ID2D1SolidColorBrush whiteBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        using (ID2D1SolidColorBrush secBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted))
        using (ID2D1SolidColorBrush dotBrush = ctx.CreateSolidColorBrush(state.IsDriverOnline ? SteamVrTheme.StatusOnline : SteamVrTheme.StatusOffline))
        {
            SteamVrIcons.DrawHeadset(ctx, new Vector2(x + 12f, rail.Top + 30f), 20f, iceBrush, 1.6f);
            ctx.DrawText("Monocle", _brandFont!, new RawRectF(x + 30f, rail.Top + 17f, right, rail.Top + 43f), whiteBrush);

            float dotY = rail.Top + 56f;
            ctx.FillRectangle(new RawRectF(x + 2f, dotY - 3f, x + 8f, dotY + 3f), dotBrush);
            string statusText = state.IsDriverOnline ? "SteamVR 已连接" : "SteamVR 未运行";
            ctx.DrawText(statusText, _smallFont!, new RawRectF(x + 14f, rail.Top + 47f, right, rail.Top + 67f), secBrush);
        }

        // 4 flat optical navigation tabs
        (PauseMenuTab Tab, string Label)[] navItems =
        [
            (PauseMenuTab.ControlsAndMovement, "操控与视角"),
            (PauseMenuTab.KeyBindings, "双持键位图"),
            (PauseMenuTab.DisplayAndStatus, "显示与驱动"),
            (PauseMenuTab.Updates, "版本与更新"),
        ];

        bool hasUpdateBadge = state.UpdateStatus is { State: MonocleUpdateState.UpdateAvailable or MonocleUpdateState.ReadyToInstall or MonocleUpdateState.DriverLocked };

        float navY = rail.Top + 86f;
        const float navH = 40f;
        foreach ((PauseMenuTab tab, string label) in navItems)
        {
            var rowRect = new RawRectF(rail.Left + 10f, navY, rail.Right - 10f, navY + navH);
            bool selected = _activeTab == tab;
            bool hover = Contains(rowRect, _mouseX, _mouseY);
            float hoverT = _anim.StepHover($"nav:{(int)tab}", hover, snap);
            bool pressed = hover && _mouseDown;
            var frame = new RoundedRectangle(rowRect, SteamVrTheme.CardRadius, SteamVrTheme.CardRadius);

            if (selected)
            {
                using ID2D1SolidColorBrush selBg = ctx.CreateSolidColorBrush(SteamVrTheme.NavSelectedBg);
                ctx.FillRoundedRectangle(frame, selBg);
            }
            else if (pressed)
            {
                using ID2D1SolidColorBrush pressBg = ctx.CreateSolidColorBrush(SteamVrTheme.SecondaryButtonPressed);
                ctx.FillRoundedRectangle(frame, pressBg);
            }
            else if (hoverT > 0.01f)
            {
                using ID2D1SolidColorBrush hovBg = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.SurfaceCardHover, hoverT));
                ctx.FillRoundedRectangle(frame, hovBg);
            }

            SteamVrTheme.DrawOpticalGlowFrame(ctx, rowRect, SteamVrTheme.CardRadius, hoverT, isActive: selected, drawInnerTint: false);

            Color4 textColor = selected
                ? SteamVrTheme.TextWhite
                : SteamVrTheme.Lerp(SteamVrTheme.TextSecondary, SteamVrTheme.TextWhite, hoverT);
            using ID2D1SolidColorBrush fgBrush = ctx.CreateSolidColorBrush(textColor);
            using ID2D1SolidColorBrush iconBrush = ctx.CreateSolidColorBrush(selected ? SteamVrTheme.OpticalGlow : textColor);

            Vector2 iconCenter = new(rowRect.Left + 20f, (rowRect.Top + rowRect.Bottom) * 0.5f);
            switch (tab)
            {
                case PauseMenuTab.ControlsAndMovement:
                    SteamVrIcons.DrawAimCrosshair(ctx, iconCenter, 17f, iconBrush, 1.5f);
                    break;
                case PauseMenuTab.KeyBindings:
                    SteamVrIcons.DrawController(ctx, iconCenter, 18f, iconBrush, 1.5f);
                    break;
                case PauseMenuTab.DisplayAndStatus:
                    SteamVrIcons.DrawConnectionPulse(ctx, iconCenter, 17f, iconBrush, 1.5f);
                    break;
                case PauseMenuTab.Updates:
                    SteamVrIcons.DrawUpdateArrow(ctx, iconCenter, 17f, iconBrush, 1.5f);
                    break;
            }

            ctx.DrawText(label, _navFont!, new RawRectF(rowRect.Left + 38f, rowRect.Top, rowRect.Right - 8f, rowRect.Bottom), fgBrush);
            if (tab == PauseMenuTab.Updates && hasUpdateBadge)
            {
                using ID2D1SolidColorBrush badgeBrush = ctx.CreateSolidColorBrush(SteamVrTheme.OpticalGlow);
                float midY = (rowRect.Top + rowRect.Bottom) * 0.5f;
                ctx.FillRectangle(new RawRectF(rowRect.Right - 14f, midY - 3f, rowRect.Right - 8f, midY + 3f), badgeBrush);
            }
            _hitItems.Add(new HitItem($"tab:{(int)tab}", rowRect));
            navY += navH + 6f;
        }

        // Bottom flat primary Resume + secondary Quit buttons + close hint
        const float btnH = 36f;
        float hintTop = rail.Bottom - 26f;
        float quitTop = hintTop - 8f - btnH;
        float resumeTop = quitTop - 8f - btnH;

        var resumeRect = new RawRectF(x, resumeTop, right, resumeTop + btnH);
        DrawPrimaryFlatButton(ctx, resumeRect, state.IsDriverOnline ? "返回画面" : "返回待机页", "resume", snap);

        var quitRect = new RawRectF(x, quitTop, right, quitTop + btnH);
        DrawSecondaryFlatButton(ctx, quitRect, "退出程序", "quit", snap);

        using (ID2D1SolidColorBrush hintBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextDim))
        {
            ctx.DrawText(
                HudOverlayState.FormatSettingsCloseHint(state.Bindings),
                _captionCenterFont!,
                new RawRectF(x, hintTop, right, rail.Bottom - 6f),
                hintBrush);
        }
    }

    private void RenderRightContent(ID2D1DeviceContext ctx, RawRectF area, double nowSeconds, in PauseMenuContext state, bool snap)
    {
        const float padX = 22f;
        float left = area.Left + padX;
        float right = area.Right - padX;

        string headerTitle = _activeTab switch
        {
            PauseMenuTab.ControlsAndMovement => "操控与视角",
            PauseMenuTab.KeyBindings => "双持键位图",
            PauseMenuTab.DisplayAndStatus => "显示与驱动",
            PauseMenuTab.Updates => "版本与更新",
            _ => "设置",
        };

        using (ID2D1SolidColorBrush whiteBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        using (ID2D1SolidColorBrush iceBrush = ctx.CreateSolidColorBrush(SteamVrTheme.IceBlue))
        using (ID2D1SolidColorBrush divBrush = ctx.CreateSolidColorBrush(SteamVrTheme.DividerColor))
        {
            ctx.DrawText(headerTitle, _headerFont!, new RawRectF(left, area.Top + 14f, right - 220f, area.Top + 40f), whiteBrush);

            if (_toastMessage is not null && nowSeconds <= _toastExpireSeconds)
            {
                ctx.DrawText(_toastMessage, _rightValueFont!, new RawRectF(right - 300f, area.Top + 18f, right - (_activeTab == PauseMenuTab.KeyBindings ? 120f : 0f), area.Top + 38f), iceBrush);
            }
            else
            {
                _toastMessage = null;
            }

            if (_activeTab == PauseMenuTab.KeyBindings)
            {
                var resetBtn = new RawRectF(right - 110f, area.Top + 11f, right, area.Top + 40f);
                DrawSecondaryFlatButton(ctx, resetBtn, "恢复默认键位", "reset_bindings", snap);
            }

            float bodyTop = area.Top + ContentHeaderHeight;
            ctx.DrawLine(new Vector2(area.Left, bodyTop), new Vector2(area.Right, bodyTop), divBrush, 1.0f);
        }

        var bodyRect = new RawRectF(left, area.Top + ContentHeaderHeight + 10f, right, area.Bottom - 12f);
        float viewportH = MathF.Max(1f, bodyRect.Bottom - bodyRect.Top);

        float measuredContentHeight = MeasureTabContentHeight(_activeTab, viewportH, in state);
        _maxScrollY = MathF.Max(0f, measuredContentHeight - viewportH);
        _targetScrollY = Math.Clamp(_targetScrollY, 0f, _maxScrollY);

        if (snap)
        {
            _scrollY = _targetScrollY;
        }
        else if (MathF.Abs(_targetScrollY - _scrollY) > 0.25f)
        {
            _scrollY += (_targetScrollY - _scrollY) * 0.28f;
        }
        else
        {
            _scrollY = _targetScrollY;
        }
        _scrollY = Math.Clamp(_scrollY, 0f, _maxScrollY);

        bool reserveScrollbar = _maxScrollY > 0.5f;
        float contentRight = reserveScrollbar ? bodyRect.Right - 10f : bodyRect.Right;
        var scrolledArea = new RawRectF(bodyRect.Left, bodyRect.Top - _scrollY, contentRight, bodyRect.Bottom - _scrollY);

        _activeBodyRect = bodyRect;
        _isRenderingBodyClipped = true;
        ctx.PushAxisAlignedClip(bodyRect, AntialiasMode.PerPrimitive);

        float contentHeight = viewportH;
        switch (_activeTab)
        {
            case PauseMenuTab.ControlsAndMovement:
                contentHeight = RenderControlsTab(ctx, scrolledArea, in state, snap);
                break;

            case PauseMenuTab.KeyBindings:
                contentHeight = _touchDiagram.Render(
                    ctx,
                    scrolledArea,
                    nowSeconds,
                    state.Bindings,
                    state.Snapshot.ActiveHand,
                    _rebindingActionId,
                    _mouseX,
                    _mouseY,
                    _mouseDown,
                    _anim,
                    snap,
                    _rowTitleFont!,
                    _centerSmallFont!,
                    _rowDescFont!,
                    _captionCenterFont!,
                    RegisterBodyHit);
                break;

            case PauseMenuTab.DisplayAndStatus:
                contentHeight = RenderConnectionAndSystemTab(ctx, scrolledArea, in state, snap);
                break;

            case PauseMenuTab.Updates:
                contentHeight = RenderUpdatesTab(ctx, scrolledArea, in state, snap);
                break;
        }

        ctx.PopAxisAlignedClip();
        _isRenderingBodyClipped = false;

        _maxScrollY = MathF.Max(0f, contentHeight - viewportH);
        _targetScrollY = Math.Clamp(_targetScrollY, 0f, _maxScrollY);
        _scrollY = Math.Clamp(_scrollY, 0f, _maxScrollY);

        if (_maxScrollY > 0.5f)
        {
            DrawScrollbar(ctx, bodyRect, viewportH, contentHeight, _scrollY, _maxScrollY);
        }
    }

    private static void DrawScrollbar(
        ID2D1DeviceContext ctx,
        RawRectF bodyRect,
        float viewportH,
        float contentHeight,
        float scrollY,
        float maxScrollY)
    {
        const float barW = 3.0f;
        float barRight = bodyRect.Right - 1f;
        float barLeft = barRight - barW;
        float trackTop = bodyRect.Top + 2f;
        float trackBottom = bodyRect.Bottom - 2f;
        float trackH = MathF.Max(16f, trackBottom - trackTop);

        float thumbRatio = Math.Clamp(viewportH / MathF.Max(viewportH, contentHeight), 0.14f, 1f);
        float thumbH = MathF.Max(26f, trackH * thumbRatio);
        float scrollT = maxScrollY > 0.01f ? Math.Clamp(scrollY / maxScrollY, 0f, 1f) : 0f;
        float thumbTop = trackTop + (trackH - thumbH) * scrollT;

        using ID2D1SolidColorBrush trackBrush = ctx.CreateSolidColorBrush(SteamVrTheme.DividerColor);
        using ID2D1SolidColorBrush thumbBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.72f));
        ctx.FillRectangle(new RawRectF(barLeft, trackTop, barRight, trackBottom), trackBrush);
        ctx.FillRectangle(new RawRectF(barLeft, thumbTop, barRight, thumbTop + thumbH), thumbBrush);
    }

    private float MeasureTabContentHeight(PauseMenuTab tab, float viewportH, in PauseMenuContext state)
    {
        _ = state;
        return tab switch
        {
            PauseMenuTab.ControlsAndMovement =>
                ControlsRowCount * ControlsRowHeight + (ControlsRowCount - 1) * ControlsRowGap,

            PauseMenuTab.KeyBindings => MathF.Max(
                viewportH,
                266f + TouchDiagramRenderer.LowerSectionTopGap + TouchDiagramRenderer.LowerSectionHeight),

            PauseMenuTab.DisplayAndStatus =>
                SystemHeroHeight
                + SystemStandardRowCount * SystemRowHeight
                + SystemDriverRegHeight
                + (SystemStandardRowCount + 1) * SystemCardGap,

            PauseMenuTab.Updates =>
                UpdateHeroHeight + UpdateRowHeight + UpdateNotesHeight + UpdateCardGap * 2f,

            _ => viewportH,
        };
    }

    private float RenderControlsTab(ID2D1DeviceContext ctx, RawRectF area, in PauseMenuContext state, bool snap)
    {
        float y = area.Top;
        const float rowH = ControlsRowHeight;
        const float gap = ControlsRowGap;

        // 1. 鼠标视角灵敏度 (0.02..0.60 °/px)
        DrawSliderCard(
            ctx, area.Left, area.Right, y, rowH,
            id: "sens",
            title: "鼠标视角灵敏度",
            subtitle: "1:1 线性视角转向速度",
            value: state.Bindings.MouseSensitivityDegreesPerPixel,
            min: 0.02f, max: 0.60f,
            valueText: string.Format(CultureInfo.InvariantCulture, "{0:F2}°/px", state.Bindings.MouseSensitivityDegreesPerPixel),
            snap);
        y += rowH + gap;

        // 2. 手腕旋转灵敏度 (0.04..0.40)
        DrawSliderCard(
            ctx, area.Left, area.Right, y, rowH,
            id: "hand_tune",
            title: "手腕旋转灵敏度",
            subtitle: "按住 LeftCtrl 旋转当前主手手腕时的灵敏度",
            value: state.Bindings.HandFineTuneDegreesPerPixel,
            min: 0.04f, max: 0.40f,
            valueText: string.Format(CultureInfo.InvariantCulture, "{0:F2}°/px", state.Bindings.HandFineTuneDegreesPerPixel),
            snap);
        y += rowH + gap;

        // 3. 显示实时迷你手柄浮层（F5）
        DrawSwitchCard(
            ctx, area.Left, area.Right, y, rowH,
            id: "toggle_controller_overlay",
            title: "显示实时迷你手柄浮层（F5）",
            subtitle: "在右下角实时显示双持手柄摇杆向量、扳机握持进度条与按键点亮状态",
            value: state.Bindings.ShowControllerOverlay,
            statusLabel: state.Bindings.ShowControllerOverlay ? "已显示" : "已隐藏",
            snap);
        y += rowH + gap;

        // 4. 当前主手 (右手/左手 Touch，Tab 切换零跳位)
        bool isRightHand = state.Snapshot.ActiveHand == HandSide.Right;
        DrawSwitchCard(
            ctx, area.Left, area.Right, y, rowH,
            id: "toggle_hand",
            title: "当前主手",
            subtitle: "Tab 键随时切换左/右主手，双手稳定跟随零跳位",
            value: isRightHand,
            statusLabel: isRightHand ? "右手 Touch" : "左手 Touch",
            snap);
        y += rowH + gap;

        // 5. 手柄自然呼吸微动 (F4)
        DrawSwitchCard(
            ctx, area.Left, area.Right, y, rowH,
            id: "toggle_sway",
            title: "手柄自然呼吸微动",
            subtitle: "双手静止时轻微呼吸起伏，保持自然手部姿态（F4）",
            value: state.Bindings.NaturalHandSway,
            statusLabel: state.Bindings.NaturalHandSway ? "已开启" : "已关闭",
            snap);
        y += rowH + gap;

        // 6. WASD 移动方式 (左摇杆 / 空间平移)
        DrawSwitchCard(
            ctx, area.Left, area.Right, y, rowH,
            id: "toggle_room_locomotion",
            title: "WASD 移动方式",
            subtitle: "默认推左手柄摇杆，开启后直接平移房间空间位置",
            value: state.Bindings.DirectRoomLocomotion,
            statusLabel: state.Bindings.DirectRoomLocomotion ? "空间平移" : "左摇杆",
            snap);
        y += rowH + gap;

        // 7. 反转鼠标上下视角
        DrawSwitchCard(
            ctx, area.Left, area.Right, y, rowH,
            id: "toggle_invert_y",
            title: "反转鼠标上下视角",
            subtitle: "向上推鼠标时视角向下看",
            value: state.Bindings.InvertY,
            statusLabel: state.Bindings.InvertY ? "反转" : "默认",
            snap);
        y += rowH + gap;

        // 8. 复位当前手腕姿态 (Ctrl+中键) 与 回正视角与站高 (End)
        DrawDualActionCard(
            ctx, area.Left, area.Right, y, rowH,
            title: "姿态与视角复位",
            subtitle: "分别复位当前手手腕旋转角（Ctrl+中键）或回正站高与视角（End）",
            leftButtonLabel: "复位手腕姿态 (Ctrl+中键)",
            leftButtonId: "reset_hand_attitude",
            rightButtonLabel: "回正视角与站高 (End)",
            rightButtonId: "reset_pose",
            snap);
        y += rowH;

        return y - area.Top;
    }

    private float RenderConnectionAndSystemTab(ID2D1DeviceContext ctx, RawRectF area, in PauseMenuContext state, bool snap)
    {
        float y = area.Top;
        const float gap = SystemCardGap;

        // Top Connection Status Hero Card
        const float heroH = SystemHeroHeight;
        var heroRect = new RawRectF(area.Left, y, area.Right, y + heroH);
        DrawSurfaceCardBase(ctx, heroRect, hoverT: 0f, activeBorder: state.IsDriverOnline);

        using (ID2D1SolidColorBrush dotBrush = ctx.CreateSolidColorBrush(state.IsDriverOnline ? SteamVrTheme.StatusOnline : SteamVrTheme.StatusOffline))
        using (ID2D1SolidColorBrush titleBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        using (ID2D1SolidColorBrush descBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted))
        {
            ctx.FillRectangle(new RawRectF(heroRect.Left + 16f, heroRect.Top + 22f, heroRect.Left + 24f, heroRect.Top + 30f), dotBrush);
            string connTitle = state.IsDriverOnline
                ? "SteamVR 已连接"
                : state.SteamVrPreRunning
                    ? "检测到 SteamVR 已提前运行"
                    : "SteamVR 未运行";
            string connSub = state.IsDriverOnline
                ? "虚拟头显与左右 Oculus Touch 手柄在线运行中"
                : state.SteamVrPreRunning
                    ? "重启一次 SteamVR 即可自动载入 Monocle 虚拟头显"
                    : "点击右侧按钮可一键启动 SteamVR 并接入画面";

            float textRight = (!state.IsDriverOnline && !state.IsSandbox) ? heroRect.Right - 162f : heroRect.Right - 18f;
            ctx.DrawText(connTitle, _headerFont!, new RawRectF(heroRect.Left + 34f, heroRect.Top + 14f, textRight, heroRect.Top + 40f), titleBrush);
            ctx.DrawText(connSub, _rowDescFont!, new RawRectF(heroRect.Left + 34f, heroRect.Top + 44f, textRight, heroRect.Bottom - 10f), descBrush);
        }

        if (!state.IsDriverOnline && !state.IsSandbox)
        {
            var launchBtn = new RawRectF(heroRect.Right - 148f, heroRect.Top + 21f, heroRect.Right - 14f, heroRect.Bottom - 21f);
            DrawPrimaryFlatButton(ctx, launchBtn, state.IsSteamVrLaunching ? "正在启动..." : "启动 SteamVR", "launch_steamvr", snap);
        }

        y += heroH + gap;

        // Virtual Display Spec Card
        int eyeW = state.Telemetry.EyeWidth > 0 ? state.Telemetry.EyeWidth : state.DisplayConfig.RenderWidth;
        int eyeH = state.Telemetry.EyeHeight > 0 ? state.Telemetry.EyeHeight : state.DisplayConfig.RenderHeight;
        float hz = state.Telemetry.RefreshRateHz > 1f ? state.Telemetry.RefreshRateHz : state.DisplayConfig.RefreshRateHz;
        float hfov = state.Telemetry.HorizontalFovDegrees > 1f ? state.Telemetry.HorizontalFovDegrees : state.DisplayConfig.HorizontalFovDegrees;
        const float rowH = SystemRowHeight;
        DrawReadoutCard(
            ctx, area.Left, area.Right, y, rowH,
            title: "虚拟显示规格",
            subtitle: string.Format(CultureInfo.InvariantCulture, "单眼 16:9，水平视野 {0:F0}°", hfov),
            valueText: string.Format(CultureInfo.InvariantCulture, "{0} × {1}  {2:F0} Hz", eyeW, eyeH, hz),
            highlightValue: true);
        y += rowH + gap;

        DrawSwitchCard(
            ctx, area.Left, area.Right, y, rowH,
            id: "toggle_vsync",
            title: "垂直同步（VSync）",
            subtitle: "默认关闭：新眼帧到达即刷（低延迟、无空转） · 开启：显示器垂直同步（防撕裂）",
            value: state.Vsync,
            statusLabel: state.Vsync ? "垂直同步" : "新帧直刷",
            snap);
        y += rowH + gap;

        // Driver Registration Card
        const float regH = SystemDriverRegHeight;
        var regRect = new RawRectF(area.Left, y, area.Right, y + regH);
        DrawSurfaceCardBase(ctx, regRect, hoverT: 0f, activeBorder: false);
        string regDesc = state.IsSandbox
            ? "当前为沙盒测试模式，不改动本机 SteamVR 配置"
            : string.IsNullOrWhiteSpace(state.DriverStatusText)
                ? (state.IsDriverRegistered ? "驱动已注册到 SteamVR" : "驱动尚未注册")
                : state.DriverStatusText;

        using (ID2D1SolidColorBrush titleBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        using (ID2D1SolidColorBrush descBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted))
        {
            ctx.DrawText("SteamVR 虚拟驱动", _rowTitleFont!, new RawRectF(regRect.Left + 14f, regRect.Top + 10f, regRect.Right - 218f, regRect.Top + 31f), titleBrush);
            ctx.DrawText(regDesc, _rowDescFont!, new RawRectF(regRect.Left + 14f, regRect.Top + 34f, regRect.Right - 218f, regRect.Bottom - 8f), descBrush);
        }

        if (!state.IsSandbox)
        {
            var regBtn = new RawRectF(regRect.Right - 204f, regRect.Top + 15f, regRect.Right - 110f, regRect.Bottom - 15f);
            var unregBtn = new RawRectF(regRect.Right - 102f, regRect.Top + 15f, regRect.Right - 14f, regRect.Bottom - 15f);
            DrawSecondaryFlatButton(ctx, regBtn, "注册驱动", "register_driver", snap);
            DrawSecondaryFlatButton(ctx, unregBtn, "卸载驱动", "uninstall_driver", snap);
        }
        y += regH;
        return y - area.Top;
    }

    private float RenderUpdatesTab(ID2D1DeviceContext ctx, RawRectF area, in PauseMenuContext state, bool snap)
    {
        float y = area.Top;
        const float gap = UpdateCardGap;
        MonocleUpdateStatusSnapshot update = state.UpdateStatus
            ?? MonocleUpdateStatusSnapshot.CreateIdle(MonocleUpdaterCore.GetCurrentAppVersion());

        // 1. Version & Update Hero Card
        var heroRect = new RawRectF(area.Left, y, area.Right, y + UpdateHeroHeight);
        bool highlight = update.State is MonocleUpdateState.UpdateAvailable or MonocleUpdateState.ReadyToInstall;
        DrawSurfaceCardBase(ctx, heroRect, hoverT: 0f, activeBorder: highlight);

        string heroTitle = update.State switch
        {
            MonocleUpdateState.Checking => $"Monocle v{update.CurrentVersion} · 正在检查更新...",
            MonocleUpdateState.UpToDate => $"Monocle v{update.CurrentVersion} · 已是最新版本",
            MonocleUpdateState.UpdateAvailable => $"发现新版本 v{update.LatestVersion}（当前 v{update.CurrentVersion}）",
            MonocleUpdateState.Downloading => $"正在下载 v{update.LatestVersion}（{(int)MathF.Round(update.DownloadProgress * 100f)}%）",
            MonocleUpdateState.Verifying => $"正在校验 SHA-256 并解压 v{update.LatestVersion}...",
            MonocleUpdateState.ReadyToInstall => $"v{update.LatestVersion} 已校验就绪，可安全重启安装",
            MonocleUpdateState.DriverLocked => $"v{update.LatestVersion} 等待 SteamVR 关闭后安装",
            MonocleUpdateState.Error => $"Monocle v{update.CurrentVersion} · 更新检查异常",
            _ => $"Monocle v{update.CurrentVersion} · K-Lab Open-Source (GPL-3.0)",
        };

        string heroDesc = !string.IsNullOrWhiteSpace(update.StatusMessage)
            ? update.StatusMessage
            : update.State switch
            {
                MonocleUpdateState.UpdateAvailable => "通过 GitHub Releases 下载并强制校验 SHA256SUMS.txt，完整保留您的键位配置。",
                MonocleUpdateState.UpToDate => "当前已是 k-neco-lab/monocle 最新正式版。",
                MonocleUpdateState.ReadyToInstall => "点击右侧按钮将退出当前窗口，自动替换程序与驱动文件并重启新版。",
                _ => "开源协议：GNU GPL-3.0 · 更新源：github.com/k-neco-lab/monocle",
            };

        Color4 dotColor = update.State switch
        {
            MonocleUpdateState.UpdateAvailable or MonocleUpdateState.ReadyToInstall => SteamVrTheme.OpticalGlow,
            MonocleUpdateState.UpToDate => SteamVrTheme.StatusOnline,
            MonocleUpdateState.DriverLocked or MonocleUpdateState.Error => SteamVrTheme.StatusOffline,
            _ => SteamVrTheme.IceBlue,
        };

        float rightButtonsWidth = 286f;
        float textRight = heroRect.Right - rightButtonsWidth - 16f;
        using (ID2D1SolidColorBrush dotBrush = ctx.CreateSolidColorBrush(dotColor))
        using (ID2D1SolidColorBrush titleBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        using (ID2D1SolidColorBrush descBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted))
        {
            ctx.FillRectangle(new RawRectF(heroRect.Left + 16f, heroRect.Top + 22f, heroRect.Left + 24f, heroRect.Top + 30f), dotBrush);
            ctx.DrawText(heroTitle, _headerFont!, new RawRectF(heroRect.Left + 34f, heroRect.Top + 14f, textRight, heroRect.Top + 40f), titleBrush);
            ctx.DrawText(heroDesc, _rowDescFont!, new RawRectF(heroRect.Left + 34f, heroRect.Top + 44f, textRight, heroRect.Bottom - 12f), descBrush);
        }

        // Action buttons on right side of hero card
        bool busy = update.State is MonocleUpdateState.Checking or MonocleUpdateState.Downloading or MonocleUpdateState.Verifying;
        var openPageRect = new RawRectF(heroRect.Right - 134f, heroRect.Top + 30f, heroRect.Right - 14f, heroRect.Top + 66f);
        var primaryRect = new RawRectF(openPageRect.Left - 148f, heroRect.Top + 30f, openPageRect.Left - 10f, heroRect.Top + 66f);

        if (update.State is MonocleUpdateState.UpdateAvailable or MonocleUpdateState.ReadyToInstall or MonocleUpdateState.DriverLocked)
        {
            string primaryLabel = update.State switch
            {
                MonocleUpdateState.ReadyToInstall => "立即重启安装",
                MonocleUpdateState.DriverLocked => "重试安全安装",
                _ => $"一键更新 v{update.LatestVersion}",
            };
            DrawPrimaryFlatButton(ctx, primaryRect, primaryLabel, "update_download_install", snap);
        }
        else if (!busy)
        {
            DrawPrimaryFlatButton(ctx, primaryRect, "检查更新", "update_check", snap);
        }
        else
        {
            var disabledFrame = new RoundedRectangle(primaryRect, SteamVrTheme.ControlRadius, SteamVrTheme.ControlRadius);
            using ID2D1SolidColorBrush disabledBg = ctx.CreateSolidColorBrush(SteamVrTheme.SurfaceCardBg);
            using ID2D1SolidColorBrush disabledBorder = ctx.CreateSolidColorBrush(SteamVrTheme.SubtleBorder);
            using ID2D1SolidColorBrush mutedBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted);
            ctx.FillRoundedRectangle(disabledFrame, disabledBg);
            ctx.DrawRoundedRectangle(disabledFrame, disabledBorder, 1.0f);
            ctx.DrawText(update.State == MonocleUpdateState.Checking ? "检查中..." : "下载校验中...", _centerSmallFont!, primaryRect, mutedBrush);
        }

        DrawSecondaryFlatButton(ctx, openPageRect, "打开 Release 页", "update_open_page", snap);
        y += UpdateHeroHeight + gap;

        // 2. Auto-check on startup switch
        DrawSwitchCard(
            ctx, area.Left, area.Right, y, UpdateRowHeight,
            id: "toggle_auto_check_updates",
            title: "启动时自动检查 GitHub 更新",
            subtitle: "后台静默检查 k-neco-lab/monocle 最新正式版，不阻塞启动，网络失败静默降级",
            value: state.Bindings.AutoCheckUpdates,
            statusLabel: state.Bindings.AutoCheckUpdates ? "已开启" : "已关闭",
            snap);
        y += UpdateRowHeight + gap;

        // 3. Release Notes & Safe Update Policy Card
        var notesRect = new RawRectF(area.Left, y, area.Right, y + UpdateNotesHeight);
        DrawSurfaceCardBase(ctx, notesRect, hoverT: 0f, activeBorder: false);
        string notesHeader = !string.IsNullOrWhiteSpace(update.ReleaseNotes) && !string.IsNullOrWhiteSpace(update.LatestVersion)
            ? $"v{update.LatestVersion} 更新日志"
            : "安全更新与开源声明";
        string notesBody = !string.IsNullOrWhiteSpace(update.ReleaseNotes)
            ? update.ReleaseNotes
            : "· 仅信任 GitHub Releases 官方资产并强制校验 SHA256SUMS.txt 摘要与路径穿越防护。\n" +
              "· 若检测到 SteamVR (vrserver.exe) 正在占用 driver_monocle.dll，会明确提示关闭 SteamVR 后再安全替换，绝不半途写坏文件。\n" +
              "· 更新过程完整保留 %APPDATA%\\Monocle\\bindings.json 用户键位与灵敏度配置。\n" +
              "· 本软件基于 GNU GPL-3.0 协议开源，不含任何遥测或私有上报接口。";

        using (ID2D1SolidColorBrush titleBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        using (ID2D1SolidColorBrush bodyBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted))
        {
            ctx.DrawText(notesHeader, _rowTitleFont!, new RawRectF(notesRect.Left + 14f, notesRect.Top + 12f, notesRect.Right - 14f, notesRect.Top + 34f), titleBrush);
            ctx.DrawText(notesBody, _rowDescFont!, new RawRectF(notesRect.Left + 14f, notesRect.Top + 38f, notesRect.Right - 14f, notesRect.Bottom - 12f), bodyBrush);
        }

        y += UpdateNotesHeight;
        return y - area.Top;
    }

    private void DrawSliderCard(
        ID2D1DeviceContext ctx,
        float left,
        float right,
        float y,
        float rowH,
        string id,
        string title,
        string subtitle,
        float value,
        float min,
        float max,
        string valueText,
        bool snap)
    {
        var cardRect = new RawRectF(left, y, right, y + rowH);
        float controlLeft = right - 264f;
        float valLeft = right - 72f;
        float trackLeft = controlLeft;
        float trackRight = valLeft - 12f;
        float centerY = y + rowH * 0.5f;
        var hitRect = new RawRectF(trackLeft - 10f, y + 8f, trackRight + 10f, y + rowH - 8f);

        bool cardHover = IsBodyRectHovered(cardRect);
        bool dragging = _draggingSliderId == id;
        float hoverT = _anim.StepHover($"slider:{id}", cardHover || dragging, snap);

        DrawSurfaceCardBase(ctx, cardRect, hoverT, activeBorder: dragging);

        float titleTop = y + MathF.Max(6f, (rowH - 38f) * 0.5f);
        using (ID2D1SolidColorBrush titleBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        using (ID2D1SolidColorBrush subBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted))
        using (ID2D1SolidColorBrush valBrush = ctx.CreateSolidColorBrush(dragging || cardHover ? SteamVrTheme.IceBlue : SteamVrTheme.TextSecondary))
        {
            ctx.DrawText(title, _rowTitleFont!, new RawRectF(left + 14f, titleTop, controlLeft - 12f, titleTop + 19f), titleBrush);
            ctx.DrawText(subtitle, _rowDescFont!, new RawRectF(left + 14f, titleTop + 20f, controlLeft - 12f, titleTop + 39f), subBrush);
            ctx.DrawText(valueText, _rightValueFont!, new RawRectF(valLeft, centerY - 9f, right - 14f, centerY + 9f), valBrush);
        }

        float t = Math.Clamp((value - min) / Math.Max(1e-5f, max - min), 0f, 1f);
        SteamVrTheme.DrawFlatOpticalSlider(ctx, trackLeft, trackRight, centerY, t, hoverT, dragging);
        RegisterBodySlider(new SliderHit(id, hitRect, trackLeft, trackRight, min, max));
    }

    private void DrawSwitchCard(
        ID2D1DeviceContext ctx,
        float left,
        float right,
        float y,
        float rowH,
        string id,
        string title,
        string subtitle,
        bool value,
        string statusLabel,
        bool snap)
    {
        var cardRect = new RawRectF(left, y, right, y + rowH);
        const float swW = 36f;
        const float swH = 18f;
        var swRect = new RawRectF(right - 14f - swW, y + (rowH - swH) * 0.5f, right - 14f, y + (rowH + swH) * 0.5f);

        bool hovered = IsBodyRectHovered(cardRect);
        float hoverT = _anim.StepHover($"sw_card:{id}", hovered, snap);
        float switchT = _anim.StepSwitch($"sw_val:{id}", value, snap);
        bool pressed = hovered && _mouseDown;

        DrawSurfaceCardBase(ctx, cardRect, hoverT, activeBorder: false);

        float titleTop = y + MathF.Max(6f, (rowH - 38f) * 0.5f);
        using (ID2D1SolidColorBrush titleBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        using (ID2D1SolidColorBrush subBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted))
        using (ID2D1SolidColorBrush statusBrush = ctx.CreateSolidColorBrush(value ? SteamVrTheme.IceBlue : SteamVrTheme.TextMuted))
        {
            ctx.DrawText(title, _rowTitleFont!, new RawRectF(left + 14f, titleTop, swRect.Left - 90f, titleTop + 19f), titleBrush);
            ctx.DrawText(subtitle, _rowDescFont!, new RawRectF(left + 14f, titleTop + 20f, swRect.Left - 90f, titleTop + 39f), subBrush);
            ctx.DrawText(statusLabel, _rightValueFont!, new RawRectF(swRect.Left - 88f, y + (rowH - 18f) * 0.5f, swRect.Left - 12f, y + (rowH + 18f) * 0.5f), statusBrush);
        }

        SteamVrTheme.DrawFlatOpticalSwitch(ctx, swRect, switchT, hoverT, pressed);
        RegisterBodyHit(id, cardRect);
    }

    private void DrawDualActionCard(
        ID2D1DeviceContext ctx,
        float left,
        float right,
        float y,
        float rowH,
        string title,
        string subtitle,
        string leftButtonLabel,
        string leftButtonId,
        string rightButtonLabel,
        string rightButtonId,
        bool snap)
    {
        var cardRect = new RawRectF(left, y, right, y + rowH);
        float btnPadY = MathF.Max(8f, (rowH - 32f) * 0.5f);
        const float btnW = 148f;
        const float btnGap = 8f;
        var rightBtnRect = new RawRectF(right - 14f - btnW, y + btnPadY, right - 14f, y + rowH - btnPadY);
        var leftBtnRect = new RawRectF(rightBtnRect.Left - btnGap - btnW, y + btnPadY, rightBtnRect.Left - btnGap, y + rowH - btnPadY);

        DrawSurfaceCardBase(ctx, cardRect, hoverT: 0f, activeBorder: false);
        float titleTop = y + MathF.Max(6f, (rowH - 38f) * 0.5f);
        using (ID2D1SolidColorBrush titleBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        using (ID2D1SolidColorBrush subBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted))
        {
            ctx.DrawText(title, _rowTitleFont!, new RawRectF(left + 14f, titleTop, leftBtnRect.Left - 12f, titleTop + 19f), titleBrush);
            ctx.DrawText(subtitle, _rowDescFont!, new RawRectF(left + 14f, titleTop + 20f, leftBtnRect.Left - 12f, titleTop + 39f), subBrush);
        }

        DrawSecondaryFlatButton(ctx, leftBtnRect, leftButtonLabel, leftButtonId, snap);
        DrawSecondaryFlatButton(ctx, rightBtnRect, rightButtonLabel, rightButtonId, snap);
    }

    private void DrawReadoutCard(
        ID2D1DeviceContext ctx,
        float left,
        float right,
        float y,
        float rowH,
        string title,
        string subtitle,
        string valueText,
        bool highlightValue)
    {
        var cardRect = new RawRectF(left, y, right, y + rowH);
        DrawSurfaceCardBase(ctx, cardRect, hoverT: 0f, activeBorder: false);
        float titleTop = y + MathF.Max(6f, (rowH - 38f) * 0.5f);
        using ID2D1SolidColorBrush titleBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite);
        using ID2D1SolidColorBrush subBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted);
        using ID2D1SolidColorBrush valBrush = ctx.CreateSolidColorBrush(highlightValue ? SteamVrTheme.IceBlue : SteamVrTheme.TextSecondary);

        ctx.DrawText(title, _rowTitleFont!, new RawRectF(left + 14f, titleTop, right - 204f, titleTop + 19f), titleBrush);
        ctx.DrawText(subtitle, _rowDescFont!, new RawRectF(left + 14f, titleTop + 20f, right - 204f, titleTop + 39f), subBrush);
        ctx.DrawText(valueText, _rightValueFont!, new RawRectF(right - 204f, y + (rowH - 20f) * 0.5f, right - 14f, y + (rowH + 20f) * 0.5f), valBrush);
    }

    private static void DrawSurfaceCardBase(ID2D1DeviceContext ctx, RawRectF rect, float hoverT, bool activeBorder)
    {
        var frame = new RoundedRectangle(rect, SteamVrTheme.CardRadius, SteamVrTheme.CardRadius);
        Color4 bg = SteamVrTheme.Lerp(SteamVrTheme.SurfaceCardBg, SteamVrTheme.SurfaceCardHover, hoverT);
        using ID2D1SolidColorBrush bgBrush = ctx.CreateSolidColorBrush(bg);
        using ID2D1SolidColorBrush borderBrush = ctx.CreateSolidColorBrush(
            activeBorder ? SteamVrTheme.OpticalGlow : SteamVrTheme.SubtleBorder);
        ctx.FillRoundedRectangle(frame, bgBrush);
        ctx.DrawRoundedRectangle(frame, borderBrush, 1.0f);

        if (activeBorder || hoverT > 0.01f)
        {
            SteamVrTheme.DrawOpticalGlowFrame(ctx, rect, SteamVrTheme.CardRadius, hoverT, isActive: activeBorder, drawInnerTint: false);
        }
    }

    private void DrawPrimaryFlatButton(ID2D1DeviceContext ctx, RawRectF rect, string label, string id, bool snap)
    {
        bool hovered = IsBodyRectHovered(rect);
        float hoverT = _anim.StepHover($"btn:{id}", hovered, snap);
        bool pressed = hovered && _mouseDown;
        var frame = new RoundedRectangle(rect, SteamVrTheme.ControlRadius, SteamVrTheme.ControlRadius);

        Color4 fill = pressed
            ? SteamVrTheme.PrimaryButtonPressed
            : SteamVrTheme.Lerp(SteamVrTheme.PrimaryButtonBg, SteamVrTheme.PrimaryButtonHover, hoverT);
        using (ID2D1SolidColorBrush bg = ctx.CreateSolidColorBrush(fill))
        using (ID2D1SolidColorBrush edge = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.IceBlue, 0.55f + 0.40f * hoverT)))
        using (ID2D1SolidColorBrush fg = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        {
            ctx.FillRoundedRectangle(frame, bg);
            ctx.DrawRoundedRectangle(frame, edge, 1.0f);
            SteamVrTheme.DrawOpticalGlowFrame(ctx, rect, SteamVrTheme.ControlRadius, hoverT, isActive: false, drawInnerTint: false);
            ctx.DrawText(label, _centerBtnFont!, rect, fg);
        }

        RegisterBodyHit(id, rect);
    }

    private void DrawSecondaryFlatButton(ID2D1DeviceContext ctx, RawRectF rect, string label, string id, bool snap)
    {
        bool hovered = IsBodyRectHovered(rect);
        float hoverT = _anim.StepHover($"btn:{id}", hovered, snap);
        bool pressed = hovered && _mouseDown;
        var frame = new RoundedRectangle(rect, SteamVrTheme.ControlRadius, SteamVrTheme.ControlRadius);

        Color4 fill = pressed
            ? SteamVrTheme.SecondaryButtonPressed
            : SteamVrTheme.Lerp(SteamVrTheme.SecondaryButtonBg, SteamVrTheme.SecondaryButtonHover, hoverT);
        using (ID2D1SolidColorBrush bg = ctx.CreateSolidColorBrush(fill))
        using (ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(SteamVrTheme.SubtleBorder))
        using (ID2D1SolidColorBrush fg = ctx.CreateSolidColorBrush(hoverT > 0.1f ? SteamVrTheme.TextWhite : SteamVrTheme.TextSecondary))
        {
            ctx.FillRoundedRectangle(frame, bg);
            ctx.DrawRoundedRectangle(frame, border, 1.0f);
            SteamVrTheme.DrawOpticalGlowFrame(ctx, rect, SteamVrTheme.ControlRadius, hoverT, isActive: false, drawInnerTint: false);
            ctx.DrawText(label, _centerSmallFont!, rect, fg);
        }

        RegisterBodyHit(id, rect);
    }

    private void HandleHitClick(HitItem item, MonocleBindingsConfig bindings, IPauseMenuCallbacks callbacks)
    {
        if (item.Id == "resume")
        {
            callbacks.OnResumeRequested();
            return;
        }
        if (item.Id == "quit")
        {
            callbacks.OnQuitRequested();
            return;
        }
        if (item.Id == "launch_steamvr")
        {
            callbacks.OnLaunchSteamVrRequested();
            return;
        }
        if (item.Id == "reset_hand_attitude")
        {
            callbacks.OnResetHandAttitudeRequested();
            ShowToast("已复位当前手部姿态");
            return;
        }
        if (item.Id == "reset_pose")
        {
            callbacks.OnResetPoseRequested();
            ShowToast("已回正视角与站高");
            return;
        }
        if (item.Id == "toggle_hand")
        {
            callbacks.OnToggleHandRequested();
            ShowToast("已切换当前主控手");
            return;
        }
        if (item.Id == "toggle_controller_overlay")
        {
            bindings.ShowControllerOverlay = !bindings.ShowControllerOverlay;
            callbacks.OnBindingsChanged(persist: true);
            return;
        }
        if (item.Id == "toggle_sway")
        {
            bindings.NaturalHandSway = !bindings.NaturalHandSway;
            callbacks.OnBindingsChanged(persist: true);
            return;
        }
        if (item.Id == "toggle_room_locomotion")
        {
            bindings.DirectRoomLocomotion = !bindings.DirectRoomLocomotion;
            callbacks.OnBindingsChanged(persist: true);
            return;
        }
        if (item.Id == "toggle_invert_y")
        {
            bindings.InvertY = !bindings.InvertY;
            callbacks.OnBindingsChanged(persist: true);
            return;
        }
        if (item.Id == "toggle_vsync")
        {
            bindings.Vsync = !bindings.Vsync;
            callbacks.OnVsyncChanged(bindings.Vsync);
            callbacks.OnBindingsChanged(persist: true);
            return;
        }
        if (item.Id == "register_driver")
        {
            callbacks.OnRegisterDriverRequested();
            return;
        }
        if (item.Id == "uninstall_driver")
        {
            callbacks.OnUninstallDriverRequested();
            return;
        }
        if (item.Id == "reset_bindings")
        {
            bindings.ResetKeyBindingsToDefaults();
            callbacks.OnBindingsChanged(persist: true);
            ShowToast("已恢复默认键位");
            return;
        }
        if (item.Id == "toggle_auto_check_updates")
        {
            bindings.AutoCheckUpdates = !bindings.AutoCheckUpdates;
            callbacks.OnBindingsChanged(persist: true);
            return;
        }
        if (item.Id == "update_check")
        {
            callbacks.OnCheckUpdatesRequested();
            return;
        }
        if (item.Id == "update_download_install")
        {
            callbacks.OnDownloadAndInstallUpdateRequested();
            return;
        }
        if (item.Id == "update_open_page")
        {
            callbacks.OnOpenReleasePageRequested();
            return;
        }
        if (item.Id.StartsWith("tab:", StringComparison.Ordinal) &&
            int.TryParse(item.Id.AsSpan(4), out int tabIdx) &&
            Enum.IsDefined(typeof(PauseMenuTab), tabIdx))
        {
            SwitchActiveTab((PauseMenuTab)tabIdx);
            _rebindingActionId = null;
            return;
        }
        if (item.Id.StartsWith("bind:", StringComparison.Ordinal))
        {
            _rebindingActionId = item.Id[5..];
            ShowToast("请按新键（Backspace 或点空白取消）");
        }
    }

    private void CompleteRebind(string token, MonocleBindingsConfig bindings, IPauseMenuCallbacks callbacks)
    {
        if (_rebindingActionId is null) return;

        string actionId = _rebindingActionId;
        _rebindingActionId = null;
        string? swappedWith = bindings.SetKeyBinding(actionId, token);
        callbacks.OnBindingsChanged(persist: true);

        string actionName = FindActionDisplayName(actionId);
        string keyName = MonocleBindingsConfig.FormatTokenDisplayLabel(token);
        if (swappedWith is not null)
        {
            string swappedName = FindActionDisplayName(swappedWith);
            ShowToast($"{actionName} 已改为 {keyName}（与 {swappedName} 互换）");
        }
        else
        {
            ShowToast($"{actionName} 已改为 {keyName}");
        }
    }

    private void ApplySliderDrag(
        string sliderId,
        float logicalX,
        MonocleBindingsConfig bindings,
        IPauseMenuCallbacks callbacks,
        bool persist)
    {
        foreach (SliderHit s in _sliderHits)
        {
            if (s.Id != sliderId) continue;

            float t = Math.Clamp((logicalX - s.TrackLeft) / Math.Max(1f, s.TrackRight - s.TrackLeft), 0f, 1f);
            float val = s.Min + t * (s.Max - s.Min);

            switch (sliderId)
            {
                case "sens":
                    bindings.MouseSensitivityDegreesPerPixel = MathF.Round(val, 2);
                    break;
                case "hand_tune":
                    bindings.HandFineTuneDegreesPerPixel = MathF.Round(val, 2);
                    break;
            }

            callbacks.OnBindingsChanged(persist);
            return;
        }
    }

    private void EnsureFonts(IDWriteFactory dwrite)
    {
        if (_brandFont is not null) return;

        // Strictly 3 font size tiers: 18px (headings), 13.5px (body/buttons/nav), 12.0px (descriptions/badges)
        _brandFont = CreateFont(dwrite, FontWeight.Bold, 18.0f);
        _headerFont = CreateFont(dwrite, FontWeight.SemiBold, 18.0f);

        _navFont = CreateFont(dwrite, FontWeight.Medium, 13.5f);
        _navFont.ParagraphAlignment = ParagraphAlignment.Center;
        _rowTitleFont = CreateFont(dwrite, FontWeight.Medium, 13.5f);
        _centerBtnFont = CreateFont(dwrite, FontWeight.SemiBold, 13.5f);
        _centerBtnFont.TextAlignment = TextAlignment.Center;
        _centerBtnFont.ParagraphAlignment = ParagraphAlignment.Center;

        _rowDescFont = CreateFont(dwrite, FontWeight.Normal, 12.0f);
        _smallFont = CreateFont(dwrite, FontWeight.Normal, 12.0f);

        _centerSmallFont = CreateFont(dwrite, FontWeight.Medium, 12.0f);
        _centerSmallFont.TextAlignment = TextAlignment.Center;
        _centerSmallFont.ParagraphAlignment = ParagraphAlignment.Center;

        _captionCenterFont = CreateFont(dwrite, FontWeight.Normal, 12.0f);
        _captionCenterFont.TextAlignment = TextAlignment.Center;
        _captionCenterFont.ParagraphAlignment = ParagraphAlignment.Center;

        _rightValueFont = CreateFont(dwrite, FontWeight.Medium, 12.0f);
        _rightValueFont.TextAlignment = TextAlignment.Trailing;
    }

    private static IDWriteTextFormat CreateFont(IDWriteFactory dwrite, FontWeight weight, float size)
    {
        try
        {
            return dwrite.CreateTextFormat("Microsoft YaHei UI", weight, FontStyle.Normal, size);
        }
        catch
        {
            return dwrite.CreateTextFormat("Segoe UI", weight, FontStyle.Normal, size);
        }
    }

    private static string FindActionDisplayName(string actionId)
    {
        foreach (MonocleBindingActionDescriptor desc in MonocleBindingsConfig.ActionCatalog)
        {
            if (string.Equals(desc.Id, actionId, StringComparison.OrdinalIgnoreCase))
            {
                return desc.DisplayNameZh;
            }
        }
        return actionId;
    }

    private void RegisterBodyHit(string id, RawRectF rect)
    {
        if (_isRenderingBodyClipped)
        {
            RawRectF clipped = IntersectRect(rect, _activeBodyRect);
            if (clipped.Right <= clipped.Left || clipped.Bottom <= clipped.Top)
            {
                return;
            }
            _hitItems.Add(new HitItem(id, clipped));
            return;
        }
        _hitItems.Add(new HitItem(id, rect));
    }

    private void RegisterBodySlider(SliderHit slider)
    {
        if (_isRenderingBodyClipped)
        {
            RawRectF clipped = IntersectRect(slider.TrackRect, _activeBodyRect);
            if (clipped.Right <= clipped.Left || clipped.Bottom <= clipped.Top)
            {
                return;
            }
            _sliderHits.Add(slider with { TrackRect = clipped });
            return;
        }
        _sliderHits.Add(slider);
    }

    private bool IsBodyRectHovered(RawRectF rect)
    {
        if (_isRenderingBodyClipped)
        {
            RawRectF clipped = IntersectRect(rect, _activeBodyRect);
            return clipped.Right > clipped.Left && clipped.Bottom > clipped.Top && Contains(clipped, _mouseX, _mouseY);
        }
        return Contains(rect, _mouseX, _mouseY);
    }

    private static RawRectF IntersectRect(RawRectF a, RawRectF b) => new(
        MathF.Max(a.Left, b.Left),
        MathF.Max(a.Top, b.Top),
        MathF.Min(a.Right, b.Right),
        MathF.Min(a.Bottom, b.Bottom));

    private static bool Contains(RawRectF rect, float x, float y) =>
        x >= rect.Left && x <= rect.Right && y >= rect.Top && y <= rect.Bottom;

    public void Dispose()
    {
        _touchDiagram.Dispose();
        _brandFont?.Dispose();
        _headerFont?.Dispose();
        _navFont?.Dispose();
        _rowTitleFont?.Dispose();
        _rowDescFont?.Dispose();
        _smallFont?.Dispose();
        _centerBtnFont?.Dispose();
        _centerSmallFont?.Dispose();
        _captionCenterFont?.Dispose();
        _rightValueFont?.Dispose();
    }

    private readonly record struct HitItem(string Id, RawRectF Rect);
    private readonly record struct SliderHit(string Id, RawRectF TrackRect, float TrackLeft, float TrackRight, float Min, float Max);
}
