using System.Diagnostics;
using System.IO.Pipes;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KLab.Monocle.Core;

/// <summary>
/// Host bridge exposing input state, driver telemetry/haptics, PNG capture, and lifecycle hooks to JSON-RPC automation.
/// </summary>
public interface IMonocleAutomationHost
{
    MonocleSnapshot ExecuteOnState(Func<MonocleInputController, MonocleSnapshot> action);
    MonocleTelemetrySnapshot GetTelemetry();
    IReadOnlyList<HapticVibrationEvent> GetHaptics(ulong afterSequence, out ulong latestSequence);
    Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default);
    Task<CapturedFrameData> CaptureRawFrameAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Raw BGRA8 frame capture is not configured on this host.");
    Task<CaptureBurstResult> CaptureBurstAsync(
        int frameCount,
        int intervalFrames,
        PixelRect? roi = null,
        bool savePngs = false,
        string? outputDir = null,
        double? spikeMadThreshold = null,
        CancellationToken cancellationToken = default) =>
        CaptureBurstHelper.CaptureDefaultAsync(
            this, frameCount, intervalFrames, roi, savePngs, outputDir, spikeMadThreshold, cancellationToken);
    SceneInputProbeSnapshot GetSceneInputState(bool reset = false) => SceneInputProbeSnapshot.Inactive;
    DisplayConfig DisplayConfig => DisplayConfig.DefaultWidescreen;
    PerfSimulationProfile GetPerfProfile() => PerfSimulationProfile.Inactive;
    PerfSimulationProfile SetPerfProfile(PerfSimulationProfile profile) => PerfSimulationProfile.Inactive;
    PerfTelemetrySnapshot GetPerfTelemetry(bool reset = false) => default;
    string? VrPathregOverride => Environment.GetEnvironmentVariable("VR_PATHREG_OVERRIDE");
    void OnFrameStepped(MonocleSnapshot snapshot, float deltaSeconds) { }
    void RequestShutdown() { }
}

internal static class CaptureBurstHelper
{
    public static async Task<CaptureBurstResult> CaptureDefaultAsync(
        IMonocleAutomationHost host,
        int frameCount,
        int intervalFrames,
        PixelRect? roi,
        bool savePngs,
        string? outputDir,
        double? spikeMadThreshold,
        CancellationToken ct)
    {
        int count = Math.Clamp(frameCount, 1, 300);
        int interval = Math.Clamp(intervalFrames, 1, 60);
        var frames = new List<CapturedFrameData>(count);
        List<string?>? savedPaths = savePngs ? new List<string?>(count) : null;

        string? resolvedDir = null;
        if (savePngs)
        {
            resolvedDir = string.IsNullOrWhiteSpace(outputDir)
                ? Path.Combine(Path.GetTempPath(), $"monocle-burst-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..36])
                : Path.GetFullPath(outputDir);
            Directory.CreateDirectory(resolvedDir);
        }

        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            MonocleSnapshot snap = host.ExecuteOnState(static ctrl => ctrl.GetSnapshot());
            CapturedFrameData raw = await host.CaptureRawFrameAsync(ct).ConfigureAwait(false);
            CapturedFrameData enriched = EnrichWithPoses(raw, in snap);
            frames.Add(enriched);

            if (savePngs && savedPaths is not null && resolvedDir is not null)
            {
                byte[]? pngBytes = enriched.PngBytes;
                if (pngBytes is null)
                {
                    pngBytes = await host.CapturePngAsync(ct).ConfigureAwait(false);
                }
                string filePath = Path.Combine(resolvedDir, $"frame-{i:D4}.png");
                await File.WriteAllBytesAsync(filePath, pngBytes, ct).ConfigureAwait(false);
                savedPaths.Add(filePath);
            }

            if (i + 1 < count && interval > 1)
            {
                await Task.Delay(Math.Max(1, (interval - 1) * 8), ct).ConfigureAwait(false);
            }
        }

        return CaptureBurstAnalyzer.Analyze(frames, roi, spikeMadThreshold: spikeMadThreshold, savedPngPaths: savedPaths);
    }

    public static CapturedFrameData EnrichWithPoses(in CapturedFrameData raw, in MonocleSnapshot snap)
    {
        ulong ts = raw.TimestampUs != 0 ? raw.TimestampUs : MonocleSharedMemory.GetMonotonicMicroseconds();
        bool hasPoses = raw.HmdPose.Connected || raw.LeftHandPose.Connected || raw.RightHandPose.Connected;
        return hasPoses
            ? raw with { TimestampUs = ts }
            : raw with
            {
                TimestampUs = ts,
                HmdPose = snap.HmdPose,
                LeftHandPose = snap.LeftHandPose,
                RightHandPose = snap.RightHandPose,
            };
    }
}

/// <summary>
/// Thread-safe in-process automation host backed by a MonocleInputController, optional shared memory, and optional frame capture.
/// </summary>
public sealed class HeadlessMonocleAutomationHost : IMonocleAutomationHost, IDisposable
{
    private readonly MonocleInputController _controller;
    private readonly MonocleSharedMemory? _sharedMemory;
    private readonly IMonocleFrameCapture? _frameCapture;
    private readonly string? _vrPathregOverride;
    private readonly SceneInputProbeTracker? _sceneInputProbe;
    private readonly PerfTelemetryAccumulator _perfTelemetry = new();
    private readonly CpuContentionWorker _cpuWorker = new();
    private readonly object _stateLock = new();
    private readonly object _perfLock = new();
    private PerfSimulationProfile _perfProfile = PerfSimulationProfile.Inactive;
    private long _stepOrdinal;
    private bool _shutdownRequested;

    public HeadlessMonocleAutomationHost(
        MonocleInputController controller,
        MonocleSharedMemory? sharedMemory = null,
        IMonocleFrameCapture? frameCapture = null,
        string? vrPathregOverride = null,
        SceneInputProbeTracker? sceneInputProbe = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _sharedMemory = sharedMemory;
        _frameCapture = frameCapture;
        _vrPathregOverride = vrPathregOverride;
        _sceneInputProbe = sceneInputProbe;
    }

    public bool ShutdownRequested => Volatile.Read(ref _shutdownRequested);
    public string? VrPathregOverride => _vrPathregOverride ?? Environment.GetEnvironmentVariable("VR_PATHREG_OVERRIDE");
    public DisplayConfig DisplayConfig => _controller.DisplayConfig;

    public PerfSimulationProfile GetPerfProfile()
    {
        lock (_perfLock)
        {
            return _perfProfile;
        }
    }

    public PerfSimulationProfile SetPerfProfile(PerfSimulationProfile profile)
    {
        PerfSimulationProfile normalized = profile.Normalize();
        lock (_perfLock)
        {
            _perfProfile = normalized;
            _cpuWorker.Apply(normalized.CpuContentionThreads, normalized.CpuContentionDuty);
            return normalized;
        }
    }

    public PerfTelemetrySnapshot GetPerfTelemetry(bool reset = false)
    {
        PerfSimulationProfile active = GetPerfProfile();
        DisplayConfig dc = _controller.DisplayConfig;
        return _perfTelemetry.GetSnapshot(active, dc.RenderWidth, dc.RenderHeight, dc.RefreshRateHz, reset);
    }

    public void OnFrameStepped(MonocleSnapshot snapshot, float deltaSeconds)
    {
        PerfSimulationProfile p = GetPerfProfile();
        long ord = Interlocked.Increment(ref _stepOrdinal);
        bool dropped = FrameDropScheduler.ShouldDropFrame(ord, p.FrameDropEveryN);
        double intervalMs = Math.Max(0.0, deltaSeconds * 1000.0) + p.ExtraFrameDelayMs;
        _perfTelemetry.RecordFrame(intervalMs, p.SceneGpuLoadMs, dropped, _controller.DisplayConfig.RefreshRateHz);
    }

    public void Dispose()
    {
        _cpuWorker.Dispose();
    }

    public MonocleSnapshot ExecuteOnState(Func<MonocleInputController, MonocleSnapshot> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_stateLock)
        {
            MonocleSnapshot snapshot = action(_controller);
            _sharedMemory?.WriteHostState(in snapshot);
            return snapshot;
        }
    }

    public MonocleTelemetrySnapshot GetTelemetry() =>
        _sharedMemory?.ReadTelemetry() ?? default;

    public IReadOnlyList<HapticVibrationEvent> GetHaptics(ulong afterSequence, out ulong latestSequence)
    {
        if (_sharedMemory is null)
        {
            latestSequence = afterSequence;
            return Array.Empty<HapticVibrationEvent>();
        }
        return _sharedMemory.ReadHapticEventsSince(afterSequence, out latestSequence);
    }

    public Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default)
    {
        if (_frameCapture is null)
        {
            throw new InvalidOperationException("No IMonocleFrameCapture provider is configured on this host.");
        }
        return _frameCapture.CapturePngAsync(cancellationToken);
    }

    public Task<CapturedFrameData> CaptureRawFrameAsync(CancellationToken cancellationToken = default)
    {
        if (_frameCapture is null)
        {
            throw new InvalidOperationException("No IMonocleFrameCapture provider is configured on this host.");
        }
        return _frameCapture.CaptureRawFrameAsync(cancellationToken);
    }

    public SceneInputProbeSnapshot GetSceneInputState(bool reset = false) =>
        _sceneInputProbe?.GetSnapshot(reset) ?? SceneInputProbeSnapshot.Inactive;

    public void RequestShutdown() => Volatile.Write(ref _shutdownRequested, true);
}

/// <summary>
/// Newline-delimited JSON-RPC 2.0 automation server supporting arbitrary bidirectional streams
/// and local Windows/Unix named pipes (default: \\.\pipe\monocle-rpc) with deterministic .mtrace.jsonl recording and replay.
/// </summary>
public sealed class MonocleAutomationServer : IDisposable
{
    public const string DefaultPipeName = "monocle-rpc";
    public const string PipeEnvVar = "MONOCLE_RPC_PIPE";

    private static readonly HashSet<string> RecordableMethods = new(StringComparer.Ordinal)
    {
        "monocle.step",
        "monocle.setMode",
        "monocle.setHmdPose",
        "monocle.setHandPose",
        "monocle.aimUv",
        "monocle.aimWorld",
        "monocle.setInput",
        "monocle.click",
        "monocle.drag",
        "monocle.scroll",
        "monocle.reset",
    };

    private readonly string _pipeName;
    private readonly IMonocleAutomationHost _host;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _recordLock = new();
    private readonly List<string> _recordedLines = [];

