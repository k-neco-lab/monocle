using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KLab.Monocle.Core;

/// <summary>
/// Creates an isolated, zero-pollution SteamVR configuration sandbox using VR_PATHREG_OVERRIDE
/// and dedicated Monocle driver SHM/pipe names so host SteamVR settings are never modified.
/// </summary>
public sealed class SteamVrSandbox : IDisposable
{
    private readonly bool _ownsRootDirectory;
    private bool _disposed;

    public string RootDirectory { get; }
    public string ConfigDirectory { get; }
    public string LogDirectory { get; }
    public string OpenVrPathsFile { get; }
    public string SteamVrSettingsFile { get; }
    public string DriverDirectory { get; }
    public string DriverPipeName { get; }
    public string DriverShmName { get; }
    public DisplayConfig DisplayConfig { get; }

    private SteamVrSandbox(
        string rootDirectory,
        string configDirectory,
        string logDirectory,
        string openVrPathsFile,
        string steamVrSettingsFile,
        string driverDirectory,
        string driverPipeName,
        string driverShmName,
        DisplayConfig displayConfig,
        bool ownsRootDirectory)
    {
        RootDirectory = rootDirectory;
        ConfigDirectory = configDirectory;
        LogDirectory = logDirectory;
        OpenVrPathsFile = openVrPathsFile;
        SteamVrSettingsFile = steamVrSettingsFile;
        DriverDirectory = driverDirectory;
        DriverPipeName = driverPipeName;
        DriverShmName = driverShmName;
        DisplayConfig = displayConfig;
        _ownsRootDirectory = ownsRootDirectory;
    }

    public static SteamVrSandbox Create(
        string driverDirectory,
        string? steamVrRuntimePath = null,
        DisplayConfig? displayConfig = null,
        string? baseTempDirectory = null,
        string? pipeName = null,
        string? hostOpenVrPathsFile = null,
        string? shmName = null,
        string? sandboxRootDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(driverDirectory))
        {
            throw new ArgumentException("Driver directory is required.", nameof(driverDirectory));
        }

        DisplayConfig cfg = displayConfig ?? DisplayConfig.DefaultWidescreen;
        string sessionId = Guid.NewGuid().ToString("N")[..10];
        bool ownsRootDirectory;
        string root;
        if (!string.IsNullOrWhiteSpace(sandboxRootDirectory))
        {
            root = Path.GetFullPath(sandboxRootDirectory);
            ownsRootDirectory = !Directory.Exists(root);
        }
        else
        {
            string tempParent = string.IsNullOrWhiteSpace(baseTempDirectory)
                ? Path.GetTempPath()
                : baseTempDirectory;
            root = Path.Combine(tempParent, $"monocle-sandbox-{sessionId}");
            ownsRootDirectory = true;
        }

        string configDir = Path.Combine(root, "config");
        string logDir = Path.Combine(root, "logs");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(logDir);

        string resolvedDriverDir = Path.GetFullPath(driverDirectory);
        string resolvedPipe = DriverPipeProtocol.NormalizePipeName(pipeName ?? $"monocle-driver-{sessionId}");
        string resolvedShm = string.IsNullOrWhiteSpace(shmName)
            ? $@"Local\MonocleDriverState-{sessionId}"
            : shmName.Trim();

        string vrPathFile = Path.Combine(root, "openvrpaths.vrpath");
        string settingsFile = Path.Combine(configDir, "steamvr.vrsettings");

        string? resolvedRuntimePath = DriverInstaller.FindSteamVrRuntimePath(steamVrRuntimePath, hostOpenVrPathsFile);
        var runtimeArray = new JsonArray();
        if (!string.IsNullOrWhiteSpace(resolvedRuntimePath))
        {
            runtimeArray.Add(resolvedRuntimePath);
        }

        var pathsJson = new JsonObject
        {
            ["config"] = new JsonArray(configDir),
            ["external_drivers"] = new JsonArray(resolvedDriverDir),
            ["jsonid"] = "vrpathreg",
            ["log"] = new JsonArray(logDir),
            ["runtime"] = runtimeArray,
            ["version"] = 1,
        };

