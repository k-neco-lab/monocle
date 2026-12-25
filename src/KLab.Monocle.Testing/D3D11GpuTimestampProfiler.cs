using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KLab.Monocle.Core;

namespace KLab.Monocle.Testing;

/// <summary>
/// Single resolved GPU timestamp query sample for a named pass.
/// </summary>
public readonly record struct GpuTimestampSample(
    string PassName,
    double DurationMs,
    bool Disjoint,
    long Sequence);

/// <summary>
/// Aggregated GPU pass timing statistics across all resolved non-disjoint samples.
/// </summary>
public readonly record struct GpuPassSummary(
    string PassName,
    int ValidSamples,
    int DisjointSkippedCount,
    double MeanMs,
    double MinMs,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double MaxMs);

/// <summary>
/// Raw timestamp query resolution returned by an <see cref="IGpuTimestampBackend"/>.
/// </summary>
public readonly record struct GpuTimestampQueryResult(
    bool Ready,
    bool Disjoint,
    ulong Frequency,
    ulong StartTicks,
    ulong EndTicks)
{
    public bool TryComputeDurationMs(out double durationMs)
    {
        durationMs = 0.0;
        if (!Ready || Disjoint || Frequency == 0 || EndTicks < StartTicks)
        {
            return false;
        }
        durationMs = (EndTicks - StartTicks) * 1000.0 / Frequency;
        return true;
    }
}

/// <summary>
/// Abstraction over GPU timestamp query pairs (Disjoint + Start + End) enabling both
/// native Windows D3D11 COM execution and deterministic cross-platform unit testing.
/// </summary>
public interface IGpuTimestampBackend : IDisposable
{
    int CreateQuerySlot();
    void BeginPass(int slot);
    void EndPass(int slot);
    GpuTimestampQueryResult TryResolve(int slot, bool waitForCompletion);
}

/// <summary>
/// Generic D3D11 GPU Timestamp Query profiler supporting ring-buffered asynchronous query slots,
/// automatic disjoint clock detection/retry, and per-pass percentile aggregation.
/// </summary>
public sealed class D3D11GpuTimestampProfiler : IDisposable
{
    private readonly record struct InFlightEntry(int Slot, string PassName, long Sequence);

    private sealed class PassAccumulator
    {
        public List<double> DurationsMs { get; } = [];
        public int DisjointSkipped { get; set; }
    }

    private readonly IGpuTimestampBackend _backend;
    private readonly int[] _slots;
    private readonly Queue<int> _freeSlots = new();
    private readonly Queue<InFlightEntry> _inFlight = new();
    private readonly Dictionary<string, PassAccumulator> _passes = new(StringComparer.Ordinal);
    private readonly List<GpuTimestampSample> _samples = [];
    private readonly int _maxDisjointRetries;
    private long _sequence;
    private bool _disposed;

