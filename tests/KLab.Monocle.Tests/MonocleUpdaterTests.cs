using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleUpdaterTests
{
    [Theory]
    [InlineData("0.11.0", "0.10.0", true)]
    [InlineData("v0.10.1", "0.10.0", true)]
    [InlineData("1.0.0", "0.10.0", true)]
    [InlineData("0.10.0", "0.10.0", false)]
    [InlineData("0.9.9", "0.10.0", false)]
    [InlineData("0.10.0", "0.10.0-rc.1", true)]
    [InlineData("0.10.0-rc.2", "0.10.0-rc.1", true)]
    [InlineData("0.10.0-rc.1", "0.10.0", false)]
    [InlineData("0.10.0+build.42", "0.10.0", false)]
    public void SemVer_IsNewerVersion_ComparesStrictly(string remote, string current, bool expectedNewer)
    {
        Assert.Equal(expectedNewer, MonocleUpdaterCore.IsNewerVersion(remote, current));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-version")]
    [InlineData("v")]
    [InlineData("1.2.x")]
    public void SemVer_InvalidVersion_ThrowsMonocleUpdateException(string bad)
    {
        Assert.Throws<MonocleUpdateException>(() => MonocleUpdaterCore.ParseSemVer(bad));
    }

    [Fact]
    public void ParseGitHubRelease_ExtractsArchiveAndSha256Sums_AndRejectsUntrustedOrigins()
    {
        const string validJson = """
            {
              "tag_name": "v0.11.0",
              "html_url": "https://github.com/k-neco-lab/monocle/releases/tag/v0.11.0",
              "draft": false,
              "prerelease": false,
              "body": "Release notes for v0.11.0",
              "assets": [
                {
                  "name": "monocle-win-x64.zip",
                  "size": 1234567,
                  "browser_download_url": "https://github.com/k-neco-lab/monocle/releases/download/v0.11.0/monocle-win-x64.zip"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "size": 128,
                  "browser_download_url": "https://github.com/k-neco-lab/monocle/releases/download/v0.11.0/SHA256SUMS.txt"
                }
              ]
            }
            """;

        MonocleUpdateRelease rel = MonocleUpdaterCore.ParseReleasePayload(validJson, MonocleUpdaterCore.DefaultReleaseApiUrl);
        Assert.Equal("0.11.0", rel.Version);
        Assert.Equal("monocle-win-x64.zip", rel.AssetName);
        Assert.Equal(1234567, rel.AssetSize);
        Assert.EndsWith("/monocle-win-x64.zip", rel.AssetUrl);
        Assert.EndsWith("/SHA256SUMS.txt", rel.Sha256SumsUrl);
        Assert.Equal("Release notes for v0.11.0", rel.Notes);

        // Untrusted third-party download origin must be rejected
        string untrustedJson = validJson.Replace(
            "https://github.com/k-neco-lab/monocle/releases/download/v0.11.0/monocle-win-x64.zip",
            "https://evil.example.com/monocle-win-x64.zip");
        Assert.Throws<MonocleUpdateException>(() =>
            MonocleUpdaterCore.ParseReleasePayload(untrustedJson, MonocleUpdaterCore.DefaultReleaseApiUrl));

        // Draft and prerelease must be skipped
        string draftJson = validJson.Replace("\"draft\": false", "\"draft\": true");
        Assert.Throws<MonocleUpdateException>(() =>
            MonocleUpdaterCore.ParseReleasePayload(draftJson, MonocleUpdaterCore.DefaultReleaseApiUrl));
    }

    [Fact]
    public void Sha256Sums_ParseAndVerify_AcceptsValidAndRejectsTampered()
    {
        byte[] payload = Encoding.UTF8.GetBytes("monocle-archive-payload-v0.11.0");
        string realHash = MonocleUpdaterCore.ComputeSha256Hex(payload);
        string otherHash = new('a', 64);

        string sumsTxt = $"""
            {otherHash}  KLab.Monocle.Testing.0.11.0.nupkg
            {realHash}  monocle-win-x64.zip
            """;

        string? parsed = MonocleUpdaterCore.TryParseSha256FromSumsText(sumsTxt, "monocle-win-x64.zip");
        Assert.Equal(realHash, parsed);

        // Valid payload passes
        MonocleUpdaterCore.VerifyArchiveBytes(payload, payload.Length, parsed!);

        // Tampered byte fails
        byte[] tampered = (byte[])payload.Clone();
        tampered[0] ^= 0xFF;
        Assert.Throws<MonocleUpdateException>(() =>
            MonocleUpdaterCore.VerifyArchiveBytes(tampered, payload.Length, parsed!));

        // Wrong size fails
        Assert.Throws<MonocleUpdateException>(() =>
            MonocleUpdaterCore.VerifyArchiveBytes(payload, payload.Length + 1, parsed!));
    }

    [Fact]
    public void ExtractArchiveSafely_BlocksZipSlipAndCleansStagingDirectory()
    {
        byte[] maliciousZip = BuildZipBytes(
            ("Monocle.exe", Encoding.UTF8.GetBytes("MZ-ok")),
            ("../../evil.dll", Encoding.UTF8.GetBytes("pwned")));

        string tempRoot = Path.Combine(Path.GetTempPath(), $"monocle-zipslip-{Guid.NewGuid():N}");
        string stageDir = Path.Combine(tempRoot, "stage");
        try
        {
            Assert.Throws<MonocleUpdateException>(() =>
                MonocleUpdaterCore.ExtractArchiveSafely(maliciousZip, stageDir));

            // Failed extraction must clean up staging directory completely
            Assert.False(Directory.Exists(stageDir));
            Assert.False(File.Exists(Path.Combine(tempRoot, "evil.dll")));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task EndToEnd_LocalHttpServer_ChecksDownloadsVerifiesExtractsAndPreservesBindings()
    {
        byte[] zipBytes = BuildZipBytes(
            ("Monocle.exe", Encoding.UTF8.GetBytes("MZ-new-monocle-0.11.0")),
            ("driver/monocle/bin/win64/driver_monocle.dll", Encoding.UTF8.GetBytes("MZ-new-driver")),
            ("LICENSE", Encoding.UTF8.GetBytes("GNU GENERAL PUBLIC LICENSE Version 3")));
        string zipSha = MonocleUpdaterCore.ComputeSha256Hex(zipBytes);
        string sumsBody = $"{zipSha}  monocle-win-x64.zip\n";

        string tempRoot = Path.Combine(Path.GetTempPath(), $"monocle-e2e-upd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        // Create a simulated user bindings file to confirm updater never touches user config
        string userBindingsPath = Path.Combine(tempRoot, "bindings.json");
        var userBindings = MonocleBindingsConfig.CreateDefault();
        userBindings.MouseSensitivityDegreesPerPixel = 0.27f;
        userBindings.AutoCheckUpdates = true;
        userBindings.SaveToFile(userBindingsPath);

        using var server = new LocalLoopbackHttpServer((path, userAgent) =>
        {
            Assert.Contains("KLab-Monocle/0.10.0", userAgent, StringComparison.Ordinal);
            return path switch
            {
                "/releases/latest" => (200, "application/json", Encoding.UTF8.GetBytes($$"""
                    {
                      "tag_name": "v0.11.0",
                      "html_url": "https://github.com/k-neco-lab/monocle/releases/tag/v0.11.0",
                      "draft": false,
                      "prerelease": false,
                      "body": "Test release v0.11.0",
                      "assets": [
                        {
                          "name": "monocle-win-x64.zip",
                          "size": {{zipBytes.Length}},
                          "browser_download_url": "__BASE__/download/monocle-win-x64.zip"
                        },
                        {
                          "name": "SHA256SUMS.txt",
                          "size": {{Encoding.UTF8.GetByteCount(sumsBody)}},
                          "browser_download_url": "__BASE__/download/SHA256SUMS.txt"
                        }
                      ]
                    }
                    """)),
                "/download/SHA256SUMS.txt" => (200, "text/plain", Encoding.UTF8.GetBytes(sumsBody)),
                "/download/monocle-win-x64.zip" => (200, "application/zip", zipBytes),
                _ => (404, "text/plain", Encoding.UTF8.GetBytes("not found")),
            };
        });

        try
        {
            using var client = new MonocleUpdateClient(
                currentVersion: "0.10.0",
                feedUrlOverride: $"{server.BaseUrl}/releases/latest",
                allowLoopback: true);

            MonocleUpdateCheckResult check = await client.CheckForUpdateAsync();
            Assert.True(check.IsUpdateAvailable);
            Assert.NotNull(check.LatestRelease);
            Assert.Equal("0.11.0", check.LatestRelease!.Version);

            MonocleStagedUpdate staged = await client.DownloadAndStageUpdateAsync(
                check.LatestRelease,
                stagingRootDirectory: Path.Combine(tempRoot, "updates"));

            Assert.Equal("0.11.0", staged.Version);
            Assert.True(File.Exists(Path.Combine(staged.StagingDirectory, "Monocle.exe")));
            Assert.True(File.Exists(Path.Combine(staged.StagingDirectory, "driver", "monocle", "bin", "win64", "driver_monocle.dll")));
            Assert.Equal("MZ-new-monocle-0.11.0", File.ReadAllText(Path.Combine(staged.StagingDirectory, "Monocle.exe")));

            // User bindings remain completely untouched
            MonocleBindingsConfig reloaded = MonocleBindingsConfig.LoadFromFile(userBindingsPath);
            Assert.Equal(0.27f, reloaded.MouseSensitivityDegreesPerPixel, precision: 3);
            Assert.True(reloaded.AutoCheckUpdates);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void DriverLockCheck_DetectsLockedDriverAndApplyScriptIncludesLockGuardAndRollback()
    {
        string tempInstall = Path.Combine(Path.GetTempPath(), $"monocle-lock-{Guid.NewGuid():N}");
        string driverDir = Path.Combine(tempInstall, "driver", "monocle", "bin", "win64");
        Directory.CreateDirectory(driverDir);
        string driverDll = Path.Combine(driverDir, "driver_monocle.dll");
        File.WriteAllBytes(driverDll, [0x4D, 0x5A, 0x00, 0x00]);

        try
        {
            // Unlocked when no process holds exclusive handle and vrserver probe is false
            DriverLockStatus unlocked = MonocleUpdaterCore.CheckDriverLockStatus(tempInstall, () => false);
            Assert.False(unlocked.IsLocked);

            // Locked when vrserver probe reports running
            DriverLockStatus vrRunningLock = MonocleUpdaterCore.CheckDriverLockStatus(tempInstall, () => true);
            Assert.True(vrRunningLock.IsLocked);
            Assert.Contains("SteamVR", vrRunningLock.Reason, StringComparison.OrdinalIgnoreCase);

            // Generated PowerShell apply script checks parentPid, driver_monocle.dll lock, backup/rollback, and restarts Monocle.exe
            string script = MonocleUpdaterCore.BuildWindowsApplyScript(12345, Path.Combine(tempInstall, "stage"), tempInstall);
            Assert.Contains("$parentPid = 12345", script);
            Assert.Contains("driver_monocle.dll", script);
            Assert.Contains("backupDir", script);
            Assert.Contains("Start-Process -FilePath $exePath", script);
        }
        finally
        {
            if (Directory.Exists(tempInstall)) Directory.Delete(tempInstall, recursive: true);
        }
    }

    private static byte[] BuildZipBytes(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data) in entries)
            {
                ZipArchiveEntry entry = zip.CreateEntry(name);
                using Stream s = entry.Open();
                s.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    private sealed class LocalLoopbackHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptTask;
        private readonly Func<string, string, (int Status, string ContentType, byte[] Body)> _handler;

        public string BaseUrl { get; }

        public LocalLoopbackHttpServer(Func<string, string, (int Status, string ContentType, byte[] Body)> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}";
            _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(() => HandleClientAsync(client), ct);
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            await using (NetworkStream stream = client.GetStream())
            using (var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true))
            {
                string? requestLine = await reader.ReadLineAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine)) return;
                string[] parts = requestLine.Split(' ');
                string path = parts.Length >= 2 ? parts[1] : "/";

                string userAgent = string.Empty;
                while (await reader.ReadLineAsync().ConfigureAwait(false) is string headerLine && headerLine.Length > 0)
                {
                    if (headerLine.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase))
                    {
                        userAgent = headerLine["User-Agent:".Length..].Trim();
                    }
                }

                (int status, string contentType, byte[] rawBody) = _handler(path, userAgent);
                byte[] body = contentType == "application/json"
                    ? Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(rawBody).Replace("__BASE__", BaseUrl, StringComparison.Ordinal))
                    : rawBody;

                string statusText = status == 200 ? "OK" : "Not Found";
                string headers =
                    $"HTTP/1.1 {status} {statusText}\r\n" +
                    $"Content-Type: {contentType}\r\n" +
                    $"Content-Length: {body.Length}\r\n" +
                    "Connection: close\r\n\r\n";
                byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
                await stream.WriteAsync(headerBytes).ConfigureAwait(false);
                await stream.WriteAsync(body).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _acceptTask.Wait(500); } catch { }
            _cts.Dispose();
        }
    }
}
