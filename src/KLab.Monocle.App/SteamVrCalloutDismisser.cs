using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace KLab.Monocle.App;

/// <summary>
/// Non-blocking, zero-throw helper that cleanly dismisses SteamVR's persistent left-hand
/// <c>vrcompositor</c> binding callout overlay (<c>binding_callouts/main</c>) via SteamVR's local
/// WebHelper mailbox WebSocket (<c>ws://127.0.0.1:27062</c>) without touching <c>steamvr.vrsettings</c>.
/// </summary>
public static class SteamVrCalloutDismisser
{
    public static readonly Uri DefaultEndpoint = new("ws://127.0.0.1:27062");
    public const string DefaultOrigin = "http://127.0.0.1:27062";
    public const string BindingCalloutsMailbox = "binding_callouts/main";
    public const string VrCompositorAppKey = "openvr.component.vrcompositor";
    public const string CloseWebSocketFrame = "websocket_close";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(1500);

    private static int _clientSequence;

    /// <summary>
    /// Formats the SteamVR CMailbox registration text frame (<c>mailbox_open &lt;name&gt;</c>).
    /// </summary>
    public static string BuildOpenMailboxFrame(string clientMailboxName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientMailboxName);
        return $"mailbox_open {clientMailboxName}";
    }

    /// <summary>
    /// Formats the JSON payload for <c>cancel_binding_callouts</c> handled by <c>bindingcallouts.js</c>.
    /// </summary>
    public static string BuildCancelCalloutsPayloadJson(string appKey = VrCompositorAppKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appKey);
        return JsonSerializer.Serialize(new CancelBindingCalloutsPayload("cancel_binding_callouts", appKey));
    }

    /// <summary>
    /// Formats the complete SteamVR CMailbox send text frame
    /// (<c>mailbox_send binding_callouts/main {"type":"cancel_binding_callouts","app_key":"..."}</c>).
    /// </summary>
    public static string BuildCancelCalloutsFrame(
        string appKey = VrCompositorAppKey,
        string targetMailbox = BindingCalloutsMailbox)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetMailbox);
        return $"mailbox_send {targetMailbox} {BuildCancelCalloutsPayloadJson(appKey)}";
    }

    /// <summary>
    /// Attempts to connect to SteamVR's local mailbox WebSocket and send <c>cancel_binding_callouts</c>.
    /// Never throws; returns <c>false</c> if SteamVR is unavailable or the timeout elapses.
    /// </summary>
    public static async Task<bool> TryDismissAsync(
        Uri? endpoint = null,
        string appKey = VrCompositorAppKey,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        Uri uri = endpoint ?? DefaultEndpoint;
        TimeSpan effectiveTimeout = timeout ?? DefaultTimeout;
        if (effectiveTimeout <= TimeSpan.Zero)
        {
            effectiveTimeout = DefaultTimeout;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(effectiveTimeout);

        try
        {
            using var ws = new ClientWebSocket();
            string origin = uri.IsDefaultPort
                ? $"http://{uri.Host}"
                : $"http://{uri.Host}:{uri.Port}";
            ws.Options.SetRequestHeader("Origin", origin);

            await ws.ConnectAsync(uri, cts.Token).ConfigureAwait(false);

            int seq = Interlocked.Increment(ref _clientSequence);
            string clientMailbox = $"monocle/callout_dismisser_{Environment.ProcessId}_{seq}";

            await SendTextFrameAsync(ws, BuildOpenMailboxFrame(clientMailbox), cts.Token).ConfigureAwait(false);
            await SendTextFrameAsync(ws, BuildCancelCalloutsFrame(appKey, BindingCalloutsMailbox), cts.Token).ConfigureAwait(false);
            await SendTextFrameAsync(ws, CloseWebSocketFrame, cts.Token).ConfigureAwait(false);

            try
            {
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Server may close the socket immediately after websocket_close.
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Fire-and-forget asynchronous dismissal with optional delay; never blocks the caller or throws.
    /// </summary>
    public static void DismissInBackground(
        int delayMilliseconds = 0,
        Uri? endpoint = null,
        string appKey = VrCompositorAppKey,
        CancellationToken cancellationToken = default)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMilliseconds > 0)
                {
                    await Task.Delay(delayMilliseconds, cancellationToken).ConfigureAwait(false);
                }

                if (!cancellationToken.IsCancellationRequested)
                {
                    await TryDismissAsync(endpoint, appKey, DefaultTimeout, cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
                // Strictly best-effort background task.
            }
        }, CancellationToken.None);
    }

    private static Task SendTextFrameAsync(ClientWebSocket ws, string text, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private sealed record CancelBindingCalloutsPayload(
        [property: System.Text.Json.Serialization.JsonPropertyName("type")] string Type,
        [property: System.Text.Json.Serialization.JsonPropertyName("app_key")] string AppKey);
}
