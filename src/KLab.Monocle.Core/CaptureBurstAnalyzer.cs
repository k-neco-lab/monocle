using System.Numerics;

namespace KLab.Monocle.Core;

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public PixelRect ClampTo(int imageWidth, int imageHeight)
    {
        int x0 = Math.Clamp(X, 0, Math.Max(0, imageWidth));
        int y0 = Math.Clamp(Y, 0, Math.Max(0, imageHeight));
        int x1 = Math.Clamp(X + Width, x0, Math.Max(0, imageWidth));
        int y1 = Math.Clamp(Y + Height, y0, Math.Max(0, imageHeight));
        return new PixelRect(x0, y0, x1 - x0, y1 - y0);
    }
}

public readonly record struct CapturedFrameData(
    int Width,
    int Height,
    byte[] BgraPixels,
    ulong TimestampUs,
    Pose HmdPose,
    Pose LeftHandPose,
    Pose RightHandPose,
    byte[]? PngBytes = null);

public readonly record struct CaptureBurstFrameTelemetry(
    int FrameIndex,
    ulong TimestampUs,
    double MeanLuma,
    double InterFrameMad,
    bool IsBlackFrame,
    bool IsSpikeFrame,
    int RoiBorderAlphaNonZeroCount,
    Pose HmdPose,
    Pose LeftHandPose,
    Pose RightHandPose,
    string? SavedPngPath = null);

public readonly record struct CaptureBurstResult(
    int FramesCaptured,
    int BlackFrameCount,
    double MaxInterFrameMad,
    double P95InterFrameMad,
    IReadOnlyList<int> SpikeFrameIndices,
    int RoiBorderAlphaNonZeroCount,
    IReadOnlyList<CaptureBurstFrameTelemetry> Frames);

/// <summary>
/// Pure deterministic temporal frame-burst analyzer for detecting black frames, resize/scroll flicker spikes,
/// and non-zero ROI perimeter alpha artifacts across consecutive BGRA8 frames.
/// </summary>
public static class CaptureBurstAnalyzer
{
    public const double DefaultBlackLumaThreshold = 2.0;
    public const double DefaultSpikeMadFloor = 12.0;

    public static CaptureBurstResult Analyze(
        IReadOnlyList<CapturedFrameData> frames,
        PixelRect? roi = null,
        double blackLumaThreshold = DefaultBlackLumaThreshold,
        double? spikeMadThreshold = null,
        IReadOnlyList<string?>? savedPngPaths = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0)
        {
            return new CaptureBurstResult(
                FramesCaptured: 0,
                BlackFrameCount: 0,
                MaxInterFrameMad: 0.0,
                P95InterFrameMad: 0.0,
                SpikeFrameIndices: Array.Empty<int>(),
                RoiBorderAlphaNonZeroCount: 0,
                Frames: Array.Empty<CaptureBurstFrameTelemetry>());
        }

        int n = frames.Count;
        double[] meanLumas = new double[n];
        double[] interFrameMads = new double[n];
        bool[] isBlack = new bool[n];
        int[] borderAlphas = new int[n];
        int blackCount = 0;
        int maxBorderAlpha = 0;

        for (int i = 0; i < n; i++)
        {
            CapturedFrameData cur = frames[i];
            PixelRect bounds = ResolveBounds(cur.Width, cur.Height, roi);
            meanLumas[i] = ComputeMeanLuma(cur, bounds);
            isBlack[i] = meanLumas[i] < blackLumaThreshold;
            if (isBlack[i]) blackCount++;

            borderAlphas[i] = CountRoiBorderNonZeroAlpha(cur, bounds);
            if (borderAlphas[i] > maxBorderAlpha) maxBorderAlpha = borderAlphas[i];

            if (i > 0)
            {
                CapturedFrameData prev = frames[i - 1];
                interFrameMads[i] = ComputeInterFrameMad(prev, cur, bounds);
            }
        }

        double maxMad = 0.0;
        double p95Mad = 0.0;
        var spikeIndices = new List<int>();
        bool[] isSpike = new bool[n];

        if (n >= 2)
        {
            double[] diffs = new double[n - 1];
            for (int i = 1; i < n; i++)
            {
                diffs[i - 1] = interFrameMads[i];
                if (interFrameMads[i] > maxMad) maxMad = interFrameMads[i];
            }

            Array.Sort(diffs);
            p95Mad = ComputeNearestRankPercentile(diffs, 0.95);

            double threshold;
            if (spikeMadThreshold.HasValue)
            {
                threshold = Math.Max(0.0, spikeMadThreshold.Value);
            }
            else if (diffs.Length >= 3)
            {
                double median = ComputeMedianSorted(diffs);
                threshold = Math.Max(DefaultSpikeMadFloor, median * 3.0 + 4.0);
            }
            else
            {
                threshold = DefaultSpikeMadFloor;
            }

            for (int i = 1; i < n; i++)
            {
                if (interFrameMads[i] >= threshold)
                {
                    isSpike[i] = true;
                    spikeIndices.Add(i);
                }
            }
        }