    public D3D11GpuTimestampProfiler(
        IGpuTimestampBackend backend,
        int bufferedSlots = 3,
        int maxDisjointRetries = 2)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (bufferedSlots < 1 || bufferedSlots > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(bufferedSlots), bufferedSlots, "Buffered slots must be in [1, 64].");
        }
        if (maxDisjointRetries < 0 || maxDisjointRetries > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDisjointRetries), maxDisjointRetries, "Max disjoint retries must be in [0, 16].");
        }

        _backend = backend;
        _maxDisjointRetries = maxDisjointRetries;
        _slots = new int[bufferedSlots];
        for (int i = 0; i < bufferedSlots; i++)
        {
            int slot = backend.CreateQuerySlot();
            _slots[i] = slot;
            _freeSlots.Enqueue(slot);
        }
    }

    /// <summary>
    /// Creates a hardware D3D11 timestamp profiler bound to raw COM <c>ID3D11Device*</c> and
    /// <c>ID3D11DeviceContext*</c> pointers (e.g., <c>device.NativePointer</c> from Vortice/Silk.NET/SharpDX).
    /// Throws <see cref="PlatformNotSupportedException"/> on non-Windows platforms.
    /// </summary>
    public static D3D11GpuTimestampProfiler CreateForNativeD3D11(
        nint d3d11DevicePtr,
        nint d3d11ContextPtr,
        int bufferedSlots = 3,
        int maxDisjointRetries = 2)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Native D3D11 GPU timestamp queries are only supported on Windows.");
        }

        var backend = new D3D11ComTimestampBackend(d3d11DevicePtr, d3d11ContextPtr);
        try
        {
            return new D3D11GpuTimestampProfiler(backend, bufferedSlots, maxDisjointRetries);
        }
        catch
        {
            backend.Dispose();
            throw;
        }
    }

    public int BufferedSlotCount => _slots.Length;

    public int InFlightCount => _inFlight.Count;

    public IReadOnlyList<GpuTimestampSample> Samples => _samples;

    /// <summary>
    /// Measures a named GPU pass. When <paramref name="waitForResult"/> is true, synchronously resolves
    /// the query and retries up to <c>maxDisjointRetries</c> times if the GPU clock reports a disjoint event.
    /// When false, queues the query in the ring buffer to avoid stalling the GPU pipeline.
    /// </summary>
    public double? MeasurePass(string passName, Action gpuWork, bool waitForResult = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidatePassName(passName);
        ArgumentNullException.ThrowIfNull(gpuWork);

        if (!waitForResult)
        {
            using (BeginScope(passName))
            {
                gpuWork();
            }
            PollCompleted();
            return null;
        }

        int attempts = 1 + _maxDisjointRetries;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            int slot = AcquireSlot();
            long seq = ++_sequence;
            _backend.BeginPass(slot);
            try
            {
                gpuWork();
            }
            finally
            {
                _backend.EndPass(slot);
            }

            GpuTimestampQueryResult result = _backend.TryResolve(slot, waitForCompletion: true);
            _freeSlots.Enqueue(slot);

            if (result.Ready && result.TryComputeDurationMs(out double durationMs))
            {
                RecordResolved(passName, durationMs, disjoint: false, seq);
                return durationMs;
            }

            RecordResolved(passName, 0.0, disjoint: true, seq);
        }

        return null;
    }

    /// <summary>
    /// Begins a scoped GPU timestamp pass; disposing the returned scope ends the pass and enqueues it for resolution.
    /// </summary>
    public GpuPassScope BeginScope(string passName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidatePassName(passName);

        PollCompleted();
        int slot = AcquireSlot();
        long seq = ++_sequence;
        _backend.BeginPass(slot);
        return new GpuPassScope(this, slot, passName, seq);
    }

    /// <summary>
    /// Non-blockingly polls in-flight timestamp queries and records any completed results.
    /// </summary>
    public int PollCompleted()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int resolved = 0;

        while (_inFlight.Count > 0)
        {
            InFlightEntry head = _inFlight.Peek();
            GpuTimestampQueryResult result = _backend.TryResolve(head.Slot, waitForCompletion: false);
            if (!result.Ready)
            {
                break;
            }

            _inFlight.Dequeue();
            _freeSlots.Enqueue(head.Slot);
            ApplyQueryResult(head, result);
            resolved++;
        }

        return resolved;
    }

    /// <summary>
    /// Synchronously resolves all currently in-flight GPU timestamp queries.
    /// </summary>
    public int FlushAndResolveAll()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int resolved = 0;

        while (_inFlight.Count > 0)
        {
            InFlightEntry head = _inFlight.Dequeue();
            GpuTimestampQueryResult result = _backend.TryResolve(head.Slot, waitForCompletion: true);
            _freeSlots.Enqueue(head.Slot);
            ApplyQueryResult(head, result);
            resolved++;
        }

        return resolved;
    }

    public GpuPassSummary GetPassSummary(string passName)
    {
        ValidatePassName(passName);
        if (!_passes.TryGetValue(passName, out PassAccumulator? acc))
        {
            return new GpuPassSummary(passName, 0, 0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0);
        }

        return BuildSummary(passName, acc);
    }

    public IReadOnlyList<GpuPassSummary> GetAllSummaries()
    {
        if (_passes.Count == 0)
        {
            return Array.Empty<GpuPassSummary>();
        }

        var list = new List<GpuPassSummary>(_passes.Count);
        foreach (KeyValuePair<string, PassAccumulator> kv in _passes.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            list.Add(BuildSummary(kv.Key, kv.Value));
        }
        return list;
    }

    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        FlushAndResolveAll();
        _passes.Clear();
        _samples.Clear();
        _sequence = 0;
    }

    private int AcquireSlot()
    {
        if (_freeSlots.Count == 0 && _inFlight.Count > 0)
        {
            InFlightEntry oldest = _inFlight.Dequeue();
            GpuTimestampQueryResult result = _backend.TryResolve(oldest.Slot, waitForCompletion: true);
            _freeSlots.Enqueue(oldest.Slot);
            ApplyQueryResult(oldest, result);
        }

        return _freeSlots.Dequeue();
    }

    private void CompleteScope(int slot, string passName, long sequence)
    {
        _backend.EndPass(slot);
        _inFlight.Enqueue(new InFlightEntry(slot, passName, sequence));
    }

    private void ApplyQueryResult(InFlightEntry entry, GpuTimestampQueryResult result)
    {
        if (result.Ready && result.TryComputeDurationMs(out double durationMs))
        {
            RecordResolved(entry.PassName, durationMs, disjoint: false, entry.Sequence);
        }
        else
        {
            RecordResolved(entry.PassName, 0.0, disjoint: true, entry.Sequence);
        }
    }

    private void RecordResolved(string passName, double durationMs, bool disjoint, long sequence)
    {
        if (!_passes.TryGetValue(passName, out PassAccumulator? acc))
        {
            acc = new PassAccumulator();
            _passes[passName] = acc;
        }

        _samples.Add(new GpuTimestampSample(passName, durationMs, disjoint, sequence));
        if (disjoint)
        {
            acc.DisjointSkipped++;
        }
        else
        {
            acc.DurationsMs.Add(durationMs);
        }
    }

    private static GpuPassSummary BuildSummary(string passName, PassAccumulator acc)
    {
        int n = acc.DurationsMs.Count;
        if (n == 0)
        {
            return new GpuPassSummary(passName, 0, acc.DisjointSkipped, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0);
        }

        FrameBudgetProfileSummary dist = FrameBudgetProfiler.Analyze(acc.DurationsMs.ToArray(), targetHz: 90.0);
        return new GpuPassSummary(
            PassName: passName,
            ValidSamples: n,
            DisjointSkippedCount: acc.DisjointSkipped,
            MeanMs: dist.MeanMs,
            MinMs: dist.MinMs,
            P50Ms: dist.P50Ms,
            P95Ms: dist.P95Ms,
            P99Ms: dist.P99Ms,
            MaxMs: dist.MaxMs);
    }

    private static void ValidatePassName(string passName)
    {
        if (string.IsNullOrWhiteSpace(passName))
        {
            throw new ArgumentException("Pass name cannot be null or whitespace.", nameof(passName));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _inFlight.Clear();
        _freeSlots.Clear();
        _backend.Dispose();
    }

    public struct GpuPassScope : IDisposable
    {
        private D3D11GpuTimestampProfiler? _profiler;
        private readonly int _slot;
        private readonly string _passName;
        private readonly long _sequence;

        internal GpuPassScope(D3D11GpuTimestampProfiler profiler, int slot, string passName, long sequence)
        {
            _profiler = profiler;
            _slot = slot;
            _passName = passName;
            _sequence = sequence;
        }

        public void Dispose()
        {
            D3D11GpuTimestampProfiler? profiler = _profiler;
            if (profiler is null) return;
            _profiler = null;
            profiler.CompleteScope(_slot, _passName, _sequence);
        }
    }
}

