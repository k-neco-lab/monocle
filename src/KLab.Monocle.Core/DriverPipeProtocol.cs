using System.Globalization;
using System.IO.Pipes;
using System.Text;

namespace KLab.Monocle.Core;

public readonly record struct DriverPresentInfo(
    ulong SharedTextureHandle,
    ulong FrameCount,
    int BackbufferWidth,
    int BackbufferHeight,
    int EyeWidth,
    int EyeHeight,
    float HorizontalFovDegrees);

public readonly record struct DriverStatusInfo(
    uint HmdObjectId,
    bool HmdConnected,
    uint LeftObjectId,
    bool LeftConnected,
    uint RightObjectId,
    bool RightConnected,
    int EyeWidth,
    int EyeHeight,
    float HorizontalFovDegrees);

/// <summary>
/// Serialization and parsing for the Monocle OpenVR driver named-pipe text protocol.
/// </summary>
public static class DriverPipeProtocol
{
    public const string DefaultPipeName = "monocle-driver";
    public const string PipeEnvVar = "MONOCLE_DRIVER_PIPE";

    public static string NormalizePipeName(string? nameOrFullPath)
    {
        string raw = string.IsNullOrWhiteSpace(nameOrFullPath) ? DefaultPipeName : nameOrFullPath.Trim();
        const string prefix = @"\\.\pipe\";
        if (raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return raw[prefix.Length..];
        }
        return raw;
    }

    public static string ToFullWindowsPipePath(string? nameOrFullPath) =>
        @"\\.\pipe\" + NormalizePipeName(nameOrFullPath);

    public static string FormatPose(string target, Pose pose) =>
        string.Format(
            CultureInfo.InvariantCulture,
            "POSE {0} {1:R} {2:R} {3:R} {4:R} {5:R} {6:R} {7:R} {8}",
            target,
            pose.Position.X, pose.Position.Y, pose.Position.Z,
            pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W,
            pose.Connected ? 1 : 0);

    public static string FormatFrame(
        Pose hmd,
        Pose left,
        Pose right,
        ControllerInputState leftInput,
        ControllerInputState rightInput) =>
        string.Format(
            CultureInfo.InvariantCulture,
            "FRAME {0:F5} {1:F5} {2:F5} {3:F5} {4:F5} {5:F5} {6:F5} " +
            "{7:F5} {8:F5} {9:F5} {10:F5} {11:F5} {12:F5} {13:F5} " +
            "{14:F5} {15:F5} {16:F5} {17:F5} {18:F5} {19:F5} {20:F5} " +
            "{21:F4} {22:F4} {23:F4} {24:F4} {25:F4} {26:F4} {27:F4} {28:F4}",
            hmd.Position.X, hmd.Position.Y, hmd.Position.Z, hmd.Rotation.X, hmd.Rotation.Y, hmd.Rotation.Z, hmd.Rotation.W,
            left.Position.X, left.Position.Y, left.Position.Z, left.Rotation.X, left.Rotation.Y, left.Rotation.Z, left.Rotation.W,
            right.Position.X, right.Position.Y, right.Position.Z, right.Rotation.X, right.Rotation.Y, right.Rotation.Z, right.Rotation.W,
            leftInput.Trigger, leftInput.Grip, leftInput.JoystickX, leftInput.JoystickY,
            rightInput.Trigger, rightInput.Grip, rightInput.JoystickX, rightInput.JoystickY);

    public static string FormatBool(string target, string componentPath, bool value) =>
        $"BOOL {target} {componentPath} {(value ? 1 : 0)}";

    public static string FormatScalar(string target, string componentPath, float value) =>
        string.Format(CultureInfo.InvariantCulture, "SCALAR {0} {1} {2:F4}", target, componentPath, value);

    public static string FormatConnect(string target, bool connected) =>
        $"CONNECT {target} {(connected ? 1 : 0)}";

