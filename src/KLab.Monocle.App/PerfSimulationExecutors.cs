using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using KLab.Monocle.Core;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace KLab.Monocle.App;

/// <summary>
/// Closed-loop synthetic D3D11 GPU workload generator calibrated via ID3D11Query Timestamp + TimestampDisjoint.
/// Zero allocation and zero GPU execution when targetGpuMs == 0.
/// </summary>
internal sealed unsafe class D3D11SyntheticGpuLoad : IDisposable
{
    private const int TargetSize = 256;
    private const uint MinIterations = 8;
    private const uint MaxIterations = 65536;

    private const string FullscreenVsHlsl = """
        struct VSOut {
            float4 pos : SV_Position;
            float2 uv  : TEXCOORD0;
        };
        VSOut main(uint vid : SV_VertexID) {
            VSOut o;
            float2 p = float2((vid << 1) & 2, vid & 2);
            o.uv = p;
            o.pos = float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
            return o;
        }
        """;

    private const string LoadPsHlsl = """
        cbuffer LoadParams : register(b0) {
            uint uIterations;
            uint uSeed;
            float2 uPad;
        };
        float4 main(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target {
            float4 acc = float4(uv.x + 0.13, uv.y + 0.29, (float)(uSeed & 255) * 0.0039, 1.0);
            [loop]
            for (uint i = 0; i < uIterations; ++i) {
                acc = sin(acc * 1.6180339 + float4(0.11, 0.23, 0.37, 0.53)) * 0.5 + 0.5;
                acc = acc * acc + float4(0.01, 0.02, 0.03, 0.04);
            }
            return acc;
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct LoadParamsCBuffer
    {
        public uint Iterations;
        public uint Seed;
        public float Pad0;
        public float Pad1;
    }

    [DllImport("d3dcompiler_47.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int D3DCompile(
        nint pSrcData,
        nuint srcDataSize,
        nint pSourceName,
        nint pDefines,
        nint pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint,
        [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint flags1,
        uint flags2,
        out nint ppCode,
        out nint ppErrorMsgs);

    private ID3D11Device? _boundDevice;
    private ID3D11Texture2D? _targetTex;
    private ID3D11RenderTargetView? _rtv;
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private ID3D11Buffer? _cbuffer;
    private readonly ID3D11Query?[] _disjointQueries = new ID3D11Query?[2];
    private readonly ID3D11Query?[] _startQueries = new ID3D11Query?[2];
    private readonly ID3D11Query?[] _endQueries = new ID3D11Query?[2];
    private readonly bool[] _queryInFlight = new bool[2];

    private int _querySlot;
    private uint _iterations = 64;
    private uint _seed;
    private double _lastMeasuredGpuMs;
    private bool _compilerFailed;
    private bool _disposed;

    public double LastMeasuredGpuMs => _lastMeasuredGpuMs;

    public double Execute(ID3D11Device device, ID3D11DeviceContext context, double targetGpuMs)
    {
        if (_disposed || !double.IsFinite(targetGpuMs) || targetGpuMs <= 0.0)
        {
            _lastMeasuredGpuMs = 0.0;
            return 0.0;
        }

        EnsureResources(device);
        if (_targetTex is null || _rtv is null)
        {
            return 0.0;
        }

        int readSlot = 1 - _querySlot;
        if (_queryInFlight[readSlot] && TryReadGpuTimingMs(context, readSlot, out double measuredMs))
        {
            _queryInFlight[readSlot] = false;
            _lastMeasuredGpuMs = measuredMs;
            if (measuredMs > 0.02)
            {
                double ratio = Math.Clamp(targetGpuMs / measuredMs, 0.5, 2.0);
                double smoothed = 1.0 + (ratio - 1.0) * 0.45;
                _iterations = (uint)Math.Clamp(Math.Round(_iterations * smoothed), MinIterations, MaxIterations);
            }
            else
            {
                _iterations = (uint)Math.Min(MaxIterations, _iterations * 2);
            }
        }

        int writeSlot = _querySlot;
        ID3D11Query? disjoint = _disjointQueries[writeSlot];
        ID3D11Query? qStart = _startQueries[writeSlot];
        ID3D11Query? qEnd = _endQueries[writeSlot];

        bool useQueries = disjoint is not null && qStart is not null && qEnd is not null;
        if (useQueries)
        {
            context.Begin(disjoint!);
            context.End(qStart!);
        }

        if (_vs is not null && _ps is not null && _cbuffer is not null)
        {
            var cbData = new LoadParamsCBuffer
            {
                Iterations = _iterations,
                Seed = ++_seed,
            };
            context.UpdateSubresource(in cbData, _cbuffer);

            context.OMSetRenderTargets(_rtv);
            context.RSSetViewport(new Viewport(0, 0, TargetSize, TargetSize, 0f, 1f));
            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            context.IASetInputLayout(null);
            context.VSSetShader(_vs);
            context.PSSetShader(_ps);
            context.PSSetConstantBuffer(0, _cbuffer);
            context.Draw(3, 0);
            context.UnsetRenderTargets();
        }
        else
        {
            // Fallback when d3dcompiler_47.dll is unavailable: repeated GPU clear passes.
            int passes = (int)Math.Clamp(_iterations / 8, 1, 256);
            var color = new Color4(0.1f, 0.2f, 0.3f, 1.0f);
            for (int i = 0; i < passes; i++)
            {
                context.ClearRenderTargetView(_rtv, color);
            }
        }

        if (useQueries)
        {
            context.End(qEnd!);
            context.End(disjoint!);
            _queryInFlight[writeSlot] = true;
            _querySlot = 1 - _querySlot;
        }

        return _lastMeasuredGpuMs;
    }

    public void Reset()
    {
        ReleaseResources();
        _iterations = 64;
        _lastMeasuredGpuMs = 0.0;
        _querySlot = 0;
        _compilerFailed = false;
    }

    private void EnsureResources(ID3D11Device device)
    {
        if (ReferenceEquals(_boundDevice, device) && _targetTex is not null)
        {
            return;
        }

        ReleaseResources();
        _boundDevice = device;

        _targetTex = device.CreateTexture2D(new Texture2DDescription
        {
            Width = TargetSize,
            Height = TargetSize,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R8G8B8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget,
        });
        _rtv = device.CreateRenderTargetView(_targetTex);

        for (int i = 0; i < 2; i++)
        {
            _disjointQueries[i] = device.CreateQuery(new QueryDescription(QueryType.TimestampDisjoint));
            _startQueries[i] = device.CreateQuery(new QueryDescription(QueryType.Timestamp));
            _endQueries[i] = device.CreateQuery(new QueryDescription(QueryType.Timestamp));
            _queryInFlight[i] = false;
        }

        if (!_compilerFailed)
        {
            if (TryCompileHlsl(FullscreenVsHlsl, "main", "vs_5_0", out byte[]? vsBytes) &&
                TryCompileHlsl(LoadPsHlsl, "main", "ps_5_0", out byte[]? psBytes) &&
                vsBytes is not null && psBytes is not null)
            {
                _vs = device.CreateVertexShader(vsBytes);
                _ps = device.CreatePixelShader(psBytes);
                _cbuffer = device.CreateBuffer(new BufferDescription
                {
                    ByteWidth = (uint)Marshal.SizeOf<LoadParamsCBuffer>(),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ConstantBuffer,
                });
            }
            else
            {
                _compilerFailed = true;
            }
        }
    }

    private static bool TryCompileHlsl(string source, string entryPoint, string target, out byte[]? bytecode)
    {
        bytecode = null;
        if (!OperatingSystem.IsWindows()) return false;

        byte[] utf8 = Encoding.UTF8.GetBytes(source);
        nint codePtr = nint.Zero;
        nint errPtr = nint.Zero;
        try
        {
            fixed (byte* pSrc = utf8)
            {
                int hr = D3DCompile((nint)pSrc, (nuint)utf8.Length, nint.Zero, nint.Zero, nint.Zero, entryPoint, target, 0, 0, out codePtr, out errPtr);
                if (hr < 0 || codePtr == nint.Zero)
                {
                    return false;
                }
            }

            using var blob = new Blob(codePtr);
            codePtr = nint.Zero;
            bytecode = blob.AsBytes();
            return bytecode is { Length: > 0 };
        }
        catch
        {
            return false;
        }
        finally
        {
            if (codePtr != nint.Zero) Marshal.Release(codePtr);
            if (errPtr != nint.Zero) Marshal.Release(errPtr);
        }
    }

    private bool TryReadGpuTimingMs(ID3D11DeviceContext context, int slot, out double gpuMs)
    {
        gpuMs = 0.0;
        ID3D11Query? disjoint = _disjointQueries[slot];
        ID3D11Query? qStart = _startQueries[slot];
        ID3D11Query? qEnd = _endQueries[slot];
        if (disjoint is null || qStart is null || qEnd is null)
        {
            return false;
        }

        if (!context.GetData(disjoint, AsyncGetDataFlags.DoNotFlush, out QueryDataTimestampDisjoint disjointData))
        {
            return false;
        }

        if (disjointData.Disjoint || disjointData.Frequency == 0)
        {
            return true;
        }

        if (!context.GetData(qStart, AsyncGetDataFlags.DoNotFlush, out ulong startTs) ||
            !context.GetData(qEnd, AsyncGetDataFlags.DoNotFlush, out ulong endTs))
        {
            return false;
        }

        if (endTs >= startTs)
        {
            gpuMs = (endTs - startTs) * 1000.0 / disjointData.Frequency;
        }
        return true;
    }

    private void ReleaseResources()
    {
        for (int i = 0; i < 2; i++)
        {
            _disjointQueries[i]?.Dispose();
            _startQueries[i]?.Dispose();
            _endQueries[i]?.Dispose();
            _disjointQueries[i] = null;
            _startQueries[i] = null;
            _endQueries[i] = null;
            _queryInFlight[i] = false;
        }
        _cbuffer?.Dispose();
        _ps?.Dispose();
        _vs?.Dispose();
        _rtv?.Dispose();
        _targetTex?.Dispose();
        _cbuffer = null;
        _ps = null;
        _vs = null;
        _rtv = null;
        _targetTex = null;
        _boundDevice = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseResources();
    }
}

/// <summary>
/// Allocates and commits 64 MiB DEFAULT D3D11 buffers to reserve real resident GPU VRAM.
/// Handles E_OUTOFMEMORY cleanly without crashing and releases 100% of allocations on reset/dispose.
/// </summary>
internal sealed class D3D11VramReserver : IDisposable
{
    public const int ChunkSizeMb = 64;
    private const uint ChunkSizeBytes = ChunkSizeMb * 1024u * 1024u;

    private readonly List<ID3D11Buffer> _chunks = [];
    private ID3D11Device? _boundDevice;
    private int _targetMb;
    private int _actualReservedMb;
    private bool _disposed;

    public int ActualReservedMb => _actualReservedMb;

    public void Sync(ID3D11Device device, ID3D11DeviceContext context, int targetMb)
    {
        if (_disposed) return;

        int clampedMb = Math.Clamp(targetMb, 0, PerfSimulationProfile.MaxVramReservationMb);
        if (!ReferenceEquals(_boundDevice, device))
        {
            ReleaseAll();
            _boundDevice = device;
        }

        if (clampedMb == 0)
        {
            if (_chunks.Count > 0)
            {
                ReleaseAll();
            }
            _targetMb = 0;
            return;
        }

        int desiredChunks = (clampedMb + ChunkSizeMb - 1) / ChunkSizeMb;
        if (desiredChunks == _chunks.Count && clampedMb == _targetMb)
        {
            return;
        }

        _targetMb = clampedMb;

        while (_chunks.Count > desiredChunks)
        {
            int last = _chunks.Count - 1;
            _chunks[last].Dispose();
            _chunks.RemoveAt(last);
        }

        byte[] touchBytes = new byte[4096];
        for (int i = 0; i < touchBytes.Length; i++) touchBytes[i] = (byte)(i & 0xFF);

        while (_chunks.Count < desiredChunks)
        {
            try
            {
                ID3D11Buffer buf = device.CreateBuffer(new BufferDescription
                {
                    ByteWidth = ChunkSizeBytes,
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource,
                });

                // Touch the beginning of the buffer so the GPU driver commits resident memory pages.
                var box = new Box(0, 0, 0, touchBytes.Length, 1, 1);
                context.UpdateSubresource(touchBytes, buf, 0, 0, 0, box);
                _chunks.Add(buf);
            }
            catch (SharpGenException)
            {
                // E_OUTOFMEMORY / allocation ceiling reached: clamp safely and record actual reservation.
                break;
            }
        }

        _actualReservedMb = _chunks.Count * ChunkSizeMb;
    }

    public void ReleaseAll()
    {
        foreach (ID3D11Buffer buf in _chunks)
        {
            buf.Dispose();
        }
        _chunks.Clear();
        _actualReservedMb = 0;
        _targetMb = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseAll();
        _boundDevice = null;
    }
}

/// <summary>
/// Thread-safe coordinator combining PerfSimulationProfile, PerfTelemetryAccumulator,
/// CpuContentionWorker, D3D11SyntheticGpuLoad, D3D11VramReserver, and deterministic frame-drop/delay injection.
/// </summary>
internal sealed class MonoclePerfSimulator : IDisposable
{
    private readonly object _profileLock = new();
    private readonly PerfTelemetryAccumulator _telemetry = new();
    private readonly CpuContentionWorker _cpuWorker = new();
    private readonly D3D11SyntheticGpuLoad _gpuLoad = new();
    private readonly D3D11VramReserver _vramReserver = new();
    private readonly HighResFrameWaiter _delayWaiter = new();

    private PerfSimulationProfile _profile = PerfSimulationProfile.Inactive;
    private long _frameOrdinal;
    private bool _disposed;

    public PerfSimulationProfile ActiveProfile
    {
        get
        {
            lock (_profileLock)
            {
                return _profile;
            }
        }
    }

    public int ActualVramReservedMb => _vramReserver.ActualReservedMb;

    public PerfSimulationProfile SetProfile(PerfSimulationProfile profile)
    {
        PerfSimulationProfile normalized = profile.Normalize();
        lock (_profileLock)
        {
            if (_disposed) return PerfSimulationProfile.Inactive;
            _profile = normalized;
            _cpuWorker.Apply(normalized.CpuContentionThreads, normalized.CpuContentionDuty);
        }
        return normalized;
    }

    public void Reset()
    {
        lock (_profileLock)
        {
            _profile = PerfSimulationProfile.Inactive;
            _cpuWorker.Stop();
        }
        _telemetry.Reset();
        Interlocked.Exchange(ref _frameOrdinal, 0);
    }

    public PerfTelemetrySnapshot GetTelemetry(DisplayConfig displayConfig, bool reset = false) =>
        _telemetry.GetSnapshot(
            ActiveProfile,
            displayConfig.RenderWidth,
            displayConfig.RenderHeight,
            displayConfig.RefreshRateHz,
            reset);

    /// <summary>
    /// Executes per-frame D3D11 synthetic GPU load, VRAM reservation sync, deterministic frame drop,
    /// and extra frame delay on the D3D11 rendering/pumping thread, recording real timing into telemetry.
    /// </summary>
    public void ExecuteD3D11Frame(
        ID3D11Device device,
        ID3D11DeviceContext context,
        double frameIntervalMs,
        double targetHz,
        out bool shouldDropFrame)
    {
        PerfSimulationProfile p = ActiveProfile;
        _vramReserver.Sync(device, context, p.VramReservationMb);

        long ordinal = Interlocked.Increment(ref _frameOrdinal);
        shouldDropFrame = FrameDropScheduler.ShouldDropFrame(ordinal, p.FrameDropEveryN);

        double gpuMs = 0.0;
        if (p.SceneGpuLoadMs > 0.0)
        {
            if (!shouldDropFrame)
            {
                gpuMs = _gpuLoad.Execute(device, context, p.SceneGpuLoadMs);
            }
        }
        else if (_gpuLoad.LastMeasuredGpuMs > 0.0)
        {
            _gpuLoad.Reset();
        }

        if (p.ExtraFrameDelayMs > 0.0)
        {
            ApplyPreciseDelay(p.ExtraFrameDelayMs);
        }

        _telemetry.RecordFrame(frameIntervalMs, gpuMs, shouldDropFrame, targetHz);
    }

    public void RecordFrameOnly(double frameIntervalMs, double targetHz, bool wasDropped = false, double sceneGpuMs = 0.0)
    {
        _telemetry.RecordFrame(frameIntervalMs, sceneGpuMs, wasDropped, targetHz);
    }

    private void ApplyPreciseDelay(double delayMs)
    {
        long start = Stopwatch.GetTimestamp();
        double targetTicks = delayMs * Stopwatch.Frequency / 1000.0;
        if (delayMs >= 1.5)
        {
            _delayWaiter.WaitMilliseconds(delayMs - 0.5);
        }
        while ((Stopwatch.GetTimestamp() - start) < targetTicks)
        {
            Thread.SpinWait(32);
        }
    }

    public void Dispose()
    {
        lock (_profileLock)
        {
            if (_disposed) return;
            _disposed = true;
            _profile = PerfSimulationProfile.Inactive;
        }
        _cpuWorker.Dispose();
        _gpuLoad.Dispose();
        _vramReserver.Dispose();
        _delayWaiter.Dispose();
    }
}
