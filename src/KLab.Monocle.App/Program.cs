using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using KLab.Monocle.Core;
using SDL3;
using Valve.VR;
using Vortice;
using Vortice.WIC;
using WicPixelFormat = Vortice.WIC.PixelFormat;

namespace KLab.Monocle.App;

internal static partial class Program
{
    private const int AttachParentProcess = -1;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int dwProcessId);

    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                TryWriteCrashLog(ex);
            }
        };

        try
        {
            MonocleCliOptions options = MonocleCliOptions.Parse(args);
            if (options.Command != MonocleCommandKind.RunViewer)
            {
                if (!Console.IsOutputRedirected)
                {
                    AttachConsole(AttachParentProcess);
                }
                return RunSubcommand(options);
            }

            if (options.Headless && !Console.IsOutputRedirected)
            {
                AttachConsole(AttachParentProcess);
            }

            using var host = new MonocleHost(options);
            return host.Run();
        }
        catch (Exception ex)
        {
            TryWriteCrashLog(ex);
            throw;
        }
    }

    private static void TryWriteCrashLog(Exception ex)
    {
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local))
            {
                local = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            string dir = Path.Combine(local, "Monocle", "logs");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"crash-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.log");
            string content =
                $"TimeUtc: {DateTimeOffset.UtcNow:O}{Environment.NewLine}" +
                $"OS: {Environment.OSVersion.VersionString}{Environment.NewLine}" +
                $"Process: Monocle{Environment.NewLine}" +
                $"Exception:{Environment.NewLine}{ex}{Environment.NewLine}";
            File.WriteAllText(file, content);
        }
        catch
        {
            // Never mask the original exception if log writing fails.
        }
    }

    private static int RunSubcommand(MonocleCliOptions options)
    {
        switch (options.Command)
        {
            case MonocleCommandKind.ShowHelp:
                PrintHelp();
                return 0;

            case MonocleCommandKind.Driver:
                return MonocleRpcCli.RunDriverCommand(options);

            case MonocleCommandKind.Rpc:
                return MonocleRpcCli.RunRpcCommandAsync(options).GetAwaiter().GetResult();

            case MonocleCommandKind.VerifyUi:
            {
                string outTarget = string.IsNullOrWhiteSpace(options.VerifyUiOutputPath)
                    ? Path.Combine(Environment.CurrentDirectory, "monocle-v3-preview")
                    : options.VerifyUiOutputPath;
                if (outTarget.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    MonocleUiVerifier.RenderVerificationCollageToFile(outTarget);
                    Console.WriteLine($"UI verification collage written to {Path.GetFullPath(outTarget)}");
                }
                else
                {
                    MonocleUiVerifier.RenderV3PreviewSuiteToDirectory(outTarget);
                    Console.WriteLine($"V3 UI preview suite written to {Path.GetFullPath(outTarget)}");
                }
                return 0;
            }

            default:
                return 0;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            Monocle — Standalone SteamVR Virtual HMD & Dual Touch Controller Suite

            Usage:
              Monocle.exe [viewer options]
              Monocle.exe --headless [--sandbox] [--rpc-pipe <name>] [options]
              Monocle.exe driver <status|install|uninstall> [--driver-dir <path>] [--steamvr-path <path>]
              Monocle.exe rpc <command> [args] [--rpc-pipe <name>] [--timeout-ms <ms>]

            Viewer / Host Options:
              --sandbox               Launch inside an isolated SteamVR sandbox (zero host pollution)
              --sandbox-dir <path>    Use a specific directory for the isolated SteamVR sandbox
              --headless              Run without opening an SDL3 window (automation / CI host)
              --mode <test|experience> Run mode: windowed Test Bench (960x540, no focus grab) or Experience (default windowed: experience, headless: test)
              --vsync [on|off]        Enable or disable VSync (default: off, new-eye-frame driven low-latency)
              --max-fps <N>           Optional FPS cap (0 = automatic display/HMD cap, default: 0)
              --hz <45..240>          Virtual HMD refresh rate in Hz (default: 144)
              --shm <name>            Shared-memory region override (default: Local\MonocleDriverState)
              --rpc-pipe <name>       JSON-RPC 2.0 pipe name (default: monocle-rpc)
              --driver-dir <path>     Path to driver_monocle package directory
              --steamvr-path <path>   Explicit SteamVR runtime installation directory
              --bindings <path>       Optional JSON bindings/sensitivity configuration file
              --width <px>            Initial window width (default: 1600)
              --height <px>           Initial window height (default: 900)
              --display-width <px>    Per-eye virtual HMD width 640..7680 (default: 1920)
              --display-height <px>   Per-eye virtual HMD height 480..4320 (default: 1080)
              --hfov <deg>            Horizontal FOV in degrees (default: 100)

            RPC Commands:
              ping, state, step, wait-frames, aim-uv, aim-world, click, drag, scroll,
              set-input, set-mode, set-hmd, set-hand, capture, capture-burst, scene-input,
              set-perf, perf-telemetry, haptics, wait-haptic, record-start, record-stop,
              replay, reset, shutdown

            Interactive Controls (Windowed Mode, v14 symmetric bindings, customizable via Esc Settings Panel):
              Esc                     Toggle Monocle settings panel (releases mouse capture)
              W/A/S/D                 Left joystick movement (or direct room translation)
              Left Shift              Left joystick click (sprint, etc.)
              Up/Down/Left/Right      Right joystick 2D input
              R                       Hold for 360° mouse-driven active hand thumbstick
              Left Alt / G            Hold / Toggle Aim Mode (center reticle, chin-below hidden hand)
              Left Ctrl (+ MMB)       Hold for 3-axis wrist rotation (+ wheel Roll, + MMB reset)
              Tab / End               Switch active primary hand (zero-jump) / Reset pose
              Left / Right / Middle   Active Hand Trigger / Grip / Stick Click
              F / Wheel               Active Hand Trigger Touch / Joystick scroll
              Space / E               Right Hand A (stand-up) / B
              V / Q                   Left Hand X / Y
              F1 / F2                 Left System+Menu / Right Menu
              C / Z / PgUp / PgDn     Toggle Crouch / Toggle Prone / Height Up / Down
              F5 / F9 / F3 / F4       Controller Overlay / Release Mouse / Gamepad Stick / Hand Sway
              --verify-ui <path>      Render windowless offscreen UI collage PNG and exit
            """);
    }
}

internal sealed class MonocleHost : IMonocleAutomationHost, IPauseMenuCallbacks, IDisposable
{
    private static readonly string[] SteamVrProcessNames =
    [
        "vrserver",
        "vrcompositor",
        "vrmonitor",
        "vrdashboard",
        "vrwebhelper",
    ];

    private readonly MonocleCliOptions _options;
    private readonly DisplayConfig _displayConfig;
    private readonly MonocleBindingsConfig _bindings;
    private readonly string? _bindingsPersistPath;
    private readonly MonocleInputController _input;
    private readonly DriverLivenessTracker _livenessTracker = new(heartbeatTimeoutSeconds: 0.20);
    private readonly SteamVrLauncher _steamVrLauncher = new();
    private readonly MonoclePauseMenu _pauseMenu = new();
    private readonly TestBenchOverlayPanel _testBench = new();
    private readonly SceneInputProbeTracker _sceneInputProbe = new();
    private readonly MonoclePerfSimulator _perfSimulator = new();
    private readonly MonocleUpdateClient _updateClient = new();
    private readonly Stopwatch _uptimeClock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _calloutDismissCts = new();
    private readonly object _stateLock = new();
    private readonly object _vrLock = new();
    private readonly object _updateLock = new();
    private MonocleUpdateStatusSnapshot _updateStatus = MonocleUpdateStatusSnapshot.CreateIdle(MonocleUpdaterCore.GetCurrentAppVersion());
    private MonocleUpdateRelease? _latestRelease;
    private MonocleStagedUpdate? _stagedUpdate;
    private bool _updateOperationRunning;
    private bool _standbyLaunchHovered;
    private bool _wasDriverActiveForCalloutDismiss;
    private bool _wasDashboardActiveForCalloutDismiss;

    private CompiledSdlBindings _compiledBindings;
    private EventWaitHandle? _hostRunningEvent;
    private SteamVrSandbox? _sandbox;
    private HashSet<int>? _preExistingSteamVrPids;
    private MonocleSharedMemory? _sharedMemory;
    private MonocleAutomationServer? _automationServer;
    private MonocleViewportRenderer? _renderer;
    private Win32RawInputBridge? _rawInput;
    private Win32PhysicalMouseHook? _physicalMouseHook;
    private HeadlessD3D11FrameCapture? _headlessCapture;
    private HeadlessScenePumper? _headlessScenePumper;

    private bool _vrInitialized;
    private bool _vrIsSceneApp;
    private bool _vrBackgroundConnected;
    private double _nextOpenVrProbeSeconds;
    private bool _lastOpenVrDashboardKnown;
    private bool _lastOpenVrDashboardVisible;
    private uint _lastCheckedScenePid;
    private bool _appliedLiveTutorialSettings;
    private CVRCompositor? _compositor;
    private volatile bool _running = true;
    private bool _vsync;
    private bool _isDriverRegistered;
    private bool _steamVrPreRunning;
    private string _driverStatusText = string.Empty;
    private bool _disposed;

    // SDL3 windowed state
    private nint _window;
    private nint _hwnd;
    private nint _gamepad;
    private uint _gamepadInstanceId;
    private bool _relativeMouseActive;
    private bool _sdlMouseRectActive;
    private int _sdlMouseRectX;
    private int _sdlMouseRectY;
    private bool _cursorHidden;
    private bool _sdlInitialized;
    private bool _windowMinimized;
    private bool _windowHidden;
    private bool _windowOccluded;
    private bool _swapChainOccluded;
    private float _displayRefreshHz;
    private HighResFrameWaiter? _frameWaiter;
    private uint _userActivitySeq;
    private KeyMoveState _lastMoveState;
    private GamepadState _lastGamepadState;
    private MonocleRunMode _lastSyncedRunMode;

    private void MarkUserActivity() => Interlocked.Increment(ref _userActivitySeq);

    public MonocleHost(MonocleCliOptions options)
    {
        _options = options;
        _displayConfig = new DisplayConfig(
            RenderWidth: options.RenderWidth,
            RenderHeight: options.RenderHeight,
            HorizontalFovDegrees: options.HorizontalFovDegrees,
            RefreshRateHz: options.RefreshRateHz);

        _bindings = MonocleBindingsConfig.LoadOrCreateDefault(
            options.BindingsPath,
            options.Sandbox,
            out _bindingsPersistPath);
        _compiledBindings = new CompiledSdlBindings(_bindings);
        _vsync = options.VsyncSpecified ? options.Vsync : _bindings.Vsync;
        _bindings.Vsync = _vsync;

        _input = new MonocleInputController(_displayConfig, bindings: _bindings, runMode: options.Mode);
        _lastSyncedRunMode = options.Mode;
    }

    public int Run()
    {
        Console.CancelKeyPress += OnCancelKeyPress;
        try
        {
            SignalHostRunning();
            InitializeSandboxAndTransport();
            StartAutomationServer();

            if (_options.Headless)
            {
                TryInitializeOpenVr();
                return RunHeadlessLoop();
            }

            // Windowed mode never calls OpenVR.Init / OpenVR.Shutdown so SteamVR is never auto-launched.
            return RunWindowedLoop();
        }
        finally
        {
            Console.CancelKeyPress -= OnCancelKeyPress;
        }
    }

    private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
    {
        e.Cancel = true;
        _running = false;
    }

    private void SignalHostRunning()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        _hostRunningEvent = new EventWaitHandle(
            initialState: true,
            EventResetMode.ManualReset,
            ShmConstants.HostRunningEventName);
        _hostRunningEvent.Set();
    }

    private void InitializeSandboxAndTransport()
    {
        _steamVrPreRunning = IsVrServerRunning();

        string? effectiveShm = _options.ShmName;
        if (_options.Sandbox)
        {
            _preExistingSteamVrPids = SnapshotSteamVrPids();
            _sandbox = SteamVrSandbox.Create(
                driverDirectory: _options.ResolveDriverDirectory(),
                steamVrRuntimePath: _options.SteamVrPath,
                displayConfig: _displayConfig,
                pipeName: _options.DriverPipe,
                shmName: effectiveShm,
                sandboxRootDirectory: _options.SandboxDirectory);

            foreach (KeyValuePair<string, string> kv in _sandbox.BuildEnvironmentVariables())
            {
                Environment.SetEnvironmentVariable(kv.Key, kv.Value);
            }
            effectiveShm = _sandbox.DriverShmName;
            _isDriverRegistered = true;
            _driverStatusText = "沙盒模式：驱动配置已隔离，不修改宿主机";
        }
        else
        {
            SteamVrTutorialSettings.EnsureSuppressedOnDisk();
            EnsureHostDriverRegistered();
        }

        _sharedMemory = MonocleSharedMemory.OpenOrCreateNamed(effectiveShm, initializeHeader: true);
        _sharedMemory.WriteDesiredDisplayConfig(_displayConfig);
        MonocleSnapshot initial = _input.GetSnapshot();
        _sharedMemory.WriteHostState(in initial, userActivitySeq: Volatile.Read(ref _userActivitySeq));
    }

    private void EnsureHostDriverRegistered()
    {
        try
        {
            string driverDir = _options.ResolveDriverDirectory();
            DriverRegistrationCheckResult reg = DriverInstaller.EnsureDriverRegistered(
                driverDirectory: driverDir,
                steamVrRuntimePath: _options.SteamVrPath);
            _isDriverRegistered = reg.IsRegistered;
            _driverStatusText = FormatRegistrationStatus(reg);
        }
        catch (Exception ex)
        {
            _isDriverRegistered = false;
            _driverStatusText = $"驱动注册检查失败：{ex.Message}";
        }
    }

    private static string FormatRegistrationStatus(DriverRegistrationCheckResult reg) => reg.Status switch
    {
        DriverRegistrationStatus.AlreadyRegistered => $"驱动已就绪：{reg.DriverDirectory}",
        DriverRegistrationStatus.RegisteredNow => $"已自动注册驱动：{reg.DriverDirectory}",
        DriverRegistrationStatus.StalePathUpdated => $"已自动修复旧驱动路径：{reg.DriverDirectory}",
        DriverRegistrationStatus.VrPathRegMissing => "未找到 SteamVR (vrpathreg.exe)，请确认已安装 SteamVR",
        DriverRegistrationStatus.DriverDirMissing => $"未找到驱动清单：{reg.DriverDirectory}",
        _ => reg.Message,
    };

    private void StartAutomationServer()
    {
        string pipeName = _options.RpcPipe
            ?? Environment.GetEnvironmentVariable(MonocleAutomationServer.PipeEnvVar)
            ?? MonocleAutomationServer.DefaultPipeName;

        _automationServer = new MonocleAutomationServer(this, pipeName);
        _automationServer.Start();
    }

    private bool TryInitializeOpenVr()
    {
        lock (_vrLock)
        {
            if (_vrInitialized) return true;
            try
            {
                EVRInitError err = EVRInitError.None;
                CVRSystem? sceneSys = OpenVR.Init(ref err, EVRApplicationType.VRApplication_Scene);
                if (err == EVRInitError.None && sceneSys is not null)
                {
                    _vrInitialized = true;
                    _vrIsSceneApp = true;
                    _compositor = OpenVR.Compositor;
                    return true;
                }

                err = EVRInitError.None;
                CVRSystem? sys = OpenVR.Init(ref err, EVRApplicationType.VRApplication_Overlay);
                if (err == EVRInitError.None && sys is not null)
                {
                    _vrInitialized = true;
                    _vrIsSceneApp = false;
                    _compositor = OpenVR.Compositor;
                    return true;
                }
            }
            catch
            {
                // OpenVR runtime may not be present; headless mode does not retry or relaunch SteamVR.
            }
            return false;
        }
    }

    private CVRCompositor? GetCompositor()
    {
        lock (_vrLock)
        {
            if (_vrInitialized && _compositor is null)
            {
                _compositor = OpenVR.Compositor;
            }
            return _compositor;
        }
    }

    private int RunHeadlessLoop()
    {
        _headlessCapture = new HeadlessD3D11FrameCapture(_displayConfig, GetCompositor, GetTelemetry);
        if (_vrIsSceneApp)
        {
            _headlessScenePumper = new HeadlessScenePumper(
                GetCompositor,
                _sceneInputProbe,
                _perfSimulator,
                _displayConfig.RefreshRateHz);
            _headlessScenePumper.Start();
        }

        double targetHz = _options.MaxFps > 0 ? _options.MaxFps : Math.Clamp(_options.RefreshRateHz, 45f, 240f);
        double targetFrameSec = 1.0 / targetHz;

        double lastTime = _uptimeClock.Elapsed.TotalSeconds;
        bool wasDriverOnline = false;

        while (_running)
        {
            double frameStart = _uptimeClock.Elapsed.TotalSeconds;
            float dt = (float)Math.Clamp(frameStart - lastTime, 0.0005, 0.1);
            lastTime = frameStart;

            MonocleSnapshot snap;
            lock (_stateLock)
            {
                snap = _input.Step(dt, KeyMoveState.Empty);
            }
            _sharedMemory?.WriteHostState(in snap, userActivitySeq: Volatile.Read(ref _userActivitySeq));

            // Track driver liveness; if driver drops offline, stop pumping and never re-call OpenVR.Init.
            MonocleTelemetrySnapshot telemetry = EvaluateTelemetry(frameStart);
            ProbeSteamVrSceneAndDashboard(frameStart, in telemetry, out bool dashboardActive);
            lock (_stateLock)
            {
                _input.SetDriverConnected(telemetry.IsDriverActive);
                _input.SetDashboardOrHomeActive(dashboardActive);
            }
            UpdateSteamVrCalloutDismissal(telemetry.IsDriverActive, dashboardActive);
            if (telemetry.IsDriverActive)
            {
                wasDriverOnline = true;
            }
            else if (wasDriverOnline)
            {
                wasDriverOnline = false;
                _headlessScenePumper?.RequestStop();
            }

            if (_headlessScenePumper is null)
            {
                _perfSimulator.RecordFrameOnly(dt * 1000.0, _displayConfig.RefreshRateHz);
            }

            double elapsed = _uptimeClock.Elapsed.TotalSeconds - frameStart;
            double remainingMs = (targetFrameSec - elapsed) * 1000.0;
            if (remainingMs >= 2.0)
            {
                Thread.Sleep((int)(remainingMs - 1.0));
            }
            else if (remainingMs > 0.05)
            {
                Thread.SpinWait(128);
            }
        }

        return 0;
    }

    private string FormatWindowTitle(MonocleRunMode mode) =>
        (mode, _options.Sandbox) switch
        {
            (MonocleRunMode.Test, true) => "Monocle [Test Bench] [Sandbox]",
            (MonocleRunMode.Test, false) => "Monocle [Test Bench]",
            (_, true) => "Monocle [Sandbox]",
            _ => "Monocle",
        };

    private void SyncRunModeWindowAndHooks(MonocleRunMode currentMode)
    {
        if (currentMode == _lastSyncedRunMode)
        {
            return;
        }

        _lastSyncedRunMode = currentMode;
        if (_window != nint.Zero)
        {
            SDL.SetWindowTitle(_window, FormatWindowTitle(currentMode));
        }

        if (currentMode == MonocleRunMode.Experience)
        {
            if (_rawInput is null)
            {
                InitializeRawInputBridge();
            }
            if (_physicalMouseHook is null)
            {
                InitializePhysicalMouseHook();
            }
        }

        SyncRawInputForwarding();
        SyncMouseCaptureAndCursor();
    }

    private int RunWindowedLoop()
    {
        if (!SDL.Init(SDL.InitFlags.Video | SDL.InitFlags.Gamepad))
        {
            throw new InvalidOperationException($"SDL.Init failed: {SDL.GetError()}");
        }
        _sdlInitialized = true;

        string title = FormatWindowTitle(_options.Mode);
        _window = SDL.CreateWindow(
            title,
            _options.WindowWidth,
            _options.WindowHeight,
            SDL.WindowFlags.HighPixelDensity | SDL.WindowFlags.Resizable);

        if (_window == nint.Zero)
        {
            throw new InvalidOperationException($"SDL.CreateWindow failed: {SDL.GetError()}");
        }

        ApplyWindowIcon(_window);

        uint windowProps = SDL.GetWindowProperties(_window);
        nint hwnd = SDL.GetPointerProperty(windowProps, SDL.Props.WindowWin32HWNDPointer, nint.Zero);
        if (hwnd == nint.Zero)
        {
            throw new InvalidOperationException("Failed to retrieve Win32 HWND from SDL3 window properties.");
        }
        _hwnd = hwnd;

        SDL.GetWindowSizeInPixels(_window, out int pxW, out int pxH);
        float scale = SDL.GetWindowDisplayScale(_window);
        if (scale <= 0f) scale = 1f;

        _renderer = new MonocleViewportRenderer(hwnd, pxW, pxH, scale);
        _frameWaiter = new HighResFrameWaiter();
        _displayRefreshHz = QueryWindowDisplayRefreshHz();
        SyncWindowVisibilityFlags();
        if (_options.Mode == MonocleRunMode.Experience)
        {
            InitializeRawInputBridge();
            InitializePhysicalMouseHook();
        }
        AttachInitialGamepad();
        SyncMouseCaptureAndCursor();
        StartBackgroundUpdateCheckIfEnabled();

        double lastTime = _uptimeClock.Elapsed.TotalSeconds;
        double fpsWindowStart = lastTime;
        double nextVrServerProbe = lastTime + 1.0;
        double nextOcclusionProbe = lastTime;
        ulong lastPresentedEyeFrameCount = 0;
        double lastPresentTimeSeconds = double.NegativeInfinity;
        uint lastRenderedActivitySeq = 0;
        bool lastRenderedMenuOpen = false;
        bool lastRenderedDriverOnline = false;
        HudOverlayStateFingerprint lastRenderedUiFingerprint = default;
        bool hasRenderedUiFingerprint = false;
        int fpsFrames = 0;
        float currentFps = 0f;
        float smoothedFrameMs = 0f;

        while (_running)
        {
            double frameStart = _uptimeClock.Elapsed.TotalSeconds;

            while (SDL.PollEvent(out SDL.Event ev))
            {
                HandleSdlEvent(in ev);
            }

            _rawInput?.PumpMessages();

            if (!_running) break;

            float dt = (float)Math.Clamp(frameStart - lastTime, 0.0001, 0.1);
            lastTime = frameStart;

            MonocleTelemetrySnapshot telemetry = EvaluateTelemetry(frameStart);

            if (telemetry.IsDriverActive)
            {
                _steamVrPreRunning = false;
                _steamVrLauncher.ResetCooldown();
                _standbyLaunchHovered = false;
            }
            else if (_steamVrPreRunning && frameStart >= nextVrServerProbe)
            {
                _steamVrPreRunning = IsVrServerRunning();
                nextVrServerProbe = frameStart + 1.0;
            }

            ProbeSteamVrSceneAndDashboard(frameStart, in telemetry, out bool dashboardActive);

            bool shouldRaiseForLaunch = false;
            bool isLaunching = _steamVrLauncher.IsLaunching(frameStart);
            bool isInputCaptureActive;
            bool recentInjectedClick = _physicalMouseHook?.HasRecentInjectedMouseButton(MonocleInputController.InjectedOverlayClickWindowMs) ?? false;
            lock (_stateLock)
            {
                bool wasConnected = _input.IsDriverConnected;
                if (telemetry.IsDriverActive && !wasConnected && _input.IsLaunchCapturePending)
                {
                    if (!_pauseMenu.IsOpen)
                    {
                        shouldRaiseForLaunch = !_input.IsWindowFocused;
                        if (shouldRaiseForLaunch)
                        {
                            _input.SetWindowFocused(true);
                        }
                    }
                }
                else if (!telemetry.IsDriverActive && _input.IsLaunchCapturePending && !isLaunching)
                {
                    _input.CancelLaunchCapture();
                }

                _input.SetDriverConnected(telemetry.IsDriverActive);
                _input.SetDashboardOrHomeActive(dashboardActive);
                bool fgIsSceneApp = telemetry.IsDriverActive && !_pauseMenu.IsOpen && !_windowMinimized && IsForegroundSteamVrSceneApp();
                _input.SetSceneCompanionFocused(fgIsSceneApp, recentInjectedClick);
                if (telemetry.IsDriverActive && !wasConnected && !_pauseMenu.IsOpen && _input.IsInputCaptureActive &&
                    _input.RunMode == MonocleRunMode.Experience)
                {
                    _input.CaptureCursor();
                }
                isInputCaptureActive = _input.IsInputCaptureActive;
            }

            if (shouldRaiseForLaunch && _window != nint.Zero)
            {
                SDL.RaiseWindow(_window);
            }

            SyncRawInputForwarding();
            SyncMouseCaptureAndCursor();

            bool menuOpen = _pauseMenu.IsOpen;
            KeyMoveState moveState = menuOpen ? KeyMoveState.Empty : ReadKeyboardMoveState();
            GamepadState gamepadState = menuOpen ? GamepadState.Disconnected : ReadGamepadState();

            if (moveState != _lastMoveState || gamepadState != _lastGamepadState ||
                moveState != KeyMoveState.Empty)
            {
                MarkUserActivity();
                _lastMoveState = moveState;
                _lastGamepadState = gamepadState;
            }

            MonocleSnapshot snapshot;
            lock (_stateLock)
            {
                snapshot = _input.Step(dt, moveState, gamepadState);
            }

            SyncRunModeWindowAndHooks(snapshot.RunMode);
            _sharedMemory?.WriteHostState(in snapshot, userActivitySeq: Volatile.Read(ref _userActivitySeq));

            UpdateSteamVrCalloutDismissal(telemetry.IsDriverActive, dashboardActive);

            ForwardHapticsToGamepad();
            SyncMouseCaptureAndCursor();

            float instMs = dt * 1000f;
            smoothedFrameMs = smoothedFrameMs <= 0f ? instMs : smoothedFrameMs * 0.92f + instMs * 0.08f;

            uint currentActivitySeq = Volatile.Read(ref _userActivitySeq);
            HudOverlayStateFingerprint currentUiFingerprint = HudOverlayStateFingerprint.FromSnapshot(in snapshot, gamepadState.Connected);
            bool hasLiveEyeFrame = telemetry.IsDriverActive && telemetry.SharedTextureHandle != 0 && telemetry.PresentFrameCount > 0;
            bool hasNewEyeFrame = hasLiveEyeFrame && telemetry.PresentFrameCount != lastPresentedEyeFrameCount;
            bool hasUiStateChanged = menuOpen ||
                !hasRenderedUiFingerprint ||
                currentUiFingerprint != lastRenderedUiFingerprint ||
                currentActivitySeq != lastRenderedActivitySeq ||
                menuOpen != lastRenderedMenuOpen ||
                telemetry.IsDriverActive != lastRenderedDriverOnline;
            double secondsSinceLastPresent = double.IsFinite(lastPresentTimeSeconds)
                ? Math.Max(0.0, frameStart - lastPresentTimeSeconds)
                : double.PositiveInfinity;

            var pacingInput = new FramePacingInput(
                VsyncEnabled: _vsync,
                ExplicitMaxFps: _options.MaxFps,
                DisplayRefreshHz: _displayRefreshHz,
                VirtualHmdRefreshHz: _displayConfig.RefreshRateHz,
                IsWindowMinimizedOrHidden: _windowMinimized || _windowHidden,
                IsSwapChainOccluded: _swapChainOccluded || _windowOccluded,
                IsDriverActive: telemetry.IsDriverActive,
                IsInputCaptureActive: isInputCaptureActive,
                HasLiveEyeFrame: hasLiveEyeFrame,
                HasNewEyeFrame: hasNewEyeFrame,
                HasUiStateChanged: hasUiStateChanged,
                SecondsSinceLastPresent: secondsSinceLastPresent);
            FramePacingDecision pacing = ViewportFramePacer.Evaluate(in pacingInput);

            if (pacing.ShouldRenderViewport)
            {
                var menuContext = new PauseMenuContext(
                    Snapshot: snapshot,
                    DisplayConfig: _displayConfig,
                    Telemetry: telemetry,
                    IsDriverOnline: telemetry.IsDriverActive,
                    SteamVrPreRunning: _steamVrPreRunning,
                    IsDriverRegistered: _isDriverRegistered,
                    IsSandbox: _options.Sandbox,
                    DriverStatusText: _driverStatusText,
                    Bindings: _bindings,
                    Vsync: _vsync,
                    UpdateStatus: GetUpdateStatusSnapshot(),
                    IsSteamVrLaunching: _steamVrLauncher.IsLaunching(frameStart),
                    IsLaunchButtonHovered: _standbyLaunchHovered && !telemetry.IsDriverActive,
                    CurrentFps: currentFps);

                _perfSimulator.ExecuteD3D11Frame(
                    _renderer.Device,
                    _renderer.DeviceContext,
                    instMs,
                    _displayConfig.RefreshRateHz,
                    out _);

                PerfSimulationProfile activePerf = _perfSimulator.ActiveProfile;
                PerfTelemetrySnapshot perfTelemetry = _perfSimulator.GetTelemetry(_displayConfig);

                _swapChainOccluded = _renderer.RenderFrame(
                    in menuContext,
                    _pauseMenu,
                    frameStart,
                    currentFps,
                    smoothedFrameMs,
                    gamepadState.Connected,
                    _testBench,
                    activePerf,
                    perfTelemetry);

                double now = _uptimeClock.Elapsed.TotalSeconds;
                lastPresentTimeSeconds = now;
                if (hasLiveEyeFrame)
                {
                    lastPresentedEyeFrameCount = telemetry.PresentFrameCount;
                }
                lastRenderedActivitySeq = currentActivitySeq;
                lastRenderedMenuOpen = menuOpen;
                lastRenderedDriverOnline = telemetry.IsDriverActive;
                lastRenderedUiFingerprint = currentUiFingerprint;
                hasRenderedUiFingerprint = true;

                fpsFrames++;
                if (now - fpsWindowStart >= 0.5)
                {
                    currentFps = (float)(fpsFrames / (now - fpsWindowStart));
                    fpsFrames = 0;
                    fpsWindowStart = now;
                }
            }
            else
            {
                double now = _uptimeClock.Elapsed.TotalSeconds;
                if (pacing.ShouldProbeOcclusion && now >= nextOcclusionProbe)
                {
                    _swapChainOccluded = _renderer.TestSwapChainOccluded();
                    if (!_swapChainOccluded)
                    {
                        _windowOccluded = false;
                    }
                    nextOcclusionProbe = now + 0.1;
                }

                // Reset render-FPS window while hidden/minimized/occluded so HUD reflects real rendered FPS upon restore.
                fpsFrames = 0;
                fpsWindowStart = now;
            }

            PaceWindowedFrame(frameStart, pacing);
        }

        if (_window != nint.Zero)
        {
            SDL.SetWindowMouseRect(_window, nint.Zero);
            SDL.SetWindowRelativeMouseMode(_window, false);
            SDL.ShowCursor();
        }
        return 0;
    }

    private void SyncWindowVisibilityFlags()
    {
        if (_window == nint.Zero)
        {
            return;
        }

        SDL.WindowFlags flags = SDL.GetWindowFlags(_window);
        _windowMinimized = (flags & SDL.WindowFlags.Minimized) != 0;
        _windowHidden = (flags & SDL.WindowFlags.Hidden) != 0;
        _windowOccluded = (flags & SDL.WindowFlags.Occluded) != 0;
    }

    private float QueryWindowDisplayRefreshHz()
    {
        if (_window == nint.Zero)
        {
            return 0f;
        }

        try
        {
            uint displayId = SDL.GetDisplayForWindow(_window);
            if (displayId == 0u)
            {
                return 0f;
            }

            SDL.DisplayMode? mode = SDL.GetCurrentDisplayMode(displayId);
            if (mode is { RefreshRate: > 1f } valid && float.IsFinite(valid.RefreshRate))
            {
                return valid.RefreshRate;
            }
        }
        catch
        {
            // Fallback to ViewportFramePacer default when display query is unavailable.
        }

        return 0f;
    }

    private void PaceWindowedFrame(double frameStartSeconds, in FramePacingDecision pacing)
    {
        double targetSec = pacing.TargetFrameSeconds;
        if (!double.IsFinite(targetSec) || targetSec <= 0.0)
        {
            return;
        }

        double remainingSec = targetSec - (_uptimeClock.Elapsed.TotalSeconds - frameStartSeconds);
        if (remainingSec <= 0.0)
        {
            return;
        }

        double sleepMs = ViewportFramePacer.ComputeSleepMilliseconds(
            remainingSec,
            pacing.AllowPrecisionSpinWait);
        if (sleepMs >= 0.5)
        {
            if (_frameWaiter is not null)
            {
                _frameWaiter.WaitMilliseconds(sleepMs);
            }
            else if (sleepMs >= 1.0)
            {
                Thread.Sleep((int)sleepMs);
            }
        }

        if (pacing.AllowPrecisionSpinWait)
        {
            while (_uptimeClock.Elapsed.TotalSeconds - frameStartSeconds < targetSec)
            {
                Thread.SpinWait(32);
            }
        }
    }

    private MonocleTelemetrySnapshot EvaluateTelemetry(double nowSeconds)
    {
        MonocleTelemetrySnapshot raw = _sharedMemory?.ReadTelemetry() ?? default;
        lock (_stateLock)
        {
            return _livenessTracker.Evaluate(in raw, nowSeconds);
        }
    }

    private void OpenPauseMenu(PauseMenuTab? tab = null)
    {
        _pauseMenu.Open(tab);
        bool wasFocused;
        lock (_stateLock)
        {
            wasFocused = _input.IsWindowFocused;
            _input.ReleaseCapture();
            _input.ClearTransientInputs();
        }
        SyncRawInputForwarding();
        SyncMouseCaptureAndCursor();
        if (!wasFocused && _window != nint.Zero)
        {
            SDL.RaiseWindow(_window);
        }
    }

    private void ClosePauseMenuAndResume()
    {
        _pauseMenu.Close();
        lock (_stateLock)
        {
            _input.ClearTransientInputs();
            if (_input.IsDriverConnected && _input.IsWindowFocused && _input.RunMode == MonocleRunMode.Experience)
            {
                _input.CaptureCursor();
            }
        }
        _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        SyncRawInputForwarding();
        SyncMouseCaptureAndCursor();
    }

    private void HandleSdlEvent(in SDL.Event ev)
    {
        switch ((SDL.EventType)ev.Type)
        {
            case SDL.EventType.Quit:
            case SDL.EventType.WindowCloseRequested:
                _running = false;
                break;

            case SDL.EventType.WindowResized:
            case SDL.EventType.WindowPixelSizeChanged:
            case SDL.EventType.WindowDisplayScaleChanged:
                if (_window != nint.Zero && _renderer is not null)
                {
                    SDL.GetWindowSizeInPixels(_window, out int pxW, out int pxH);
                    float scale = SDL.GetWindowDisplayScale(_window);
                    if (scale <= 0f) scale = 1f;
                    if (pxW > 0 && pxH > 0)
                    {
                        _renderer.Resize(pxW, pxH, scale);
                    }
                    _displayRefreshHz = QueryWindowDisplayRefreshHz();
                }
                break;

            case SDL.EventType.WindowDisplayChanged:
            case SDL.EventType.WindowMoved:
                _displayRefreshHz = QueryWindowDisplayRefreshHz();
                break;

            case SDL.EventType.WindowRestored:
                _windowMinimized = false;
                _windowHidden = false;
                _windowOccluded = false;
                _swapChainOccluded = false;
                _displayRefreshHz = QueryWindowDisplayRefreshHz();
                lock (_stateLock)
                {
                    _input.SetWindowMinimized(false);
                }
                break;

            case SDL.EventType.WindowShown:
            case SDL.EventType.WindowExposed:
                _windowHidden = false;
                _windowOccluded = false;
                _swapChainOccluded = false;
                break;

            case SDL.EventType.WindowHidden:
                _windowHidden = true;
                break;

            case SDL.EventType.WindowOccluded:
                _windowOccluded = true;
                break;

            case SDL.EventType.WindowFocusGained:
                _windowMinimized = false;
                _windowHidden = false;
                _windowOccluded = false;
                _swapChainOccluded = false;
                lock (_stateLock)
                {
                    _input.SetWindowMinimized(false);
                    _input.SetWindowFocused(true);
                    if (_input.IsDriverConnected && !_pauseMenu.IsOpen && _input.RunMode == MonocleRunMode.Experience)
                    {
                        _input.CaptureCursor();
                    }
                }
                SyncRawInputForwarding();
                SyncMouseCaptureAndCursor();
                break;

            case SDL.EventType.WindowFocusLost:
            case SDL.EventType.WindowMinimized:
                bool isMinimized = (SDL.EventType)ev.Type == SDL.EventType.WindowMinimized;
                if (isMinimized)
                {
                    _windowMinimized = true;
                }
                bool recentInjectedClick = !isMinimized &&
                    (_physicalMouseHook?.HasRecentInjectedMouseButton(MonocleInputController.InjectedOverlayClickWindowMs) ?? false);
                lock (_stateLock)
                {
                    if (isMinimized)
                    {
                        _input.SetWindowMinimized(true);
                    }
                    bool fgIsSceneApp = !isMinimized && !_pauseMenu.IsOpen && _input.IsDriverConnected && IsForegroundSteamVrSceneApp();
                    _input.SetSceneCompanionFocused(fgIsSceneApp, recentInjectedClick);
                    _input.SetWindowFocused(false, recentInjectedClick);
                }
                SyncRawInputForwarding();
                SyncMouseCaptureAndCursor();
                break;

            case SDL.EventType.WindowMouseEnter:
                lock (_stateLock)
                {
                    _input.SetPointerInsideViewport(true);
                }
                break;

            case SDL.EventType.WindowMouseLeave:
                lock (_stateLock)
                {
                    _input.SetPointerInsideViewport(false);
                }
                break;

            case SDL.EventType.MouseMotion:
                HandleMouseMotion(ev.Motion);
                break;

            case SDL.EventType.MouseButtonDown:
                HandleMouseButton(ev.Button.Button, ev.Button.X, ev.Button.Y, down: true);
                break;

            case SDL.EventType.MouseButtonUp:
                HandleMouseButton(ev.Button.Button, ev.Button.X, ev.Button.Y, down: false);
                break;

            case SDL.EventType.MouseWheel:
                if (IsRawMouseControlActive())
                {
                    break;
                }
                MarkUserActivity();
                if (_pauseMenu.IsOpen)
                {
                    _pauseMenu.OnMouseWheel(ev.Wheel.Y);
                }
                else
                {
                    SDL.Keymod wheelMods = SDL.GetModState();
                    bool ctrl = (wheelMods & SDL.Keymod.Ctrl) != 0;
                    bool alt = (wheelMods & SDL.Keymod.Alt) != 0;
                    lock (_stateLock)
                    {
                        _input.ApplyMouseWheel(ev.Wheel.Y, ctrl, alt);
                    }
                }
                break;

            case SDL.EventType.KeyDown:
                if (!ev.Key.Repeat)
                {
                    bool altHeld = (SDL.GetModState() & SDL.Keymod.Alt) != 0;
                    HandleKeyDown(ev.Key.Scancode, altHeld);
                }
                break;

            case SDL.EventType.KeyUp:
                HandleKeyUp(ev.Key.Scancode);
                break;

            case SDL.EventType.GamepadAdded:
                if (_gamepad == nint.Zero)
                {
                    nint pad = SDL.OpenGamepad(ev.GDevice.Which);
                    if (pad != nint.Zero)
                    {
                        _gamepad = pad;
                        _gamepadInstanceId = ev.GDevice.Which;
                    }
                }
                break;

            case SDL.EventType.GamepadRemoved:
                if (_gamepad != nint.Zero && ev.GDevice.Which == _gamepadInstanceId)
                {
                    SDL.CloseGamepad(_gamepad);
                    _gamepad = nint.Zero;
                    _gamepadInstanceId = 0;
                    AttachInitialGamepad();
                }
                break;
        }
    }

    private (float LogicalX, float LogicalY) ToLogicalPoint(float windowX, float windowY)
    {
        if (_renderer is null || _window == nint.Zero)
        {
            return (windowX, windowY);
        }

        SDL.GetWindowSize(_window, out int winW, out int winH);
        float logicalX = winW > 0 ? windowX * (_renderer.PixelWidth / (float)winW) / _renderer.DisplayScale : windowX;
        float logicalY = winH > 0 ? windowY * (_renderer.PixelHeight / (float)winH) / _renderer.DisplayScale : windowY;
        return (logicalX, logicalY);
    }

    private bool IsRawMouseControlActive()
    {
        if (_rawInput is not { IsAvailable: true } || _pauseMenu.IsOpen)
        {
            return false;
        }

        lock (_stateLock)
        {
            return _input.ShouldUsePhysicalRawMouse;
        }
    }

    private void HandleMouseMotion(SDL.MouseMotionEvent motion)
    {
        if (IsRawMouseControlActive())
        {
            return;
        }

        if (MathF.Abs(motion.XRel) > 0f || MathF.Abs(motion.YRel) > 0f)
        {
            MarkUserActivity();
        }
        (float logicalX, float logicalY) = ToLogicalPoint(motion.X, motion.Y);
        if (_pauseMenu.IsOpen)
        {
            _pauseMenu.OnMouseMove(logicalX, logicalY, _bindings, this);
            return;
        }

        bool isConnected;
        bool isTestMode;
        bool testBenchHandled = false;
        lock (_stateLock)
        {
            _input.SetPointerInsideViewport(true);
            isConnected = _input.IsDriverConnected;
            isTestMode = _input.RunMode == MonocleRunMode.Test;
            if (isTestMode)
            {
                testBenchHandled = _testBench.OnMouseMove(
                    logicalX,
                    logicalY,
                    _input,
                    _perfSimulator.ActiveProfile,
                    p => _perfSimulator.SetProfile(p));
            }
        }

        if (testBenchHandled)
        {
            MarkUserActivity();
            return;
        }

        if (!isConnected)
        {
            _standbyLaunchHovered = HitTestStandbyLaunchButton(logicalX, logicalY);
            return;
        }

        if (isTestMode)
        {
            return;
        }

        lock (_stateLock)
        {
            _input.ApplyMouseDelta(motion.XRel, motion.YRel, altHeld: false);
        }
    }

    private void HandleMouseButton(byte button, float windowX, float windowY, bool down)
    {
        if (IsRawMouseControlActive())
        {
            return;
        }

        MarkUserActivity();
        (float logicalX, float logicalY) = ToLogicalPoint(windowX, windowY);
        if (_pauseMenu.IsOpen)
        {
            if (down)
            {
                _pauseMenu.OnMouseButtonDown(button, logicalX, logicalY, _bindings, this);
            }
            else
            {
                _pauseMenu.OnMouseButtonUp(button, _bindings, this);
            }
            SyncMouseCaptureAndCursor();
            return;
        }

        bool isConnected;
        bool isTestMode;
        bool testBenchConsumed = false;
        MonocleRunMode modeAfterClick = MonocleRunMode.Experience;
        lock (_stateLock)
        {
            isConnected = _input.IsDriverConnected;
            isTestMode = _input.RunMode == MonocleRunMode.Test;
            if (isTestMode)
            {
                if (down && button == SDL.ButtonLeft)
                {
                    testBenchConsumed = _testBench.OnMouseButtonDown(
                        logicalX,
                        logicalY,
                        _input,
                        _perfSimulator.ActiveProfile,
                        p => _perfSimulator.SetProfile(p));
                }
                else if (!down && button == SDL.ButtonLeft)
                {
                    _testBench.OnMouseButtonUp();
                    testBenchConsumed = _testBench.ContainsPoint(logicalX, logicalY);
                }
                modeAfterClick = _input.RunMode;
            }
        }

        if (testBenchConsumed)
        {
            SyncRunModeWindowAndHooks(modeAfterClick);
            SyncMouseCaptureAndCursor();
            return;
        }

        if (!isConnected)
        {
            if (down)
            {
                _standbyLaunchHovered = HitTestStandbyLaunchButton(logicalX, logicalY);
                if (button == SDL.ButtonLeft && _standbyLaunchHovered && !_options.Sandbox)
                {
                    double nowSec = _uptimeClock.Elapsed.TotalSeconds;
                    bool launched = _steamVrLauncher.TryLaunch(nowSec, out string status);
                    _driverStatusText = status;
                    if (launched || _steamVrLauncher.IsLaunching(nowSec))
                    {
                        _standbyLaunchHovered = false;
                        if (!isTestMode)
                        {
                            lock (_stateLock)
                            {
                                _input.BeginLaunchCapture();
                            }
                        }
                    }
                }
            }
            else
            {
                _standbyLaunchHovered = HitTestStandbyLaunchButton(logicalX, logicalY);
            }
            SyncMouseCaptureAndCursor();
            return;
        }

        if (isTestMode)
        {
            return;
        }

        bool persistConfigChange = false;
        lock (_stateLock)
        {
            if (down && button == SDL.ButtonLeft && !_input.IsCursorCaptured && _input.RunMode == MonocleRunMode.Experience)
            {
                _input.CaptureCursor();
            }
            if (down)
            {
                persistConfigChange = DispatchCompiledActionDown(SdlInputBinding.FromMouse(button));
            }
            else
            {
                DispatchCompiledActionUp(SdlInputBinding.FromMouse(button));
            }
        }
        if (persistConfigChange)
        {
            PersistBindingsIfConfigured();
        }
        SyncRawInputForwarding();
        SyncMouseCaptureAndCursor();
    }

    private void HandleKeyDown(SDL.Scancode scancode, bool altHeld)
    {
        MarkUserActivity();
        SdlInputBinding keyInput = SdlInputBinding.FromKey(scancode);

        if (_pauseMenu.IsOpen)
        {
            if (_pauseMenu.IsRebinding)
            {
                _pauseMenu.OnKeyDown(scancode, _bindings, this);
                SyncMouseCaptureAndCursor();
                return;
            }

            if (scancode == SDL.Scancode.Escape || Matches(_compiledBindings.TogglePauseMenu, keyInput))
            {
                ClosePauseMenuAndResume();
                return;
            }

            SyncMouseCaptureAndCursor();
            return;
        }

        // Alt+Tab and Windows keys always release VR capture immediately (including from background capture).
        if ((altHeld && scancode == SDL.Scancode.Tab) ||
            scancode == SDL.Scancode.LGUI ||
            scancode == SDL.Scancode.RGUI)
        {
            lock (_stateLock)
            {
                _input.ReleaseCapture();
            }
            SyncRawInputForwarding();
            SyncMouseCaptureAndCursor();
            return;
        }

        // Escape (configurable ActionTogglePauseMenu) opens Monocle settings panel at any time.
        if (Matches(_compiledBindings.TogglePauseMenu, keyInput))
        {
            OpenPauseMenu();
            return;
        }

        // F9 (configurable ActionReleaseMouseCapture) releases or re-captures mouse.
        if (Matches(_compiledBindings.ReleaseMouseCapture, keyInput))
        {
            lock (_stateLock)
            {
                if (_input.IsCursorCaptured || _input.IsLaunchCapturePending)
                {
                    _input.ReleaseCapture();
                }
                else
                {
                    _input.CaptureCursor();
                }
            }
            SyncRawInputForwarding();
            SyncMouseCaptureAndCursor();
            return;
        }

        bool persistConfigChange = false;
        lock (_stateLock)
        {
            persistConfigChange = DispatchCompiledActionDown(keyInput);
        }
        if (persistConfigChange)
        {
            PersistBindingsIfConfigured();
        }
        SyncMouseCaptureAndCursor();
    }

    private void HandleKeyUp(SDL.Scancode scancode)
    {
        MarkUserActivity();
        if (_pauseMenu.IsOpen)
        {
            return;
        }

        lock (_stateLock)
        {
            DispatchCompiledActionUp(SdlInputBinding.FromKey(scancode));
        }
        SyncMouseCaptureAndCursor();
    }

    /// <summary>
    /// Must be called under <see cref="_stateLock"/>. Returns true when a persistent preference changed.
    /// </summary>
    private bool DispatchCompiledActionDown(SdlInputBinding input)
    {
        CompiledSdlBindings b = _compiledBindings;
        bool configChanged = false;

        if (Matches(b.ToggleActiveHand, input))
        {
            _input.ToggleActiveHand();
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }
        if (Matches(b.AimHold, input))
        {
            _input.SetAimModeHeld(true);
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }
        if (Matches(b.AimToggle, input))
        {
            _input.ToggleAimMode();
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }
        if (Matches(b.MouseStick, input))
        {
            _input.SetMouseStickHeld(true);
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }
        if (Matches(b.WristRotate, input))
        {
            _input.SetWristRotateHeld(true);
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }
        if (Matches(b.ToggleCrouch, input))
        {
            _input.ToggleCrouch();
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }
        if (Matches(b.ToggleProne, input))
        {
            _input.ToggleProne();
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }
        if (Matches(b.ToggleControllerOverlay, input))
        {
            _bindings.ShowControllerOverlay = _input.ToggleControllerOverlay();
            configChanged = true;
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }
        if (Matches(b.ToggleHandSway, input))
        {
            _bindings.NaturalHandSway = _input.ToggleNaturalHandSway();
            configChanged = true;
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }
        if (Matches(b.CycleGamepadStickMode, input)) _input.SetGamepadLeftStickAsVrJoystick(!_input.GamepadLeftStickAsVrJoystick);
        if (Matches(b.ResetPose, input))
        {
            _input.Reset();
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }

        if (Matches(b.Trigger, input)) _input.SetLeftMouseButton(true);
        if (Matches(b.GripActive, input))
        {
            _input.SetRightMouseButton(true);
            _renderer?.NotifyHudActivity(_uptimeClock.Elapsed.TotalSeconds);
        }
        if (Matches(b.TriggerTouch, input)) _input.SetTriggerTouchHeld(true);
        if (Matches(b.StickClick, input)) _input.SetStickClickHeld(true);
        if (Matches(b.LeftStickClick, input)) _input.SetHandButton(HandSide.Left, ControllerButton.Joystick, true);

        if (Matches(b.RightPrimaryA, input)) _input.SetJumpKeyHeld(true);
        if (Matches(b.RightSecondaryB, input)) _input.SetHandButton(HandSide.Right, ControllerButton.Secondary, true);
        if (Matches(b.LeftPrimaryX, input)) _input.SetHandButton(HandSide.Left, ControllerButton.Primary, true);
        if (Matches(b.LeftSecondaryY, input)) _input.SetHandButton(HandSide.Left, ControllerButton.Secondary, true);

        if (Matches(b.RightMenu, input)) _input.SetHandButton(HandSide.Right, ControllerButton.Menu, true);
        if (Matches(b.LeftMenu, input))
        {
            _input.SetHandButton(HandSide.Left, ControllerButton.System, true);
            _input.SetHandButton(HandSide.Left, ControllerButton.Menu, true);
        }

        return configChanged;
    }

    /// <summary>
    /// Must be called under <see cref="_stateLock"/>.
    /// </summary>
    private void DispatchCompiledActionUp(SdlInputBinding input)
    {
        CompiledSdlBindings b = _compiledBindings;

        if (Matches(b.AimHold, input)) _input.SetAimModeHeld(false);
        if (Matches(b.MouseStick, input)) _input.SetMouseStickHeld(false);
        if (Matches(b.WristRotate, input)) _input.SetWristRotateHeld(false);
        if (Matches(b.Trigger, input)) _input.SetLeftMouseButton(false);
        if (Matches(b.GripActive, input)) _input.SetRightMouseButton(false);
        if (Matches(b.TriggerTouch, input)) _input.SetTriggerTouchHeld(false);
        if (Matches(b.StickClick, input)) _input.SetStickClickHeld(false);
        if (Matches(b.LeftStickClick, input)) _input.SetHandButton(HandSide.Left, ControllerButton.Joystick, false);

        if (Matches(b.RightPrimaryA, input)) _input.SetJumpKeyHeld(false);
        if (Matches(b.RightSecondaryB, input)) _input.SetHandButton(HandSide.Right, ControllerButton.Secondary, false);
        if (Matches(b.LeftPrimaryX, input)) _input.SetHandButton(HandSide.Left, ControllerButton.Primary, false);
        if (Matches(b.LeftSecondaryY, input)) _input.SetHandButton(HandSide.Left, ControllerButton.Secondary, false);

        if (Matches(b.RightMenu, input)) _input.SetHandButton(HandSide.Right, ControllerButton.Menu, false);
        if (Matches(b.LeftMenu, input))
        {
            _input.SetHandButton(HandSide.Left, ControllerButton.System, false);
            _input.SetHandButton(HandSide.Left, ControllerButton.Menu, false);
        }
    }

    private static bool Matches(SdlInputBinding binding, SdlInputBinding incoming) =>
        binding.IsValid &&
        incoming.IsValid &&
        binding.IsMouse == incoming.IsMouse &&
        (binding.IsMouse ? binding.MouseButton == incoming.MouseButton : binding.Scancode == incoming.Scancode);

    private void SyncMouseCaptureAndCursor()
    {
        if (_window == nint.Zero) return;

        bool isPhysicalHookActive = _physicalMouseHook is { IsActive: true };
        bool wantRelative;
        bool wantHidden;
        bool wantSdlMouseRect;
        if (_pauseMenu.IsOpen)
        {
            wantRelative = false;
            wantHidden = false;
            wantSdlMouseRect = false;
        }
        else
        {
            lock (_stateLock)
            {
                wantHidden = _input.ShouldHideSystemCursor;
                // When Win32RawInputBridge is active, never enable SDL relative mouse mode:
                // SDL3 would overwrite our process-wide RegisterRawInputDevices registration and
                // warp/ClipCursor against software-injected VR desktop overlays.
                wantRelative = _rawInput is null && wantHidden;
                // Only engage SDL3 1x1 mouse rect confinement as fallback when WH_MOUSE_LL is unavailable.
                // When WH_MOUSE_LL is active, physical mouse events are swallowed directly so the OS cursor
                // stays completely unclipped for any VR desktop overlay.
                wantSdlMouseRect = _rawInput is not null && !isPhysicalHookActive && _input.IsWindowFocused && _input.ShouldConfineSystemCursor;
            }
        }

        if (wantRelative != _relativeMouseActive)
        {
            SDL.SetWindowRelativeMouseMode(_window, wantRelative);
            _relativeMouseActive = wantRelative;
        }

        if (wantSdlMouseRect)
        {
            SDL.GetWindowSize(_window, out int winW, out int winH);
            if (CursorConfinementPolicy.TryComputeSdlCenterRect(winW, winH, out int rx, out int ry, out int rw, out int rh))
            {
                if (!_sdlMouseRectActive || _sdlMouseRectX != rx || _sdlMouseRectY != ry)
                {
                    var rect = new SDL.Rect { X = rx, Y = ry, W = rw, H = rh };
                    if (SDL.SetWindowMouseRect(_window, in rect))
                    {
                        _sdlMouseRectActive = true;
                        _sdlMouseRectX = rx;
                        _sdlMouseRectY = ry;
                    }
                }
            }
        }
        else if (_sdlMouseRectActive)
        {
            SDL.SetWindowMouseRect(_window, nint.Zero);
            _sdlMouseRectActive = false;
        }

        if (wantHidden != _cursorHidden)
        {
            if (wantHidden) SDL.HideCursor();
            else SDL.ShowCursor();
            _cursorHidden = wantHidden;
        }
    }

    private bool HitTestStandbyLaunchButton(float logicalX, float logicalY)
    {
        if (_renderer is null || _options.Sandbox)
        {
            return false;
        }

        ViewportRect vp = _renderer.GetLogicalViewport(_displayConfig);
        RawRectF btn = MonocleViewportRenderer.ComputeStandbyLaunchButtonRect(vp);
        return logicalX >= btn.Left && logicalX <= btn.Right &&
               logicalY >= btn.Top && logicalY <= btn.Bottom;
    }

    private static unsafe void ApplyWindowIcon(nint window)
    {
        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("KLab.Monocle.App.Assets.monocle.png");
            if (stream is null)
            {
                return;
            }

            using var wic = new IWICImagingFactory();
            using IWICBitmapDecoder decoder = wic.CreateDecoderFromStream(stream, DecodeOptions.CacheOnDemand);
            using IWICBitmapFrameDecode frame = decoder.GetFrame(0);
            using IWICFormatConverter converter = wic.CreateFormatConverter();
            converter.Initialize(
                frame,
                WicPixelFormat.Format32bppRGBA,
                BitmapDitherType.None,
                null,
                0.0,
                BitmapPaletteType.Custom);

            int width = converter.Size.Width;
            int height = converter.Size.Height;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            converter.CopyPixels((uint)stride, pixels);

            fixed (byte* ptr = pixels)
            {
                nint surface = SDL.CreateSurfaceFrom(width, height, SDL.PixelFormat.ABGR8888, (nint)ptr, stride);
                if (surface != nint.Zero)
                {
                    try
                    {
                        SDL.SetWindowIcon(window, surface);
                    }
                    finally
                    {
                        SDL.DestroySurface(surface);
                    }
                }
            }
        }
        catch
        {
            // Non-fatal: executable resource icon still applies even if runtime SDL icon load fails.
        }
    }

    private void InitializeRawInputBridge()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var bridge = new Win32RawInputBridge();
            if (!bridge.IsAvailable)
            {
                bridge.Dispose();
                return;
            }

            bridge.MouseDelta = (dx, dy) =>
            {
                MarkUserActivity();
                bool useRawMods;
                lock (_stateLock)
                {
                    useRawMods = !_input.IsWindowFocused;
                }
                bool altHeld = useRawMods ? bridge.AltHeld : (SDL.GetModState() & SDL.Keymod.Alt) != 0;
                lock (_stateLock)
                {
                    _input.ApplyMouseDelta(dx, dy, altHeld);
                }
            };

            bridge.MouseButton = (button, down) =>
            {
                MarkUserActivity();
                SdlInputBinding mouseBinding = SdlInputBinding.FromMouse(button);
                bool persistConfigChange = false;
                lock (_stateLock)
                {
                    if (down)
                    {
                        persistConfigChange = DispatchCompiledActionDown(mouseBinding);
                    }
                    else
                    {
                        DispatchCompiledActionUp(mouseBinding);
                    }
                }
                if (persistConfigChange)
                {
                    PersistBindingsIfConfigured();
                }
            };

            bridge.MouseWheel = deltaY =>
            {
                MarkUserActivity();
                bool useRawMods;
                lock (_stateLock)
                {
                    useRawMods = !_input.IsWindowFocused;
                }
                bool ctrl = useRawMods ? bridge.CtrlHeld : (SDL.GetModState() & SDL.Keymod.Ctrl) != 0;
                bool alt = useRawMods ? bridge.AltHeld : (SDL.GetModState() & SDL.Keymod.Alt) != 0;
                lock (_stateLock)
                {
                    _input.ApplyMouseWheel(deltaY, ctrl, alt);
                }
            };

            bridge.KeyEvent = (scancode, down) =>
            {
                if (down)
                {
                    HandleKeyDown(scancode, bridge.AltHeld);
                }
                else
                {
                    HandleKeyUp(scancode);
                }
            };

            _rawInput = bridge;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[monocle] Win32RawInputBridge unavailable ({ex.Message}); falling back to SDL foreground input.");
        }
    }

    private void InitializePhysicalMouseHook()
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("[monocle] WH_MOUSE_LL physical mouse hook is Windows-only; falling back to client-center ClipCursor confinement.");
            return;
        }

        if (_rawInput is not { IsAvailable: true })
        {
            Console.Error.WriteLine("[monocle] Win32RawInputBridge unavailable; skipping WH_MOUSE_LL physical mouse hook and using SDL fallback.");
            return;
        }

        var hook = new Win32PhysicalMouseHook();
        if (hook.IsActive)
        {
            _physicalMouseHook = hook;
            _rawInput.ReleaseCursorConfinementUnconditionally();
        }
        else
        {
            Console.Error.WriteLine(
                $"[monocle] WH_MOUSE_LL physical mouse hook unavailable ({hook.DiagnosticError ?? "unknown error"}); falling back to client-center ClipCursor confinement.");
            hook.Dispose();
        }
    }

    private bool IsForegroundSteamVrSceneApp()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        uint scenePid = _lastCheckedScenePid;
        if (scenePid == 0u)
        {
            return false;
        }

        uint fgPid = Win32RawInputBridge.GetForegroundProcessId();
        return fgPid != 0u && fgPid == scenePid;
    }

    private void SyncRawInputForwarding()
    {
        bool isPhysicalHookActive = _physicalMouseHook is { IsActive: true };
        if (_rawInput is null)
        {
            _physicalMouseHook?.UpdateCaptureHeartbeat(false);
            return;
        }

        bool forwardMouse;
        bool forwardKeyboard;
        CursorConfinementTarget target;
        lock (_stateLock)
        {
            bool rawActive = !_pauseMenu.IsOpen && _input.ShouldUsePhysicalRawMouse;
            forwardMouse = rawActive;
            forwardKeyboard = rawActive && !_input.IsWindowFocused;
            bool shouldConfine = rawActive && _input.ShouldConfineSystemCursor;
            target = CursorConfinementPolicy.ResolveTarget(
                shouldConfine,
                _input.IsWindowFocused,
                _input.IsSceneCompanionCaptured,
                _input.IsInjectedOverlayBackgroundCaptured,
                isPhysicalHookActive);
        }

        _physicalMouseHook?.UpdateCaptureHeartbeat(forwardMouse);
        bool confineCursor = target != CursorConfinementTarget.None;
        nint confineTargetHwnd = target == CursorConfinementTarget.MonocleWindow ? _hwnd : nint.Zero;
        _rawInput.SetForwardingMode(forwardMouse, forwardKeyboard, confineCursor, confineTargetHwnd);
    }

    private KeyMoveState ReadKeyboardMoveState()
    {
        bool useRawKeys;
        bool useRawMouse;
        lock (_stateLock)
        {
            bool rawActive = !_pauseMenu.IsOpen && _input.ShouldUsePhysicalRawMouse && _rawInput is { IsAvailable: true };
            useRawMouse = rawActive;
            useRawKeys = rawActive && !_input.IsWindowFocused;
        }

        ReadOnlySpan<bool> keys = useRawKeys ? _rawInput!.KeyState : SDL.GetKeyboardState(out _);
        SDL.MouseButtonFlags mouseButtons = useRawMouse ? _rawInput!.MouseButtons : SDL.GetMouseState(out _, out _);
        CompiledSdlBindings b = _compiledBindings;

        static bool Down(ReadOnlySpan<bool> k, SDL.Scancode s)
        {
            int idx = (int)s;
            return idx >= 0 && idx < k.Length && k[idx];
        }

        return new KeyMoveState(
            Forward: b.MoveForward.IsHeld(keys, mouseButtons),
            Backward: b.MoveBack.IsHeld(keys, mouseButtons),
            Left: b.MoveLeft.IsHeld(keys, mouseButtons),
            Right: b.MoveRight.IsHeld(keys, mouseButtons),
            Up: b.MoveUp.IsHeld(keys, mouseButtons),
            Down: b.MoveDown.IsHeld(keys, mouseButtons),
            Sprint: false,
            AltHeld: Down(keys, SDL.Scancode.LAlt) || Down(keys, SDL.Scancode.RAlt),
            CtrlHeld: Down(keys, SDL.Scancode.LCtrl) || Down(keys, SDL.Scancode.RCtrl),
            TurnLeft: b.TurnLeft.IsHeld(keys, mouseButtons),
            TurnRight: b.TurnRight.IsHeld(keys, mouseButtons),
            FocusDistanceMeters: null,
            FocusSmoothing: _bindings.FocusSmoothing,
            TurnUp: b.TurnUp.IsHeld(keys, mouseButtons),
            TurnDown: b.TurnDown.IsHeld(keys, mouseButtons));
    }

    private void PersistBindingsIfConfigured()
    {
        if (string.IsNullOrWhiteSpace(_bindingsPersistPath))
        {
            return;
        }

        try
        {
            _bindings.SaveToFile(_bindingsPersistPath);
        }
        catch (Exception ex)
        {
            _pauseMenu.ShowToast($"保存配置失败：{ex.Message}");
        }
    }

    // IPauseMenuCallbacks
    public void OnResumeRequested() => ClosePauseMenuAndResume();

    public void OnOpenMenuRequested(PauseMenuTab tab) => OpenPauseMenu(tab);

    public void OnResetPoseRequested()
    {
        lock (_stateLock)
        {
            _input.Reset();
        }
    }

    public void OnResetHandAttitudeRequested()
    {
        lock (_stateLock)
        {
            _input.ResetActiveHandAttitude();
        }
    }

    public void OnToggleHandRequested()
    {
        lock (_stateLock)
        {
            _input.ToggleActiveHand();
        }
    }

    public void OnLaunchSteamVrRequested()
    {
        if (_options.Sandbox)
        {
            _pauseMenu.ShowToast("沙盒模式请使用隔离脚本启动 SteamVR");
            return;
        }

        double nowSec = _uptimeClock.Elapsed.TotalSeconds;
        bool launched = _steamVrLauncher.TryLaunch(nowSec, out string status);
        _driverStatusText = status;
        if (launched || _steamVrLauncher.IsLaunching(nowSec))
        {
            lock (_stateLock)
            {
                _input.BeginLaunchCapture();
            }
        }
        _pauseMenu.ShowToast(status);
    }

    public void OnRegisterDriverRequested()
    {
        if (_options.Sandbox)
        {
            _pauseMenu.ShowToast("沙盒模式无需注册宿主机驱动");
            return;
        }

        EnsureHostDriverRegistered();
        _pauseMenu.ShowToast(_isDriverRegistered ? "驱动注册成功（重启 SteamVR 后生效）" : _driverStatusText);
    }

    public void OnUninstallDriverRequested()
    {
        if (_options.Sandbox)
        {
            _pauseMenu.ShowToast("沙盒模式未修改宿主机驱动");
            return;
        }

        try
        {
            string driverDir = _options.ResolveDriverDirectory();
            string? vrPathReg = DriverInstaller.FindVrPathReg(_options.SteamVrPath);
            DriverInstallResult res = DriverInstaller.RemoveDriver(driverDir, vrPathReg);
            _isDriverRegistered = DriverInstaller.IsDriverRegisteredInHost(driverDir);
            _driverStatusText = res.Success
                ? "已从 SteamVR 卸载 Monocle 驱动"
                : $"卸载驱动失败：{res.Error}".Trim();
            _pauseMenu.ShowToast(_driverStatusText);
        }
        catch (Exception ex)
        {
            _driverStatusText = $"卸载驱动异常：{ex.Message}";
            _pauseMenu.ShowToast(_driverStatusText);
        }
    }

    public void OnQuitRequested() => _running = false;

    public void OnBindingsChanged(bool persist)
    {
        lock (_stateLock)
        {
            _compiledBindings = new CompiledSdlBindings(_bindings);
            _input.ApplyBindingsConfig(_bindings);
        }

        if (persist)
        {
            PersistBindingsIfConfigured();
        }
    }

    public void OnVsyncChanged(bool vsync) => _vsync = vsync;

    private MonocleUpdateStatusSnapshot GetUpdateStatusSnapshot()
    {
        lock (_updateLock)
        {
            return _updateStatus;
        }
    }

    private void StartBackgroundUpdateCheckIfEnabled()
    {
        if (_options.Sandbox || !_bindings.AutoCheckUpdates)
        {
            return;
        }

        CancellationToken ct = _calloutDismissCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                await RunUpdateCheckAsync(silentOnFailure: true, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                // Silent degrade on startup background update check.
            }
        }, ct);
    }

    public void OnCheckUpdatesRequested()
    {
        CancellationToken ct = _calloutDismissCts.Token;
        _ = Task.Run(() => RunUpdateCheckAsync(silentOnFailure: false, ct), ct);
    }

    private async Task RunUpdateCheckAsync(bool silentOnFailure, CancellationToken ct)
    {
        lock (_updateLock)
        {
            if (_updateOperationRunning) return;
            _updateOperationRunning = true;
            _updateStatus = _updateStatus with
            {
                State = MonocleUpdateState.Checking,
                StatusMessage = "正在连接 GitHub Releases 检查最新版本...",
            };
        }
        MarkUserActivity();

        try
        {
            MonocleUpdateCheckResult result = await _updateClient.CheckForUpdateAsync(ct).ConfigureAwait(false);
            lock (_updateLock)
            {
                _latestRelease = result.LatestRelease;
                if (result.IsUpdateAvailable && result.LatestRelease is not null)
                {
                    _updateStatus = new MonocleUpdateStatusSnapshot(
                        State: MonocleUpdateState.UpdateAvailable,
                        CurrentVersion: result.CurrentVersion,
                        LatestVersion: result.LatestRelease.Version,
                        StatusMessage: $"发现新版本 v{result.LatestRelease.Version}，可一键下载并校验安装。",
                        ReleasePageUrl: result.LatestRelease.ReleasePageUrl,
                        ReleaseNotes: result.LatestRelease.Notes,
                        HasStagedUpdate: _stagedUpdate is not null && string.Equals(_stagedUpdate.Version, result.LatestRelease.Version, StringComparison.OrdinalIgnoreCase));
                    if (!silentOnFailure)
                    {
                        _pauseMenu.ShowToast($"发现新版本 v{result.LatestRelease.Version}");
                    }
                }
                else
                {
                    _updateStatus = new MonocleUpdateStatusSnapshot(
                        State: MonocleUpdateState.UpToDate,
                        CurrentVersion: result.CurrentVersion,
                        LatestVersion: result.LatestRelease?.Version ?? result.CurrentVersion,
                        StatusMessage: "当前已是最新版本。",
                        ReleasePageUrl: result.LatestRelease?.ReleasePageUrl ?? MonocleUpdaterCore.DefaultReleasesPageUrl);
                    if (!silentOnFailure)
                    {
                        _pauseMenu.ShowToast("当前已是最新版本");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            lock (_updateLock)
            {
                if (silentOnFailure)
                {
                    _updateStatus = MonocleUpdateStatusSnapshot.CreateIdle(_updateClient.CurrentVersion);
                }
                else
                {
                    _updateStatus = _updateStatus with
                    {
                        State = MonocleUpdateState.Error,
                        StatusMessage = $"检查更新失败：{ex.Message}",
                    };
                    _pauseMenu.ShowToast("检查更新失败，请稍后重试");
                }
            }
        }
        finally
        {
            lock (_updateLock)
            {
                _updateOperationRunning = false;
            }
            MarkUserActivity();
        }
    }

    public void OnDownloadAndInstallUpdateRequested()
    {
        MonocleStagedUpdate? existingStaged;
        MonocleUpdateRelease? release;
        lock (_updateLock)
        {
            if (_updateOperationRunning) return;
            existingStaged = _stagedUpdate;
            release = _latestRelease;
            if (existingStaged is not null && Directory.Exists(existingStaged.StagingDirectory))
            {
                TryApplyStagedUpdateLocked(existingStaged);
                return;
            }
            if (release is null) return;
            _updateOperationRunning = true;
            _updateStatus = _updateStatus with
            {
                State = MonocleUpdateState.Downloading,
                DownloadProgress = 0f,
                StatusMessage = $"正在下载 {release.AssetName}...",
            };
        }
        MarkUserActivity();

        CancellationToken ct = _calloutDismissCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var progress = new Progress<float>(p =>
                {
                    lock (_updateLock)
                    {
                        _updateStatus = _updateStatus with
                        {
                            State = p >= 0.999f ? MonocleUpdateState.Verifying : MonocleUpdateState.Downloading,
                            DownloadProgress = p,
                            StatusMessage = p >= 0.999f
                                ? "正在校验 SHA256SUMS.txt 并安全解压..."
                                : $"正在下载 {release.AssetName}（{(int)MathF.Round(p * 100f)}%）...",
                        };
                    }
                    MarkUserActivity();
                });

                MonocleStagedUpdate staged = await _updateClient.DownloadAndStageUpdateAsync(
                    release,
                    progress: progress,
                    cancellationToken: ct).ConfigureAwait(false);

                lock (_updateLock)
                {
                    _stagedUpdate = staged;
                    _updateOperationRunning = false;
                    TryApplyStagedUpdateLocked(staged);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lock (_updateLock)
                {
                    _updateOperationRunning = false;
                    _updateStatus = _updateStatus with
                    {
                        State = MonocleUpdateState.Error,
                        StatusMessage = $"下载或校验失败：{ex.Message}",
                    };
                }
                _pauseMenu.ShowToast("更新校验失败，已自动清理暂存");
            }
            finally
            {
                MarkUserActivity();
            }
        }, ct);
    }

    private void TryApplyStagedUpdateLocked(MonocleStagedUpdate staged)
    {
        string installDir = AppContext.BaseDirectory;
        DriverLockStatus lockStatus = MonocleUpdaterCore.CheckDriverLockStatus(installDir, IsVrServerRunning);
        if (lockStatus.IsLocked)
        {
            _updateStatus = _updateStatus with
            {
                State = MonocleUpdateState.DriverLocked,
                StatusMessage = lockStatus.Reason,
                HasStagedUpdate = true,
            };
            _pauseMenu.ShowToast("请先关闭 SteamVR 后点击重试安装");
            return;
        }

        if (MonocleUpdaterCore.LaunchWindowsApplyScript(staged.StagingDirectory, installDir, out string? error))
        {
            _updateStatus = _updateStatus with
            {
                State = MonocleUpdateState.ReadyToInstall,
                StatusMessage = $"正在退出并安装 v{staged.Version}，随后自动重启 Monocle...",
                HasStagedUpdate = true,
            };
            _running = false;
        }
        else
        {
            _updateStatus = _updateStatus with
            {
                State = MonocleUpdateState.Error,
                StatusMessage = error ?? "无法启动更新安装程序。",
                HasStagedUpdate = true,
            };
        }
    }

    public void OnOpenReleasePageRequested()
    {
        string url;
        lock (_updateLock)
        {
            url = _updateStatus.ReleasePageUrl ?? MonocleUpdaterCore.DefaultReleasesPageUrl;
        }
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _pauseMenu.ShowToast($"无法打开浏览器：{ex.Message}");
        }
    }

    private void AttachInitialGamepad()
    {
        if (_gamepad != nint.Zero) return;
        uint[]? ids = SDL.GetGamepads(out int count);
        if (ids is null || count <= 0) return;

        for (int i = 0; i < Math.Min(count, ids.Length); i++)
        {
            nint pad = SDL.OpenGamepad(ids[i]);
            if (pad != nint.Zero)
            {
                _gamepad = pad;
                _gamepadInstanceId = ids[i];
                break;
            }
        }
    }

    private GamepadState ReadGamepadState()
    {
        if (_gamepad == nint.Zero) return GamepadState.Disconnected;

        static float NormStick(short raw) => Math.Clamp(raw / 32767f, -1f, 1f);
        static float NormTrigger(short raw) => Math.Clamp(raw / 32767f, 0f, 1f);

        GamepadButtons buttons = GamepadButtons.None;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.South)) buttons |= GamepadButtons.South;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.East)) buttons |= GamepadButtons.East;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.West)) buttons |= GamepadButtons.West;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.North)) buttons |= GamepadButtons.North;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.LeftShoulder)) buttons |= GamepadButtons.LeftShoulder;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.RightShoulder)) buttons |= GamepadButtons.RightShoulder;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.Back)) buttons |= GamepadButtons.View;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.Start)) buttons |= GamepadButtons.Menu;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.Guide)) buttons |= GamepadButtons.Guide;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.LeftStick)) buttons |= GamepadButtons.LeftStick;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.RightStick)) buttons |= GamepadButtons.RightStick;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.DPadUp)) buttons |= GamepadButtons.DPadUp;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.DPadDown)) buttons |= GamepadButtons.DPadDown;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.DPadLeft)) buttons |= GamepadButtons.DPadLeft;
        if (SDL.GetGamepadButton(_gamepad, SDL.GamepadButton.DPadRight)) buttons |= GamepadButtons.DPadRight;

        return new GamepadState(
            Connected: true,
            LeftStickX: NormStick(SDL.GetGamepadAxis(_gamepad, SDL.GamepadAxis.LeftX)),
            LeftStickY: -NormStick(SDL.GetGamepadAxis(_gamepad, SDL.GamepadAxis.LeftY)),
            RightStickX: NormStick(SDL.GetGamepadAxis(_gamepad, SDL.GamepadAxis.RightX)),
            RightStickY: -NormStick(SDL.GetGamepadAxis(_gamepad, SDL.GamepadAxis.RightY)),
            LeftTrigger: NormTrigger(SDL.GetGamepadAxis(_gamepad, SDL.GamepadAxis.LeftTrigger)),
            RightTrigger: NormTrigger(SDL.GetGamepadAxis(_gamepad, SDL.GamepadAxis.RightTrigger)),
            Buttons: buttons);
    }

    private void ForwardHapticsToGamepad()
    {
        if (_sharedMemory is null) return;
        IReadOnlyList<HapticVibrationEvent> events = _sharedMemory.DrainNewHapticEvents();
        if (_gamepad == nint.Zero || events.Count == 0) return;

        foreach (HapticVibrationEvent ev in events)
        {
            float amp = Math.Clamp(ev.Amplitude, 0f, 1f);
            ushort strength = (ushort)Math.Clamp(MathF.Round(amp * ushort.MaxValue), 0f, ushort.MaxValue);
            ushort secondary = (ushort)(strength / 3);
            ushort lowFreq = ev.Hand == HandSide.Left ? strength : secondary;
            ushort highFreq = ev.Hand == HandSide.Right ? strength : secondary;
            uint durationMs = (uint)Math.Clamp(MathF.Round(ev.DurationSeconds * 1000f), 10f, 5000f);
            SDL.RumbleGamepad(_gamepad, lowFreq, highFreq, durationMs);
        }
    }

    public MonocleSnapshot ExecuteOnState(Func<MonocleInputController, MonocleSnapshot> action)
    {
        lock (_stateLock)
        {
            MonocleSnapshot snap = action(_input);
            _sharedMemory?.WriteHostState(in snap);
            return snap;
        }
    }

    public string? VrPathregOverride =>
        _sandbox?.OpenVrPathsFile ?? Environment.GetEnvironmentVariable("VR_PATHREG_OVERRIDE");

    public MonocleTelemetrySnapshot GetTelemetry() =>
        EvaluateTelemetry(_uptimeClock.Elapsed.TotalSeconds);

    public IReadOnlyList<HapticVibrationEvent> GetHaptics(ulong afterSequence, out ulong latestSequence)
    {
        if (_sharedMemory is null)
        {
            latestSequence = afterSequence;
            return Array.Empty<HapticVibrationEvent>();
        }
        return _sharedMemory.ReadHapticEventsSince(afterSequence, out latestSequence);
    }

    public Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default)
    {
        if (_renderer is not null)
        {
            return _renderer.CapturePngAsync(cancellationToken);
        }
        if (_headlessCapture is not null)
        {
            return _headlessCapture.CapturePngAsync(cancellationToken);
        }
        throw new InvalidOperationException("No frame capture renderer is active.");
    }

    public Task<CapturedFrameData> CaptureRawFrameAsync(CancellationToken cancellationToken = default)
    {
        if (_renderer is not null)
        {
            return _renderer.CaptureRawFrameAsync(cancellationToken);
        }
        if (_headlessCapture is not null)
        {
            return _headlessCapture.CaptureRawFrameAsync(cancellationToken);
        }
        throw new InvalidOperationException("No frame capture renderer is active.");
    }

    public SceneInputProbeSnapshot GetSceneInputState(bool reset = false) =>
        _sceneInputProbe.GetSnapshot(reset);

    public DisplayConfig DisplayConfig => _displayConfig;

    public PerfSimulationProfile GetPerfProfile() => _perfSimulator.ActiveProfile;

    public PerfSimulationProfile SetPerfProfile(PerfSimulationProfile profile) =>
        _perfSimulator.SetProfile(profile);

    public PerfTelemetrySnapshot GetPerfTelemetry(bool reset = false) =>
        _perfSimulator.GetTelemetry(_displayConfig, reset);

    public void RequestShutdown()
    {
        _running = false;
    }

    private static bool IsVrServerRunning()
    {
        try
        {
            Process[] procs = Process.GetProcessesByName("vrserver");
            bool running = procs.Length > 0;
            foreach (Process p in procs)
            {
                p.Dispose();
            }
            return running;
        }
        catch
        {
            return false;
        }
    }

    private static HashSet<int> SnapshotSteamVrPids()
    {
        var pids = new HashSet<int>();
        foreach (string name in SteamVrProcessNames)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    using (p)
                    {
                        pids.Add(p.Id);
                    }
                }
            }
            catch
            {
                // Ignore transient process query failures.
            }
        }
        return pids;
    }

    private static void TerminateSandboxSteamVrProcesses(HashSet<int> preExistingPids)
    {
        foreach (string name in SteamVrProcessNames)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    using (p)
                    {
                        if (preExistingPids.Contains(p.Id)) continue;
                        try
                        {
                            if (!p.HasExited)
                            {
                                p.Kill(entireProcessTree: true);
                                p.WaitForExit(2000);
                            }
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                        {
                            // Process already exited.
                        }
                    }
                }
            }
            catch
            {
                // Ignore transient enumeration errors.
            }
        }
    }

    private void ProbeSteamVrSceneAndDashboard(
        double nowSeconds,
        in MonocleTelemetrySnapshot telemetry,
        out bool dashboardActive)
    {
        if (!telemetry.IsDriverActive)
        {
            ShutdownBackgroundOpenVr();
            _lastOpenVrDashboardKnown = false;
            _lastOpenVrDashboardVisible = false;
            _lastCheckedScenePid = 0;
            dashboardActive = false;
            return;
        }

        if (nowSeconds >= _nextOpenVrProbeSeconds)
        {
            bool connected = EnsureBackgroundOpenVrIfRunning();
            if (connected)
            {
                if (!_appliedLiveTutorialSettings)
                {
                    ApplyLiveOpenVrTutorialSettings();
                    _appliedLiveTutorialSettings = true;
                }

                try
                {
                    CVROverlay? overlay = OpenVR.Overlay;
                    if (overlay is not null)
                    {
                        _lastOpenVrDashboardVisible = overlay.IsDashboardVisible();
                        _lastOpenVrDashboardKnown = true;
                    }

                    CVRApplications? apps = OpenVR.Applications;
                    _lastCheckedScenePid = apps is not null ? apps.GetCurrentSceneProcessId() : 0u;
                }
                catch
                {
                    _lastOpenVrDashboardKnown = false;
                }

                _nextOpenVrProbeSeconds = nowSeconds + 0.10;
            }
            else
            {
                _nextOpenVrProbeSeconds = nowSeconds + 1.0;
            }
        }

        dashboardActive = _lastOpenVrDashboardKnown
            ? _lastOpenVrDashboardVisible
            : telemetry.IsDashboardOrHomeActive;
    }

    private bool EnsureBackgroundOpenVrIfRunning()
    {
        lock (_vrLock)
        {
            if (_vrInitialized)
            {
                return true;
            }

            // Never call OpenVR.Init unless vrserver.exe is already running; VRApplication_Background never auto-launches SteamVR.
            if (!IsVrServerRunning())
            {
                return false;
            }

            try
            {
                EVRInitError err = EVRInitError.None;
                CVRSystem? sys = OpenVR.Init(ref err, EVRApplicationType.VRApplication_Background);
                if (err == EVRInitError.None && sys is not null)
                {
                    _vrInitialized = true;
                    _vrIsSceneApp = false;
                    _vrBackgroundConnected = true;
                    return true;
                }
            }
            catch
            {
                // Ignore transient OpenVR init errors.
            }

            return false;
        }
    }

    private void ShutdownBackgroundOpenVr()
    {
        lock (_vrLock)
        {
            if (_vrInitialized && _vrBackgroundConnected)
            {
                try { OpenVR.Shutdown(); } catch { }
                _vrInitialized = false;
                _vrIsSceneApp = false;
                _vrBackgroundConnected = false;
                _compositor = null;
                _appliedLiveTutorialSettings = false;
            }
        }
    }

    private void ApplyLiveOpenVrTutorialSettings()
    {
        lock (_vrLock)
        {
            if (!_vrInitialized)
            {
                return;
            }

            try
            {
                CVRSettings? settings = OpenVR.Settings;
                if (settings is null)
                {
                    return;
                }

                EVRSettingsError err = EVRSettingsError.None;
                settings.SetBool(
                    SteamVrTutorialSettings.SteamVrSection,
                    SteamVrTutorialSettings.NativeChaperoneTutorialKey,
                    true,
                    ref err);
                err = EVRSettingsError.None;
                settings.SetBool(
                    SteamVrTutorialSettings.VrLinkSection,
                    SteamVrTutorialSettings.VrLinkHandsTutorialKey,
                    true,
                    ref err);
            }
            catch
            {
                // Best-effort live settings update.
            }
        }
    }

    private void UpdateSteamVrCalloutDismissal(bool driverActive, bool dashboardActive)
    {
        if (driverActive && !_wasDriverActiveForCalloutDismiss)
        {
            SteamVrCalloutDismisser.DismissInBackground(delayMilliseconds: 500, cancellationToken: _calloutDismissCts.Token);
            SteamVrCalloutDismisser.DismissInBackground(delayMilliseconds: 2500, cancellationToken: _calloutDismissCts.Token);
        }
        else if (driverActive && _wasDashboardActiveForCalloutDismiss && !dashboardActive)
        {
            SteamVrCalloutDismisser.DismissInBackground(delayMilliseconds: 0, cancellationToken: _calloutDismissCts.Token);
        }

        _wasDriverActiveForCalloutDismiss = driverActive;
        _wasDashboardActiveForCalloutDismiss = dashboardActive;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _calloutDismissCts.Cancel(); } catch { }
        _calloutDismissCts.Dispose();

        _automationServer?.Dispose();
        _headlessScenePumper?.Dispose();
        _perfSimulator.Dispose();

        lock (_vrLock)
        {
            if (_vrInitialized)
            {
                try { OpenVR.Shutdown(); } catch { }
                _vrInitialized = false;
                _vrIsSceneApp = false;
                _compositor = null;
            }
        }

        _headlessCapture?.Dispose();
        _updateClient.Dispose();
        _pauseMenu.Dispose();
        _physicalMouseHook?.Dispose();
        _physicalMouseHook = null;
        _rawInput?.Dispose();
        _rawInput = null;
        _frameWaiter?.Dispose();
        _frameWaiter = null;
        _renderer?.Dispose();

        if (_gamepad != nint.Zero)
        {
            SDL.CloseGamepad(_gamepad);
            _gamepad = nint.Zero;
        }
        if (_window != nint.Zero)
        {
            SDL.DestroyWindow(_window);
            _window = nint.Zero;
        }
        if (_sdlInitialized)
        {
            SDL.Quit();
            _sdlInitialized = false;
        }

        _sharedMemory?.Dispose();

        if (_hostRunningEvent is not null)
        {
            try { _hostRunningEvent.Reset(); } catch { }
            _hostRunningEvent.Dispose();
            _hostRunningEvent = null;
        }

        if (_sandbox is not null)
        {
            if (_preExistingSteamVrPids is not null)
            {
                Thread.Sleep(250);
                TerminateSandboxSteamVrProcesses(_preExistingSteamVrPids);
                Thread.Sleep(150);
            }
            _sandbox.Dispose();
        }
    }
}

/// <summary>
/// Sub-millisecond frame waiter backed by Windows 10 1803+ <c>CREATE_WAITABLE_TIMER_HIGH_RESOLUTION</c>,
/// avoiding global <c>timeBeginPeriod(1)</c> system timer pollution while keeping frame pacing accurate.
/// Falls back cleanly to <see cref="Thread.Sleep(int)"/> when unavailable.
/// </summary>
internal sealed partial class HighResFrameWaiter : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x001F0003;
    private const uint InfiniteTimeout = 0xFFFFFFFF;

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWaitableTimerExW(
        nint lpTimerAttributes,
        string? lpTimerName,
        uint dwFlags,
        uint dwDesiredAccess);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(
        nint hTimer,
        ref long lpDueTime,
        int lPeriod,
        nint pfnCompletionRoutine,
        nint lpArgToCompletionRoutine,
        [MarshalAs(UnmanagedType.Bool)] bool fResume);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    private nint _timerHandle;
    private bool _disposed;

    public HighResFrameWaiter()
    {
        if (OperatingSystem.IsWindows())
        {
            _timerHandle = CreateWaitableTimerExW(
                nint.Zero,
                null,
                CreateWaitableTimerHighResolution,
                TimerAllAccess);
        }
    }

    public void WaitMilliseconds(double milliseconds)
    {
        if (_disposed || !double.IsFinite(milliseconds) || milliseconds <= 0.0)
        {
            return;
        }

        if (_timerHandle != nint.Zero)
        {
            // Relative due time in negative 100-nanosecond intervals.
            long dueTime100Ns = -(long)Math.Round(milliseconds * 10_000.0);
            if (dueTime100Ns < 0 && SetWaitableTimer(_timerHandle, ref dueTime100Ns, 0, nint.Zero, nint.Zero, false))
            {
                WaitForSingleObject(_timerHandle, InfiniteTimeout);
                return;
            }
        }

        int wholeMs = (int)milliseconds;
        if (wholeMs > 0)
        {
            Thread.Sleep(wholeMs);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_timerHandle != nint.Zero)
        {
            CloseHandle(_timerHandle);
            _timerHandle = nint.Zero;
        }
    }
}
