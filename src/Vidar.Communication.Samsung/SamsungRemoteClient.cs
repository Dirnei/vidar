using System.Net.Security;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Vidar.Communication.Samsung;

/// <summary>
/// Thin wrapper over the Samsung Tizen remote-control WebSocket. The device/bridge actor owns the
/// lifecycle; this type only builds the URL, accepts the TV's self-signed cert (LAN trust),
/// exposes send, and surfaces inbound frames (used to capture the pairing token). The two pure
/// statics carry the protocol logic and are unit-tested; the socket plumbing is exercised at E2E.
/// </summary>
public sealed class SamsungRemoteClient : IDisposable
{
    private const string Channel = "samsung.remote.control";
    private readonly ClientWebSocket _ws = new();
    private readonly string _host;
    private readonly string _name;

    public string? Token { get; private set; }
    public event Action<string>? MessageReceived;

    public SamsungRemoteClient(string host, string name, string? token)
    {
        _host = host;
        _name = name;
        Token = token;
        _ws.Options.RemoteCertificateValidationCallback =
            (_, _, _, _) => true; // TV presents a self-signed cert; trust it on the LAN (Bambu posture).
    }

    public static Uri BuildUrl(string host, string name, string? token)
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(name));
        var query = $"name={Uri.EscapeDataString(b64)}";
        if (!string.IsNullOrEmpty(token)) query += $"&token={Uri.EscapeDataString(token)}";
        // Port 8002 / wss for token-auth TVs (the common case on 2018+ models).
        return new Uri($"wss://{host}:8002/api/v2/channels/{Channel}?{query}");
    }

    public static string? ExtractToken(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("event", out var ev) || ev.GetString() != "ms.channel.connect")
                return null;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("token", out var tok) && tok.ValueKind == JsonValueKind.String)
                return tok.GetString();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task ConnectAsync(CancellationToken ct) =>
        _ws.ConnectAsync(BuildUrl(_host, _name, Token), ct);

    public Task SendAsync(string json, CancellationToken ct = default) =>
        _ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);

    /// <summary>Receive loop: raises <see cref="MessageReceived"/> per text frame and captures the
    /// pairing token from the first ms.channel.connect. Returns when the socket closes/faults.</summary>
    public async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[8192];
        var sb = new StringBuilder();
        while (_ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await _ws.ReceiveAsync(buffer, ct);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
                return;
            }

            if (result.MessageType == WebSocketMessageType.Close) return;
            sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (!result.EndOfMessage) continue;

            var message = sb.ToString();
            sb.Clear();
            Token ??= ExtractToken(message);
            MessageReceived?.Invoke(message);
        }
    }

    public WebSocketState State => _ws.State;

    public async Task CloseAsync()
    {
        try
        {
            if (_ws.State == WebSocketState.Open)
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }
        catch { /* best effort */ }
    }

    public void Dispose() => _ws.Dispose();
}
