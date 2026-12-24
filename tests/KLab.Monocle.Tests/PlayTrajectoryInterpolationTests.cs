using System.Numerics;
using System.Text;
using System.Text.Json;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class PlayTrajectoryInterpolationTests
{
    [Fact]
    public void BuildSampleTimes_ProducesExpectedGridAndValidatesMonotonicity()
    {
        TrajectoryKeyframe[] kfs =
        [
            new(0.0),
            new(0.5),
            new(1.0),
        ];

        IReadOnlyList<double> times = TrajectoryPlayer.BuildSampleTimes(kfs, 60f);
        Assert.Equal(61, times.Count);
        Assert.Equal(0.0, times[0], 6);
        Assert.Equal(1.0, times[^1], 6);
        for (int i = 1; i < times.Count; i++)
        {
            Assert.True(times[i] > times[i - 1]);
        }

        Assert.Throws<ArgumentException>(() => TrajectoryPlayer.BuildSampleTimes([], 90f));
        Assert.Throws<ArgumentException>(() => TrajectoryPlayer.BuildSampleTimes([new(1.0), new(0.5)], 90f));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrajectoryPlayer.BuildSampleTimes([new(-0.1)], 90f));
    }

    [Fact]
    public void EvaluateAt_Interpolates6DofSlerpAnalogAndFiveFingerCurlsAccurately()
    {
        Quaternion qStart = Quaternion.Identity;
        // Negated quaternion representing +90 deg yaw to verify shortest-arc Slerp
        Quaternion qEndRaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.5f);
        Quaternion qEndNegated = new(-qEndRaw.X, -qEndRaw.Y, -qEndRaw.Z, -qEndRaw.W);

        var leftStart = new Pose(new Vector3(-0.3f, 1.2f, -0.4f), qStart, true);
        var leftEnd = new Pose(new Vector3(+0.3f, 1.6f, -0.8f), qEndNegated, true);

        ControllerInputState inputStart = ControllerInputState.Empty with
        {
            Trigger = 0.0f,
            Grip = 0.2f,
            JoystickX = -1.0f,
            JoystickY = 0.0f,
            ThumbRestTouch = false,
            FingerCurls = new FingerCurls(0.0f, 0.2f, 0.4f, 0.6f, 0.8f, Explicit: true),
        };
        ControllerInputState inputEnd = ControllerInputState.Empty with
        {
            Trigger = 1.0f,
            Grip = 1.0f,
            JoystickX = +1.0f,
            JoystickY = 0.8f,
            ThumbRestTouch = true,
            FingerCurls = new FingerCurls(1.0f, 0.8f, 0.6f, 0.4f, 0.2f, Explicit: true),
        };

        TrajectoryKeyframe[] kfs =
        [
            new(
                TimeSeconds: 0.0,
                HmdPose: new TrajectoryHmdKeyframe(new Vector3(0f, 1.6f, 0f), YawDegrees: 170f, PitchDegrees: 0f),
                LeftHandPose: leftStart,
                LeftInput: inputStart),
            new(
                TimeSeconds: 2.0,
                HmdPose: new TrajectoryHmdKeyframe(new Vector3(2f, 1.8f, -2f), YawDegrees: -170f, PitchDegrees: 20f),
                LeftHandPose: leftEnd,
                LeftInput: inputEnd),
        ];

        TrajectorySample mid = TrajectoryPlayer.EvaluateAt(kfs, 1.0);

        // HMD linear position + shortest-arc angle wrap (170 -> -170 passes through 180)
        Assert.True(mid.HmdPose.HasValue);
        Assert.True(Vector3.Distance(mid.HmdPose.Value.Position, new Vector3(1f, 1.7f, -1f)) < 1e-4f);
        Assert.InRange(mid.HmdPose.Value.YawDegrees, 179.9f, 180.1f);
        Assert.InRange(mid.HmdPose.Value.PitchDegrees, 9.99f, 10.01f);

        // Left hand 6DoF midpoint + 45 deg Slerp midpoint
        Assert.True(mid.LeftHandPose.HasValue);
        Assert.True(Vector3.Distance(mid.LeftHandPose.Value.Position, new Vector3(0f, 1.4f, -0.6f)) < 1e-4f);
        Quaternion expectedMidRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.25f);
        Assert.True(MathF.Abs(Quaternion.Dot(mid.LeftHandPose.Value.Rotation, expectedMidRot)) > 0.9999f);

        // Analog & 5-finger curls interpolation + step-held boolean
        Assert.True(mid.LeftInput.HasValue);
        ControllerInputState midIn = mid.LeftInput.Value;
        Assert.InRange(midIn.Trigger, 0.499f, 0.501f);
        Assert.InRange(midIn.Grip, 0.599f, 0.601f);
        Assert.InRange(midIn.JoystickX, -0.001f, 0.001f);
        Assert.InRange(midIn.JoystickY, 0.399f, 0.401f);
        Assert.False(midIn.ThumbRestTouch); // step-held from k0 until t == 1
        Assert.True(midIn.FingerCurls.Explicit);
        Assert.InRange(midIn.FingerCurls.Thumb, 0.499f, 0.501f);
        Assert.InRange(midIn.FingerCurls.Index, 0.499f, 0.501f);
        Assert.InRange(midIn.FingerCurls.Middle, 0.499f, 0.501f);
        Assert.InRange(midIn.FingerCurls.Ring, 0.499f, 0.501f);
        Assert.InRange(midIn.FingerCurls.Pinky, 0.499f, 0.501f);

        // End sample adopts k1 booleans
        TrajectorySample end = TrajectoryPlayer.EvaluateAt(kfs, 2.0);
        Assert.True(end.LeftInput!.Value.ThumbRestTouch);
    }

    [Fact]
    public async Task AutomationServer_PlayTrajectoryWithCaptureBurst_ExecutesAndAnalyzes()
    {
        var ctrl = new MonocleInputController(runMode: MonocleRunMode.Test);
        var capture = new ConstantFrameCapture();
        var host = new HeadlessMonocleAutomationHost(ctrl, frameCapture: capture);
        using var server = new MonocleAutomationServer(host);

        string request = """
            {"jsonrpc":"2.0","id":7,"method":"monocle.playTrajectory","params":{"fps":10,"captureBurst":true,"keyframes":[{"timeSeconds":0.0,"hmdPose":{"position":[0,1.65,0],"yawDegrees":0},"rightInput":{"trigger":0.0,"thumbRestTouch":false,"fingerCurls":[0,0,0,0,0]}},{"timeSeconds":0.3,"hmdPose":{"position":[0.3,1.65,-0.3],"yawDegrees":30},"rightInput":{"trigger":0.9,"thumbRestTouch":true,"fingerCurls":[0.9,0.8,0.7,0.6,0.5]}}]}}
            """.Trim() + "\n";

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request));
        using var output = new MemoryStream();
        await server.ServeStreamAsync(input, output);

        string responseLine = Encoding.UTF8.GetString(output.ToArray()).Trim();
        using JsonDocument doc = JsonDocument.Parse(responseLine);
        JsonElement res = doc.RootElement.GetProperty("result");

        Assert.Equal(4, res.GetProperty("framesExecuted").GetInt32());
        JsonElement burst = res.GetProperty("burst");
        Assert.Equal(4, burst.GetProperty("framesCaptured").GetInt32());
        Assert.Equal(0, burst.GetProperty("blackFrameCount").GetInt32());

        JsonElement rightIn = res.GetProperty("state").GetProperty("rightInput");
        Assert.InRange(rightIn.GetProperty("trigger").GetSingle(), 0.89f, 0.91f);
        Assert.True(rightIn.GetProperty("thumbRestTouch").GetBoolean());
    }

    private sealed class ConstantFrameCapture : IMonocleFrameCapture
    {
        public Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new byte[] { 0x89, 0x50, 0x4E, 0x47 });

        public Task<CapturedFrameData> CaptureRawFrameAsync(CancellationToken cancellationToken = default)
        {
            byte[] buf = new byte[4 * 4 * 4];
            for (int i = 0; i < buf.Length; i += 4)
            {
                buf[i] = 128;
                buf[i + 1] = 128;
                buf[i + 2] = 128;
                buf[i + 3] = 0;
            }
            return Task.FromResult(new CapturedFrameData(4, 4, buf, 1000, default, default, default));
        }
    }
}
