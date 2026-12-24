using System.IO.Pipes;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KLab.Monocle.Core;

namespace KLab.Monocle.Testing;

public sealed class MonocleRpcException(int code, string message, string? errorData = null)
    : Exception(string.IsNullOrEmpty(errorData) ? $"JSON-RPC error {code}: {message}" : $"JSON-RPC error {code}: {message} ({errorData})")
{
    public int Code { get; } = code;
    public string RpcMessage { get; } = message;
    public string? ErrorData { get; } = errorData;
}

public readonly record struct RpcPingResult(bool Ok, string Protocol, long TimestampUs);

public readonly record struct RpcPose(
    Vector3 Position,
    Quaternion Rotation,
    Vector3 LinearVelocity,
    Vector3 AngularVelocity,
    bool Connected)
{
    public Pose ToPose() => new(Position, Rotation, Connected, LinearVelocity, AngularVelocity);
}

public readonly record struct RpcTelemetry(
    ulong PresentFrameCount,
    ulong VsyncFrameCount,
    ulong SharedTextureHandle,
    int TextureWidth,
    int TextureHeight,
    int EyeWidth,
    int EyeHeight,
    float RefreshRateHz,
    float HorizontalFovDegrees,
    bool DriverActive,
    ulong HapticWriteIndex);

public readonly record struct RpcStateSnapshot(
    InteractionMode Mode,
    HandSide ActiveHand,
    bool IsCursorCaptured,
    bool ShouldHideSystemCursor,
    float YawDegrees,
    float PitchDegrees,
    float CursorU,
    float CursorV,
    float FocusDistanceMeters,
    float SystemPulseRemainingSeconds,
    bool IsAimModeActive,
    float AimModeBlend,
    bool WindowFocused,
    ulong FrameIndex,
    RpcPose HmdPose,
    RpcPose LeftHandPose,
    RpcPose RightHandPose,
    RpcPose LeftTipPose,
    RpcPose RightTipPose,
    ControllerInputState LeftInput,
    ControllerInputState RightInput,
    RpcTelemetry Telemetry,
    string? VrPathregOverride = null,
    bool IsAimModeToggled = false,
    bool IsMouseStickHeld = false,
    bool IsWristRotateHeld = false,
    bool ShowControllerOverlay = true,
    MonocleRunMode RunMode = MonocleRunMode.Experience,
    int DisplayWidth = 1920,
    int DisplayHeight = 1080,
    float DisplayHz = 144f,
    bool PerfProfileActive = false);

public readonly record struct RpcWaitFramesResult(ulong StartFrame, ulong CurrentFrame, ulong WaitedFrames);
public readonly record struct RpcStepResult(int Steps, ulong FrameIndex, RpcStateSnapshot State);
public readonly record struct RpcSetModeResult(InteractionMode Mode, HandSide ActiveHand, MonocleRunMode RunMode = MonocleRunMode.Experience);
public readonly record struct RpcAimUvResult(HandSide Hand, float CursorU, float CursorV, float FocusDistanceMeters, RpcPose RootPose, RpcPose TipPose);
public readonly record struct RpcAimWorldResult(HandSide Hand, Vector3 Target, RpcPose RootPose, RpcPose TipPose, float RayErrorMeters, float CursorU, float CursorV);
public readonly record struct RpcDragResult(HandSide Hand, int Steps, float EndU, float EndV);
public readonly record struct RpcScrollResult(HandSide Hand, float FocusDistanceMeters, float JoystickY);
public readonly record struct RpcHapticsResult(ulong LatestSequence, IReadOnlyList<HapticVibrationEvent> Events);
public readonly record struct RpcWaitHapticResult(ulong LatestSequence, HapticVibrationEvent Event);
public readonly record struct RpcCapturePngResult(int ByteLength, string? OutputPath, byte[]? PngBytes);
public readonly record struct RpcCaptureBurstResult(
    int FramesCaptured,
    int BlackFrameCount,
    double MaxInterFrameMad,
    double P95InterFrameMad,
    IReadOnlyList<int> SpikeFrameIndices,
    int RoiBorderAlphaNonZeroCount,
    IReadOnlyList<CaptureBurstFrameTelemetry> Frames);
public readonly record struct RpcPlayTrajectoryResult(
    int FramesExecuted,
    double DurationSeconds,
    float Fps,
    RpcStateSnapshot State,
    RpcCaptureBurstResult? Burst = null);
public readonly record struct RpcSceneInputStateResult(
    bool IsActive,
    ulong SampleCount,
    ulong LastUpdateTimestampUs,
    SceneHandInputSample LeftCurrent,
    SceneHandDeltaSummary LeftDelta,
    SceneHandInputSample RightCurrent,
    SceneHandDeltaSummary RightDelta);
public readonly record struct RpcRecordStartResult(bool Recording, string? Path);
public readonly record struct RpcRecordStopResult(bool Recording, int EventCount, string? Path, string Jsonl);
public readonly record struct RpcReplayResult(int ReplayedCount, RpcStateSnapshot State);

/// <summary>
/// Strongly-typed async JSON-RPC 2.0 client communicating with MonocleAutomationServer
/// over either a named pipe or bidirectional streams.
/// </summary>
public sealed class MonocleTestClient : IAsyncDisposable, IDisposable
{
    private readonly Stream _readStream;
    private readonly Stream _writeStream;
    private readonly bool _leaveOpen;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private int _nextId;
    private bool _disposed;