    public static bool TryParsePresentLine(string line, out DriverPresentInfo info)
    {
        info = default;
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        string trimmed = line.Trim();
        if (!trimmed.StartsWith("OK ", StringComparison.Ordinal) &&
            !trimmed.StartsWith("EVENT PRESENT ", StringComparison.Ordinal))
        {
            return false;
        }

        ulong handle = 0;
        ulong frames = 0;
        int width = 3840;
        int height = 1080;
        int eyeWidth = 1920;
        int eyeHeight = 1080;
        float hfov = 100f;
        bool hasHandle = false;

        foreach (string token in trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = token.IndexOf('=');
            if (eq <= 0 || eq >= token.Length - 1) continue;
            string key = token[..eq];
            string val = token[(eq + 1)..];
            switch (key)
            {
                case "handle":
                    hasHandle = ulong.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out handle);
                    break;
                case "frames":
                    ulong.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out frames);
                    break;
                case "width":
                    int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out width);
                    break;
                case "height":
                    int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
                    break;
                case "eye_width":
                    int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out eyeWidth);
                    break;
                case "eye_height":
                    int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out eyeHeight);
                    break;
                case "hfov":
                    float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out hfov);
                    break;
            }
        }

        if (!hasHandle)
        {
            return false;
        }

        info = new DriverPresentInfo(handle, frames, width, height, eyeWidth, eyeHeight, hfov);
        return true;
    }

    public static bool TryParseStatusLine(string line, out DriverStatusInfo info)
    {
        info = default;
        if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("OK ", StringComparison.Ordinal))
        {
            return false;
        }

        uint hmdId = uint.MaxValue, leftId = uint.MaxValue, rightId = uint.MaxValue;
        bool hmdConn = false, leftConn = false, rightConn = false;
        int eyeW = 1920, eyeH = 1080;
        float hfov = 100f;
        bool hasHmd = false;

        foreach (string token in line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = token.IndexOf('=');
            if (eq <= 0 || eq >= token.Length - 1) continue;
            string key = token[..eq];
            string val = token[(eq + 1)..];
            switch (key)
            {
                case "hmd":
                    hasHmd = TryParseDevicePair(val, out hmdId, out hmdConn);
                    break;
                case "left":
                    TryParseDevicePair(val, out leftId, out leftConn);
                    break;
                case "right":
                    TryParseDevicePair(val, out rightId, out rightConn);
                    break;
                case "width":
                    int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out eyeW);
                    break;
                case "height":
                    int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out eyeH);
                    break;
                case "hfov":
                    float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out hfov);
                    break;
            }
        }

        if (!hasHmd) return false;
        info = new DriverStatusInfo(hmdId, hmdConn, leftId, leftConn, rightId, rightConn, eyeW, eyeH, hfov);
        return true;
    }

    private static bool TryParseDevicePair(string val, out uint id, out bool connected)
    {
        id = uint.MaxValue;
        connected = false;
        int colon = val.IndexOf(':');
        if (colon <= 0 || colon >= val.Length - 1) return false;
        if (!uint.TryParse(val[..colon], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) return false;
        connected = val[(colon + 1)..] != "0";
        return true;
    }
}

/// <summary>
/// Thread-safe client for sending high-frequency poses/inputs to the Monocle OpenVR driver
/// and querying shared virtual-display texture handles.
/// </summary>
public sealed class DriverPipeClient : IDisposable
{
    private readonly string _pipeName;
    private readonly object _sync = new();
    private NamedPipeClientStream? _stream;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private ControllerInputState _lastLeftButtons = ControllerInputState.Empty;
    private ControllerInputState _lastRightButtons = ControllerInputState.Empty;
    private bool _disposed;

    public DriverPipeClient(string? pipeName = null)
    {
        string? envPipe = Environment.GetEnvironmentVariable(DriverPipeProtocol.PipeEnvVar);
        _pipeName = DriverPipeProtocol.NormalizePipeName(pipeName ?? envPipe);
    }

    public string PipeName => _pipeName;

    public bool IsConnected
    {
        get
        {
            lock (_sync)
            {
                return _stream is { IsConnected: true };
            }
        }
    }

