using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KLab.Monocle.Core;

public sealed class MonocleUpdateException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public enum MonocleUpdateSourceKind
{
    GitHubReleases = 0,
    StaticManifest = 1,
}

public enum MonocleUpdateState
{
    Idle = 0,
    Checking = 1,
    UpToDate = 2,
    UpdateAvailable = 3,
    Downloading = 4,
    Verifying = 5,
    ReadyToInstall = 6,
    DriverLocked = 7,
    Error = 8,
}

public sealed record MonocleUpdateRelease(
    string Version,
    string AssetName,
    string AssetUrl,
    long AssetSize,
    string? Sha256,
    string? Sha256SumsUrl,
    string ReleasePageUrl,
    string? Notes);

public sealed record MonocleUpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    MonocleUpdateRelease? LatestRelease);

public sealed record MonocleStagedUpdate(
    string Version,
    string StagingDirectory,
    string ReleasePageUrl);

public readonly record struct DriverLockStatus(
    bool IsLocked,
    string? LockedFilePath,
    string Reason);

public sealed record MonocleUpdateStatusSnapshot(
    MonocleUpdateState State,
    string CurrentVersion,
    string? LatestVersion = null,
    float DownloadProgress = 0f,
    string? StatusMessage = null,
    string? ReleasePageUrl = null,
    string? ReleaseNotes = null,
    bool HasStagedUpdate = false)
{
    public static MonocleUpdateStatusSnapshot CreateIdle(string currentVersion) =>
        new(MonocleUpdateState.Idle, currentVersion);
}

/// <summary>
/// Pure, cross-platform GitHub Releases auto-updater core for Monocle.
/// Targets https://api.github.com/repos/k-neco-lab/monocle/releases/latest by default,
/// supports MONOCLE_UPDATE_MANIFEST_URL override for local/CI testing, enforces strict SemVer
/// comparison, mandatory SHA-256 verification via SHA256SUMS.txt, zip-slip protection,
/// SteamVR driver_monocle.dll lock detection, and atomic-safe Windows replacement.
/// </summary>
public static partial class MonocleUpdaterCore
{
    public const string GitHubRepository = "k-neco-lab/monocle";
    public const string DefaultReleaseApiUrl = "https://api.github.com/repos/k-neco-lab/monocle/releases/latest";
    public const string DefaultReleasesPageUrl = "https://github.com/k-neco-lab/monocle/releases/latest";
    public const string ManifestUrlEnvVar = "MONOCLE_UPDATE_MANIFEST_URL";
    public const string AllowLoopbackEnvVar = "MONOCLE_UPDATE_ALLOW_LOOPBACK";
    public const string ExpectedArchiveAssetName = "monocle-win-x64.zip";

    public static readonly string[] AllowedGitHubDownloadPrefixes =
    [
        "https://github.com/k-neco-lab/monocle/releases/download/",
        "https://objects.githubusercontent.com/",
    ];

    [GeneratedRegex(@"\b([0-9a-fA-F]{64})\b", RegexOptions.CultureInvariant)]
    private static partial Regex HexSha256Regex();

    public static string GetCurrentAppVersion(Assembly? assembly = null)
    {
        Assembly asm = assembly ?? Assembly.GetEntryAssembly() ?? typeof(MonocleUpdaterCore).Assembly;
        string? infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            int plusIdx = infoVer.IndexOf('+');
            string clean = plusIdx >= 0 ? infoVer[..plusIdx] : infoVer;
            if (!string.IsNullOrWhiteSpace(clean))
            {
                return clean.Trim();
            }
        }

        Version? ver = asm.GetName().Version;
        if (ver is not null)
        {
            return $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
        }

