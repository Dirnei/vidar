using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Vidar.Communication.Govee;

/// <summary>
/// The local route to the lamps. Nothing here throws for a lamp that does not answer or a socket
/// that could not be opened: questions return null and <see cref="BindError"/> says why.
/// </summary>
public interface IGoveeLan : IDisposable
{
    /// <summary>Null while the socket is open; otherwise why local control is unavailable.</summary>
    string? BindError { get; }

    /// <summary>Asks the lamp at <paramref name="host"/> who it is; null when nothing answers in time.</summary>
    Task<GoveeScanAnswer?> ScanAsync(string host, TimeSpan timeout, CancellationToken ct = default);

    /// <summary>Asks every address who it is and returns the lamps that answered.</summary>
    Task<IReadOnlyList<GoveeScanAnswer>> SweepAsync(IReadOnlyList<IPAddress> addresses, CancellationToken ct = default);

    /// <summary>Asks the lamp for its state; null when it does not answer in time.</summary>
    Task<GoveeLanStatus?> StatusAsync(string host, CancellationToken ct = default);

    /// <summary>Sends a command (turn, brightness, colorwc); the lamp does not answer those.
    /// False when it could not be sent.</summary>
    Task<bool> SendAsync(string host, string message, CancellationToken ct = default);
}

// One UDP socket for sending and receiving. A lamp answers to port 4002 of the sender whatever
// the source port was, so this port cannot be chosen; through Docker's published port the answer's
// sender address is the gateway, not the lamp. A status answer names no lamp either, so status
// questions are asked one at a time and the next status datagram is taken as that lamp's answer.
// Scan answers name their lamp ("ip", "device") and can be collected freely.
public sealed class GoveeLanSocket : IGoveeLan
{
    public const int AnswerPort = 4002;
    public const int ScanPort = 4001;
    public const int CommandPort = 4003;

    public static readonly TimeSpan DefaultStatusTimeout = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan DefaultSweepPace = TimeSpan.FromMilliseconds(5);
    public static readonly TimeSpan DefaultSweepCollect = TimeSpan.FromSeconds(2);

    private readonly UdpClient? _udp;
    private readonly int _scanPort;
    private readonly int _commandPort;
    private readonly TimeSpan _statusTimeout;
    private readonly TimeSpan _sweepPace;
    private readonly TimeSpan _sweepCollect;
    private readonly CancellationTokenSource _closed = new();

    private readonly SemaphoreSlim _statusGate = new(1, 1);
    private volatile TaskCompletionSource<GoveeLanStatus>? _statusWaiter;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<GoveeScanAnswer>> _scanWaiters = new();
    private readonly SemaphoreSlim _sweepGate = new(1, 1);
    private volatile ConcurrentDictionary<string, GoveeScanAnswer>? _sweepAnswers;

    public string? BindError { get; }

    /// <summary>The port the socket listens on (the bound one when 0 was asked for); 0 when not open.</summary>
    public int LocalPort { get; }

