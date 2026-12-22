using System.Numerics;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class DriverPipeProtocolTests
{
    [Fact]
    public void NormalizePipeName_HandlesBareAndWindowsPrefix()
    {
        Assert.Equal("monocle-driver", DriverPipeProtocol.NormalizePipeName(null));
        Assert.Equal("monocle-driver", DriverPipeProtocol.NormalizePipeName(@"\\.\pipe\monocle-driver"));
        Assert.Equal(@"\\.\pipe\monocle-custom", DriverPipeProtocol.ToFullWindowsPipePath("monocle-custom"));
    }

    [Fact]
    public void FormatCommands_UseInvariantCultureAndExpectedTokens()
    {
        var pose = new Pose(new Vector3(0.5f, 1.6f, -0.25f), Quaternion.Identity, true);
        string poseCmd = DriverPipeProtocol.FormatPose("hmd", pose);
        Assert.StartsWith("POSE hmd 0.5 1.6 -0.25 0 0 0 1 1", poseCmd);

        Assert.Equal("BOOL right /input/system/click 1", DriverPipeProtocol.FormatBool("right", "/input/system/click", true));
        Assert.Equal("SCALAR left /input/joystick/y -0.5000", DriverPipeProtocol.FormatScalar("left", "/input/joystick/y", -0.5f));
        Assert.Equal("CONNECT left 0", DriverPipeProtocol.FormatConnect("left", false));

        string frameCmd = DriverPipeProtocol.FormatFrame(
            pose, pose, pose,
            new ControllerInputState(0.5f, 0.25f, 0f, -0.75f, false, false, false, false, false),
            ControllerInputState.Empty);
        string[] tokens = frameCmd.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("FRAME", tokens[0]);
        Assert.Equal(1 + 21 + 8, tokens.Length);
    }

    [Fact]
    public void TryParsePresentLine_ParsesOkAndEventPayloads()
    {
        const string okLine = "OK handle=123456789 frames=42 width=3840 height=1080 eye_width=1920 eye_height=1080 hfov=100.000";
        Assert.True(DriverPipeProtocol.TryParsePresentLine(okLine, out DriverPresentInfo ok));
        Assert.Equal(123456789UL, ok.SharedTextureHandle);
        Assert.Equal(42UL, ok.FrameCount);
        Assert.Equal(3840, ok.BackbufferWidth);
        Assert.Equal(1920, ok.EyeWidth);
        Assert.Equal(1080, ok.EyeHeight);
        Assert.Equal(100f, ok.HorizontalFovDegrees, precision: 3);

        const string eventLine = "EVENT PRESENT handle=9988 frames=7 width=3840 height=1080 eye_width=1920 eye_height=1080 hfov=100.000";
        Assert.True(DriverPipeProtocol.TryParsePresentLine(eventLine, out DriverPresentInfo ev));
        Assert.Equal(9988UL, ev.SharedTextureHandle);
        Assert.Equal(7UL, ev.FrameCount);
    }

    [Fact]
    public void TryParseStatusLine_ParsesDevicesAndResolution()
    {
        const string line = "OK hmd=0:1 left=1:1 right=2:0 width=1920 height=1080 hfov=100.000";
        Assert.True(DriverPipeProtocol.TryParseStatusLine(line, out DriverStatusInfo status));
        Assert.Equal(0u, status.HmdObjectId);
        Assert.True(status.HmdConnected);
        Assert.Equal(1u, status.LeftObjectId);
        Assert.True(status.LeftConnected);
        Assert.Equal(2u, status.RightObjectId);
        Assert.False(status.RightConnected);
        Assert.Equal(1920, status.EyeWidth);
        Assert.Equal(1080, status.EyeHeight);
    }
}
