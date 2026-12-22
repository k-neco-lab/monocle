using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using KLab.Monocle.App;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV81VrChatLiveFixesTests
{
    private const float IpdMeters = 0.064f;

    private static MonocleInputController CreateActiveController(DisplayConfig? config = null)
    {
        var ctrl = new MonocleInputController(config ?? (DisplayConfig.DefaultWidescreen with { IpdMeters = IpdMeters }));
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        return ctrl;
    }

    private static float PointToRayDistance(Vector3 point, Vector3 rayOrigin, Vector3 rayDir)
    {
        Vector3 dir = Vector3.Normalize(rayDir);
        Vector3 v = point - rayOrigin;
        float t = MathF.Max(0f, Vector3.Dot(v, dir));
        Vector3 closest = rayOrigin + dir * t;
        return Vector3.Distance(point, closest);
    }

    [Theory]
    [InlineData(HandSide.Left, 0f, 0f, 0f)]
    [InlineData(HandSide.Right, 0f, 0f, 0f)]
    [InlineData(HandSide.Left, 35f, -22f, 12f)]
    [InlineData(HandSide.Right, -110f, 18f, -15f)]
    [InlineData(HandSide.Left, 165f, -40f, 25f)]
    [InlineData(HandSide.Right, -45f, 30f, -8f)]
    public void TipPoseSolver_RoundTripAccuracyUnder1e5(
        HandSide hand,
        float yawDeg,
        float pitchDeg,
        float rollDeg)
    {
        ControllerProfileOffset profile = ControllerProfileOffsets.OculusTouch;

        Assert.Equal(-37.4f, ControllerProfileOffsets.OculusTouchTipPitchDegrees, precision: 4);
        Pose local = profile.GetTipLocalPose(hand);
        float expectedX = hand == HandSide.Left ? +0.016694f : -0.016694f;
        Assert.Equal(expectedX, local.Position.X, precision: 5);
        Assert.Equal(-0.02522f, local.Position.Y, precision: 5);
        Assert.Equal(+0.024687f, local.Position.Z, precision: 5);

        Quaternion desiredRot = MonocleProjection.CreateRotationFromYawPitch(yawDeg, pitchDeg, rollDeg);
        var desiredTip = new Pose(
            Position: new Vector3(0.42f, 1.38f, -0.73f),
            Rotation: desiredRot,
            Connected: true);

        Pose solvedRoot = profile.SolveRootPoseFromTipPose(desiredTip, hand);
        Pose recoveredTip = profile.GetTipWorldPose(solvedRoot, hand);

        float posErr = Vector3.Distance(recoveredTip.Position, desiredTip.Position);
        float fwdErr = Vector3.Distance(recoveredTip.Forward, desiredTip.Forward);
        float quatDot = MathF.Abs(Quaternion.Dot(recoveredTip.Rotation, desiredTip.Rotation));

        Assert.True(posErr < 1e-5f, $"TipPose position round-trip error {posErr:E3} >= 1e-5m");
        Assert.True(fwdErr < 1e-5f, $"TipPose forward round-trip error {fwdErr:E3} >= 1e-5");
        Assert.True(quatDot > 1f - 1e-5f, $"TipPose quaternion dot {quatDot:F8} < 1 - 1e-5");
    }

    [Theory]
    [InlineData(HandSide.Right, 0.25f, 0.30f)]
    [InlineData(HandSide.Right, 0.78f, 0.68f)]
    [InlineData(HandSide.Left, 0.32f, 0.72f)]
    [InlineData(HandSide.Left, 0.80f, 0.22f)]
    public void PointerModeRpc_CoaxialZeroParallaxAtNearAndFarDepths_AndScrollDoesNotShiftHandDepth(
        HandSide activeHand,
        float targetU,
        float targetV)
    {
        const float dt = 1f / 90f;
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen with { IpdMeters = IpdMeters };
        MonocleInputController ctrl = CreateActiveController(cfg);
        ctrl.SetActiveHand(activeHand);
        ctrl.SetHmdPose(new Vector3(-0.2f, 1.62f, 0.35f), yawDegrees: 28f, pitchDegrees: -11f);
        ctrl.SetFocusDistance(2.0f);

        ctrl.SetMode(InteractionMode.Pointer);
        ctrl.SetPointerNormalized(targetU, targetV);

        MonocleSnapshot snap = ctrl.Step(dt, KeyMoveState.Empty);
        Pose activeRoot = activeHand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
        Pose pointer = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(activeRoot, activeHand);
        Ray3D eyeRay = MonocleProjection.UnprojectNormalizedToWorldRay(
            snap.CursorU,
            snap.CursorV,
            snap.HmdPose,
            cfg,
            EyeSide.Left);

        Vector3 expectedBaseOffset = activeHand == HandSide.Left
            ? MonocleInputController.RpcLeftHandPointerOffset
            : MonocleInputController.RpcRightHandPointerOffset;
        Assert.True(Vector3.Distance(pointer.Position, eyeRay.Origin) >= 0.22f);

        foreach (float depth in new[] { 0.60f, 5.0f })
        {
            ctrl.SetFocusDistance(depth);
            MonocleSnapshot depthSnap = ctrl.Step(dt, KeyMoveState.Empty);
            Pose depthRoot = activeHand == HandSide.Left ? depthSnap.LeftHandPose : depthSnap.RightHandPose;
            Pose depthPointer = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(depthRoot, activeHand);
            Vector3 targetPoint = eyeRay.PointAt(depth);
            float transverseErr = PointToRayDistance(targetPoint, depthPointer.Position, depthPointer.Forward);
            Assert.True(
                transverseErr < 1e-4f,
                $"Hand={activeHand} depth={depth}m transverse error {transverseErr:E3}m >= 0.1mm");
        }

        // Scroll wheel drives joystick scroll impulse without shifting hand depth
        ctrl.SetFocusDistance(2.0f);
        ctrl.ApplyMouseWheel(wheelNotches: 5f, ctrlHeld: false);
        MonocleSnapshot afterScroll = ctrl.Step(dt, KeyMoveState.Empty);
        Pose afterScrollRoot = activeHand == HandSide.Left ? afterScroll.LeftHandPose : afterScroll.RightHandPose;
        Pose afterScrollPointer = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(afterScrollRoot, activeHand);
        Vector3 afterScrollLocal = Vector3.Transform(
            afterScrollPointer.Position - afterScroll.HmdPose.Position,
            Quaternion.Conjugate(afterScroll.HmdPose.Rotation));

        Assert.Equal(expectedBaseOffset.X, afterScrollLocal.X, precision: 3);
        Assert.Equal(expectedBaseOffset.Y, afterScrollLocal.Y, precision: 3);
        Assert.Equal(expectedBaseOffset.Z, afterScrollLocal.Z, precision: 3);
        float scrollErr = PointToRayDistance(eyeRay.PointAt(2.0f), afterScrollPointer.Position, afterScrollPointer.Forward);
        Assert.True(scrollErr < 1e-4f, $"Pointer ray error after scroll was {scrollErr:E3}m >= 0.1mm");
    }

    [Theory]
    [InlineData(HandSide.Right)]
    [InlineData(HandSide.Left)]
    public void Scheme1LookMode_NearFocusClampPreventsRayFlipAtHighVergence(HandSide activeHand)
    {
        const float dt = 1f / 90f;
        MonocleInputController ctrl = CreateActiveController();
        ctrl.SetActiveHand(activeHand);
        ctrl.SetHmdPose(new Vector3(0f, 1.65f, 0f), yawDegrees: 15f, pitchDegrees: -5f);

        // Simulate extreme vergence (10.0 = 0.10m focus distance, behind hand's default depthZ ~ -0.38m)
        ctrl.SetFocusDistance(0.10f);
        MonocleSnapshot snap = ctrl.Step(dt, KeyMoveState.Empty);
        Pose activeRoot = activeHand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
        Pose pointer = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(activeRoot, activeHand);

        // Without the focusDist >= -depthZ + 0.20f clamp, pointer.Forward would flip backward (< 0 dot HMD forward)
        float forwardDot = Vector3.Dot(Vector3.Normalize(pointer.Forward), Vector3.Normalize(snap.HmdPose.Forward));
        Assert.True(
            forwardDot > 0.5f,
            $"Expected near-focus clamp to keep pointer ray facing forward at 0.10m focus, got dot={forwardDot:F4}");
    }

    [Fact]
    public void SteamVrCalloutDismisser_BuildsExactProtocolFrames()
    {
        Assert.Equal("mailbox_open monocle/test_1", SteamVrCalloutDismisser.BuildOpenMailboxFrame("monocle/test_1"));
        Assert.Equal(
            "mailbox_send binding_callouts/main {\"type\":\"cancel_binding_callouts\",\"app_key\":\"openvr.component.vrcompositor\"}",
            SteamVrCalloutDismisser.BuildCancelCalloutsFrame());
        Assert.Equal("websocket_close", SteamVrCalloutDismisser.CloseWebSocketFrame);
    }

    [Fact]
    public async Task SteamVrCalloutDismisser_ClosedPort_FinishesSilentlyWithinTimeout()
    {
        // Reserve and immediately release an ephemeral port so nothing is listening on it
        int unusedPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            unusedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        var sw = Stopwatch.StartNew();
        bool result = await SteamVrCalloutDismisser.TryDismissAsync(
            endpoint: new Uri($"ws://127.0.0.1:{unusedPort}"),
            timeout: TimeSpan.FromMilliseconds(500));
        sw.Stop();

        Assert.False(result);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Closed-port dismiss took too long: {sw.Elapsed}");
    }

    [Fact]
    public async Task SteamVrCalloutDismisser_LoopbackWebSocketServer_ReceivesOriginAndExactFramesInOrder()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        string? capturedOrigin = null;
        var receivedFrames = new List<string>();

        Task serverTask = Task.Run(async () =>
        {
            using TcpClient client = await listener.AcceptTcpClientAsync(cts.Token);
            using NetworkStream stream = client.GetStream();

            // 1. Read HTTP WebSocket upgrade request headers
            string requestText = await ReadHttpRequestHeadersAsync(stream, cts.Token);
            string? secKey = null;
            foreach (string rawLine in requestText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            {
                if (rawLine.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase))
                {
                    capturedOrigin = rawLine["Origin:".Length..].Trim();
                }
                else if (rawLine.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                {
                    secKey = rawLine["Sec-WebSocket-Key:".Length..].Trim();
                }
            }

            Assert.False(string.IsNullOrEmpty(secKey));
            string accept = Convert.ToBase64String(
                SHA1.HashData(Encoding.ASCII.GetBytes(secKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));

            string response =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cts.Token);
            await stream.FlushAsync(cts.Token);

            // 2. Read RFC6455 client frames until Close (opcode 0x8) or 3 text frames received
            while (receivedFrames.Count < 3)
            {
                (byte opcode, string? text) = await ReadClientWebSocketFrameAsync(stream, cts.Token);
                if (opcode == 0x8)
                {
                    break;
                }

                if (opcode == 0x1 && text is not null)
                {
                    receivedFrames.Add(text);
                }
            }
        }, cts.Token);

        bool dismissed = await SteamVrCalloutDismisser.TryDismissAsync(
            endpoint: new Uri($"ws://127.0.0.1:{port}"),
            timeout: TimeSpan.FromSeconds(3),
            cancellationToken: cts.Token);

        await serverTask;

        Assert.True(dismissed);
        Assert.Equal($"http://127.0.0.1:{port}", capturedOrigin);
        Assert.Equal(3, receivedFrames.Count);
        Assert.StartsWith("mailbox_open monocle/callout_dismisser_", receivedFrames[0], StringComparison.Ordinal);
        Assert.Equal(
            "mailbox_send binding_callouts/main {\"type\":\"cancel_binding_callouts\",\"app_key\":\"openvr.component.vrcompositor\"}",
            receivedFrames[1]);
        Assert.Equal("websocket_close", receivedFrames[2]);
    }

    private static async Task<string> ReadHttpRequestHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read == 0)
            {
                break;
            }

            total += read;
            string current = Encoding.ASCII.GetString(buffer, 0, total);
            if (current.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                return current;
            }
        }

        return Encoding.ASCII.GetString(buffer, 0, total);
    }

    private static async Task<(byte Opcode, string? Text)> ReadClientWebSocketFrameAsync(
        NetworkStream stream,
        CancellationToken ct)
    {
        byte[] header = new byte[2];
        await ReadExactAsync(stream, header, ct);
        byte opcode = (byte)(header[0] & 0x0F);
        bool masked = (header[1] & 0x80) != 0;
        long payloadLen = header[1] & 0x7F;

        if (payloadLen == 126)
        {
            byte[] ext = new byte[2];
            await ReadExactAsync(stream, ext, ct);
            payloadLen = (ext[0] << 8) | ext[1];
        }
        else if (payloadLen == 127)
        {
            byte[] ext = new byte[8];
            await ReadExactAsync(stream, ext, ct);
            payloadLen = 0;
            for (int i = 0; i < 8; i++)
            {
                payloadLen = (payloadLen << 8) | ext[i];
            }
        }

        byte[] maskKey = new byte[4];
        if (masked)
        {
            await ReadExactAsync(stream, maskKey, ct);
        }

        byte[] payload = new byte[payloadLen];
        if (payloadLen > 0)
        {
            await ReadExactAsync(stream, payload, ct);
            if (masked)
            {
                for (int i = 0; i < payload.Length; i++)
                {
                    payload[i] ^= maskKey[i % 4];
                }
            }
        }

        return (opcode, opcode == 0x1 ? Encoding.UTF8.GetString(payload) : null);
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0)
            {
                throw new EndOfStreamException("Unexpected EOF while reading WebSocket frame.");
            }

            offset += read;
        }
    }
}
