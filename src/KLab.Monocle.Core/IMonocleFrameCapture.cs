namespace KLab.Monocle.Core;

/// <summary>
/// Asynchronous frame capture contract implemented by host renderers to produce encoded PNG snapshots.
/// </summary>
public interface IMonocleFrameCapture
{
    Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default);
}