        var telemetry = new CaptureBurstFrameTelemetry[n];
        for (int i = 0; i < n; i++)
        {
            CapturedFrameData f = frames[i];
            string? savedPath = savedPngPaths is not null && i < savedPngPaths.Count ? savedPngPaths[i] : null;
            telemetry[i] = new CaptureBurstFrameTelemetry(
                FrameIndex: i,
                TimestampUs: f.TimestampUs,
                MeanLuma: meanLumas[i],
                InterFrameMad: interFrameMads[i],
                IsBlackFrame: isBlack[i],
                IsSpikeFrame: isSpike[i],
                RoiBorderAlphaNonZeroCount: borderAlphas[i],
                HmdPose: f.HmdPose,
                LeftHandPose: f.LeftHandPose,
                RightHandPose: f.RightHandPose,
                SavedPngPath: savedPath);
        }

        return new CaptureBurstResult(
            FramesCaptured: n,
            BlackFrameCount: blackCount,
            MaxInterFrameMad: maxMad,
            P95InterFrameMad: p95Mad,
            SpikeFrameIndices: spikeIndices,
            RoiBorderAlphaNonZeroCount: maxBorderAlpha,
            Frames: telemetry);
    }

    private static PixelRect ResolveBounds(int width, int height, PixelRect? roi)
    {
        if (width <= 0 || height <= 0)
        {
            return new PixelRect(0, 0, 0, 0);
        }
        return roi.HasValue
            ? roi.Value.ClampTo(width, height)
            : new PixelRect(0, 0, width, height);
    }

    private static double ComputeMeanLuma(in CapturedFrameData frame, PixelRect bounds)
    {
        if (bounds.IsEmpty || frame.BgraPixels.Length < frame.Width * frame.Height * 4)
        {
            return 0.0;
        }

        double sum = 0.0;
        long count = 0;
        int stride = frame.Width * 4;
        byte[] buf = frame.BgraPixels;

        for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
        {
            int rowStart = y * stride;
            for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
            {
                int idx = rowStart + x * 4;
                double b = buf[idx];
                double g = buf[idx + 1];
                double r = buf[idx + 2];
                sum += 0.2126 * r + 0.7152 * g + 0.0722 * b;
                count++;
            }
        }

        return count > 0 ? sum / count : 0.0;
    }

    private static double ComputeInterFrameMad(in CapturedFrameData prev, in CapturedFrameData cur, PixelRect bounds)
    {
        if (bounds.IsEmpty ||
            prev.Width != cur.Width ||
            prev.Height != cur.Height ||
            prev.BgraPixels.Length < prev.Width * prev.Height * 4 ||
            cur.BgraPixels.Length < cur.Width * cur.Height * 4)
        {
            return 0.0;
        }

        long absSum = 0;
        long channelSamples = 0;
        int stride = cur.Width * 4;
        byte[] pBuf = prev.BgraPixels;
        byte[] cBuf = cur.BgraPixels;

        for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
        {
            int rowStart = y * stride;
            for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
            {
                int idx = rowStart + x * 4;
                absSum += Math.Abs(cBuf[idx] - pBuf[idx]);
                absSum += Math.Abs(cBuf[idx + 1] - pBuf[idx + 1]);
                absSum += Math.Abs(cBuf[idx + 2] - pBuf[idx + 2]);
                channelSamples += 3;
            }
        }

        return channelSamples > 0 ? (double)absSum / channelSamples : 0.0;
    }

    private static int CountRoiBorderNonZeroAlpha(in CapturedFrameData frame, PixelRect bounds)
    {
        if (bounds.IsEmpty || frame.BgraPixels.Length < frame.Width * frame.Height * 4)
        {
            return 0;
        }

        int stride = frame.Width * 4;
        byte[] buf = frame.BgraPixels;
        int x0 = bounds.X;
        int y0 = bounds.Y;
        int x1 = bounds.X + bounds.Width - 1;
        int y1 = bounds.Y + bounds.Height - 1;
        int count = 0;

        // Top row
        int topRow = y0 * stride;
        for (int x = x0; x <= x1; x++)
        {
            if (buf[topRow + x * 4 + 3] != 0) count++;
        }

        // Bottom row (if distinct from top)
        if (y1 > y0)
        {
            int botRow = y1 * stride;
            for (int x = x0; x <= x1; x++)
            {
                if (buf[botRow + x * 4 + 3] != 0) count++;
            }
        }

        // Left & right interior columns
        for (int y = y0 + 1; y < y1; y++)
        {
            int row = y * stride;
            if (buf[row + x0 * 4 + 3] != 0) count++;
            if (x1 > x0 && buf[row + x1 * 4 + 3] != 0) count++;
        }

        return count;
    }

    private static double ComputeNearestRankPercentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0.0;
        int rank = (int)Math.Ceiling(p * sorted.Length);
        int idx = Math.Clamp(rank - 1, 0, sorted.Length - 1);
        return sorted[idx];
    }

    private static double ComputeMedianSorted(double[] sorted)
    {
        if (sorted.Length == 0) return 0.0;
        int mid = sorted.Length / 2;
        return (sorted.Length & 1) == 1
            ? sorted[mid]
            : 0.5 * (sorted[mid - 1] + sorted[mid]);
    }
}
