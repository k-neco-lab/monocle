using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class DriverBinaryArtifactTests
{
    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "Monocle.sln")))
            {
                return dir;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate Monocle.sln root directory.");
    }

    [Fact]
    public void StagedDriverPackage_ContainsValidPe64DllExportingHmdDriverFactory()
    {
        string distDir = Path.Combine(FindRepoRoot(), "driver", "Monocle.Driver", "dist", "monocle");
        string dllPath = Path.Combine(distDir, "bin", "win64", "driver_monocle.dll");

        Assert.True(File.Exists(dllPath), $"Expected compiled native driver at {dllPath}. Run driver/Monocle.Driver/build.sh first.");
        byte[] bytes = File.ReadAllBytes(dllPath);
        Assert.True(bytes.Length > 4096);

        // MZ header
        Assert.Equal((byte)'M', bytes[0]);
        Assert.Equal((byte)'Z', bytes[1]);

        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0x3C, 4));
        Assert.Equal("PE\0\0", Encoding.ASCII.GetString(bytes, peOffset, 4));

        // Machine = IMAGE_FILE_MACHINE_AMD64 (0x8664)
        ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(peOffset + 4, 2));
        Assert.Equal((ushort)0x8664, machine);

        // Optional header magic = PE32+ (0x20B)
        ushort optMagic = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(peOffset + 24, 2));
        Assert.Equal((ushort)0x020B, optMagic);

        // Export table must expose HmdDriverFactory
        Assert.Contains("HmdDriverFactory", Encoding.ASCII.GetString(bytes));
    }

    [Fact]
    public void StagedDriverManifestAndSettings_DeclareWidescreen16By9MonocleIdentity()
    {
        string distDir = Path.Combine(FindRepoRoot(), "driver", "Monocle.Driver", "dist", "monocle");
        string manifestPath = Path.Combine(distDir, "driver.vrdrivermanifest");
        string resourcesPath = Path.Combine(distDir, "resources", "driver.vrresources");
        string settingsPath = Path.Combine(distDir, "resources", "settings", "default.vrsettings");

        Assert.True(File.Exists(manifestPath));
        Assert.True(File.Exists(resourcesPath));
        Assert.True(File.Exists(settingsPath));

        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        Assert.Equal("monocle", manifest.RootElement.GetProperty("name").GetString());
        Assert.True(manifest.RootElement.GetProperty("alwaysActivate").GetBoolean());

        using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(settingsPath));
        JsonElement driverSection = settings.RootElement.GetProperty("driver_monocle");
        Assert.True(driverSection.GetProperty("enable").GetBoolean());
        Assert.Equal(1920, driverSection.GetProperty("renderWidth").GetInt32());
        Assert.Equal(1080, driverSection.GetProperty("renderHeight").GetInt32());
        Assert.Equal(100.0, driverSection.GetProperty("horizontalFovDeg").GetDouble(), precision: 2);
    }
}
