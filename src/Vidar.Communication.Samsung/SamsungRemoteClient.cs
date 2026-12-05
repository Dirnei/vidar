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
public sealed class SamsungRemoteClient : IDisposable, ISamsungArtChannel
{
    private const string Channel = "samsung.remote.control";
    private readonly ClientWebSocket _ws = new();
    private readonly string _host;
    private readonly string _name;
    // Non-null only for a non-default channel (the Frame's art-app channel); the remote-control
    // channel keeps building its URL at connect time so a token captured during pairing is used.
    private readonly Uri? _url;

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

    private SamsungRemoteClient(string host, string name, string? token, Uri url)
        : this(host, name, token) => _url = url;

    /// <summary>A client bound to the Frame's art-mode channel instead of the remote control one.
    /// Same socket handling, different URL - see <see cref="SamsungArtMode"/>.</summary>
    public static SamsungRemoteClient ForArtChannel(string host, string name, string? token) =>
        new(host, name, token, SamsungArtMode.BuildUrl(host, name, token));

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
        _ws.ConnectAsync(_url ?? BuildUrl(_host, _name, Token), ct);

    // A WebSocket allows one send at a time, and the art channel now has several askers (art
    // mode status, shown picture, picture requests) that may send in the same instant.
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    public async Task SendAsync(string json, CancellationToken ct = default)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            await _ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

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

    // ISamsungArtChannel: what the picture actor needs of the art-channel socket.
    bool ISamsungArtChannel.IsOpen => _ws.State == WebSocketState.Open;
    Task ISamsungArtChannel.SendAsync(string json) => SendAsync(json);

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
