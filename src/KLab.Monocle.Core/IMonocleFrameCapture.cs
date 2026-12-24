namespace KLab.Monocle.Core;

/// <summary>
/// Asynchronous frame capture contract implemented by host renderers to produce encoded PNG snapshots
/// and raw BGRA8 temporal frame bursts for flicker/jitter analysis.
/// </summary>
public interface IMonocleFrameCapture
{
    Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default);

    Task<CapturedFrameData> CaptureRawFrameAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This IMonocleFrameCapture implementation does not support raw BGRA8 frame capture.");

    async Task<CaptureBurstResult> CaptureBurstAsync(
        int frameCount,
        int intervalFrames,
        PixelRect? roi = null,
        CancellationToken cancellationToken = default)
    {
        int count = Math.Clamp(frameCount, 1, 300);
        int interval = Math.Clamp(intervalFrames, 1, 60);
        var frames = new List<CapturedFrameData>(count);
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            frames.Add(await CaptureRawFrameAsync(cancellationToken).ConfigureAwait(false));
            if (i + 1 < count && interval > 1)
            {
                await Task.Delay(Math.Max(1, (interval - 1) * 8), cancellationToken).ConfigureAwait(false);
            }
        }
        return CaptureBurstAnalyzer.Analyze(frames, roi);
    }
}
