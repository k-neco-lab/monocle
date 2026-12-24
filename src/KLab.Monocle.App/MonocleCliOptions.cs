using System.Globalization;
using KLab.Monocle.Core;

namespace KLab.Monocle.App;

public enum MonocleCommandKind
{
    RunViewer,
    Driver,
    Rpc,
    ShowHelp,
    VerifyUi,
}

public enum DriverSubcommand
{
    Status,
    Install,
    Uninstall,
}

public sealed class MonocleCliOptions
{
    public MonocleCommandKind Command { get; init; } = MonocleCommandKind.RunViewer;
    public DriverSubcommand DriverCommand { get; init; } = DriverSubcommand.Status;
    public string? RpcSubcommand { get; init; }
    public IReadOnlyList<string> RpcArgs { get; init; } = Array.Empty<string>();

    public const int DefaultExperienceWindowWidth = 1600;
    public const int DefaultExperienceWindowHeight = 900;
    public const int DefaultTestWindowWidth = 960;
    public const int DefaultTestWindowHeight = 540;

    public bool Sandbox { get; init; }
    public bool Headless { get; init; }
    public MonocleRunMode Mode { get; init; } = MonocleRunMode.Experience;
    public bool ModeSpecified { get; init; }
    public bool Vsync { get; init; } = false;
    public bool VsyncSpecified { get; init; }
    public int MaxFps { get; init; }
    public float RefreshRateHz { get; init; } = 144f;

    public string? ShmName { get; init; }
    public string? DriverPipe { get; init; }
    public string? RpcPipe { get; init; }
    public string? SandboxDirectory { get; init; }
    public string? DriverDirectory { get; init; }
    public string? SteamVrPath { get; init; }
    public string? BindingsPath { get; init; }
    public string? VerifyUiOutputPath { get; init; }

    public int WindowWidth { get; init; } = 1600;
    public int WindowHeight { get; init; } = 900;
    public int RenderWidth { get; init; } = 1920;
    public int RenderHeight { get; init; } = 1080;
    public float HorizontalFovDegrees { get; init; } = 100f;
    public int RpcTimeoutMs { get; init; } = 5000;

    public static MonocleCliOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var command = MonocleCommandKind.RunViewer;
        var driverCommand = DriverSubcommand.Status;
        string? rpcSubcommand = null;
        var rpcArgs = new List<string>();

        bool sandbox = false;
        bool headless = false;
        MonocleRunMode mode = MonocleRunMode.Experience;
        bool modeSpecified = false;
        bool vsync = false;
        bool vsyncSpecified = false;
        int maxFps = 0;
        float refreshRateHz = 144f;

        string? shmName = null;
        string? driverPipe = null;
        string? rpcPipe = null;
        string? sandboxDir = null;
        string? driverDir = null;
        string? steamVrPath = null;
        string? bindingsPath = null;
        string? verifyUiOutputPath = null;

        int winW = DefaultExperienceWindowWidth;
        int winH = DefaultExperienceWindowHeight;
        bool winWSpecified = false;
        bool winHSpecified = false;
        int renderW = 1920;
        int renderH = 1080;
        float hfov = 100f;
        int rpcTimeoutMs = 5000;

        int startIdx = 0;
        if (args.Length > 0)
        {
            string first = args[0].ToLowerInvariant();
            switch (first)
            {
                case "rpc":
                    command = MonocleCommandKind.Rpc;
                    startIdx = 1;
                    break;
                case "driver":
                    command = MonocleCommandKind.Driver;
                    startIdx = 1;
                    if (args.Length > 1 && !args[1].StartsWith('-'))
                    {
                        driverCommand = ParseDriverSubcommand(args[1]);
                        startIdx = 2;
                    }
                    break;
                case "install-driver":
                    command = MonocleCommandKind.Driver;
                    driverCommand = DriverSubcommand.Install;
                    startIdx = 1;
                    break;
                case "uninstall-driver":
                    command = MonocleCommandKind.Driver;
                    driverCommand = DriverSubcommand.Uninstall;
                    startIdx = 1;
                    break;
                case "driver-status":
                    command = MonocleCommandKind.Driver;
                    driverCommand = DriverSubcommand.Status;
                    startIdx = 1;
                    break;
                case "-h":
                case "--help":
                case "help":
                    command = MonocleCommandKind.ShowHelp;
                    startIdx = 1;
                    break;
            }
        }