    private Task? _listenTask;
    private bool _isRecording;
    private bool _isReplaying;
    private string? _recordOutputPath;
    private long _stepFrameCount;
    private bool _disposed;

    public MonocleAutomationServer(IMonocleAutomationHost host, string? pipeName = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        string? envPipe = Environment.GetEnvironmentVariable(PipeEnvVar);
        _pipeName = DriverPipeProtocol.NormalizePipeName(pipeName ?? envPipe ?? DefaultPipeName);
    }

    public string PipeName => _pipeName;
    public long StepFrameCount => Interlocked.Read(ref _stepFrameCount);

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_listenTask is not null) return;
        _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    public Task ServeStreamAsync(Stream duplexStream, CancellationToken cancellationToken = default) =>
        ServeStreamAsync(duplexStream, duplexStream, cancellationToken);

    public async Task ServeStreamAsync(Stream readStream, Stream writeStream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(readStream);
        ArgumentNullException.ThrowIfNull(writeStream);

        using var reader = new StreamReader(readStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        await using var writer = new StreamWriter(writeStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException)
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string? response = await HandleJsonRpcAsync(line, cancellationToken).ConfigureAwait(false);
            if (response is not null)
            {
                await writer.WriteLineAsync(response.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<string?> HandleJsonRpcAsync(string rawJson, CancellationToken cancellationToken = default)
    {
        JsonNode? idNode = null;
        bool hasId = false;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            return BuildErrorResponse(null, -32700, "Parse error", ex.Message);
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return BuildErrorResponse(null, -32600, "Invalid Request", "JSON-RPC payload must be an object.");
            }

            if (root.TryGetProperty("id", out JsonElement idElem))
            {
                hasId = true;
                idNode = JsonNode.Parse(idElem.GetRawText());
            }

            if (!root.TryGetProperty("jsonrpc", out JsonElement verElem) ||
                verElem.ValueKind != JsonValueKind.String ||
                !string.Equals(verElem.GetString(), "2.0", StringComparison.Ordinal))
            {
                return hasId ? BuildErrorResponse(idNode, -32600, "Invalid Request", "Missing or unsupported jsonrpc version (expected \"2.0\").") : null;
            }

            if (!root.TryGetProperty("method", out JsonElement methodElem) ||
                methodElem.ValueKind != JsonValueKind.String)
            {
                return hasId ? BuildErrorResponse(idNode, -32600, "Invalid Request", "Missing method string.") : null;
            }

            string method = methodElem.GetString()!;
            JsonElement? paramsElem = root.TryGetProperty("params", out JsonElement p) ? p : null;

            try
            {
                JsonNode result = await DispatchMethodAsync(method, paramsElem, recordToTrace: true, cancellationToken).ConfigureAwait(false);
                return hasId ? BuildSuccessResponse(idNode, result) : null;
            }
            catch (RpcMethodException rpcEx)
            {
                return hasId ? BuildErrorResponse(idNode, rpcEx.Code, rpcEx.Message, rpcEx.ErrorData) : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return hasId ? BuildErrorResponse(idNode, -32603, "Internal error", ex.Message) : null;
            }
        }
    }

    private async Task<JsonNode> DispatchMethodAsync(
        string method,
        JsonElement? paramsElem,
        bool recordToTrace,
        CancellationToken ct)
    {
        if (recordToTrace && RecordableMethods.Contains(method))
        {
            RecordEventIfActive(method, paramsElem);
        }

        return method switch
        {
            "monocle.ping" => HandlePing(),
            "monocle.getState" => HandleGetState(),
            "monocle.waitFrames" => await HandleWaitFramesAsync(paramsElem, ct).ConfigureAwait(false),
            "monocle.step" => HandleStep(paramsElem),
            "monocle.setMode" => HandleSetMode(paramsElem),
            "monocle.setHmdPose" => HandleSetHmdPose(paramsElem),
            "monocle.setHandPose" => HandleSetHandPose(paramsElem),
            "monocle.aimUv" => HandleAimUv(paramsElem),
            "monocle.aimWorld" => HandleAimWorld(paramsElem),
            "monocle.setInput" => HandleSetInput(paramsElem),
            "monocle.click" => await HandleClickAsync(paramsElem, ct).ConfigureAwait(false),
            "monocle.drag" => await HandleDragAsync(paramsElem, ct).ConfigureAwait(false),
            "monocle.scroll" => HandleScroll(paramsElem),
            "monocle.getHaptics" => HandleGetHaptics(paramsElem),
            "monocle.waitHaptic" => await HandleWaitHapticAsync(paramsElem, ct).ConfigureAwait(false),
            "monocle.capturePng" => await HandleCapturePngAsync(paramsElem, ct).ConfigureAwait(false),
            "monocle.captureBurst" => await HandleCaptureBurstAsync(paramsElem, ct).ConfigureAwait(false),
            "monocle.playTrajectory" => await HandlePlayTrajectoryAsync(paramsElem, ct).ConfigureAwait(false),
            "monocle.getSceneInputState" => HandleGetSceneInputState(paramsElem),
            "monocle.setPerfProfile" => HandleSetPerfProfile(paramsElem),
            "monocle.getPerfTelemetry" => HandleGetPerfTelemetry(paramsElem),
            "monocle.recordStart" => HandleRecordStart(paramsElem),
            "monocle.recordStop" => HandleRecordStop(paramsElem),
            "monocle.replay" => await HandleReplayAsync(paramsElem, ct).ConfigureAwait(false),
            "monocle.reset" => HandleReset(),
            "monocle.shutdown" => HandleShutdown(),
            _ => throw new RpcMethodException(-32601, $"Method not found: {method}"),
        };
    }

    private JsonNode HandlePing() => new JsonObject
    {
        ["ok"] = true,
        ["protocol"] = "monocle-rpc/0.1",
        ["timestampUs"] = (long)MonocleSharedMemory.GetMonotonicMicroseconds(),
    };

    private JsonNode HandleGetState()
    {
        MonocleSnapshot snap = _host.ExecuteOnState(static ctrl => ctrl.GetSnapshot());
        MonocleTelemetrySnapshot telemetry = _host.GetTelemetry();
        return SerializeState(
            snap,
            telemetry,
            GetCompositeFrameIndex(telemetry),
            _host.VrPathregOverride,
            _host.DisplayConfig,
            _host.GetPerfProfile().IsActive);
    }

    private async Task<JsonNode> HandleWaitFramesAsync(JsonElement? p, CancellationToken ct)
    {
        int count = Math.Max(1, GetOptionalInt(p, "count", 1));
        int timeoutMs = Math.Clamp(GetOptionalInt(p, "timeoutMs", 5000), 10, 60_000);

        ulong startFrame = GetCompositeFrameIndex(_host.GetTelemetry());
        ulong targetFrame = startFrame + (ulong)count;
        var sw = Stopwatch.StartNew();

        while (GetCompositeFrameIndex(_host.GetTelemetry()) < targetFrame)
        {
            if (sw.ElapsedMilliseconds >= timeoutMs)
            {
                throw new RpcMethodException(-32001, $"Timed out after {timeoutMs}ms waiting for {count} frame(s).");
            }
            await Task.Delay(5, ct).ConfigureAwait(false);
        }

        ulong currentFrame = GetCompositeFrameIndex(_host.GetTelemetry());
        return new JsonObject
        {
            ["startFrame"] = startFrame,
            ["currentFrame"] = currentFrame,
            ["waitedFrames"] = currentFrame - startFrame,
        };
    }

    private JsonNode HandleStep(JsonElement? p)
    {
        float dt = GetOptionalFloat(p, "dt", 1f / 90f);
        int frames = Math.Clamp(GetOptionalInt(p, "frames", 1), 1, 10_000);
        KeyMoveState move = ParseKeyMoveState(p);
        GamepadState? gamepad = ParseOptionalGamepadState(p);

        MonocleSnapshot lastSnap = default;
        for (int i = 0; i < frames; i++)
        {
            lastSnap = _host.ExecuteOnState(ctrl => ctrl.Step(dt, move, gamepad));
            Interlocked.Increment(ref _stepFrameCount);
            _host.OnFrameStepped(lastSnap, dt);
        }

        MonocleTelemetrySnapshot telemetry = _host.GetTelemetry();
        ulong frameIndex = GetCompositeFrameIndex(telemetry);
        return new JsonObject
        {
            ["steps"] = frames,
            ["frameIndex"] = frameIndex,
            ["state"] = SerializeState(lastSnap, telemetry, frameIndex, _host.VrPathregOverride),
        };
    }

    private JsonNode HandleSetMode(JsonElement? p)
    {
        string? modeRaw = TryGetOptionalString(p, "mode");
        string? runModeRaw = TryGetOptionalString(p, "runMode");
        if (string.IsNullOrWhiteSpace(modeRaw) && string.IsNullOrWhiteSpace(runModeRaw))
        {
            throw new RpcMethodException(-32602, "Missing required string parameter 'mode' (or 'runMode').");
        }

        InteractionMode? mode = null;
        if (!string.IsNullOrWhiteSpace(modeRaw))
        {
            if (!TryParseMode(modeRaw, out InteractionMode parsed))
            {
                throw new RpcMethodException(-32602, $"Unknown interaction mode: '{modeRaw}'. Expected fps, roam, or pointer.");
            }
            mode = parsed;
        }

        MonocleRunMode? runMode = null;
        if (!string.IsNullOrWhiteSpace(runModeRaw))
        {
            if (!TryParseRunMode(runModeRaw, out MonocleRunMode parsedRun))
            {
                throw new RpcMethodException(-32602, $"Unknown runMode: '{runModeRaw}'. Expected test or experience.");
            }
            runMode = parsedRun;
        }

        HandSide? hand = TryGetOptionalHand(p, "activeHand") ?? TryGetOptionalHand(p, "hand");
        MonocleSnapshot snap = _host.ExecuteOnState(ctrl =>
        {
            if (runMode.HasValue)
            {
                ctrl.SetRunMode(runMode.Value);
            }
            if (mode.HasValue)
            {
                ctrl.SetMode(mode.Value);
            }
            if (hand.HasValue)
            {
                ctrl.SetActiveHand(hand.Value);
            }
            return ctrl.GetSnapshot();
        });

        return new JsonObject
        {
            ["mode"] = FormatMode(snap.Mode),
            ["runMode"] = FormatRunMode(snap.RunMode),
            ["activeHand"] = FormatHand(snap.ActiveHand),
        };
    }

    private JsonNode HandleSetHmdPose(JsonElement? p)
    {
        Vector3 position = ParseVector3Param(p, "position", requireIfFlatMissing: true);
        float yaw = GetOptionalFloat(p, "yawDegrees", 0f);
        float pitch = GetOptionalFloat(p, "pitchDegrees", 0f);
        float roll = GetOptionalFloat(p, "rollDegrees", 0f);

        MonocleSnapshot snap = _host.ExecuteOnState(ctrl =>
        {
            ctrl.SetHmdPose(position, yaw, pitch, roll);
            return ctrl.GetSnapshot();
        });

        return new JsonObject
        {
            ["hmdPose"] = SerializePose(snap.HmdPose),
            ["yawDegrees"] = snap.YawDegrees,
            ["pitchDegrees"] = snap.PitchDegrees,
        };
    }

    private JsonNode HandleSetHandPose(JsonElement? p)
    {
        HandSide hand = ParseRequiredHand(p, "hand");
        bool clear = GetOptionalBool(p, "clear", false);

        MonocleSnapshot snap;
        if (clear)
        {
            snap = _host.ExecuteOnState(ctrl =>
            {
                ctrl.SetHandPoseOverride(hand, null);
                return ctrl.GetSnapshot();
            });
        }
        else
        {
            Vector3 position = ParseVector3Param(p, "position", requireIfFlatMissing: true);
            Quaternion rotation = ParseQuaternionParam(p, "rotation", Quaternion.Identity);
            bool connected = GetOptionalBool(p, "connected", true);
            var pose = new Pose(position, Quaternion.Normalize(rotation), connected);

            snap = _host.ExecuteOnState(ctrl =>
            {
                ctrl.SetHandPoseOverride(hand, pose);
                return ctrl.GetSnapshot();
            });
        }

        Pose rootPose = hand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
        Pose tipPose = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(rootPose, hand);
        return new JsonObject
        {
            ["hand"] = FormatHand(hand),
            ["pose"] = SerializePose(rootPose),
            ["tipPose"] = SerializePose(tipPose),
        };
    }

    private JsonNode HandleAimUv(JsonElement? p)
    {
        float u = GetRequiredFloat(p, "u");
        float v = GetRequiredFloat(p, "v");
        float? focus = TryGetOptionalFloat(p, "focusDistanceMeters");
        HandSide? hand = TryGetOptionalHand(p, "hand");

        MonocleSnapshot snap = _host.ExecuteOnState(ctrl =>
        {
            ctrl.SetMode(InteractionMode.Pointer);
            if (hand.HasValue)
            {
                ctrl.SetActiveHand(hand.Value);
            }
            ctrl.SetPointerNormalized(u, v);
            if (focus.HasValue)
            {
                ctrl.SetFocusDistance(focus.Value);
            }
            return ctrl.GetSnapshot();
        });

        HandSide effectiveHand = snap.ActiveHand;
        Pose rootPose = effectiveHand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
        Pose tipPose = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(rootPose, effectiveHand);

        return new JsonObject
        {
            ["hand"] = FormatHand(effectiveHand),
            ["cursorU"] = snap.CursorU,
            ["cursorV"] = snap.CursorV,
            ["focusDistanceMeters"] = float.IsFinite(snap.FocusDistanceMeters) ? snap.FocusDistanceMeters : 0f,
            ["rootPose"] = SerializePose(rootPose),
            ["tipPose"] = SerializePose(tipPose),
        };
    }

    private JsonNode HandleAimWorld(JsonElement? p)
    {
        Vector3 target = ParseVector3Param(p, "target", requireIfFlatMissing: true);
        HandSide? requestedHand = TryGetOptionalHand(p, "hand");

        HandSide effectiveHand = HandSide.Right;
        Pose solvedRoot = default;
        MonocleSnapshot snap = _host.ExecuteOnState(ctrl =>
        {
            effectiveHand = requestedHand ?? ctrl.ActiveHand;
            solvedRoot = ctrl.AimWorldPoint(target, effectiveHand);
            return ctrl.GetSnapshot();
        });

        Pose tipPose = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(solvedRoot, effectiveHand);
        float projT = Vector3.Dot(target - tipPose.Position, tipPose.Forward);
        Vector3 closest = tipPose.Position + tipPose.Forward * projT;
        float rayError = Vector3.Distance(closest, target);

        return new JsonObject
        {
            ["hand"] = FormatHand(effectiveHand),
            ["target"] = SerializeVector3(target),
            ["rootPose"] = SerializePose(solvedRoot),
            ["tipPose"] = SerializePose(tipPose),
            ["rayErrorMeters"] = rayError,
            ["cursorU"] = snap.CursorU,
            ["cursorV"] = snap.CursorV,
        };
    }

    private JsonNode HandleSetInput(JsonElement? p)
    {
        HandSide hand = ParseRequiredHand(p, "hand");
        bool resetFirst = GetOptionalBool(p, "reset", false);

        MonocleSnapshot snap = _host.ExecuteOnState(ctrl =>
        {
            ControllerInputState baseState = resetFirst
                ? ControllerInputState.Empty
                : (hand == HandSide.Left ? ctrl.GetSnapshot().LeftInput : ctrl.GetSnapshot().RightInput);

            float? triggerParam = TryGetOptionalFloat(p, "trigger");
            float? gripParam = TryGetOptionalFloat(p, "grip");
            float trigger = triggerParam ?? baseState.Trigger;
            float grip = gripParam ?? baseState.Grip;
            float jx = TryGetOptionalFloat(p, "joystickX") ?? baseState.JoystickX;
            float jy = TryGetOptionalFloat(p, "joystickY") ?? baseState.JoystickY;

            bool systemClick = TryGetOptionalBool(p, "systemClick") ?? baseState.SystemClick;
            bool menuClick = TryGetOptionalBool(p, "menuClick") ?? baseState.MenuClick;
            bool primaryClick = TryGetOptionalBool(p, "primaryClick") ?? baseState.PrimaryClick;
            bool secondaryClick = TryGetOptionalBool(p, "secondaryClick") ?? baseState.SecondaryClick;
            bool joystickClick = TryGetOptionalBool(p, "joystickClick") ?? baseState.JoystickClick;
            bool triggerClick = TryGetOptionalBool(p, "triggerClick") ?? (triggerParam.HasValue ? trigger >= 0.9f : baseState.TriggerClick);
            bool gripClick = TryGetOptionalBool(p, "gripClick") ?? (gripParam.HasValue ? grip >= 0.9f : baseState.GripClick);
            bool thumbRestTouch = TryGetOptionalBool(p, "thumbRestTouch") ?? baseState.ThumbRestTouch;
            bool triggerTouch = TryGetOptionalBool(p, "triggerTouch") ?? (triggerParam.HasValue ? trigger > 0.05f : baseState.TriggerTouch);
            bool gripTouch = TryGetOptionalBool(p, "gripTouch") ?? (gripParam.HasValue ? grip > 0.05f : baseState.GripTouch);
            bool primaryTouch = TryGetOptionalBool(p, "primaryTouch") ?? (primaryClick || baseState.PrimaryTouch);
            bool secondaryTouch = TryGetOptionalBool(p, "secondaryTouch") ?? (secondaryClick || baseState.SecondaryTouch);
            bool joystickTouch = TryGetOptionalBool(p, "joystickTouch") ?? (joystickClick || MathF.Abs(jx) > 0.05f || MathF.Abs(jy) > 0.05f || baseState.JoystickTouch);

            FingerCurls fingerCurls = baseState.FingerCurls;
            if (p.HasValue && p.Value.TryGetProperty("fingerCurls", out JsonElement curlsElem))
            {
                if (curlsElem.ValueKind == JsonValueKind.Null)
                {
                    fingerCurls = FingerCurls.Automatic;
                }
                else if (curlsElem.ValueKind == JsonValueKind.Array && curlsElem.GetArrayLength() == 5)
                {
                    fingerCurls = new FingerCurls(
                        Thumb: Math.Clamp(curlsElem[0].GetSingle(), 0f, 1f),
                        Index: Math.Clamp(curlsElem[1].GetSingle(), 0f, 1f),
                        Middle: Math.Clamp(curlsElem[2].GetSingle(), 0f, 1f),
                        Ring: Math.Clamp(curlsElem[3].GetSingle(), 0f, 1f),
                        Pinky: Math.Clamp(curlsElem[4].GetSingle(), 0f, 1f),
                        Explicit: true);
                }
                else
                {
                    throw new RpcMethodException(-32602, "fingerCurls must be null or a 5-element float array [thumb, index, middle, ring, pinky].");
                }
            }

            ctrl.SetHandInput(hand, new ControllerInputState(
                Trigger: trigger,
                Grip: grip,
                JoystickX: jx,
                JoystickY: jy,
                SystemClick: systemClick,
                MenuClick: menuClick,
                PrimaryClick: primaryClick,
                SecondaryClick: secondaryClick,
                JoystickClick: joystickClick,
                TriggerClick: triggerClick,
                GripClick: gripClick,
                ThumbRestTouch: thumbRestTouch,
                TriggerTouch: triggerTouch,
                GripTouch: gripTouch,
                PrimaryTouch: primaryTouch,
                SecondaryTouch: secondaryTouch,
                JoystickTouch: joystickTouch,
                FingerCurls: fingerCurls));

            return ctrl.GetSnapshot();
        });

        ControllerInputState updated = hand == HandSide.Left ? snap.LeftInput : snap.RightInput;
        return new JsonObject
        {
            ["hand"] = FormatHand(hand),
            ["input"] = SerializeInput(updated),
        };
    }

    private async Task<JsonNode> HandleClickAsync(JsonElement? p, CancellationToken ct)
    {
        string buttonName = GetRequiredString(p, "button");
        ControllerButton button = ParseButton(buttonName);
        HandSide? handParam = TryGetOptionalHand(p, "hand");
        bool? pressed = TryGetOptionalBool(p, "pressed");

        HandSide effectiveHand = HandSide.Right;
        if (button == ControllerButton.System && !pressed.HasValue)
        {
            float duration = GetOptionalFloat(p, "durationSeconds", 0.12f);
            _host.ExecuteOnState(ctrl =>
            {
                effectiveHand = handParam ?? ctrl.ActiveHand;
                ctrl.TriggerSystemMenuPulse(duration, effectiveHand);
                return ctrl.GetSnapshot();
            });
            return new JsonObject
            {
                ["hand"] = FormatHand(effectiveHand),
                ["button"] = buttonName.ToLowerInvariant(),
                ["pressed"] = true,
                ["pulseDurationSeconds"] = duration,
            };
        }

        if (pressed.HasValue)
        {
            _host.ExecuteOnState(ctrl =>
            {
                effectiveHand = handParam ?? ctrl.ActiveHand;
                ctrl.SetHandButton(effectiveHand, button, pressed.Value);
                return ctrl.GetSnapshot();
            });
            return new JsonObject
            {
                ["hand"] = FormatHand(effectiveHand),
                ["button"] = buttonName.ToLowerInvariant(),
                ["pressed"] = pressed.Value,
            };
        }

        // Pulse click: press -> step duration -> release -> step 1 frame
        float holdDuration = Math.Clamp(GetOptionalFloat(p, "durationSeconds", 0.05f), 0.005f, 5f);
        float dt = Math.Clamp(GetOptionalFloat(p, "dt", 1f / 90f), 0.001f, 0.1f);
        bool realTime = GetOptionalBool(p, "realTime", false);
        int stepDelayMs = Math.Clamp(GetOptionalInt(p, "stepDelayMs", realTime ? Math.Max(1, (int)MathF.Round(dt * 1000f)) : 0), 0, 1000);
        int holdSteps = Math.Max(1, (int)MathF.Ceiling(holdDuration / dt));

        _host.ExecuteOnState(ctrl =>
        {
            effectiveHand = handParam ?? ctrl.ActiveHand;
            ctrl.SetHandButton(effectiveHand, button, true);
            return ctrl.GetSnapshot();
        });

        for (int i = 0; i < holdSteps; i++)
        {
            if (stepDelayMs > 0)
            {
                await Task.Delay(stepDelayMs, ct).ConfigureAwait(false);
            }
            MonocleSnapshot s = _host.ExecuteOnState(ctrl => ctrl.Step(dt, KeyMoveState.Empty));
            Interlocked.Increment(ref _stepFrameCount);
            _host.OnFrameStepped(s, dt);
        }

        _host.ExecuteOnState(ctrl =>
        {
            ctrl.SetHandButton(effectiveHand, button, false);
            return ctrl.Step(dt, KeyMoveState.Empty);
        });
        Interlocked.Increment(ref _stepFrameCount);

        return new JsonObject
        {
            ["hand"] = FormatHand(effectiveHand),
            ["button"] = buttonName.ToLowerInvariant(),
            ["pressed"] = false,
            ["steps"] = holdSteps + 1,
        };
    }

    private async Task<JsonNode> HandleDragAsync(JsonElement? p, CancellationToken ct)
    {
        float fromU = GetRequiredFloat(p, "fromU");
        float fromV = GetRequiredFloat(p, "fromV");
        float toU = GetRequiredFloat(p, "toU");
        float toV = GetRequiredFloat(p, "toV");
        int steps = Math.Clamp(GetOptionalInt(p, "steps", 10), 1, 1000);
        float dt = Math.Clamp(GetOptionalFloat(p, "dt", 1f / 90f), 0.001f, 0.1f);
        bool realTime = GetOptionalBool(p, "realTime", false);
        int stepDelayMs = Math.Clamp(GetOptionalInt(p, "stepDelayMs", realTime ? Math.Max(1, (int)MathF.Round(dt * 1000f)) : 0), 0, 1000);
        string buttonName = GetOptionalString(p, "button", "trigger");
        ControllerButton button = ParseButton(buttonName);
        HandSide? handParam = TryGetOptionalHand(p, "hand");

        HandSide effectiveHand = HandSide.Right;
        _host.ExecuteOnState(ctrl =>
        {
            ctrl.SetMode(InteractionMode.Pointer);
            if (handParam.HasValue) ctrl.SetActiveHand(handParam.Value);
            effectiveHand = ctrl.ActiveHand;
            ctrl.SetPointerNormalized(fromU, fromV);
            ctrl.SetHandButton(effectiveHand, button, true);
            return ctrl.GetSnapshot();
        });

        for (int i = 1; i <= steps; i++)
        {
            if (stepDelayMs > 0)
            {
                await Task.Delay(stepDelayMs, ct).ConfigureAwait(false);
            }
            float t = (float)i / steps;
            float u = fromU + (toU - fromU) * t;
            float v = fromV + (toV - fromV) * t;
            MonocleSnapshot snap = _host.ExecuteOnState(ctrl =>
            {
                ctrl.SetPointerNormalized(u, v);
                return ctrl.Step(dt, KeyMoveState.Empty);
            });
            Interlocked.Increment(ref _stepFrameCount);
            _host.OnFrameStepped(snap, dt);
        }

        if (stepDelayMs > 0)
        {
            await Task.Delay(stepDelayMs, ct).ConfigureAwait(false);
        }

        MonocleSnapshot endSnap = _host.ExecuteOnState(ctrl =>
        {
            ctrl.SetHandButton(effectiveHand, button, false);
            return ctrl.Step(dt, KeyMoveState.Empty);
        });
        Interlocked.Increment(ref _stepFrameCount);
        _host.OnFrameStepped(endSnap, dt);

        return new JsonObject
        {
            ["hand"] = FormatHand(effectiveHand),
            ["steps"] = steps + 1,
            ["endU"] = endSnap.CursorU,
            ["endV"] = endSnap.CursorV,
        };
    }

    private JsonNode HandleScroll(JsonElement? p)
    {
        float notches = GetRequiredFloat(p, "notches");
        bool ctrlHeld = GetOptionalBool(p, "ctrlHeld", false);
        HandSide? hand = TryGetOptionalHand(p, "hand");

        MonocleSnapshot snap = _host.ExecuteOnState(ctrl =>
        {
            ctrl.ApplyMouseWheel(notches, ctrlHeld, hand);
            return ctrl.GetSnapshot();
        });

        HandSide targetHand = hand ?? snap.ActiveHand;
        ControllerInputState input = targetHand == HandSide.Left ? snap.LeftInput : snap.RightInput;
        return new JsonObject
        {
            ["hand"] = FormatHand(targetHand),
            ["focusDistanceMeters"] = float.IsFinite(snap.FocusDistanceMeters) ? snap.FocusDistanceMeters : 0f,
            ["joystickY"] = input.JoystickY,
        };
    }

    private JsonNode HandleGetHaptics(JsonElement? p)
    {
        ulong afterSeq = GetOptionalUInt64(p, "afterSequence", 0UL);
        IReadOnlyList<HapticVibrationEvent> events = _host.GetHaptics(afterSeq, out ulong latestSeq);

        var array = new JsonArray();
        foreach (HapticVibrationEvent ev in events)
        {
            array.Add(SerializeHapticEvent(ev));
        }

        return new JsonObject
        {
            ["latestSequence"] = latestSeq,
            ["events"] = array,
        };
    }

    private async Task<JsonNode> HandleWaitHapticAsync(JsonElement? p, CancellationToken ct)
    {
        ulong afterSeq = GetOptionalUInt64(p, "afterSequence", 0UL);
        HandSide? filterHand = TryGetOptionalHand(p, "hand");
        float minAmplitude = GetOptionalFloat(p, "minAmplitude", 0f);
        int timeoutMs = Math.Clamp(GetOptionalInt(p, "timeoutMs", 3000), 10, 60_000);

        ulong cursor = afterSeq;
        var sw = Stopwatch.StartNew();

        while (true)
        {
            IReadOnlyList<HapticVibrationEvent> events = _host.GetHaptics(cursor, out ulong latestSeq);
            foreach (HapticVibrationEvent ev in events)
            {
                if ((!filterHand.HasValue || ev.Hand == filterHand.Value) && ev.Amplitude >= minAmplitude)
                {
                    return new JsonObject
                    {
                        ["latestSequence"] = latestSeq,
                        ["event"] = SerializeHapticEvent(ev),
                    };
                }
            }
            cursor = latestSeq;

            if (sw.ElapsedMilliseconds >= timeoutMs)
            {
                throw new RpcMethodException(-32002, $"Timed out after {timeoutMs}ms waiting for haptic event.");
            }
            await Task.Delay(5, ct).ConfigureAwait(false);
        }
    }

    private async Task<JsonNode> HandleCapturePngAsync(JsonElement? p, CancellationToken ct)
    {
        string? outputPath = TryGetOptionalString(p, "outputPath");
        bool includeBase64 = GetOptionalBool(p, "includeBase64", string.IsNullOrWhiteSpace(outputPath));

        byte[] pngBytes = await _host.CapturePngAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            string fullPath = Path.GetFullPath(outputPath);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            await File.WriteAllBytesAsync(fullPath, pngBytes, ct).ConfigureAwait(false);
            outputPath = fullPath;
        }

        var result = new JsonObject
        {
            ["byteLength"] = pngBytes.Length,
            ["outputPath"] = outputPath,
        };
        if (includeBase64)
        {
            result["pngBase64"] = Convert.ToBase64String(pngBytes);
        }
        return result;
    }

    private async Task<JsonNode> HandleCaptureBurstAsync(JsonElement? p, CancellationToken ct)
    {
        int frameCount = Math.Clamp(GetOptionalInt(p, "frameCount", 10), 1, 300);
        int intervalFrames = Math.Clamp(GetOptionalInt(p, "intervalFrames", 1), 1, 60);
        PixelRect? roi = ParseOptionalPixelRect(p, "roi");
        bool savePngs = GetOptionalBool(p, "savePngs", false);
        string? outputDir = TryGetOptionalString(p, "outputDir");
        double? spikeThreshold = TryGetOptionalDouble(p, "spikeThreshold");

        CaptureBurstResult burst = await _host.CaptureBurstAsync(
            frameCount,
            intervalFrames,
            roi,
            savePngs,
            outputDir,
            spikeThreshold,
            ct).ConfigureAwait(false);

        return SerializeCaptureBurst(burst);
    }

    private async Task<JsonNode> HandlePlayTrajectoryAsync(JsonElement? p, CancellationToken ct)
    {
        if (!p.HasValue || p.Value.ValueKind != JsonValueKind.Object ||
            !p.Value.TryGetProperty("keyframes", out JsonElement kfArray) ||
            kfArray.ValueKind != JsonValueKind.Array ||
            kfArray.GetArrayLength() == 0)
        {
            throw new RpcMethodException(-32602, "monocle.playTrajectory requires a non-empty 'keyframes' array.");
        }

        var keyframes = new List<TrajectoryKeyframe>(kfArray.GetArrayLength());
        foreach (JsonElement item in kfArray.EnumerateArray())
        {
            keyframes.Add(ParseTrajectoryKeyframe(item));
        }

        try
        {
            TrajectoryPlayer.ValidateMonotonic(keyframes);
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
        {
            throw new RpcMethodException(-32602, ex.Message);
        }

        float fps = Math.Clamp(GetOptionalFloat(p, "fps", 90f), 1f, 360f);
        bool realTime = GetOptionalBool(p, "realTime", false);
        bool captureBurst = GetOptionalBool(p, "captureBurst", false);
        PixelRect? roi = ParseOptionalPixelRect(p, "roi");
        bool savePngs = GetOptionalBool(p, "savePngs", false);
        string? outputDir = TryGetOptionalString(p, "outputDir");
        double? spikeThreshold = TryGetOptionalDouble(p, "spikeThreshold");

        IReadOnlyList<double> sampleTimes = TrajectoryPlayer.BuildSampleTimes(keyframes, fps);
        float dt = 1f / fps;
        int stepDelayMs = realTime ? Math.Max(1, (int)MathF.Round(dt * 1000f)) : 0;

        List<CapturedFrameData>? capturedFrames = captureBurst ? new List<CapturedFrameData>(sampleTimes.Count) : null;
        List<string?>? savedPngPaths = (captureBurst && savePngs) ? new List<string?>(sampleTimes.Count) : null;
        string? resolvedDir = null;
        if (captureBurst && savePngs)
        {
            resolvedDir = string.IsNullOrWhiteSpace(outputDir)
                ? Path.Combine(Path.GetTempPath(), $"monocle-traj-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..36])
                : Path.GetFullPath(outputDir);
            Directory.CreateDirectory(resolvedDir);
        }

        MonocleSnapshot lastSnap = default;
        for (int i = 0; i < sampleTimes.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            TrajectorySample sample = TrajectoryPlayer.EvaluateAt(keyframes, sampleTimes[i]);
            float stepDt = i == 0 ? dt : Math.Clamp((float)(sampleTimes[i] - sampleTimes[i - 1]), 1e-4f, 0.25f);

            lastSnap = _host.ExecuteOnState(ctrl =>
            {
                if (sample.HmdPose.HasValue)
                {
                    TrajectoryHmdKeyframe hmd = sample.HmdPose.Value;
                    if (hmd.Rotation.HasValue)
                    {
                        ctrl.SetHmdPose(hmd.Position, hmd.Rotation.Value);
                    }
                    else
                    {
                        ctrl.SetHmdPose(hmd.Position, hmd.YawDegrees, hmd.PitchDegrees, hmd.RollDegrees);
                    }
                }
                if (sample.LeftHandPose.HasValue)
                {
                    ctrl.SetHandPoseOverride(HandSide.Left, sample.LeftHandPose.Value);
                }
                if (sample.RightHandPose.HasValue)
                {
                    ctrl.SetHandPoseOverride(HandSide.Right, sample.RightHandPose.Value);
                }
                if (sample.AimWorld.HasValue)
                {
                    ctrl.AimWorldPoint(sample.AimWorld.Value, sample.AimHand);
                }
                if (sample.LeftInput.HasValue)
                {
                    ctrl.SetHandInput(HandSide.Left, sample.LeftInput.Value);
                }
                if (sample.RightInput.HasValue)
                {
                    ctrl.SetHandInput(HandSide.Right, sample.RightInput.Value);
                }

                return ctrl.Step(stepDt, KeyMoveState.Empty);
            });

            Interlocked.Increment(ref _stepFrameCount);
            _host.OnFrameStepped(lastSnap, stepDt);

            if (captureBurst && capturedFrames is not null)
            {
                CapturedFrameData raw = await _host.CaptureRawFrameAsync(ct).ConfigureAwait(false);
                CapturedFrameData enriched = CaptureBurstHelper.EnrichWithPoses(raw, in lastSnap);
                capturedFrames.Add(enriched);

                if (savePngs && savedPngPaths is not null && resolvedDir is not null)
                {
                    byte[]? pngBytes = enriched.PngBytes;
                    if (pngBytes is null)
                    {
                        pngBytes = await _host.CapturePngAsync(ct).ConfigureAwait(false);
                    }
                    string filePath = Path.Combine(resolvedDir, $"traj-{i:D4}.png");
                    await File.WriteAllBytesAsync(filePath, pngBytes, ct).ConfigureAwait(false);
                    savedPngPaths.Add(filePath);
                }
            }

            if (stepDelayMs > 0 && i + 1 < sampleTimes.Count)
            {
                await Task.Delay(stepDelayMs, ct).ConfigureAwait(false);
            }
        }

        MonocleTelemetrySnapshot telemetry = _host.GetTelemetry();
        double duration = keyframes[^1].TimeSeconds - keyframes[0].TimeSeconds;
        var result = new JsonObject
        {
            ["framesExecuted"] = sampleTimes.Count,
            ["durationSeconds"] = duration,
            ["fps"] = fps,
            ["state"] = SerializeState(lastSnap, telemetry, GetCompositeFrameIndex(telemetry), _host.VrPathregOverride),
        };

        if (captureBurst && capturedFrames is not null)
        {
            CaptureBurstResult burst = CaptureBurstAnalyzer.Analyze(
                capturedFrames,
                roi,
                spikeMadThreshold: spikeThreshold,
                savedPngPaths: savedPngPaths);
            result["burst"] = SerializeCaptureBurst(burst);
        }

        return result;
    }

    private JsonNode HandleGetSceneInputState(JsonElement? p)
    {
        bool reset = GetOptionalBool(p, "reset", false);
        SceneInputProbeSnapshot snap = _host.GetSceneInputState(reset);
        return SerializeSceneInputState(snap);
    }

    private JsonNode HandleRecordStart(JsonElement? p)
    {
        string? path = TryGetOptionalString(p, "path");
        lock (_recordLock)
        {
            _recordedLines.Clear();
            _recordOutputPath = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
            _isRecording = true;
        }

        return new JsonObject
        {
            ["recording"] = true,
            ["path"] = _recordOutputPath,
        };
    }

    private JsonNode HandleRecordStop(JsonElement? p)
    {
        string? overridePath = TryGetOptionalString(p, "path");
        string? finalPath;
        string jsonl;
        int eventCount;

        lock (_recordLock)
        {
            _isRecording = false;
            finalPath = !string.IsNullOrWhiteSpace(overridePath) ? Path.GetFullPath(overridePath) : _recordOutputPath;
            eventCount = _recordedLines.Count;
            jsonl = eventCount == 0 ? string.Empty : string.Join("\n", _recordedLines) + "\n";
        }

        if (!string.IsNullOrWhiteSpace(finalPath))
        {
            string? dir = Path.GetDirectoryName(finalPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(finalPath, jsonl, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        return new JsonObject
        {
            ["recording"] = false,
            ["eventCount"] = eventCount,
            ["path"] = finalPath,
            ["jsonl"] = jsonl,
        };
    }

    private async Task<JsonNode> HandleReplayAsync(JsonElement? p, CancellationToken ct)
    {
        string? path = TryGetOptionalString(p, "path");
        string? jsonl = TryGetOptionalString(p, "jsonl");
        bool resetFirst = GetOptionalBool(p, "resetFirst", true);

        if (string.IsNullOrWhiteSpace(jsonl))
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new RpcMethodException(-32602, "monocle.replay requires either 'path' or 'jsonl'.");
            }
            if (!File.Exists(path))
            {
                throw new RpcMethodException(-32602, $"Trace file not found: {path}");
            }
            jsonl = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }

        if (resetFirst)
        {
            _host.ExecuteOnState(static ctrl =>
            {
                ctrl.Reset();
                return ctrl.GetSnapshot();
            });
        }

        int replayedCount = 0;
        bool prevReplaying = _isReplaying;
        _isReplaying = true;
        try
        {
            foreach (string rawLine in jsonl.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = rawLine.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    continue;
                }

                using JsonDocument lineDoc = JsonDocument.Parse(trimmed);
                JsonElement root = lineDoc.RootElement;
                if (!root.TryGetProperty("method", out JsonElement mElem) || mElem.ValueKind != JsonValueKind.String)
                {
                    throw new RpcMethodException(-32602, $"Malformed .mtrace.jsonl entry at index {replayedCount}: missing 'method'.");
                }

                string m = mElem.GetString()!;
                JsonElement? entryParams = root.TryGetProperty("params", out JsonElement ep) ? ep : null;
                await DispatchMethodAsync(m, entryParams, recordToTrace: false, ct).ConfigureAwait(false);
                replayedCount++;
            }
        }
        finally
        {
            _isReplaying = prevReplaying;
        }

        MonocleSnapshot finalSnap = _host.ExecuteOnState(static ctrl => ctrl.GetSnapshot());
        MonocleTelemetrySnapshot telemetry = _host.GetTelemetry();
        return new JsonObject
        {
            ["replayedCount"] = replayedCount,
            ["state"] = SerializeState(finalSnap, telemetry, GetCompositeFrameIndex(telemetry), _host.VrPathregOverride),
        };
    }

    private JsonNode HandleSetPerfProfile(JsonElement? p)
    {
        bool reset = GetOptionalBool(p, "reset", false);
        PerfSimulationProfile current = reset ? PerfSimulationProfile.Inactive : _host.GetPerfProfile();

        double gpuMs = TryGetOptionalDouble(p, "sceneGpuLoadMs") ?? current.SceneGpuLoadMs;
        int vramMb = TryGetOptionalInt(p, "vramReservationMb") ?? current.VramReservationMb;
        int cpuThreads = TryGetOptionalInt(p, "cpuContentionThreads") ?? current.CpuContentionThreads;
        double cpuDuty = TryGetOptionalDouble(p, "cpuContentionDuty") ?? current.CpuContentionDuty;
        int dropEveryN = TryGetOptionalInt(p, "frameDropEveryN") ?? current.FrameDropEveryN;
        double extraDelayMs = TryGetOptionalDouble(p, "extraFrameDelayMs") ?? current.ExtraFrameDelayMs;

        var requested = new PerfSimulationProfile(
            SceneGpuLoadMs: gpuMs,
            VramReservationMb: vramMb,
            CpuContentionThreads: cpuThreads,
            CpuContentionDuty: cpuDuty,
            FrameDropEveryN: dropEveryN,
            ExtraFrameDelayMs: extraDelayMs).Normalize();

        PerfSimulationProfile applied = _host.SetPerfProfile(requested);
        return SerializePerfProfile(applied);
    }

    private JsonNode HandleGetPerfTelemetry(JsonElement? p)
    {
        bool reset = GetOptionalBool(p, "reset", false);
        PerfTelemetrySnapshot snap = _host.GetPerfTelemetry(reset);
        return SerializePerfTelemetry(snap);
    }

    private JsonNode HandleReset()
    {
        _host.SetPerfProfile(PerfSimulationProfile.Inactive);
        MonocleSnapshot snap = _host.ExecuteOnState(static ctrl =>
        {
            ctrl.Reset();
            return ctrl.GetSnapshot();
        });
        MonocleTelemetrySnapshot telemetry = _host.GetTelemetry();
        return new JsonObject
        {
            ["ok"] = true,
            ["state"] = SerializeState(
                snap,
                telemetry,
                GetCompositeFrameIndex(telemetry),
                _host.VrPathregOverride,
                _host.DisplayConfig,
                perfProfileActive: false),
        };
    }

    private JsonNode HandleShutdown()
    {
        _host.RequestShutdown();
        return new JsonObject { ["ok"] = true };
    }

    private void RecordEventIfActive(string method, JsonElement? paramsElem)
    {
        if (_isReplaying) return;
        lock (_recordLock)
        {
            if (!_isRecording) return;
            var entry = new JsonObject
            {
                ["index"] = _recordedLines.Count,
                ["method"] = method,
                ["params"] = paramsElem.HasValue ? JsonNode.Parse(paramsElem.Value.GetRawText()) : new JsonObject(),
            };
            _recordedLines.Add(entry.ToJsonString());
        }
    }

    private ulong GetCompositeFrameIndex(MonocleTelemetrySnapshot telemetry) =>
        telemetry.PresentFrameCount + (ulong)Interlocked.Read(ref _stepFrameCount);

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 16384,
                    outBufferSize: 16384);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                NamedPipeServerStream clientPipe = server;
                server = null;
                _ = Task.Run(async () =>
                {
                    await using (clientPipe)
                    {
                        await ServeStreamAsync(clientPipe, ct).ConfigureAwait(false);
                    }
                }, ct);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (IOException ex)
            {
                server?.Dispose();
                Trace.TraceWarning($"MonocleAutomationServer pipe accept I/O error: {ex.Message}");
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
    }

    private static string BuildSuccessResponse(JsonNode? idNode, JsonNode result)
    {
        var resp = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode?.DeepClone(),
            ["result"] = result,
        };
        return resp.ToJsonString();
    }

    private static string BuildErrorResponse(JsonNode? idNode, int code, string message, string? data = null)
    {
        var err = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        };
        if (!string.IsNullOrEmpty(data))
        {
            err["data"] = data;
        }

        var resp = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode?.DeepClone(),
            ["error"] = err,
        };
        return resp.ToJsonString();
    }

    private static JsonObject SerializeState(
        MonocleSnapshot snap,
        MonocleTelemetrySnapshot telemetry,
        ulong frameIndex,
        string? vrPathregOverride = null,
        DisplayConfig? displayConfig = null,
        bool perfProfileActive = false)
    {
        Pose leftTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(snap.LeftHandPose, HandSide.Left);
        Pose rightTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(snap.RightHandPose, HandSide.Right);
        DisplayConfig dc = displayConfig ?? DisplayConfig.DefaultWidescreen;
        int effWidth = telemetry.EyeWidth > 0 ? telemetry.EyeWidth : dc.RenderWidth;
        int effHeight = telemetry.EyeHeight > 0 ? telemetry.EyeHeight : dc.RenderHeight;
        float effHz = telemetry.RefreshRateHz > 1f ? telemetry.RefreshRateHz : dc.RefreshRateHz;

        return new JsonObject
        {
            ["mode"] = FormatMode(snap.Mode),
            ["runMode"] = FormatRunMode(snap.RunMode),
            ["activeHand"] = FormatHand(snap.ActiveHand),
            ["displayWidth"] = effWidth,
            ["displayHeight"] = effHeight,
            ["displayHz"] = effHz,
            ["perfProfileActive"] = perfProfileActive,
            ["isCursorCaptured"] = snap.IsCursorCaptured,
            ["shouldHideSystemCursor"] = snap.ShouldHideSystemCursor,
            ["yawDegrees"] = snap.YawDegrees,
            ["pitchDegrees"] = snap.PitchDegrees,
            ["cursorU"] = snap.CursorU,
            ["cursorV"] = snap.CursorV,
            ["focusDistanceMeters"] = float.IsFinite(snap.FocusDistanceMeters) ? snap.FocusDistanceMeters : 0f,
            ["systemPulseRemainingSeconds"] = snap.SystemPulseRemainingSeconds,
            ["isAimModeActive"] = snap.IsAimModeActive,
            ["isAimModeToggled"] = snap.IsAimModeToggled,
            ["aimModeBlend"] = snap.AimModeBlend,
            ["isMouseStickHeld"] = snap.IsMouseStickHeld,
            ["isWristRotateHeld"] = snap.IsWristRotateHeld,
            ["showControllerOverlay"] = snap.ShowControllerOverlay,
            ["windowFocused"] = snap.WindowFocused,
            ["frameIndex"] = frameIndex,
            ["vrPathregOverride"] = vrPathregOverride,
            ["hmdPose"] = SerializePose(snap.HmdPose),
            ["leftHandPose"] = SerializePose(snap.LeftHandPose),
            ["rightHandPose"] = SerializePose(snap.RightHandPose),
            ["leftTipPose"] = SerializePose(leftTip),
            ["rightTipPose"] = SerializePose(rightTip),
            ["leftInput"] = SerializeInput(snap.LeftInput),
            ["rightInput"] = SerializeInput(snap.RightInput),
            ["telemetry"] = new JsonObject
            {
                ["presentFrameCount"] = telemetry.PresentFrameCount,
                ["vsyncFrameCount"] = telemetry.VsyncFrameCount,
                ["sharedTextureHandle"] = telemetry.SharedTextureHandle,
                ["textureWidth"] = telemetry.TextureWidth,
                ["textureHeight"] = telemetry.TextureHeight,
                ["eyeWidth"] = telemetry.EyeWidth,
                ["eyeHeight"] = telemetry.EyeHeight,
                ["refreshRateHz"] = telemetry.RefreshRateHz,
                ["horizontalFovDegrees"] = telemetry.HorizontalFovDegrees,
                ["driverActive"] = telemetry.IsDriverActive,
                ["hapticWriteIndex"] = telemetry.HapticWriteIndex,
            },
        };
    }

    private static JsonObject SerializePose(Pose pose) => new()
    {
        ["position"] = SerializeVector3(pose.Position),
        ["rotation"] = new JsonArray(pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W),
        ["linearVelocity"] = SerializeVector3(pose.LinearVelocity),
        ["angularVelocity"] = SerializeVector3(pose.AngularVelocity),
        ["connected"] = pose.Connected,
    };

    private static JsonArray SerializeVector3(Vector3 v) => new(v.X, v.Y, v.Z);

    private static JsonObject SerializeInput(ControllerInputState input) => new()
    {
        ["trigger"] = input.Trigger,
        ["grip"] = input.Grip,
        ["joystickX"] = input.JoystickX,
        ["joystickY"] = input.JoystickY,
        ["systemClick"] = input.SystemClick,
        ["menuClick"] = input.MenuClick,
        ["primaryClick"] = input.PrimaryClick,
        ["secondaryClick"] = input.SecondaryClick,
        ["joystickClick"] = input.JoystickClick,
        ["triggerClick"] = input.TriggerClick,
        ["gripClick"] = input.GripClick,
        ["thumbRestTouch"] = input.ThumbRestTouch,
        ["triggerTouch"] = input.TriggerTouch,
        ["gripTouch"] = input.GripTouch,
        ["primaryTouch"] = input.PrimaryTouch,
        ["secondaryTouch"] = input.SecondaryTouch,
        ["joystickTouch"] = input.JoystickTouch,
        ["explicitFingerCurls"] = input.FingerCurls.Explicit,
        ["fingerCurls"] = new JsonArray(
            input.FingerCurls.Thumb,
            input.FingerCurls.Index,
            input.FingerCurls.Middle,
            input.FingerCurls.Ring,
            input.FingerCurls.Pinky),
    };

    private static JsonObject SerializeHapticEvent(HapticVibrationEvent ev) => new()
    {
        ["sequence"] = ev.Sequence,
        ["timestampUs"] = ev.TimestampUs,
        ["hand"] = FormatHand(ev.Hand),
        ["durationSeconds"] = ev.DurationSeconds,
        ["frequencyHz"] = ev.FrequencyHz,
        ["amplitude"] = ev.Amplitude,
    };

    private static JsonObject SerializeCaptureBurst(CaptureBurstResult burst)
    {
        var spikes = new JsonArray();
        foreach (int idx in burst.SpikeFrameIndices)
        {
            spikes.Add(idx);
        }

        var framesArr = new JsonArray();
        foreach (CaptureBurstFrameTelemetry f in burst.Frames)
        {
            var fObj = new JsonObject
            {
                ["frameIndex"] = f.FrameIndex,
                ["timestampUs"] = f.TimestampUs,
                ["meanLuma"] = f.MeanLuma,
                ["interFrameMad"] = f.InterFrameMad,
                ["isBlackFrame"] = f.IsBlackFrame,
                ["isSpikeFrame"] = f.IsSpikeFrame,
                ["roiBorderAlphaNonZeroCount"] = f.RoiBorderAlphaNonZeroCount,
                ["hmdPose"] = SerializePose(f.HmdPose),
                ["leftHandPose"] = SerializePose(f.LeftHandPose),
                ["rightHandPose"] = SerializePose(f.RightHandPose),
            };
            if (!string.IsNullOrEmpty(f.SavedPngPath))
            {
                fObj["savedPngPath"] = f.SavedPngPath;
            }
            framesArr.Add(fObj);
        }

        return new JsonObject
        {
            ["framesCaptured"] = burst.FramesCaptured,
            ["blackFrameCount"] = burst.BlackFrameCount,
            ["maxInterFrameMad"] = burst.MaxInterFrameMad,
            ["p95InterFrameMad"] = burst.P95InterFrameMad,
            ["spikeFrameIndices"] = spikes,
            ["roiBorderAlphaNonZeroCount"] = burst.RoiBorderAlphaNonZeroCount,
            ["frames"] = framesArr,
        };
    }

    private static JsonObject SerializeSceneInputState(SceneInputProbeSnapshot snap) => new()
    {
        ["isActive"] = snap.IsActive,
        ["sampleCount"] = snap.SampleCount,
        ["lastUpdateTimestampUs"] = snap.LastUpdateTimestampUs,
        ["left"] = new JsonObject
        {
            ["current"] = SerializeSceneHandSample(snap.LeftCurrent),
            ["delta"] = SerializeSceneHandDelta(snap.LeftDelta),
        },
        ["right"] = new JsonObject
        {
            ["current"] = SerializeSceneHandSample(snap.RightCurrent),
            ["delta"] = SerializeSceneHandDelta(snap.RightDelta),
        },
    };

    private static JsonObject SerializeSceneHandSample(SceneHandInputSample s) => new()
    {
        ["triggerPull"] = s.TriggerPull,
        ["triggerClick"] = s.TriggerClick,
        ["triggerTouch"] = s.TriggerTouch,
        ["gripPull"] = s.GripPull,
        ["gripClick"] = s.GripClick,
        ["gripTouch"] = s.GripTouch,
        ["joystickX"] = s.JoystickX,
        ["joystickY"] = s.JoystickY,
        ["joystickClick"] = s.JoystickClick,
        ["joystickTouch"] = s.JoystickTouch,
        ["primaryClick"] = s.PrimaryClick,
        ["primaryTouch"] = s.PrimaryTouch,
        ["secondaryClick"] = s.SecondaryClick,
        ["secondaryTouch"] = s.SecondaryTouch,
        ["menuClick"] = s.MenuClick,
        ["systemClick"] = s.SystemClick,
        ["thumbRestTouch"] = s.ThumbRestTouch,
        ["fingerCurls"] = new JsonArray(s.ThumbCurl, s.IndexCurl, s.MiddleCurl, s.RingCurl, s.PinkyCurl),
    };

    private static JsonObject SerializeSceneHandDelta(SceneHandDeltaSummary d) => new()
    {
        ["maxTriggerPullDelta"] = d.MaxTriggerPullDelta,
        ["maxGripPullDelta"] = d.MaxGripPullDelta,
        ["maxJoystickDelta"] = d.MaxJoystickDelta,
        ["maxFingerCurlDelta"] = d.MaxFingerCurlDelta,
        ["maxDelta"] = d.MaxDelta,
        ["booleanTransitions"] = d.BooleanTransitions,
        ["anyActivity"] = d.AnyActivity,
    };

    private static PixelRect? ParseOptionalPixelRect(JsonElement? p, string propName)
    {
        if (!p.HasValue || p.Value.ValueKind != JsonValueKind.Object ||
            !p.Value.TryGetProperty(propName, out JsonElement elem) ||
            elem.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (elem.ValueKind == JsonValueKind.Array && elem.GetArrayLength() == 4)
        {
            return new PixelRect(elem[0].GetInt32(), elem[1].GetInt32(), elem[2].GetInt32(), elem[3].GetInt32());
        }

        if (elem.ValueKind == JsonValueKind.Object)
        {
            return new PixelRect(
                GetOptionalInt(elem, "x", 0),
                GetOptionalInt(elem, "y", 0),
                GetOptionalInt(elem, "width", 0),
                GetOptionalInt(elem, "height", 0));
        }

        throw new RpcMethodException(-32602, $"Invalid '{propName}' ROI specification. Expected {{x, y, width, height}} or [x, y, width, height].");
    }

    private static TrajectoryKeyframe ParseTrajectoryKeyframe(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new RpcMethodException(-32602, "Each trajectory keyframe must be a JSON object.");
        }

        double timeSec = TryGetOptionalDouble(item, "timeSeconds")
            ?? TryGetOptionalDouble(item, "time")
            ?? TryGetOptionalDouble(item, "t")
            ?? throw new RpcMethodException(-32602, "Trajectory keyframe missing numeric 'timeSeconds' (or 'time'/'t').");

        TrajectoryHmdKeyframe? hmd = null;
        if (item.TryGetProperty("hmdPose", out JsonElement hmdElem) && hmdElem.ValueKind == JsonValueKind.Object)
        {
            Vector3 pos = ParseVector3Param(hmdElem, "position", requireIfFlatMissing: true);
            Quaternion? rot = hmdElem.TryGetProperty("rotation", out JsonElement rotArr) &&
                              rotArr.ValueKind == JsonValueKind.Array && rotArr.GetArrayLength() == 4
                ? new Quaternion(rotArr[0].GetSingle(), rotArr[1].GetSingle(), rotArr[2].GetSingle(), rotArr[3].GetSingle())
                : null;
            hmd = new TrajectoryHmdKeyframe(
                Position: pos,
                YawDegrees: GetOptionalFloat(hmdElem, "yawDegrees", 0f),
                PitchDegrees: GetOptionalFloat(hmdElem, "pitchDegrees", 0f),
                RollDegrees: GetOptionalFloat(hmdElem, "rollDegrees", 0f),
                Rotation: rot);
        }

        Pose? leftHand = ParseOptionalPoseObject(item, "leftHandPose");
        Pose? rightHand = ParseOptionalPoseObject(item, "rightHandPose");

        Vector3? aimWorld = null;
        if (item.TryGetProperty("aimWorld", out JsonElement aimElem) && aimElem.ValueKind == JsonValueKind.Array && aimElem.GetArrayLength() == 3)
        {
            aimWorld = new Vector3(aimElem[0].GetSingle(), aimElem[1].GetSingle(), aimElem[2].GetSingle());
        }
        HandSide? aimHand = TryGetOptionalHand(item, "aimHand");

        ControllerInputState? leftInput = ParseOptionalInputObject(item, "leftInput");
        ControllerInputState? rightInput = ParseOptionalInputObject(item, "rightInput");

        return new TrajectoryKeyframe(
            TimeSeconds: timeSec,
            HmdPose: hmd,
            LeftHandPose: leftHand,
            RightHandPose: rightHand,
            AimWorld: aimWorld,
            AimHand: aimHand,
            LeftInput: leftInput,
            RightInput: rightInput);
    }

    private static Pose? ParseOptionalPoseObject(JsonElement parent, string propName)
    {
        if (!parent.TryGetProperty(propName, out JsonElement elem) || elem.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        Vector3 pos = ParseVector3Param(elem, "position", requireIfFlatMissing: true);
        Quaternion rot = ParseQuaternionParam(elem, "rotation", Quaternion.Identity);
        bool connected = GetOptionalBool(elem, "connected", true);
        return new Pose(pos, Quaternion.Normalize(rot), connected);
    }

    private static ControllerInputState? ParseOptionalInputObject(JsonElement parent, string propName)
    {
        if (!parent.TryGetProperty(propName, out JsonElement elem) || elem.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        float trigger = GetOptionalFloat(elem, "trigger", 0f);
        float grip = GetOptionalFloat(elem, "grip", 0f);
        float jx = GetOptionalFloat(elem, "joystickX", 0f);
        float jy = GetOptionalFloat(elem, "joystickY", 0f);
        bool sys = GetOptionalBool(elem, "systemClick", false);
        bool menu = GetOptionalBool(elem, "menuClick", false);
        bool pri = GetOptionalBool(elem, "primaryClick", false);
        bool sec = GetOptionalBool(elem, "secondaryClick", false);
        bool jc = GetOptionalBool(elem, "joystickClick", false);
        bool tc = TryGetOptionalBool(elem, "triggerClick") ?? (trigger >= 0.9f);
        bool gc = TryGetOptionalBool(elem, "gripClick") ?? (grip >= 0.9f);
        bool tr = GetOptionalBool(elem, "thumbRestTouch", false);
        bool tt = TryGetOptionalBool(elem, "triggerTouch") ?? (trigger > 0.05f);
        bool gt = TryGetOptionalBool(elem, "gripTouch") ?? (grip > 0.05f);
        bool pt = TryGetOptionalBool(elem, "primaryTouch") ?? pri;
        bool st = TryGetOptionalBool(elem, "secondaryTouch") ?? sec;
        bool jt = TryGetOptionalBool(elem, "joystickTouch") ?? (jc || MathF.Abs(jx) > 0.05f || MathF.Abs(jy) > 0.05f);

        FingerCurls curls = FingerCurls.Automatic;
        if (elem.TryGetProperty("fingerCurls", out JsonElement ce) && ce.ValueKind == JsonValueKind.Array && ce.GetArrayLength() == 5)
        {
            curls = new FingerCurls(
                Math.Clamp(ce[0].GetSingle(), 0f, 1f),
                Math.Clamp(ce[1].GetSingle(), 0f, 1f),
                Math.Clamp(ce[2].GetSingle(), 0f, 1f),
                Math.Clamp(ce[3].GetSingle(), 0f, 1f),
                Math.Clamp(ce[4].GetSingle(), 0f, 1f),
                Explicit: true);
        }

        return new ControllerInputState(
            trigger, grip, jx, jy, sys, menu, pri, sec, jc, tc, gc, tr, tt, gt, pt, st, jt, curls);
    }

    private static double? TryGetOptionalDouble(JsonElement? p, string name)
    {
        if (p.HasValue && p.Value.ValueKind == JsonValueKind.Object &&
            p.Value.TryGetProperty(name, out JsonElement elem) &&
            elem.ValueKind == JsonValueKind.Number)
        {
            return elem.GetDouble();
        }
        return null;
    }

    private static KeyMoveState ParseKeyMoveState(JsonElement? p)
    {
        if (!p.HasValue || p.Value.ValueKind != JsonValueKind.Object || !p.Value.TryGetProperty("move", out JsonElement move) || move.ValueKind != JsonValueKind.Object)
        {
            return KeyMoveState.Empty;
        }

        return new KeyMoveState(
            Forward: GetOptionalBool(move, "forward", false),
            Backward: GetOptionalBool(move, "backward", false),
            Left: GetOptionalBool(move, "left", false),
            Right: GetOptionalBool(move, "right", false),
            Up: GetOptionalBool(move, "up", false),
            Down: GetOptionalBool(move, "down", false),
            Sprint: GetOptionalBool(move, "sprint", false),
            AltHeld: GetOptionalBool(move, "altHeld", false),
            CtrlHeld: GetOptionalBool(move, "ctrlHeld", false));
    }

    private static GamepadState? ParseOptionalGamepadState(JsonElement? p)
    {
        if (!p.HasValue || p.Value.ValueKind != JsonValueKind.Object || !p.Value.TryGetProperty("gamepad", out JsonElement gp) || gp.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        uint buttonsMask = (uint)GetOptionalInt(gp, "buttons", 0);
        return new GamepadState(
            Connected: GetOptionalBool(gp, "connected", true),
            LeftStickX: GetOptionalFloat(gp, "leftStickX", 0f),
            LeftStickY: GetOptionalFloat(gp, "leftStickY", 0f),
            RightStickX: GetOptionalFloat(gp, "rightStickX", 0f),
            RightStickY: GetOptionalFloat(gp, "rightStickY", 0f),
            LeftTrigger: GetOptionalFloat(gp, "leftTrigger", 0f),
            RightTrigger: GetOptionalFloat(gp, "rightTrigger", 0f),
            Buttons: (GamepadButtons)buttonsMask,
            GyroPitch: GetOptionalFloat(gp, "gyroPitch", 0f),
            GyroYaw: GetOptionalFloat(gp, "gyroYaw", 0f),
            GyroRoll: GetOptionalFloat(gp, "gyroRoll", 0f));
    }

    private static Vector3 ParseVector3Param(JsonElement? p, string arrayName, bool requireIfFlatMissing)
    {
        if (p.HasValue && p.Value.ValueKind == JsonValueKind.Object)
        {
            if (p.Value.TryGetProperty(arrayName, out JsonElement arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() == 3)
            {
                return new Vector3(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle());
            }

            if (p.Value.TryGetProperty("x", out JsonElement xElem) &&
                p.Value.TryGetProperty("y", out JsonElement yElem) &&
                p.Value.TryGetProperty("z", out JsonElement zElem))
            {
                return new Vector3(xElem.GetSingle(), yElem.GetSingle(), zElem.GetSingle());
            }
        }

        if (requireIfFlatMissing)
        {
            throw new RpcMethodException(-32602, $"Missing 3D vector parameter '{arrayName}' (or x, y, z).");
        }
        return Vector3.Zero;
    }

    private static Quaternion ParseQuaternionParam(JsonElement? p, string propName, Quaternion fallback)
    {
        if (p.HasValue && p.Value.ValueKind == JsonValueKind.Object &&
            p.Value.TryGetProperty(propName, out JsonElement arr) &&
            arr.ValueKind == JsonValueKind.Array &&
            arr.GetArrayLength() == 4)
        {
            return new Quaternion(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle(), arr[3].GetSingle());
        }
        return fallback;
    }

    private static string GetRequiredString(JsonElement? p, string name)
    {
        string? val = TryGetOptionalString(p, name);
        if (string.IsNullOrWhiteSpace(val))
        {
            throw new RpcMethodException(-32602, $"Missing required string parameter '{name}'.");
        }
        return val;
    }

    private static string? TryGetOptionalString(JsonElement? p, string name)
    {
        if (p.HasValue && p.Value.ValueKind == JsonValueKind.Object &&
            p.Value.TryGetProperty(name, out JsonElement elem) &&
            elem.ValueKind == JsonValueKind.String)
        {
            return elem.GetString();
        }
        return null;
    }

    private static string GetOptionalString(JsonElement? p, string name, string defaultValue) =>
        TryGetOptionalString(p, name) ?? defaultValue;

    private static float GetRequiredFloat(JsonElement? p, string name)
    {
        float? val = TryGetOptionalFloat(p, name);
        if (!val.HasValue)
        {
            throw new RpcMethodException(-32602, $"Missing required numeric parameter '{name}'.");
        }
        return val.Value;
    }

    private static float? TryGetOptionalFloat(JsonElement? p, string name)
    {
        if (p.HasValue && p.Value.ValueKind == JsonValueKind.Object &&
            p.Value.TryGetProperty(name, out JsonElement elem) &&
            elem.ValueKind == JsonValueKind.Number)
        {
            return elem.GetSingle();
        }
        return null;
    }

    private static float GetOptionalFloat(JsonElement? p, string name, float defaultValue) =>
        TryGetOptionalFloat(p, name) ?? defaultValue;

    private static JsonObject SerializePerfProfile(PerfSimulationProfile p) => new()
    {
        ["sceneGpuLoadMs"] = p.SceneGpuLoadMs,
        ["vramReservationMb"] = p.VramReservationMb,
        ["cpuContentionThreads"] = p.CpuContentionThreads,
        ["cpuContentionDuty"] = p.CpuContentionDuty,
        ["frameDropEveryN"] = p.FrameDropEveryN,
        ["extraFrameDelayMs"] = p.ExtraFrameDelayMs,
        ["isActive"] = p.IsActive,
    };

    private static JsonObject SerializePerfTelemetry(PerfTelemetrySnapshot t) => new()
    {
        ["sampleCount"] = t.SampleCount,
        ["windowSeconds"] = t.WindowSeconds,
        ["targetHz"] = t.TargetHz,
        ["effectiveFps"] = t.EffectiveFps,
        ["frameIntervalAvgMs"] = t.FrameIntervalAvgMs,
        ["frameIntervalP50Ms"] = t.FrameIntervalP50Ms,
        ["frameIntervalP95Ms"] = t.FrameIntervalP95Ms,
        ["frameIntervalP99Ms"] = t.FrameIntervalP99Ms,
        ["frameIntervalMaxMs"] = t.FrameIntervalMaxMs,
        ["overBudgetFrameCount"] = t.OverBudgetFrameCount,
        ["over2xBudgetFrameCount"] = t.Over2xBudgetFrameCount,
        ["sceneGpuAvgMs"] = t.SceneGpuAvgMs,
        ["sceneGpuP95Ms"] = t.SceneGpuP95Ms,
        ["sceneGpuMaxMs"] = t.SceneGpuMaxMs,
        ["droppedFrameCount"] = t.DroppedFrameCount,
        ["reprojectionRatio"] = t.ReprojectionRatio,
        ["activeProfile"] = SerializePerfProfile(t.ActiveProfile),
        ["displayWidth"] = t.DisplayWidth,
        ["displayHeight"] = t.DisplayHeight,
        ["hostPrivateBytes"] = t.HostPrivateBytes,
        ["hostWorkingSetBytes"] = t.HostWorkingSetBytes,
        ["hostHandleCount"] = t.HostHandleCount,
    };

    private static int? TryGetOptionalInt(JsonElement? p, string name)
    {
        if (p.HasValue && p.Value.ValueKind == JsonValueKind.Object &&
            p.Value.TryGetProperty(name, out JsonElement elem) &&
            elem.ValueKind == JsonValueKind.Number)
        {
            return elem.GetInt32();
        }
        return null;
    }

    private static int GetOptionalInt(JsonElement? p, string name, int defaultValue) =>
        TryGetOptionalInt(p, name) ?? defaultValue;

    private static ulong GetOptionalUInt64(JsonElement? p, string name, ulong defaultValue)
    {
        if (p.HasValue && p.Value.ValueKind == JsonValueKind.Object &&
            p.Value.TryGetProperty(name, out JsonElement elem) &&
            elem.ValueKind == JsonValueKind.Number)
        {
            return elem.GetUInt64();
        }
        return defaultValue;
    }

    private static bool? TryGetOptionalBool(JsonElement? p, string name)
    {
        if (p.HasValue && p.Value.ValueKind == JsonValueKind.Object &&
            p.Value.TryGetProperty(name, out JsonElement elem) &&
            elem.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return elem.GetBoolean();
        }
        return null;
    }

    private static bool GetOptionalBool(JsonElement? p, string name, bool defaultValue) =>
        TryGetOptionalBool(p, name) ?? defaultValue;

    private static HandSide ParseRequiredHand(JsonElement? p, string name)
    {
        string raw = GetRequiredString(p, name);
        if (!TryParseHand(raw, out HandSide hand))
        {
            throw new RpcMethodException(-32602, $"Invalid hand '{raw}'. Expected 'left' or 'right'.");
        }
        return hand;
    }

    private static HandSide? TryGetOptionalHand(JsonElement? p, string name)
    {
        string? raw = TryGetOptionalString(p, name);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!TryParseHand(raw, out HandSide hand))
        {
            throw new RpcMethodException(-32602, $"Invalid hand '{raw}'. Expected 'left' or 'right'.");
        }
        return hand;
    }

    private static bool TryParseHand(string raw, out HandSide hand)
    {
        if (raw.Equals("left", StringComparison.OrdinalIgnoreCase))
        {
            hand = HandSide.Left;
            return true;
        }
        if (raw.Equals("right", StringComparison.OrdinalIgnoreCase))
        {
            hand = HandSide.Right;
            return true;
        }
        hand = default;
        return false;
    }

    private static bool TryParseMode(string raw, out InteractionMode mode)
    {
        if (raw.Equals("fps", StringComparison.OrdinalIgnoreCase) || raw.Equals("roam", StringComparison.OrdinalIgnoreCase))
        {
            mode = InteractionMode.Fps;
            return true;
        }
        if (raw.Equals("pointer", StringComparison.OrdinalIgnoreCase))
        {
            mode = InteractionMode.Pointer;
            return true;
        }
        mode = default;
        return false;
    }

    private static ControllerButton ParseButton(string name) => name.Trim().ToLowerInvariant() switch
    {
        "trigger" => ControllerButton.Trigger,
        "grip" or "squeeze" => ControllerButton.Grip,
        "system" => ControllerButton.System,
        "menu" => ControllerButton.Menu,
        "primary" or "a" or "x" => ControllerButton.Primary,
        "secondary" or "b" or "y" => ControllerButton.Secondary,
        "joystick" or "thumbstick" => ControllerButton.Joystick,
        "thumbrest" or "thumbresttouch" => ControllerButton.ThumbRestTouch,
        "triggertouch" => ControllerButton.TriggerTouch,
        "griptouch" => ControllerButton.GripTouch,
        "primarytouch" => ControllerButton.PrimaryTouch,
        "secondarytouch" => ControllerButton.SecondaryTouch,
        "joysticktouch" => ControllerButton.JoystickTouch,
        _ => throw new RpcMethodException(-32602, $"Unknown controller button: '{name}'."),
    };

    private static bool TryParseRunMode(string raw, out MonocleRunMode mode)
    {
        if (raw.Equals("test", StringComparison.OrdinalIgnoreCase))
        {
            mode = MonocleRunMode.Test;
            return true;
        }
        if (raw.Equals("experience", StringComparison.OrdinalIgnoreCase))
        {
            mode = MonocleRunMode.Experience;
            return true;
        }
        mode = default;
        return false;
    }

    private static string FormatMode(InteractionMode mode) => mode == InteractionMode.Pointer ? "pointer" : "fps";
    private static string FormatRunMode(MonocleRunMode mode) => mode == MonocleRunMode.Test ? "test" : "experience";
    private static string FormatHand(HandSide hand) => hand == HandSide.Left ? "left" : "right";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        if (_listenTask is not null)
        {
            try
            {
                _listenTask.Wait(500);
            }
            catch (AggregateException ex) when (ex.InnerExceptions.All(static e => e is OperationCanceledException or ObjectDisposedException))
            {
                // Expected cancellation during server shutdown.
            }
        }
        _cts.Dispose();
    }

    private sealed class RpcMethodException(int code, string message, string? errorData = null) : Exception(message)
    {
        public int Code { get; } = code;
        public string? ErrorData { get; } = errorData;
    }
}