        var settingsJson = new JsonObject
        {
            ["steamvr"] = new JsonObject
            {
                ["activateMultipleDrivers"] = true,
                ["forcedDriver"] = "monocle",
                ["requireHmd"] = false,
                ["enableHomeApp"] = false,
                ["globalActionSetPriority"] = true,
                ["turnOffScreensTimeout"] = 3600,
                ["standbyTimeout"] = 3600,
                ["pauseCompositorOnStandby"] = false,
                ["allowDisplayLockedMode"] = true,
                ["mirrorViewDisplayMode"] = 0,
                ["motionSmoothing"] = false,
                ["supersampleManualOverride"] = true,
                ["supersampleScale"] = 1.0,
                ["maxRecommendedResolution"] = Math.Max(4096, Math.Max(cfg.RenderWidth, cfg.RenderHeight)),
            },
            ["gpuSpeed"] = new JsonObject
            {
                ["gpuSpeedRenderTargetScale"] = 1.0,
            },
            ["dashboard"] = new JsonObject
            {
                ["enableDashboard"] = true,
            },
            ["driver_monocle"] = new JsonObject
            {
                ["enable"] = true,
                ["loadPriority"] = 1000,
                ["renderWidth"] = cfg.RenderWidth,
                ["renderHeight"] = cfg.RenderHeight,
                ["horizontalFovDeg"] = cfg.HorizontalFovDegrees,
                ["refreshRate"] = cfg.RefreshRateHz,
            },
        };

        // Pre-seed standing room-scale chaperone for universeID "2" (matching driver_monocle)
        // so vrmonitor does not auto-launch steamvr_room_setup and terminate the active VRApplication_Scene.
        var chaperoneJson = new
        {
            jsonid = "chaperone_info",
            universes = new[]
            {
                new
                {
                    collision_bounds = new[]
                    {
                        new[] { new[] { -2.0, 0.0, -2.0 }, new[] { -2.0, 2.4, -2.0 }, new[] { 2.0, 2.4, -2.0 }, new[] { 2.0, 0.0, -2.0 } },
                        new[] { new[] { 2.0, 0.0, -2.0 }, new[] { 2.0, 2.4, -2.0 }, new[] { 2.0, 2.4, 2.0 }, new[] { 2.0, 0.0, 2.0 } },
                        new[] { new[] { 2.0, 0.0, 2.0 }, new[] { 2.0, 2.4, 2.0 }, new[] { -2.0, 2.4, 2.0 }, new[] { -2.0, 0.0, 2.0 } },
                        new[] { new[] { -2.0, 0.0, 2.0 }, new[] { -2.0, 2.4, 2.0 }, new[] { -2.0, 2.4, -2.0 }, new[] { -2.0, 0.0, -2.0 } },
                    },
                    play_area = new[] { 3.0, 3.0 },
                    standing = new { translation = new[] { 0.0, 0.0, 0.0 }, yaw = 0.0 },
                    time = "Sat Nov 28 2026 00:00:00",
                    universeID = "2",
                },
            },
            version = 5,
        };

        var serializerOptions = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(vrPathFile, pathsJson.ToJsonString(serializerOptions));
        File.WriteAllText(settingsFile, settingsJson.ToJsonString(serializerOptions));
        File.WriteAllText(Path.Combine(configDir, "chaperone_info.vrchap"), JsonSerializer.Serialize(chaperoneJson, serializerOptions));

        return new SteamVrSandbox(root, configDir, logDir, vrPathFile, settingsFile, resolvedDriverDir, resolvedPipe, resolvedShm, cfg, ownsRootDirectory);
    }

    public IReadOnlyDictionary<string, string> BuildEnvironmentVariables() =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["VR_PATHREG_OVERRIDE"] = OpenVrPathsFile,
            [DriverPipeProtocol.PipeEnvVar] = DriverPipeProtocol.ToFullWindowsPipePath(DriverPipeName),
            [ShmConstants.ShmEnvVar] = DriverShmName,
            ["MONOCLE_DISPLAY_WIDTH"] = DisplayConfig.RenderWidth.ToString(CultureInfo.InvariantCulture),
            ["MONOCLE_DISPLAY_HEIGHT"] = DisplayConfig.RenderHeight.ToString(CultureInfo.InvariantCulture),
            ["MONOCLE_REFRESH_RATE"] = DisplayConfig.RefreshRateHz.ToString(CultureInfo.InvariantCulture),
            ["MONOCLE_HFOV_DEG"] = DisplayConfig.HorizontalFovDegrees.ToString(CultureInfo.InvariantCulture),
        };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_ownsRootDirectory || !Directory.Exists(RootDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(RootDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"SteamVrSandbox failed to remove temporary directory '{RootDirectory}': {ex.Message}");
        }
    }
}