    private MonocleTestClient(Stream readStream, Stream writeStream, bool leaveOpen)
    {
        _readStream = readStream ?? throw new ArgumentNullException(nameof(readStream));
        _writeStream = writeStream ?? throw new ArgumentNullException(nameof(writeStream));
        _leaveOpen = leaveOpen;
        _reader = new StreamReader(readStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        _writer = new StreamWriter(writeStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };
    }

    public static MonocleTestClient FromStreams(Stream readStream, Stream writeStream, bool leaveOpen = false) =>
        new(readStream, writeStream, leaveOpen);

    public static MonocleTestClient FromDuplexStream(Stream duplexStream, bool leaveOpen = false) =>
        new(duplexStream, duplexStream, leaveOpen);

    public static async Task<MonocleTestClient> ConnectPipeAsync(
        string? pipeName = null,
        int timeoutMs = 5000,
        CancellationToken cancellationToken = default)
    {
        string normalized = DriverPipeProtocol.NormalizePipeName(
            pipeName ?? Environment.GetEnvironmentVariable(MonocleAutomationServer.PipeEnvVar) ?? MonocleAutomationServer.DefaultPipeName);
        var stream = new NamedPipeClientStream(".", normalized, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await stream.ConnectAsync(timeoutMs, cancellationToken).ConfigureAwait(false);
            return new MonocleTestClient(stream, stream, leaveOpen: false);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<RpcPingResult> PingAsync(CancellationToken ct = default)
    {
        using JsonDocument doc = await CallRawAsync("monocle.ping", null, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        return new RpcPingResult(
            r.GetProperty("ok").GetBoolean(),
            r.GetProperty("protocol").GetString() ?? string.Empty,
            r.GetProperty("timestampUs").GetInt64());
    }

    public async Task<RpcStateSnapshot> GetStateAsync(CancellationToken ct = default)
    {
        using JsonDocument doc = await CallRawAsync("monocle.getState", null, ct).ConfigureAwait(false);
        return ParseState(doc.RootElement);
    }

    public async Task<RpcWaitFramesResult> WaitFramesAsync(int count = 1, int timeoutMs = 5000, CancellationToken ct = default)
    {
        var p = new JsonObject { ["count"] = count, ["timeoutMs"] = timeoutMs };
        using JsonDocument doc = await CallRawAsync("monocle.waitFrames", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        return new RpcWaitFramesResult(
            r.GetProperty("startFrame").GetUInt64(),
            r.GetProperty("currentFrame").GetUInt64(),
            r.GetProperty("waitedFrames").GetUInt64());
    }

    public async Task<RpcStepResult> StepAsync(
        float dt = 1f / 90f,
        int frames = 1,
        KeyMoveState? move = null,
        GamepadState? gamepad = null,
        CancellationToken ct = default)
    {
        var p = new JsonObject { ["dt"] = dt, ["frames"] = frames };
        if (move.HasValue)
        {
            KeyMoveState m = move.Value;
            p["move"] = new JsonObject
            {
                ["forward"] = m.Forward,
                ["backward"] = m.Backward,
                ["left"] = m.Left,
                ["right"] = m.Right,
                ["up"] = m.Up,
                ["down"] = m.Down,
                ["sprint"] = m.Sprint,
                ["altHeld"] = m.AltHeld,
                ["ctrlHeld"] = m.CtrlHeld,
            };
        }
        if (gamepad.HasValue)
        {
            GamepadState g = gamepad.Value;
            p["gamepad"] = new JsonObject
            {
                ["connected"] = g.Connected,
                ["leftStickX"] = g.LeftStickX,
                ["leftStickY"] = g.LeftStickY,
                ["rightStickX"] = g.RightStickX,
                ["rightStickY"] = g.RightStickY,
                ["leftTrigger"] = g.LeftTrigger,
                ["rightTrigger"] = g.RightTrigger,
                ["buttons"] = (int)g.Buttons,
                ["gyroPitch"] = g.GyroPitch,
                ["gyroYaw"] = g.GyroYaw,
                ["gyroRoll"] = g.GyroRoll,
            };
        }

        using JsonDocument doc = await CallRawAsync("monocle.step", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        return new RpcStepResult(
            r.GetProperty("steps").GetInt32(),
            r.GetProperty("frameIndex").GetUInt64(),
            ParseState(r.GetProperty("state")));
    }

    public async Task<RpcSetModeResult> SetModeAsync(
        InteractionMode mode,
        HandSide? activeHand = null,
        MonocleRunMode? runMode = null,
        CancellationToken ct = default)
    {
        var p = new JsonObject { ["mode"] = mode == InteractionMode.Pointer ? "pointer" : "fps" };
        if (activeHand.HasValue) p["activeHand"] = FormatHand(activeHand.Value);
        if (runMode.HasValue) p["runMode"] = runMode.Value == MonocleRunMode.Test ? "test" : "experience";

        using JsonDocument doc = await CallRawAsync("monocle.setMode", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        MonocleRunMode parsedRun = r.TryGetProperty("runMode", out JsonElement rm) && rm.ValueKind == JsonValueKind.String
            ? ParseRunMode(rm.GetString()!)
            : MonocleRunMode.Experience;
        return new RpcSetModeResult(
            ParseMode(r.GetProperty("mode").GetString()!),
            ParseHand(r.GetProperty("activeHand").GetString()!),
            parsedRun);
    }

    public async Task<RpcPose> SetHmdPoseAsync(
        Vector3 position,
        float yawDegrees = 0f,
        float pitchDegrees = 0f,
        float rollDegrees = 0f,
        CancellationToken ct = default)
    {
        var p = new JsonObject
        {
            ["position"] = new JsonArray(position.X, position.Y, position.Z),
            ["yawDegrees"] = yawDegrees,
            ["pitchDegrees"] = pitchDegrees,
            ["rollDegrees"] = rollDegrees,
        };
        using JsonDocument doc = await CallRawAsync("monocle.setHmdPose", p, ct).ConfigureAwait(false);
        return ParsePose(doc.RootElement.GetProperty("hmdPose"));
    }

    public async Task<RpcPose> SetHandPoseAsync(HandSide hand, Pose? pose, CancellationToken ct = default)
    {
        var p = new JsonObject { ["hand"] = FormatHand(hand) };
        if (!pose.HasValue)
        {
            p["clear"] = true;
        }
        else
        {
            Pose v = pose.Value;
            p["position"] = new JsonArray(v.Position.X, v.Position.Y, v.Position.Z);
            p["rotation"] = new JsonArray(v.Rotation.X, v.Rotation.Y, v.Rotation.Z, v.Rotation.W);
            p["connected"] = v.Connected;
        }

        using JsonDocument doc = await CallRawAsync("monocle.setHandPose", p, ct).ConfigureAwait(false);
        return ParsePose(doc.RootElement.GetProperty("pose"));
    }

    public async Task<RpcAimUvResult> AimUvAsync(
        float u,
        float v,
        float? focusDistanceMeters = null,
        HandSide? hand = null,
        CancellationToken ct = default)
    {
        var p = new JsonObject { ["u"] = u, ["v"] = v };
        if (focusDistanceMeters.HasValue) p["focusDistanceMeters"] = focusDistanceMeters.Value;
        if (hand.HasValue) p["hand"] = FormatHand(hand.Value);

        using JsonDocument doc = await CallRawAsync("monocle.aimUv", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        return new RpcAimUvResult(
            ParseHand(r.GetProperty("hand").GetString()!),
            r.GetProperty("cursorU").GetSingle(),
            r.GetProperty("cursorV").GetSingle(),
            r.GetProperty("focusDistanceMeters").GetSingle(),
            ParsePose(r.GetProperty("rootPose")),
            ParsePose(r.GetProperty("tipPose")));
    }

    public async Task<RpcAimWorldResult> AimWorldAsync(Vector3 target, HandSide? hand = null, CancellationToken ct = default)
    {
        var p = new JsonObject { ["target"] = new JsonArray(target.X, target.Y, target.Z) };
        if (hand.HasValue) p["hand"] = FormatHand(hand.Value);

        using JsonDocument doc = await CallRawAsync("monocle.aimWorld", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        return new RpcAimWorldResult(
            ParseHand(r.GetProperty("hand").GetString()!),
            ParseVector3(r.GetProperty("target")),
            ParsePose(r.GetProperty("rootPose")),
            ParsePose(r.GetProperty("tipPose")),
            r.GetProperty("rayErrorMeters").GetSingle(),
            r.GetProperty("cursorU").GetSingle(),
            r.GetProperty("cursorV").GetSingle());
    }

    public async Task<ControllerInputState> SetInputAsync(
        HandSide hand,
        ControllerInputState input,
        bool resetFirst = true,
        CancellationToken ct = default)
    {
        var p = new JsonObject
        {
            ["hand"] = FormatHand(hand),
            ["reset"] = resetFirst,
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
        };
        if (input.FingerCurls.Explicit)
        {
            p["fingerCurls"] = new JsonArray(
                input.FingerCurls.Thumb,
                input.FingerCurls.Index,
                input.FingerCurls.Middle,
                input.FingerCurls.Ring,
                input.FingerCurls.Pinky);
        }

        using JsonDocument doc = await CallRawAsync("monocle.setInput", p, ct).ConfigureAwait(false);
        return ParseInput(doc.RootElement.GetProperty("input"));
    }

    public async Task ClickAsync(
        string button,
        HandSide? hand = null,
        bool? pressed = null,
        float? durationSeconds = null,
        bool realTime = false,
        CancellationToken ct = default)
    {
        var p = new JsonObject { ["button"] = button };
        if (hand.HasValue) p["hand"] = FormatHand(hand.Value);
        if (pressed.HasValue) p["pressed"] = pressed.Value;
        if (durationSeconds.HasValue) p["durationSeconds"] = durationSeconds.Value;
        if (realTime) p["realTime"] = true;

        using JsonDocument _ = await CallRawAsync("monocle.click", p, ct).ConfigureAwait(false);
    }

    public async Task<RpcDragResult> DragAsync(
        float fromU,
        float fromV,
        float toU,
        float toV,
        int steps = 10,
        float dt = 1f / 90f,
        string button = "trigger",
        HandSide? hand = null,
        bool realTime = false,
        CancellationToken ct = default)
    {
        var p = new JsonObject
        {
            ["fromU"] = fromU,
            ["fromV"] = fromV,
            ["toU"] = toU,
            ["toV"] = toV,
            ["steps"] = steps,
            ["dt"] = dt,
            ["button"] = button,
        };
        if (hand.HasValue) p["hand"] = FormatHand(hand.Value);
        if (realTime) p["realTime"] = true;

        using JsonDocument doc = await CallRawAsync("monocle.drag", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        return new RpcDragResult(
            ParseHand(r.GetProperty("hand").GetString()!),
            r.GetProperty("steps").GetInt32(),
            r.GetProperty("endU").GetSingle(),
            r.GetProperty("endV").GetSingle());
    }

    public async Task<RpcScrollResult> ScrollAsync(float notches, bool ctrlHeld = false, HandSide? hand = null, CancellationToken ct = default)
    {
        var p = new JsonObject { ["notches"] = notches, ["ctrlHeld"] = ctrlHeld };
        if (hand.HasValue) p["hand"] = FormatHand(hand.Value);

        using JsonDocument doc = await CallRawAsync("monocle.scroll", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        return new RpcScrollResult(
            ParseHand(r.GetProperty("hand").GetString()!),
            r.GetProperty("focusDistanceMeters").GetSingle(),
            r.GetProperty("joystickY").GetSingle());
    }

    public async Task<RpcHapticsResult> GetHapticsAsync(ulong afterSequence = 0UL, CancellationToken ct = default)
    {
        var p = new JsonObject { ["afterSequence"] = afterSequence };
        using JsonDocument doc = await CallRawAsync("monocle.getHaptics", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        ulong latest = r.GetProperty("latestSequence").GetUInt64();
        var list = new List<HapticVibrationEvent>();
        foreach (JsonElement item in r.GetProperty("events").EnumerateArray())
        {
            list.Add(ParseHapticEvent(item));
        }
        return new RpcHapticsResult(latest, list);
    }

    public async Task<RpcWaitHapticResult> WaitHapticAsync(
        ulong afterSequence = 0UL,
        HandSide? hand = null,
        float minAmplitude = 0f,
        int timeoutMs = 3000,
        CancellationToken ct = default)
    {
        var p = new JsonObject
        {
            ["afterSequence"] = afterSequence,
            ["minAmplitude"] = minAmplitude,
            ["timeoutMs"] = timeoutMs,
        };
        if (hand.HasValue) p["hand"] = FormatHand(hand.Value);

        using JsonDocument doc = await CallRawAsync("monocle.waitHaptic", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        return new RpcWaitHapticResult(
            r.GetProperty("latestSequence").GetUInt64(),
            ParseHapticEvent(r.GetProperty("event")));
    }

    public async Task<RpcCapturePngResult> CapturePngAsync(
        string? outputPath = null,
        bool includeBase64 = true,
        CancellationToken ct = default)
    {
        var p = new JsonObject { ["includeBase64"] = includeBase64 };
        if (!string.IsNullOrWhiteSpace(outputPath)) p["outputPath"] = outputPath;

        using JsonDocument doc = await CallRawAsync("monocle.capturePng", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        byte[]? bytes = null;
        if (r.TryGetProperty("pngBase64", out JsonElement b64Elem) && b64Elem.ValueKind == JsonValueKind.String)
        {
            bytes = Convert.FromBase64String(b64Elem.GetString()!);
        }
        string? path = r.TryGetProperty("outputPath", out JsonElement pathElem) && pathElem.ValueKind == JsonValueKind.String
            ? pathElem.GetString()
            : null;
        return new RpcCapturePngResult(r.GetProperty("byteLength").GetInt32(), path, bytes);
    }

    public async Task<RpcCaptureBurstResult> CaptureBurstAsync(
        int frameCount = 10,
        int intervalFrames = 1,
        PixelRect? roi = null,
        bool savePngs = false,
        string? outputDir = null,
        double? spikeThreshold = null,
        CancellationToken ct = default)
    {
        var p = new JsonObject
        {
            ["frameCount"] = frameCount,
            ["intervalFrames"] = intervalFrames,
            ["savePngs"] = savePngs,
        };
        if (roi.HasValue)
        {
            p["roi"] = new JsonObject
            {
                ["x"] = roi.Value.X,
                ["y"] = roi.Value.Y,
                ["width"] = roi.Value.Width,
                ["height"] = roi.Value.Height,
            };
        }
        if (!string.IsNullOrWhiteSpace(outputDir)) p["outputDir"] = outputDir;
        if (spikeThreshold.HasValue) p["spikeThreshold"] = spikeThreshold.Value;

        using JsonDocument doc = await CallRawAsync("monocle.captureBurst", p, ct).ConfigureAwait(false);
        return ParseCaptureBurst(doc.RootElement);
    }

    public async Task<RpcPlayTrajectoryResult> PlayTrajectoryAsync(
        IReadOnlyList<TrajectoryKeyframe> keyframes,
        float fps = 90f,
        bool realTime = false,
        bool captureBurst = false,
        PixelRect? roi = null,
        bool savePngs = false,
        string? outputDir = null,
        double? spikeThreshold = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        var kfArr = new JsonArray();
        foreach (TrajectoryKeyframe kf in keyframes)
        {
            var obj = new JsonObject { ["timeSeconds"] = kf.TimeSeconds };
            if (kf.HmdPose.HasValue)
            {
                TrajectoryHmdKeyframe h = kf.HmdPose.Value;
                var hObj = new JsonObject
                {
                    ["position"] = new JsonArray(h.Position.X, h.Position.Y, h.Position.Z),
                    ["yawDegrees"] = h.YawDegrees,
                    ["pitchDegrees"] = h.PitchDegrees,
                    ["rollDegrees"] = h.RollDegrees,
                };
                if (h.Rotation.HasValue)
                {
                    hObj["rotation"] = new JsonArray(h.Rotation.Value.X, h.Rotation.Value.Y, h.Rotation.Value.Z, h.Rotation.Value.W);
                }
                obj["hmdPose"] = hObj;
            }
            if (kf.LeftHandPose.HasValue) obj["leftHandPose"] = SerializePoseObject(kf.LeftHandPose.Value);
            if (kf.RightHandPose.HasValue) obj["rightHandPose"] = SerializePoseObject(kf.RightHandPose.Value);
            if (kf.AimWorld.HasValue) obj["aimWorld"] = new JsonArray(kf.AimWorld.Value.X, kf.AimWorld.Value.Y, kf.AimWorld.Value.Z);
            if (kf.AimHand.HasValue) obj["aimHand"] = FormatHand(kf.AimHand.Value);
            if (kf.LeftInput.HasValue) obj["leftInput"] = SerializeInputObject(kf.LeftInput.Value);
            if (kf.RightInput.HasValue) obj["rightInput"] = SerializeInputObject(kf.RightInput.Value);
            kfArr.Add(obj);
        }

        var p = new JsonObject
        {
            ["keyframes"] = kfArr,
            ["fps"] = fps,
            ["realTime"] = realTime,
            ["captureBurst"] = captureBurst,
            ["savePngs"] = savePngs,
        };
        if (roi.HasValue)
        {
            p["roi"] = new JsonObject
            {
                ["x"] = roi.Value.X,
                ["y"] = roi.Value.Y,
                ["width"] = roi.Value.Width,
                ["height"] = roi.Value.Height,
            };
        }
        if (!string.IsNullOrWhiteSpace(outputDir)) p["outputDir"] = outputDir;
        if (spikeThreshold.HasValue) p["spikeThreshold"] = spikeThreshold.Value;

        using JsonDocument doc = await CallRawAsync("monocle.playTrajectory", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        RpcCaptureBurstResult? burst = r.TryGetProperty("burst", out JsonElement bElem) && bElem.ValueKind == JsonValueKind.Object
            ? ParseCaptureBurst(bElem)
            : null;
        return new RpcPlayTrajectoryResult(
            FramesExecuted: r.GetProperty("framesExecuted").GetInt32(),
            DurationSeconds: r.GetProperty("durationSeconds").GetDouble(),
            Fps: r.GetProperty("fps").GetSingle(),
            State: ParseState(r.GetProperty("state")),
            Burst: burst);
    }

    public async Task<RpcSceneInputStateResult> GetSceneInputStateAsync(
        bool reset = false,
        CancellationToken ct = default)
    {
        var p = new JsonObject { ["reset"] = reset };
        using JsonDocument doc = await CallRawAsync("monocle.getSceneInputState", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        JsonElement left = r.GetProperty("left");
        JsonElement right = r.GetProperty("right");
        return new RpcSceneInputStateResult(
            IsActive: r.GetProperty("isActive").GetBoolean(),
            SampleCount: r.GetProperty("sampleCount").GetUInt64(),
            LastUpdateTimestampUs: r.GetProperty("lastUpdateTimestampUs").GetUInt64(),
            LeftCurrent: ParseSceneHandSample(left.GetProperty("current")),
            LeftDelta: ParseSceneHandDelta(left.GetProperty("delta")),
            RightCurrent: ParseSceneHandSample(right.GetProperty("current")),
            RightDelta: ParseSceneHandDelta(right.GetProperty("delta")));
    }

    public async Task<PerfSimulationProfile> SetPerfProfileAsync(
        PerfSimulationProfile profile,
        bool reset = false,
        CancellationToken ct = default)
    {
        var p = new JsonObject
        {
            ["reset"] = reset,
            ["sceneGpuLoadMs"] = profile.SceneGpuLoadMs,
            ["vramReservationMb"] = profile.VramReservationMb,
            ["cpuContentionThreads"] = profile.CpuContentionThreads,
            ["cpuContentionDuty"] = profile.CpuContentionDuty,
            ["frameDropEveryN"] = profile.FrameDropEveryN,
            ["extraFrameDelayMs"] = profile.ExtraFrameDelayMs,
        };
        using JsonDocument doc = await CallRawAsync("monocle.setPerfProfile", p, ct).ConfigureAwait(false);
        return ParsePerfProfile(doc.RootElement);
    }

    public async Task<PerfSimulationProfile> SetPerfProfileAsync(
        double? sceneGpuLoadMs = null,
        int? vramReservationMb = null,
        int? cpuContentionThreads = null,
        double? cpuContentionDuty = null,
        int? frameDropEveryN = null,
        double? extraFrameDelayMs = null,
        bool reset = false,
        CancellationToken ct = default)
    {
        var p = new JsonObject();
        if (reset) p["reset"] = true;
        if (sceneGpuLoadMs.HasValue) p["sceneGpuLoadMs"] = sceneGpuLoadMs.Value;
        if (vramReservationMb.HasValue) p["vramReservationMb"] = vramReservationMb.Value;
        if (cpuContentionThreads.HasValue) p["cpuContentionThreads"] = cpuContentionThreads.Value;
        if (cpuContentionDuty.HasValue) p["cpuContentionDuty"] = cpuContentionDuty.Value;
        if (frameDropEveryN.HasValue) p["frameDropEveryN"] = frameDropEveryN.Value;
        if (extraFrameDelayMs.HasValue) p["extraFrameDelayMs"] = extraFrameDelayMs.Value;

        using JsonDocument doc = await CallRawAsync("monocle.setPerfProfile", p, ct).ConfigureAwait(false);
        return ParsePerfProfile(doc.RootElement);
    }

    public async Task<PerfTelemetrySnapshot> GetPerfTelemetryAsync(
        bool reset = false,
        CancellationToken ct = default)
    {
        var p = new JsonObject { ["reset"] = reset };
        using JsonDocument doc = await CallRawAsync("monocle.getPerfTelemetry", p, ct).ConfigureAwait(false);
        return ParsePerfTelemetry(doc.RootElement);
    }

    public async Task<RpcRecordStartResult> RecordStartAsync(string? path = null, CancellationToken ct = default)
    {
        var p = new JsonObject();
        if (!string.IsNullOrWhiteSpace(path)) p["path"] = path;

        using JsonDocument doc = await CallRawAsync("monocle.recordStart", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        string? outPath = r.TryGetProperty("path", out JsonElement pe) && pe.ValueKind == JsonValueKind.String ? pe.GetString() : null;
        return new RpcRecordStartResult(r.GetProperty("recording").GetBoolean(), outPath);
    }

    public async Task<RpcRecordStopResult> RecordStopAsync(string? path = null, CancellationToken ct = default)
    {
        var p = new JsonObject();
        if (!string.IsNullOrWhiteSpace(path)) p["path"] = path;

        using JsonDocument doc = await CallRawAsync("monocle.recordStop", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        string? outPath = r.TryGetProperty("path", out JsonElement pe) && pe.ValueKind == JsonValueKind.String ? pe.GetString() : null;
        return new RpcRecordStopResult(
            r.GetProperty("recording").GetBoolean(),
            r.GetProperty("eventCount").GetInt32(),
            outPath,
            r.GetProperty("jsonl").GetString() ?? string.Empty);
    }

    public async Task<RpcReplayResult> ReplayAsync(
        string? path = null,
        string? jsonl = null,
        bool resetFirst = true,
        CancellationToken ct = default)
    {
        var p = new JsonObject { ["resetFirst"] = resetFirst };
        if (!string.IsNullOrWhiteSpace(path)) p["path"] = path;
        if (!string.IsNullOrWhiteSpace(jsonl)) p["jsonl"] = jsonl;

        using JsonDocument doc = await CallRawAsync("monocle.replay", p, ct).ConfigureAwait(false);
        JsonElement r = doc.RootElement;
        return new RpcReplayResult(
            r.GetProperty("replayedCount").GetInt32(),
            ParseState(r.GetProperty("state")));
    }

    public async Task<RpcStateSnapshot> ResetAsync(CancellationToken ct = default)
    {
        using JsonDocument doc = await CallRawAsync("monocle.reset", null, ct).ConfigureAwait(false);
        return ParseState(doc.RootElement.GetProperty("state"));
    }

    public async Task ShutdownAsync(CancellationToken ct = default)
    {
        using JsonDocument _ = await CallRawAsync("monocle.shutdown", null, ct).ConfigureAwait(false);
    }

    public async Task<JsonDocument> CallRawAsync(string method, JsonNode? parameters, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int id = Interlocked.Increment(ref _nextId);

        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };
        if (parameters is not null)
        {
            request["params"] = parameters;
        }

        string line = request.ToJsonString();

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        string? responseLine;
        try
        {
            await _writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            responseLine = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }

        if (responseLine is null)
        {
            throw new EndOfStreamException($"Monocle RPC stream closed while waiting for response to '{method}'.");
        }

        using JsonDocument envelope = JsonDocument.Parse(responseLine);
        JsonElement root = envelope.RootElement;
        if (root.TryGetProperty("error", out JsonElement errElem) && errElem.ValueKind == JsonValueKind.Object)
        {
            int code = errElem.GetProperty("code").GetInt32();
            string msg = errElem.GetProperty("message").GetString() ?? "Unknown RPC error";
            string? data = errElem.TryGetProperty("data", out JsonElement dataElem) && dataElem.ValueKind == JsonValueKind.String
                ? dataElem.GetString()
                : null;
            throw new MonocleRpcException(code, msg, data);
        }

        if (!root.TryGetProperty("result", out JsonElement resultElem))
        {
            throw new InvalidDataException($"JSON-RPC response for '{method}' contained neither 'result' nor 'error'.");
        }

        return JsonDocument.Parse(resultElem.GetRawText());
    }

    private static RpcStateSnapshot ParseState(JsonElement s) => new(
        Mode: ParseMode(s.GetProperty("mode").GetString()!),
        ActiveHand: ParseHand(s.GetProperty("activeHand").GetString()!),
        IsCursorCaptured: s.GetProperty("isCursorCaptured").GetBoolean(),
        ShouldHideSystemCursor: s.GetProperty("shouldHideSystemCursor").GetBoolean(),
        YawDegrees: s.GetProperty("yawDegrees").GetSingle(),
        PitchDegrees: s.GetProperty("pitchDegrees").GetSingle(),
        CursorU: s.GetProperty("cursorU").GetSingle(),
        CursorV: s.GetProperty("cursorV").GetSingle(),
        FocusDistanceMeters: s.GetProperty("focusDistanceMeters").GetSingle(),
        SystemPulseRemainingSeconds: s.GetProperty("systemPulseRemainingSeconds").GetSingle(),
        IsAimModeActive: s.TryGetProperty("isAimModeActive", out JsonElement aimActiveElem) && aimActiveElem.GetBoolean(),
        AimModeBlend: s.TryGetProperty("aimModeBlend", out JsonElement aimBlendElem) ? aimBlendElem.GetSingle() : 0f,
        WindowFocused: s.GetProperty("windowFocused").GetBoolean(),
        FrameIndex: s.GetProperty("frameIndex").GetUInt64(),
        HmdPose: ParsePose(s.GetProperty("hmdPose")),
        LeftHandPose: ParsePose(s.GetProperty("leftHandPose")),
        RightHandPose: ParsePose(s.GetProperty("rightHandPose")),
        LeftTipPose: ParsePose(s.GetProperty("leftTipPose")),
        RightTipPose: ParsePose(s.GetProperty("rightTipPose")),
        LeftInput: ParseInput(s.GetProperty("leftInput")),
        RightInput: ParseInput(s.GetProperty("rightInput")),
        Telemetry: ParseTelemetry(s.GetProperty("telemetry")),
        VrPathregOverride: s.TryGetProperty("vrPathregOverride", out JsonElement vrPathElem) && vrPathElem.ValueKind == JsonValueKind.String
            ? vrPathElem.GetString()
            : null,
        IsAimModeToggled: s.TryGetProperty("isAimModeToggled", out JsonElement aimTogElem) && aimTogElem.GetBoolean(),
        IsMouseStickHeld: s.TryGetProperty("isMouseStickHeld", out JsonElement msElem) && msElem.GetBoolean(),
        IsWristRotateHeld: s.TryGetProperty("isWristRotateHeld", out JsonElement wrElem) && wrElem.GetBoolean(),
        ShowControllerOverlay: !s.TryGetProperty("showControllerOverlay", out JsonElement ovElem) || ovElem.GetBoolean(),
        RunMode: s.TryGetProperty("runMode", out JsonElement rmElem) && rmElem.ValueKind == JsonValueKind.String
            ? ParseRunMode(rmElem.GetString()!)
            : MonocleRunMode.Experience,
        DisplayWidth: s.TryGetProperty("displayWidth", out JsonElement dwElem) ? dwElem.GetInt32() : 1920,
        DisplayHeight: s.TryGetProperty("displayHeight", out JsonElement dhElem) ? dhElem.GetInt32() : 1080,
        DisplayHz: s.TryGetProperty("displayHz", out JsonElement dhzElem) ? dhzElem.GetSingle() : 144f,
        PerfProfileActive: s.TryGetProperty("perfProfileActive", out JsonElement ppElem) && ppElem.GetBoolean());

    private static RpcPose ParsePose(JsonElement e) => new(
        Position: ParseVector3(e.GetProperty("position")),
        Rotation: ParseQuaternion(e.GetProperty("rotation")),
        LinearVelocity: ParseVector3(e.GetProperty("linearVelocity")),
        AngularVelocity: ParseVector3(e.GetProperty("angularVelocity")),
        Connected: e.GetProperty("connected").GetBoolean());

    private static ControllerInputState ParseInput(JsonElement e)
    {
        JsonElement curls = e.GetProperty("fingerCurls");
        var fingerCurls = new FingerCurls(
            Thumb: curls[0].GetSingle(),
            Index: curls[1].GetSingle(),
            Middle: curls[2].GetSingle(),
            Ring: curls[3].GetSingle(),
            Pinky: curls[4].GetSingle(),
            Explicit: e.GetProperty("explicitFingerCurls").GetBoolean());

        return new ControllerInputState(
            Trigger: e.GetProperty("trigger").GetSingle(),
            Grip: e.GetProperty("grip").GetSingle(),
            JoystickX: e.GetProperty("joystickX").GetSingle(),
            JoystickY: e.GetProperty("joystickY").GetSingle(),
            SystemClick: e.GetProperty("systemClick").GetBoolean(),
            MenuClick: e.GetProperty("menuClick").GetBoolean(),
            PrimaryClick: e.GetProperty("primaryClick").GetBoolean(),
            SecondaryClick: e.GetProperty("secondaryClick").GetBoolean(),
            JoystickClick: e.GetProperty("joystickClick").GetBoolean(),
            TriggerClick: e.GetProperty("triggerClick").GetBoolean(),
            GripClick: e.GetProperty("gripClick").GetBoolean(),
            ThumbRestTouch: e.GetProperty("thumbRestTouch").GetBoolean(),
            TriggerTouch: e.GetProperty("triggerTouch").GetBoolean(),
            GripTouch: e.GetProperty("gripTouch").GetBoolean(),
            PrimaryTouch: e.GetProperty("primaryTouch").GetBoolean(),
            SecondaryTouch: e.GetProperty("secondaryTouch").GetBoolean(),
            JoystickTouch: e.GetProperty("joystickTouch").GetBoolean(),
            FingerCurls: fingerCurls);
    }

    private static RpcTelemetry ParseTelemetry(JsonElement e) => new(
        PresentFrameCount: e.GetProperty("presentFrameCount").GetUInt64(),
        VsyncFrameCount: e.GetProperty("vsyncFrameCount").GetUInt64(),
        SharedTextureHandle: e.GetProperty("sharedTextureHandle").GetUInt64(),
        TextureWidth: e.GetProperty("textureWidth").GetInt32(),
        TextureHeight: e.GetProperty("textureHeight").GetInt32(),
        EyeWidth: e.GetProperty("eyeWidth").GetInt32(),
        EyeHeight: e.GetProperty("eyeHeight").GetInt32(),
        RefreshRateHz: e.GetProperty("refreshRateHz").GetSingle(),
        HorizontalFovDegrees: e.GetProperty("horizontalFovDegrees").GetSingle(),
        DriverActive: e.GetProperty("driverActive").GetBoolean(),
        HapticWriteIndex: e.GetProperty("hapticWriteIndex").GetUInt64());

    private static HapticVibrationEvent ParseHapticEvent(JsonElement e) => new(
        Sequence: e.GetProperty("sequence").GetUInt64(),
        TimestampUs: e.GetProperty("timestampUs").GetUInt64(),
        Hand: ParseHand(e.GetProperty("hand").GetString()!),
        DurationSeconds: e.GetProperty("durationSeconds").GetSingle(),
        FrequencyHz: e.GetProperty("frequencyHz").GetSingle(),
        Amplitude: e.GetProperty("amplitude").GetSingle());

    private static Vector3 ParseVector3(JsonElement arr) =>
        new(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle());

    private static Quaternion ParseQuaternion(JsonElement arr) =>
        new(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle(), arr[3].GetSingle());

    private static InteractionMode ParseMode(string s) =>
        s.Equals("pointer", StringComparison.OrdinalIgnoreCase) ? InteractionMode.Pointer : InteractionMode.Fps;

    private static MonocleRunMode ParseRunMode(string s) =>
        s.Equals("test", StringComparison.OrdinalIgnoreCase) ? MonocleRunMode.Test : MonocleRunMode.Experience;

    private static RpcCaptureBurstResult ParseCaptureBurst(JsonElement e)
    {
        var spikes = new List<int>();
        foreach (JsonElement idx in e.GetProperty("spikeFrameIndices").EnumerateArray())
        {
            spikes.Add(idx.GetInt32());
        }

        var frames = new List<CaptureBurstFrameTelemetry>();
        foreach (JsonElement f in e.GetProperty("frames").EnumerateArray())
        {
            string? savedPath = f.TryGetProperty("savedPngPath", out JsonElement sp) && sp.ValueKind == JsonValueKind.String
                ? sp.GetString()
                : null;
            frames.Add(new CaptureBurstFrameTelemetry(
                FrameIndex: f.GetProperty("frameIndex").GetInt32(),
                TimestampUs: f.GetProperty("timestampUs").GetUInt64(),
                MeanLuma: f.GetProperty("meanLuma").GetDouble(),
                InterFrameMad: f.GetProperty("interFrameMad").GetDouble(),
                IsBlackFrame: f.GetProperty("isBlackFrame").GetBoolean(),
                IsSpikeFrame: f.GetProperty("isSpikeFrame").GetBoolean(),
                RoiBorderAlphaNonZeroCount: f.GetProperty("roiBorderAlphaNonZeroCount").GetInt32(),
                HmdPose: ParsePose(f.GetProperty("hmdPose")).ToPose(),
                LeftHandPose: ParsePose(f.GetProperty("leftHandPose")).ToPose(),
                RightHandPose: ParsePose(f.GetProperty("rightHandPose")).ToPose(),
                SavedPngPath: savedPath));
        }

        return new RpcCaptureBurstResult(
            FramesCaptured: e.GetProperty("framesCaptured").GetInt32(),
            BlackFrameCount: e.GetProperty("blackFrameCount").GetInt32(),
            MaxInterFrameMad: e.GetProperty("maxInterFrameMad").GetDouble(),
            P95InterFrameMad: e.GetProperty("p95InterFrameMad").GetDouble(),
            SpikeFrameIndices: spikes,
            RoiBorderAlphaNonZeroCount: e.GetProperty("roiBorderAlphaNonZeroCount").GetInt32(),
            Frames: frames);
    }

    private static SceneHandInputSample ParseSceneHandSample(JsonElement e)
    {
        JsonElement curls = e.GetProperty("fingerCurls");
        return new SceneHandInputSample(
            TriggerPull: e.GetProperty("triggerPull").GetSingle(),
            TriggerClick: e.GetProperty("triggerClick").GetBoolean(),
            TriggerTouch: e.GetProperty("triggerTouch").GetBoolean(),
            GripPull: e.GetProperty("gripPull").GetSingle(),
            GripClick: e.GetProperty("gripClick").GetBoolean(),
            GripTouch: e.GetProperty("gripTouch").GetBoolean(),
            JoystickX: e.GetProperty("joystickX").GetSingle(),
            JoystickY: e.GetProperty("joystickY").GetSingle(),
            JoystickClick: e.GetProperty("joystickClick").GetBoolean(),
            JoystickTouch: e.GetProperty("joystickTouch").GetBoolean(),
            PrimaryClick: e.GetProperty("primaryClick").GetBoolean(),
            PrimaryTouch: e.GetProperty("primaryTouch").GetBoolean(),
            SecondaryClick: e.GetProperty("secondaryClick").GetBoolean(),
            SecondaryTouch: e.GetProperty("secondaryTouch").GetBoolean(),
            MenuClick: e.GetProperty("menuClick").GetBoolean(),
            SystemClick: e.GetProperty("systemClick").GetBoolean(),
            ThumbRestTouch: e.GetProperty("thumbRestTouch").GetBoolean(),
            ThumbCurl: curls[0].GetSingle(),
            IndexCurl: curls[1].GetSingle(),
            MiddleCurl: curls[2].GetSingle(),
            RingCurl: curls[3].GetSingle(),
            PinkyCurl: curls[4].GetSingle());
    }

    private static SceneHandDeltaSummary ParseSceneHandDelta(JsonElement e) => new(
        MaxTriggerPullDelta: e.GetProperty("maxTriggerPullDelta").GetSingle(),
        MaxGripPullDelta: e.GetProperty("maxGripPullDelta").GetSingle(),
        MaxJoystickDelta: e.GetProperty("maxJoystickDelta").GetSingle(),
        MaxFingerCurlDelta: e.GetProperty("maxFingerCurlDelta").GetSingle(),
        MaxDelta: e.GetProperty("maxDelta").GetSingle(),
        BooleanTransitions: e.GetProperty("booleanTransitions").GetInt32(),
        AnyActivity: e.GetProperty("anyActivity").GetBoolean());

    private static JsonObject SerializePoseObject(Pose p) => new()
    {
        ["position"] = new JsonArray(p.Position.X, p.Position.Y, p.Position.Z),
        ["rotation"] = new JsonArray(p.Rotation.X, p.Rotation.Y, p.Rotation.Z, p.Rotation.W),
        ["connected"] = p.Connected,
    };

    private static JsonObject SerializeInputObject(ControllerInputState input)
    {
        var obj = new JsonObject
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
        };
        if (input.FingerCurls.Explicit)
        {
            obj["fingerCurls"] = new JsonArray(
                input.FingerCurls.Thumb,
                input.FingerCurls.Index,
                input.FingerCurls.Middle,
                input.FingerCurls.Ring,
                input.FingerCurls.Pinky);
        }
        return obj;
    }

    private static PerfSimulationProfile ParsePerfProfile(JsonElement e) => new(
        SceneGpuLoadMs: e.GetProperty("sceneGpuLoadMs").GetDouble(),
        VramReservationMb: e.GetProperty("vramReservationMb").GetInt32(),
        CpuContentionThreads: e.GetProperty("cpuContentionThreads").GetInt32(),
        CpuContentionDuty: e.GetProperty("cpuContentionDuty").GetDouble(),
        FrameDropEveryN: e.GetProperty("frameDropEveryN").GetInt32(),
        ExtraFrameDelayMs: e.GetProperty("extraFrameDelayMs").GetDouble());

    private static PerfTelemetrySnapshot ParsePerfTelemetry(JsonElement e) => new(
        SampleCount: e.GetProperty("sampleCount").GetInt32(),
        WindowSeconds: e.GetProperty("windowSeconds").GetDouble(),
        TargetHz: e.GetProperty("targetHz").GetDouble(),
        EffectiveFps: e.GetProperty("effectiveFps").GetDouble(),
        FrameIntervalAvgMs: e.GetProperty("frameIntervalAvgMs").GetDouble(),
        FrameIntervalP50Ms: e.GetProperty("frameIntervalP50Ms").GetDouble(),
        FrameIntervalP95Ms: e.GetProperty("frameIntervalP95Ms").GetDouble(),
        FrameIntervalP99Ms: e.GetProperty("frameIntervalP99Ms").GetDouble(),
        FrameIntervalMaxMs: e.GetProperty("frameIntervalMaxMs").GetDouble(),
        OverBudgetFrameCount: e.GetProperty("overBudgetFrameCount").GetInt32(),
        Over2xBudgetFrameCount: e.GetProperty("over2xBudgetFrameCount").GetInt32(),
        SceneGpuAvgMs: e.GetProperty("sceneGpuAvgMs").GetDouble(),
        SceneGpuP95Ms: e.GetProperty("sceneGpuP95Ms").GetDouble(),
        SceneGpuMaxMs: e.GetProperty("sceneGpuMaxMs").GetDouble(),
        DroppedFrameCount: e.GetProperty("droppedFrameCount").GetInt32(),
        ReprojectionRatio: e.GetProperty("reprojectionRatio").GetDouble(),
        ActiveProfile: ParsePerfProfile(e.GetProperty("activeProfile")),
        DisplayWidth: e.GetProperty("displayWidth").GetInt32(),
        DisplayHeight: e.GetProperty("displayHeight").GetInt32(),
        HostPrivateBytes: e.GetProperty("hostPrivateBytes").GetInt64(),
        HostWorkingSetBytes: e.GetProperty("hostWorkingSetBytes").GetInt64(),
        HostHandleCount: e.GetProperty("hostHandleCount").GetInt32());

    private static HandSide ParseHand(string s) =>
        s.Equals("left", StringComparison.OrdinalIgnoreCase) ? HandSide.Left : HandSide.Right;

    private static string FormatHand(HandSide h) => h == HandSide.Left ? "left" : "right";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _writer.Dispose();
        _reader.Dispose();
        if (!_leaveOpen)
        {
            _writeStream.Dispose();
            if (!ReferenceEquals(_readStream, _writeStream))
            {
                _readStream.Dispose();
            }
        }
        _ioLock.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _writer.DisposeAsync().ConfigureAwait(false);
        _reader.Dispose();
        if (!_leaveOpen)
        {
            await _writeStream.DisposeAsync().ConfigureAwait(false);
            if (!ReferenceEquals(_readStream, _writeStream))
            {
                await _readStream.DisposeAsync().ConfigureAwait(false);
            }
        }
        _ioLock.Dispose();
    }
}