        if (command == MonocleCommandKind.Rpc)
        {
            for (int i = startIdx; i < args.Length; i++)
            {
                string arg = args[i];
                string lower = arg.ToLowerInvariant();
                if (lower is "-h" or "--help")
                {
                    command = MonocleCommandKind.ShowHelp;
                    break;
                }
                if ((lower is "--rpc-pipe" or "--control-pipe" or "--pipe") && i + 1 < args.Length)
                {
                    rpcPipe = args[++i];
                    continue;
                }
                if (lower == "--timeout-ms" && i + 1 < args.Length &&
                    int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tms))
                {
                    rpcTimeoutMs = Math.Clamp(tms, 100, 120_000);
                    continue;
                }

                if (rpcSubcommand is null && !arg.StartsWith('-'))
                {
                    rpcSubcommand = lower;
                }
                else
                {
                    rpcArgs.Add(arg);
                }
            }
        }
        else
        {
            for (int i = startIdx; i < args.Length; i++)
            {
                string arg = args[i];
                string lower = arg.ToLowerInvariant();
                switch (lower)
                {
                    case "-h":
                    case "--help":
                    case "help":
                        command = MonocleCommandKind.ShowHelp;
                        break;
                    case "--sandbox":
                        sandbox = true;
                        break;
                    case "--sandbox-dir":
                        if (i + 1 < args.Length)
                        {
                            sandboxDir = args[++i];
                            sandbox = true;
                        }
                        break;
                    case "--headless":
                        headless = true;
                        break;
                    case "--mode":
                        if (i + 1 < args.Length && TryParseRunModeToken(args[i + 1], out MonocleRunMode parsedMode))
                        {
                            mode = parsedMode;
                            modeSpecified = true;
                            i++;
                        }
                        break;
                    case "--vsync":
                        vsyncSpecified = true;
                        if (i + 1 < args.Length && TryParseBoolToken(args[i + 1], out bool vsyncVal))
                        {
                            vsync = vsyncVal;
                            i++;
                        }
                        else
                        {
                            vsync = true;
                        }
                        break;
                    case "--no-vsync":
                        vsyncSpecified = true;
                        vsync = false;
                        break;
                    case "--max-fps":
                        if (i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mf))
                            maxFps = Math.Clamp(mf, 0, 2000);
                        break;
                    case "--hz":
                    case "--refresh-rate":
                        if (i + 1 < args.Length && float.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out float hz))
                            refreshRateHz = Math.Clamp(hz, 45f, 240f);
                        break;
                    case "--shm":
                        if (i + 1 < args.Length) shmName = args[++i];
                        break;
                    case "--pipe":
                        if (i + 1 < args.Length) driverPipe = args[++i];
                        break;
                    case "--rpc-pipe":
                    case "--control-pipe":
                        if (i + 1 < args.Length) rpcPipe = args[++i];
                        break;
                    case "--driver-dir":
                        if (i + 1 < args.Length) driverDir = args[++i];
                        break;
                    case "--steamvr-path":
                        if (i + 1 < args.Length) steamVrPath = args[++i];
                        break;
                    case "--bindings":
                        if (i + 1 < args.Length) bindingsPath = args[++i];
                        break;
                    case "--verify-ui":
                        command = MonocleCommandKind.VerifyUi;
                        if (i + 1 < args.Length) verifyUiOutputPath = args[++i];
                        break;
                    case "--width":
                        if (i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w))
                        {
                            winW = Math.Clamp(w, 640, 3840);
                            winWSpecified = true;
                        }
                        break;
                    case "--height":
                        if (i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
                        {
                            winH = Math.Clamp(h, 360, 2160);
                            winHSpecified = true;
                        }
                        break;
                    case "--render-width":
                    case "--display-width":
                        if (i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rw))
                            renderW = Math.Clamp(rw, 640, 7680);
                        break;
                    case "--render-height":
                    case "--display-height":
                        if (i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rh))
                            renderH = Math.Clamp(rh, 480, 4320);
                        break;
                    case "--hfov":
                        if (i + 1 < args.Length && float.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out float f))
                            hfov = Math.Clamp(f, 60f, 130f);
                        break;
                }
            }
        }

        MonocleRunMode effectiveMode = modeSpecified
            ? mode
            : (headless ? MonocleRunMode.Test : MonocleRunMode.Experience);
        if (effectiveMode == MonocleRunMode.Test && !headless)
        {
            if (!winWSpecified) winW = DefaultTestWindowWidth;
            if (!winHSpecified) winH = DefaultTestWindowHeight;
        }

        return new MonocleCliOptions
        {
            Command = command,
            DriverCommand = driverCommand,
            RpcSubcommand = rpcSubcommand,
            RpcArgs = rpcArgs,
            Sandbox = sandbox,
            Headless = headless,
            Mode = effectiveMode,
            ModeSpecified = modeSpecified,
            Vsync = vsync,
            VsyncSpecified = vsyncSpecified,
            MaxFps = maxFps,
            RefreshRateHz = refreshRateHz,
            ShmName = shmName,
            DriverPipe = driverPipe,
            RpcPipe = rpcPipe,
            SandboxDirectory = sandboxDir,
            DriverDirectory = driverDir,
            SteamVrPath = steamVrPath,
            BindingsPath = bindingsPath,
            VerifyUiOutputPath = verifyUiOutputPath,
            WindowWidth = winW,
            WindowHeight = winH,
            RenderWidth = renderW,
            RenderHeight = renderH,
            HorizontalFovDegrees = hfov,
            RpcTimeoutMs = rpcTimeoutMs,
        };
    }

    public string ResolveDriverDirectory()
    {
        if (!string.IsNullOrWhiteSpace(DriverDirectory))
        {
            return Path.GetFullPath(DriverDirectory);
        }

        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "driver", "monocle"),
            Path.Combine(AppContext.BaseDirectory, "drivers", "monocle"),
            Path.Combine(Directory.GetCurrentDirectory(), "driver", "Monocle.Driver", "dist", "monocle"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "driver", "Monocle.Driver", "dist", "monocle"),
        ];

        foreach (string c in candidates)
        {
            string full = Path.GetFullPath(c);
            if (File.Exists(Path.Combine(full, "driver.vrdrivermanifest")))
            {
                return full;
            }
        }

        return Path.GetFullPath(candidates[0]);
    }

    private static DriverSubcommand ParseDriverSubcommand(string token) =>
        token.ToLowerInvariant() switch
        {
            "install" or "add" => DriverSubcommand.Install,
            "uninstall" or "remove" => DriverSubcommand.Uninstall,
            _ => DriverSubcommand.Status,
        };

    private static bool TryParseRunModeToken(string token, out MonocleRunMode mode)
    {
        switch (token.ToLowerInvariant())
        {
            case "test":
                mode = MonocleRunMode.Test;
                return true;
            case "experience":
                mode = MonocleRunMode.Experience;
                return true;
            default:
                mode = MonocleRunMode.Experience;
                return false;
        }
    }

    private static bool TryParseBoolToken(string token, out bool value)
    {
        switch (token.ToLowerInvariant())
        {
            case "on":
            case "true":
            case "1":
                value = true;
                return true;
            case "off":
            case "false":
            case "0":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }
}
