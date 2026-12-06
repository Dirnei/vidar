using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Vidar.Communication.Govee.Tests;

// The real socket against fake lamps on loopback addresses. Nothing leaves the machine.
public sealed class GoveeLanSocketTests : IDisposable
{
    // A lamp: listens for scan on one port and for everything else on another, and answers to
    // whoever asked, as the real one answers to port 4002 of the sender.
    private sealed class FakeLamp : IDisposable
    {
        private readonly UdpClient _scan;
        private readonly UdpClient _command;
        private readonly CancellationTokenSource _stop = new();

        public string Ip { get; }
        public string Device { get; }
        public int ScanPort { get; }
        public int CommandPort { get; }
        public GoveeLanStatus Status { get; set; } = new(true, 21, 255, 178, 54, 0);
        public TimeSpan AnswerDelay { get; set; } = TimeSpan.Zero;
        public bool Silent { get; set; }
        public ConcurrentQueue<string> Commands { get; } = new();

        public FakeLamp(string ip, string device, int scanPort = 0, int commandPort = 0)
        {
            Ip = ip;
            Device = device;
            _scan = new UdpClient(new IPEndPoint(IPAddress.Parse(ip), scanPort));
            _command = new UdpClient(new IPEndPoint(IPAddress.Parse(ip), commandPort));
            ScanPort = ((IPEndPoint)_scan.Client.LocalEndPoint!).Port;
            CommandPort = ((IPEndPoint)_command.Client.LocalEndPoint!).Port;
            _ = ListenAsync(_scan);
            _ = ListenAsync(_command);
        }

        private async Task ListenAsync(UdpClient udp)
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var datagram = await udp.ReceiveAsync(_stop.Token);
                    if (!GoveeLanMessages.TryRead(datagram.Buffer, out var cmd, out _)) continue;
                    string? answer = null;
                    switch (cmd)
                    {
                        case "scan":
                            answer = $$"""{"msg":{"cmd":"scan","data":{"ip":"{{Ip}}","device":"{{Device}}","sku":"H60B0","bleVersionHard":"3.01.01","bleVersionSoft":"1.04.12","wifiVersionHard":"1.00.10","wifiVersionSoft":"1.06.24"} } }""";
                            break;
                        case "devStatus":
                            var s = Status;
                            answer = $$"""{"msg":{"cmd":"devStatus","data":{"onOff":{{(s.On ? 1 : 0)}},"brightness":{{s.Brightness}},"color":{"r":{{s.R}},"g":{{s.G}},"b":{{s.B}}},"colorTemInKelvin":{{s.Kelvin}} } } }""";
                            break;
                        default:
                            Commands.Enqueue(Encoding.UTF8.GetString(datagram.Buffer));
                            break;
                    }
                    if (answer is null || Silent) continue;
                    _ = AnswerAsync(udp, answer, datagram.RemoteEndPoint);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }

        private async Task AnswerAsync(UdpClient udp, string answer, IPEndPoint to)
        {
            try
            {
                if (AnswerDelay > TimeSpan.Zero) await Task.Delay(AnswerDelay, _stop.Token);
                await udp.SendAsync(Encoding.UTF8.GetBytes(answer), to, _stop.Token);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _scan.Dispose();
            _command.Dispose();
        }
    }

    private readonly List<IDisposable> _disposables = new();

    private FakeLamp Lamp(string ip, string device, FakeLamp? samePortsAs = null)
    {
        var lamp = new FakeLamp(ip, device, samePortsAs?.ScanPort ?? 0, samePortsAs?.CommandPort ?? 0);
        _disposables.Add(lamp);
        return lamp;
    }