    public bool TryConnect(int timeoutMs = 100)
    {
        lock (_sync)
        {
            if (_disposed) return false;
            if (_stream is { IsConnected: true }) return true;

            DisconnectLocked();
            try
            {
                var stream = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.None);
                stream.Connect(timeoutMs);
                _stream = stream;
                _reader = new StreamReader(stream, Encoding.ASCII, false, 2048, leaveOpen: true);
                _writer = new StreamWriter(stream, Encoding.ASCII, 2048, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
                return true;
            }
            catch
            {
                DisconnectLocked();
                return false;
            }
        }
    }

    public string? SendCommand(string command)
    {
        lock (_sync)
        {
            if (_disposed || _stream is not { IsConnected: true } || _writer is null || _reader is null)
            {
                return null;
            }

            try
            {
                _writer.WriteLine(command);
                return _reader.ReadLine();
            }
            catch
            {
                DisconnectLocked();
                return null;
            }
        }
    }

    public bool TryPushSnapshot(MonocleSnapshot snapshot, out DriverPresentInfo presentInfo)
    {
        presentInfo = default;
        lock (_sync)
        {
            if (_disposed || _stream is not { IsConnected: true } || _writer is null || _reader is null)
            {
                return false;
            }

            try
            {
                // Push edge-triggered discrete buttons only on change to keep traffic minimal.
                SyncDiscreteButtonsLocked("left", _lastLeftButtons, snapshot.LeftInput);
                SyncDiscreteButtonsLocked("right", _lastRightButtons, snapshot.RightInput);
                _lastLeftButtons = snapshot.LeftInput;
                _lastRightButtons = snapshot.RightInput;

                string frameCmd = DriverPipeProtocol.FormatFrame(
                    snapshot.HmdPose,
                    snapshot.LeftHandPose,
                    snapshot.RightHandPose,
                    snapshot.LeftInput,
                    snapshot.RightInput);

                _writer.WriteLine(frameCmd);
                string? resp = _reader.ReadLine();
                return resp is not null && DriverPipeProtocol.TryParsePresentLine(resp, out presentInfo);
            }
            catch
            {
                DisconnectLocked();
                return false;
            }
        }
    }

    private void SyncDiscreteButtonsLocked(string hand, ControllerInputState prev, ControllerInputState curr)
    {
        if (prev.SystemClick != curr.SystemClick)
            SendNoThrowLocked(DriverPipeProtocol.FormatBool(hand, "/input/system/click", curr.SystemClick));
        if (prev.MenuClick != curr.MenuClick)
            SendNoThrowLocked(DriverPipeProtocol.FormatBool(hand, "/input/menu/click", curr.MenuClick));
        if (prev.JoystickClick != curr.JoystickClick)
            SendNoThrowLocked(DriverPipeProtocol.FormatBool(hand, "/input/joystick/click", curr.JoystickClick));

        string primaryPath = hand == "left" ? "/input/x/click" : "/input/a/click";
        string secondaryPath = hand == "left" ? "/input/y/click" : "/input/b/click";
        if (prev.PrimaryClick != curr.PrimaryClick)
            SendNoThrowLocked(DriverPipeProtocol.FormatBool(hand, primaryPath, curr.PrimaryClick));
        if (prev.SecondaryClick != curr.SecondaryClick)
            SendNoThrowLocked(DriverPipeProtocol.FormatBool(hand, secondaryPath, curr.SecondaryClick));
    }

    private void SendNoThrowLocked(string cmd)
    {
        _writer!.WriteLine(cmd);
        _ = _reader!.ReadLine();
    }

    public bool TryQueryPresentHandle(out DriverPresentInfo info)
    {
        info = default;
        string? resp = SendCommand("PRESENT_HANDLE");
        return resp is not null && DriverPipeProtocol.TryParsePresentLine(resp, out info);
    }

    public bool TryQueryStatus(out DriverStatusInfo status)
    {
        status = default;
        string? resp = SendCommand("STATUS");
        return resp is not null && DriverPipeProtocol.TryParseStatusLine(resp, out status);
    }

    private void DisconnectLocked()
    {
        _writer?.Dispose();
        _reader?.Dispose();
        _stream?.Dispose();
        _writer = null;
        _reader = null;
        _stream = null;
        _lastLeftButtons = ControllerInputState.Empty;
        _lastRightButtons = ControllerInputState.Empty;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            DisconnectLocked();
        }
    }
}
