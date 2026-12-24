using System.Numerics;
using System.Text;
using System.Text.Json;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class CaptureBurstMetricsTests
{
    private static CapturedFrameData CreateSolidFrame(
        int width,
        int height,
        byte b,
        byte g,
        byte r,
        byte a,
        ulong timestampUs = 1000)
    {
        byte[] buf = new byte[width * height * 4];
        for (int i = 0; i < buf.Length; i += 4)
        {
            buf[i] = b;
            buf[i + 1] = g;
            buf[i + 2] = r;
            buf[i + 3] = a;
        }
        return new CapturedFrameData(
            Width: width,
            Height: height,
            BgraPixels: buf,
            TimestampUs: timestampUs,
            HmdPose: Pose.Identity,
            LeftHandPose: Pose.Identity,
            RightHandPose: Pose.Identity);
    }

    [Fact]
    public void Analyze_DetectsBlackFramesUnderThreshold()
    {
        CapturedFrameData[] frames =
        [
            CreateSolidFrame(16, 16, 120, 120, 120, 0, 1000),
            CreateSolidFrame(16, 16, 0, 0, 0, 0, 2000),
            CreateSolidFrame(16, 16, 1, 1, 1, 0, 3000),
            CreateSolidFrame(16, 16, 200, 200, 200, 0, 4000),
        ];

        CaptureBurstResult result = CaptureBurstAnalyzer.Analyze(frames);

        Assert.Equal(4, result.FramesCaptured);
        Assert.Equal(2, result.BlackFrameCount);
        Assert.False(result.Frames[0].IsBlackFrame);
        Assert.True(result.Frames[1].IsBlackFrame);
        Assert.True(result.Frames[1].MeanLuma < CaptureBurstAnalyzer.DefaultBlackLumaThreshold);
        Assert.True(result.Frames[2].IsBlackFrame);
        Assert.False(result.Frames[3].IsBlackFrame);
    }

    [Fact]
    public void Analyze_DetectsInterFrameMadSpikesAccurately()
    {
        CapturedFrameData[] frames =
        [
            CreateSolidFrame(16, 16, 100, 100, 100, 0, 1000),
            CreateSolidFrame(16, 16, 101, 101, 101, 0, 2000),
            CreateSolidFrame(16, 16, 101, 101, 101, 0, 3000),
            CreateSolidFrame(16, 16, 250, 250, 250, 0, 4000), // sharp spike (+149 MAD)
            CreateSolidFrame(16, 16, 101, 101, 101, 0, 5000), // sharp return (-149 MAD)
            CreateSolidFrame(16, 16, 101, 101, 101, 0, 6000),
        ];

        CaptureBurstResult result = CaptureBurstAnalyzer.Analyze(frames);

        Assert.Equal(6, result.FramesCaptured);
        Assert.Equal(0, result.BlackFrameCount);
        Assert.InRange(result.MaxInterFrameMad, 148.9, 149.1);
        Assert.True(result.P95InterFrameMad >= 148.9);
        Assert.Equal([3, 4], result.SpikeFrameIndices);
        Assert.True(result.Frames[3].IsSpikeFrame);
        Assert.True(result.Frames[4].IsSpikeFrame);
        Assert.False(result.Frames[1].IsSpikeFrame);
    }

    [Fact]
    public void Analyze_CountsOnlyRoiPerimeterNonZeroAlpha()
    {
        CapturedFrameData frame = CreateSolidFrame(20, 20, 80, 90, 100, 0);
        var roi = new PixelRect(4, 4, 8, 6); // x: 4..11, y: 4..9

        // Set 3 interior pixels to non-zero alpha -> must NOT count toward border alpha
        SetAlpha(frame, 6, 6, 255);
        SetAlpha(frame, 7, 7, 128);
        SetAlpha(frame, 8, 8, 64);

        CaptureBurstResult cleanBorder = CaptureBurstAnalyzer.Analyze([frame], roi);
        Assert.Equal(0, cleanBorder.RoiBorderAlphaNonZeroCount);

        // Set 4 distinct border pixels (top, bottom, left, right) -> must count exactly 4
        SetAlpha(frame, 4, 4, 255);   // top-left corner
        SetAlpha(frame, 11, 9, 255);  // bottom-right corner
        SetAlpha(frame, 4, 7, 128);   // left edge
        SetAlpha(frame, 11, 6, 64);   // right edge

        CaptureBurstResult dirtyBorder = CaptureBurstAnalyzer.Analyze([frame], roi);
        Assert.Equal(4, dirtyBorder.RoiBorderAlphaNonZeroCount);
        Assert.Equal(4, dirtyBorder.Frames[0].RoiBorderAlphaNonZeroCount);
    }

    [Fact]
    public async Task AutomationServer_CaptureBurstRpc_ReturnsTelemetryOverStream()
    {
        var ctrl = new MonocleInputController(runMode: MonocleRunMode.Test);
        var capture = new SequenceFrameCapture(
        [
            CreateSolidFrame(8, 8, 64, 64, 64, 0),
            CreateSolidFrame(8, 8, 0, 0, 0, 0),
            CreateSolidFrame(8, 8, 64, 64, 64, 0),
        ]);
        var host = new HeadlessMonocleAutomationHost(ctrl, frameCapture: capture);
        using var server = new MonocleAutomationServer(host);

        string request = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"monocle.captureBurst\",\"params\":{\"frameCount\":3,\"intervalFrames\":1}}\n";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request));
        using var output = new MemoryStream();

        await server.ServeStreamAsync(input, output);

        string responseLine = Encoding.UTF8.GetString(output.ToArray()).Trim();
        using JsonDocument doc = JsonDocument.Parse(responseLine);
        JsonElement res = doc.RootElement.GetProperty("result");

        Assert.Equal(3, res.GetProperty("framesCaptured").GetInt32());
        Assert.Equal(1, res.GetProperty("blackFrameCount").GetInt32());
        Assert.True(res.GetProperty("maxInterFrameMad").GetDouble() > 60.0);
        Assert.Equal(3, res.GetProperty("frames").GetArrayLength());
    }

    private static void SetAlpha(in CapturedFrameData frame, int x, int y, byte alpha)
    {
        int idx = (y * frame.Width + x) * 4 + 3;
        frame.BgraPixels[idx] = alpha;
    }

    private sealed class SequenceFrameCapture(IReadOnlyList<CapturedFrameData> frames) : IMonocleFrameCapture
    {
        private int _index;

        public Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new byte[] { 0x89, 0x50, 0x4E, 0x47 });

        public Task<CapturedFrameData> CaptureRawFrameAsync(CancellationToken cancellationToken = default)
        {
            int i = Math.Min(Interlocked.Increment(ref _index) - 1, frames.Count - 1);
            return Task.FromResult(frames[i]);
        }
    }
}