public readonly record struct DriverInstallResult(bool Success, int ExitCode, string Output, string Error);

public enum DriverRegistrationStatus
{
    AlreadyRegistered,
    RegisteredNow,
    StalePathUpdated,
    DriverDirMissing,
    VrPathRegMissing,
    Failed,
}

public readonly record struct DriverRegistrationCheckResult(
    DriverRegistrationStatus Status,
    bool IsRegistered,
    string DriverDirectory,
    string? HostOpenVrPathsFile,
    string Message);

/// <summary>
/// Manages registering and querying the Monocle OpenVR driver via SteamVR's vrpathreg.exe.
/// </summary>
public static class DriverInstaller
{
    public static string? GetHostOpenVrPathsFile()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return null;
        }
        return Path.Combine(localAppData, "openvr", "openvrpaths.vrpath");
    }

    public static IReadOnlyList<string> ReadExternalDriversFromVrPath(string? openVrPathsFile)
    {
        if (string.IsNullOrWhiteSpace(openVrPathsFile) || !File.Exists(openVrPathsFile))
        {
            return Array.Empty<string>();
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(openVrPathsFile));
            if (doc.RootElement.TryGetProperty("external_drivers", out JsonElement extProp) &&
                extProp.ValueKind == JsonValueKind.Array)
            {
                var result = new List<string>();
                foreach (JsonElement entry in extProp.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String)
                    {
                        string? val = entry.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            result.Add(val);
                        }
                    }
                }
                return result;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"Ignoring unreadable openvrpaths.vrpath '{openVrPathsFile}': {ex.Message}");
        }

        return Array.Empty<string>();
    }

    public static bool IsDriverRegisteredInHost(string driverDirectory, string? hostOpenVrPathsFile = null)
    {
        if (string.IsNullOrWhiteSpace(driverDirectory))
        {
            return false;
        }

        string? pathsFile = string.IsNullOrWhiteSpace(hostOpenVrPathsFile)
            ? GetHostOpenVrPathsFile()
            : hostOpenVrPathsFile;
        IReadOnlyList<string> drivers = ReadExternalDriversFromVrPath(pathsFile);
        string target = NormalizeComparablePath(driverDirectory);
        foreach (string entry in drivers)
        {
            if (string.Equals(NormalizeComparablePath(entry), target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Ensures the specified Monocle driver directory is registered in host openvrpaths.vrpath.
    /// Removes stale Monocle entries pointing to non-existent directories and silently calls vrpathreg.exe when needed.
    /// </summary>
    public static DriverRegistrationCheckResult EnsureDriverRegistered(
        string driverDirectory,
        string? steamVrRuntimePath = null,
        string? hostOpenVrPathsFile = null,
        Func<string, DriverInstallResult>? addDriverRunner = null,
        Func<string, DriverInstallResult>? removeDriverRunner = null)
    {
        if (string.IsNullOrWhiteSpace(driverDirectory))
        {
            return new DriverRegistrationCheckResult(
                DriverRegistrationStatus.DriverDirMissing, false, string.Empty, hostOpenVrPathsFile,
                "Driver directory is empty.");
        }

        string resolvedDriverDir = Path.GetFullPath(driverDirectory);
        string manifestPath = Path.Combine(resolvedDriverDir, "driver.vrdrivermanifest");
        if (!File.Exists(manifestPath))
        {
            return new DriverRegistrationCheckResult(
                DriverRegistrationStatus.DriverDirMissing, false, resolvedDriverDir, hostOpenVrPathsFile,
                $"driver.vrdrivermanifest not found at {resolvedDriverDir}");
        }

        string? pathsFile = string.IsNullOrWhiteSpace(hostOpenVrPathsFile)
            ? GetHostOpenVrPathsFile()
            : hostOpenVrPathsFile;

        IReadOnlyList<string> existingDrivers = ReadExternalDriversFromVrPath(pathsFile);
        string targetNorm = NormalizeComparablePath(resolvedDriverDir);
        bool alreadyRegistered = false;
        var staleMonocleEntries = new List<string>();

        foreach (string entry in existingDrivers)
        {
            string entryNorm = NormalizeComparablePath(entry);
            if (string.Equals(entryNorm, targetNorm, StringComparison.OrdinalIgnoreCase))
            {
                alreadyRegistered = true;
                continue;
            }

            if (IsMonocleDriverPath(entryNorm) && !Directory.Exists(entry))
            {
                staleMonocleEntries.Add(entry);
            }
        }

        string? vrPathReg = addDriverRunner is null || removeDriverRunner is null
            ? FindVrPathReg(steamVrRuntimePath)
            : null;

        bool removedStale = false;
        foreach (string stale in staleMonocleEntries)
        {
            DriverInstallResult rm = removeDriverRunner is not null
                ? removeDriverRunner(stale)
                : RemoveDriver(stale, vrPathReg);
            if (rm.Success)
            {
                removedStale = true;
            }
        }

        if (alreadyRegistered)
        {
            EnsureHostChaperoneUniverse(pathsFile);
            return new DriverRegistrationCheckResult(
                removedStale ? DriverRegistrationStatus.StalePathUpdated : DriverRegistrationStatus.AlreadyRegistered,
                true,
                resolvedDriverDir,
                pathsFile,
                removedStale ? "Updated stale Monocle driver path." : "Monocle driver already registered.");
        }

        if (addDriverRunner is null && string.IsNullOrWhiteSpace(vrPathReg))
        {
            return new DriverRegistrationCheckResult(
                DriverRegistrationStatus.VrPathRegMissing,
                false,
                resolvedDriverDir,
                pathsFile,
                "SteamVR vrpathreg.exe not found.");
        }

        DriverInstallResult addResult = addDriverRunner is not null
            ? addDriverRunner(resolvedDriverDir)
            : AddDriver(resolvedDriverDir, vrPathReg);

        if (!addResult.Success)
        {
            string err = string.IsNullOrWhiteSpace(addResult.Error) ? addResult.Output : addResult.Error;
            return new DriverRegistrationCheckResult(
                DriverRegistrationStatus.Failed,
                false,
                resolvedDriverDir,
                pathsFile,
                $"vrpathreg adddriver failed ({addResult.ExitCode}): {err}".Trim());
        }

        EnsureHostChaperoneUniverse(pathsFile);

        return new DriverRegistrationCheckResult(
            removedStale ? DriverRegistrationStatus.StalePathUpdated : DriverRegistrationStatus.RegisteredNow,
            true,
            resolvedDriverDir,
            pathsFile,
            removedStale ? "Replaced stale Monocle driver path." : "Monocle driver registered automatically.");
    }

    public static string? ReadConfigDirectoryFromVrPath(string? openVrPathsFile)
    {
        if (string.IsNullOrWhiteSpace(openVrPathsFile) || !File.Exists(openVrPathsFile))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(openVrPathsFile));
            if (doc.RootElement.TryGetProperty("config", out JsonElement cfgProp) &&
                cfgProp.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement entry in cfgProp.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String)
                    {
                        string? val = entry.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            return val.Trim();
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"Ignoring unreadable openvrpaths.vrpath '{openVrPathsFile}': {ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// Idempotently creates or merges Monocle's standing universeID "2" entry into the host SteamVR
    /// config directory's chaperone_info.vrchap while preserving all existing universes untouched.
    /// </summary>
    public static bool EnsureHostChaperoneUniverse(string? openVrPathsFile, string universeId = "2")
    {
        string? configDir = ReadConfigDirectoryFromVrPath(openVrPathsFile);
        if (string.IsNullOrWhiteSpace(configDir) || !Directory.Exists(configDir))
        {
            return false;
        }

        string chapPath = Path.Combine(configDir, "chaperone_info.vrchap");
        try
        {
            JsonObject root;
            if (File.Exists(chapPath))
            {
                JsonNode? parsed = JsonNode.Parse(File.ReadAllText(chapPath));
                root = parsed as JsonObject ?? new JsonObject
                {
                    ["jsonid"] = "chaperone_info",
                    ["universes"] = new JsonArray(),
                    ["version"] = 5,
                };
            }
            else
            {
                root = new JsonObject
                {
                    ["jsonid"] = "chaperone_info",
                    ["universes"] = new JsonArray(),
                    ["version"] = 5,
                };
            }

            if (root["jsonid"] is null)
            {
                root["jsonid"] = "chaperone_info";
            }
            if (root["version"] is null)
            {
                root["version"] = 5;
            }

            JsonArray universes;
            if (root["universes"] is JsonArray existingArray)
            {
                universes = existingArray;
            }
            else
            {
                universes = new JsonArray();
                root["universes"] = universes;
            }

            foreach (JsonNode? item in universes)
            {
                if (item is JsonObject uObj &&
                    uObj["universeID"] is JsonValue idVal &&
                    string.Equals(idVal.ToString(), universeId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            universes.Add(CreateDefaultStandingUniverseNode(universeId));
            var serializerOptions = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(chapPath, root.ToJsonString(serializerOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"Failed to merge chaperone_info.vrchap at '{chapPath}': {ex.Message}");
            return false;
        }
    }

    private static JsonObject CreateDefaultStandingUniverseNode(string universeId) =>
        new()
        {
            ["collision_bounds"] = new JsonArray(
                new JsonArray(new JsonArray(-2.0, 0.0, -2.0), new JsonArray(-2.0, 2.4, -2.0), new JsonArray(2.0, 2.4, -2.0), new JsonArray(2.0, 0.0, -2.0)),
                new JsonArray(new JsonArray(2.0, 0.0, -2.0), new JsonArray(2.0, 2.4, -2.0), new JsonArray(2.0, 2.4, 2.0), new JsonArray(2.0, 0.0, 2.0)),
                new JsonArray(new JsonArray(2.0, 0.0, 2.0), new JsonArray(2.0, 2.4, 2.0), new JsonArray(-2.0, 2.4, 2.0), new JsonArray(-2.0, 0.0, 2.0)),
                new JsonArray(new JsonArray(-2.0, 0.0, 2.0), new JsonArray(-2.0, 2.4, 2.0), new JsonArray(-2.0, 2.4, -2.0), new JsonArray(-2.0, 0.0, -2.0))),
            ["play_area"] = new JsonArray(3.0, 3.0),
            ["standing"] = new JsonObject
            {
                ["translation"] = new JsonArray(0.0, 0.0, 0.0),
                ["yaw"] = 0.0,
            },
            ["time"] = "Sat Nov 28 2026 00:00:00",
            ["universeID"] = universeId,
        };

    private static bool IsMonocleDriverPath(string normalizedPath)
    {
        if (string.IsNullOrWhiteSpace(normalizedPath)) return false;
        string trimmed = normalizedPath.TrimEnd('/');
        int lastSlash = trimmed.LastIndexOf('/');
        string leaf = lastSlash >= 0 ? trimmed[(lastSlash + 1)..] : trimmed;
        return string.Equals(leaf, "monocle", StringComparison.OrdinalIgnoreCase);
    }
    public static string? FindSteamVrRuntimePath(string? steamVrRuntimePath = null, string? hostOpenVrPathsFile = null)
    {
        if (!string.IsNullOrWhiteSpace(steamVrRuntimePath))
        {
            return Path.GetFullPath(steamVrRuntimePath);
        }

        string? pathsFile = hostOpenVrPathsFile;
        if (string.IsNullOrWhiteSpace(pathsFile))
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                pathsFile = Path.Combine(localAppData, "openvr", "openvrpaths.vrpath");
            }
        }

        if (!string.IsNullOrWhiteSpace(pathsFile) && File.Exists(pathsFile))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(pathsFile));
                if (doc.RootElement.TryGetProperty("runtime", out JsonElement runtimeProp) &&
                    runtimeProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement entry in runtimeProp.EnumerateArray())
                    {
                        if (entry.ValueKind == JsonValueKind.String)
                        {
                            string? candidate = entry.GetString();
                            if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate))
                            {
                                return Path.GetFullPath(candidate);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Trace.TraceWarning($"Ignoring unreadable host openvrpaths.vrpath '{pathsFile}': {ex.Message}");
            }
        }

        string? vrPathReg = FindVrPathReg();
        if (!string.IsNullOrWhiteSpace(vrPathReg))
        {
            DirectoryInfo? win64Dir = Directory.GetParent(vrPathReg);
            if (win64Dir is not null &&
                string.Equals(win64Dir.Name, "win64", StringComparison.OrdinalIgnoreCase) &&
                win64Dir.Parent is not null &&
                string.Equals(win64Dir.Parent.Name, "bin", StringComparison.OrdinalIgnoreCase) &&
                win64Dir.Parent.Parent is { Exists: true } steamVrRoot)
            {
                return steamVrRoot.FullName;
            }
        }

        const string defaultSteamVrDir = @"C:\Program Files (x86)\Steam\steamapps\common\SteamVR";
        if (Directory.Exists(defaultSteamVrDir))
        {
            return defaultSteamVrDir;
        }

        return null;
    }

    public static string? FindVrPathReg(string? steamVrRuntimePath = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(steamVrRuntimePath))
        {
            candidates.Add(Path.Combine(steamVrRuntimePath, "bin", "win64", "vrpathreg.exe"));
            candidates.Add(Path.Combine(steamVrRuntimePath, "vrpathreg.exe"));
        }

        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFilesX86))
        {
            candidates.Add(Path.Combine(programFilesX86, "Steam", "steamapps", "common", "SteamVR", "bin", "win64", "vrpathreg.exe"));
        }

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            candidates.Add(Path.Combine(programFiles, "Steam", "steamapps", "common", "SteamVR", "bin", "win64", "vrpathreg.exe"));
        }

        candidates.Add(@"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\bin\win64\vrpathreg.exe");

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static DriverInstallResult AddDriver(string driverDirectory, string? vrPathRegPath = null, string? pathRegOverride = null) =>
        RunVrPathReg(vrPathRegPath, ["adddriver", Path.GetFullPath(driverDirectory)], pathRegOverride);

    public static DriverInstallResult RemoveDriver(string driverDirectory, string? vrPathRegPath = null, string? pathRegOverride = null) =>
        RunVrPathReg(vrPathRegPath, ["removedriver", Path.GetFullPath(driverDirectory)], pathRegOverride);

    public static DriverInstallResult ShowStatus(string? vrPathRegPath = null, string? pathRegOverride = null) =>
        RunVrPathReg(vrPathRegPath, ["show"], pathRegOverride);

    public static bool IsDriverListedInOutput(string vrPathRegOutput, string driverDirectory)
    {
        if (string.IsNullOrWhiteSpace(vrPathRegOutput) || string.IsNullOrWhiteSpace(driverDirectory))
        {
            return false;
        }

        string target = NormalizeComparablePath(driverDirectory);
        foreach (string line in vrPathRegOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string normalized = NormalizeComparablePath(line);
            if (normalized.Contains(target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string NormalizeComparablePath(string raw)
    {
        string trimmed = raw.Trim().Trim('"');
        bool isWindowsDrivePath = trimmed.Length >= 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/');
        string normalized = isWindowsDrivePath
            ? trimmed.Replace('\\', '/')
            : Path.GetFullPath(trimmed).Replace('\\', '/');
        return normalized.TrimEnd('/');
    }

    private static DriverInstallResult RunVrPathReg(string? vrPathRegPath, string[] args, string? pathRegOverride)
    {
        string? exe = string.IsNullOrWhiteSpace(vrPathRegPath) ? FindVrPathReg() : vrPathRegPath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            return new DriverInstallResult(false, -1, string.Empty, "vrpathreg.exe not found. Pass --steamvr-path explicitly.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
        if (!string.IsNullOrWhiteSpace(pathRegOverride))
        {
            psi.Environment["VR_PATHREG_OVERRIDE"] = pathRegOverride;
        }

        using Process process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start vrpathreg.exe.");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(10_000);
        return new DriverInstallResult(process.ExitCode == 0, process.ExitCode, stdout, stderr);
    }
}