    /// <param name="answerPort">Only tests use another port than 4002 (and another address than any).</param>
    public GoveeLanSocket(int answerPort = AnswerPort, int scanPort = ScanPort, int commandPort = CommandPort,
        IPAddress? bindAddress = null, TimeSpan? statusTimeout = null, TimeSpan? sweepPace = null,
        TimeSpan? sweepCollect = null)
    {
        _scanPort = scanPort;
        _commandPort = commandPort;
        _statusTimeout = statusTimeout ?? DefaultStatusTimeout;
        _sweepPace = sweepPace ?? DefaultSweepPace;
        _sweepCollect = sweepCollect ?? DefaultSweepCollect;
        try
        {
            _udp = new UdpClient(new IPEndPoint(bindAddress ?? IPAddress.Any, answerPort));
            LocalPort = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
            _ = ReceiveLoopAsync(_udp, _closed.Token);
        }
        catch (SocketException ex)
        {
            _udp?.Dispose();
            _udp = null;
            BindError = $"UDP port {answerPort} could not be opened ({ex.SocketErrorCode})";
        }
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken closed)
    {
        while (!closed.IsCancellationRequested)
        {
            try
            {
                var datagram = await udp.ReceiveAsync(closed);
                Dispatch(datagram.Buffer);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            // Windows reports an ICMP "port unreachable" for an earlier send as a failed receive;
            // the socket itself is fine.
            catch (SocketException) { }
        }
    }

    // A datagram nobody is waiting for is dropped here, which is what keeps a late answer of an
    // earlier question from being taken for the next one's.
    private void Dispatch(byte[] datagram)
    {
        if (!GoveeLanMessages.TryRead(datagram, out var cmd, out var data)) return;
        switch (cmd)
        {
            case GoveeLanMessages.ScanCommand:
                if (GoveeLanMessages.ParseScan(data) is not { } scan) return;
                if (_scanWaiters.TryGetValue(scan.Ip, out var waiter)) waiter.TrySetResult(scan);
                _sweepAnswers?.TryAdd(scan.Device, scan);
                break;
            case GoveeLanMessages.StatusCommand:
                if (GoveeLanMessages.ParseStatus(data) is { } status) _statusWaiter?.TrySetResult(status);
                break;
        }
    }

    public async Task<GoveeScanAnswer?> ScanAsync(string host, TimeSpan timeout, CancellationToken ct = default)
    {
        if (_udp is null || await ResolveAsync(host, ct) is not { } address) return null;
        var key = address.ToString();
        var waiter = new TaskCompletionSource<GoveeScanAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Two scans of the same address at once share the first one's answer.
        waiter = _scanWaiters.GetOrAdd(key, waiter);
        try
        {
            if (!await SendToAsync(address, _scanPort, GoveeLanMessages.Scan(), ct)) return null;
            return await waiter.Task.WaitAsync(timeout, ct);
        }
        catch (TimeoutException) { return null; }
        catch (OperationCanceledException) { return null; }
        finally
        {
            _scanWaiters.TryRemove(new KeyValuePair<string, TaskCompletionSource<GoveeScanAnswer>>(key, waiter));
        }
    }

    public async Task<IReadOnlyList<GoveeScanAnswer>> SweepAsync(IReadOnlyList<IPAddress> addresses, CancellationToken ct = default)
    {
        if (_udp is null || addresses.Count == 0) return Array.Empty<GoveeScanAnswer>();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
        try
        {
            await _sweepGate.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) { return Array.Empty<GoveeScanAnswer>(); }

        var answers = new ConcurrentDictionary<string, GoveeScanAnswer>();
        _sweepAnswers = answers;
        try
        {
            var message = GoveeLanMessages.Scan();
            foreach (var address in addresses)
            {
                await SendToAsync(address, _scanPort, message, linked.Token);
                if (_sweepPace > TimeSpan.Zero) await Task.Delay(_sweepPace, linked.Token);
            }
            await Task.Delay(_sweepCollect, linked.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _sweepAnswers = null;
            _sweepGate.Release();
        }

        // Only lamps that say they are at an address that was asked: an answer to somebody
        // else's scan is not part of this sweep.
        var asked = addresses.Select(a => a.ToString()).ToHashSet();
        return answers.Values.Where(a => asked.Contains(a.Ip)).ToList();
    }

    public async Task<GoveeLanStatus?> StatusAsync(string host, CancellationToken ct = default)
    {
        if (_udp is null || await ResolveAsync(host, ct) is not { } address) return null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
        try
        {
            await _statusGate.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) { return null; }

        try
        {
            var waiter = new TaskCompletionSource<GoveeLanStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            _statusWaiter = waiter;
            if (!await SendToAsync(address, _commandPort, GoveeLanMessages.DevStatus(), linked.Token)) return null;
            return await waiter.Task.WaitAsync(_statusTimeout, linked.Token);
        }
        catch (TimeoutException) { return null; }
        catch (OperationCanceledException) { return null; }
        finally
        {
            _statusWaiter = null;
            _statusGate.Release();
        }
    }

    public async Task<bool> SendAsync(string host, string message, CancellationToken ct = default)
    {
        if (_udp is null || await ResolveAsync(host, ct) is not { } address) return false;
        return await SendToAsync(address, _commandPort, message, ct);
    }

    private async Task<bool> SendToAsync(IPAddress address, int port, string message, CancellationToken ct)
    {
        try
        {
            await _udp!.SendAsync(Encoding.UTF8.GetBytes(message), new IPEndPoint(address, port), ct);
            return true;
        }
        catch (SocketException) { return false; }
        catch (ObjectDisposedException) { return false; }
    }

    private static async Task<IPAddress?> ResolveAsync(string host, CancellationToken ct)
    {
        var text = host.Trim();
        if (IPAddress.TryParse(text, out var literal)) return literal;
        try
        {
            var resolved = await Dns.GetHostAddressesAsync(text, AddressFamily.InterNetwork, ct);
            return resolved.FirstOrDefault();
        }
        catch (SocketException) { return null; }
        catch (ArgumentException) { return null; }
        catch (OperationCanceledException) { return null; }
    }

    public void Dispose()
    {
        if (_closed.IsCancellationRequested) return;
        _closed.Cancel();
        _udp?.Dispose();
    }
}
