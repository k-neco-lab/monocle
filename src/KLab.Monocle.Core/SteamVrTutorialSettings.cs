using System.Text.Json;
using System.Text.Json.Nodes;

namespace KLab.Monocle.Core;

/// <summary>
/// Losslessly ensures SteamVR's persistent dashboard/hands tutorial overlay flags are marked completed
/// in <c>steamvr.vrsettings</c> so <c>vrcompositor.exe</c> and <c>driver_vrlink.dll</c> never spawn the
/// left-hand "Toggle Dashboard / System: Click" tutorial callout.
/// </summary>
public static class SteamVrTutorialSettings
{
    public const string SteamVrSection = "steamvr";
    public const string NativeChaperoneTutorialKey = "haveStartedTutorialForNativeChaperoneDriver";
    public const string VrLinkSection = "driver_vrlink";
    public const string VrLinkHandsTutorialKey = "requestedDashboardTutorialForHands";
    public const string DefaultSteamConfigSettingsPath = @"C:\Program Files (x86)\Steam\config\steamvr.vrsettings";

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    public static string? ResolveSettingsFilePath(
        string? vrpathFilePath = null,
        string? fallbackSettingsPath = null)
    {
        string vrpath = vrpathFilePath ?? GetDefaultVrPathFile();
        if (!string.IsNullOrWhiteSpace(vrpath) && File.Exists(vrpath))
        {
            try
            {
                string? configDir = TryReadFirstConfigRoot(File.ReadAllText(vrpath));
                if (!string.IsNullOrWhiteSpace(configDir))
                {
                    string candidate = Path.Combine(configDir, "steamvr.vrsettings");
                    if (File.Exists(candidate) || Directory.Exists(configDir))
                    {
                        return candidate;
                    }
                }
            }
            catch
            {
                // Fall back to default Steam config path.
            }
        }

        string fallback = fallbackSettingsPath ?? DefaultSteamConfigSettingsPath;
        if (!string.IsNullOrWhiteSpace(fallback))
        {
            string? dir = Path.GetDirectoryName(fallback);
            if (File.Exists(fallback) || (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)))
            {
                return fallback;
            }
        }

        return null;
    }

    public static string? TryReadFirstConfigRoot(string vrpathJson)
    {
        if (string.IsNullOrWhiteSpace(vrpathJson))
        {
            return null;
        }

        using JsonDocument doc = JsonDocument.Parse(vrpathJson, ParseOptions);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(prop.Name, "config", StringComparison.OrdinalIgnoreCase) &&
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

    /// <summary>
    /// Ensures both tutorial-completed boolean keys are <c>true</c> while preserving all other sections and keys.
    /// </summary>
    public static string EnsureSuppressedInJson(string? existingJson, out bool changed)
    {
        JsonObject root;
        if (string.IsNullOrWhiteSpace(existingJson))
        {
            root = new JsonObject();
        }
        else
        {
            JsonNode? parsed = JsonNode.Parse(existingJson, documentOptions: ParseOptions);
            if (parsed is not JsonObject obj)
            {
                throw new JsonException("steamvr.vrsettings root must be a JSON object.");
            }
            root = obj;
        }

        bool c1 = EnsureSectionBoolTrue(root, SteamVrSection, NativeChaperoneTutorialKey);
        bool c2 = EnsureSectionBoolTrue(root, VrLinkSection, VrLinkHandsTutorialKey);
        changed = c1 || c2;

        if (!changed && !string.IsNullOrWhiteSpace(existingJson))
        {
            return existingJson;
        }

        return root.ToJsonString(WriteOptions);
    }

    /// <summary>
    /// Safely checks and updates <c>steamvr.vrsettings</c> on disk if either tutorial key is missing or false.
    /// Never throws; returns <c>true</c> if the file was updated.
    /// </summary>
    public static bool EnsureSuppressedOnDisk(string? settingsPath = null, string? vrpathFilePath = null)
    {
        try
        {
            string? targetPath = string.IsNullOrWhiteSpace(settingsPath)
                ? ResolveSettingsFilePath(vrpathFilePath)
                : settingsPath;
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                return false;
            }

            string? existing = File.Exists(targetPath) ? File.ReadAllText(targetPath) : null;
            string updated = EnsureSuppressedInJson(existing, out bool changed);
            if (!changed)
            {
                return false;
            }

            string? dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmpPath = targetPath + $".monocle.{Environment.ProcessId}.tmp";
            File.WriteAllText(tmpPath, updated);
            File.Move(tmpPath, targetPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool EnsureSectionBoolTrue(JsonObject root, string sectionName, string keyName)
    {
        if (root[sectionName] is not JsonObject section)
        {
            section = new JsonObject();
            root[sectionName] = section;
        }

        if (section[keyName] is JsonValue val && val.TryGetValue(out bool existingBool) && existingBool)
        {
            return false;
        }

        section[keyName] = true;
        return true;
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
}
