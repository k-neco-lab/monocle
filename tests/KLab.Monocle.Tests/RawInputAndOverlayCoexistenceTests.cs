using System.Numerics;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class RawInputAndOverlayCoexistenceTests
{
    private static readonly nint PhysicalMouseHandle = new(0x10042);
    private static readonly nint PhysicalKeyboardHandle = new(0x20099);

    [Fact]
    public void RawInputFilter_RejectsSoftwareInjectedAndAbsoluteMousePackets_AllowsPhysicalRelativeHardware()
    {
        // 1. Software-injected SendInput / mouse_event (hDevice == 0) must be rejected completely (move + click + wheel)
        var injectedRelative = new RawMousePacket(
            DeviceHandle: nint.Zero,
            Flags: RawMouseFlags.MoveRelative,
            ButtonFlags: RawMouseButtonFlags.LeftDown | RawMouseButtonFlags.Wheel,
            ButtonData: unchecked((ushort)120),
            LastX: 250,
            LastY: -180);
        Assert.False(RawInputFilter.IsPhysicalMousePacket(in injectedRelative));
        Assert.False(RawInputFilter.TryFilterMousePacket(
            in injectedRelative,
            out int dx,
            out int dy,
            out RawMouseButtonFlags btn,
            out float wheel));
        Assert.Equal(0, dx);
        Assert.Equal(0, dy);
        Assert.Equal(RawMouseButtonFlags.None, btn);
        Assert.Equal(0f, wheel);

        // 2. MOUSE_MOVE_ABSOLUTE (even with non-zero device handle) must be rejected completely
        var absoluteMove = new RawMousePacket(
            DeviceHandle: PhysicalMouseHandle,
            Flags: RawMouseFlags.MoveAbsolute,
            ButtonFlags: RawMouseButtonFlags.LeftDown | RawMouseButtonFlags.RightDown,
            ButtonData: 0,
            LastX: 32768,
            LastY: 32768);
        Assert.False(RawInputFilter.IsPhysicalMousePacket(in absoluteMove));
        Assert.False(RawInputFilter.TryFilterMousePacket(in absoluteMove, out _, out _, out _, out _));

        // 3. MOUSE_VIRTUAL_DESKTOP must be rejected completely
        var virtualDesktopMove = new RawMousePacket(
            DeviceHandle: PhysicalMouseHandle,
            Flags: RawMouseFlags.VirtualDesktop,
            ButtonFlags: RawMouseButtonFlags.LeftDown,
            ButtonData: 0,
            LastX: 16000,
            LastY: 9000);
        Assert.False(RawInputFilter.IsPhysicalMousePacket(in virtualDesktopMove));
        Assert.False(RawInputFilter.TryFilterMousePacket(in virtualDesktopMove, out _, out _, out _, out _));

        // 4. Real physical relative mouse (including MoveNoCoalesce / AttributesChanged) passes cleanly
        var physicalMove = new RawMousePacket(
            DeviceHandle: PhysicalMouseHandle,
            Flags: RawMouseFlags.MoveRelative | RawMouseFlags.MoveNoCoalesce,
            ButtonFlags: RawMouseButtonFlags.LeftDown | RawMouseButtonFlags.Wheel,
            ButtonData: unchecked((ushort)(-120)),
            LastX: 14,
            LastY: -9);
        Assert.True(RawInputFilter.IsPhysicalMousePacket(in physicalMove));
        Assert.True(RawInputFilter.TryFilterMousePacket(
            in physicalMove,
            out dx,
            out dy,
            out btn,
            out wheel));
        Assert.Equal(14, dx);
        Assert.Equal(-9, dy);
        Assert.Equal(RawMouseButtonFlags.LeftDown | RawMouseButtonFlags.Wheel, btn);
        Assert.Equal(-1f, wheel, precision: 4);

        // 5. Keyboard filter rejects hDevice == 0 (SendInput keystrokes) and 0xFF overrun, allows physical keys
        Assert.False(RawInputFilter.IsPhysicalKeyboardPacket(new RawKeyboardPacket(nint.Zero, MakeCode: 0x11, Flags: 0)));
        Assert.False(RawInputFilter.IsPhysicalKeyboardPacket(new RawKeyboardPacket(PhysicalKeyboardHandle, MakeCode: 0x00FF, Flags: 0)));
        Assert.True(RawInputFilter.IsPhysicalKeyboardPacket(new RawKeyboardPacket(PhysicalKeyboardHandle, MakeCode: 0x11, Flags: 0)));
    }

    [Fact]
    public void LookModeAndHandMode_RemainZeroDriftUnderHighFrequencyOverlaySoftwareMouseInjection()
    {
        const float dt = 1f / 90f;
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: 15f, pitchDegrees: -5f);

        MonocleSnapshot lookBaseline = ctrl.Step(dt, KeyMoveState.Empty);

        // Flood 200 high-frequency overlay SetCursorPos / SendInput packets (hDevice == 0 & MOUSE_MOVE_ABSOLUTE)
        for (int i = 0; i < 200; i++)
        {
            var injected = new RawMousePacket(
                DeviceHandle: (i % 3 == 0) ? PhysicalMouseHandle : nint.Zero,
                Flags: (i % 3 == 0) ? RawMouseFlags.MoveAbsolute : RawMouseFlags.MoveRelative,
                ButtonFlags: (i % 2 == 0) ? RawMouseButtonFlags.LeftDown : RawMouseButtonFlags.RightDown,
                ButtonData: unchecked((ushort)120),
                LastX: (i % 2 == 0 ? 1 : -1) * (400 + i * 7),
                LastY: (i % 2 == 0 ? -1 : 1) * (300 + i * 5));

            if (RawInputFilter.TryFilterMousePacket(in injected, out int dx, out int dy, out RawMouseButtonFlags flags, out float wheel))
            {
                ctrl.ApplyMouseDelta(dx, dy, altHeld: false);
                if ((flags & RawMouseButtonFlags.LeftDown) != 0) ctrl.SetLeftMouseButton(true);
                if (wheel != 0f) ctrl.ApplyMouseWheel(wheel, ctrlHeld: false, altHeld: false);
            }
        }

        MonocleSnapshot afterLookFlood = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.Equal(lookBaseline.YawDegrees, afterLookFlood.YawDegrees, precision: 5);
        Assert.Equal(lookBaseline.PitchDegrees, afterLookFlood.PitchDegrees, precision: 5);
        Assert.Equal(0f, afterLookFlood.RightInput.Trigger, precision: 5);
        Assert.Equal(0f, afterLookFlood.RightInput.Grip, precision: 5);

        // Hold LeftCtrl WristRotate and steer active-hand wrist with a real physical mouse packet
        ctrl.SetWristRotateHeld(true);
        var physicalHandMove = new RawMousePacket(
            DeviceHandle: PhysicalMouseHandle,
            Flags: RawMouseFlags.MoveRelative,
            ButtonFlags: RawMouseButtonFlags.None,
            ButtonData: 0,
            LastX: 90,
            LastY: -45);
        Assert.True(RawInputFilter.TryFilterMousePacket(in physicalHandMove, out int pdx, out int pdy, out _, out _));
        ctrl.ApplyMouseDelta(pdx, pdy, altHeld: false);
        MonocleSnapshot handBaseline = ctrl.Step(dt, KeyMoveState.Empty);
        float baselineWristYaw = ctrl.RightHandAttitude.YawDegrees;
        float baselineWristPitch = ctrl.RightHandAttitude.PitchDegrees;
        Assert.True(handBaseline.IsWristRotateHeld);
        Assert.True(baselineWristYaw < 0f);
        Assert.True(baselineWristPitch > 0f);

        // Flood 200 more software injections while holding LeftCtrl -> zero wrist drift, zero HMD drift, zero trigger fire
        for (int i = 0; i < 200; i++)
        {
            var injected = new RawMousePacket(
                DeviceHandle: nint.Zero,
                Flags: RawMouseFlags.MoveAbsolute | RawMouseFlags.VirtualDesktop,
                ButtonFlags: RawMouseButtonFlags.LeftDown | RawMouseButtonFlags.Wheel,
                ButtonData: unchecked((ushort)(-120)),
                LastX: 50000 - i * 100,
                LastY: 20000 + i * 50);

            if (RawInputFilter.TryFilterMousePacket(in injected, out int dx, out int dy, out RawMouseButtonFlags flags, out float wheel))
            {
                ctrl.ApplyMouseDelta(dx, dy, altHeld: false);
                if ((flags & RawMouseButtonFlags.LeftDown) != 0) ctrl.SetLeftMouseButton(true);
                if (wheel != 0f) ctrl.ApplyMouseWheel(wheel, ctrlHeld: false, altHeld: false);
            }
        }

        MonocleSnapshot afterHandFlood = ctrl.Step(dt, KeyMoveState.Empty);
        Assert.Equal(baselineWristYaw, ctrl.RightHandAttitude.YawDegrees, precision: 5);
        Assert.Equal(baselineWristPitch, ctrl.RightHandAttitude.PitchDegrees, precision: 5);
        Assert.Equal(handBaseline.YawDegrees, afterHandFlood.YawDegrees, precision: 5);
        Assert.Equal(handBaseline.PitchDegrees, afterHandFlood.PitchDegrees, precision: 5);
        Assert.Equal(0f, afterHandFlood.RightInput.Trigger, precision: 5);
    }

    [Fact]
    public void PhysicalMouseHookState_ClassifiesPhysicalVsInjectedAndLowerIlInjected_AndRecordsInjectedButtonTick()
    {
        var hook = new PhysicalMouseHookState(watchdogTimeoutMs: 500);
        hook.UpdateCaptureHeartbeat(shouldSwallowPhysicalMouse: true, nowTickMs: 10_000);

        Assert.False(PhysicalMouseHookState.IsSoftwareInjected(0u));
        Assert.True(PhysicalMouseHookState.IsSoftwareInjected(PhysicalMouseHookState.LlmhfInjected));
        Assert.True(PhysicalMouseHookState.IsSoftwareInjected(PhysicalMouseHookState.LlmhfLowerIlInjected));
        Assert.True(PhysicalMouseHookState.IsSoftwareInjected(PhysicalMouseHookState.InjectedFlagsMask));

        // 1. Physical mouse move, wheel, and button events are swallowed while capture heartbeat is fresh
        Assert.Equal(
            PhysicalMouseHookDecision.Swallow,
            hook.Evaluate(PhysicalMouseHookState.WmMouseMove, 0u, 0u, nowTickMs: 10_010));
        Assert.Equal(
            PhysicalMouseHookDecision.Swallow,
            hook.Evaluate(PhysicalMouseHookState.WmMouseWheel, 0x0078_0000u, 0u, nowTickMs: 10_015));
        Assert.Equal(
            PhysicalMouseHookDecision.Swallow,
            hook.Evaluate(PhysicalMouseHookState.WmLButtonDown, 0u, 0u, nowTickMs: 10_020));
        Assert.False(hook.HasRecentInjectedMouseButton(nowTickMs: 10_020));

        // 2. LLMHF_INJECTED move passes through without stamping button tick
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmMouseMove, 0u, PhysicalMouseHookState.LlmhfInjected, nowTickMs: 10_030));
        Assert.False(hook.HasRecentInjectedMouseButton(nowTickMs: 10_030));

        // 3. LLMHF_INJECTED button click passes through AND records LastInjectedMouseButtonTickMs
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmLButtonDown, 0u, PhysicalMouseHookState.LlmhfInjected, nowTickMs: 10_040));
        Assert.Equal(10_040L, hook.LastInjectedMouseButtonTickMs);
        Assert.True(hook.HasRecentInjectedMouseButton(nowTickMs: 10_540, windowMs: 500));
        Assert.False(hook.HasRecentInjectedMouseButton(nowTickMs: 10_541, windowMs: 500));

        // 4. LLMHF_LOWER_IL_INJECTED button click also passes through AND updates tick
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmRButtonUp, 0u, PhysicalMouseHookState.LlmhfLowerIlInjected, nowTickMs: 10_600));
        Assert.Equal(10_600L, hook.LastInjectedMouseButtonTickMs);
        Assert.True(hook.HasRecentInjectedMouseButton(nowTickMs: 10_900, windowMs: 500));
    }

    [Fact]
    public void PhysicalMouseHookState_FailOpenWatchdog_ReleasesPhysicalMouseAfter500MsWithoutHeartbeat()
    {
        var hook = new PhysicalMouseHookState(watchdogTimeoutMs: 500);
        hook.UpdateCaptureHeartbeat(shouldSwallowPhysicalMouse: true, nowTickMs: 5_000);

        // At 500 ms boundary -> still fresh, swallows physical mouse
        Assert.True(hook.IsWatchdogFresh(nowTickMs: 5_500));
        Assert.Equal(
            PhysicalMouseHookDecision.Swallow,
            hook.Evaluate(PhysicalMouseHookState.WmMouseMove, 0u, 0u, nowTickMs: 5_500));

        // At 501 ms without heartbeat -> fail-open passes physical mouse through so user is never stuck
        Assert.False(hook.IsWatchdogFresh(nowTickMs: 5_501));
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmMouseMove, 0u, 0u, nowTickMs: 5_501));
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmLButtonDown, 0u, 0u, nowTickMs: 5_510));

        // Once host loop resumes and refreshes heartbeat, swallowing resumes cleanly
        hook.UpdateCaptureHeartbeat(shouldSwallowPhysicalMouse: true, nowTickMs: 5_600);
        Assert.Equal(
            PhysicalMouseHookDecision.Swallow,
            hook.Evaluate(PhysicalMouseHookState.WmMouseMove, 0u, 0u, nowTickMs: 5_605));

        // Explicit disable immediately stops swallowing regardless of fresh heartbeat
        hook.UpdateCaptureHeartbeat(shouldSwallowPhysicalMouse: false, nowTickMs: 5_610);
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmMouseMove, 0u, 0u, nowTickMs: 5_611));
    }

    [Fact]
    public void PhysicalMouseHookState_ButtonUpBalance_PassesThroughPreCaptureReleaseAndSwallowsCapturedPairs()
    {
        var hook = new PhysicalMouseHookState(watchdogTimeoutMs: 500);

        // 1. User clicks Monocle window while NOT captured -> physical LButtonDown is passed through
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmLButtonDown, 0u, 0u, nowTickMs: 1_000));
        Assert.Equal(PhysicalMouseButtonMask.Left, hook.PassedThroughDownMask);

        // 2. Capture activates immediately on that click
        hook.UpdateCaptureHeartbeat(shouldSwallowPhysicalMouse: true, nowTickMs: 1_005);

        // 3. Matching physical LButtonUp MUST pass through once so Windows/SDL never sees a stuck Left button
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmLButtonUp, 0u, 0u, nowTickMs: 1_020));
        Assert.Equal(PhysicalMouseButtonMask.None, hook.PassedThroughDownMask);

        // 4. Subsequent physical LButtonDown + LButtonUp during capture are BOTH swallowed
        Assert.Equal(
            PhysicalMouseHookDecision.Swallow,
            hook.Evaluate(PhysicalMouseHookState.WmLButtonDown, 0u, 0u, nowTickMs: 1_050));
        Assert.Equal(
            PhysicalMouseHookDecision.Swallow,
            hook.Evaluate(PhysicalMouseHookState.WmLButtonUp, 0u, 0u, nowTickMs: 1_070));

        // 5. Independent tracking across Right, Middle, X1, X2 buttons
        hook.UpdateCaptureHeartbeat(shouldSwallowPhysicalMouse: false, nowTickMs: 1_100);
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmXButtonDown, PhysicalMouseHookState.XButton1 << 16, 0u, nowTickMs: 1_105));
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmRButtonDown, 0u, 0u, nowTickMs: 1_110));

        hook.UpdateCaptureHeartbeat(shouldSwallowPhysicalMouse: true, nowTickMs: 1_115);

        // X2 was NOT pressed before capture -> swallowed
        Assert.Equal(
            PhysicalMouseHookDecision.Swallow,
            hook.Evaluate(PhysicalMouseHookState.WmXButtonUp, PhysicalMouseHookState.XButton2 << 16, 0u, nowTickMs: 1_120));
        // X1 and Right WERE pressed before capture -> each passes through once
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmXButtonUp, PhysicalMouseHookState.XButton1 << 16, 0u, nowTickMs: 1_125));
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmRButtonUp, 0u, 0u, nowTickMs: 1_130));
        Assert.Equal(PhysicalMouseButtonMask.None, hook.PassedThroughDownMask);
    }

    [Fact]
    public void InjectedOverlayBackgroundCapture_LatchesWithin500MsWindow_AndReleasesOnNonInjectedFocusOrExplicitExit()
    {
        var hook = new PhysicalMouseHookState(watchdogTimeoutMs: 500);
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        hook.UpdateCaptureHeartbeat(ctrl.ShouldUsePhysicalRawMouse, nowTickMs: 20_000);

        // 1. Deliberate desktop focus switch WITHOUT any recent injected click -> immediately releases capture
        bool recentClick = hook.HasRecentInjectedMouseButton(nowTickMs: 20_050, MonocleInputController.InjectedOverlayClickWindowMs);
        Assert.False(recentClick);
        ctrl.SetWindowFocused(false, recentInjectedOverlayClick: recentClick);
        Assert.False(ctrl.IsInjectedOverlayBackgroundCaptured);
        Assert.False(ctrl.IsInputCaptureActive);
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.ShouldUsePhysicalRawMouse);

        // 2. Return to Monocle; any VR overlay injects a desktop click (LLMHF_INJECTED) that shifts OS focus
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        Assert.Equal(
            PhysicalMouseHookDecision.PassThrough,
            hook.Evaluate(PhysicalMouseHookState.WmLButtonDown, 0u, PhysicalMouseHookState.LlmhfInjected, nowTickMs: 21_000));

        // Focus loss 120 ms later (within 500 ms window) latches generic IsInjectedOverlayBackgroundCaptured
        bool withinWindow = hook.HasRecentInjectedMouseButton(nowTickMs: 21_120, MonocleInputController.InjectedOverlayClickWindowMs);
        Assert.True(withinWindow);
        ctrl.SetSceneCompanionFocused(false, withinWindow);
        ctrl.SetWindowFocused(false, withinWindow);

        Assert.False(ctrl.IsWindowFocused);
        Assert.True(ctrl.IsInjectedOverlayBackgroundCaptured);
        Assert.True(ctrl.IsInputCaptureActive);
        Assert.True(ctrl.IsCursorCaptured);
        Assert.True(ctrl.ShouldUsePhysicalRawMouse);

        // Physical mouse look + WASD locomotion continue working seamlessly in VR while desktop app has OS focus
        float yawBefore = ctrl.YawDegrees;
        ctrl.ApplyMouseDelta(deltaX: 50f, deltaY: -20f, altHeld: false);
        MonocleSnapshot bgSnap = ctrl.Step(1f / 60f, KeyMoveState.Empty with { Forward = true });
        Assert.NotEqual(yawBefore, ctrl.YawDegrees);
        Assert.True(bgSnap.LeftInput.JoystickY > 0.9f);

        // 3. Return to Monocle (clears latch), wait > 500 ms past injected click -> next focus loss releases cleanly
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        bool expiredWindow = hook.HasRecentInjectedMouseButton(nowTickMs: 21_600, MonocleInputController.InjectedOverlayClickWindowMs);
        Assert.False(expiredWindow);
        ctrl.SetWindowFocused(false, recentInjectedOverlayClick: expiredWindow);
        Assert.False(ctrl.IsInjectedOverlayBackgroundCaptured);
        Assert.False(ctrl.IsInputCaptureActive);
        Assert.False(ctrl.IsCursorCaptured);
    }

    [Fact]
    public void InjectedOverlayBackgroundCapture_ReleasesCleanlyOnF9_AltTab_WinKey_PauseMenu_Minimize_AndDriverDisconnect()
    {
        // 1. F9 / Alt+Tab / Win key (ReleaseCapture) immediately releases background capture and clears transient inputs
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        ctrl.SetWindowFocused(false, recentInjectedOverlayClick: true);
        Assert.True(ctrl.IsInjectedOverlayBackgroundCaptured);

        HandSide initialHand = ctrl.ActiveHand;
        ctrl.SetLeftMouseButton(true);
        ctrl.SetTriggerTouchHeld(true);
        MonocleSnapshot heldSnap = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        Assert.True(heldSnap.RightInput.TriggerClick);
        Assert.True(heldSnap.RightInput.TriggerTouch);

        ctrl.ReleaseCapture();
        Assert.False(ctrl.IsInjectedOverlayBackgroundCaptured);
        Assert.False(ctrl.IsInputCaptureActive);
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.ShouldUsePhysicalRawMouse);
        Assert.Equal(initialHand, ctrl.ActiveHand);

        MonocleSnapshot releasedSnap = ctrl.Step(1f / 60f, KeyMoveState.Empty with { Forward = true });
        Assert.False(releasedSnap.RightInput.TriggerClick);
        Assert.False(releasedSnap.RightInput.TriggerTouch);
        Assert.Equal(0f, releasedSnap.LeftInput.JoystickY, precision: 4);

        // 2. Pause menu (`) releases capture cleanly
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        ctrl.SetWindowFocused(false, recentInjectedOverlayClick: true);
        Assert.True(ctrl.IsInjectedOverlayBackgroundCaptured);

        ctrl.SetMode(InteractionMode.Menu);
        Assert.False(ctrl.IsInjectedOverlayBackgroundCaptured);
        Assert.False(ctrl.IsInputCaptureActive);
        Assert.False(ctrl.ShouldUsePhysicalRawMouse);

        // 3. Minimizing Monocle releases capture cleanly
        ctrl.SetMode(InteractionMode.Fps);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        ctrl.SetWindowFocused(false, recentInjectedOverlayClick: true);
        Assert.True(ctrl.IsInjectedOverlayBackgroundCaptured);

        ctrl.SetWindowMinimized(true);
        Assert.True(ctrl.IsWindowMinimized);
        Assert.False(ctrl.IsInjectedOverlayBackgroundCaptured);
        Assert.False(ctrl.IsInputCaptureActive);
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.ShouldUsePhysicalRawMouse);

        // 4. Driver disconnect releases background capture cleanly
        ctrl.SetWindowMinimized(false);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        ctrl.SetWindowFocused(false, recentInjectedOverlayClick: true);
        Assert.True(ctrl.IsInjectedOverlayBackgroundCaptured);

        ctrl.SetDriverConnected(false);
        Assert.False(ctrl.IsInjectedOverlayBackgroundCaptured);
        Assert.False(ctrl.IsInputCaptureActive);
        Assert.False(ctrl.IsCursorCaptured);
    }

    [Fact]
    public void CursorConfinementPolicy_ComputesPhysicalClientCenterPin_Across4kHiDpiAndNegativeMultiMonitor()
    {
        // 1. 4K HiDPI client area (3840x2160) -> exact 1x1 center pin (1920, 1080, 1921, 1081)
        var full4k = new ScreenRect(0, 0, 3840, 2160);
        Assert.True(CursorConfinementPolicy.TryComputeCenterPinRect(in full4k, out ScreenRect pin4k));
        Assert.Equal(new ScreenRect(1920, 1080, 1921, 1081), pin4k);

        // 2. Windowed client rect on left secondary monitor with negative X coordinates
        var negMonitor = new ScreenRect(-1920, 120, -320, 1020);
        Assert.True(CursorConfinementPolicy.TryComputeCenterPinRect(in negMonitor, out ScreenRect pinNeg));
        Assert.Equal(new ScreenRect(-1120, 570, -1119, 571), pinNeg);

        // 3. Invalid / zero-area / minimized client rects are rejected
        Assert.False(CursorConfinementPolicy.TryComputeCenterPinRect(new ScreenRect(100, 100, 100, 500), out _));
        Assert.False(CursorConfinementPolicy.TryComputeCenterPinRect(new ScreenRect(500, 100, 100, 500), out _));

        // 4. SDL logical center rect helper
        Assert.True(CursorConfinementPolicy.TryComputeSdlCenterRect(1600, 900, out int sx, out int sy, out int sw, out int sh));
        Assert.Equal((800, 450, 1, 1), (sx, sy, sw, sh));
        Assert.False(CursorConfinementPolicy.TryComputeSdlCenterRect(0, 900, out _, out _, out _, out _));
    }

    [Fact]
    public void CursorConfinementPolicy_DetectsOsOrSdlClipReset_WindowMoveResize_AndAllowsHiDpiRounding()
    {
        var client = new ScreenRect(200, 100, 2600, 1540); // 2400x1440 client, center = (1400, 820)
        Assert.True(CursorConfinementPolicy.TryComputeCenterPinRect(in client, out ScreenRect exactPin));

        Assert.True(CursorConfinementPolicy.IsClipRectValidForClient(in exactPin, in client));

        var sdlRoundedPin = new ScreenRect(1401, 819, 1403, 821);
        Assert.True(CursorConfinementPolicy.IsClipRectValidForClient(in sdlRoundedPin, in client));

        var fullScreenUnclipped = new ScreenRect(0, 0, 3840, 2160);
        Assert.False(CursorConfinementPolicy.IsClipRectValidForClient(in fullScreenUnclipped, in client));

        Assert.False(CursorConfinementPolicy.IsClipRectValidForClient(in client, in client));

        var movedClient = new ScreenRect(260, 100, 2660, 1540);
        Assert.False(CursorConfinementPolicy.IsClipRectValidForClient(in exactPin, in movedClient));

        var outsidePin = new ScreenRect(50, 50, 51, 51);
        Assert.False(CursorConfinementPolicy.IsClipRectValidForClient(in outsidePin, in client));
    }

    [Fact]
    public void CursorConfinementPolicy_DisablesClipCursorWhenHookActive_AndDegradesCleanlyWhenHookUnavailable()
    {
        // 1. When WH_MOUSE_LL physical mouse hook is active -> ALWAYS None (zero ClipCursor conflict with overlays)
        Assert.Equal(
            CursorConfinementTarget.None,
            CursorConfinementPolicy.ResolveTarget(
                shouldConfine: true,
                isWindowFocused: true,
                isSceneCompanionCaptured: false,
                isInjectedOverlayBackgroundCaptured: false,
                isPhysicalMouseHookActive: true));

        Assert.Equal(
            CursorConfinementTarget.None,
            CursorConfinementPolicy.ResolveTarget(
                shouldConfine: true,
                isWindowFocused: false,
                isSceneCompanionCaptured: true,
                isInjectedOverlayBackgroundCaptured: false,
                isPhysicalMouseHookActive: true));

        Assert.Equal(
            CursorConfinementTarget.None,
            CursorConfinementPolicy.ResolveTarget(
                shouldConfine: true,
                isWindowFocused: false,
                isSceneCompanionCaptured: false,
                isInjectedOverlayBackgroundCaptured: true,
                isPhysicalMouseHookActive: true));

        // 2. Fallback when WH_MOUSE_LL is unavailable (isPhysicalMouseHookActive == false):
        Assert.Equal(
            CursorConfinementTarget.MonocleWindow,
            CursorConfinementPolicy.ResolveTarget(
                shouldConfine: true,
                isWindowFocused: true,
                isSceneCompanionCaptured: false,
                isInjectedOverlayBackgroundCaptured: false,
                isPhysicalMouseHookActive: false));

        Assert.Equal(
            CursorConfinementTarget.ForegroundWindow,
            CursorConfinementPolicy.ResolveTarget(
                shouldConfine: true,
                isWindowFocused: false,
                isSceneCompanionCaptured: true,
                isInjectedOverlayBackgroundCaptured: false,
                isPhysicalMouseHookActive: false));

        Assert.Equal(
            CursorConfinementTarget.MonocleWindow,
            CursorConfinementPolicy.ResolveTarget(
                shouldConfine: true,
                isWindowFocused: false,
                isSceneCompanionCaptured: false,
                isInjectedOverlayBackgroundCaptured: true,
                isPhysicalMouseHookActive: false));

        Assert.Equal(
            CursorConfinementTarget.None,
            CursorConfinementPolicy.ResolveTarget(
                shouldConfine: false,
                isWindowFocused: true,
                isSceneCompanionCaptured: false,
                isInjectedOverlayBackgroundCaptured: false,
                isPhysicalMouseHookActive: false));

        Assert.Equal(
            CursorConfinementTarget.None,
            CursorConfinementPolicy.ResolveTarget(
                shouldConfine: true,
                isWindowFocused: false,
                isSceneCompanionCaptured: false,
                isInjectedOverlayBackgroundCaptured: false,
                isPhysicalMouseHookActive: false));
    }
}