        return "0.10.0";
    }

    public static string ResolveFeedUrl(string? explicitOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitOverride))
        {
            return explicitOverride.Trim();
        }

        string? envUrl = Environment.GetEnvironmentVariable(ManifestUrlEnvVar);
        if (!string.IsNullOrWhiteSpace(envUrl))
        {
            return envUrl.Trim();
        }

        return DefaultReleaseApiUrl;
    }

    public static bool ResolveAllowLoopback(bool? explicitOverride = null)
    {
        if (explicitOverride.HasValue)
        {
            return explicitOverride.Value;
        }

        string? raw = Environment.GetEnvironmentVariable(AllowLoopbackEnvVar)?.Trim();
        return raw is "1" or "true" or "TRUE" or "True";
    }

    public static string? DeriveHttpsOriginPrefix(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string portPart = uri.IsDefaultPort ? string.Empty : $":{uri.Port}";
        return $"https://{uri.Host.ToLowerInvariant()}{portPart}/";
    }

    public static IReadOnlyList<string> ResolveAllowedDownloadOrigins(string feedUrl)
    {
        if (string.Equals(feedUrl.Trim(), DefaultReleaseApiUrl, StringComparison.OrdinalIgnoreCase))
        {
            return AllowedGitHubDownloadPrefixes;
        }

        string? derived = DeriveHttpsOriginPrefix(feedUrl);
        if (derived is not null)
        {
            var list = new List<string>(AllowedGitHubDownloadPrefixes.Length + 1) { derived };
            list.AddRange(AllowedGitHubDownloadPrefixes);
            return list;
        }

        return AllowedGitHubDownloadPrefixes;
    }

    public static bool IsAllowedDownloadUrl(string url, IReadOnlyList<string> allowedOriginPrefixes, bool allowLoopback)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        string trimmed = url.Trim();
        foreach (string prefix in allowedOriginPrefixes)
        {
            if (!string.IsNullOrWhiteSpace(prefix) &&
                trimmed.StartsWith(prefix.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (allowLoopback &&
            (trimmed.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase) ||
             trimmed.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Parses a SemVer string (optional leading 'v', core numeric components, optional prerelease, optional +build).
    /// </summary>
    public static (int[] Core, string[] Prerelease) ParseSemVer(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            throw new MonocleUpdateException($"Invalid version string '{version}'.");
        }

        string s = version.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
        {
            s = s[1..];
        }

        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
        {
            s = s[..plusIdx];
        }

        string corePart = s;
        string[] prerelease = [];
        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            corePart = s[..dashIdx];
            string prePart = s[(dashIdx + 1)..];
            if (string.IsNullOrWhiteSpace(prePart))
            {
                throw new MonocleUpdateException($"Invalid prerelease segment in version '{version}'.");
            }
            prerelease = prePart.Split('.');
            foreach (string id in prerelease)
            {
                if (string.IsNullOrWhiteSpace(id))
                {
                    throw new MonocleUpdateException($"Empty prerelease identifier in version '{version}'.");
                }
            }
        }

        if (string.IsNullOrWhiteSpace(corePart))
        {
            throw new MonocleUpdateException($"Invalid version string '{version}'.");
        }

        string[] coreTokens = corePart.Split('.');
        if (coreTokens.Length is < 2 or > 4)
        {
            throw new MonocleUpdateException($"Invalid version string '{version}'.");
        }

        var core = new int[coreTokens.Length];
        for (int i = 0; i < coreTokens.Length; i++)
        {
            if (!int.TryParse(coreTokens[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int num))
            {
                throw new MonocleUpdateException($"Invalid numeric component in version '{version}'.");
            }
            core[i] = num;
        }

        return (core, prerelease);
    }

    /// <summary>
    /// Strict SemVer 2.0 comparison: returns true if <paramref name="remoteVersion"/> is strictly newer than <paramref name="currentVersion"/>.
    /// </summary>
    public static bool IsNewerVersion(string remoteVersion, string currentVersion)
    {
        (int[] rCore, string[] rPre) = ParseSemVer(remoteVersion);
        (int[] cCore, string[] cPre) = ParseSemVer(currentVersion);

        int maxCore = Math.Max(rCore.Length, cCore.Length);
        for (int i = 0; i < maxCore; i++)
        {
            int rv = i < rCore.Length ? rCore[i] : 0;
            int cv = i < cCore.Length ? cCore[i] : 0;
            if (rv != cv)
            {
                return rv > cv;
            }
        }

        // Core versions are equal: stable release (no prerelease) > prerelease.
        if (rPre.Length == 0 && cPre.Length == 0)
        {
            return false;
        }
        if (rPre.Length == 0)
        {
            return true;
        }
        if (cPre.Length == 0)
        {
            return false;
        }

        int minPre = Math.Min(rPre.Length, cPre.Length);
        for (int i = 0; i < minPre; i++)
        {
            string ra = rPre[i];
            string ca = cPre[i];
            if (string.Equals(ra, ca, StringComparison.Ordinal))
            {
                continue;
            }

            bool rNum = int.TryParse(ra, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int ri);
            bool cNum = int.TryParse(ca, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int ci);

            if (rNum && cNum)
            {
                return ri > ci;
            }
            if (rNum != cNum)
            {
                // Numeric identifiers have lower precedence than non-numeric identifiers in SemVer 2.0.
                return !rNum;
            }

            return string.CompareOrdinal(ra, ca) > 0;
        }

        return rPre.Length > cPre.Length;
    }

    /// <summary>
    /// Parses either a GitHub Releases API response (`tag_name` + `assets[]`) or a static JSON manifest (`version` + `url`).
    /// </summary>
    public static MonocleUpdateRelease ParseReleasePayload(string json, string feedUrl, bool allowLoopback = false)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new MonocleUpdateException("Release payload is empty.");
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new MonocleUpdateException("Release payload root must be a JSON object.");
        }

        JsonElement root = doc.RootElement;
        IReadOnlyList<string> allowedOrigins = ResolveAllowedDownloadOrigins(feedUrl);

        if (TryGetPropertyIgnoreCase(root, "assets", out JsonElement assetsElem) &&
            assetsElem.ValueKind == JsonValueKind.Array)
        {
            return ParseGitHubReleaseObject(root, assetsElem, allowedOrigins, allowLoopback);
        }

        return ParseStaticManifestObject(root, allowedOrigins, allowLoopback);
    }

    private static MonocleUpdateRelease ParseGitHubReleaseObject(
        JsonElement root,
        JsonElement assetsElem,
        IReadOnlyList<string> allowedOrigins,
        bool allowLoopback)
    {
        if (TryGetBool(root, "draft") == true)
        {
            throw new MonocleUpdateException("Skipping draft GitHub release.");
        }
        if (TryGetBool(root, "prerelease") == true)
        {
            throw new MonocleUpdateException("Skipping prerelease GitHub release.");
        }

        string rawTag = TryGetString(root, "tag_name")
            ?? throw new MonocleUpdateException("GitHub release is missing 'tag_name'.");
        string normalizedVersion = rawTag.Trim().TrimStart('v', 'V').Trim();
        _ = ParseSemVer(normalizedVersion);

        string releasePageUrl = TryGetString(root, "html_url") ?? DefaultReleasesPageUrl;
        string? body = TryGetString(root, "body");

        string? bestAssetName = null;
        string? bestAssetUrl = null;
        long bestAssetSize = 0;
        string? bestDigest = null;
        int bestPriority = -1;
        string? sumsUrl = null;

        foreach (JsonElement asset in assetsElem.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? name = TryGetString(asset, "name");
            string? dlUrl = TryGetString(asset, "browser_download_url");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dlUrl))
            {
                continue;
            }

            string lowerName = name.Trim().ToLowerInvariant();
            if (lowerName == "sha256sums.txt" || lowerName.EndsWith(".sha256", StringComparison.Ordinal) || lowerName.EndsWith(".sha256.txt", StringComparison.Ordinal))
            {
                if (IsAllowedDownloadUrl(dlUrl, allowedOrigins, allowLoopback) && sumsUrl is null)
                {
                    sumsUrl = dlUrl.Trim();
                }
                continue;
            }

            int priority = ScoreReleaseAsset(name);
            if (priority <= bestPriority)
            {
                continue;
            }

            long size = TryGetInt64(asset, "size") ?? 0;
            if (size <= 0)
            {
                continue;
            }

            bestPriority = priority;
            bestAssetName = name.Trim();
            bestAssetUrl = dlUrl.Trim();
            bestAssetSize = size;
            bestDigest = TryReadAssetSha256Digest(asset);
        }

        if (bestAssetName is null || bestAssetUrl is null || bestAssetSize <= 0)
        {
            throw new MonocleUpdateException($"GitHub release does not contain a valid '{ExpectedArchiveAssetName}' asset.");
        }

        if (!IsAllowedDownloadUrl(bestAssetUrl, allowedOrigins, allowLoopback))
        {
            throw new MonocleUpdateException($"Untrusted update asset URL: {bestAssetUrl}");
        }

        if (bestDigest is null && !string.IsNullOrWhiteSpace(body))
        {
            bestDigest = TryParseSha256FromSumsText(body, bestAssetName);
        }

        return new MonocleUpdateRelease(
            Version: normalizedVersion,
            AssetName: bestAssetName,
            AssetUrl: bestAssetUrl,
            AssetSize: bestAssetSize,
            Sha256: bestDigest,
            Sha256SumsUrl: sumsUrl,
            ReleasePageUrl: releasePageUrl,
            Notes: string.IsNullOrWhiteSpace(body) ? null : body.Trim());
    }

    private static MonocleUpdateRelease ParseStaticManifestObject(
        JsonElement root,
        IReadOnlyList<string> allowedOrigins,
        bool allowLoopback)
    {
        string rawVersion = TryGetString(root, "version")
            ?? TryGetString(root, "tag_name")
            ?? throw new MonocleUpdateException("Static manifest is missing 'version'.");
        string normalizedVersion = rawVersion.Trim().TrimStart('v', 'V').Trim();
        _ = ParseSemVer(normalizedVersion);

        string url = TryGetString(root, "url")
            ?? TryGetString(root, "download_url")
            ?? TryGetString(root, "asset_url")
            ?? throw new MonocleUpdateException("Static manifest is missing 'url'.");

        if (!IsAllowedDownloadUrl(url, allowedOrigins, allowLoopback))
        {
            throw new MonocleUpdateException($"Untrusted update asset URL: {url}");
        }

        long size = TryGetInt64(root, "size") ?? 0;
        if (size <= 0)
        {
            throw new MonocleUpdateException("Static manifest is missing a valid positive 'size'.");
        }

        string? sha256 = NormalizeSha256OrNull(TryGetString(root, "sha256"), throwOnInvalid: true);
        string? rawSumsUrl = TryGetString(root, "sha256_sums_url");
        string? sumsUrl = !string.IsNullOrWhiteSpace(rawSumsUrl) && IsAllowedDownloadUrl(rawSumsUrl, allowedOrigins, allowLoopback)
            ? rawSumsUrl.Trim()
            : null;

        string assetName = TryGetString(root, "asset_name") ?? ExpectedArchiveAssetName;
        string releasePageUrl = TryGetString(root, "html_url") ?? TryGetString(root, "release_url") ?? DefaultReleasesPageUrl;
        string? notes = TryGetString(root, "notes") ?? TryGetString(root, "changelog");

        return new MonocleUpdateRelease(
            Version: normalizedVersion,
            AssetName: assetName.Trim(),
            AssetUrl: url.Trim(),
            AssetSize: size,
            Sha256: sha256,
            Sha256SumsUrl: sumsUrl,
            ReleasePageUrl: releasePageUrl.Trim(),
            Notes: string.IsNullOrWhiteSpace(notes) ? null : notes.Trim());
    }

    public static string? TryParseSha256FromSumsText(string content, string assetName)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        string targetFileName = Path.GetFileName(assetName)?.Trim().ToLowerInvariant() ?? string.Empty;
        string? singleFallback = null;
        int totalHashes = 0;

        using var reader = new StringReader(content);
        while (reader.ReadLine() is string line)
        {
            Match match = HexSha256Regex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            string hex = match.Groups[1].Value.ToLowerInvariant();
            totalHashes++;
            singleFallback ??= hex;

            if (!string.IsNullOrEmpty(targetFileName) &&
                line.Contains(targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                return hex;
            }
        }

        return totalHashes == 1 ? singleFallback : null;
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> bytes)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(bytes, hash);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static void VerifyArchiveBytes(byte[] bytes, long expectedSize, string expectedSha256)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (expectedSize <= 0)
        {
            throw new MonocleUpdateException("Expected archive size must be positive.");
        }

        if (bytes.LongLength != expectedSize)
        {
            throw new MonocleUpdateException($"Archive size mismatch: got {bytes.LongLength} bytes, expected {expectedSize} bytes.");
        }

        string? normalizedExpected = NormalizeSha256OrNull(expectedSha256, throwOnInvalid: true);
        if (normalizedExpected is null)
        {
            throw new MonocleUpdateException("Missing expected SHA-256 checksum.");
        }

        string actual = ComputeSha256Hex(bytes);
        if (!string.Equals(actual, normalizedExpected, StringComparison.OrdinalIgnoreCase))
        {
            throw new MonocleUpdateException($"SHA-256 verification failed: got {actual}, expected {normalizedExpected}.");
        }
    }

    /// <summary>
    /// Extracts a verified update zip archive into <paramref name="destinationDirectory"/> with strict
    /// zip-slip path traversal protection. Cleans up <paramref name="destinationDirectory"/> on any failure.
    /// </summary>
    public static void ExtractArchiveSafely(byte[] zipBytes, string destinationDirectory, bool requireMonocleExecutable = true)
    {
        ArgumentNullException.ThrowIfNull(zipBytes);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            throw new ArgumentException("Destination directory is required.", nameof(destinationDirectory));
        }

        string fullDest = Path.GetFullPath(destinationDirectory);
        if (Directory.Exists(fullDest))
        {
            Directory.Delete(fullDest, recursive: true);
        }
        Directory.CreateDirectory(fullDest);
        string destWithSep = fullDest.EndsWith(Path.DirectorySeparatorChar)
            ? fullDest
            : fullDest + Path.DirectorySeparatorChar;

        try
        {
            using var ms = new MemoryStream(zipBytes, writable: false);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

            if (archive.Entries.Count == 0)
            {
                throw new MonocleUpdateException("Update archive is empty.");
            }

            string? commonRootPrefix = DetectSingleWrapperPrefix(archive);

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string rawName = entry.FullName.Replace('\\', '/');
                ValidateArchiveEntryPath(rawName);

                string relative = rawName;
                if (commonRootPrefix is not null && relative.StartsWith(commonRootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    relative = relative[commonRootPrefix.Length..];
                }

                if (string.IsNullOrEmpty(relative) || relative.EndsWith('/'))
                {
                    continue;
                }

                string platformRelative = relative.Replace('/', Path.DirectorySeparatorChar);
                string combined = Path.GetFullPath(Path.Combine(fullDest, platformRelative));
                if (!combined.StartsWith(destWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    throw new MonocleUpdateException($"Zip-slip path traversal blocked for entry '{entry.FullName}'.");
                }

                string? parent = Path.GetDirectoryName(combined);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                using Stream src = entry.Open();
                using FileStream dst = File.Create(combined);
                src.CopyTo(dst);
            }

            if (requireMonocleExecutable)
            {
                string exePath = Path.Combine(fullDest, "Monocle.exe");
                if (!File.Exists(exePath))
                {
                    throw new MonocleUpdateException("Update archive is missing required 'Monocle.exe'.");
                }
            }
        }
        catch
        {
            try
            {
                if (Directory.Exists(fullDest))
                {
                    Directory.Delete(fullDest, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of failed staging directory.
            }
            throw;
        }
    }

    private static void ValidateArchiveEntryPath(string normalizedForwardPath)
    {
        if (string.IsNullOrWhiteSpace(normalizedForwardPath))
        {
            throw new MonocleUpdateException("Archive contains an empty entry name.");
        }

        if (normalizedForwardPath.StartsWith('/') ||
            normalizedForwardPath.Contains("://", StringComparison.Ordinal) ||
            (normalizedForwardPath.Length >= 2 && normalizedForwardPath[1] == ':'))
        {
            throw new MonocleUpdateException($"Absolute path entry rejected in update archive: '{normalizedForwardPath}'.");
        }

        string[] segments = normalizedForwardPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (string seg in segments)
        {
            if (seg == "..")
            {
                throw new MonocleUpdateException($"Zip-slip parent traversal rejected in update archive: '{normalizedForwardPath}'.");
            }
        }
    }

    private static string? DetectSingleWrapperPrefix(ZipArchive archive)
    {
        string? firstRoot = null;
        bool hasDirectMonocleExe = false;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(norm))
            {
                continue;
            }
            if (norm.Equals("Monocle.exe", StringComparison.OrdinalIgnoreCase))
            {
                hasDirectMonocleExe = true;
                break;
            }

            int slash = norm.IndexOf('/');
            if (slash <= 0)
            {
                return null;
            }

            string candidate = norm[..(slash + 1)];
            if (firstRoot is null)
            {
                firstRoot = candidate;
            }
            else if (!string.Equals(firstRoot, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return hasDirectMonocleExe ? null : firstRoot;
    }

    /// <summary>
    /// Checks whether <c>driver\monocle\bin\win64\driver_monocle.dll</c> inside <paramref name="installDirectory"/>
    /// is currently locked (for example by SteamVR's <c>vrserver.exe</c>).
    /// </summary>
    public static DriverLockStatus CheckDriverLockStatus(string installDirectory, Func<bool>? isVrServerRunningProbe = null)
    {
        if (string.IsNullOrWhiteSpace(installDirectory))
        {
            return new DriverLockStatus(false, null, string.Empty);
        }

        string driverDll = Path.Combine(installDirectory, "driver", "monocle", "bin", "win64", "driver_monocle.dll");
        if (File.Exists(driverDll))
        {
            try
            {
                using FileStream _ = new(driverDll, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                return new DriverLockStatus(
                    IsLocked: true,
                    LockedFilePath: driverDll,
                    Reason: "SteamVR 正在占用 driver_monocle.dll，请先关闭 SteamVR 后再点击重试安装。");
            }
            catch (UnauthorizedAccessException)
            {
                return new DriverLockStatus(
                    IsLocked: true,
                    LockedFilePath: driverDll,
                    Reason: "无法写入 driver_monocle.dll（文件被占用或权限不足），请先关闭 SteamVR 后重试。");
            }
        }

        bool vrRunning = isVrServerRunningProbe?.Invoke() ?? false;
        if (vrRunning && File.Exists(driverDll))
        {
            return new DriverLockStatus(
                IsLocked: true,
                LockedFilePath: driverDll,
                Reason: "检测到 SteamVR (vrserver) 正在运行，为避免驱动更新冲突，请先关闭 SteamVR 后重试。");
        }

        return new DriverLockStatus(false, null, string.Empty);
    }

    /// <summary>
    /// Generates a self-contained PowerShell script that waits for <paramref name="parentPid"/> to exit,
    /// verifies <c>driver_monocle.dll</c> is unlocked before overwriting anything, safely replaces files
    /// with rollback on failure while preserving user configuration (<c>%APPDATA%\Monocle\bindings.json</c>),
    /// and restarts the updated <c>Monocle.exe</c>.
    /// </summary>
    public static string BuildWindowsApplyScript(
        int parentPid,
        string stagingDirectory,
        string installDirectory,
        string executableName = "Monocle.exe")
    {
        string stageEsc = EscapePowerShellSingleQuoted(Path.GetFullPath(stagingDirectory));
        string installEsc = EscapePowerShellSingleQuoted(Path.GetFullPath(installDirectory));
        string exeEsc = EscapePowerShellSingleQuoted(executableName);

        return $$"""
            $ErrorActionPreference = 'Stop'
            $parentPid = {{parentPid}}
            $stagingDir = '{{stageEsc}}'
            $installDir = '{{installEsc}}'
            $exePath = Join-Path $installDir '{{exeEsc}}'
            $driverDll = Join-Path $installDir 'driver\monocle\bin\win64\driver_monocle.dll'
            $backupDir = Join-Path ([System.IO.Path]::GetDirectoryName($stagingDir)) ("backup-" + [Guid]::NewGuid().ToString("N"))

            # 1. Wait for current Monocle.exe to exit (up to 15s)
            for ($i = 0; $i -lt 75; $i++) {
                if (-not (Get-Process -Id $parentPid -ErrorAction SilentlyContinue)) { break }
                Start-Sleep -Milliseconds 200
            }

            # 2. Verify driver_monocle.dll is not locked by vrserver.exe before touching any file
            if (Test-Path $driverDll) {
                $unlocked = $false
                for ($i = 0; $i -lt 25; $i++) {
                    try {
                        $fs = [System.IO.File]::Open($driverDll, 'Open', 'ReadWrite', 'None')
                        $fs.Close()
                        $unlocked = $true
                        break
                    } catch {
                        Start-Sleep -Milliseconds 200
                    }
                }
                if (-not $unlocked) {
                    if (Test-Path $exePath) { Start-Process -FilePath $exePath -WorkingDirectory $installDir }
                    exit 2
                }
            }

            # 3. Copy staged files with backup and rollback on failure (never touches %APPDATA%\Monocle\bindings.json)
            $stagedFiles = Get-ChildItem -Path $stagingDir -Recurse -File
            New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
            $copied = New-Object System.Collections.Generic.List[string]
            try {
                foreach ($file in $stagedFiles) {
                    $rel = $file.FullName.Substring($stagingDir.Length).TrimStart('\', '/')
                    $dest = Join-Path $installDir $rel
                    $destParent = Split-Path -Parent $dest
                    if (-not (Test-Path $destParent)) { New-Item -ItemType Directory -Path $destParent -Force | Out-Null }

                    if (Test-Path $dest) {
                        $bak = Join-Path $backupDir $rel
                        $bakParent = Split-Path -Parent $bak
                        if (-not (Test-Path $bakParent)) { New-Item -ItemType Directory -Path $bakParent -Force | Out-Null }
                        Copy-Item -Path $dest -Destination $bak -Force
                    }
                    Copy-Item -Path $file.FullName -Destination $dest -Force
                    $copied.Add($rel) | Out-Null
                }
            } catch {
                foreach ($rel in $copied) {
                    $bak = Join-Path $backupDir $rel
                    $dest = Join-Path $installDir $rel
                    if (Test-Path $bak) {
                        Copy-Item -Path $bak -Destination $dest -Force -ErrorAction SilentlyContinue
                    }
                }
                if (Test-Path $exePath) { Start-Process -FilePath $exePath -WorkingDirectory $installDir }
                exit 1
            } finally {
                Remove-Item -Path $backupDir -Recurse -Force -ErrorAction SilentlyContinue
                Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
            }

            # 4. Restart updated Monocle.exe
            if (Test-Path $exePath) {
                Start-Process -FilePath $exePath -WorkingDirectory $installDir
            }
            """;
    }

    public static string GetDefaultUpdatesRootDirectory()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
        {
            local = Path.GetTempPath();
        }
        return Path.Combine(local, "Monocle", "updates");
    }

    public static bool LaunchWindowsApplyScript(
        string stagingDirectory,
        string installDirectory,
        out string? errorMessage)
    {
        errorMessage = null;
        if (!OperatingSystem.IsWindows())
        {
            errorMessage = "In-place update apply is only supported on Windows.";
            return false;
        }

        try
        {
            string updatesRoot = Path.GetDirectoryName(Path.GetFullPath(stagingDirectory))
                ?? GetDefaultUpdatesRootDirectory();
            Directory.CreateDirectory(updatesRoot);
            string scriptPath = Path.Combine(updatesRoot, $"apply-update-{Guid.NewGuid():N}.ps1");
            string script = BuildWindowsApplyScript(Environment.ProcessId, stagingDirectory, installDirectory);
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-WindowStyle");
            psi.ArgumentList.Add("Hidden");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);

            Process? proc = Process.Start(psi);
            if (proc is null)
            {
                errorMessage = "无法启动更新辅助进程。";
                return false;
            }
            proc.Dispose();
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"启动更新脚本失败：{ex.Message}";
            return false;
        }
    }

    private static string EscapePowerShellSingleQuoted(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    private static int ScoreReleaseAsset(string name)
    {
        string lower = name.Trim().ToLowerInvariant();
        if (lower == ExpectedArchiveAssetName)
        {
            return 100;
        }
        if (lower.EndsWith(".zip", StringComparison.Ordinal) && lower.Contains("monocle", StringComparison.Ordinal) && lower.Contains("win", StringComparison.Ordinal))
        {
            return 80;
        }
        if (lower.EndsWith(".zip", StringComparison.Ordinal) && lower.Contains("monocle", StringComparison.Ordinal))
        {
            return 50;
        }
        return -1;
    }

    private static string? TryReadAssetSha256Digest(JsonElement asset)
    {
        string? raw = TryGetString(asset, "digest") ?? TryGetString(asset, "sha256");
        return NormalizeSha256OrNull(raw, throwOnInvalid: false);
    }

    private static string? NormalizeSha256OrNull(string? raw, bool throwOnInvalid)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string s = raw.Trim();
        if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            s = s[7..].Trim();
        }

        string lower = s.ToLowerInvariant();
        bool valid = lower.Length == 64 && lower.All(static c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
        if (!valid)
        {
            if (throwOnInvalid)
            {
                throw new MonocleUpdateException("Invalid SHA-256 digest (expected 64 hexadecimal characters).");
            }
            return null;
        }

        return lower;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? TryGetString(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out JsonElement val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static bool? TryGetBool(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out JsonElement val) && (val.ValueKind == JsonValueKind.True || val.ValueKind == JsonValueKind.False)
            ? val.GetBoolean()
            : null;

    private static long? TryGetInt64(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out JsonElement val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out long n)
            ? n
            : null;
}

/// <summary>
/// Async HTTP client that checks GitHub Releases (or MONOCLE_UPDATE_MANIFEST_URL), downloads
/// monocle-win-x64.zip + SHA256SUMS.txt, verifies SHA-256 strictly, and stages safely for install.
/// </summary>
public sealed class MonocleUpdateClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _feedUrl;
    private readonly bool _allowLoopback;
    private bool _disposed;

    public string CurrentVersion { get; }
    public string FeedUrl => _feedUrl;

    public MonocleUpdateClient(
        string? currentVersion = null,
        string? feedUrlOverride = null,
        bool? allowLoopback = null,
        HttpMessageHandler? handler = null)
    {
        CurrentVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? MonocleUpdaterCore.GetCurrentAppVersion()
            : currentVersion.Trim();
        _feedUrl = MonocleUpdaterCore.ResolveFeedUrl(feedUrlOverride);
        _allowLoopback = MonocleUpdaterCore.ResolveAllowLoopback(allowLoopback)
            || _feedUrl.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase)
            || _feedUrl.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase);

        if (handler is not null)
        {
            _http = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(5) };
            _ownsHttp = true;
        }
        else
        {
            _http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            _ownsHttp = true;
        }

        _http.DefaultRequestHeaders.UserAgent.Clear();
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("KLab-Monocle", CurrentVersion));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public async Task<MonocleUpdateCheckResult> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var req = new HttpRequestMessage(HttpMethod.Get, _feedUrl);
        using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new MonocleUpdateException($"Update check failed with HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");
        }

        string json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        MonocleUpdateRelease release = MonocleUpdaterCore.ParseReleasePayload(json, _feedUrl, _allowLoopback);
        bool newer = MonocleUpdaterCore.IsNewerVersion(release.Version, CurrentVersion);
        return new MonocleUpdateCheckResult(newer, CurrentVersion, release);
    }

    public async Task<MonocleStagedUpdate> DownloadAndStageUpdateAsync(
        MonocleUpdateRelease release,
        string? stagingRootDirectory = null,
        IProgress<float>? progress = null,
        bool requireMonocleExecutable = true,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(release);

        IReadOnlyList<string> allowedOrigins = MonocleUpdaterCore.ResolveAllowedDownloadOrigins(_feedUrl);
        if (!MonocleUpdaterCore.IsAllowedDownloadUrl(release.AssetUrl, allowedOrigins, _allowLoopback))
        {
            throw new MonocleUpdateException($"Untrusted update asset URL: {release.AssetUrl}");
        }

        // 1. Resolve mandatory SHA-256 digest (inline or from SHA256SUMS.txt)
        string? expectedSha256 = release.Sha256;
        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            if (string.IsNullOrWhiteSpace(release.Sha256SumsUrl))
            {
                throw new MonocleUpdateException("Release is missing SHA256SUMS.txt checksum; refusing unverified download.");
            }
            if (!MonocleUpdaterCore.IsAllowedDownloadUrl(release.Sha256SumsUrl, allowedOrigins, _allowLoopback))
            {
                throw new MonocleUpdateException($"Untrusted SHA256SUMS URL: {release.Sha256SumsUrl}");
            }

            string sumsText = await _http.GetStringAsync(release.Sha256SumsUrl, cancellationToken).ConfigureAwait(false);
            expectedSha256 = MonocleUpdaterCore.TryParseSha256FromSumsText(sumsText, release.AssetName);
            if (string.IsNullOrWhiteSpace(expectedSha256))
            {
                throw new MonocleUpdateException($"SHA256SUMS.txt does not contain a valid checksum for '{release.AssetName}'.");
            }
        }

        // 2. Download archive bytes with progress reporting
        byte[] archiveBytes = await DownloadBytesWithProgressAsync(release.AssetUrl, release.AssetSize, progress, cancellationToken).ConfigureAwait(false);

        // 3. Strict size + SHA-256 verification
        MonocleUpdaterCore.VerifyArchiveBytes(archiveBytes, release.AssetSize, expectedSha256);

        // 4. Zip-slip safe extraction into clean staging directory
        string root = string.IsNullOrWhiteSpace(stagingRootDirectory)
            ? MonocleUpdaterCore.GetDefaultUpdatesRootDirectory()
            : Path.GetFullPath(stagingRootDirectory);
        string stagingDir = Path.Combine(root, $"stage-{release.Version}-{Guid.NewGuid():N}");
        MonocleUpdaterCore.ExtractArchiveSafely(archiveBytes, stagingDir, requireMonocleExecutable);

        return new MonocleStagedUpdate(release.Version, stagingDir, release.ReleasePageUrl);
    }

    private async Task<byte[]> DownloadBytesWithProgressAsync(
        string url,
        long expectedSize,
        IProgress<float>? progress,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new MonocleUpdateException($"Update download failed with HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");
        }

        long totalBytes = resp.Content.Headers.ContentLength ?? expectedSize;
        await using Stream stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var ms = new MemoryStream(totalBytes > 0 && totalBytes < int.MaxValue ? (int)totalBytes : 65536);

        byte[] buffer = new byte[65536];
        long downloaded = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            ms.Write(buffer, 0, read);
            downloaded += read;
            if (totalBytes > 0)
            {
                progress?.Report(Math.Clamp((float)downloaded / totalBytes, 0f, 1f));
            }
        }

        progress?.Report(1f);
        return ms.ToArray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
