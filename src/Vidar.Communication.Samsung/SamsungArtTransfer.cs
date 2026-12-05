using System.Buffers.Binary;
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Vidar.Communication.Samsung;

/// <summary>Moves files over the one-off socket the TV opens for a thumbnail request or an
/// upload. An interface so the device's picture actor can be tested without a TV.</summary>
public interface ISamsungArtTransfer
{
    /// <summary>The files the TV sends, by picture id.</summary>
    Task<Dictionary<string, byte[]>> ReadFilesAsync(string host, ArtConnection connection, CancellationToken ct);

    Task SendFileAsync(string host, ArtConnection connection, byte[] data, string fileType, CancellationToken ct);
}

/// <summary>
/// The file socket of the Frame's art channel. Each file is framed as a 4-byte big-endian header
/// length, a JSON header and the file's bytes. The framing works on any stream and is
/// unit-tested; the socket part is exercised against a real TV.
/// </summary>
public sealed class SamsungArtTransfer : ISamsungArtTransfer
{
    public static readonly SamsungArtTransfer Instance = new();

    // The TV closes the TLS handshake when the client hello carries no server name (seen from
    // .NET on Windows). An IP address is never sent as one, so a fixed name is. The certificate
    // is self-signed and trusted on the LAN like the TV's other sockets.
    private const string ServerName = "samsung-frame.local";

    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxFileBytes = 8 * 1024 * 1024;
    private const int MaxFiles = 200;

    public async Task<Dictionary<string, byte[]>> ReadFilesAsync(string host, ArtConnection connection, CancellationToken ct)
    {
        await using var stream = await OpenAsync(host, connection, ct);
        return await ReadFilesAsync(stream, ct);
    }

    public async Task SendFileAsync(string host, ArtConnection connection, byte[] data, string fileType, CancellationToken ct)
    {
        await using var stream = await OpenAsync(host, connection, ct);
        await WriteFileAsync(stream, data, fileType, connection.Key, ct);
        if (stream is SslStream tls) await tls.ShutdownAsync();
    }

    private static async Task<Stream> OpenAsync(string host, ArtConnection connection, CancellationToken ct)
    {
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(host, connection.Port, ct);
            Stream stream = tcp.GetStream(); // owns the socket: disposing the stream closes it
            if (!connection.Secured) return stream;

            var tls = new SslStream(stream, leaveInnerStreamOpen: false);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = ServerName,
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
            }, ct);
            return tls;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>Reads files until the last one announced (<c>num</c> + 1 = <c>total</c>) or the
    /// end of the stream: the TV leaves out a file it does not have without saying so, and then
    /// just closes, or sends nothing more. So once a file has arrived, a next one that does not
    /// start within <paramref name="idle"/> ends the transfer with what was received.</summary>
    public static async Task<Dictionary<string, byte[]>> ReadFilesAsync(Stream stream, CancellationToken ct,
        TimeSpan? idle = null)
    {
        var files = new Dictionary<string, byte[]>();
        var lengthPrefix = new byte[4];
        for (var read = 0; read < MaxFiles; read++)
        {
            if (read == 0)
            {
                if (!await TryReadExactlyAsync(stream, lengthPrefix, ct)) break;
            }
            else
            {
                using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waiting.CancelAfter(idle ?? TimeSpan.FromSeconds(3));
                try
                {
                    if (!await TryReadExactlyAsync(stream, lengthPrefix, waiting.Token)) break;
                }
                catch (Exception ex) when (ex is IOException
                    || (ex is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    break;
                }
            }
            var headerLength = BinaryPrimitives.ReadInt32BigEndian(lengthPrefix);
            if (headerLength is <= 0 or > MaxHeaderBytes)
                throw new InvalidDataException($"File header of {headerLength} bytes");

            var headerBytes = new byte[headerLength];
            await stream.ReadExactlyAsync(headerBytes, ct);
            using var header = JsonDocument.Parse(headerBytes);
            var h = header.RootElement;

            var fileLength = Number(h, "fileLength");
            if (fileLength is < 0 or > MaxFileBytes)
                throw new InvalidDataException($"File of {fileLength} bytes");
            var data = new byte[fileLength];
            await stream.ReadExactlyAsync(data, ct);

            if (h.TryGetProperty("fileID", out var id) && id.ValueKind == JsonValueKind.String
                && id.GetString() is { Length: > 0 } fileId)
                files[fileId] = data;

            if (Number(h, "num") + 1 >= Number(h, "total")) break;
        }
        return files;
    }

    public static async Task WriteFileAsync(Stream stream, byte[] data, string fileType, string key, CancellationToken ct)
    {
        var header = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["num"] = 0,
            ["total"] = 1,
            ["fileLength"] = data.Length,
            ["fileName"] = "image",
            ["fileType"] = fileType,
            ["secKey"] = key,
            ["version"] = "0.0.1",
        });
        var lengthPrefix = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lengthPrefix, header.Length);
        await stream.WriteAsync(lengthPrefix, ct);
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(data, ct);
        await stream.FlushAsync(ct);
    }

    // False when the stream ended before the first byte; a stream ending inside the buffer throws.
    private static async Task<bool> TryReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var first = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
        if (first == 0) return false;
        if (first < buffer.Length) await stream.ReadExactlyAsync(buffer.AsMemory(first), ct);
        return true;
    }

    // The TV writes the header's numbers as strings.
    private static int Number(JsonElement header, string name)
    {
        if (!header.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
        return v.ValueKind == JsonValueKind.String
            && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
    }
}
