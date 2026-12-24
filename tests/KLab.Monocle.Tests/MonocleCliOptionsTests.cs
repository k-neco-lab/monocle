using KLab.Monocle.App;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleCliOptionsTests
{
    [Fact]
    public void Parse_Defaults_AreExpected()
    {
        var opts = MonocleCliOptions.Parse([]);

        Assert.Equal(MonocleCommandKind.RunViewer, opts.Command);
        Assert.False(opts.Sandbox);
        Assert.False(opts.Headless);
        Assert.False(opts.Vsync);
        Assert.False(opts.VsyncSpecified);
        Assert.Equal(0, opts.MaxFps);
        Assert.Equal(144f, opts.RefreshRateHz);
        Assert.Equal(1600, opts.WindowWidth);
        Assert.Equal(900, opts.WindowHeight);
        Assert.Equal(1920, opts.RenderWidth);
        Assert.Equal(1080, opts.RenderHeight);
        Assert.Equal(100f, opts.HorizontalFovDegrees);
        Assert.Equal(5000, opts.RpcTimeoutMs);
    }

    [Fact]
    public void Parse_SandboxAndHeadlessAndTimingFlags_Work()
    {
        var opts = MonocleCliOptions.Parse([
            "--sandbox",
            "--headless",
            "--vsync", "on",
            "--max-fps", "240",
            "--hz", "120",
            "--width", "1280",
            "--height", "720",
            "--render-width", "1920",
            "--render-height", "1080",
            "--hfov", "95",
        ]);

        Assert.Equal(MonocleCommandKind.RunViewer, opts.Command);
        Assert.True(opts.Sandbox);
        Assert.True(opts.Headless);
        Assert.True(opts.Vsync);
        Assert.Equal(240, opts.MaxFps);
        Assert.Equal(120f, opts.RefreshRateHz);
        Assert.Equal(1280, opts.WindowWidth);
        Assert.Equal(720, opts.WindowHeight);
        Assert.Equal(1920, opts.RenderWidth);
        Assert.Equal(1080, opts.RenderHeight);
        Assert.Equal(95f, opts.HorizontalFovDegrees);
    }

    [Theory]
    [InlineData(new[] { "--vsync", "off" }, false)]
    [InlineData(new[] { "--vsync", "false" }, false)]
    [InlineData(new[] { "--vsync", "0" }, false)]
    [InlineData(new[] { "--vsync", "on" }, true)]
    [InlineData(new[] { "--vsync", "true" }, true)]
    [InlineData(new[] { "--vsync", "1" }, true)]
    [InlineData(new[] { "--vsync" }, true)]
    [InlineData(new[] { "--vsync", "on", "--no-vsync" }, false)]
    public void Parse_VsyncModes_Work(string[] args, bool expected)
    {
        var opts = MonocleCliOptions.Parse(args);
        Assert.Equal(expected, opts.Vsync);
    }

    [Fact]
    public void Parse_ClampsMaxFpsAndRefreshRate()
    {
        var high = MonocleCliOptions.Parse(["--max-fps", "99999", "--hz", "999"]);
        Assert.Equal(2000, high.MaxFps);
        Assert.Equal(240f, high.RefreshRateHz);

        var low = MonocleCliOptions.Parse(["--max-fps", "-10", "--refresh-rate", "5"]);
        Assert.Equal(0, low.MaxFps);
        Assert.Equal(45f, low.RefreshRateHz);
    }

    [Theory]
    [InlineData(new[] { "driver" }, DriverSubcommand.Status)]
    [InlineData(new[] { "driver", "status" }, DriverSubcommand.Status)]
    [InlineData(new[] { "driver", "install" }, DriverSubcommand.Install)]
    [InlineData(new[] { "driver", "add" }, DriverSubcommand.Install)]
    [InlineData(new[] { "driver", "uninstall" }, DriverSubcommand.Uninstall)]
    [InlineData(new[] { "driver", "remove" }, DriverSubcommand.Uninstall)]
    [InlineData(new[] { "install-driver" }, DriverSubcommand.Install)]
    [InlineData(new[] { "uninstall-driver" }, DriverSubcommand.Uninstall)]
    [InlineData(new[] { "driver-status" }, DriverSubcommand.Status)]
    public void Parse_DriverSubcommands_Work(string[] args, DriverSubcommand expected)
    {
        var opts = MonocleCliOptions.Parse(args);
        Assert.Equal(MonocleCommandKind.Driver, opts.Command);
        Assert.Equal(expected, opts.DriverCommand);
    }

    [Fact]
    public void Parse_RpcSubcommand_PreservesArgsAndPipeOptions()
    {
        var opts = MonocleCliOptions.Parse([
            "rpc",
            "--rpc-pipe", "custom-pipe",
            "--timeout-ms", "15000",
            "aim-world",
            "--x", "-0.35",
            "--y", "1.48",
            "--z", "-2.65",
        ]);

        Assert.Equal(MonocleCommandKind.Rpc, opts.Command);
        Assert.Equal("aim-world", opts.RpcSubcommand);
        Assert.Equal("custom-pipe", opts.RpcPipe);
        Assert.Equal(15000, opts.RpcTimeoutMs);
        Assert.Equal(["--x", "-0.35", "--y", "1.48", "--z", "-2.65"], opts.RpcArgs);
    }

    [Fact]
    public void Parse_SandboxDir_EnablesSandboxAndPreservesPath()
    {
        var opts = MonocleCliOptions.Parse(["--headless", "--sandbox-dir", "/tmp/custom-sandbox"]);

        Assert.True(opts.Headless);
        Assert.True(opts.Sandbox);
        Assert.Equal("/tmp/custom-sandbox", opts.SandboxDirectory);
    }

    [Fact]
    public void Parse_HelpFlag_SetsShowHelp()
    {
        Assert.Equal(MonocleCommandKind.ShowHelp, MonocleCliOptions.Parse(["--help"]).Command);
        Assert.Equal(MonocleCommandKind.ShowHelp, MonocleCliOptions.Parse(["rpc", "--help"]).Command);
    }

    [Fact]
    public void Parse_VerifyUiFlag_SetsVerifyUiCommandAndOutputPath()
    {
        var opts = MonocleCliOptions.Parse(["--verify-ui", "/tmp/ui-check.png"]);
        Assert.Equal(MonocleCommandKind.VerifyUi, opts.Command);
        Assert.Equal("/tmp/ui-check.png", opts.VerifyUiOutputPath);
    }
}