    private GoveeLanSocket Socket(FakeLamp lamp, TimeSpan? statusTimeout = null)
    {
        var socket = new GoveeLanSocket(answerPort: 0, scanPort: lamp.ScanPort, commandPort: lamp.CommandPort,
            statusTimeout: statusTimeout ?? TimeSpan.FromSeconds(2), sweepPace: TimeSpan.Zero,
            sweepCollect: TimeSpan.FromMilliseconds(400));
        _disposables.Add(socket);
        return socket;
    }

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
    }

    [Fact]
    public async Task Scan_returns_who_the_lamp_is()
    {
        var lamp = Lamp("127.0.0.1", "AA:01");
        var socket = Socket(lamp);

        var answer = await socket.ScanAsync("127.0.0.1", TimeSpan.FromSeconds(2));

        Assert.Null(socket.BindError);
        Assert.NotNull(answer);
        Assert.Equal("AA:01", answer.Device);
        Assert.Equal("H60B0", answer.Sku);
        Assert.Equal("127.0.0.1", answer.Ip);
        Assert.Equal("1.06.24", answer.WifiVersionSoft);
    }

    [Fact]
    public async Task Scan_of_an_address_where_nothing_answers_is_null()
    {
        var lamp = Lamp("127.0.0.1", "AA:01");
        var socket = Socket(lamp);

        Assert.Null(await socket.ScanAsync("127.0.0.3", TimeSpan.FromMilliseconds(300)));
        // The socket is still usable afterwards.
        Assert.NotNull(await socket.ScanAsync("127.0.0.1", TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Scan_ignores_the_answer_of_another_lamp()
    {
        // Through Docker's published port every answer comes from the gateway address, so only
        // the "ip" in the answer tells whose it is.
        var lamp = Lamp("127.0.0.1", "AA:01");
        var other = Lamp("127.0.0.2", "AA:02", samePortsAs: lamp);
        other.Silent = true;
        var socket = Socket(lamp);

        var waiting = socket.ScanAsync("127.0.0.2", TimeSpan.FromMilliseconds(600));
        var answered = await socket.ScanAsync("127.0.0.1", TimeSpan.FromSeconds(2));

        Assert.Equal("AA:01", answered!.Device);
        Assert.Null(await waiting);
    }

    [Fact]
    public async Task Status_returns_the_state_of_the_lamp()
    {
        var lamp = Lamp("127.0.0.1", "AA:01");
        lamp.Status = new GoveeLanStatus(false, 40, 0, 0, 0, 4000);
        var socket = Socket(lamp);

        Assert.Equal(new GoveeLanStatus(false, 40, 0, 0, 0, 4000), await socket.StatusAsync("127.0.0.1"));
    }

    [Fact]
    public async Task Status_of_a_lamp_that_does_not_answer_is_null()
    {
        var lamp = Lamp("127.0.0.1", "AA:01");
        lamp.Silent = true;
        var socket = Socket(lamp, statusTimeout: TimeSpan.FromMilliseconds(200));

        Assert.Null(await socket.StatusAsync("127.0.0.1"));
    }

    [Fact]
    public async Task Status_questions_are_asked_one_at_a_time()
    {
        // A status answer names no lamp. Were both asked at once, the quick lamp's answer would
        // be taken for the slow one's.
        var slow = Lamp("127.0.0.1", "AA:01");
        slow.Status = new GoveeLanStatus(true, 11, 1, 1, 1, 0);
        slow.AnswerDelay = TimeSpan.FromMilliseconds(300);
        var quick = Lamp("127.0.0.2", "AA:02", samePortsAs: slow);
        quick.Status = new GoveeLanStatus(false, 22, 2, 2, 2, 0);
        var socket = Socket(slow);

        var first = socket.StatusAsync("127.0.0.1");
        var second = socket.StatusAsync("127.0.0.2");

        Assert.Equal(11, (await first)!.Brightness);
        Assert.Equal(22, (await second)!.Brightness);
    }

    [Fact]
    public async Task A_late_answer_is_not_taken_for_the_next_question()
    {
        var late = Lamp("127.0.0.1", "AA:01");
        late.Status = new GoveeLanStatus(true, 11, 1, 1, 1, 0);
        late.AnswerDelay = TimeSpan.FromMilliseconds(400);
        var quick = Lamp("127.0.0.2", "AA:02", samePortsAs: late);
        quick.Status = new GoveeLanStatus(false, 22, 2, 2, 2, 0);
        var socket = Socket(late, statusTimeout: TimeSpan.FromMilliseconds(150));

        Assert.Null(await socket.StatusAsync("127.0.0.1"));
        // The late answer arrives while nobody is asking and is dropped.
        await Task.Delay(500);

        Assert.Equal(22, (await socket.StatusAsync("127.0.0.2"))!.Brightness);
    }

    [Fact]
    public async Task Commands_are_sent_without_waiting_for_an_answer()
    {
        var lamp = Lamp("127.0.0.1", "AA:01");
        var socket = Socket(lamp);

        Assert.True(await socket.SendAsync("127.0.0.1", GoveeLanMessages.Turn(true)));
        Assert.True(await socket.SendAsync("127.0.0.1", GoveeLanMessages.Brightness(40)));

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (lamp.Commands.Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.Equal(
            new[] { GoveeLanMessages.Turn(true), GoveeLanMessages.Brightness(40) },
            lamp.Commands.ToArray());
    }

    [Fact]
    public async Task A_sweep_collects_the_lamps_that_answer()
    {
        var first = Lamp("127.0.0.1", "AA:01");
        var second = Lamp("127.0.0.2", "AA:02", samePortsAs: first);
        var socket = Socket(first);

        var found = await socket.SweepAsync(
            new[] { IPAddress.Parse("127.0.0.1"), IPAddress.Parse("127.0.0.2"), IPAddress.Parse("127.0.0.3") });

        Assert.Equal(
            new[] { ("AA:01", "127.0.0.1"), ("AA:02", "127.0.0.2") },
            found.OrderBy(a => a.Device).Select(a => (a.Device, a.Ip)));
    }

    [Fact]
    public async Task A_port_that_is_taken_is_reported_and_nothing_throws()
    {
        using var taken = new UdpClient();
        taken.ExclusiveAddressUse = true;
        taken.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)taken.Client.LocalEndPoint!).Port;

        using var socket = new GoveeLanSocket(answerPort: port, bindAddress: IPAddress.Loopback);

        Assert.NotNull(socket.BindError);
        Assert.Contains(port.ToString(), socket.BindError);
        Assert.Null(await socket.ScanAsync("127.0.0.1", TimeSpan.FromMilliseconds(100)));
        Assert.Null(await socket.StatusAsync("127.0.0.1"));
        Assert.False(await socket.SendAsync("127.0.0.1", GoveeLanMessages.Turn(true)));
        Assert.Empty(await socket.SweepAsync(new[] { IPAddress.Loopback }));
    }
}
