using System.Diagnostics;
using System.Text.Json;

namespace KLab.Monocle.Core;

/// <summary>
/// Discovers and launches SteamVR without spawning a console window, with built-in launch cooldown.
/// Priority:
/// 1) %LOCALAPPDATA%\openvr\openvrpaths.vrpath -> runtime[0]\bin\win64\vrstartup.exe
/// 2) C:\Program Files (x86)\Steam\steamapps\common\SteamVR\bin\win64\vrstartup.exe
/// 3) steam://rungameid/250820
/// </summary>
public sealed class SteamVrLauncher
{
    public const string DefaultSteamVrExecutable = @"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\bin\win64\vrstartup.exe";
    public const string SteamAppUri = "steam://rungameid/250820";

    private readonly double _cooldownSeconds;
    private readonly Func<ProcessStartInfo, bool> _starter;
    private double _launchCooldownUntil = double.NegativeInfinity;

    public SteamVrLauncher(double cooldownSeconds = 12.0, Func<ProcessStartInfo, bool>? starter = null)
    {
        _cooldownSeconds = Math.Max(1.0, cooldownSeconds);
        _starter = starter ?? DefaultStartProcess;
    }

    public bool IsLaunching(double nowSeconds) => nowSeconds < _launchCooldownUntil;

    public void ResetCooldown()
    {
        _launchCooldownUntil = double.NegativeInfinity;
    }

    public bool TryLaunch(double nowSeconds, out string statusMessage)
    {
        if (IsLaunching(nowSeconds))
        {
            statusMessage = "正在启动 SteamVR，请稍候…";
            return false;
        }

        string? exePath = ResolveVrStartupExecutable();
        ProcessStartInfo psi;
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
        }
        else
        {
            psi = new ProcessStartInfo
            {
                FileName = SteamAppUri,
                UseShellExecute = true,
                CreateNoWindow = true,
            };
        }

        try
        {
            if (_starter(psi))
            {
                _launchCooldownUntil = nowSeconds + _cooldownSeconds;
                statusMessage = "正在启动 SteamVR…";
                return true;
            }

            statusMessage = "启动 SteamVR 失败，请手动打开 SteamVR";
            return false;
        }
        catch (Exception ex)
        {
            statusMessage = $"启动 SteamVR 失败：{ex.Message}";
            return false;
        }
    }

    public static string? ResolveVrStartupExecutable(
        string? vrpathFilePath = null,
        string? fallbackSteamVrExePath = null)
    {
        string vrpath = vrpathFilePath ?? GetDefaultVrPathFile();
        if (!string.IsNullOrWhiteSpace(vrpath) && File.Exists(vrpath))
        {
            try
            {
                string? runtimeRoot = TryReadFirstRuntimeRoot(File.ReadAllText(vrpath));
                if (!string.IsNullOrWhiteSpace(runtimeRoot))
                {
                    string candidate = Path.Combine(runtimeRoot, "bin", "win64", "vrstartup.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
            catch
            {
                // Ignore malformed vrpath and fall back to default Steam path.
            }
        }

        string fallback = fallbackSteamVrExePath ?? DefaultSteamVrExecutable;
        if (!string.IsNullOrWhiteSpace(fallback) && File.Exists(fallback))
        {
            return fallback;
        }

        return null;
    }

    public static string? TryReadFirstRuntimeRoot(string vrpathJson)
    {
        if (string.IsNullOrWhiteSpace(vrpathJson))
        {
            return null;
        }

        using JsonDocument doc = JsonDocument.Parse(vrpathJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(prop.Name, "runtime", StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in prop.Value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string? path = item.GetString();
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            return path;
                        }
                    }
                }
            }
        }

        return null;
    }

    private static string GetDefaultVrPathFile()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return string.Empty;
        }

        return Path.Combine(localAppData, "openvr", "openvrpaths.vrpath");
    }

    private static bool DefaultStartProcess(ProcessStartInfo psi)
    {
        using Process? proc = Process.Start(psi);
        return proc is not null || psi.UseShellExecute;
    }
}