/// <summary>
/// Zero-dependency Windows COM vtable implementation of <see cref="IGpuTimestampBackend"/>
/// invoking <c>ID3D11Device::CreateQuery</c> and <c>ID3D11DeviceContext::Begin/End/GetData</c> directly.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class D3D11ComTimestampBackend : IGpuTimestampBackend
{
    private const uint D3D11QueryTimestamp = 2;
    private const uint D3D11QueryTimestampDisjoint = 3;
    private const uint D3D11AsyncGetDataDoNotFlush = 0x1;
    private const int HResultOk = 0;
    private const int HResultFalse = 1;
    private const int MaxSyncPollIterations = 100_000;

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11QueryDesc
    {
        public uint Query;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11QueryDataTimestampDisjoint
    {
        public ulong Frequency;
        public int Disjoint;
    }

    private readonly record struct QueryTriple(nint Disjoint, nint Start, nint End);

    private readonly nint _device;
    private readonly nint _context;
    private readonly List<QueryTriple> _slots = [];
    private bool _disposed;

    public D3D11ComTimestampBackend(nint devicePtr, nint contextPtr)
    {
        if (devicePtr == nint.Zero)
        {
            throw new ArgumentException("D3D11 device pointer cannot be zero.", nameof(devicePtr));
        }
        if (contextPtr == nint.Zero)
        {
            throw new ArgumentException("D3D11 device context pointer cannot be zero.", nameof(contextPtr));
        }

        _device = devicePtr;
        _context = contextPtr;
        ComAddRef(_device);
        ComAddRef(_context);
    }

    public int CreateQuerySlot()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        nint qDisjoint = CreateQuery(D3D11QueryTimestampDisjoint);
        nint qStart = nint.Zero;
        nint qEnd = nint.Zero;
        try
        {
            qStart = CreateQuery(D3D11QueryTimestamp);
            qEnd = CreateQuery(D3D11QueryTimestamp);
            int idx = _slots.Count;
            _slots.Add(new QueryTriple(qDisjoint, qStart, qEnd));
            return idx;
        }
        catch
        {
            ComRelease(qEnd);
            ComRelease(qStart);
            ComRelease(qDisjoint);
            throw;
        }
    }

    public void BeginPass(int slot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        QueryTriple q = _slots[slot];
        ContextBegin(_context, q.Disjoint);
        ContextEnd(_context, q.Start);
    }

    public void EndPass(int slot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        QueryTriple q = _slots[slot];
        ContextEnd(_context, q.End);
        ContextEnd(_context, q.Disjoint);
    }

    public GpuTimestampQueryResult TryResolve(int slot, bool waitForCompletion)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        QueryTriple q = _slots[slot];

        if (!TryGetQueryData(q.Disjoint, waitForCompletion, out D3D11QueryDataTimestampDisjoint disjointData))
        {
            return new GpuTimestampQueryResult(Ready: false, Disjoint: false, Frequency: 0, StartTicks: 0, EndTicks: 0);
        }

        if (disjointData.Disjoint != 0 || disjointData.Frequency == 0)
        {
            return new GpuTimestampQueryResult(Ready: true, Disjoint: true, Frequency: disjointData.Frequency, StartTicks: 0, EndTicks: 0);
        }

        if (!TryGetQueryData(q.Start, waitForCompletion, out ulong startTicks) ||
            !TryGetQueryData(q.End, waitForCompletion, out ulong endTicks))
        {
            return new GpuTimestampQueryResult(Ready: false, Disjoint: false, Frequency: disjointData.Frequency, StartTicks: 0, EndTicks: 0);
        }

        return new GpuTimestampQueryResult(
            Ready: true,
            Disjoint: false,
            Frequency: disjointData.Frequency,
            StartTicks: startTicks,
            EndTicks: endTicks);
    }

    private nint CreateQuery(uint queryType)
    {
        var desc = new D3D11QueryDesc { Query = queryType, MiscFlags = 0 };
        nint query = nint.Zero;
        nint* vtbl = *(nint**)_device;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11QueryDesc*, nint*, int>)vtbl[24];
        int hr = fn(_device, &desc, &query);
        if (hr < 0 || query == nint.Zero)
        {
            Marshal.ThrowExceptionForHR(hr < 0 ? hr : unchecked((int)0x80004005));
        }
        return query;
    }

    private bool TryGetQueryData<T>(nint query, bool waitForCompletion, out T data) where T : unmanaged
    {
        data = default;
        uint flags = waitForCompletion ? 0u : D3D11AsyncGetDataDoNotFlush;
        int maxPolls = waitForCompletion ? MaxSyncPollIterations : 1;

        fixed (T* pData = &data)
        {
            for (int i = 0; i < maxPolls; i++)
            {
                int hr = ContextGetData(_context, query, pData, (uint)sizeof(T), flags);
                if (hr == HResultOk)
                {
                    return true;
                }
                if (hr != HResultFalse)
                {
                    return false;
                }
                if (waitForCompletion)
                {
                    Thread.SpinWait(16);
                }
            }
        }

        return false;
    }

    private static void ContextBegin(nint context, nint asyncPtr)
    {
        nint* vtbl = *(nint**)context;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, void>)vtbl[27];
        fn(context, asyncPtr);
    }

    private static void ContextEnd(nint context, nint asyncPtr)
    {
        nint* vtbl = *(nint**)context;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, void>)vtbl[28];
        fn(context, asyncPtr);
    }

    private static int ContextGetData(nint context, nint asyncPtr, void* data, uint size, uint flags)
    {
        nint* vtbl = *(nint**)context;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, void*, uint, uint, int>)vtbl[29];
        return fn(context, asyncPtr, data, size, flags);
    }

    private static void ComAddRef(nint obj)
    {
        if (obj == nint.Zero) return;
        nint* vtbl = *(nint**)obj;
        var fn = (delegate* unmanaged[Stdcall]<nint, uint>)vtbl[1];
        fn(obj);
    }

    private static void ComRelease(nint obj)
    {
        if (obj == nint.Zero) return;
        nint* vtbl = *(nint**)obj;
        var fn = (delegate* unmanaged[Stdcall]<nint, uint>)vtbl[2];
        fn(obj);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (QueryTriple q in _slots)
        {
            ComRelease(q.End);
            ComRelease(q.Start);
            ComRelease(q.Disjoint);
        }
        _slots.Clear();

        ComRelease(_context);
        ComRelease(_device);
    }
}
